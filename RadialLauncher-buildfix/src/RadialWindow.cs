using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace RadialLauncher
{
    /// <summary>
    /// Transparent, borderless, topmost overlay window that shows the wheel
    /// centered on the cursor. Closes with Esc / right-click / click outside,
    /// launches the slice that was clicked.
    /// </summary>
    public class RadialWindow : Window
    {
        GroupConfig _group;
        readonly Grid _root;
        readonly WheelView _view;
        List<List<ItemConfig>> _pages;
        int _page;
        List<GroupConfig> _history = new List<GroupConfig>();
        readonly Random _rnd = new Random();

        int _hover = -1;
        int _subParent = -1, _subIdx = -1;
        bool _closing;
        bool _activated;
        static readonly bool _hold =                      // --hold: don't auto-close on focus loss (tests)
            Environment.CommandLine.IndexOf("--hold", StringComparison.OrdinalIgnoreCase) >= 0;
        bool _chrono;                                 // chronological sort toggle (C)
        bool _ptt;                                    // push-to-talk active
        List<List<ItemConfig>> _originalPages;
        readonly Stopwatch _alive = Stopwatch.StartNew();
        DateTime _lastFrame = DateTime.UtcNow;
        static bool _voiceReady; static bool _voiceFailed;

        public RadialWindow(GroupConfig group)
        {
            _group = group;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = true;
            Topmost = true;
            Focusable = true;
            Title = "Radial Launcher";

            // Cover the monitor the cursor is on
            System.Drawing.Rectangle screen = System.Windows.Forms.Screen.FromPoint(
                System.Windows.Forms.Cursor.Position).Bounds;
            double s = Native.DpiScale;
            Left = screen.Left / s;
            Top = screen.Top / s;
            Width = screen.Width / s;
            Height = screen.Height / s;

            // Wheel centered on the cursor, clamped so the wheel fits on screen
            int perPage;
            _pages = Config.SplitPages(group.Items, out perPage);
            _originalPages = _pages;
            _view = new WheelView();
            _view.Setup(group, _pages.Count);
            double cx = Clamp(System.Windows.Forms.Cursor.Position.X / s - Left, _view.OuterMax + 24, Width - _view.OuterMax - 24);
            double cy = Clamp(System.Windows.Forms.Cursor.Position.Y / s - Top, _view.OuterMax + 24, Height - _view.OuterMax - 24);
            // leave room for the floating card view left of the wheel
            double need = CardPanel.PanelWidth + _view.OuterMax + 36;
            if (cx < need && need < Width - _view.OuterMax - 24) cx = need;
            _view.Center = new Point(cx, cy);
            _view.SetPage(_pages[0], 0);

            _root = new Grid();
            _root.Background = SolidAlpha1(); // makes the full window hit-testable
            _root.Children.Add(_view);
            _cards = new CardPanel(ActivateCard, delegate(ItemConfig it, ImageSource src)
            {
                _view.PreviewBackdrop(it != null ? it.Label : null, src as System.Windows.Media.Imaging.BitmapSource);
            });
            _cards.Height = Math.Min(820, Height - 80);
            double panelLeft = Math.Max(12, cx - _view.OuterMax - CardPanel.PanelWidth - 24);
            double panelTop = Clamp(cy - _cards.Height / 2, 40, Height - _cards.Height - 40);
            _cards.Margin = new Thickness(panelLeft, panelTop, 0, 0);
            // keep the hero preview card clear of the card panel
            _view.AvoidRect = new Rect(panelLeft, panelTop, CardPanel.PanelWidth, _cards.Height);
            _cards.Show(group);
            _root.Children.Add(_cards);
            Content = _root;

            SourceInitialized += OnSourceInitialized;
            Loaded += OnLoaded;
            Deactivated += OnDeactivatedHandler;
            Closed += OnClosedHandler;

            _root.MouseMove += OnMouseMove;
            _root.MouseUp += OnMouseUp;
            _root.MouseWheel += OnMouseWheel;
            _root.KeyUp += OnKeyUpHandler;
            PreviewKeyDown += OnKeyDown;
            InitVoice();
        }

        static Brush SolidAlpha1()
        {
            Brush b = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            if (b.CanFreeze) b.Freeze();
            return b;
        }

        static double Clamp(double v, double lo, double hi)
        {
            return v < lo ? lo : (v > hi ? hi : v);
        }

        // ------------------------------------------------------------------
        // Lifecycle
        // ------------------------------------------------------------------
        void OnSourceInitialized(object sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(hwnd);            // hide from Alt-Tab
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            _view.BeginOpen();
            Activate();
            Focus();
            _root.Focus();
            _activated = true;
            CompositionTarget.Rendering += OnFrame;
        }

        void OnDeactivatedHandler(object sender, EventArgs e)
        {
            // The wheel is a momentary overlay: losing focus = gone.
            if (_activated && !_hold && _alive.ElapsedMilliseconds > 350) CloseWheel();
        }

        void OnClosedHandler(object sender, EventArgs e)
        {
            CompositionTarget.Rendering -= OnFrame;
            _view.StopMusic();         // nothing keeps playing after the window is gone
        }

        void OnFrame(object sender, EventArgs e)
        {
            DateTime now = DateTime.UtcNow;
            double dt = (now - _lastFrame).TotalSeconds;
            _lastFrame = now;
            if (dt > 0.05) dt = 0.05;
            if (dt <= 0) dt = 0.016;

            _view.Update(dt, _hover);
            _view.InvalidateVisual();
            if (_closing && _view.CloseDone) Close();
        }

        // ------------------------------------------------------------------
        // Input
        // ------------------------------------------------------------------
        void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (_closing) return;
            Point p = e.GetPosition(_view);
            _hover = _view.HitTest(p);
            if (_hover >= 0 && _hover < _pages[_page].Count)
            {
                ItemConfig hov = _pages[_page][_hover];
                if (!string.IsNullOrEmpty(hov.Wheel) && hov.Wheel != _previewWheel)
                {
                    _previewWheel = hov.Wheel;
                    GroupConfig sub = Config.LoadSubWheel(hov.Wheel, _group);
                    if (sub != null) _cards.Show(sub, _view.SliceAccent(_hover));
                }
            }
            _view.CenterHover = _view.IsCenter(p);

            // franchise pop-out slices
            int frParent, frChild;
            if (_view.TryFranchiseHit(p, out frParent, out frChild))
            {
                _subParent = frParent;
                _subIdx = frChild;
            }
            else
            {
                _subParent = -1;
                _subIdx = -1;
            }
            _view.SetSubHover(_subParent, _subIdx);
            _view.ChromeHover = _view.ChromeHit(p);
            _view.CardHover = _view.CardHitTest(p);   // null = off the card
            Cursor = (_hover >= 0 || _subIdx >= 0 || _view.CenterHover) && _view.ChromeHover == 0
                ? Cursors.Hand : Cursors.Arrow;
            if (_view.CardHover != null) Cursor = Cursors.Hand;
        }

        void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_closing || !_activated) return;
            if (e.ChangedButton == MouseButton.Right)
            {
                CloseWheel();
                e.Handled = true;
                return;
            }
            if (e.ChangedButton != MouseButton.Left) return;

            Point p = e.GetPosition(_view);

            // hero preview card: launch / heart / menu / external / trailer
            string card = _view.CardHitTest(p);
            if (card != null)
            {
                if (card == "vol") { _view.ClickMusicVolume(p); e.Handled = true; return; }
                HandleCardClick(card); e.Handled = true; return;
            }

            // custom chrome: minimize / maximize / close
            int chrome = _view.ChromeHit(p);
            if (chrome == 1) { WindowState = WindowState.Minimized; e.Handled = true; return; }
            if (chrome == 2)
            {
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                e.Handled = true;
                return;
            }
            if (chrome == 3) { CloseWheel(); e.Handled = true; return; }

            // centre circle: gamble / back / close depending on the wheel
            if (_view.IsCenter(p))
            {
                string mode = (_group.Center ?? "").Trim().ToLowerInvariant();
                if (mode == "gamble") OpenGamble();
                else if (mode == "back") GoBack();
                else CloseWheel();
                return;
            }

            // franchise pop-out slice
            int frParent, frChild;
            if (_view.TryFranchiseHit(p, out frParent, out frChild))
            {
                ItemConfig frItem = _pages[_page][frParent].Franchise[frChild];
                LaunchItem(frItem);
                return;
            }

            if (_hover < 0)
            {
                CloseWheel();
                return;
            }
            LaunchSlice(_hover);
        }

        void OnMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_closing || _pages.Count <= 1) return;
            int dir = e.Delta > 0 ? -1 : 1;
            SetPage(_page + dir);
            e.Handled = true;
        }

        void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (_closing) return;
            // letters typed in the card search must not trigger wheel hotkeys
            if (_cards != null && _cards.Typing && e.Key != Key.Escape) return;
            Key k = e.Key;
            switch (k)
            {
                case Key.Escape:
                    if (_history.Count > 0) GoBack();
                    else CloseWheel();
                    e.Handled = true;
                    break;

                case Key.Back:
                    if (_history.Count > 0) { GoBack(); e.Handled = true; }
                    break;

                case Key.Enter:
                    if (_hover >= 0) { LaunchSlice(_hover); e.Handled = true; }
                    break;

                case Key.G:
                case Key.Space:
                    if ((_group.Center ?? "") == "gamble") { OpenGamble(); e.Handled = true; }
                    break;

                case Key.C:
                    ToggleOrder(); e.Handled = true; break;

                case Key.W:
                    OpenWrapped(); e.Handled = true; break;

                case Key.T:
                    OpenTimeline(); e.Handled = true; break;

                case Key.V:
                    StartPTT(); e.Handled = true; break;

                case Key.Left:
                    keyboardCycling(-1);
                    e.Handled = true;
                    break;

                case Key.Right:
                    keyboardCycling(1);
                    e.Handled = true;
                    break;

                case Key.PageDown:
                    if (_pages.Count > 1) { SetPage(_page + 1); e.Handled = true; }
                    break;

                case Key.PageUp:
                    if (_pages.Count > 1) { SetPage(_page - 1); e.Handled = true; }
                    break;

            }

            // Number keys 1..n launch directly
            if (k >= Key.D1 && k <= Key.D9)
            {
                int idx = (int)(k - Key.D1);
                if (idx < _pages[_page].Count) { LaunchSlice(idx); e.Handled = true; }
            }
            else if (k >= Key.NumPad1 && k <= Key.NumPad9)
            {
                int idx = (int)(k - Key.NumPad1);
                if (idx < _pages[_page].Count) { LaunchSlice(idx); e.Handled = true; }
            }
        }

        void keyboardCycling(int dir)
        {
            int n = _pages[_page].Count;
            if (n == 0) return;
            int idx = Math.Max(_hover, 0) + dir;
            if (idx < 0) idx = n - 1;
            if (idx >= n) idx = 0;
            _hover = idx;
        }

        void SetPage(int page)
        {
            if (_pages.Count == 0) return;
            if (page < 0) page = _pages.Count - 1;
            if (page >= _pages.Count) page = 0;
            _page = page;
            _hover = -1;
            _view.SetPage(_pages[_page], _page);
        }

        void LaunchSlice(int index)
        {
            ItemConfig item = _pages[_page][index];

            // hub wheel: slice opens a sub-wheel instead of launching
            if (!string.IsNullOrEmpty(item.Wheel))
            {
                NavigateTo(item.Wheel);
                return;
            }

            LaunchItem(item);
        }

        CardPanel _cards;
        string _previewWheel;

        void ActivateCard(ItemConfig item)
        {
            if (_closing) return;
            if (!string.IsNullOrEmpty(item.Wheel)) NavigateTo(item.Wheel);
            else LaunchItem(item);
        }

        void LaunchItem(ItemConfig item)
        {
            _view.StopTrailer();       // music/video never plays over a launch
            _view.StopMusic();         // music stops on launch
            _view.TriggerBurst();      // capri: red lightning flash on launch
            _closing = true;
            _view.BeginClose();
            Config.LogLaunch(item.Label);   // feed for Gaming Wrapped
            Config.Launch(item);       // the close animation (130 ms) runs while the app starts
        }

        // ------------------------------------------------------------------
        // Hero preview card actions (launch / favorite / menu / external /
        // trailer play). The card returns null for clicks off the card.
        // ------------------------------------------------------------------
        void HandleCardClick(string action)
        {
            if (action == "" || action == "dismiss") { _view.CardMenuOpen = false; return; }
            if (action == "menu") { _view.CardMenuOpen = !_view.CardMenuOpen; return; }
            _view.CardMenuOpen = false;

            ItemConfig it = _view.HoverItem;
            if (it == null) return;

            if (action == "launch") { LaunchItem(it); return; }
            if (action == "fav") { Config.ToggleFavorite(it.Label); 
                // refresh hub if we're at the root so the Favorites slice appears/disappears
                if (_history.Count == 0) { GroupConfig hub = Config.LoadHubWheel(); if (hub != null) SwitchTo(hub); }
                return; }
            if (action == "play") { _view.ToggleTrailer(it); return; }
            if (action == "vstop") { _view.StopTrailer(); return; }
            if (action == "music") { _view.ToggleMusic(); return; }
            if (action == "menu2") { _view.ToggleMusicEnabled(); return; }
            if (action == "menu1") { OpenCardFolder(it); return; }
            if (action == "external")
            {
                string appid = Config.AppIdFor(it.Label);
                if (appid != null)
                {
                    try { System.Diagnostics.Process.Start("steam://store/" + appid); } catch { }
                }
            }
        }

        /// <summary>"Open install folder": selects the game in Explorer; for
        /// Steam .url entries it opens the store page instead (no local dir).</summary>
        void OpenCardFolder(ItemConfig it)
        {
            try
            {
                string path = it.Path;
                if (path != null && path.EndsWith(".url", StringComparison.OrdinalIgnoreCase)
                    && System.IO.File.Exists(path)
                    && System.IO.File.ReadAllText(path).IndexOf("steam://", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    string appid = Config.AppIdFor(it.Label);
                    if (appid != null)
                    {
                        System.Diagnostics.Process.Start("steam://store/" + appid);
                        return;
                    }
                }
                if (!string.IsNullOrEmpty(it.WorkingDir) && System.IO.Directory.Exists(it.WorkingDir))
                {
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + it.WorkingDir + "\"");
                    return;
                }
                string file = path;
                if (path != null && path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    file = Config.ShortcutTarget(path) ?? path;
                string dir = System.IO.Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir))
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + file + "\"");
            }
            catch { }
        }

        // ------------------------------------------------------------------
        // Wheel navigation (hub -> genre -> back)
        // ------------------------------------------------------------------
        void NavigateTo(string wheelName)
        {
            GroupConfig sub = Config.LoadSubWheel(wheelName, _group);
            if (sub == null)
            {
                Config.MessageBox("Wheel \"" + wheelName + "\" not found in\n" + Config.GroupsRoot, true);
                return;
            }
            _history.Add(_group);
            SwitchTo(sub);
        }

        void GoBack()
        {
            if (_history.Count == 0) { CloseWheel(); return; }
            GroupConfig prev = _history[_history.Count - 1];
            _history.RemoveAt(_history.Count - 1);
            if (_history.Count == 0)  // returning to the root hub: reload (picks up new Favorites)
            {
                GroupConfig hub = Config.LoadHubWheel();
                if (hub != null) prev = hub;
            }
            SwitchTo(prev);
        }

        void SwitchTo(GroupConfig next)
        {
            _group = next;
            int perPage;
            _pages = Config.SplitPages(next.Items, out perPage);
            _originalPages = _pages;
            _chrono = false;
            _page = 0;
            _hover = -1;
            _subParent = -1;
            _subIdx = -1;
            _view.Setup(next, _pages.Count);
            _previewWheel = null;
            _cards.Show(next);
            _view.SetPage(_pages[0], 0);
            if (_pages.Count == 1 && _pages[0].Count == 0)
            {
                Config.MessageBox("Wheel \"" + next.Name + "\" is empty.", true);
                CloseWheel();
                return;
            }
            Config.PlaySound(Config.UITheme.Cur.OpenSound);
            _view.BeginOpen();
        }

        // ------------------------------------------------------------------
        // C — chronological order / release date
        // ------------------------------------------------------------------
        void ToggleOrder()
        {
            if (_originalPages == null || _originalPages.Count == 0) return;
            _chrono = !_chrono;
            List<List<ItemConfig>> pages = new List<List<ItemConfig>>();
            foreach (List<ItemConfig> page in _originalPages)
            {
                List<ItemConfig> copy = new List<ItemConfig>(page);
                if (_chrono)
                {
                    copy.Sort(CompareByDate);
                    foreach (ItemConfig it in copy)
                        if (it.Franchise != null && it.Franchise.Count > 1)
                            it.Franchise.Sort(CompareByDate);
                }
                pages.Add(copy);
            }
            _pages = pages;
            SetPage(0);
        }

        static int CompareByDate(ItemConfig a, ItemConfig b)
        {
            DateTime? da = ParseDate(a == null ? null : a.Date);
            DateTime? db = ParseDate(b == null ? null : b.Date);
            if (da.HasValue && db.HasValue) return DateTime.Compare(da.Value, db.Value);
            if (da.HasValue) return -1;         // dated before undated
            if (db.HasValue) return 1;
            return 0;
        }

        static DateTime? ParseDate(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length < 4 || !char.IsDigit(s[0])) return null;
            DateTime d;
            if (DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out d)) return d;
            return null;
        }

        // ------------------------------------------------------------------
        // T — franchise timeline: whole series history, chronological
        // ------------------------------------------------------------------
        void OpenTimeline()
        {
            if (_hover < 0 || _pages[_page].Count == 0) return;
            ItemConfig root = _pages[_page][_hover];

            List<ItemConfig> series = new List<ItemConfig>();
            series.Add(root);
            if (root.Franchise != null)
                foreach (ItemConfig c in root.Franchise) series.Add(c);
            series.Sort(CompareByDate);

            GroupConfig timeline = new GroupConfig();
            timeline.Name = "Timeline \u00B7 " + root.Label;
            timeline.Center = "back";
            timeline.Theme = _group.Theme;
            timeline.Accent = _group.Accent;

            foreach (ItemConfig g in series)
            {
                ItemConfig t = new ItemConfig();
                t.Label = (g.Date != null && ParseDate(g.Date).HasValue
                    ? ParseDate(g.Date).Value.ToString("yyyy \u00B7 ") : "") + g.Label;
                t.Path = g.Path;
                t.IconPath = g.IconPath;
                t.Args = g.Args;
                t.WorkingDir = g.WorkingDir;
                t.Date = g.Date;
                timeline.Items.Add(t);
            }

            if (series.Count < 2 && ParseDate(root.Date) == null && root.Franchise == null)
            {
                Config.MessageBox("No series info for \"" + root.Label + "\".\nHover a franchise slice and press T.", false);
                return;
            }

            _history.Add(_group);
            SwitchTo(timeline);
        }

        // ------------------------------------------------------------------
        // W — Gaming Wrapped: most-played games by Steam playtime
        // ------------------------------------------------------------------
        void OpenWrapped()
        {
            List<KeyValuePair<string, double>> top = Config.TopPlaytime(12);
            if (top.Count == 0)
            {
                Config.MessageBox(
                    "No playtime recorded yet.\n\n" +
                    "Playtime is imported from Steam when the generator runs\n" +
                    "(double-click RadialLauncher.exe to regenerate).", false);
                return;
            }

            Dictionary<string, ItemConfig> byName =
                new Dictionary<string, ItemConfig>();
            foreach (ItemConfig g in Config.AllGames())
            {
                if (string.IsNullOrEmpty(g.Label)) continue;
                byName[Config.NormalizeKey(g.Label)] = g;
            }

            GroupConfig wrap = new GroupConfig();
            wrap.Name = "Gaming Wrapped";
            wrap.Center = "back";
            wrap.Theme = _group.Theme;
            wrap.Accent = _group.Accent;

            foreach (KeyValuePair<string, double> kv in top)
            {
                ItemConfig src;
                if (!byName.TryGetValue(Config.NormalizeKey(kv.Key), out src)) continue;
                ItemConfig w = new ItemConfig();
                w.Label = Config.HoursText(kv.Value) + "  \u00B7  " + src.Label;
                w.Path = src.Path;
                w.IconPath = src.IconPath;
                w.Args = src.Args;
                w.WorkingDir = src.WorkingDir;
                w.Date = src.Date;
                wrap.Items.Add(w);
            }
            if (wrap.Items.Count == 0)
            {
                Config.MessageBox("Playtime data doesn't match any known games.", false);
                return;
            }

            _history.Add(_group);
            SwitchTo(wrap);
        }

        // ------------------------------------------------------------------
        // V — push-to-talk voice commands
        // ------------------------------------------------------------------
        void InitVoice()
        {
            if (_voiceReady || _voiceFailed) return;
            List<string> phrases = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ItemConfig g in Config.AllGames())
            {
                if (string.IsNullOrEmpty(g.Label)) continue;
                if (seen.Add(g.Label)) phrases.Add(g.Label);
            }
            GroupConfig hub = Config.LoadHubWheel();
            if (hub != null)
                foreach (ItemConfig it in hub.Items)
                    if (!string.IsNullOrEmpty(it.Label) && seen.Add(it.Label)) phrases.Add(it.Label);
            if (phrases.Count > 0 && Voice.Init(phrases.ToArray())) _voiceReady = true;
            else _voiceFailed = true;
        }

        void StartPTT()
        {
            if (!_voiceReady)
            {
                if (!_voiceNotified)
                {
                    _voiceNotified = true;
                    Config.MessageBox(
                        "Voice commands aren't available on this PC (Windows speech service missing)\n" +
                        "or the wheel just started \u2014 hold V and say a game name.", false);
                }
                return;
            }
            _ptt = true;
            _view.Listening = true;
            Voice.StartPTT();
        }

        bool _voiceNotified;

        void StopPTT()
        {
            if (!_ptt) return;
            _ptt = false;
            _view.Listening = false;
            string phrase = Voice.StopPTT();
            if (string.IsNullOrEmpty(phrase)) return;

            // already in the wheel containing the phrase? select the slice
            string owner = Config.FindWheelFor(phrase);
            if (owner == null) return;
            if (_group.Name == owner)
            {
                foreach (ItemConfig it in _pages[_page])
                {
                    if (MatchesPhrase(it, phrase))
                    {
                        for (int i = 0; i < _pages[_page].Count; i++)
                            if (_pages[_page][i] == it) { _hover = i; break; }
                        return;
                    }
                }
                return;
            }
            NavigateTo(owner);
        }

        static bool MatchesPhrase(ItemConfig it, string phrase)
        {
            if (it == null || phrase == null) return false;
            string lo = phrase.ToLowerInvariant();
            if (!string.IsNullOrEmpty(it.Label) &&
                it.Label.ToLowerInvariant().Contains(lo)) return true;
            if (it.Franchise == null) return false;
            foreach (ItemConfig c in it.Franchise)
                if (!string.IsNullOrEmpty(c.Label) &&
                    c.Label.ToLowerInvariant().Contains(lo)) return true;
            return false;
        }

        void OnKeyUpHandler(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.V) StopPTT();
        }

        // ------------------------------------------------------------------
        // GAMBLE: the dice in the centre of the hub wheel
        // ------------------------------------------------------------------
        void OpenGamble()
        {
            List<ItemConfig> pool = Config.AllGames();
            if (pool.Count == 0)
            {
                Config.MessageBox("No games found for gambling.", true);
                return;
            }

            const int count = 6;
            List<ItemConfig> picks = new List<ItemConfig>();
            List<ItemConfig> bag = new List<ItemConfig>(pool);
            while (picks.Count < count && bag.Count > 0)
            {
                int i = _rnd.Next(bag.Count);
                picks.Add(bag[i]);
                bag.RemoveAt(i);
            }

            GroupConfig random = new GroupConfig();
            random.Name = "Random";
            random.Center = "back";
            random.Theme = _group.Theme ?? "glass";

            // fresh accent hue every roll
            int hue = _rnd.Next(360);
            double rf, gf, bf;
            HsvToRgb(hue, 0.72, 0.95, out rf, out gf, out bf);
            random.Accent = string.Format("#{0:X2}{1:X2}{2:X2}", (byte)(rf * 255), (byte)(gf * 255), (byte)(bf * 255));

            foreach (ItemConfig p in picks)
            {
                ItemConfig copy = new ItemConfig();
                copy.Label = p.Label;
                copy.Path = p.Path;
                copy.IconPath = p.IconPath;
                copy.Args = p.Args;
                copy.WorkingDir = p.WorkingDir;
                random.Items.Add(copy);
            }

            _history.Add(_group);
            Config.PlaySound(Config.UITheme.Cur.DiceSound);
            SwitchTo(random);
        }

        static void HsvToRgb(double hDegrees, double s, double v, out double r, out double g, out double b)
        {
            double h = (hDegrees % 360 + 360) % 360;
            double c = v * s;
            double x = c * (1 - Math.Abs((h / 60) % 2 - 1));
            double m = v - c;
            if (h < 60) { r = c; g = x; b = 0; }
            else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            r += m; g += m; b += m;
        }


        void CloseWheel()
        {
            if (_closing) return;
            _view.StopTrailer();
            _view.StopMusic();         // music stops when the wheel closes
            _closing = true;
            _view.BeginClose();
        }
    }
}













