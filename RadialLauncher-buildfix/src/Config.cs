using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows.Media;   // Color (accent parsing)

namespace RadialLauncher
{
    public class ItemConfig
    {
        public string Label;
        public string Path;
        public string IconPath;
        public string Args;
        public string WorkingDir;
        public string Wheel;                    // open this sub-wheel instead of launching
        public string Date;                     // release date (yyyy-MM-dd when known)
        public string Desc;                     // short description
        public string Universe;                 // multiverse tag on franchise primaries
        public List<ItemConfig> Franchise;      // rest of the game series (pop-out slices)
    }

    public class GroupConfig
    {
        public string Name;
        public string IconPath;
        public string Accent = "#FF7A2E";
        public string Theme;
        public string Source;
        public string Center;                   // "gamble" | "back" | null (close)
        public List<ItemConfig> Items = new List<ItemConfig>();
    }

    public static class Config
    {
        static readonly string[] LaunchableExtensions =
            { ".lnk", ".exe", ".url", ".bat", ".cmd", ".msc" };

        // ------------------------------------------------------------------
        // Entry point: figure out what the user right-clicked / passed
        // ------------------------------------------------------------------
        public static GroupConfig Load(string target)
        {
            UITheme.Load();
            if (string.IsNullOrEmpty(target))
            {
                GroupConfig demo = Demo();
                demo.Source = null;
                return demo;
            }

            if (target.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return FromJsonFile(target);

            if (Directory.Exists(target))
                return FromFolder(target);

            if (File.Exists(target))
            {
                string ext = System.IO.Path.GetExtension(target);
                if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    string resolved = ShortcutTarget(target);
                    if (!string.IsNullOrEmpty(resolved))
                    {
                        if (Directory.Exists(resolved)) return FromFolder(resolved);
                        if (File.Exists(resolved)) return SingleFile(resolved);
                    }
                    return SingleFile(target);
                }
                return SingleFile(target);
            }

            throw new FileNotFoundException("Nothing found at \"" + target + "\"");
        }

        // ------------------------------------------------------------------
        // Folder -> wheel of everything launchable inside it
        // ------------------------------------------------------------------
        static GroupConfig FromFolder(string folder)
        {
            string ini = Path.Combine(folder, "radial.json");
            if (File.Exists(ini)) return FromJsonFile(ini);

            GroupConfig group = new GroupConfig();
            group.Name = LastSegment(folder);
            group.IconPath = folder;
            group.Source = folder;

            List<ItemConfig> files = new List<ItemConfig>();
            List<ItemConfig> folders = new List<ItemConfig>();
            var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            skip.Add("radial.json");
            skip.Add("desktop.ini");
            skip.Add("autorun.inf");
            skip.Add("thumbs.db");

            foreach (FileInfo fi in new DirectoryInfo(folder).GetFiles())
            {
                if ((fi.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                if (skip.Contains(fi.Name)) continue;
                string ext = fi.Extension.ToLowerInvariant();
                if (Array.IndexOf(LaunchableExtensions, ext) < 0) continue;
                ItemConfig it = new ItemConfig();
                it.Label = CleanLabel(fi.Name, ext);
                it.Path = fi.FullName;
                it.WorkingDir = fi.DirectoryName;
                files.Add(it);
            }

            foreach (DirectoryInfo di in new DirectoryInfo(folder).GetDirectories())
            {
                if ((di.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                ItemConfig it = new ItemConfig();
                it.Label = di.Name;
                it.Path = di.FullName;
                folders.Add(it);
            }

            SortNatural(files);
            SortNatural(folders);
            group.Items.AddRange(files);
            group.Items.AddRange(folders);

            if (group.Items.Count == 0)
            {
                // Nothing launchable: offer the folder itself back
                ItemConfig open = new ItemConfig();
                open.Label = "Open Folder";
                open.Path = folder;
                group.Items.Add(open);
            }
            return group;
        }

        // ------------------------------------------------------------------
        // Config file: radial.json  (or any *.json group file)
        // ------------------------------------------------------------------
        static GroupConfig FromJsonFile(string jsonPath)
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            object des = ser.DeserializeObject(File.ReadAllText(jsonPath));
            Dictionary<string, object> root = des as Dictionary<string, object>;
            if (root == null) throw new InvalidDataException("Bad config file: " + jsonPath);

            string dir = Path.GetDirectoryName(System.IO.Path.GetFullPath(jsonPath)) ?? "";
            GroupConfig group = new GroupConfig();
            group.Source = jsonPath;
            group.Name = ValueStr(root, "group");
            if (string.IsNullOrEmpty(group.Name))
                group.Name = System.IO.Path.GetFileNameWithoutExtension(jsonPath);

            string accent = ValueStr(root, "accent");
            if (!string.IsNullOrEmpty(accent)) group.Accent = accent;

            string theme = ValueStr(root, "theme");
            if (!string.IsNullOrEmpty(theme)) group.Theme = theme;

            string center = ValueStr(root, "center");
            if (!string.IsNullOrEmpty(center)) group.Center = center.Trim().ToLowerInvariant();

            string icon = ValueStr(root, "icon");
            if (!string.IsNullOrEmpty(icon)) group.IconPath = ResolvePath(dir, icon);

            object itemsObj;
            if (root.TryGetValue("items", out itemsObj))
            {
                object[] arr = itemsObj as object[];
                if (arr != null)
                {
                    foreach (object o in arr)
                    {
                        Dictionary<string, object> it = o as Dictionary<string, object>;
                        if (it == null) continue;

                        string path = ValueStr(it, "path");
                        string wheelRef = ValueStr(it, "wheel");
                        if (string.IsNullOrEmpty(path) && string.IsNullOrEmpty(wheelRef)) continue;
                        path = ResolvePath(dir, path);

                        ItemConfig item = new ItemConfig();
                        item.Path = path;
                        item.Label = ValueStr(it, "label");
                        if (string.IsNullOrEmpty(item.Label))
                            item.Label = CleanLabel(System.IO.Path.GetFileName(path), System.IO.Path.GetExtension(path));
                        item.Args = ValueStr(it, "args");
                        string wd = ValueStr(it, "workingDir");
                        item.WorkingDir = string.IsNullOrEmpty(wd) ? null : ResolvePath(dir, wd);
                        string ic = ValueStr(it, "icon");
                        item.IconPath = string.IsNullOrEmpty(ic) ? null : ResolvePath(dir, ic);
                        item.Wheel = ValueStr(it, "wheel");
            item.Date = ValueStr(it, "date");
            item.Universe = ValueStr(it, "universe");
            item.Desc = ValueStr(it, "desc");

                        // franchise: rest of the series as sub-slices
                        object frObj;
                        if (it.TryGetValue("franchise", out frObj) && frObj is object[])
                        {
                            object[] frArr = (object[])frObj;
                            List<ItemConfig> fr = new List<ItemConfig>();
                            foreach (object fo in frArr)
                            {
                                Dictionary<string, object> fd = fo as Dictionary<string, object>;
                                if (fd == null) continue;
                                string fp = ValueStr(fd, "path");
                                if (string.IsNullOrEmpty(fp)) continue;
                                ItemConfig ci = new ItemConfig();
                                ci.Path = ResolvePath(dir, fp);
                                ci.Label = ValueStr(fd, "label");
                                if (string.IsNullOrEmpty(ci.Label))
                                    ci.Label = CleanLabel(System.IO.Path.GetFileName(ci.Path),
                                        System.IO.Path.GetExtension(ci.Path));
                                string ciIcon = ValueStr(fd, "icon");
                                ci.IconPath = string.IsNullOrEmpty(ciIcon) ? null : ResolvePath(dir, ciIcon);
                                ci.Date = ValueStr(fd, "date");
                                string cwd = ValueStr(fd, "workingDir");
                                ci.WorkingDir = string.IsNullOrEmpty(cwd) ? null : ResolvePath(dir, cwd);
                                fr.Add(ci);
                            }
                            if (fr.Count > 0) item.Franchise = fr;
                        }

                        group.Items.Add(item);
                    }
                }
            }

            if (group.Items.Count == 0)
            {
                ItemConfig open = new ItemConfig();
                open.Label = "Open Location";
                open.Path = dir;
                group.Items.Add(open);
            }
            return group;
        }

        // ------------------------------------------------------------------
        // A single file icon was clicked: wheel with useful actions
        // ------------------------------------------------------------------
        static GroupConfig SingleFile(string file)
        {
            GroupConfig group = new GroupConfig();
            group.Name = System.IO.Path.GetFileNameWithoutExtension(file);
            group.IconPath = file;
            group.Source = file;

            ItemConfig open = new ItemConfig();
            open.Label = "Open";
            open.Path = file;
            group.Items.Add(open);

            ItemConfig reveal = new ItemConfig();
            reveal.Label = "Show in Folder";
            reveal.Path = "C:\\Windows\\explorer.exe";
            reveal.Args = "/select,\"" + file + "\"";
            group.Items.Add(reveal);
            return group;
        }

        // ------------------------------------------------------------------
        // Demo wheel (runs when launched with no target)
        // ------------------------------------------------------------------
        public static GroupConfig Demo()
        {
            GroupConfig group = new GroupConfig();
            group.Name = "Demo Ã‚Â· Windows Tools";
            group.Accent = "#FF7A2E";
            group.Theme = "neon";
            group.Source = null;

            string sys = Environment.SystemDirectory;
            Add(group, "Notepad", sys + "\\notepad.exe");
            Add(group, "Paint", sys + "\\mspaint.exe");
            Add(group, "Calculator", sys + "\\calc.exe");
            Add(group, "Task Manager", sys + "\\Taskmgr.exe");
            Add(group, "File Explorer", "C:\\Windows\\explorer.exe");
            Add(group, "Control Panel", sys + "\\control.exe");
            Add(group, "Snipping Tool", sys + "\\SnippingTool.exe");
            Add(group, "Character Map", sys + "\\charmap.exe");

            if (group.Items.Count == 0)
            {
                Add(group, "Notepad", "notepad.exe");
            }
            return group;
        }

        static void Add(GroupConfig group, string label, string path)
        {
            try
            {
                if (System.IO.Path.IsPathRooted(path) && !File.Exists(path)) return;
            }
            catch { }
            ItemConfig it = new ItemConfig();
            it.Label = label;
            it.Path = path;
            group.Items.Add(it);
        }

        // ------------------------------------------------------------------
        // Sub-wheel navigation + gamble helpers
        // ------------------------------------------------------------------
        public static string GroupsRoot
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "Game Groups");
            }
        }

