// ---------------------------------------------------------------------------
// Now Playing: game soundtrack previews.
//
// Streams 30-second previews (Deezer first, iTunes as fallback) while a game
// card is hovered. Streams only - nothing audio is ever saved to disk; the
// cache keeps metadata and cover art only (_music_cache.json + MusicCovers).
//
// Audio backend: the Windows Media Player COM control (WMPlayer.OCX.7) driven
// via IDispatch reflection. WPF's MediaPlayer refuses remote http(s) sources
// on this machine (NRE inside MediaPlayerState.OpenMedia), but WMP streams
// them fine. Two instances give a proper crossfade.
//
// Behaviour rules:
//   - ~400 ms debounce before a lookup starts (fast slice browsing = no spam)
//   - ~300 ms crossfade when the hovered game changes track
//   - volume default 30 %, remembered in _settings.json (click-to-set on row)
//   - the row is hidden when a game has no track
//   - pause persists across games (paused stays paused while browsing)
//   - ducks while a trailer video is playing
//   - music can be turned off (card "..." menu)
//   - playback stops on launch and when the wheel closes
//   - the very first playback of a session ramps in slowly (never loud on start)
//
// Track SELECTION (v4.1): only a track tied to the game by at least two of
//   (a) album names the game / a franchise sibling, (b) album or genre is
//   soundtrack-like, (c) artist is the game's composer/developer/publisher
//   (Wikidata P86/P178/P123 + series siblings) may win; popularity only breaks
//   ties between valid candidates. Query tiers: "{title} original soundtrack",
//   "{title} OST", "{title} {composer}", "{sibling} OST" - Deezer then iTunes,
//   stopping at the first tier with a valid candidate. No bare-term or
//   "gaming music" fallback: games with no OST get NO player. A track can be
//   forced per game via _music_overrides.json (always wins, bypasses the
//   gate). Verbose per-game diagnostics behind --music-debug / --music-test.
// ---------------------------------------------------------------------------
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Web.Script.Serialization;
using System.Reflection;

namespace RadialLauncher
{
    // -----------------------------------------------------------------------
    // One WMP COM instance wrapped for reflection-only use.
    // playState codes: 0 undefined, 1 stopped, 2 paused, 3 playing,
    // 4 scan fwd, 5 scan rev, 6 buffering, 7 waiting, 8 media ended,
    // 9 transitioning, 10 ready, 11 reconnecting.
    // -----------------------------------------------------------------------
    public class WmpPlayer
    {
        object _wmp, _controls, _settings, _media;
        public DateTime Started = DateTime.UtcNow;
        public bool SawPlaying;

        public static WmpPlayer Create(string url)
        {
            WmpPlayer p = new WmpPlayer();
            p._wmp = Activator.CreateInstance(Type.GetTypeFromProgID("WMPlayer.OCX.7"));
            Type t = p._wmp.GetType();
            try { p.Set(t, p._wmp, "uiMode", "invisible"); } catch { }
            try { p.Set(t, p._wmp, "enableContextMenu", false); } catch { }
            p._settings = p.Get(t, p._wmp, "settings");
            p._controls = p.Get(t, p._wmp, "controls");
            p.Volume = 0;                                // fades in from silence
            p._media = p.Invoke(t, p._wmp, "newMedia", url);
            p.Set(t, p._wmp, "currentMedia", p._media);
            return p;
        }

        public void Play() { try { Invoke(_controls.GetType(), _controls, "play", null); } catch { } }
        public void Pause() { try { Invoke(_controls.GetType(), _controls, "pause", null); } catch { } }
        public void Stop() { try { Invoke(_controls.GetType(), _controls, "stop", null); } catch { } }
        public void Close()
        {
            try { Stop(); } catch { }
            try { if (_wmp != null) Marshal.ReleaseComObject(_wmp); } catch { }
            _wmp = null; _controls = null; _settings = null; _media = null;
        }

        /// <summary>0..1</summary>
        public double Volume
        {
            set
            {
                try
                {
                    int v = (int)Math.Round(Math.Max(0, Math.Min(1, value)) * 100);
                    Set(_settings.GetType(), _settings, "volume", v);
                }
                catch { }
            }
        }

        public double Position
        {
            get { try { return Convert.ToDouble(Get(_controls.GetType(), _controls, "currentPosition")); } catch { return 0; } }
            set { try { Set(_controls.GetType(), _controls, "currentPosition", value); } catch { } }
        }

        public int PlayState
        {
            get { try { return Convert.ToInt32(Get(_wmp.GetType(), _wmp, "playState")); } catch { return 0; } }
        }

        public double Duration
        {
            get { try { return Convert.ToDouble(Get(_media.GetType(), _media, "duration")); } catch { return 0; } }
        }

        object Get(Type t, object o, string name)
        {
            return t.InvokeMember(name, BindingFlags.GetProperty | BindingFlags.GetField, null, o, null);
        }
        void Set(Type t, object o, string name, object value)
        {
            try
            {
                t.InvokeMember(name, BindingFlags.SetProperty, null, o, new object[] { value });
            }
            catch
            {
                try { t.InvokeMember(name, BindingFlags.SetField, null, o, new object[] { value }); }
                catch { }
            }
        }
        object Invoke(Type t, object o, string name, object arg)
        {
            return t.InvokeMember(name, BindingFlags.InvokeMethod, null, o,
                arg == null ? new object[0] : new object[] { arg });
        }
    }

    /// <summary>One 30 s preview: stream url + display metadata + cached cover.</summary>
    public class TrackInfo
    {
        public string Url;
        public string Title;
        public string Artist;
        public string Album;
        public string CoverUrl;
        public string CoverPath;
        BitmapImage _img;

        public BitmapImage Img
        {
            get
            {
                if (_img == null && !string.IsNullOrEmpty(CoverPath) && File.Exists(CoverPath))
                {
                    try
                    {
                        BitmapImage bi = new BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.UriSource = new Uri(CoverPath);
                        bi.EndInit();
                        if (bi.CanFreeze) bi.Freeze();
                        _img = bi;
                    }
                    catch { _img = null; }
                }
                return _img;
            }
        }
    }

    /// <summary>Composer/developer/publisher/franchise hints from Wikidata,
    /// cached per resolved game title (persisted inside _music_cache.json).</summary>
    public class MusicHints
    {
        public string Qid;
        public string Composer;
        public string Developer;
        public string Publisher;
        public List<string> Siblings;
    }

    /// <summary>Manual per-game track override (_music_overrides.json):
    /// always wins over search and bypasses the relevance gate.</summary>
    public class MusicOverride
    {
        public string Provider;
        public long TrackId;
    }

    /// <summary>One cache slot: the chosen track, or a negative result
    /// (re-checked after 30 days).</summary>
    public class MusicCacheEntry
    {
        public bool Found;
        public TrackInfo Track;
        public string WhenUtc;
        public string Source;
        public string Term;
        public MusicHints Hints;
    }

    public class NowPlaying
    {
        // ---- settings (persisted) ------------------------------------------
        public bool Enabled = true;
        public double Vol = 0.30;

        readonly Dispatcher _disp;
        readonly object _lock = new object();
        readonly object _ovLock = new object();
        Dictionary<string, MusicCacheEntry> _cache;    // key -> entry (Found=false = negative)
        volatile string _fetching;                     // key currently being looked up
        readonly HashSet<string> _failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, MusicOverride> _overrides =
            new Dictionary<string, MusicOverride>(StringComparer.OrdinalIgnoreCase);

        // display state for the current card
        string _dispKey;
        TrackInfo _dispTrack;

        // audio
        WmpPlayer _cur;
        string _curUrl;
        bool _playing;                                 // user-visible play state
        bool _userPaused;                              // persists across games
        bool _coldStart = true;                        // first playback ramps in slowly
        double _duck = 1.0;                            // 1 = normal, 0.22 = trailer playing
        DispatcherTimer _fade;                         // crossfade steps
        DispatcherTimer _loop;                         // preview loop + engine housekeeping
        DispatcherTimer _debounce;                     // hover-change debounce
        WmpPlayer _fadingOut;

        static readonly string CachePath = Path.Combine(Config.GroupsRoot, "_music_cache.json");
        static readonly string SettingsPath = Path.Combine(Config.GroupsRoot, "_settings.json");
        static readonly string CoverDir = Path.Combine(Config.GroupsRoot, "MusicCovers");
        static readonly string OverridesPath = Path.Combine(Config.GroupsRoot, "_music_overrides.json");
        static readonly string DbgPath = Path.Combine(Config.GroupsRoot, "_music_debug.log");

        /// <summary>Verbose per-game music diagnostics (written to
        /// Game Groups\_music_debug.log). Enabled by --music-debug/--music-test.</summary>
        public static bool Debug;

        public static void Dbg(string line)
        {
            if (!Debug) return;
            try
            {
                File.AppendAllText(DbgPath, DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") +
                    "  " + line + "\r\n");
            }
            catch { }
        }

