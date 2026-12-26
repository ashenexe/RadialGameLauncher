using System;
using System.IO;
using System.Windows;

namespace RadialLauncher
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Native.SetProcessDPIAware();
            // 2026 media-servicing update: WPF's MediaPlayer now refuses every
            // Internet-zone http(s) source (default-credentials zone gate).
            // This switch restores remote-stream playback (game OST previews).
            try
            {
                AppContext.SetSwitch("Switch.System.Windows.Net.DoNotApplyZoneCheckForDefaultCredentials", true);
            }
            catch { }
            try
            {
                string target;
                bool demo, install, uninstall, generateOnly, musicDebug;
                string musicTest;
                ParseArgs(args, out target, out demo, out install, out uninstall,
                    out generateOnly, out musicDebug, out musicTest);

                if (musicDebug) NowPlaying.Debug = true;
                if (musicTest != null)
                {
                    // acceptance/diagnostic mode: run the real music pipeline
                    // per game, log everything, exit (no window)
                    NowPlaying.RunMusicTest(musicTest);
                    return 0;
                }

                if (install)
                {
                    ShellIntegration.Install(ExePath());
                    return 0;
                }
                if (uninstall)
                {
                    ShellIntegration.Uninstall();
                    return 0;
                }
                if (args.Length > 0 && (HasFlag(args, "-h") || HasFlag(args, "--help") || HasFlag(args, "/?")))
                {
                    Config.MessageBox(Usage(), false);
                    return 0;
                }
                if (args.Length > 0 && (HasFlag(args, "--version") || HasFlag(args, "-v")))
                {
                    Config.MessageBox("Radial Launcher v4.1\nCreated by ashen.exe\nhttps://github.com/ashen-exe/radial-launcher", false);
                    return 0;
                }

                if (generateOnly)
                {
                    GenerateWheels();
                    return 0;
                }

                // Straight double-click on the exe = open the hub wheel if it exists
                // (regenerating in the background so a slow scan can't block or
                // downgrade to the demo). The demo wheel only opens with --demo.
                // If the hub is missing or broken, say why instead of silently
                // showing the demo.
                GroupConfig group;
                if (demo && target == null)
                {
                    group = Config.Load(null);
                }
                else if (target == null)
                {
                    string hub = Path.Combine(Config.GroupsRoot, "Games", "radial.json");
                    if (File.Exists(hub))
                    {
                        // Load the existing hub straight away (fast path).
                        try
                        {
                            group = Config.LoadHubWheel();
                        }
                        catch (Exception ex)
                        {
                            Config.MessageBox(
                                "Could not load the hub wheel:\n" + hub +
                                "\n\nReason: " + ex.Message + "\n(" + ex.GetType().Name + ")" +
                                "\n\nRun tools\\make-game-groups.ps1 in a visible PowerShell window to regenerate,\nor launch with --demo for the demo wheel.",
                                true);
                            return 1;
                        }
                        // Hub loaded: kick off a background regeneration, no waiting.
                        RegenerateInBackground();
                        if (group.Items.Count == 0)
                        {
                            Config.MessageBox(
                                "The hub wheel exists but contains no items:\n" + hub +
                                "\n\nRun tools\\make-game-groups.ps1 in a visible PowerShell window to regenerate.",
                                true);
                            return 1;
                        }
                    }
                    else
                    {
                        // First run (no hub yet): generate synchronously, then load.
                        GenerateWheels();
                        if (!File.Exists(hub))
                        {
                            string script = Path.Combine(
                                Path.GetDirectoryName(ExePath()), "tools", "make-game-groups.ps1");
                            Config.MessageBox(
                                "No generated wheel found:\n" + hub + " does not exist." +
                                (File.Exists(script)
                                    ? "\n\nThe generator (tools\\make-game-groups.ps1) did not produce a hub.\nRun it in a visible PowerShell window to see the error."
                                    : "\n\ntools\\make-game-groups.ps1 is missing next to RadialLauncher.exe.") +
                                "\n\nOr launch with --demo for the demo wheel.",
                                true);
                            return 1;
                        }
                        try
                        {
                            group = Config.LoadHubWheel();
                        }
                        catch (Exception ex)
                        {
                            Config.MessageBox(
                                "Could not load the hub wheel:\n" + hub +
                                "\n\nReason: " + ex.Message + "\n(" + ex.GetType().Name + ")", true);
                            return 1;
                        }
                        if (group.Items.Count == 0)
                        {
                            Config.MessageBox("The hub wheel has no items:\n" + hub, true);
                            return 1;
                        }
                    }
                }
                else
                {
                    // --open of the hub wheel must go through LoadHubWheel so the
                    // dynamic Favorites slice is injected (same as a bare launch)
                    string hubPath = Path.Combine(Config.GroupsRoot, "Games", "radial.json");
                    string t = (target ?? "").Trim('"');
                    if (string.Equals(t, hubPath, StringComparison.OrdinalIgnoreCase))
                        group = Config.LoadHubWheel();
                    else
                        group = Config.Load(target);
                }

                if (group.Items.Count == 0)
                {
                    Config.MessageBox("No launchable items found in \"" + group.Source + "\"", true);
                    return 1;
                }

                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                RadialWindow window = new RadialWindow(group);
                app.Run(window);
                return 0;
            }
            catch (Exception ex)
            {
                Config.MessageBox(ex.Message + "\n\n" + ex.GetType().Name + ex.StackTrace, true);
                return 1;
            }
        }

        /// <summary>Run the wheel generator (hidden) and wait for it.</summary>
        static void GenerateWheels()
        {
            try
            {
                string script = Path.Combine(
                    Path.GetDirectoryName(ExePath()), "tools", "make-game-groups.ps1");
                if (!File.Exists(script)) return;
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo();
                psi.FileName = "powershell.exe";
                psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\"";
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi);
                if (p != null) p.WaitForExit(600000);
            }
            catch { }
        }

        /// <summary>Kick off the wheel generator in the background and return
        /// immediately. The already-loaded wheel keeps running while the scan
        /// updates Documents\Game Groups on disk.</summary>
        static void RegenerateInBackground()
        {
            try
            {
                string script = Path.Combine(
                    Path.GetDirectoryName(ExePath()), "tools", "make-game-groups.ps1");
                if (!File.Exists(script)) return;
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo();
                psi.FileName = "powershell.exe";
                psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\"";
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                System.Diagnostics.Process.Start(psi);
            }
            catch { }
        }

        static string ExePath()
        {
            try
            {
                System.Reflection.Assembly a = System.Reflection.Assembly.GetExecutingAssembly();
                return a.Location;
            }
            catch { return "RadialLauncher.exe"; }
        }

        static void ParseArgs(string[] args, out string target, out bool demo,
            out bool install, out bool uninstall, out bool generateOnly,
            out bool musicDebug, out string musicTest)
        {
            target = null;
            demo = false;             // bare double-click = regenerate + open hub
            install = false;
            uninstall = false;
            generateOnly = false;
            musicDebug = false;
            musicTest = null;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a.Equals("--open", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length) target = args[++i];
                }
                else if (a.Equals("--demo", StringComparison.OrdinalIgnoreCase)) demo = true;
                else if (a.Equals("--generate", StringComparison.OrdinalIgnoreCase)) generateOnly = true;
                else if (a.Equals("--install", StringComparison.OrdinalIgnoreCase)) install = true;
                else if (a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)) uninstall = true;
                else if (a.Equals("--music-debug", StringComparison.OrdinalIgnoreCase)) musicDebug = true;
                else if (a.Equals("--music-test", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length) musicTest = args[++i];
                    else musicTest = "";
                }
                else if (a.StartsWith("--", StringComparison.Ordinal) || a.StartsWith("/", StringComparison.Ordinal))
                {
                    // unknown flag: ignore (allows e.g. /select-style explorer junk)
                }
                else target = a;
            }
        }

        static bool HasFlag(string[] args, string flag)
        {
            foreach (string a in args)
                if (a.Equals(flag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static string Usage()
        {
            return "Radial Launcher \u2014 a Fortnite-style emote wheel for your games.\n\n" +
                "Created by ashen.exe\n\n" +
                "Usage:\n" +
                "  RadialLauncher.exe                  regenerate wheels + open the hub\n" +
                "  RadialLauncher.exe <folder>         wheel for that folder's contents\n" +
                "  RadialLauncher.exe <group.json>     wheel from a config file\n" +
                "  RadialLauncher.exe --demo           demo wheel (no regeneration)\n" +
                "  RadialLauncher.exe --generate       regenerate wheels, then exit\n" +
                "  RadialLauncher.exe \"game.lnk\"  wheel for the shortcut's target folder\n" +
                "  RadialLauncher.exe --install     add \"Open Radial Menu\" to folder right-click\n" +
                "  RadialLauncher.exe --uninstall   remove the right-click entry\n\n" +
                "Music diagnostics: --music-debug (verbose log in Game Groups\\_music_debug.log)\n" +
                "  --music-test \"Bayonetta;Hades\" (batch test, summary in %TEMP%\\opencode)\n\n" +
                "Controls: click a slice to launch \u00B7 mouse wheel = pages \u00B7 1-9 = direct launch\n" +
                "hover a series to pop out its games \u00B7 centre dice = gamble \u00B7 Esc = back/close.\n\n" +
                "v4 extras: T = franchise timeline \u00B7 C = chronological order \u00B7 W = gaming\n" +
                "wrapped \u00B7 hold V = voice command (say a game name) \u00B7 Theme Studio:\n" +
                "\"Theme Studio.bat\" in tools. IGDB keys (optional): tools\\igdb_keys.txt";
        }
    }
}