        /// <summary>Load a named wheel referenced by the hub ("wheel": "Action & Combat").
        /// Looks next to the hub's config first, then in Game Groups.</summary>
        public static GroupConfig LoadSubWheel(string name, GroupConfig from)
        {
            if (string.IsNullOrEmpty(name)) return null;
            // dynamic Favorites wheel: all favorited games across every wheel
            if (name.Equals("Favorites", StringComparison.OrdinalIgnoreCase))
            {
                GroupConfig fav = new GroupConfig();
                fav.Name = "Favorites";
                fav.Accent = "#FF5A7E";
                fav.Center = "back";
                fav.Source = "Favorites";
                try
                {
                    List<ItemConfig> pool = AllGames();
                    foreach (ItemConfig it in pool)
                        if (it != null && IsFavorite(it.Label)) fav.Items.Add(it);
                }
                catch { }
                return fav;
            }
            string[] candidates;
            List<string> c = new List<string>();
            try
            {
                string baseDir = string.IsNullOrEmpty(from.Source) || !File.Exists(from.Source)
                    ? GroupsRoot
                    : Path.GetDirectoryName(Path.GetFullPath(from.Source)) ?? GroupsRoot;
                c.Add(Path.Combine(baseDir, name, "radial.json"));
            }
            catch { }
            c.Add(Path.Combine(GroupsRoot, name, "radial.json"));
            candidates = c.ToArray();
            foreach (string cand in candidates)
            {
                try
                {
                    if (File.Exists(cand)) return FromJsonFile(cand);
                }
                catch { }
            }
            return null;
        }

        /// <summary>Every game in every generated wheel (flattened, de-duplicated).
        /// Used by the GAMBLE dice in the centre of the hub wheel.</summary>
        public static List<ItemConfig> AllGames()
        {
            List<ItemConfig> pool = new List<ItemConfig>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string root = GroupsRoot;
                if (Directory.Exists(root))
                {
                    foreach (string dir in Directory.GetDirectories(root))
                    {
                        string group = Path.GetFileName(dir);
                        if (group.Equals("Games", StringComparison.OrdinalIgnoreCase)) continue; // hub itself
                        string json = Path.Combine(dir, "radial.json");
                        if (!File.Exists(json)) continue;
                        GroupConfig g;
                        try { g = FromJsonFile(json); } catch { continue; }
                        foreach (ItemConfig it in g.Items)
                        {
                            AddToPool(pool, seen, it);
                            if (it.Franchise != null)
                                foreach (ItemConfig ci in it.Franchise) AddToPool(pool, seen, ci);
                        }
                    }
                }
            }
            catch { }
            return pool;
        }