        public NowPlaying(Dispatcher disp)
        {
            _disp = disp;
            LoadSettings();
            LoadCache();
            LoadOverrides();

            _debounce = new DispatcherTimer(DispatcherPriority.Background);
            _debounce.Interval = TimeSpan.FromMilliseconds(400);
            _debounce.Tick += delegate
            {
                _debounce.Stop();
                string key = _dispKey;
                if (Enabled && key != null && Lookup(key) == null && !IsMiss(key)) Fetch(key);
            };

            _loop = new DispatcherTimer(DispatcherPriority.Background);
            _loop.Interval = TimeSpan.FromMilliseconds(250);
            _loop.Tick += delegate
            {
                WmpPlayer m = _cur;
                if (m == null || !_playing) return;
                int ps = m.PlayState;
                if (ps == 3) m.SawPlaying = true;
                else if (ps == 8)
                {
                    // 30 s previews: loop back instead of stopping abruptly
                    m.Position = 0;
                    m.Play();
                    return;
                }
                else if (!m.SawPlaying && ps != 2 &&
                         (DateTime.UtcNow - m.Started).TotalSeconds > 8)
                {
                    FailCurrent(m);                        // dead stream -> refetch
                }
            };
            _loop.Start();
        }

        // ------------------------------------------------------------------
        // Public API (UI thread)
        // ------------------------------------------------------------------

        /// <summary>Hovered card changed (called every frame; deduped inside).</summary>
        public void SetGame(string key)
        {
            if (key == _dispKey) return;
            _dispKey = key;
            _dispTrack = Enabled ? Lookup(key) : null;
            Dbg("[MUSIC] SetGame key=" + (key ?? "null") + " -> " +
                (_dispTrack == null ? "no track" : "\"" + _dispTrack.Title + "\""));
            _debounce.Stop();
            _debounce.Start();
            if (_dispTrack != null) Apply(key, _dispTrack);
        }

        /// <summary>Track to show for a card key (null = hide the row).</summary>
        public TrackInfo TrackFor(string key)
        {
            return (Enabled && key == _dispKey) ? _dispTrack : null;
        }

        public bool IsPlaying
        {
            get { return _cur != null && _playing && !_userPaused; }
        }

        /// <summary>0..1 progress through the 30 s preview.</summary>
        public double Progress
        {
            get
            {
                WmpPlayer m = _cur;
                if (m == null) return 0;
                double d = m.Duration;
                if (d > 0) return Math.Max(0, Math.Min(1, m.Position / d));
                return Math.Max(0, Math.Min(1, m.Position / 30.0));
            }
        }

        /// <summary>Play / pause button on the row. Pause persists across games.</summary>
        public void Toggle()
        {
            if (!Enabled) return;
            WmpPlayer m = _cur;
            if (_userPaused)
            {
                _userPaused = false;
                // resuming after the hover moved on: play the row's track
                if (m == null || _curUrl != (_dispTrack == null ? null : _dispTrack.Url))
                {
                    if (_dispTrack != null) PlayTrack(_dispTrack, false);
                    else if (m != null) { m.Play(); _playing = true; }
                }
                else { m.Play(); _playing = true; }
            }
            else
            {
                _userPaused = true;
                if (m != null) m.Pause();
            }
        }

        /// <summary>Volume slider click (0..1), snapped to 5 % steps, remembered.</summary>
        public void SetVolume(double v)
        {
            v = Math.Max(0, Math.Min(1, v));
            v = Math.Round(v * 20) / 20.0;
            if (Vol == v) return;
            Vol = v;
            SaveSettings();
            WmpPlayer m = _cur;
            if (m != null && !_userPaused) m.Volume = Clamp01(Vol * _duck);
        }

        /// <summary>Lower the music while a trailer plays.</summary>
        public void Duck(bool on)
        {
            _duck = on ? 0.22 : 1.0;
            WmpPlayer m = _cur;
            if (m != null && !_userPaused) m.Volume = Clamp01(Vol * _duck);
        }

        /// <summary>Launch / wheel close / window closed.</summary>
        public void StopAll()
        {
            if (_debounce != null) _debounce.Stop();
            if (_fade != null) _fade.Stop();
            _userPaused = false;
            _playing = false;
            _dispKey = null;
            _dispTrack = null;
            WmpPlayer m = _cur;
            _cur = null; _curUrl = null;
            if (m != null) m.Close();
            WmpPlayer o = _fadingOut;
            _fadingOut = null;
            if (o != null) o.Close();
        }

        /// <summary>Music on/off (card "..." menu).</summary>
        public void SetEnabled(bool on)
        {
            if (Enabled == on) return;
            Enabled = on;
            SaveSettings();
            if (!on) StopAll();
            else if (_dispKey != null)
            {
                _dispTrack = Lookup(_dispKey);
                if (_dispTrack == null && !IsMiss(_dispKey)) { _debounce.Stop(); _debounce.Start(); }
                if (_dispTrack != null && !_userPaused) Apply(_dispKey, _dispTrack);
            }
        }

        // ------------------------------------------------------------------
        // Playback + crossfade
        // ------------------------------------------------------------------

        void Apply(string key, TrackInfo ti)
        {
            if (key != _dispKey || ti == null || ti.Url == null) return;
            if (_userPaused) return;                       // pause persists across games
            if (_cur != null && _curUrl == ti.Url && _playing) return;
            PlayTrack(ti, false);
        }

        void PlayTrack(TrackInfo ti, bool cold)
        {
            WmpPlayer np = null;
            try
            {
                WmpPlayer old = _cur;
                np = WmpPlayer.Create(ti.Url);
                np.Started = DateTime.UtcNow;
                _cur = np;
                _curUrl = ti.Url;
                np.Play();
                _playing = true;

                // never autoplay loud: first track of a session eases in over ~1.2 s
                double dur = (cold || _coldStart) ? 1.2 : 0.3;
                _coldStart = false;
                StartFade(old, np, dur);
            }
            catch
            {
                if (np != null) np.Close();
                _cur = null;
                _curUrl = null;
                _playing = false;
            }
        }

        /// <summary>A cached preview url went bad (they carry expiry tokens):
        /// drop the cache entry and try the remaining sources, once per key.</summary>
        void FailCurrent(WmpPlayer np)
        {
            if (_cur != np) return;
            _playing = false;
            try { np.Close(); } catch { }
            _cur = null;
            _curUrl = null;
            string fk = _dispKey;
            if (fk == null || _failed.Contains(fk)) return;
            _failed.Add(fk);
            lock (_lock)
            {
                if (_cache.ContainsKey(fk)) { _cache.Remove(fk); SaveCache(); }
            }
            Fetch(fk);
        }

        void StartFade(WmpPlayer old, WmpPlayer np, double seconds)
        {
            if (_fade != null) { _fade.Stop(); }
            WmpPlayer prev = _fadingOut;
            if (prev != null && prev != old) prev.Close();
            _fadingOut = old;

            DateTime start = DateTime.UtcNow;
            _fade = new DispatcherTimer(DispatcherPriority.Render);
            _fade.Interval = TimeSpan.FromMilliseconds(30);
            _fade.Tick += delegate
            {
                double t = (DateTime.UtcNow - start).TotalSeconds / Math.Max(0.05, seconds);
                if (t >= 1 || np == null || np != _cur)
                {
                    _fade.Stop();
                    if (np != null && np == _cur && !_userPaused)
                        np.Volume = Clamp01(Vol * _duck);
                    WmpPlayer fin = _fadingOut;
                    _fadingOut = null;
                    if (fin != null) fin.Close();
                    return;
                }
                try
                {
                    if (!_userPaused && _cur != null) _cur.Volume = Clamp01(Vol * _duck * t);
                    if (_fadingOut != null) _fadingOut.Volume = Clamp01(Vol * _duck * (1 - t));
                }
                catch { }
            };
            _fade.Start();
        }

        // ------------------------------------------------------------------
        // Lookup: fresh cache first; search only when nothing usable cached
        // ------------------------------------------------------------------

        TrackInfo Lookup(string key)
        {
            MusicCacheEntry e = CachedEntry(key);
            return (e != null && e.Found) ? e.Track : null;
        }

        MusicCacheEntry CachedEntry(string key)
        {
            if (key == null) return null;
            lock (_lock)
            {
                MusicCacheEntry e;
                if (_cache.TryGetValue(key, out e)) return e;
                string nk = Config.NormalizeKey(key);
                foreach (KeyValuePair<string, MusicCacheEntry> p in _cache)
                    if (Config.NormalizeKey(p.Key) == nk) return p.Value;
            }
            return null;
        }

        /// <summary>True when a usable cache entry exists (a hit, or a
        /// negative result younger than 30 days).</summary>
        bool IsMiss(string key)
        {
            MusicCacheEntry e = CachedEntry(key);
            if (e == null) return false;
            if (e.Found) return true;
            DateTime w;
            if (!string.IsNullOrEmpty(e.WhenUtc) && DateTime.TryParse(e.WhenUtc,
                    CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out w)
                && (DateTime.UtcNow - w).TotalDays < 30) return true;
            return false;                                   // stale negative -> search again
        }