        static void AddToPool(List<ItemConfig> pool, HashSet<string> seen, ItemConfig it)
        {
            if (it == null || string.IsNullOrEmpty(it.Path)) return;
            if (it.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
                it.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                it.Path.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
            {
                if (!seen.Add(it.Path)) return;
                pool.Add(it);
            }
        }

        // ==================================================================
        // UI theme  (Documents\Game Groups\theme.json, written by Theme Studio)
        // ==================================================================
        public class UITheme
        {
            public static UITheme Cur = new UITheme();

            public static void Load()
            {
                try
                {
                    string file = Path.Combine(GroupsRoot, "theme.json");
                    if (!File.Exists(file)) return;
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    object o = ser.DeserializeObject(File.ReadAllText(file));
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d == null) return;
                    UITheme t = new UITheme();
                    Num(d, "centerRadius", ref t.CenterRadius);
                    Num(d, "innerGap", ref t.InnerGap);
                    Num(d, "slicePad", ref t.SlicePad);
                    Num(d, "tileSize", ref t.TileSize);
                    Num(d, "animSpeed", ref t.AnimSpeed);
                    Num(d, "openEase", ref t.OpenEase);
                    if (t.OpenEase < 1.5) t.OpenEase = 1.5;
                    Num(d, "fontScale", ref t.FontScale);
                    Num(d, "dimAlpha", ref t.DimAlpha);
                    t.FontFamily = Str(d, "fontFamily") ?? t.FontFamily;
                    t.Accent = Str(d, "accent") ?? t.Accent;
                    object b; if (d.TryGetValue("adaptive", out b)) t.Adaptive = ValueBool(b); 
                    if (d.TryGetValue("sounds", out b)) t.Sounds = ValueBool(b);
                    t.OpenSound = Str(d, "openSound");
                    t.DiceSound = Str(d, "diceSound");
                    Cur = t;
                }
                catch { }
            }

            static void Num(Dictionary<string, object> d, string k, ref double f)
            {
                object v; if (d.TryGetValue(k, out v) && v != null) { try { f = Convert.ToDouble(v); } catch { } }
            }
            static string Str(Dictionary<string, object> d, string k)
            {
                object v; if (d.TryGetValue(k, out v) && v != null) return v.ToString();
                return null;
            }
            static bool ValueBool(object o)
            {
                if (o is bool) return (bool)o;
                return o != null && o.ToString().Equals("true", StringComparison.OrdinalIgnoreCase);
            }

            // defaults (all customisable by Theme Studio)
            public double CenterRadius = 82;
            public double InnerGap = 10;
            public double SlicePad = 1.6;
            public double TileSize = 50;
            public double AnimSpeed = 1;
            public double OpenEase = 3;
            public double FontScale = 1;
            public double DimAlpha = 0.48;
            public string FontFamily = "Segoe UI";
            public string Accent;               // "auto" colour override, null = per-group accent
            public bool Adaptive = true;        // recolour by hovered game's artwork
            public bool Sounds = true;
            public string OpenSound;            // path to .wav (relative to Game Groups or absolute)
            public string DiceSound;
        }

        // ==================================================================
        // Steam playtime, artwork and the personal launch log
        // ==================================================================
        static Dictionary<string, double> _playtime;
        public static Dictionary<string, double> Playtime
        {
            get
            {
                if (_playtime == null)
                {
                    _playtime = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        string f = Path.Combine(GroupsRoot, "_playtime.json");
                        if (File.Exists(f))
                        {
                            object o = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(f));
                            Dictionary<string, object> d = o as Dictionary<string, object>;
                            if (d != null)
                                foreach (var p in d)
                                    try { _playtime[p.Key] = Convert.ToDouble(p.Value); } catch { }
                        }
                    }
                    catch { }
                }
                return _playtime;
            }
        }

        /// <summary>Known playtime in minutes for a label (exact, then fuzzy).</summary>
        public static double MinutesFor(string label)
        {
            if (string.IsNullOrEmpty(label) || Playtime.Count == 0) return 0;
            string k = label.Trim().ToLowerInvariant();
            double m;
            if (Playtime.TryGetValue(k, out m)) return m;
            foreach (var p in Playtime)
            {
                if (p.Key.Contains(k) || k.Contains(p.Key)) return p.Value;
            }
            // punctuation/space-insensitive: "a way out" <-> "AWayOut"
            string nk = NormalizeKey(label);
            if (nk.Length == 0) return 0;
            if (NormPlaytime().TryGetValue(nk, out m)) return m;
            foreach (var p in NormPlaytime())
            {
                if (p.Key.Contains(nk) || nk.Contains(p.Key)) return p.Value;
            }
            return 0;
        }

        static Dictionary<string, double> _normPlaytime;
        static Dictionary<string, double> NormPlaytime()
        {
            if (_normPlaytime == null)
            {
                _normPlaytime = new Dictionary<string, double>();
                foreach (var p in Playtime)
                    _normPlaytime[NormalizeKey(p.Key)] = p.Value;
            }
            return _normPlaytime;
        }

        /// <summary>Lowercase alphanumeric only ("Don't Sta.. Together" -> "dontstarvetogether").</summary>
        public static string NormalizeKey(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            System.Text.StringBuilder sb = new System.Text.StringBuilder(s.Length);
            foreach (char c in s.ToLowerInvariant())
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        // ==================================================================
        // Hero-card data: steam app ids, favorites, last played, meta cache
        // ==================================================================
        static Dictionary<string, string> _appIdCache;
        static Dictionary<string, string> _aliasCache;

        static Dictionary<string, string> AliasDict()
        {
            if (_aliasCache == null)
            {
                _aliasCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    // user-editable alias map (shipped seed): label -> full game
                    // name / steam:appid / sgdb id. Same file the art pipeline uses.
                    string f = Path.Combine(GroupsRoot, "_backdrop_aliases.json");
                    if (!File.Exists(f))
                    {
                        string seed = Path.Combine(
                            Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location),
                            "tools", "aliases_seed.json");
                        if (File.Exists(seed)) File.Copy(seed, f, true);
                    }
                    if (File.Exists(f))
                    {
                        object o = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(f));
                        Dictionary<string, object> d = o as Dictionary<string, object>;
                        if (d != null)
                            foreach (var p in d)
                                if (p.Value != null) _aliasCache[p.Key] = p.Value.ToString();
                    }
                }
                catch { }
            }
            return _aliasCache;
        }

        /// <summary>Real searchable game title for a (possibly abbreviated) label:
        /// alias map first ("p 3 r" -> "Persona 3 Reload", "steam:1627720" ->
        /// store name), then the cached Steam store name. Null when unknown.</summary>
        public static string RealTitleFor(string label)
        {
            if (string.IsNullOrEmpty(label)) return null;
            Dictionary<string, string> al = AliasDict();
            string lk = label.Trim().ToLowerInvariant();
            string v = null;
            if (al.TryGetValue(lk, out v) || al.TryGetValue(SplitDigits(lk), out v))
            {
                if (string.IsNullOrEmpty(v)) v = null;
            }
            else v = null;
            if (v != null)
            {
                if (v.StartsWith("steam:", StringComparison.OrdinalIgnoreCase))
                {
                    string appid = v.Substring(6);
                    GameMeta m = MetaForQuiet(appid);
                    if (m != null && !string.IsNullOrEmpty(m.Name)) return m.Name;
                    return null;
                }
                if (System.Text.RegularExpressions.Regex.IsMatch(v, "^\\d+$")) return null;  // sgdb id: useless for music
                return v;
            }
            // steam store name for this label's appid (if any)
            string aid = AppIdFor(label);
            if (aid != null)
            {
                GameMeta m = MetaForQuiet(aid);
                if (m != null && !string.IsNullOrEmpty(m.Name)) return m.Name;
            }
            return null;
        }

        /// <summary>abbreviation variant: "p3r" -> "p 3 r", "gw2" -> "gw 2"</summary>
        static string SplitDigits(string s)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            bool? prevDigit = null;
            foreach (char c in s)
            {
                bool d = char.IsDigit(c);
                if (prevDigit != null && d != prevDigit) sb.Append(' ');
                sb.Append(c);
                prevDigit = d;
            }
            return sb.ToString().Trim();
        }

        /// <summary>Real store title for a label via the Steam store search api
        /// (blocking network call - background threads ONLY, never the UI
        /// thread). Matches the search hit whose name normalizes equal to the
        /// label, else the top hit. Used to turn "p3r"-style folder names into
        /// "Persona 3 Reload" so music/art lookups use the real title.</summary>
        public static string StoreSearchTitle(string label)
        {
            if (string.IsNullOrEmpty(label)) return null;
            string term = label.Trim();
            string json = GetHelper("https://store.steampowered.com/api/storesearch/?term=" +
                Uri.EscapeDataString(term) + "&cc=us&l=en");
            object o = new JavaScriptSerializer().DeserializeObject(json);
            Dictionary<string, object> d = o as Dictionary<string, object>;
            if (d == null) return null;
            object[] items = d.ContainsKey("items") ? d["items"] as object[] : null;
            if (items == null || items.Length == 0) return null;
            string want = NormalizeKey(term);
            string first = null;
            foreach (object io in items)
            {
                Dictionary<string, object> e = io as Dictionary<string, object>;
                if (e == null) continue;
                object nm;
                if (!e.TryGetValue("name", out nm) || nm == null) continue;
                string name = nm.ToString().Trim();
                if (name.Length == 0) continue;
                if (first == null) first = name;
                if (NormalizeKey(name) == want) return name;   // exact (normalized) match wins
            }
            return first;
        }

        /// <summary>Meta for a steam appid: reads the cache, fetches the store
        /// entry in the background once (never blocks the caller).</summary>
        static GameMeta MetaForQuiet(string appid)
        {
            if (string.IsNullOrEmpty(appid)) return null;
            Dictionary<string, GameMeta> m = MetaDict();
            GameMeta g;
            lock (_metaLock)
            {
                if (m.TryGetValue("appid:" + appid, out g)) return g;
                if (_metaPending == null) _metaPending = new HashSet<string>();
                if (_metaPending.Contains("appid:" + appid)) return null;
                _metaPending.Add("appid:" + appid);
            }
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                GameMeta gm = new GameMeta();
                gm.Done = true;
                try { gm = ParseMeta(GetHelper(
                    "https://store.steampowered.com/api/appdetails?appids=" + appid + "&l=english"), appid) ?? gm; }
                catch { }
                lock (_metaLock)
                {
                    MetaDict()["appid:" + appid] = gm;
                    _metaPending.Remove("appid:" + appid);
                }
                SaveMeta("appid:" + appid, gm);
            });
            t.IsBackground = true;
            t.Start();
            return null;
        }

        /// <summary>Steam appid for a label, from the generator's cache; null when unknown.</summary>
        public static string AppIdFor(string label)
        {
            if (string.IsNullOrEmpty(label)) return null;
            if (_appIdCache == null)
            {
                _appIdCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    string f = Path.Combine(GroupsRoot, "_steam_cache.json");
                    if (File.Exists(f))
                    {
                        object o = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(f));
                        Dictionary<string, object> d = o as Dictionary<string, object>;
                        if (d != null)
                            foreach (var p in d)
                            {
                                Dictionary<string, object> e = p.Value as Dictionary<string, object>;
                                if (e == null) continue;                        // "$null" cache entries
                                object id;
                                if (e.TryGetValue("appid", out id) && id != null)
                                {
                                    string s = id.ToString().Trim();
                                    if (s.Length > 0 && s != "$null") _appIdCache[p.Key] = s;
                                }
                            }
                    }
                }
                catch { }
            }
            string v;
            if (_appIdCache.TryGetValue(label.Trim(), out v)) return v;
            string nk = NormalizeKey(label);
            foreach (var p in _appIdCache)
                if (NormalizeKey(p.Key) == nk) return p.Value;
            return null;
        }

        // ---- favorites (heart button on the hero card) ----
        static readonly string FavoritesPath = Path.Combine(GroupsRoot, "_favorites.json");
        static HashSet<string> _favs;

        static void LoadFavorites()
        {
            _favs = new HashSet<string>();
            try
            {
                if (File.Exists(FavoritesPath))
                {
                    object o = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(FavoritesPath));
                    object[] arr = o as object[];
                    if (arr != null)
                        foreach (object s in arr)
                            if (s != null && !string.IsNullOrEmpty(s.ToString())) _favs.Add(s.ToString().Trim().ToLowerInvariant());
                }
            }
            catch { }
        }

        public static bool IsFavorite(string label)
        {
            if (string.IsNullOrEmpty(label)) return false;
            if (_favs == null) LoadFavorites();
            return _favs.Contains(label.Trim().ToLowerInvariant());
        }

        public static void ToggleFavorite(string label)
        {
            if (string.IsNullOrEmpty(label)) return;
            if (_favs == null) LoadFavorites();
            string k = label.Trim().ToLowerInvariant();
            if (!_favs.Add(k)) _favs.Remove(k);
            try { File.WriteAllText(FavoritesPath, new JavaScriptSerializer().Serialize(_favs)); } catch { }
        }

        // ---- last played (hero card stat; timestamps live in _launches.json) ----
        static Dictionary<string, double> _lastPlayed;

        static Dictionary<string, double> LastPlayedMap()
        {
            if (_lastPlayed == null)
            {
                _lastPlayed = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    if (File.Exists(LaunchLogPath))
                    {
                        object o = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(LaunchLogPath));
                        Dictionary<string, object> d = o as Dictionary<string, object>;
                        object last;
                        Dictionary<string, object> l = (d != null && d.TryGetValue("last", out last))
                            ? last as Dictionary<string, object> : null;
                        if (l != null)
                            foreach (var p in l)
                                try { _lastPlayed[p.Key] = Convert.ToDouble(p.Value); } catch { }
                    }
                }
                catch { }
            }
            return _lastPlayed;
        }

        public static double LastPlayedEpoch(string label)
        {
            double epoch;
            return LastPlayedMap().TryGetValue((label ?? "").Trim().ToLowerInvariant(), out epoch) ? epoch : 0;
        }

        /// <summary>"2 days ago" text for a game; null when it was never played here.</summary>
        public static string LastPlayedFor(string label)
        {
            if (string.IsNullOrEmpty(label)) return null;
            double epoch = 0;
            Dictionary<string, double> l = LastPlayedMap();
            string k = label.Trim().ToLowerInvariant();
            if (!l.TryGetValue(k, out epoch))
            {
                string nk = NormalizeKey(label);
                foreach (var p in l)
                    if (NormalizeKey(p.Key) == nk) { epoch = p.Value; break; }
            }
            if (epoch <= 0) return null;
            TimeSpan span = DateTime.Now - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Local).AddSeconds(epoch);
            if (span.TotalMinutes < 1) return "just now";
            if (span.TotalHours < 1) { int m = Math.Max(1, (int)span.TotalMinutes); return m + (m == 1 ? " minute ago" : " minutes ago"); }
            if (span.TotalHours < 24) { int h = (int)span.TotalHours; return h == 1 ? "an hour ago" : h + " hours ago"; }
            if (span.TotalDays < 30) { int d = (int)Math.Round(span.TotalDays); return d <= 1 ? "yesterday" : d + " days ago"; }
            if (span.TotalDays < 365) { int mo = (int)Math.Round(span.TotalDays / 30); return mo == 1 ? "last month" : mo + " months ago"; }
            int yr = (int)Math.Round(span.TotalDays / 365);
            return yr == 1 ? "last year" : yr + " years ago";
        }

        // ---- hero meta: publisher / trailer / rating, fetched once per game ----
        public class GameMeta
        {
            public bool Done;          // fetch completed (even if nothing was found)
            public string Name;        // real game title from the Steam store
            public string Publisher;
            public string Trailer;     // Steam CDN trailer mp4 (streamed, never saved)
            public double Rating;      // percent positive
            public long Votes;
        }

        static readonly object _metaLock = new object();
        static readonly string MetaCachePath = Path.Combine(GroupsRoot, "_meta_cache.json");
        static Dictionary<string, GameMeta> _meta;
        static HashSet<string> _metaPending;

        /// <summary>Cached meta for the card, fetching publisher/trailer/rating
        /// asynchronously on first use (steam appreviews + appdetails). Returns
        /// null while the fetch is in flight; entries with nothing useful stay
        /// cached so they are never fetched twice.</summary>
        public static GameMeta MetaFor(string label)
        {
            if (string.IsNullOrEmpty(label)) return null;
            string key = MetaKey(label);
            Dictionary<string, GameMeta> m = MetaDict();
            GameMeta g;
            lock (_metaLock)
            {
                if (m.TryGetValue(key, out g)) return g;
                string nk = NormalizeKey(label);
                foreach (var p in m)
                    if (NormalizeKey(p.Key) == nk) return p.Value;
                if (_metaPending == null) _metaPending = new HashSet<string>();
                if (_metaPending.Contains(key)) return null;
                _metaPending.Add(key);
            }
            FetchMeta(label, key);
            return null;
        }

        static string MetaKey(string label)
        {
            return (label ?? "").Trim().ToLowerInvariant();
        }

        static Dictionary<string, GameMeta> MetaDict()
        {
            if (_meta == null)
            {
                _meta = new Dictionary<string, GameMeta>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    if (File.Exists(MetaCachePath))
                    {
                        object o = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(MetaCachePath));
                        Dictionary<string, object> d = o as Dictionary<string, object>;
                        if (d != null)
                            foreach (var p in d)
                            {
                                Dictionary<string, object> e = p.Value as Dictionary<string, object>;
                                if (e == null) continue;
                                GameMeta g = new GameMeta();
                                g.Done = true;
                                object t;
                                if (e.TryGetValue("name", out t) && t != null) g.Name = t.ToString();
                                if (e.TryGetValue("publisher", out t) && t != null) g.Publisher = t.ToString();
                                if (e.TryGetValue("trailer", out t) && t != null) g.Trailer = t.ToString();
                                if (e.TryGetValue("rating", out t)) { try { g.Rating = Convert.ToDouble(t); } catch { } }
                                if (e.TryGetValue("votes", out t)) { try { g.Votes = Convert.ToInt64(t); } catch { } }
                                _meta[p.Key] = g;
                            }
                    }
                }
                catch { }
            }
            return _meta;
        }

        static void FetchMeta(string label, string key)
        {
            // background thread so the wheel never stutters on network I/O
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                GameMeta g = new GameMeta();
                g.Done = true;
                try
                {
                    string appid = AppIdFor(label);
                    if (!string.IsNullOrEmpty(appid))
                    {
                        try { g = ParseMeta(GetHelper(
                            "https://store.steampowered.com/api/appdetails?appids=" + appid + "&l=english"), appid) ?? g; }
                        catch { }
                    }
                }
                catch { }
                lock (_metaLock)
                {
                    MetaDict()[key] = g;
                    if (_metaPending != null) _metaPending.Remove(key);
                }
                SaveMeta(key, g);
            });
            t.IsBackground = true;
            t.Start();
        }

        static string GetHelper(string url)
        {
            try { System.Net.ServicePointManager.SecurityProtocol = (System.Net.SecurityProtocolType)3072; } catch { }
            System.Net.WebClient wc = new System.Net.WebClient();
            try { wc.Headers[System.Net.HttpRequestHeader.UserAgent] = "Mozilla/5.0 (radial-launcher hero card)"; } catch { }
            // Steam (and the music APIs) are UTF-8 but don't always say so in
            // the response headers; DownloadString would decode as ANSI and
            // turn "DARK SOULS(TM) III" into "DARK SOULSaA,A,S III"
            byte[] b = wc.DownloadData(url);
            return new System.Text.UTF8Encoding(false, false).GetString(b);
        }

        static GameMeta ParseMeta(string json, string appid)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = int.MaxValue;
            object o = js.DeserializeObject(json);
            Dictionary<string, object> root = o as Dictionary<string, object>;
            if (root == null) return null;
            object appObj;
            if (!root.TryGetValue(appid, out appObj)) return null;
            Dictionary<string, object> app = appObj as Dictionary<string, object>;
            if (app == null) return null;

            GameMeta g = new GameMeta();
            g.Done = true;
            object dataObj;
            Dictionary<string, object> data = app.TryGetValue("data", out dataObj)
                ? dataObj as Dictionary<string, object> : null;
            if (data != null)
            {
                object nm;
                if (data.TryGetValue("name", out nm) && nm != null) g.Name = nm.ToString();
                object pubs;
                if (data.TryGetValue("publishers", out pubs))
                {
                    object[] arr = pubs as object[];
                    if (arr != null && arr.Length > 0 && arr[0] != null) g.Publisher = arr[0].ToString();
                }
                // Steam movies are HLS/DASH these days; store the hls master
                // playlist url and let the card stitch it into a local mp4 once
                object movies;
                if (data.TryGetValue("movies", out movies))
                {
                    object[] arr = movies as object[];
                    if (arr != null && arr.Length > 0)
                    {
                        Dictionary<string, object> mv = arr[0] as Dictionary<string, object>;
                        object hls;
                        if (mv != null && mv.TryGetValue("hls_h264", out hls) && hls != null)
                            g.Trailer = hls.ToString();
                    }
                }
            }

            // rating: Steam's appreviews endpoint is now gated, so parse the
            // real user-review percentage from the store page HTML instead.
            try
            {
                string page = GetHelper("https://store.steampowered.com/app/" + appid + "/?l=english");
                System.Text.RegularExpressions.Match m =
                    System.Text.RegularExpressions.Regex.Match(page,
                        @"(\d+)%\s+of the\s+([\d,]+)\s+user reviews for this game are positive",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    g.Rating = Convert.ToDouble(m.Groups[1].Value);
                    string votes = m.Groups[2].Value.Replace(",", "");
                    long v; if (long.TryParse(votes, out v)) g.Votes = v;
                }
                else
                {
                    m = System.Text.RegularExpressions.Regex.Match(page,
                        @"(\d+)%\s+of the\s+([\d,]+)\s+user reviews in the last 30 days are positive",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (m.Success)
                    {
                        g.Rating = Convert.ToDouble(m.Groups[1].Value);
                        string votes = m.Groups[2].Value.Replace(",", "");
                        long v; if (long.TryParse(votes, out v)) g.Votes = v;
                    }
                }
            }
            catch { }
            return g;
        }

        static void ParseRating(string rj, GameMeta g)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = int.MaxValue;
            Dictionary<string, object> rr = js.DeserializeObject(rj) as Dictionary<string, object>;
            object qsObj;
            Dictionary<string, object> qs = (rr != null && rr.TryGetValue("query_summary", out qsObj))
                ? qsObj as Dictionary<string, object> : null;
            if (qs != null)
            {
                object pos, neg;
                long p = 0, n = 0;
                if (qs.TryGetValue("positive_reviews", out pos) && pos != null)
                    p = Convert.ToInt64(Convert.ToDouble(pos));
                if (qs.TryGetValue("negative_reviews", out neg) && neg != null)
                    n = Convert.ToInt64(Convert.ToDouble(neg));
                if (p + n > 0)
                {
                    g.Rating = Math.Round(100.0 * p / (p + n), 1);
                    g.Votes = p + n;
                }
            }
        }

        static void SaveMeta(string key, GameMeta g)
        {
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                js.MaxJsonLength = int.MaxValue;
                Dictionary<string, object> all = new Dictionary<string, object>();
                if (File.Exists(MetaCachePath))
                {
                    object o = js.DeserializeObject(File.ReadAllText(MetaCachePath));
                    if (o is Dictionary<string, object>) all = (Dictionary<string, object>)o;
                }
                Dictionary<string, object> e = new Dictionary<string, object>();
                e["name"] = g.Name == null ? (object)"" : g.Name;
                e["publisher"] = g.Publisher == null ? (object)"" : g.Publisher;
                e["trailer"] = g.Trailer == null ? (object)"" : g.Trailer;
                e["rating"] = g.Rating;
                e["votes"] = g.Votes;
                all[key] = e;
                File.WriteAllText(MetaCachePath, js.Serialize(all));
            }
            catch { }
        }


        static Dictionary<string, string> _artCache;
        /// <summary>Local cover art downloaded by the generator (Art\<clean label>.jpg).</summary>
        public static string ArtFor(string label)
        {
            if (string.IsNullOrEmpty(label)) return null;
            if (_artCache == null) _artCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string v;
            if (_artCache.TryGetValue(label, out v)) return v;
            string safe = CleanFileForArt(label);
            string f = Path.Combine(GroupsRoot, "Art", safe + ".jpg");
            v = File.Exists(f) ? f : null;
            _artCache[label] = v;
            return v;
        }

        static string CleanFileForArt(string s)
        {
            char[] bad = { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };
            foreach (char c in bad) s = s.Replace(c, ' ');
            string[] parts = s.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return string.Join(" ", parts);
        }

        /// <summary>Average colour of a local artwork, saturated enough to use as accent.</summary>
        public static System.Windows.Media.Color AverageColor(string imageFile)
        {
            try
            {
                using (System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(imageFile))
                {
                    double r = 0, g = 0, b = 0; int n = 0;
                    int w = bmp.Width, h = bmp.Height;
                    for (int y = 2; y < h - 2; y += 6)
                    {
                        for (int x = 2; x < w - 2; x += 6)
                        {
                            System.Drawing.Color c = bmp.GetPixel(x, y);
                            r += c.R; g += c.G; b += c.B; n++;
                        }
                    }
                    if (n == 0) return Colors.Transparent;
                    Color baseC = Color.FromRgb(
                        (byte)Math.Min(255, r / n), (byte)Math.Min(255, g / n), (byte)Math.Min(255, b / n));
                    return EnrichAccent(baseC);
                }
            }
            catch { return Colors.Transparent; }
        }

        public static Color EnrichAccent(Color c)
        {
            // HSV lift so the sampled colour always reads as a usable accent
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            if (max <= 0) return c;
            double d = max - min;
            double h, s, v;
            v = max;
            s = max > 0 ? d / max : 0;
            if (d <= 0) h = 0;
            else if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
            if (h < 0) h += 360;
            if (s < 0.20) { s = 0.52; }
            if (v < 0.45) { v = 0.55; }
            else if (v > 0.92) { v = 0.85; }
            double C = v * s;
            double hh = h / 60.0;
            double xx = C * (1 - Math.Abs(hh % 2 - 1));
            double rr = 0, gg = 0, bb = 0;
            if (hh < 1) { rr = C; gg = xx; }
            else if (hh < 2) { rr = xx; gg = C; }
            else if (hh < 3) { gg = C; bb = xx; }
            else if (hh < 4) { gg = xx; bb = C; }
            else if (hh < 5) { rr = xx; bb = C; }
            else { rr = C; bb = xx; }
            double mmm = v - C;
            return Color.FromRgb(
                (byte)((rr + mmm) * 255), (byte)((gg + mmm) * 255), (byte)((bb + mmm) * 255));
        }

        static readonly string LaunchLogPath = Path.Combine(GroupsRoot, "_launches.json");

        /// <summary>Record a launch (month + count) for Gaming Wrapped.</summary>
        public static void LogLaunch(string label)
        {
            if (string.IsNullOrEmpty(label)) return;
            try
            {
                Dictionary<string, object> log = new Dictionary<string, object>();
                if (File.Exists(LaunchLogPath))
                {
                    try
                    {
                        object o = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(LaunchLogPath));
                        Dictionary<string, object> d = o as Dictionary<string, object>;
                        if (d != null) log = d;
                    }
                    catch { }
                }
                object counts = log.ContainsKey("counts") ? log["counts"] : null;
                Dictionary<string, object> countsD = counts as Dictionary<string, object>;
                if (countsD == null) countsD = new Dictionary<string, object>();
                string k = label.ToLowerInvariant();
                double cnt = 0;
                if (countsD.ContainsKey(k)) { try { cnt = Convert.ToDouble(countsD[k]); } catch { } }
                countsD[k] = cnt + 1;
                log["counts"] = countsD;

                // last-played timestamp for the hero card ("2 days ago")
                object lastObj = log.ContainsKey("last") ? log["last"] : null;
                Dictionary<string, object> lastD = lastObj as Dictionary<string, object>;
                if (lastD == null) lastD = new Dictionary<string, object>();
                lastD[k] = DateTime.Now.Subtract(new DateTime(1970, 1, 1)).TotalSeconds;
                log["last"] = lastD;

                object monthsObj = log.ContainsKey("months") ? log["months"] : null;
                Dictionary<string, object> months = monthsObj as Dictionary<string, object>;
                if (months == null) months = new Dictionary<string, object>();
                string monthKey = DateTime.Now.ToString("yyyy-MM");
                double mc = 0;
                if (months.ContainsKey(monthKey)) { try { mc = Convert.ToDouble(months[monthKey]); } catch { } }
                months[monthKey] = mc + 1;
                log["months"] = months;

                File.WriteAllText(LaunchLogPath, new JavaScriptSerializer().Serialize(log));
            }
            catch { }
        }

        /// <summary>Find the smallest wheel that contains a game (voice commands).</summary>
        public static string FindWheelFor(string label)
        {
            if (string.IsNullOrEmpty(label)) return null;
            string lo = label.Trim().ToLowerInvariant();
            string best = null; int bestCount = int.MaxValue;
            try
            {
                string root = GroupsRoot;
                if (Directory.Exists(root))
                {
                    foreach (string dir in Directory.GetDirectories(root))
                    {
                        string name = Path.GetFileName(dir);
                        if (name.Equals("Games", StringComparison.OrdinalIgnoreCase)) continue;
                        string json = Path.Combine(dir, "radial.json");
                        if (!File.Exists(json)) continue;
                        GroupConfig g;
                        try { g = FromJsonFile(json); } catch { continue; }
                        if (g.Items.Count == 0) continue;
                        bool hit = false;
                        foreach (ItemConfig it in g.Items)
                        {
                            if (it.Label.ToLowerInvariant().Equals(lo)) { hit = true; break; }
                            if (it.Franchise != null)
                            {
                                foreach (ItemConfig ci in it.Franchise)
                                    if (ci.Label.ToLowerInvariant().Equals(lo)) { hit = true; break; }
                            }
                            if (hit) break;
                        }
                        if (hit && g.Items.Count < bestCount) { best = name; bestCount = g.Items.Count; }
                    }
                }
            }
            catch { }
            return best;
        }

        // ------------------------------------------------------------------
        // Sounds + Gaming Wrapped data
        // ------------------------------------------------------------------
        static readonly List<System.Windows.Media.MediaPlayer> _sounds =
            new List<System.Windows.Media.MediaPlayer>();

        public static void PlaySound(string file)
        {
            if (!UITheme.Cur.Sounds || string.IsNullOrEmpty(file)) return;
            try
            {
                string p = file;
                if (!Path.IsPathRooted(p)) p = Path.Combine(GroupsRoot, p);
                if (!File.Exists(p)) return;
                System.Windows.Media.MediaPlayer m = new System.Windows.Media.MediaPlayer();
                m.Open(new Uri(p));
                m.Volume = 0.6;
                m.Play();
                _sounds.Add(m);
                if (_sounds.Count > 8) _sounds.RemoveRange(0, _sounds.Count - 8);
            }
            catch { }
        }

        /// <summary>Top games by Steam playtime for the Gaming Wrapped wheel.</summary>
        public static List<KeyValuePair<string, double>> TopPlaytime(int count)
        {
            List<KeyValuePair<string, double>> list = new List<KeyValuePair<string, double>>();
            foreach (var p in Playtime)
            {
                if (p.Value > 0) list.Add(new KeyValuePair<string, double>(p.Key, p.Value));
            }
            list.Sort((a, b) => b.Value.CompareTo(a.Value));
            if (list.Count > count) list = list.GetRange(0, count);
            return list;
        }

        /// <summary>Minutes formatted as hours, e.g. "12.4 h".</summary>
        public static string HoursText(double minutes)
        {
            double h = minutes / 60.0;
            if (h >= 10) return h.ToString("0") + " h";
            return h.ToString("0.#") + " h";
        }

        /// <summary>The hub wheel ("Games") when it exists.</summary>
        public static GroupConfig LoadHubWheel()
        {
            GroupConfig g = null;
            try
            {
                string json = Path.Combine(GroupsRoot, "Games", "radial.json");
                if (File.Exists(json)) g = FromJsonFile(json);
            }
            catch { }
            try
            {
                if (g != null && g.Items != null)
                {
                    bool has = false;
                    foreach (ItemConfig it in g.Items)
                        if (it != null && string.Equals(it.Label, "Favorites", StringComparison.OrdinalIgnoreCase)) { has = true; break; }
                    if (!has)
                    {
                        ItemConfig fav = new ItemConfig();
                        fav.Label = "Favorites";
                        fav.Wheel = "Favorites";
                        fav.Universe = "Favorites";
                        // ensure an icon exists for the Favorites slice
                        try
                        {
                            string favDir = Path.Combine(GroupsRoot, "Favorites");
                            if (!Directory.Exists(favDir)) Directory.CreateDirectory(favDir);
                            string favIco = Path.Combine(favDir, "wheel.ico");
                            if (!File.Exists(favIco))
                            {
                                string srcIco = Path.Combine(GroupsRoot, "All Games", "wheel.ico");
                                if (File.Exists(srcIco)) File.Copy(srcIco, favIco, true);
                            }
                            if (File.Exists(favIco)) fav.IconPath = favIco;
                        }
                        catch { }
                        g.Items.Insert(0, fav);
                    }
                }
            }
            catch { }
            return g;
        }



        static bool IsFavoriteAny()
        {
            try
            {
                if (_favs == null) LoadFavorites();
                return _favs != null && _favs.Count > 0;
            }
            catch { return false; }
        }


        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------
        public static List<List<ItemConfig>> SplitPages(List<ItemConfig> items, out int perPage)
        {
            perPage = items.Count <= 10 ? items.Count : 8;
            List<List<ItemConfig>> pages = new List<List<ItemConfig>>();
            for (int i = 0; i < items.Count; i += perPage)
            {
                int count = Math.Min(perPage, items.Count - i);
                pages.Add(items.GetRange(i, count));
            }
            if (pages.Count == 0) pages.Add(new List<ItemConfig>());
            return pages;
        }

        public static Color AccentColor(string hex)
        {
            try
            {
                object c = ColorConverter.ConvertFromString((hex ?? "").Trim());
                if (c != null) return (Color)c;
            }
            catch { }
            return Color.FromRgb(0xFF, 0x7A, 0x2E);
        }

        static string ValueStr(Dictionary<string, object> d, string key)
        {
            object v;
            if (d.TryGetValue(key, out v) && v != null) return v.ToString();
            return null;
        }

        static string ResolvePath(string baseDir, string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            try
            {
                if (Path.IsPathRooted(path)) return System.IO.Path.GetFullPath(path);
                return Path.Combine(baseDir, path);
            }
            catch { return path; }
        }

        static string CleanLabel(string fileName, string ext)
        {
            string label = fileName;
            if (!string.IsNullOrEmpty(ext) &&
                (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
                 ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                 ext.Equals(".url", StringComparison.OrdinalIgnoreCase) ||
                 ext.Equals(".bat", StringComparison.OrdinalIgnoreCase) ||
                 ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase) ||
                 ext.Equals(".msc", StringComparison.OrdinalIgnoreCase)))
            {
                label = System.IO.Path.GetFileNameWithoutExtension(fileName);
            }
            return string.IsNullOrEmpty(label) ? fileName : label;
        }

        static string LastSegment(string path)
        {
            try { return System.IO.Path.GetFileName(System.IO.Path.GetFullPath(path.TrimEnd('\\'))); }
            catch { return "Group"; }
        }

        public static void SortNatural(List<ItemConfig> items)
        {
            Comparison<ItemConfig> byLabel = delegate(ItemConfig a, ItemConfig b)
            {
                return Native.StrCmpLogicalW(a.Label, b.Label);
            };
            items.Sort(byLabel);
        }

        // Resolve a Windows shortcut to its real target (COM via reflection)
        public static string ShortcutTarget(string lnkPath)
        {
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) return null;
                object shell = Activator.CreateInstance(t);
                object shortcut = t.InvokeMember("CreateShortcut",
                    System.Reflection.BindingFlags.InvokeMethod, null, shell,
                    new object[] { lnkPath });
                string target = (string)shortcut.GetType().InvokeMember("TargetPath",
                    System.Reflection.BindingFlags.GetProperty, null, shortcut, null);
                if (target != null && target.Length == 0) return null;
                return target;
            }
            catch { return null; }
        }

        public static void Launch(ItemConfig item)
        {
            try
            {
                string path = item.Path ?? "";
                if (string.IsNullOrEmpty(path))
                {
                    MessageBox("No path configured for \"" + (item.Label ?? "item") + "\".", true);
                    return;
                }
                // .url Internet Shortcut files (used for Steam games) contain a steam:// URL
                if (path.EndsWith(".url", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                {
                    try
                    {
                        foreach (string line in File.ReadAllLines(path))
                        {
                            if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                            {
                                path = line.Substring(4).Trim();
                                break;
                            }
                        }
                    }
                    catch { }
                }
                bool isUri = path.IndexOf("://", StringComparison.Ordinal) >= 0;
                bool isSteam = path.StartsWith("steam://", StringComparison.OrdinalIgnoreCase);
                if (!isUri && !File.Exists(path))
                {
                    MessageBox("File not found:\n" + path + "\n\n(\"" + (item.Label ?? "item") + "\")", true);
                    return;
                }
                if (isSteam)
                {
                    // steam:// URLs sometimes fail with direct shell execute
                    try
                    {
                        ProcessStartInfo psi0 = new ProcessStartInfo();
                        psi0.FileName = path;
                        psi0.UseShellExecute = true;
                        Process.Start(psi0);
                        return;
                    }
                    catch { }
                    string steamExe = FindSteamExe();
                    if (!string.IsNullOrEmpty(steamExe))
                    {
                        ProcessStartInfo psi1 = new ProcessStartInfo();
                        psi1.FileName = steamExe;
                        psi1.Arguments = path;
                        psi1.UseShellExecute = true;
                        Process.Start(psi1);
                        return;
                    }
                    MessageBox("Steam is not installed or could not be found.\nInstall Steam to launch this game.", true);
                    return;
                }
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = path;
                psi.Arguments = item.Args ?? "";
                if (!string.IsNullOrEmpty(item.WorkingDir)) psi.WorkingDirectory = item.WorkingDir;
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                MessageBox("Could not start \"" + (item.Label ?? "item") + "\": " + ex.Message, true);
            }
        }

        static string FindSteamExe()
        {
            string[] candidates = new string[] {
                @"C:\Program Files (x86)\Steam\steam.exe",
                @"C:\Program Files\Steam\steam.exe",
            };
            foreach (string c in candidates)
            {
                if (File.Exists(c)) return c;
            }
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                {
                    if (key != null)
                    {
                        string steamPath = key.GetValue("SteamExe") as string;
                        if (!string.IsNullOrEmpty(steamPath) && File.Exists(steamPath)) return steamPath;
                        string installPath = key.GetValue("SteamPath") as string;
                        if (!string.IsNullOrEmpty(installPath))
                        {
                            string exe = System.IO.Path.Combine(installPath, "steam.exe");
                            if (File.Exists(exe)) return exe;
                        }
                    }
                }
            }
            catch { }
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam"))
                {
                    if (key != null)
                    {
                        string installPath = key.GetValue("InstallPath") as string;
                        if (!string.IsNullOrEmpty(installPath))
                        {
                            string exe = System.IO.Path.Combine(installPath, "steam.exe");
                            if (File.Exists(exe)) return exe;
                        }
                    }
                }
            }
            catch { }
            return null;
        }
        public static void MessageBox(string message, bool warning)
        {
            System.Windows.MessageBox.Show(
                message,
                "Radial Launcher",
                System.Windows.MessageBoxButton.OK,
                warning ? System.Windows.MessageBoxImage.Warning : System.Windows.MessageBoxImage.Information);
        }
    }
}