        void Fetch(string key)
        {
            if (IsMiss(key)) { Dbg("[MUSIC] " + key + ": cache hit (no network)"); return; }
            lock (_lock)
            {
                if (_fetching == key) return;
                _fetching = key;
            }
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                MusicCacheEntry e = SearchOne(key);
                lock (_lock)
                {
                    _cache[key] = e;
                    _fetching = null;
                    SaveCache();
                }
                TrackInfo apply = e.Found ? e.Track : null;
                _disp.BeginInvoke(new Action(delegate { Apply(key, apply); }));
            });
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>One full music lookup for a game key: title resolution,
        /// hints, override, gated tier search, cover, cache entry. Runs on a
        /// background thread; never touches audio.</summary>
        MusicCacheEntry SearchOne(string key)
        {
            MusicCacheEntry e = new MusicCacheEntry();
            e.WhenUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            TrackInfo ti = null;
            string source = null;
            string term = null;
            MusicHints h = null;
            try
            {
                term = ResolveTitle(key);
                Dbg("[MUSIC] " + key + ": resolved title \"" + (term ?? "?") + "\"");
                h = HintsFor(term, key);
                MusicOverride ov = OverrideFor(key);
                if (ov != null)
                {
                    Dbg("[MUSIC] " + key + ": override " + ov.Provider + " #" + ov.TrackId +
                        " (bypasses the gate)");
                    ti = ResolveOverride(ov, key);
                    source = "override";
                    if (ti == null) Dbg("[MUSIC] " + key + ": override could not be resolved, falling back to search");
                }
                if (ti == null)
                {
                    SearchRun run = new SearchRun(key, term, h);
                    ti = run.Run();
                    source = run.Source;
                }
            }
            catch (Exception ex) { Dbg("[MUSIC] " + key + ": search error " + ex.Message); }
            if (ti != null) CoverFor(key, ti);
            e.Found = ti != null;
            e.Track = ti;
            e.Source = source;
            e.Term = term;
            e.Hints = h;
            Dbg("[MUSIC] " + key + (e.Found
                ? " => cached \"" + ti.Title + "\" (" + source + ")"
                : " => NO MATCH (negative; no player shown, re-checked after 30 days)"));
            return e;
        }

        /// <summary>Real game title: alias map / steam store name (with a
        /// short grace period for the async meta pipeline), then steam store
        /// search. Background thread only.</summary>
        static string ResolveTitle(string key)
        {
            string term = key;
            for (int tries = 0; tries < 3; tries++)
            {
                string rt = Config.RealTitleFor(key);
                if (rt != null) { term = rt; break; }
                System.Threading.Thread.Sleep(1200);
            }
            if (term == key)
            {
                try
                {
                    string st = Config.StoreSearchTitle(key);
                    if (!string.IsNullOrEmpty(st)) term = st;
                }
                catch { }
            }
            return term;
        }

        /// <summary>Store names carry symbols like(tm)/© that make music
        /// APIs return zero results ("DARK SOULS(tm) III ..."); queries use
        /// letters/digits/spaces only. Comparison keeps its own normalization,
        /// this is for the query string itself.</summary>
        static string QueryTerm(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (char.IsLetterOrDigit(c) || c == ' ') sb.Append(c);
                else sb.Append(' ');
            }
            StringBuilder r = new StringBuilder(sb.Length);
            bool prevSpace = false;
            foreach (char ch in sb.ToString())
            {
                if (ch == ' ') { if (!prevSpace) r.Append(' '); prevSpace = true; }
                else { r.Append(ch); prevSpace = false; }
            }
            return r.ToString().Trim();
        }

        static void CoverFor(string key, TrackInfo ti)
        {
            if (ti == null || ti.CoverUrl == null) return;
            try
            {
                if (!Directory.Exists(CoverDir)) Directory.CreateDirectory(CoverDir);
                string safe = "";
                foreach (char c in key.ToLowerInvariant())
                    safe += (char.IsLetterOrDigit(c) || c == ' ') ? c : ' ';
                safe = safe.Trim().Replace(' ', '_');
                if (safe.Length > 60) safe = safe.Substring(0, 60);
                // url-hash suffix: a re-picked track gets its own cover
                string hsh = ti.CoverUrl.GetHashCode().ToString("x8");
                string cover = Path.Combine(CoverDir, safe + "_" + hsh + ".jpg");
                if (!File.Exists(cover))
                {
                    byte[] b = HttpGetBytes(ti.CoverUrl);
                    if (b != null && b.Length > 500) File.WriteAllBytes(cover, b);
                }
                if (File.Exists(cover)) ti.CoverPath = cover;
            }
            catch { }
        }

        // ------------------------------------------------------------------
        // Overrides (_music_overrides.json): { "Bayonetta": {"provider":
        // "deezer", "trackId": 123456}, ... } - keys starting with "_" are
        // reserved (_example placeholder, _refresh re-checks negatives).
        // ------------------------------------------------------------------

        void LoadOverrides()
        {
            lock (_ovLock)
            {
                _overrides.Clear();
                try
                {
                    if (!File.Exists(OverridesPath)) return;
                    object o = JsonParse(File.ReadAllText(OverridesPath));
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d == null) return;
                    bool refresh = false;
                    if (d.ContainsKey("_refresh") && d["_refresh"] != null)
                    {
                        try { refresh = Convert.ToBoolean(d["_refresh"]); } catch { }
                    }
                    if (refresh)
                    {
                        Dbg("[MUSIC] manual refresh flag set: negative entries will be re-searched");
                        DropNegatives();
                    }
                    foreach (KeyValuePair<string, object> p in d)
                    {
                        if (p.Key.StartsWith("_", StringComparison.Ordinal)) continue;
                        Dictionary<string, object> e = p.Value as Dictionary<string, object>;
                        if (e == null) continue;
                        MusicOverride mo = new MusicOverride();
                        mo.Provider = (Str(e, "provider") ?? "deezer").ToLowerInvariant();
                        try
                        {
                            if (e.ContainsKey("trackId") && e["trackId"] != null)
                                mo.TrackId = Convert.ToInt64(e["trackId"]);
                        }
                        catch { }
                        if (mo.TrackId > 0) _overrides[p.Key] = mo;
                    }
                    Dbg("[MUSIC] overrides loaded: " + _overrides.Count);
                    if (refresh)
                    {
                        // consume the flag so it only fires once
                        Dictionary<string, object> w = new Dictionary<string, object>(d);
                        w["_refresh"] = false;
                        File.WriteAllText(OverridesPath, new JavaScriptSerializer().Serialize(w));
                    }
                }
                catch { }
            }
        }

        void DropNegatives()
        {
            int n = 0;
            lock (_lock)
            {
                List<string> kill = new List<string>();
                foreach (KeyValuePair<string, MusicCacheEntry> p in _cache)
                    if (p.Value == null || !p.Value.Found) kill.Add(p.Key);
                foreach (string k in kill) { _cache.Remove(k); n++; }
            }
            if (n > 0) SaveCache();
            Dbg("[MUSIC] dropped " + n + " negative entr(ies)");
        }

        MusicOverride OverrideFor(string key)
        {
            lock (_ovLock)
            {
                MusicOverride mo;
                if (_overrides.TryGetValue(key, out mo)) return mo;
                string nk = Config.NormalizeKey(key);
                foreach (KeyValuePair<string, MusicOverride> p in _overrides)
                    if (Config.NormalizeKey(p.Key) == nk) return p.Value;
            }
            return null;
        }

        TrackInfo ResolveOverride(MusicOverride ov, string key)
        {
            try
            {
                TrackInfo ti = new TrackInfo();
                if (ov.Provider == "itunes")
                {
                    string json = HttpGetText("https://itunes.apple.com/lookup?id=" + ov.TrackId);
                    object o = JsonParse(json);
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d == null) return null;
                    object[] res = d.ContainsKey("results") ? d["results"] as object[] : null;
                    if (res == null || res.Length == 0) return null;
                    Dictionary<string, object> e0 = res[0] as Dictionary<string, object>;
                    if (e0 == null) return null;
                    ti.Url = Str(e0, "previewUrl");
                    ti.Title = Str(e0, "trackName");
                    ti.Artist = Str(e0, "artistName");
                    ti.Album = Str(e0, "collectionName");
                    ti.CoverUrl = Str(e0, "artworkUrl100");
                }
                else
                {
                    string json = HttpGetText("https://api.deezer.com/track/" + ov.TrackId);
                    object o = JsonParse(json);
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d == null || (d.ContainsKey("error") && d["error"] != null)) return null;
                    ti.Url = Str(d, "preview");
                    ti.Title = Str(d, "title");
                    Dictionary<string, object> ar = d.ContainsKey("artist") ? d["artist"] as Dictionary<string, object> : null;
                    if (ar != null) ti.Artist = Str(ar, "name");
                    Dictionary<string, object> al = d.ContainsKey("album") ? d["album"] as Dictionary<string, object> : null;
                    if (al != null)
                    {
                        ti.Album = Str(al, "title");
                        ti.CoverUrl = Str(al, "cover_medium");
                    }
                }
                if (string.IsNullOrEmpty(ti.Url)) return null;
                if (string.IsNullOrEmpty(ti.Title)) ti.Title = key + " OST";
                return ti;
            }
            catch (Exception ex)
            {
                Dbg("[MUSIC] " + key + ": override lookup failed: " + ex.Message);
                return null;
            }
        }

        // ------------------------------------------------------------------
        // Wikidata hints: composer (P86), developer (P178), publisher (P123),
        // series siblings (P179/P361 via SPARQL). Cached in memory per
        // resolved title and persisted inside _music_cache.json entries.
        // ------------------------------------------------------------------

        static readonly object _hintLock = new object();
        static readonly Dictionary<string, MusicHints> _hintCache =
            new Dictionary<string, MusicHints>(StringComparer.OrdinalIgnoreCase);

        static MusicHints HintsFor(string title, string dbgKey)
        {
            if (string.IsNullOrEmpty(title)) return null;
            string nk = Config.NormalizeKey(title);
            lock (_hintLock)
            {
                MusicHints h;
                if (_hintCache.TryGetValue(nk, out h)) return h;
            }
            MusicHints fresh = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try { fresh = WikidataHints(title, dbgKey); break; }
                catch (Exception ex)
                {
                    Dbg("[MUSIC] " + dbgKey + ": hints lookup failed: " + ex.Message);
                    // wikidata rate limits (429): back off and retry once
                    if (attempt == 0 && ex.Message.Contains("429"))
                    {
                        System.Threading.Thread.Sleep(2500);
                        continue;
                    }
                    break;
                }
            }
            lock (_hintLock) { _hintCache[nk] = fresh; }      // null cached too: don't re-hit Wikidata
            return fresh;
        }

        static MusicHints WikidataHints(string title, string dbgKey)
        {
            object[] search = WikidataSearch(title);
            // store titles carry symbols ("DARK SOULS(tm) II") that break the
            // entity search; retry with letters/digits/spaces only
            if (search == null || search.Length == 0)
            {
                string clean = QueryTerm(title);
                if (clean.Length > 0 && !clean.Equals(title, StringComparison.OrdinalIgnoreCase))
                    search = WikidataSearch(clean);
            }
            if (search == null || search.Length == 0)
            {
                Dbg("[MUSIC] " + dbgKey + ": wikidata has no entity for \"" + title + "\"");
                return null;
            }

            // prefer an entity described as a video game
            string qid = null;
            foreach (object ro in search)
            {
                Dictionary<string, object> e = ro as Dictionary<string, object>;
                if (e == null) continue;
                string id = Str(e, "id");
                if (id == null) continue;
                if (qid == null) qid = id;
                string desc = NormBasic(Str(e, "description"));
                if (desc.Contains("video game") || desc.Contains("video game series")) { qid = id; break; }
            }
            if (qid == null) return null;

            string json = HttpGetText("https://www.wikidata.org/w/api.php?action=wbgetentities&ids=" + qid +
                "&props=claims&format=json");
            object o = JsonParse(json);
            Dictionary<string, object> ents = EntitiesDict(o);
            Dictionary<string, object> ent = ents != null && ents.ContainsKey(qid)
                ? ents[qid] as Dictionary<string, object> : null;
            Dictionary<string, object> claims = ent != null && ent.ContainsKey("claims")
                ? ent["claims"] as Dictionary<string, object> : null;
            string composerQ = FirstClaim(claims, "P86");
            string devQ = FirstClaim(claims, "P178");
            string pubQ = FirstClaim(claims, "P123");
            string seriesQ = FirstClaim(claims, "P179");
            if (seriesQ == null) seriesQ = FirstClaim(claims, "P361");

            List<string> want = new List<string>();
            if (composerQ != null) want.Add(composerQ);
            if (devQ != null) want.Add(devQ);
            if (pubQ != null) want.Add(pubQ);
            Dictionary<string, string> labels = LabelsFor(want);

            MusicHints h = new MusicHints();
            h.Qid = qid;
            if (composerQ != null && labels.ContainsKey(composerQ)) h.Composer = labels[composerQ];
            if (devQ != null && labels.ContainsKey(devQ)) h.Developer = labels[devQ];
            if (pubQ != null && labels.ContainsKey(pubQ)) h.Publisher = labels[pubQ];
            if (seriesQ != null) h.Siblings = Siblings(seriesQ, title, dbgKey);

            Dbg("[MUSIC] " + dbgKey + ": wikidata " + qid +
                " composer=" + (h.Composer ?? "-") +
                " developer=" + (h.Developer ?? "-") +
                " publisher=" + (h.Publisher ?? "-") +
                " siblings=" + (h.Siblings == null ? 0 : h.Siblings.Count));
            return h;
        }

        static object[] WikidataSearch(string term)
        {
            string json = HttpGetText("https://www.wikidata.org/w/api.php?action=wbsearchentities&search=" +
                Uri.EscapeDataString(term) + "&language=en&format=json&limit=6");
            object o = JsonParse(json);
            Dictionary<string, object> d = o as Dictionary<string, object>;
            if (d == null) return null;
            return d.ContainsKey("search") ? d["search"] as object[] : null;
        }

        static Dictionary<string, object> EntitiesDict(object o)
        {
            Dictionary<string, object> d = o as Dictionary<string, object>;
            if (d == null) return null;
            return d.ContainsKey("entities") ? d["entities"] as Dictionary<string, object> : null;
        }

        static string FirstClaim(Dictionary<string, object> claims, string prop)
        {
            if (claims == null || !claims.ContainsKey(prop)) return null;
            object[] arr = claims[prop] as object[];
            if (arr == null || arr.Length == 0) return null;
            Dictionary<string, object> st = arr[0] as Dictionary<string, object>;
            if (st == null) return null;
            Dictionary<string, object> sn = st.ContainsKey("mainsnak") ? st["mainsnak"] as Dictionary<string, object> : null;
            if (sn == null) return null;
            Dictionary<string, object> dv = sn.ContainsKey("datavalue") ? sn["datavalue"] as Dictionary<string, object> : null;
            if (dv == null) return null;
            Dictionary<string, object> v = dv.ContainsKey("value") ? dv["value"] as Dictionary<string, object> : null;
            if (v != null && v.ContainsKey("id") && v["id"] != null) return v["id"].ToString();
            return null;
        }

        static Dictionary<string, string> LabelsFor(List<string> qids)
        {
            Dictionary<string, string> r = new Dictionary<string, string>();
            if (qids == null || qids.Count == 0) return r;
            try
            {
                string json = HttpGetText("https://www.wikidata.org/w/api.php?action=wbgetentities&ids=" +
                    Uri.EscapeDataString(string.Join("|", qids.ToArray())) +
                    "&props=labels&languages=en&format=json");
                object o = JsonParse(json);
                Dictionary<string, object> ents = EntitiesDict(o);
                if (ents == null) return r;
                foreach (string q in qids)
                {
                    Dictionary<string, object> e = ents.ContainsKey(q) ? ents[q] as Dictionary<string, object> : null;
                    if (e == null || !e.ContainsKey("labels")) continue;
                    Dictionary<string, object> labs = e["labels"] as Dictionary<string, object>;
                    if (labs == null || !labs.ContainsKey("en")) continue;
                    Dictionary<string, object> lv = labs["en"] as Dictionary<string, object>;
                    if (lv == null) continue;
                    string val = Str(lv, "value");
                    if (!string.IsNullOrEmpty(val)) r[q] = val;
                }
            }
            catch { }
            return r;
        }

        static List<string> Siblings(string seriesQ, string selfTitle, string dbgKey)
        {
            List<string> r = new List<string>();
            try
            {
                string query = "SELECT DISTINCT ?l WHERE { ?i wdt:P179 wd:" + seriesQ +
                    ". ?i rdfs:label ?l. FILTER(LANG(?l)=\"en\") } LIMIT 14";
                string json = HttpGetText("https://query.wikidata.org/sparql?format=json&query=" +
                    Uri.EscapeDataString(query));
                object o = JsonParse(json);
                Dictionary<string, object> d = o as Dictionary<string, object>;
                if (d == null) return r;
                Dictionary<string, object> res = d.ContainsKey("results") ? d["results"] as Dictionary<string, object> : null;
                if (res == null) return r;
                object[] binds = res.ContainsKey("bindings") ? res["bindings"] as object[] : null;
                if (binds == null) return r;
                string selfCmp = NormBasic(selfTitle);
                foreach (object bo in binds)
                {
                    Dictionary<string, object> b = bo as Dictionary<string, object>;
                    if (b == null || !b.ContainsKey("l")) continue;
                    Dictionary<string, object> lv = b["l"] as Dictionary<string, object>;
                    if (lv == null) continue;
                    string label = Str(lv, "value");
                    if (string.IsNullOrEmpty(label)) continue;
                    // "Persona 3 (video game)" -> "Persona 3"
                    string clean = Regex.Replace(label, @"\s*\([^)]*\)\s*", " ").Trim();
                    if (clean.Length < 2) continue;
                    if (NormBasic(clean) == selfCmp) continue;      // the game itself
                    bool dup = false;
                    foreach (string s in r)
                        if (NormBasic(s) == NormBasic(clean)) { dup = true; break; }
                    if (!dup) r.Add(clean);
                    if (r.Count >= 6) break;
                }
            }
            catch (Exception ex) { Dbg("[MUSIC] " + dbgKey + ": sibling lookup failed: " + ex.Message); }
            return r;
        }

        // ------------------------------------------------------------------
        // Candidate gate. A candidate is VALID only when album+title is not a
        // remix/cover/karaoke/etc, it is not a standalone single, AND it is
        // tied to the game by at least TWO of:
        //   (a) album name contains the game / a franchise sibling title
        //   (b) album or genre is soundtrack-like
        //   (c) artist matches the game's composer/developer/publisher
        // The track TITLE matching the game name alone is never sufficient.
        // ------------------------------------------------------------------

        const int CacheVersion = 2;

        static readonly string[] BadTokens = new string[]
            { "remix", "cover", "nightcore", "slowed", "karaoke", "tribute", "instrumental", "8d" };
        static readonly string[] BadPhrases = new string[]
            { "lofi", "lo fi", "sped up", "piano version", "inspired by", "made famous by" };
        static readonly string[] EditionTokens = new string[]
            { "remastered", "remaster", "definitive", "edition", "royal", "golden", "reload",
              "complete", "goty", "hd", "deluxe", "anniversary", "collection", "replanted",
              "classic" };
        static readonly string[] EditionPhrases = new string[] { "game of the year" };
        static readonly string[] SkipTitleTokens = new string[] { "intro", "menu", "credits", "loading", "jingle" };
        static readonly Dictionary<string, string> RomanDigits = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "i", "1" }, { "ii", "2" }, { "iii", "3" }, { "iv", "4" }, { "v", "5" },
            { "vi", "6" }, { "vii", "7" }, { "viii", "8" }, { "ix", "9" }, { "x", "10" },
            { "xi", "11" }, { "xii", "12" }, { "xiii", "13" }
        };

        /// <summary>"dark souls iii" -> "dark souls 3" so titles using roman
        /// numerals match OST albums written with digits (first token keeps
        /// as-is). Returns null when nothing changed.</summary>
        static string RomansToDigits(string norm)
        {
            if (string.IsNullOrEmpty(norm)) return null;
            string[] toks = norm.Split(' ');
            StringBuilder sb = new StringBuilder(norm.Length);
            bool changed = false;
            for (int i = 0; i < toks.Length; i++)
            {
                string m;
                if (i > 0 && RomanDigits.TryGetValue(toks[i], out m)) { sb.Append(m); changed = true; }
                else sb.Append(toks[i]);
                if (i < toks.Length - 1) sb.Append(' ');
            }
            return changed ? sb.ToString() : null;
        }

        /// <summary>lowercase, strip punctuation/diacritics, collapse spaces
        /// (comparison only).</summary>
        static string NormBasic(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string t;
            try { t = s.Normalize(NormalizationForm.FormD).ToLowerInvariant(); }
            catch { t = s.ToLowerInvariant(); }
            StringBuilder sb = new StringBuilder(t.Length);
            foreach (char ch in t)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsLetterOrDigit(ch)) sb.Append(ch);
                else sb.Append(' ');
            }
            StringBuilder r = new StringBuilder(sb.Length);
            bool prevSpace = false;
            foreach (char ch in sb.ToString())
            {
                if (ch == ' ') { if (!prevSpace) r.Append(' '); prevSpace = true; }
                else { r.Append(ch); prevSpace = false; }
            }
            return r.ToString().Trim();
        }

        /// <summary>NormBasic plus edition words removed ("Persona 3 Reload
        /// " -> "persona 3") so edition variants compare equal.</summary>
        static string NormForCompare(string s)
        {
            string t = NormBasic(s);
            if (t.Length == 0) return t;
            foreach (string p in EditionPhrases) t = t.Replace(p, " ");
            StringBuilder sb = new StringBuilder(t.Length);
            foreach (string tok in t.Split(' '))
            {
                if (tok.Length == 0) continue;
                bool edition = false;
                foreach (string e in EditionTokens) if (tok == e) { edition = true; break; }
                if (!edition) { sb.Append(tok); sb.Append(' '); }
            }
            return sb.ToString().Trim();
        }

        /// <summary>Edition words removed from an already-query-clean term
        /// ("Sekiro Shadows Die Twice GOTY Edition" -> "Sekiro Shadows Die
        /// Twice") - used for a retry tier when the full store name returns
        /// zero results.</summary>
        static string StripEditionWords(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string t = s.ToLowerInvariant();
            foreach (string p in EditionPhrases) t = t.Replace(p, " ");
            StringBuilder sb = new StringBuilder(t.Length);
            foreach (string tok in t.Split(' '))
            {
                if (tok.Length == 0) continue;
                bool edition = false;
                foreach (string e in EditionTokens) if (tok == e) { edition = true; break; }
                if (!edition) { sb.Append(tok); sb.Append(' '); }
            }
            return sb.ToString().Trim();
        }

        class Cand
        {
            public string Title, Artist, Album, Genre, Url, CoverUrl, AlbumId, CollectionType;
            public double Rank;
            public int Order;
            public bool IsDeezer;
            public bool Self;          // album names the game itself (not just a sibling)
            public string Sigs;
        }

        static bool IsBadType(string album, string title)
        {
            string hay = NormBasic(album + " " + title);
            if (hay.Length == 0) return false;
            foreach (string p in BadPhrases) if (hay.Contains(p)) return true;
            foreach (string tok in hay.Split(' '))
                foreach (string b in BadTokens)
                    if (tok == b) return true;
            return false;
        }

        static bool SoundtrackLike(string album, string genre)
        {
            string a = NormBasic(album);
            if (a.Length > 0 && Regex.IsMatch(a,
                @"\b(ost|original soundtrack|original game soundtrack|game soundtrack|score|music from)\b"))
                return true;
            string g = NormBasic(genre);
            if (g.Length == 0) return false;
            if (g == "soundtrack") return true;
            if (g.Contains("video game music")) return true;
            if (g.Contains("game soundtrack")) return true;
            return false;
        }

        static bool SkippableTitle(string title)
        {
            string t = NormBasic(title);
            foreach (string tok in t.Split(' '))
                foreach (string s in SkipTitleTokens)
                    if (tok == s) return true;
            return false;
        }

        /// <summary>Album names that mark an arrangement/cover COLLECTION
        /// rather than the game's own OST ("Go To Sleep: Persona 4/5 for Solo
        /// Piano", "Zelda & Chill", "Synthwave Arrangement"). Checked on the
        /// album name only - track titles legitimately contain these words on
        /// real soundtracks.</summary>
        static readonly string[] ArrangementTokens = new string[]
            { "piano", "violin", "acoustic", "celtic", "lullaby", "lullabies",
              "chill", "orchestral", "synthwave", "chiptune", "8bit", "8d",
              "reimagined", "jazz", "orchestra" };

        static bool IsArrangementAlbum(string album)
        {
            string a = NormBasic(album);
            if (a.Length == 0) return false;
            foreach (string tok in a.Split(' '))
                foreach (string b in ArrangementTokens)
                    if (tok == b) return true;
            return false;
        }

        // ------------------------------------------------------------------
        // One gated search run over the query tiers (no pooling: the first
        // tier that yields a valid candidate wins).
        //   Deezer: "{title} original soundtrack" / "{title} OST" /
        //           "{title} {composer}" / "{sibling} OST"
        //   iTunes: the same tiers (entity=song), same gate
        // ------------------------------------------------------------------

        class SearchRun
        {
            readonly string _key, _term, _termCore, _gameCmp, _gameCmpAlt;
            readonly MusicHints _h;
            readonly List<string> _sibCmps;
            readonly string[] _hintCmps;
            readonly Dictionary<string, string> _genreCache = new Dictionary<string, string>();
            public string Source;

            public SearchRun(string key, string term, MusicHints h)
            {
                _key = key;
                _term = QueryTerm(term ?? "");
                _termCore = StripEditionWords(_term);
                _h = h;
                _gameCmp = NormForCompare(term);
                _gameCmpAlt = RomansToDigits(_gameCmp);
                _sibCmps = new List<string>();
                if (h != null && h.Siblings != null)
                    foreach (string s in h.Siblings)
                    {
                        string c = NormForCompare(s);
                        if (c.Length >= 3) _sibCmps.Add(c);
                    }
                List<string> hn = new List<string>();
                if (h != null)
                {
                    if (!string.IsNullOrEmpty(h.Composer)) hn.Add(NormBasic(h.Composer));
                    if (!string.IsNullOrEmpty(h.Developer)) hn.Add(NormBasic(h.Developer));
                    if (!string.IsNullOrEmpty(h.Publisher)) hn.Add(NormBasic(h.Publisher));
                }
                _hintCmps = hn.ToArray();
            }

            public TrackInfo Run()
            {
                List<string> tiers = Tiers();
                TrackInfo t = Pass(true, tiers);
                if (t != null) { Source = "deezer"; return t; }
                t = Pass(false, tiers);
                if (t != null) { Source = "itunes"; return t; }
                t = ArtistTier();
                if (t != null) { Source = "artist"; return t; }
                return null;
            }

            // --------------------------------------------------------------
            // Artist tier: many games ARE the artist on streaming (Riot
            // releases VALORANT songs under the artist "VALORANT" on albums
            // like "VALORANT Sounds, Vol. 1" that keyword search buries under
            // singles). Search the artist by the game name, gate-scan their
            // top tracks. Same relevance gate as everything else.
            // --------------------------------------------------------------
            TrackInfo ArtistTier()
            {
                string q = _termCore.Length > 0 ? _termCore : _term;
                if (q.Length < 3) return null;
                TrackInfo t = DeezerArtistTier(q);
                if (t != null) { Source = "deezer-artist"; return t; }
                t = ItunesArtistTier(q);
                if (t != null) { Source = "itunes-artist"; return t; }
                return null;
            }

            TrackInfo DeezerArtistTier(string q)
            {
                try
                {
                    string json = HttpGetText("https://api.deezer.com/search/artist?q=" +
                        Uri.EscapeDataString(q) + "&limit=10");
                    object o = JsonParse(json);
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d == null) return null;
                    object[] data = d.ContainsKey("data") ? d["data"] as object[] : null;
                    if (data == null) return null;
                    string want = NormBasic(q).Replace(" ", "");
                    foreach (object ro in data)
                    {
                        Dictionary<string, object> e = ro as Dictionary<string, object>;
                        if (e == null) continue;
                        string name = NormBasic(Str(e, "name")).Replace(" ", "");
                        string id = Str(e, "id");
                        if (id == null || name.Length == 0 || name != want) continue;
                        Dbg("[MUSIC] " + _key + ": artist tier: deezer artist \"" +
                            Str(e, "name") + "\" #" + id);
                        string top = HttpGetText("https://api.deezer.com/artist/" + id + "/top?limit=50");
                        List<Cand> cands = DeezerTracksFromJson(top);
                        List<Cand> valid = new List<Cand>();
                        foreach (Cand c in cands)
                        {
                            string reason = GateReason(c);
                            if (reason == null) valid.Add(c);
                        }
                        Dbg("[MUSIC] " + _key + ": artist tier: " + cands.Count +
                            " candidates, " + valid.Count + " valid");
                        if (valid.Count == 0) return null;
                        Cand pick = PickDeezer(valid);
                        TrackInfo ti = new TrackInfo();
                        ti.Url = pick.Url;
                        ti.Title = pick.Title;
                        ti.Artist = pick.Artist;
                        ti.Album = pick.Album;
                        ti.CoverUrl = pick.CoverUrl;
                        Dbg("[MUSIC] " + _key + ":   pick \"" + pick.Title + "\" - " +
                            (pick.Artist ?? "?") + " | album \"" + (pick.Album ?? "?") +
                            "\" | signals " + pick.Sigs);
                        return ti;
                    }
                }
                catch (Exception ex) { Dbg("[MUSIC] " + _key + ": deezer artist tier failed: " + ex.Message); }
                return null;
            }

            TrackInfo ItunesArtistTier(string q)
            {
                try
                {
                    string json = HttpGetText("https://itunes.apple.com/search?term=" +
                        Uri.EscapeDataString(q) + "&media=music&entity=musicArtist&limit=10");
                    object o = JsonParse(json);
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d == null) return null;
                    object[] res = d.ContainsKey("results") ? d["results"] as object[] : null;
                    if (res == null) return null;
                    string want = NormBasic(q).Replace(" ", "");
                    foreach (object ro in res)
                    {
                        Dictionary<string, object> e = ro as Dictionary<string, object>;
                        if (e == null) continue;
                        string name = NormBasic(Str(e, "artistName")).Replace(" ", "");
                        object aid;
                        if (!e.TryGetValue("artistId", out aid) || aid == null) continue;
                        if (name.Length == 0 || name != want) continue;
                        Dbg("[MUSIC] " + _key + ": artist tier: itunes artist \"" +
                            Str(e, "artistName") + "\" #" + aid);
                        string songs = HttpGetText("https://itunes.apple.com/lookup?id=" + aid +
                            "&entity=song&limit=50");
                        List<Cand> cands = ItunesCandsFromJson(songs);
                        List<Cand> valid = new List<Cand>();
                        foreach (Cand c in cands)
                        {
                            string reason = GateReason(c);
                            if (reason == null) valid.Add(c);
                        }
                        Dbg("[MUSIC] " + _key + ": artist tier: " + cands.Count +
                            " candidates, " + valid.Count + " valid");
                        if (valid.Count == 0) return null;
                        Cand pick = PickItunes(valid);
                        TrackInfo ti = new TrackInfo();
                        ti.Url = pick.Url;
                        ti.Title = pick.Title;
                        ti.Artist = pick.Artist;
                        ti.Album = pick.Album;
                        ti.CoverUrl = pick.CoverUrl;
                        Dbg("[MUSIC] " + _key + ":   pick \"" + pick.Title + "\" - " +
                            (pick.Artist ?? "?") + " | album \"" + (pick.Album ?? "?") +
                            "\" | signals " + pick.Sigs);
                        return ti;
                    }
                }
                catch (Exception ex) { Dbg("[MUSIC] " + _key + ": itunes artist tier failed: " + ex.Message); }
                return null;
            }

            List<string> Tiers()
            {
                List<string> t = new List<string>();
                if (_term.Length > 0)
                {
                    t.Add(_term + " original soundtrack");
                    t.Add(_term + " OST");
                    // store titles carry edition suffixes ("GOTY Edition",
                    // "REMASTERED", "Classic Edition") that make both music
                    // APIs return zero results; retry with them stripped
                    if (_termCore.Length > 0 && !_termCore.Equals(_term, StringComparison.OrdinalIgnoreCase))
                    {
                        t.Add(_termCore + " original soundtrack");
                        t.Add(_termCore + " OST");
                    }
                    if (_h != null && !string.IsNullOrEmpty(_h.Composer))
                        t.Add(_term + " " + _h.Composer);
                    if (_h != null && _h.Siblings != null)
                        for (int i = 0; i < _h.Siblings.Count && i < 4; i++)
                            t.Add(_h.Siblings[i] + " OST");
                }
                List<string> u = new List<string>();
                foreach (string q in t)
                {
                    if (q.Trim().Length == 0) continue;
                    bool dup = false;
                    foreach (string x in u)
                        if (x.Equals(q.Trim(), StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                    if (!dup) u.Add(q.Trim());
                }
                return u;
            }

            TrackInfo Pass(bool deezer, List<string> tiers)
            {
                foreach (string tier in tiers)
                {
                    List<Cand> cands = deezer ? DeezerCands(tier) : ItunesCands(tier);
                    Dbg("[MUSIC] " + _key + ": " + (deezer ? "deezer" : "itunes") +
                        " tier \"" + tier + "\": " + cands.Count + " candidates");
                    List<Cand> valid = new List<Cand>();
                    int rejected = 0;
                    foreach (Cand c in cands)
                    {
                        string reason = GateReason(c);
                        if (reason == null) valid.Add(c);
                        else
                        {
                            rejected++;
                            if (rejected <= 8)
                                Dbg("[MUSIC] " + _key + ":   reject \"" + (c.Title ?? "?") +
                                    "\" [" + (c.Album ?? "?") + "] - " + reason);
                        }
                    }
                    if (rejected > 8)
                        Dbg("[MUSIC] " + _key + ":   ... and " + (rejected - 8) + " more rejected");
                    if (valid.Count == 0) continue;
                    Cand pick = deezer ? PickDeezer(valid) : PickItunes(valid);
                    TrackInfo ti = new TrackInfo();
                    ti.Url = pick.Url;
                    ti.Title = pick.Title;
                    ti.Artist = pick.Artist;
                    ti.Album = pick.Album;
                    ti.CoverUrl = pick.CoverUrl;
                    Dbg("[MUSIC] " + _key + ":   pick \"" + pick.Title + "\" - " + (pick.Artist ?? "?") +
                        " | album \"" + (pick.Album ?? "?") + "\" | signals " + pick.Sigs +
                        (deezer ? " | rank " + pick.Rank : ""));
                    return ti;
                }
                return null;
            }

            /// <summary>null = valid (Sigs filled in), otherwise the rejection reason.</summary>
            string GateReason(Cand c)
            {
                c.Sigs = "";
                if (string.IsNullOrEmpty(c.Url)) return "no preview url";
                if (IsBadType(c.Album, c.Title)) return "bad type (remix/cover/karaoke/...)";
                if (IsArrangementAlbum(c.Album)) return "arrangement album (piano/violin/chill/...)";
                bool stLike = SoundtrackLike(c.Album, c.Genre);
                bool single = false;
                if (c.CollectionType != null &&
                    c.CollectionType.ToLowerInvariant().Contains("single")) single = true;
                string alC = NormForCompare(c.Album);
                string tiC = NormForCompare(c.Title);
                if (alC.Length > 0 && alC == tiC) single = true;
                // "Exploration Theme (from "Sekiro...") - Single": the album
                // name carries a single marker even when it names the track
                if (alC.EndsWith(" single", StringComparison.Ordinal)) single = true;
                // Official single releases: the artist is the game's
                // composer/developer/publisher, or the act named after the
                // game itself (Riot releases VALORANT songs as artist
                // "VALORANT"). Cover artists self-label genre "Soundtrack",
                // so this artist tie is what makes a single trustworthy.
                if (single && (ArtistIsHint(c.Artist) || ArtistNamesGame(c.Artist)))
                {
                    c.Sigs = "official single";
                    return null;
                }
                if (single) return "standalone single (artist not tied to the game)";
                int n = 0;
                string s = "";
                if (AlbumSelf(alC)) { n++; s += "a"; c.Self = true; }
                if (ArtistNamesGame(c.Artist)) { n++; s += "a(artist)"; }
                if (stLike) { n++; s += "b"; }
                if (ArtistIsHint(c.Artist)) { n++; s += "c"; }
                // last resort: fetch the album's genre once (deezer) - it can
                // supply signal (b) when only one signal is present so far
                if (n < 2 && !stLike && c.IsDeezer && c.AlbumId != null)
                {
                    string g = AlbumGenre(c.AlbumId);
                    if (SoundtrackLike(null, g)) { n++; s += "b(genre)"; }
                }
                if (n < 2) return "only " + n + " signal(s) [" + (s.Length == 0 ? "none" : s) + "]";
                c.Sigs = s;
                return null;
            }

            bool AlbumNamesGame(string albumCmp)
            {
                if (AlbumSelf(albumCmp)) return true;
                string aNS = albumCmp.Replace(" ", "");
                foreach (string sc in _sibCmps)
                {
                    if (albumCmp.Contains(sc)) return true;
                    string alt = RomansToDigits(sc);
                    if (alt != null && albumCmp.Contains(alt)) return true;
                    if (aNS.Contains(sc.Replace(" ", ""))) return true;
                }
                return false;
            }

            /// <summary>Signal (a) via the GAME title itself (not a sibling):
            /// the picker prefers these - a sibling album is franchise music,
            /// the game's own album is the real thing.</summary>
            bool AlbumSelf(string albumCmp)
            {
                if (albumCmp.Length == 0) return false;
                if (_gameCmp.Length >= 3 &&
                    (albumCmp.Contains(_gameCmp) ||
                     (_gameCmpAlt != null && albumCmp.Contains(_gameCmpAlt)))) return true;
                // spacing variant: "Mouth washing" (label) vs the album
                // "Mouthwashing (Original Soundtrack)"
                string aNS = albumCmp.Replace(" ", "");
                if (aNS != albumCmp && _gameCmp.Length >= 3 &&
                    (aNS.Contains(_gameCmp.Replace(" ", "")) ||
                     (_gameCmpAlt != null && aNS.Contains(_gameCmpAlt.Replace(" ", ""))))) return true;
                return false;
            }

            bool ArtistIsHint(string artist)
            {
                string a = NormBasic(artist);
                if (a.Length == 0) return false;
                foreach (string hc in _hintCmps)
                {
                    if (hc.Length < 3) continue;
                    if (a.Contains(hc) || hc.Contains(a)) return true;
                }
                return false;
            }

            /// <summary>The act itself is named after the game ("VALORANT"
            /// releasing Die For You / Ticking Away) - official game music.</summary>
            bool ArtistNamesGame(string artist)
            {
                string a = NormBasic(artist);
                if (a.Length == 0 || _gameCmp.Length < 3) return false;
                if (a.Contains(_gameCmp) ||
                    (_gameCmpAlt != null && a.Contains(_gameCmpAlt))) return true;
                return a.Replace(" ", "").Contains(_gameCmp.Replace(" ", ""));
            }

            string AlbumGenre(string albumId)
            {
                string g;
                if (_genreCache.TryGetValue(albumId, out g)) return g;
                g = null;
                try
                {
                    string json = HttpGetText("https://api.deezer.com/album/" + albumId);
                    object o = JsonParse(json);
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d != null)
                    {
                        Dictionary<string, object> gen = d.ContainsKey("genres") ? d["genres"] as Dictionary<string, object> : null;
                        if (gen != null)
                        {
                            object[] gd = gen.ContainsKey("data") ? gen["data"] as object[] : null;
                            if (gd != null && gd.Length > 0)
                            {
                                Dictionary<string, object> g0 = gd[0] as Dictionary<string, object>;
                                if (g0 != null) g = Str(g0, "name");
                            }
                        }
                    }
                }
                catch { }
                _genreCache[albumId] = g;
                return g;
            }

            static Cand PickDeezer(List<Cand> valid)
            {
                Cand best = valid[0];
                foreach (Cand c in valid)
                {
                    if (c.Self && !best.Self) { best = c; continue; }
                    if (c.Self != best.Self) continue;
                    if (c.Rank > best.Rank) best = c;
                }
                return best;
            }

            static Cand PickItunes(List<Cand> valid)
            {
                // first track of the soundtrack album, skipping menu/intro/
                // credits/loading/jingle-type tracks. Priority: soundtrack
                // albums first (beats look-alike artists sharing the game's
                // name), then albums that name the game, then anything else.
                foreach (int pri in new int[] { 0, 1, 2 })
                {
                    foreach (Cand c in valid)
                    {
                        if (pri == 0 && !(SoundtrackLike(c.Album, c.Genre) && !SkippableTitle(c.Title))) continue;
                        if (pri == 1 && !(!SoundtrackLike(c.Album, c.Genre) && c.Self && !SkippableTitle(c.Title))) continue;
                        if (pri == 2 && !(!SoundtrackLike(c.Album, c.Genre) && !c.Self && !SkippableTitle(c.Title))) continue;
                        return c;
                    }
                }
                return valid[0];
            }
        }

        static List<Cand> DeezerCands(string query)
        {
            List<Cand> list = new List<Cand>();
            try
            {
                return DeezerTracksFromJson(HttpGetText("https://api.deezer.com/search?q=" +
                    Uri.EscapeDataString(query) + "&limit=25"));
            }
            catch (Exception ex) { Dbg("[MUSIC] deezer \"" + query + "\" failed: " + ex.Message); }
            return list;
        }

        /// <summary>Parses any Deezer response whose data[] items are track
        /// objects (search, artist top). Same shape everywhere.</summary>
        static List<Cand> DeezerTracksFromJson(string json)
        {
            List<Cand> list = new List<Cand>();
            object o = JsonParse(json);
            Dictionary<string, object> d = o as Dictionary<string, object>;
            if (d == null) return list;
            object[] data = d.ContainsKey("data") ? d["data"] as object[] : null;
            if (data == null) return list;
            foreach (object ro in data)
            {
                Dictionary<string, object> e = ro as Dictionary<string, object>;
                if (e == null) continue;
                string url = Str(e, "preview");
                if (string.IsNullOrEmpty(url)) continue;
                string title = Str(e, "title");
                if (string.IsNullOrEmpty(title)) continue;   // nothing to display
                Cand c = new Cand();
                c.Url = url;
                c.Title = title;
                Dictionary<string, object> ar = e.ContainsKey("artist") ? e["artist"] as Dictionary<string, object> : null;
                if (ar != null) c.Artist = Str(ar, "name");
                Dictionary<string, object> al = e.ContainsKey("album") ? e["album"] as Dictionary<string, object> : null;
                if (al != null)
                {
                    c.Album = Str(al, "title");
                    object aid;
                    if (al.TryGetValue("id", out aid) && aid != null) c.AlbumId = aid.ToString();
                    c.CoverUrl = Str(al, "cover_medium");
                }
                try
                {
                    if (e.ContainsKey("rank") && e["rank"] != null)
                        c.Rank = Convert.ToDouble(e["rank"]);
                }
                catch { }
                c.IsDeezer = true;
                list.Add(c);
            }
            return list;
        }

        static List<Cand> ItunesCands(string query)
        {
            List<Cand> list = new List<Cand>();
            try
            {
                return ItunesCandsFromJson(HttpGetText("https://itunes.apple.com/search?term=" +
                    Uri.EscapeDataString(query) + "&media=music&entity=song&limit=25"));
            }
            catch (Exception ex) { Dbg("[MUSIC] itunes \"" + query + "\" failed: " + ex.Message); }
            return list;
        }

        /// <summary>Parses any iTunes response with results[] song objects
        /// (search, artist lookup). Same shape everywhere.</summary>
        static List<Cand> ItunesCandsFromJson(string json)
        {
            List<Cand> list = new List<Cand>();
            object o = JsonParse(json);
            Dictionary<string, object> d = o as Dictionary<string, object>;
            if (d == null) return list;
            object[] res = d.ContainsKey("results") ? d["results"] as object[] : null;
            if (res == null) return list;
            int order = 0;
            foreach (object ro in res)
            {
                Dictionary<string, object> e = ro as Dictionary<string, object>;
                if (e == null) continue;
                string url = Str(e, "previewUrl");
                if (string.IsNullOrEmpty(url)) continue;
                string title = Str(e, "trackName");
                if (string.IsNullOrEmpty(title)) continue;   // nothing to display
                Cand c = new Cand();
                c.Url = url;
                c.Title = title;
                c.Artist = Str(e, "artistName");
                c.Album = Str(e, "collectionName");
                c.Genre = Str(e, "primaryGenreName");
                c.CollectionType = Str(e, "collectionType");
                c.CoverUrl = Str(e, "artworkUrl100");
                c.Order = order++;
                list.Add(c);
            }
            return list;
        }

        static object JsonParse(string json)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = int.MaxValue;
            return js.DeserializeObject(json);
        }

        // ------------------------------------------------------------------
        // Acceptance/diagnostic mode: RadialLauncher.exe --music-test "A;B;C"
        // runs the real pipeline per game (cache-aware) and writes a summary
        // to %TEMP%\opencode\music-test-summary.txt plus full detail to
        // Game Groups\_music_debug.log. --music-debug just enables the log
        // during normal use.
        // ------------------------------------------------------------------

        public static void RunMusicTest(string list)
        {
            Debug = true;
            Dbg("==== music test: " + list + " ====");
            NowPlaying np = new NowPlaying(Dispatcher.CurrentDispatcher);
            StringBuilder sum = new StringBuilder();
            foreach (string part in list.Split(';'))
            {
                string key = part.Trim();
                if (key.Length == 0) continue;
                try { np.MusicTestOne(key, sum); }
                catch (Exception ex) { sum.AppendLine(key + " => ERROR " + ex.Message); }
                System.Threading.Thread.Sleep(1200);   // be polite to wikidata
            }
            string sp = Path.Combine(Path.GetTempPath(), "opencode", "music-test-summary.txt");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(sp));
                File.WriteAllText(sp, sum.ToString());
            }
            catch { }
            Dbg("==== music test done ====");
            Environment.Exit(0);
        }

        public void MusicTestOne(string key, StringBuilder sum)
        {
            if (IsMiss(key))
            {
                Dbg("[MUSIC] " + key + ": cache hit (no network)");
                MusicCacheEntry ce = CachedEntry(key);
                sum.AppendLine(key + " => cache: " +
                    (ce != null && ce.Found ? "\"" + ce.Track.Title + "\"" : "no match (negative)"));
                return;
            }
            MusicCacheEntry e = SearchOne(key);
            lock (_lock) { _cache[key] = e; }
            SaveCache();
            sum.AppendLine(key + " => " + (e.Found
                ? "\"" + e.Track.Title + "\" | " + (e.Track.Artist ?? "?") +
                  " | album \"" + (e.Track.Album ?? "?") + "\" | " + (e.Source ?? "?")
                : "NO MATCH (no player shown)"));
        }

        static string Str(Dictionary<string, object> d, string k)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return null;
            string s = d[k].ToString();
            return s.Length == 0 ? null : s;
        }

        // ------------------------------------------------------------------
        // Persistence (cache = metadata/cover only, never audio)
        // ------------------------------------------------------------------

        void LoadSettings()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return;
                object o = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(SettingsPath));
                Dictionary<string, object> d = o as Dictionary<string, object>;
                if (d == null) return;
                if (d.ContainsKey("musicOn")) Enabled = Convert.ToBoolean(d["musicOn"]);
                if (d.ContainsKey("musicVol")) { try { Vol = Convert.ToDouble(d["musicVol"]); } catch { } }
                Vol = Math.Max(0.0, Math.Min(1.0, Vol));
            }
            catch { }
        }

        void SaveSettings()
        {
            try
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["musicOn"] = Enabled;
                d["musicVol"] = Vol;
                File.WriteAllText(SettingsPath, new JavaScriptSerializer().Serialize(d));
            }
            catch { }
        }

        void LoadCache()
        {
            _cache = new Dictionary<string, MusicCacheEntry>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(CachePath)) return;
                object o = JsonParse(File.ReadAllText(CachePath));
                Dictionary<string, object> d = o as Dictionary<string, object>;
                if (d == null) return;
                int ver = 0;
                try { if (d.ContainsKey("_v") && d["_v"] != null) ver = Convert.ToInt32(d["_v"]); } catch { }
                if (ver != CacheVersion)
                {
                    // one-time invalidation: old entries came from the old
                    // popularity-only picker (bad matches included)
                    Dbg("[MUSIC] cache version " + ver + " != " + CacheVersion +
                        ": all existing music entries invalidated (re-search on demand)");
                    return;
                }
                foreach (KeyValuePair<string, object> p in d)
                {
                    if (p.Key.StartsWith("_", StringComparison.Ordinal)) continue;
                    Dictionary<string, object> e = p.Value as Dictionary<string, object>;
                    if (e == null) continue;
                    MusicCacheEntry ce = new MusicCacheEntry();
                    try { if (e.ContainsKey("found") && e["found"] != null) ce.Found = Convert.ToBoolean(e["found"]); }
                    catch { }
                    ce.WhenUtc = Str(e, "when");
                    ce.Source = Str(e, "source");
                    ce.Term = Str(e, "title");
                    ce.Hints = HintsFromJson(e.ContainsKey("hints") ? e["hints"] as Dictionary<string, object> : null);
                    if (ce.Found)
                    {
                        Dictionary<string, object> tr = e.ContainsKey("track") ? e["track"] as Dictionary<string, object> : null;
                        if (tr == null) ce.Found = false;
                        else
                        {
                            TrackInfo ti = new TrackInfo();
                            ti.Url = Str(tr, "url");
                            ti.Title = Str(tr, "title");
                            ti.Artist = Str(tr, "artist");
                            ti.Album = Str(tr, "album");
                            ti.CoverPath = Str(tr, "cover");
                            if (string.IsNullOrEmpty(ti.Url)) { ce.Found = false; ce.Track = null; }
                            else ce.Track = ti;
                        }
                    }
                    _cache[p.Key] = ce;
                    // seed the in-memory hints cache so warm sessions don't
                    // re-hit Wikidata
                    if (ce.Hints != null && !string.IsNullOrEmpty(ce.Term))
                        lock (_hintLock)
                        {
                            string hn = Config.NormalizeKey(ce.Term);
                            if (!_hintCache.ContainsKey(hn)) _hintCache[hn] = ce.Hints;
                        }
                }
            }
            catch { }
        }

        void SaveCache()
        {
            try
            {
                Dictionary<string, object> outd = new Dictionary<string, object>();
                outd["_v"] = CacheVersion;
                lock (_lock)
                {
                    foreach (KeyValuePair<string, MusicCacheEntry> p in _cache)
                    {
                        Dictionary<string, object> e = new Dictionary<string, object>();
                        e["found"] = p.Value.Found;
                        e["when"] = p.Value.WhenUtc;
                        if (p.Value.Source != null) e["source"] = p.Value.Source;
                        if (p.Value.Term != null) e["title"] = p.Value.Term;
                        if (p.Value.Hints != null) e["hints"] = HintsToJson(p.Value.Hints);
                        if (p.Value.Found && p.Value.Track != null)
                        {
                            Dictionary<string, object> tr = new Dictionary<string, object>();
                            tr["url"] = p.Value.Track.Url;
                            tr["title"] = p.Value.Track.Title;
                            tr["artist"] = p.Value.Track.Artist;
                            tr["album"] = p.Value.Track.Album;
                            tr["cover"] = p.Value.Track.CoverPath;
                            e["track"] = tr;
                        }
                        outd[p.Key] = e;
                    }
                }
                File.WriteAllText(CachePath, new JavaScriptSerializer().Serialize(outd));
            }
            catch { }
        }

        static Dictionary<string, object> HintsToJson(MusicHints h)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            if (h.Qid != null) d["qid"] = h.Qid;
            if (h.Composer != null) d["c"] = h.Composer;
            if (h.Developer != null) d["d"] = h.Developer;
            if (h.Publisher != null) d["p"] = h.Publisher;
            if (h.Siblings != null && h.Siblings.Count > 0) d["s"] = h.Siblings.ToArray();
            return d;
        }

        static MusicHints HintsFromJson(Dictionary<string, object> d)
        {
            if (d == null) return null;
            MusicHints h = new MusicHints();
            h.Qid = Str(d, "qid");
            h.Composer = Str(d, "c");
            h.Developer = Str(d, "d");
            h.Publisher = Str(d, "p");
            object[] s = d.ContainsKey("s") ? d["s"] as object[] : null;
            if (s != null && s.Length > 0)
            {
                h.Siblings = new List<string>();
                foreach (object o in s)
                    if (o != null && o.ToString().Length > 0) h.Siblings.Add(o.ToString());
            }
            return (h.Qid != null || h.Composer != null || h.Developer != null ||
                    h.Publisher != null || h.Siblings != null) ? h : null;
        }

        // ------------------------------------------------------------------
        // HTTP (TLS 1.2 forced - same as the meta pipeline)
        // ------------------------------------------------------------------

        static void ForceTls()
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; } catch { }
        }

        static string HttpGetText(string url)
        {
            ForceTls();
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
            r.Timeout = 8000;
            r.ReadWriteTimeout = 8000;
            r.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
            using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return sr.ReadToEnd();
        }

        static byte[] HttpGetBytes(string url)
        {
            ForceTls();
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
            r.Timeout = 8000;
            r.ReadWriteTimeout = 8000;
            r.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
            using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse())
            using (MemoryStream ms = new MemoryStream())
            {
                resp.GetResponseStream().CopyTo(ms);
                return ms.ToArray();
            }
        }

        static double Clamp01(double v) { return v < 0 ? 0 : (v > 1 ? 1 : v); }
    }
}
