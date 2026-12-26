using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RadialLauncher
{
    /// <summary>
    /// Custom-drawn radial wheel: center circle with the group name/icon,
    /// slices around it for each launchable item. Selection is by cursor
    /// angle from the center, not exact pixel position.
    /// </summary>
    public class WheelView : FrameworkElement
    {
        // Layout (DIPs) — driven by Theme Studio (theme.json)
        static double CenterRadius = 82;   // center circle
        static double InnerRadius = 92;    // ring inner edge
        static double DeadZone = 79;
        static double TileSizeBase = 50;
        static double AnimSpeed = 1;
        static double OpenEaseEx = 3;
        static double FontScale = 1;
        static string ThemeFont = "Segoe UI";

        GroupConfig _group;
        List<ItemConfig> _items;
        ImageSource[] _icons;
        ImageSource[][] _frIcons;          // franchise child icons per item
        int[] _frCount;                    // franchise child count per item
        ImageSource _groupIcon;
        double[] _hoverA;                 // smoothed hover 0..1 per slice
        int _targetHover = -1;

        string _centerMode;               // null | "gamble" | "back"
        int _subPT; int _subIT;           // popup hover target (parent idx / child idx)
        int _subPC; int _subIC;           // popup hover currently lit
        double _subA;                     // smoothed popup hover 0..1

        // Living covers: hovered game artwork in the centre + adaptive accent
        BitmapSource _art;
        int _artFor = -1;
        int _artSubFor = -1;
        Color _artAccent = Colors.Transparent;
        Color _groupAccent;

        // spinning hover slice
        double _spinAngle = 0;
        double _spinA = 0;
        int _lastHoverTarget = -1;
        int _lastSubHover = -1;
        volatile bool _artBusy;
        double _infoT;                    // "Living Covers" card fade
        bool _listening;                  // push-to-talk glow

        // hero disc restyle (art-filled wheel + preview card). Drawing only, no logic.
        // HeroDisc = false brings the previous annulus / tile look back.
        static bool HeroDisc = true;
        static bool HeroCenterArt = false;     // true: hovered cover also fills the centre circle
        static readonly Color HeroPurple = Color.FromRgb(0x8B, 0x5C, 0xF6);
        static readonly Dictionary<string, BitmapSource> _hiArt =
            new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
        ImageSource[] _sliceArt;               // cover art per slice (null = none downloaded)

        // sci-fi preview card: interaction + trailer preview
        public string CardHover;               // "" | launch | fav | menu | external | play | vstop
        public bool CardMenuOpen;              // "..." popup open
        bool _cardVisible;                     // card on screen this frame
        int _pinnedChild = -1;                 // franchise child pinned to the card
        int _pinParent = -1;                   // parent slice of the pinned child
        double _cardGrace;                     // grace period keeping card alive during wheel->card transit
        int _lastHoverForCard = -1;               // last valid hover, used for fade-out rendering
        string _cardKey;                       // item label the card + button rects belong to
        Rect _cardRect;
        Rect _btnLaunch, _btnFav, _btnMenu, _btnExt, _btnPlay, _btnStop, _menuRect, _menuRect2, _btnMusic, _btnVol;
        NowPlaying _music;                     // game soundtrack previews (streamed)
        static readonly Typeface _cardTitle = new Typeface(new FontFamily(ThemeFont),
            FontStyles.Italic, FontWeights.SemiBold, FontStretches.Normal);
        // trailer streamed from the Steam CDN inside the hero media area:
        // the HLS playlist is stitched once into a local mp4, then played
        System.Windows.Media.MediaPlayer _video;
        bool _videoOn;
        string _videoFor;
        volatile string _videoDlFor;      // trailer currently downloading
        double _videoDlPct;               // 0..100 (approximate read is fine)
        volatile bool _videoDlCancel;

        // hero-UI restyle: background art, chrome buttons, hub group panel
        BitmapSource _bg;                 // user-supplied background image (Background folder)
        bool _bgTried;

        // PlayStation-style: fullscreen backdrop follows the hovered game (crossfade)
        static readonly Dictionary<string, BitmapSource> _wideArt =
            new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
        BitmapSource _bgHero;             // art of the hovered game (null = use _bg)
        BitmapSource _bgHeroPrev;         // previous backdrop, fading out
        double _bgFade;                   // 0..1 crossfade into _bgHero

        int[] _hubCount;                  // games inside each hub group slice
        Dictionary<string, GroupConfig> _subCache =
            new Dictionary<string, GroupConfig>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, BitmapSource> _thumbCache =
            new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

        double _outer = 240;
        int _pageCount = 1;
        int _page = 0;
        double _slicePad = 1.6;           // degrees of gap between slices

        double _openT;
        double _closeT;
        bool _closing;
        double _centerHover;

        Color _accent = Color.FromRgb(0xFF, 0x7A, 0x2E);
        Color _accentBright;
        Typeface _typeFace;
        Typeface _typeFaceSmall;
        double _ppd = 1;

        // theme knobs
        bool _vivid;
        Color _baseFillIn, _baseFillOut, _hoverFillIn, _hoverFillOut;
        Color _sliceStroke, _hoverStroke, _centerIn, _centerOut, _centerStroke;
        double _sliceStrokeW = 1, _glowK = 1, _ringAlpha = 30, _bloomK = 1, _plateA = 120, _capsuleA = 120;
        double _accentHue;
        bool _glitch;
        int _frame;
        double _burstT = 0;   // red lightning on launch
        bool _ppdReady;

        public Point Center = new Point(0, 0);
        public Rect AvoidRect;                 // floating card panel; hero preview must not sit under it
        public bool CenterHover;
        public int ChromeHover;                 // 0 none, 1 min, 2 max, 3 close

        /// <summary>Worst-case wheel radius, used for on-screen clamping.
        /// Extra room so franchise pop-out slices fit beyond the wheel edge.</summary>
        public double OuterMax = 396;

        public WheelView()
        {
            ApplyUITheme();
            _slicePad = Config.UITheme.Cur.SlicePad;
            ClipToBounds = false;
            _typeFace = new Typeface(new FontFamily(ThemeFont), FontStyles.Normal,
                FontWeights.SemiBold, FontStretches.Normal);
            _typeFaceSmall = new Typeface(new FontFamily(ThemeFont), FontStyles.Normal,
                FontWeights.Normal, FontStretches.Normal);
            _music = new NowPlaying(Dispatcher);
        }

        /// <summary>Pull geometry/style knobs from the Theme Studio export.</summary>
        static void ApplyUITheme()
        {
            Config.UITheme u = Config.UITheme.Cur;
            CenterRadius = Clamp(u.CenterRadius, 60, 120);
            InnerRadius = CenterRadius + Clamp(u.InnerGap, 0, 44);
            DeadZone = CenterRadius * 0.96;
            TileSizeBase = Clamp(u.TileSize, 34, 72);
            AnimSpeed = Clamp(u.AnimSpeed, 0.4, 3);
            OpenEaseEx = u.OpenEase;
            FontScale = Clamp(u.FontScale, 0.75, 1.6);
            ThemeFont = string.IsNullOrEmpty(u.FontFamily) ? "Segoe UI" : u.FontFamily;
        }

        // ------------------------------------------------------------------
        // Setup
        // ------------------------------------------------------------------
        public void Setup(GroupConfig group, int pageCount)
        {
            _group = group;
            _pageCount = Math.Max(1, pageCount);
            _accent = Config.AccentColor(group == null ? null : group.Accent);
            if (HeroDisc)
            {
                // wheels still on the stock orange accent take the mock-up violet;
                // any accent you chose per group / in Theme Studio is respected
                string ga = group == null ? null : group.Accent;
                if (string.IsNullOrEmpty(ga) || ga.Equals("#FF7A2E", StringComparison.OrdinalIgnoreCase))
                    _accent = HeroPurple;
            }
            _groupAccent = _accent;
            if (!string.IsNullOrEmpty(Config.UITheme.Cur.Accent))
                _accent = Config.AccentColor(Config.UITheme.Cur.Accent);
            byte r = _accent.R, g = _accent.G, b = _accent.B;
            _accentBright = Color.FromRgb(
                (byte)(r + (255 - r) * 30 / 100),
                (byte)(g + (255 - g) * 30 / 100),
                (byte)(b + (255 - b) * 30 / 100));
            _accentHue = HueDeg(_accent);
            ApplyTheme(group == null ? null : group.Theme);
            _centerMode = group == null ? null : (group.Center ?? "").Trim().ToLowerInvariant();
            if (_centerMode == "") _centerMode = null;
            if (group != null) _groupIcon = Icons.Get(group.IconPath);
        }

        public void SetPage(List<ItemConfig> items, int page)
        {
            _items = items ?? new List<ItemConfig>();
            _page = page;
            _bgHero = null; _bgHeroPrev = null; _bgFade = 0;   // backdrop back to static on page change
            int n = _items.Count;
            _hoverA = new double[n];
            _icons = new ImageSource[n];
            _frCount = new int[n];
            _frIcons = new ImageSource[n][];
            _hubCount = new int[n];
            _art = null; _artFor = -1; _artSubFor = -1; _lastHoverTarget = -1; _lastSubHover = -1; _infoT = 0; _spinAngle = 0; _spinA = 0;
            for (int i = 0; i < n; i++)
            {
                string iconPath = _items[i].IconPath ?? _items[i].Path;
                _icons[i] = Icons.Get(iconPath);
                // hub slice: count the games inside its sub-wheel for the mock UI
                if (!string.IsNullOrEmpty(_items[i].Wheel))
                {
                    GroupConfig sub = LoadSubCached(_items[i].Wheel);
                    _hubCount[i] = sub == null ? 0 : sub.Items.Count;
                }
                else _hubCount[i] = -1;
                if (_items[i].Franchise != null && _items[i].Franchise.Count > 0)
                {
                    _frCount[i] = Math.Min(6, _items[i].Franchise.Count);
                    _frIcons[i] = new ImageSource[_frCount[i]];
                    for (int j = 0; j < _frCount[i]; j++)
                    {
                        ItemConfig c = _items[i].Franchise[j];
                        _frIcons[i][j] = Icons.Get(c.IconPath ?? c.Path);
                    }
                }
            }
            _sliceArt = new ImageSource[n];
            for (int i = 0; i < n; i++)
            {
                try
                {
                    string ap = Config.ArtFor(_items[i].Label);
                    if (string.IsNullOrEmpty(ap)) ap = BackdropsPathFor(_items[i].Label);   // slice thumbnail for non-Steam games
                    if (!string.IsNullOrEmpty(ap) && File.Exists(ap)) _sliceArt[i] = LoadArtHi(ap);
                }
                catch { _sliceArt[i] = null; }
            }
            double outer = Clamp(150.0 + 14.0 * n, 216, 300);
            _outer = outer;
            _targetHover = -1;
            _subPT = -1; _subIT = -1; _subPC = -1; _subIC = -1; _subA = 0;
        }

        /// <summary>Set which franchise pop-out slice the cursor points at (-1 = none).</summary>
        public void SetSubHover(int parent, int childIdx)
        {
            _subPT = parent;
            _subIT = childIdx;
        }

        // ------------------------------------------------------------------
        // Gradient / color helpers
        // ------------------------------------------------------------------
        Brush WheelRadial(Color inner, Color outer)
        {
            RadialGradientBrush b = new RadialGradientBrush();
            b.MappingMode = BrushMappingMode.Absolute;
            b.Center = Center;
            b.GradientOrigin = Center;
            b.RadiusX = _outer;
            b.RadiusY = _outer;
            b.GradientStops.Add(new GradientStop(inner, 0.15));
            b.GradientStops.Add(new GradientStop(outer, 1.0));
            b.Freeze();
            return b;
        }

        double HueDeg(Color c)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            if (max <= min || max <= 0) return 0;
            double d = max - min;
            double h;
            if (max == r) h = 60 * ((g - b) / d);
            else if (max == g) h = 60 * (2 + (b - r) / d);
            else h = 60 * (4 + (r - g) / d);
            if (h < 0) h += 360;
            return h;
        }

        double HueOf(int i)
        {
            double h = _accentHue + i * 47;
            h = h % 360;
            if (h < 0) h += 360;
            return h;
        }

        Color Hsv(double hDegrees, double s, double v, byte alpha)
        {
            double h = hDegrees % 360;
            if (h < 0) h += 360;
            double c = v * s;
            double x = c * (1 - Math.Abs((h / 60) % 2 - 1));
            double m = v - c;
            double r, g, b;
            if (h < 60) { r = c; g = x; b = 0; }
            else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            return Color.FromArgb(
                alpha,
                (byte)((r + m) * 255),
                (byte)((g + m) * 255),
                (byte)((b + m) * 255));
        }

        Color SliceFillIn(int i) { return _vivid ? Hsv(HueOf(i), 0.62, 0.11, 255) : _baseFillIn; }
        Color SliceFillOut(int i) { return _vivid ? Hsv(HueOf(i), 0.66, 0.16, 255) : _baseFillOut; }
        Color HoverFillIn(int i) { return _vivid ? Hsv(HueOf(i), 0.70, 0.44, 255) : _hoverFillIn; }
        Color HoverFillOut(int i) { return _vivid ? Hsv(HueOf(i), 0.74, 0.60, 255) : _hoverFillOut; }
        public Color SliceAccent(int i) { return _vivid ? Hsv(HueOf(i), 0.75, 0.78, 255) : _hoverStroke; }

        static Geometry ArcGeometry(Point c, double r, double a0, double a1)
        {
            double span = a1 - a0;
            PathFigure f = new PathFigure();
            f.StartPoint = Polar(c, r, a0);
            f.Segments.Add(MakeArc(Polar(c, r, a1), r, span, SweepDirection.Clockwise));
            PathGeometry g = new PathGeometry();
            g.Figures.Add(f);
            if (g.CanFreeze) g.Freeze();
            return g;
        }

        public void BeginClose()
        {
            if (_closing) return;
            _closing = true;
            _targetHover = -1;
        }

        /// <summary>Reload the centre (group) icon from disk (after a custom icon is set).</summary>
        public void RefreshGroupIcon(string path)
        {
            if (!string.IsNullOrEmpty(path)) _group.IconPath = path;
            Icons.ClearCache();
            _groupIcon = Icons.Get(_group.IconPath);
        }

        /// <summary>Flash + red lightning radiating from the centre (capri theme).</summary>
        public void TriggerBurst()
        {
            if (!_glitch) return;
            _burstT = 1;
        }

        public bool CloseDone { get { return _closing && _closeT >= 1 && _burstT <= 0; } }

        void ApplyTheme(string rawTheme)
        {
            string t = (rawTheme ?? "").Trim().ToLowerInvariant();
            if (t.Length == 0) t = "neon";

            Color accent = _accent, accentB = _accentBright;

            if (t == "glass")
            {
                _vivid = false;
                _baseFillIn = Color.FromArgb(46, 255, 255, 255);
                _baseFillOut = Color.FromArgb(80, 255, 255, 255);
                _hoverFillIn = Color.FromArgb(120, accent.R, accent.G, accent.B);
                _hoverFillOut = Color.FromArgb(205, accentB.R, accentB.G, accentB.B);
                _sliceStroke = Color.FromArgb(120, 255, 255, 255);
                _hoverStroke = Color.FromArgb(215, 255, 255, 255);
                _sliceStrokeW = 1.2;
                _glowK = 0.45;
                _ringAlpha = 70; _bloomK = 0.5;
                _centerIn = Color.FromArgb(54, 255, 255, 255);
                _centerOut = Color.FromArgb(26, 255, 255, 255);
                _centerStroke = Color.FromArgb(170, 255, 255, 255);
                _plateA = 70; _capsuleA = 170;
            }
            else if (t == "capri" || t == "glitch")
            {
                _glitch = true;
                _vivid = false;
                _baseFillIn = Color.FromArgb(215, 0x20, 0x12, 0x20);
                _baseFillOut = Color.FromArgb(240, 0x2A, 0x14, 0x2C);
                _hoverFillIn = Color.FromArgb(225, 0xFF, 0x36, 0x8C);
                _hoverFillOut = Color.FromArgb(245, 0xFF, 0x62, 0xA6);
                _sliceStroke = Color.FromArgb(70, 0x35, 0xFF, 0x9D);
                _hoverStroke = Color.FromArgb(230, 0xFF, 0x36, 0x8C);
                _sliceStrokeW = 1.4;
                _glowK = 1.1;
                _ringAlpha = 0; _bloomK = 1.15;
                _centerIn = Color.FromArgb(245, 0x18, 0x0E, 0x18);
                _centerOut = Color.FromArgb(255, 0x26, 0x11, 0x28);
                _centerStroke = Color.FromArgb(215, 0xFF, 0x36, 0x8C);
                _plateA = 125; _capsuleA = 150;
            }
            else if (t == "vivid")
            {
                _vivid = true;
                _sliceStroke = Color.FromArgb(130, 0, 0, 0);
                _hoverStroke = Color.FromArgb(200, 255, 255, 255);
                _sliceStrokeW = 2;
                _glowK = 0.7;
                _ringAlpha = 46; _bloomK = 0.85;
                _centerIn = Color.FromArgb(235, 0x1A, 0x1D, 0x26);
                _centerOut = Color.FromArgb(255, 0x0F, 0x11, 0x17);
                _centerStroke = Color.FromArgb(160, 255, 255, 255);
                _plateA = 85; _capsuleA = 140;
            }
            else if (t == "stealth")
            {
                _vivid = false;
                _baseFillIn = Color.FromArgb(255, 0x0C, 0x0E, 0x12);
                _baseFillOut = Color.FromArgb(255, 0x11, 0x14, 0x1A);
                _hoverFillIn = Color.FromArgb(90, accent.R, accent.G, accent.B);
                _hoverFillOut = Color.FromArgb(180, accent.R, accent.G, accent.B);
                _sliceStroke = Color.FromArgb(24, 255, 255, 255);
                _hoverStroke = Color.FromArgb(95, 255, 255, 255);
                _sliceStrokeW = 1;
                _glowK = 0.3;
                _ringAlpha = 14; _bloomK = 0.3;
                _centerIn = Color.FromArgb(255, 0x0A, 0x0C, 0x10);
                _centerOut = Color.FromArgb(255, 0x14, 0x16, 0x1C);
                _centerStroke = Color.FromArgb(70, 255, 255, 255);
                _plateA = 95; _capsuleA = 85;
            }
            else // neon (default)
            {
                _vivid = false;
                _baseFillIn = Color.FromArgb(214, 0x12, 0x14, 0x1B);
                _baseFillOut = Color.FromArgb(235, 0x18, 0x1C, 0x26);
                _hoverFillIn = Color.FromArgb(235, accent.R, accent.G, accent.B);
                _hoverFillOut = Color.FromArgb(245, accentB.R, accentB.G, accentB.B);
                _sliceStroke = Color.FromArgb(42, 255, 255, 255);
                _hoverStroke = FromAccentBright(205);
                _sliceStrokeW = 1;
                _glowK = 1;
                _ringAlpha = 30; _bloomK = 1;
                _centerIn = Color.FromArgb(242, 0x19, 0x1C, 0x25);
                _centerOut = Color.FromArgb(255, 0x10, 0x13, 0x1B);
                _centerStroke = FromAccentBright(200);
                _plateA = 120; _capsuleA = 120;
            }
        }

        Color FromAccentBright(byte alpha)
        {
            return Color.FromArgb(alpha, _accentBright.R, _accentBright.G, _accentBright.B);
        }

        public void BeginOpen()
        {
            _openT = 0;
        }

        // ------------------------------------------------------------------
        // Geometry helpers
        // ------------------------------------------------------------------
        static Point Polar(Point c, double r, double degrees)
        {
            double rad = degrees * Math.PI / 180.0;
            return new Point(c.X + r * Math.Cos(rad), c.Y + r * Math.Sin(rad));
        }

        double SliceCenterAngle(int index)
        {
            int n = _items.Count;
            if (n == 0) return -90;
            return -90 + index * (360.0 / n);
        }

        /// <summary>Angle-based hit test: picks the slice the cursor points at.
        /// Accepts points slightly beyond the outer edge so franchise pop-out
        /// slices (which live there) keep their parent slice hovered.</summary>
        public int HitTest(Point p)
        {
            double dx = p.X - Center.X;
            double dy = p.Y - Center.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            int n = _items == null ? 0 : _items.Count;
            if (n == 0 || dist < DeadZone || dist > _outer + 64) return -1;
            double a = Math.Atan2(dy, dx) * 180.0 / Math.PI;      // -180..180
            double sliceSpan = 360.0 / n;
            double rel = (a + 90.0 + sliceSpan * 0.5) % 360.0;    // 0..360, slice 0 starts at -90-span/2
            if (rel < 0) rel += 360;
            return ((int)(rel / sliceSpan)) % n;
        }

        /// <summary>Hit test inside a franchise pop-out fan (the small slices that
        /// appear beyond the wheel edge when hovering a series).</summary>
        public bool TryFranchiseHit(Point p, out int parent, out int childIdx)
        {
            parent = -1;
            childIdx = -1;
            if (_items == null || _frCount == null) return false;
            int n = _items.Count;
            if (n == 0) return false;
            double dx = p.X - Center.X;
            double dy = p.Y - Center.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < _outer + 6 || dist > _outer + 62) return false;
            double a = Math.Atan2(dy, dx) * 180.0 / Math.PI;
            double sliceSpan = 360.0 / n;
            double rel = (a + 90.0 + sliceSpan * 0.5) % 360.0;
            if (rel < 0) rel += 360;
            int idx = ((int)(rel / sliceSpan)) % n;
            int m = _frCount[idx];
            if (m == 0) return false;
            double fan = FanSpan(m);
            double fanStart = SliceCenterAngle(idx) - fan * 0.5;
            double offset = ((a - fanStart) % 360.0 + 360.0) % 360.0;
            if (offset > 180.0) offset -= 360.0;
            if (offset < 0 || offset > fan) return false;
            int j = (int)(offset / (fan / m));
            if (j >= m) j = m - 1;
            parent = idx;
            childIdx = j;
            return true;
        }

        static double FanSpan(int childCount)
        {
            return Clamp(childCount * 11.0, 26.0, 68.0);
        }

        static double FanChildAngle(double parentAngle, double fan, int m, int j)
        {
            return parentAngle - fan * 0.5 + ((j + 0.5) * fan / m);
        }

        public bool IsCenter(Point p)
        {
            double dx = p.X - Center.X;
            double dy = p.Y - Center.Y;
            return dx * dx + dy * dy <= CenterRadius * CenterRadius;
        }

        // ------------------------------------------------------------------
        // Animation frame
        // ------------------------------------------------------------------
        public void Update(double dt, int rawHover)
        {
            dt *= 0.4 + 0.6 * AnimSpeed;   // Theme Studio speed knob
            if (_closing) { _targetHover = -1; _pinnedChild = -1; _pinParent = -1; _cardGrace = 0; _lastHoverForCard = -1; }
            else if (_subIT >= 0)
            {
                // hovering a franchise pop-out child: show that sub-game card
                _pinParent = _targetHover;
                _pinnedChild = _subIT;
                _targetHover = _pinParent;
            }
            else if (_pinnedChild >= 0)
            {
                // pinned to a sub-game: keep showing it, but unpin immediately
                // when the cursor moves to a different slice (no 1s delay)
                if (_pinParent < 0 || _items == null || _pinParent >= _items.Count
                    || _items[_pinParent].Franchise == null
                    || _pinnedChild >= _items[_pinParent].Franchise.Count)
                { _pinnedChild = -1; _pinParent = -1; }
                else if (rawHover >= 0 && rawHover != _pinParent)
                { _pinnedChild = -1; _pinParent = -1; _targetHover = rawHover; }
                else _targetHover = _pinParent;
            }
            else if (rawHover >= 0) { _targetHover = rawHover; _cardGrace = 1.0; }
            else if (CardHover != null) { /* on the card: keep alive */ _cardGrace = 1.0; }
            else if (_cardGrace > 0 && _targetHover >= 0) { _cardGrace -= dt; /* grace: survive wheel->card transit */ }
            else _targetHover = -1;
            if (_targetHover >= 0) _lastHoverForCard = _targetHover;
            if (_closing) _closeT = Math.Min(1, _closeT + dt / 0.13);
            else _openT = Math.Min(1, _openT + dt / 0.22);
            if (_burstT > 0) _burstT = Math.Max(0, _burstT - dt / 0.35);
            _frame++;
            
            double k = Math.Min(1, dt * 20);
            if (_bgFade < 1) _bgFade = Math.Min(1, _bgFade + dt / 0.45);   // bg crossfade
            int n = _items == null ? 0 : _items.Count;
            for (int i = 0; i < n; i++)
            {
                double target = i == _targetHover ? 1 : 0;
                _hoverA[i] += (target - _hoverA[i]) * k;
            }
            double centerTarget = _closing ? 0 : (CenterHover ? 1 : 0);
            _centerHover += (centerTarget - _centerHover) * k;

            // hovered game changed -> start artwork load, reset info card
            if (_targetHover != _lastHoverTarget)
            {
                _lastHoverTarget = _targetHover;
                _lastSubHover = _subIT;
                HoverGameChanged(_targetHover);
            }
            else if (_subIT != _lastSubHover)
            {
                _lastSubHover = _subIT;
                if (_targetHover >= 0 && _subIT >= 0)
                {
                    HoverSubChanged(_targetHover, _subIT);
                }
                else if (_targetHover >= 0 && _artSubFor >= 0 && _pinnedChild < 0)
                {
                    HoverGameChanged(_targetHover);
                }
            }
            double infoTarget = (_targetHover >= 0 && !_closing) ? 1 : 0;
            _infoT += (infoTarget - _infoT) * Math.Min(1, dt * 14);

            // franchise pop-out slice hover (resets when the cursor switches slices)
            if (_subPT != _subPC || _subIT != _subIC)
            {
                _subPC = _subPT;
                _subIC = _subIT;
                _subA = 0;
            }
            double subTarget = _subIC >= 0 ? 1 : 0;
            _subA += (subTarget - _subA) * Math.Min(1, dt * 26);

            // spinning hover slice animation
            double spinTargetA = (_targetHover >= 0 && !_closing) ? 1 : 0;
            _spinA += (spinTargetA - _spinA) * Math.Min(1, dt * 12);
            if (_spinA > 0.01) _spinAngle += dt * 60;
        }

        // ------------------------------------------------------------------
        // Living covers: artwork of the hovered game in the centre + adaptive accent
        // ------------------------------------------------------------------
        void HoverGameChanged(int i)
        {
            StopTrailer();   // hover changed: video preview stops with the card
            if (i < 0 || _items == null || i >= _items.Count)
            {
                SwitchBgTo(null);
                DropArt();
                return;
            }
            if (_artFor == i && _artSubFor == -1) return;
            string artPath = Config.ArtFor(_items[i].Label);
            if (artPath == null && !string.IsNullOrEmpty(_items[i].Wheel))
            {
                GroupConfig sub = LoadSubCached(_items[i].Wheel);   // hub groups show their banner art
                if (sub != null)
                    foreach (ItemConfig gi2 in sub.Items)
                    {
                        string p2 = Config.ArtFor(gi2.Label);
                        if (string.IsNullOrEmpty(p2)) p2 = BackdropsPathFor(gi2.Label);   // hand-dropped art for hub groups
                        if (!string.IsNullOrEmpty(p2) && File.Exists(p2)) { artPath = p2; break; }
                    }
            }
            if (artPath == null) artPath = BackdropsPathFor(_items[i].Label);   // hand-dropped art, no Steam link needed
            if (artPath == null)
            {
                DropArt();
                return;
            }
            if (_artBusy) return;
            _artBusy = true;
            int idx = i;
            string path = artPath;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                BitmapSource img = null;
                Color acc = Colors.Transparent;
                try
                {
                    img = LoadArtScaled(path);
                    acc = Config.AverageColor(path);
                }
                catch { img = null; }
                BitmapSource wide = null;
                try { wide = LoadArtWide(path); } catch { wide = null; }
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _artBusy = false;
                    if (_targetHover != idx || _subIT >= 0 || _pinnedChild >= 0) return;
                    _art = img;
                    _artFor = idx;
                    _artSubFor = -1;
                    _artAccent = acc;
                    ApplyArtAccent(acc);
                    SwitchBgTo(wide);
                    InvalidateVisual();
                }));
            });
        }

        void HoverSubChanged(int parent, int child)
        {
            if (parent < 0 || _items == null || parent >= _items.Count) { SwitchBgTo(null); DropArt(); return; }
            if (_items[parent].Franchise == null || child < 0 || child >= _items[parent].Franchise.Count)
            {
                // pop-out closed: return to the parent game's backdrop, not the static one
                SwitchBgTo(WideArtFor(_items[parent].Label));
                DropArt();
                return;
            }
            if (_artFor == parent && _artSubFor == child) return;
            string artPath = Config.ArtFor(_items[parent].Franchise[child].Label);
            if (artPath == null) artPath = BackdropsPathFor(_items[parent].Franchise[child].Label);   // hand-dropped
            if (artPath == null)
            {
                DropArt();
                return;
            }
            if (_artBusy) return;
            _artBusy = true;
            int p = parent, c = child;
            string path = artPath;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                BitmapSource img = null;
                Color acc = Colors.Transparent;
                try
                {
                    img = LoadArtScaled(path);
                    acc = Config.AverageColor(path);
                }
                catch { img = null; }
                BitmapSource wide = null;
                try { wide = LoadArtWide(path); } catch { wide = null; }
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _artBusy = false;
                    if (_targetHover != p || _subIT != c) return;
                    _art = img;
                    _artFor = p;
                    _artSubFor = c;
                    _artAccent = acc;
                    ApplyArtAccent(acc);
                    SwitchBgTo(wide);
                    InvalidateVisual();
                }));
            });
        }

        void DropArt()
        {
            if (_art != null || _artFor != -1)
            {
                _art = null;
                _artFor = -1;
                _artSubFor = -1;
                ApplyArtAccent(Colors.Transparent);
            }
        }

        /// <summary>Higher-res cover for the art-filled slices + preview card (cached).</summary>
        static BitmapSource LoadArtHi(string path)
        {
            BitmapSource hit;
            if (_hiArt.TryGetValue(path, out hit)) return hit;
            BitmapImage bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = 640;
            bi.UriSource = new Uri(path);
            bi.EndInit();
            if (bi.CanFreeze) bi.Freeze();
            _hiArt[path] = bi;
            return bi;
        }

        static BitmapSource LoadArtScaled(string path)
        {
            BitmapImage bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = 320;
            bi.UriSource = new Uri(path);
            bi.EndInit();
            if (bi.CanFreeze) bi.Freeze();
            return bi;
        }

        void ReapplyThemeColors()
        {
            byte r = _accent.R, g = _accent.G, b = _accent.B;
            _accentBright = Color.FromRgb(
                (byte)(r + (255 - r) * 30 / 100),
                (byte)(g + (255 - g) * 30 / 100),
                (byte)(b + (255 - b) * 30 / 100));
            _accentHue = HueDeg(_accent);
            ApplyTheme(_group == null ? null : _group.Theme);
        }

        void ApplyArtAccent(Color c)
        {
            if (!Config.UITheme.Cur.Adaptive)
            {
                if (_accent != _groupAccent && _groupAccent.A > 0) { _accent = _groupAccent; ReapplyThemeColors(); }
                return;
            }
            if (c == Colors.Transparent || c.A == 0)
            {
                if (_accent != _groupAccent) { _accent = _groupAccent; ReapplyThemeColors(); }
                return;
            }
            Color boost = Config.EnrichAccent(c);
            if (_accent.R != boost.R || _accent.G != boost.G || _accent.B != boost.B)
            {
                _accent = boost;
                ReapplyThemeColors();
            }
        }

        public bool Listening
        {
            set { _listening = value; }
        }

        // ------------------------------------------------------------------
        // Rendering
        // ------------------------------------------------------------------
        static double EaseOutCubic(double t) { double u = 1 - t; return 1 - u * u * u; }
        static double EaseInCubic(double t) { return t * t * t; }

        static double Clamp(double v, double lo, double hi)
        {
            return v < lo ? lo : (v > hi ? hi : v);
        }

        static Color Lerp(Color a, Color b, double t)
        {
            t = Clamp(t, 0, 1);
            return Color.FromArgb(
                (byte)(a.A + (b.A - a.A) * t),
                (byte)(a.R + (b.R - a.R) * t),
                (byte)(a.G + (b.G - a.G) * t),
                (byte)(a.B + (b.B - a.B) * t));
        }

        static Brush Solid(Color c)
        {
            Brush b = new SolidColorBrush(c);
            if (b.CanFreeze) b.Freeze();
            return b;
        }

        protected override void OnRender(DrawingContext dc)
        {
            int n = _items == null ? 0 : _items.Count;
            double fade = EaseOutCubic(_openT) * (1 - EaseInCubic(_closeT));
            if (fade < 0.003 || n == 0) return;

            if (!_ppdReady)
            {
                try { _ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip; }
                catch { _ppd = 1; }
                _ppdReady = true;
            }

            double scale = 0.82 + 0.18 * EaseOutCubic(_openT) - 0.10 * EaseInCubic(_closeT);

            dc.PushOpacity(fade);
            if (!_bgTried) { _bgTried = true; LoadBackground(); }
            DrawBackdrop(dc);
            DrawBackdropScrim(dc);
            DrawDim(dc);
            dc.PushTransform(new ScaleTransform(scale, scale, Center.X, Center.Y));
            DrawBloom(dc);
            if (HeroDisc) DrawHeroDisc(dc, n); else DrawSlices(dc, n);
            DrawSpinSlice(dc);
            DrawUniverseLinks(dc, n);
            DrawItems(dc, n);
            DrawFranchisePopups(dc, n);
            DrawConstellations(dc, n);
            DrawPlaytimeWedge(dc, n);
            DrawCenter(dc);
            if (!HeroDisc) DrawInfoCard(dc, n);
            DrawFooter(dc, n);
            DrawListening(dc);
            dc.Pop();
            dc.Pop();

            // unscaled overlays: window chrome buttons
            dc.PushOpacity(fade);
            if (!_closing && HeroDisc) DrawHeroCard(dc, n);
            DrawChrome(dc);
            dc.Pop();

            if (_burstT > 0) DrawBurst(dc);
        }

        /// <summary>User-chosen background: first image found in
        /// Documents\Game Groups\Background (jpg/png). Nothing set = plain dark.</summary>
        void LoadBackground()
        {
            try
            {
                string dir = Path.Combine(Config.GroupsRoot, "Background");
                if (!Directory.Exists(dir)) return;
                string[] files = Directory.GetFiles(dir);
                Array.Sort(files);
                foreach (string f in files)
                {
                    string ext = System.IO.Path.GetExtension(f).ToLowerInvariant();
                    if (ext != ".jpg" && ext != ".jpeg" && ext != ".png") continue;
                    BitmapImage bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.UriSource = new Uri(f);
                    bi.DecodePixelWidth = 2560;
                    bi.EndInit();
                    if (bi.CanFreeze) bi.Freeze();
                    _bg = bi;
                    return;
                }
            }
            catch { }
        }

        /// <summary>Cached sub-wheel config for a hub slice ("wheel": "Name").</summary>
        GroupConfig LoadSubCached(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (name.Equals("Favorites", StringComparison.OrdinalIgnoreCase))
                return Config.LoadSubWheel(name, _group);   // always fresh
            GroupConfig cached;
            if (_subCache.TryGetValue(name, out cached)) return cached;
            GroupConfig g = Config.LoadSubWheel(name, _group);
            _subCache[name] = g;
            return g;
        }

        // ------------------------------------------------------------------
        // PlayStation-style hover backdrop: the fullscreen background follows
        // the hovered game's key art, crossfading between games. Falls back to
        // the user's static Background image while nothing (artworthy) hovers.
        // ------------------------------------------------------------------

        /// <summary>Wide decode for the fullscreen backdrop (2560px, cached).
        /// Prefers Backdrops\<name>.jpg (library hero art from get-backdrops.ps1),
        /// falling back to the Art\<name>.jpg header when no hi-res asset exists.</summary>
        static BitmapSource LoadArtWide(string path)
        {
            try
            {
                string bd = path.Replace("\\Art\\", "\\Backdrops\\");
                if (File.Exists(bd)) path = bd;
            }
            catch { }
            BitmapSource hit;
            if (_wideArt.TryGetValue(path, out hit)) return hit;
            BitmapImage bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = 2560;
            bi.UriSource = new Uri(path);
            bi.EndInit();
            if (bi.CanFreeze) bi.Freeze();
            if (_wideArt.Count > 14) _wideArt.Clear();    // simple memory cap
            _wideArt[path] = bi;
            return bi;
        }

        /// <summary>Schedule a crossfade to the given backdrop (null = static bg).</summary>
        void SwitchBgTo(BitmapSource b)
        {
            if (ReferenceEquals(b, _bgHero)) return;
            _bgHeroPrev = _bgHero;
            _bgHero = b;
            _bgFade = 0;
        }

        public void PreviewBackdrop(string label, BitmapSource fallback = null)
        {
            if (string.IsNullOrEmpty(label)) { SwitchBgTo(null); return; }
            BitmapSource b = WideArtFor(label);
            if (b == null)
            {
                string p = Config.ArtFor(label);
                if (string.IsNullOrEmpty(p)) p = BackdropsPathFor(label);
                if (!string.IsNullOrEmpty(p) && File.Exists(p))
                {
                    try
                    {
                        BitmapImage bi = new BitmapImage();
                        bi.BeginInit();
                        bi.UriSource = new Uri(p);
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.EndInit();
                        bi.Freeze();
                        _wideArt[p] = bi;
                        b = bi;
                    }
                    catch { }
                }
            }
            if (b == null) b = fallback;
            if (b != null) SwitchBgTo(b);
        }

        /// <summary>Wide backdrop art for a label, only if already decoded (never decodes).</summary>
        BitmapSource WideArtFor(string label)
        {
            string p = Config.ArtFor(label);
            if (string.IsNullOrEmpty(p)) p = BackdropsPathFor(label);   // hand-dropped art
            if (string.IsNullOrEmpty(p)) return null;
            BitmapSource hit;
            if (!_wideArt.TryGetValue(p, out hit)) return null;
            return hit;
        }

        /// <summary>Path of a hand-dropped Backdrops\&lt;name&gt;.jpg for a game label, or null.
        /// Lets non-Steam games (no Art link at all) use the fullscreen hover backdrop too.
        /// Wheel labels can drift from the art caches' names ("P3R" vs "p 3 r"), so after
        /// an exact miss it matches case/punctuation-insensitively (indexed).</summary>
        static string BackdropsPathFor(string label)
        {
            string clean = CleanNameForBackdrop(label);
            if (string.IsNullOrEmpty(clean)) return null;
            try
            {
                string dir = System.IO.Path.Combine(Config.GroupsRoot, "Backdrops");
                string direct = System.IO.Path.Combine(dir, clean + ".jpg");
                if (File.Exists(direct)) return direct;
                string want = NormalizeForBackdrop(clean);
                if (string.IsNullOrEmpty(want)) return null;
                string hit;
                if (!_backdropIndex.TryGetValue(want, out hit))
                {
                    string[] files = Directory.GetFiles(dir, "*.jpg");
                    foreach (string f in files)
                    {
                        string stem = System.IO.Path.GetFileNameWithoutExtension(f);
                        if (string.Equals(NormalizeForBackdrop(stem), want, StringComparison.Ordinal))
                        {
                            hit = System.IO.Path.GetFullPath(f);
                            break;
                        }
                    }
                    _backdropIndex[want] = hit;   // may be null: keeps the miss so the scan runs once
                }
                return hit;
            }
            catch { return null; }
        }

        /// <summary>letter/digit-only lowercase form, for fuzzy backdrop-file matching.</summary>
        static string NormalizeForBackdrop(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            string t = System.Text.RegularExpressions.Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]+", "");
            return t.Length == 0 ? null : t;
        }

        /// <summary>remembers resolved label-forms -> file paths for BackdropsPathFor.</summary>
        static readonly Dictionary<string, string> _backdropIndex =
            new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Same file-name cleaning the generator uses (Get-CleanFile).</summary>
        static string CleanNameForBackdrop(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            string t = System.Text.RegularExpressions.Regex.Replace(s, @"[\\/:*?""<>|]", " ");
            t = System.Text.RegularExpressions.Regex.Replace(t, @"\s+", " ").Trim();
            return t.Length == 0 ? null : t;
        }

        void DrawBackdrop(DrawingContext dc)
        {
            if (_bgHero == null && _bgHeroPrev == null)
            {
                if (_bg != null) DrawArtCovered(dc, _bg, 1.0);
                return;
            }
            if (_bgHeroPrev != null && _bgHero != null && _bgFade < 0.999)
            {
                DrawArtCovered(dc, _bgHeroPrev, 1.0);
                DrawArtCovered(dc, _bgHero, _bgFade);
                return;
            }
            if (_bgHero != null) DrawArtCovered(dc, _bgHero, 1.0);
            else if (_bg != null) DrawArtCovered(dc, _bg, 1.0);
        }

        /// <summary>Draw an image cover-fit across the whole window + readability scrim.</summary>
        void DrawArtCovered(DrawingContext dc, ImageSource img, double opacity)
        {
            double iw = img.Width <= 0 ? 1 : img.Width;
            double ih = img.Height <= 0 ? 1 : img.Height;
            double fit = Math.Max(ActualWidth / iw, ActualHeight / ih);
            double dw = iw * fit, dh = ih * fit;
            bool scrim = opacity < 0.999;
            if (scrim) dc.PushOpacity(opacity);
            dc.DrawImage(img, new Rect((ActualWidth - dw) * 0.5, (ActualHeight - dh) * 0.5, dw, dh));
            if (scrim) dc.Pop();
            // scrim so wheel + text stay readable over the photo (shared, drawn once below)
        }

        /// <summary>Scrim over the current backdrop, drawn once after all layers.</summary>
        void DrawBackdropScrim(DrawingContext dc)
        {
            dc.DrawRectangle(
                Solid(Color.FromArgb(0x66, 0, 0, 0)), null,
                new Rect(0, 0, ActualWidth, ActualHeight));
        }

        void DrawBurst(DrawingContext dc)
        {
            double power = 1 - _burstT;                 // 0 -> 1 over the burst
            dc.PushOpacity(Math.Min(1, _burstT * 1.6));

            // red flash bloom
            double R = _outer * (0.45 + 1.5 * power);
            RadialGradientBrush rb = new RadialGradientBrush();
            rb.MappingMode = BrushMappingMode.Absolute;
            rb.Center = Center;
            rb.GradientOrigin = Center;
            rb.RadiusX = R;
            rb.RadiusY = R;
            rb.GradientStops.Add(new GradientStop(Color.FromArgb(0x64, 0xFF, 0x31, 0x41), 0));
            rb.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0xFF, 0x31, 0x41), 1));
            rb.Freeze();
            dc.DrawEllipse(rb, null, Center, R, R);

            // jagged red lightning bolts radiating from the centre
            Random rnd = new Random(_frame * 31 + 7);
            for (int b = 0; b < 7; b++)
            {
                double angle = b * (360.0 / 7) + rnd.Next(-16, 17);
                Geometry bolt = BoltGeometry(Center, CenterRadius * 0.35, _outer * 1.18, angle, rnd);
                Pen pen = new Pen(Solid(Color.FromArgb(230, 0xFF, 0x31, 0x41)), 2.4);
                if (pen.CanFreeze) pen.Freeze();
                Pen glow = new Pen(Solid(Color.FromArgb(90, 0xFF, 0x31, 0x41)), 8);
                if (glow.CanFreeze) glow.Freeze();
                dc.DrawGeometry(null, glow, bolt);
                dc.DrawGeometry(null, pen, bolt);
            }

            // white core flash
            dc.DrawEllipse(Solid(Color.FromArgb((byte)(0x40 * _burstT), 0xFF, 0xFF, 0xFF)),
                null, Center, CenterRadius, CenterRadius);
            dc.Pop();
        }

        static Geometry BoltGeometry(Point c, double rStart, double rEnd, double angleDeg, Random rnd)
        {
            PathFigure f = new PathFigure();
            f.StartPoint = Polar(c, rStart, angleDeg);
            int seg = 5;
            for (int s = 1; s <= seg; s++)
            {
                double fr = (double)s / seg;
                double radius = rStart + (rEnd - rStart) * fr;
                double jag = (1 - fr) * 9 + 3;         // reduce jitter near the tip
                double a = angleDeg + rnd.NextDouble() * jag * 2 - jag;
                LineSegment seg2Line = new LineSegment();
                seg2Line.Point = Polar(c, radius, a);
                f.Segments.Add(seg2Line);
            }
            PathGeometry g = new PathGeometry();
            g.Figures.Add(f);
            if (g.CanFreeze) g.Freeze();
            return g;
        }

        void DrawDim(DrawingContext dc)
        {
            double R = Math.Max(ActualWidth, ActualHeight);
            RadialGradientBrush dim = new RadialGradientBrush();
            dim.MappingMode = BrushMappingMode.Absolute;
            dim.Center = Center;
            dim.GradientOrigin = Center;
            dim.RadiusX = R * 0.95;
            dim.RadiusY = R * 0.95;
            byte dr = 0, dg = 0, db = 0;
            if (HeroDisc) { dr = 0x0A; dg = 0x05; db = 0x18; }
            dim.GradientStops.Add(new GradientStop(Color.FromArgb(0x7A, dr, dg, db), 0.0));
            dim.GradientStops.Add(new GradientStop(Color.FromArgb(0xB4, dr, dg, db), 0.55));
            dim.GradientStops.Add(new GradientStop(Color.FromArgb(0xE0, dr, dg, db), 1.0));
            dim.Freeze();
            dc.DrawRectangle(dim, null, new Rect(0, 0, ActualWidth, ActualHeight));
        }

        void DrawBloom(DrawingContext dc)
        {
            if (_bloomK <= 0.01) return;
            double R = _outer * (1.25 + 0.3 * _bloomK);
            RadialGradientBrush bloom = new RadialGradientBrush();
            bloom.MappingMode = BrushMappingMode.Absolute;
            bloom.Center = Center;
            bloom.GradientOrigin = Center;
            bloom.RadiusX = R;
            bloom.RadiusY = R;
            Color c = Color.FromArgb((byte)(0x2A * Math.Min(1.4, _bloomK)), _accent.R, _accent.G, _accent.B);
            Color c0 = Color.FromArgb(0x00, _accent.R, _accent.G, _accent.B);
            bloom.GradientStops.Add(new GradientStop(c, 0.0));
            bloom.GradientStops.Add(new GradientStop(c0, 1.0));
            bloom.Freeze();
            dc.DrawEllipse(bloom, null, Center, R, R);
        }

        static Geometry SliceGeometry(Point c, double r0, double r1, double a0, double a1)
        {
            double span = a1 - a0;
            if (span >= 359.9)
            {
                CombinedGeometry ring = new CombinedGeometry(GeometryCombineMode.Exclude,
                    new EllipseGeometry(c, r1, r1), new EllipseGeometry(c, r0, r0));
                if (ring.CanFreeze) ring.Freeze();
                return ring;
            }

            PathFigure f = new PathFigure();
            bool round = (r1 - r0) > 24 && a1 - a0 < 350;      // room worth rounding
            if (round)
            {
                // mock-UI glass corners: rounded outer + inner edges
                double depth = r1 - r0;
                double ro = Math.Min(10, depth * 0.28);        // outer corner radius
                double ri = Math.Min(7, depth * 0.22);         // inner corner radius
                double deg = 180.0 / Math.PI;
                double trimO = Math.Min(ro / r1 * deg, (a1 - a0) * 0.25);
                double trimI = Math.Min(ri / r0 * deg, (a1 - a0) * 0.25);
                f.StartPoint = Polar(c, r1, a0 + trimO);
                f.Segments.Add(MakeArc(Polar(c, r1, a1 - trimO), r1, span, SweepDirection.Clockwise));
                f.Segments.Add(new QuadraticBezierSegment(Polar(c, r1, a1), Polar(c, r1 - ro, a1), true));
                f.Segments.Add(new QuadraticBezierSegment(Polar(c, r0, a1), Polar(c, r0, a1 - trimI), true));
                f.Segments.Add(MakeArc(Polar(c, r0, a0 + trimI), r0, span, SweepDirection.Counterclockwise));
                f.Segments.Add(new QuadraticBezierSegment(Polar(c, r0, a0), Polar(c, r1 - ro, a0), true));
                f.Segments.Add(new QuadraticBezierSegment(Polar(c, r1, a0), Polar(c, r1, a0 + trimO), true));
            }
            else
            {
                f.StartPoint = Polar(c, r1, a0);
                f.Segments.Add(MakeArc(Polar(c, r1, a1), r1, span, SweepDirection.Clockwise));
                LineSegment line1 = new LineSegment();
                line1.Point = Polar(c, r0, a1);
                f.Segments.Add(line1);
                f.Segments.Add(MakeArc(Polar(c, r0, a0), r0, span, SweepDirection.Counterclockwise));
            }
            f.IsClosed = true;

            PathGeometry geo = new PathGeometry();
            geo.Figures.Add(f);
            if (geo.CanFreeze) geo.Freeze();
            return geo;
        }

        static ArcSegment MakeArc(Point point, double radius, double spanDeg, SweepDirection sweep)
        {
            ArcSegment arc = new ArcSegment();
            arc.Point = point;
            arc.Size = new Size(radius, radius);
            arc.RotationAngle = spanDeg;
            arc.SweepDirection = sweep;
            arc.IsLargeArc = spanDeg > 180;
            return arc;
        }

        void DrawSlices(DrawingContext dc, int n)
        {
            double sliceSpan = 360.0 / n;
            double pad = Math.Min(_slicePad, sliceSpan * 0.25);
            // hero restyle: brighter gaps between the glass slices
            pad = Math.Max(pad, sliceSpan * 0.055);

            // soft drop shadow under the whole wheel for depth
            RadialGradientBrush shadow = new RadialGradientBrush();
            shadow.MappingMode = BrushMappingMode.Absolute;
            shadow.Center = Center;
            shadow.GradientOrigin = Center;
            shadow.RadiusX = _outer + 26;
            shadow.RadiusY = _outer + 26;
            shadow.GradientStops.Add(new GradientStop(Color.FromArgb(95, 0, 0, 0), 0.93));
            shadow.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0));
            shadow.Freeze();
            dc.DrawEllipse(shadow, null, Center, _outer + 26, _outer + 26);

            for (int i = 0; i < n; i++)
            {
                double h = _hoverA[i];
                double center = SliceCenterAngle(i);
                double a0 = center - sliceSpan * 0.5 + pad;
                double a1 = center + sliceSpan * 0.5 - pad;
                double r1 = _outer + 9 * h;
                Geometry geo = SliceGeometry(Center, InnerRadius, r1, a0, a1);

                Brush fill = WheelRadial(
                    Lerp(SliceFillIn(i), HoverFillIn(i), h),
                    Lerp(SliceFillOut(i), HoverFillOut(i), h));
                Color strokeCol = Lerp(_sliceStroke, _hoverStroke, h);
                Pen pen = new Pen(Solid(strokeCol), _sliceStrokeW + 1.2 * h);
                if (pen.CanFreeze) pen.Freeze();
                dc.DrawGeometry(fill, pen, geo);

                // accent glow around a hovered slice
                if (h > 0.02 && _glowK > 0.01)
                {
                    Pen glowPen = new Pen(
                        Solid(Color.FromArgb((byte)(0x38 * _glowK * h), _accent.R, _accent.G, _accent.B)),
                        (6 + 6 * h) * _glowK);
                    if (glowPen.CanFreeze) glowPen.Freeze();
                    dc.DrawGeometry(null, glowPen, geo);
                }

                // bright stroke along the outer edge of the hovered slice
                if (h > 0.02)
                {
                    Pen edge = new Pen(
                        Solid(Lerp(Colors.Transparent,
                            h > 0.02 ? _hoverStroke : Colors.Transparent, 0.6 * h)), 2.4);
                    if (edge.CanFreeze) edge.Freeze();
                    dc.DrawGeometry(null, edge, ArcGeometry(Center, r1 - 1.4, a0, a1));
                }

                // capri: datamosh ghost copies on random slices
                if (_glitch)
                {
                    Random rnd = new Random(_frame * 131 + i * 104729);
                    int roll = rnd.Next(0, 100);
                    int chance = i == _targetHover ? 26 : 10;
                    if (roll < chance)
                    {
                        double dx = rnd.Next(-9, 10) * (1.0 + 1.6 * h);
                        double dy = rnd.Next(-4, 5) * (1.0 + 0.8 * h);
                        dc.PushTransform(new TranslateTransform(dx, dy));
                        dc.DrawGeometry(Solid(Color.FromArgb(64, 0x35, 0xFF, 0x9D)), null, geo);
                        dc.Pop();
                        if (roll < chance / 3)
                        {
                            dx = rnd.Next(-12, 13);
                            dc.PushTransform(new TranslateTransform(dx, dy * 0.5));
                            dc.DrawGeometry(Solid(Color.FromArgb(46, 0xFF, 0x36, 0x8C)), null, geo);
                            dc.Pop();
                        }
                    }
                }
            }

            // mock UI: purple marker triangle above the hovered slice
            if (_targetHover >= 0 && _targetHover < n && _hoverA[_targetHover] > 0.02)
            {
                double h = _hoverA[_targetHover];
                double ang = SliceCenterAngle(_targetHover);
                PathFigure mf2 = new PathFigure();
                mf2.StartPoint = Polar(Center, _outer + 28 * h, ang);
                mf2.Segments.Add(new LineSegment(Polar(Center, _outer + 44 * h, ang - 6.5), true));
                mf2.Segments.Add(new LineSegment(Polar(Center, _outer + 44 * h, ang + 6.5), true));
                mf2.IsClosed = true;
                PathGeometry mg = new PathGeometry();
                mg.Figures.Add(mf2);
                dc.DrawGeometry(null,
                    new Pen(Solid(Color.FromArgb((byte)(180 * h), _accentBright.R, _accentBright.G, _accentBright.B)), 2), mg);
                dc.DrawGeometry(Solid(Color.FromArgb((byte)(235 * h), _accentBright.R, _accentBright.G, _accentBright.B)), null, mg);
            }

            // theme ring just outside the wheel
            if (_ringAlpha > 0)
            {
                dc.DrawEllipse(null,
                    new Pen(Solid(Color.FromArgb((byte)_ringAlpha, 0xFF, 0xFF, 0xFF)), 1),
                    Center, _outer + 5, _outer + 5);
            }
            else if (_glitch)
            {
                // capri: fractured green dashes
                Pen dash = new Pen(Solid(Color.FromArgb(150, 0x35, 0xFF, 0x9D)), 1.4);
                dash.DashStyle = DashStyles.Dash;
                if (dash.CanFreeze) dash.Freeze();
                dc.DrawEllipse(null, dash, Center, _outer + 5, _outer + 5);
            }
        }

        // ------------------------------------------------------------------
        // Hero disc restyle: solid art-filled wheel, compass-star hub and a
        // preview card beside the wheel (matches the mock-up). Drawing only.
        // ------------------------------------------------------------------
        static Geometry HeroSliceGeometry(Point c, double r0, double r1, double a0, double a1)
        {
            double span = a1 - a0;
            if (span >= 359.9) return SliceGeometry(c, r0, r1, a0, a1);
            PathFigure f = new PathFigure();
            f.StartPoint = Polar(c, r1, a0);
            f.Segments.Add(MakeArc(Polar(c, r1, a1), r1, span, SweepDirection.Clockwise));
            f.Segments.Add(new LineSegment(Polar(c, r0, a1), true));
            f.Segments.Add(MakeArc(Polar(c, r0, a0), r0, span, SweepDirection.Counterclockwise));
            f.IsClosed = true;
            PathGeometry g = new PathGeometry();
            g.Figures.Add(f);
            if (g.CanFreeze) g.Freeze();
            return g;
        }

        void DrawHeroDisc(DrawingContext dc, int n)
        {
            double sliceSpan = 360.0 / n;
            double pad = Math.Min(0.9, sliceSpan * 0.12);        // thin seam between slices
            double rIn = CenterRadius + 4;

            // drop shadow + dark backing disc
            RadialGradientBrush shadow = new RadialGradientBrush();
            shadow.MappingMode = BrushMappingMode.Absolute;
            shadow.Center = Center;
            shadow.GradientOrigin = Center;
            shadow.RadiusX = _outer + 30;
            shadow.RadiusY = _outer + 30;
            shadow.GradientStops.Add(new GradientStop(Color.FromArgb(120, 0, 0, 0), 0.9));
            shadow.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0));
            shadow.Freeze();
            dc.DrawEllipse(shadow, null, Center, _outer + 30, _outer + 30);
            dc.DrawEllipse(Solid(Color.FromArgb(255, 12, 10, 22)), null, Center, _outer + 3, _outer + 3);

            // two passes so the hovered slice (and its glow) always sits on top
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < n; i++)
                {
                    if ((i == _targetHover) != (pass == 1)) continue;
                    double h = _hoverA[i];
                    double center = SliceCenterAngle(i);
                    double a0 = center - sliceSpan * 0.5 + pad;
                    double a1 = center + sliceSpan * 0.5 - pad;
                    double r1 = _outer + 7 * h;
                    Geometry geo = HeroSliceGeometry(Center, rIn, r1, a0, a1);

                    ImageSource art = (_sliceArt != null && i < _sliceArt.Length) ? _sliceArt[i] : null;
                    if (art != null)
                    {
                        dc.DrawGeometry(Solid(Color.FromArgb(255, 14, 12, 24)), null, geo);
                        Rect b = geo.Bounds;
                        double iw = art.Width <= 0 ? 1 : art.Width;
                        double ih = art.Height <= 0 ? 1 : art.Height;
                        double k = Math.Max(b.Width / iw, b.Height / ih) * (1.0 + 0.07 * h);
                        double aw = iw * k, ah = ih * k;
                        dc.PushClip(geo);
                        dc.DrawImage(art, new Rect(b.X + (b.Width - aw) * 0.5, b.Y + (b.Height - ah) * 0.5, aw, ah));
                        // non-hovered slices sit back; the hovered one is full brightness
                        dc.DrawRectangle(Solid(Color.FromArgb((byte)(150 * (1 - h)), 6, 4, 14)), null, b);
                        dc.Pop();

                        // game icon centered on the slice artwork (hero-disc look);
                        // side slices carry the icon on their label pill instead,
                        // bottom slices stay clean with plain text under the disc
                        bool sideNoSel = !SliceIsTop(i, n) && !SliceIsBottom(i, n) && i != _targetHover;
                        if (!SliceIsBottom(i, n) && !sideNoSel)
                        {
                        Point ic = Polar(Center, (rIn + r1) * 0.5, center);
                        ImageSource icon = _icons[i];
                        double itile = Clamp(TileSizeBase + 4 * h, 26, 44);
                        if (icon != null)
                        {
                            double iwi = icon.Width <= 0 ? itile : icon.Width;
                            double ihi = icon.Height <= 0 ? itile : icon.Height;
                            double ifit = Math.Min(itile / iwi, itile / ihi) * (1.0 + 0.06 * h);
                            // soft disc behind the icon so it stays readable over the photo
                            dc.DrawEllipse(Solid(Color.FromArgb((byte)(150 * (0.55 + 0.45 * h)), 8, 6, 18)),
                                new Pen(Solid(Color.FromArgb((byte)(90 * (0.5 + 0.5 * h)), 255, 255, 255)), 1),
                                ic, itile * 0.56, itile * 0.56);
                            dc.DrawImage(icon, new Rect(
                                ic.X - iwi * ifit * 0.5,
                                ic.Y - ihi * ifit * 0.5,
                                iwi * ifit, ihi * ifit));
                        }
                        else
                        {
                            DrawMonogram(dc, _items[i].Label, ic.X, ic.Y);
                        }
                        }
                    }
                    else
                    {
                        // no cover downloaded: violet-tinted plate, the icon tile is drawn by DrawItems
                        dc.DrawGeometry(WheelRadial(
                            Lerp(Color.FromArgb(255, 22, 18, 40), Color.FromArgb(255, (byte)(_accent.R / 3), (byte)(_accent.G / 3), (byte)(_accent.B / 3)), h),
                            Lerp(Color.FromArgb(255, 30, 24, 54), Color.FromArgb(255, (byte)(_accent.R / 2), (byte)(_accent.G / 2), (byte)(_accent.B / 2)), h)),
                            null, geo);
                    }

                    if (h > 0.02 && _glowK > 0.01)
                    {
                        Pen glow = new Pen(Solid(Color.FromArgb(
                            (byte)Math.Min(255.0, 0x60 * _glowK * h), _accent.R, _accent.G, _accent.B)), (7 + 6 * h) * _glowK);
                        if (glow.CanFreeze) glow.Freeze();
                        dc.DrawGeometry(null, glow, geo);
                    }
                    // dividers: hovered slice gets a bright accent edge,
                    // the rest are thin, sharp separators in a darker tone
                    Pen seam;
                    if (h > 0.04)
                    {
                        seam = new Pen(Solid(Color.FromArgb((byte)(0xC8 + 0x30 * h),
                            _accentBright.R, _accentBright.G, _accentBright.B)), 1.6 + 1.4 * h);
                    }
                    else
                    {
                        seam = new Pen(Solid(Color.FromArgb(0xA8, 8, 6, 18)), 1.5);
                    }
                    if (seam.CanFreeze) seam.Freeze();
                    dc.DrawGeometry(null, seam, geo);
                }
            }

            // neon double ring: soft wide glow + bright core ring,
            // plus a second thinner companion ring offset just outside
            Pen rimGlow = new Pen(Solid(Color.FromArgb(0x2C, _accent.R, _accent.G, _accent.B)), 18);
            if (rimGlow.CanFreeze) rimGlow.Freeze();
            dc.DrawEllipse(null, rimGlow, Center, _outer + 3, _outer + 3);
            Pen rimGlow2 = new Pen(Solid(Color.FromArgb(0x5A, _accent.R, _accent.G, _accent.B)), 7);
            if (rimGlow2.CanFreeze) rimGlow2.Freeze();
            dc.DrawEllipse(null, rimGlow2, Center, _outer + 3, _outer + 3);
            Pen rim = new Pen(Solid(Color.FromArgb(0xF2, _accentBright.R, _accentBright.G, _accentBright.B)), 2.2);
            if (rim.CanFreeze) rim.Freeze();
            dc.DrawEllipse(null, rim, Center, _outer + 3, _outer + 3);
            Pen rimOuter = new Pen(Solid(Color.FromArgb(0x66, _accentBright.R, _accentBright.G, _accentBright.B)), 1.0);
            if (rimOuter.CanFreeze) rimOuter.Freeze();
            dc.DrawEllipse(null, rimOuter, Center, _outer + 11, _outer + 11);
        }

        /// <summary>Slice positions for the new label layout: one slice points
        /// up (pill above the art) and, when the count is even, one points
        /// straight down (plain text under the disc); the rest are "side".</summary>
        bool SliceIsTop(int i, int n)
        {
            double span = 360.0 / n;
            double ang = ((SliceCenterAngle(i) % 360.0) + 360.0) % 360.0;   // 0..360
            double d = Math.Abs(ang - 270.0);                               // 270 == pointing up
            if (d > 180.0) d = 360.0 - d;
            return d < span * 0.5;
        }

        bool SliceIsBottom(int i, int n)
        {
            double span = 360.0 / n;
            double ang = ((SliceCenterAngle(i) % 360.0) + 360.0) % 360.0;
            double d = Math.Abs(ang - 90.0);                                // 90 == pointing down
            return d < span * 0.5;
        }

        /// <summary>Four-point compass star used as the hub mark.</summary>
        void DrawCompassStar(DrawingContext dc, double cx, double cy, double R)
        {
            double k = R * 0.16;
            PathFigure f = new PathFigure();
            f.StartPoint = new Point(cx, cy - R);
            f.Segments.Add(new QuadraticBezierSegment(new Point(cx + k, cy - k), new Point(cx + R, cy), true));
            f.Segments.Add(new QuadraticBezierSegment(new Point(cx + k, cy + k), new Point(cx, cy + R), true));
            f.Segments.Add(new QuadraticBezierSegment(new Point(cx - k, cy + k), new Point(cx - R, cy), true));
            f.Segments.Add(new QuadraticBezierSegment(new Point(cx - k, cy - k), new Point(cx, cy - R), true));
            f.IsClosed = true;
            PathGeometry g = new PathGeometry();
            g.Figures.Add(f);
            if (g.CanFreeze) g.Freeze();

            RadialGradientBrush halo = new RadialGradientBrush();
            halo.MappingMode = BrushMappingMode.Absolute;
            halo.Center = new Point(cx, cy);
            halo.GradientOrigin = new Point(cx, cy);
            halo.RadiusX = R * 1.7;
            halo.RadiusY = R * 1.7;
            halo.GradientStops.Add(new GradientStop(Color.FromArgb(0x55, _accent.R, _accent.G, _accent.B), 0));
            halo.GradientStops.Add(new GradientStop(Color.FromArgb(0, _accent.R, _accent.G, _accent.B), 1));
            halo.Freeze();
            dc.DrawEllipse(halo, null, new Point(cx, cy), R * 1.7, R * 1.7);

            Pen edge = new Pen(Solid(Color.FromArgb(255, _accentBright.R, _accentBright.G, _accentBright.B)), 2.0);
            edge.LineJoin = PenLineJoin.Round;
            if (edge.CanFreeze) edge.Freeze();
            dc.DrawGeometry(Solid(Color.FromArgb(0x9A, _accent.R, _accent.G, _accent.B)), edge, g);
            dc.DrawEllipse(Solid(Color.FromArgb(255, 0xE9, 0xE0, 0xFF)), null, new Point(cx, cy), R * 0.09, R * 0.09);
        }

        bool HeroOverlapsAvoid(double x, double w)
        {
            return AvoidRect.Width > 0 && x < AvoidRect.Right && x + w > AvoidRect.Left;
        }

        /// <summary>Sci-fi preview panel: chamfered corners, glowing accent
        /// border, logo + italic title + publisher chip, 16:9 hero media with
        /// a big play button (streams the Steam trailer on click), stats row
        /// with real data only, 2-line description and an action row
        /// (Launch / heart / ... / open external). Sits beside the wheel.</summary>
        void DrawHeroCard(DrawingContext dc, int n)
        {
            int hoverIdx = _targetHover;
            if (hoverIdx < 0 && _lastHoverForCard >= 0 && _infoT >= 0.02) hoverIdx = _lastHoverForCard;
            if (_infoT < 0.02 || hoverIdx < 0 || hoverIdx >= n || _items == null) return;
            ItemConfig it = _items[hoverIdx];
            if (it == null) return;
            if (_hubCount != null && _hubCount[hoverIdx] > 0 && _pinnedChild < 0) return;   // hub slices use the group panel (unless a sub-game is pinned)
            if (_pinnedChild >= 0 && _items[hoverIdx].Franchise != null
                && _pinnedChild < _items[hoverIdx].Franchise.Count)
                it = _items[hoverIdx].Franchise[_pinnedChild];
            double t = EaseOutCubic(_infoT);

            double w = 430, pad = 18;
            double vw = w - pad * 2;
            double vh = vw * 9.0 / 16.0;
            double headerH = 44;
            Color acc = _accent, accB = _accentBright;
            string key = it.Label ?? "";
            _cardKey = key;

            // publisher / trailer / rating (cached, fetched once per game)
            Config.GameMeta meta = Config.MetaFor(key);

            // now playing: soundtrack preview for this game (streamed)
            if (_music != null) _music.SetGame(key);
            TrackInfo mt = _music != null ? _music.TrackFor(key) : null;

            // ---- text measured first so the card can size itself ----
            FormattedText title = new FormattedText(key,
                CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                _cardTitle, 21 * FontScale, Solid(Colors.White), _ppd);
            title.MaxTextWidth = vw - 44 - 46;   // icon tile + /// decoration
            title.MaxTextHeight = 27 * FontScale;
            title.Trimming = TextTrimming.CharacterEllipsis;

            string chip = meta != null && !string.IsNullOrEmpty(meta.Publisher)
                ? meta.Publisher : (string.IsNullOrEmpty(it.Universe) ? null : it.Universe);

            string desc = it.Desc == null ? null : it.Desc.Trim();
            if (desc != null && desc.Length > 200) desc = desc.Substring(0, 200) + "\u2026";
            FormattedText dt = null;
            if (!string.IsNullOrEmpty(desc))
            {
                dt = new FormattedText(desc, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFaceSmall, 12.5 * FontScale, Solid(Color.FromArgb(0x9C, 0xE2, 0xE4, 0xF0)), _ppd);
                dt.MaxTextWidth = vw;
                dt.MaxTextHeight = 2 * 17 * FontScale + 2;
                dt.Trimming = TextTrimming.CharacterEllipsis;
            }

            // stats: only real data, hidden otherwise
            List<object[]> stats = new List<object[]>();
            string last = Config.LastPlayedFor(key);
            if (last != null) stats.Add(new object[] { "clock", "LAST PLAYED", last });
            double mins = Config.MinutesFor(key);
            if (mins > 0) stats.Add(new object[] { "hour", "PLAYTIME", HoursText(mins) });
            stats.Add(new object[] { "win", "PLATFORM", "Windows" });
            if (meta != null && meta.Rating > 0)
            {
                string rv = (meta.Rating / 10.0).ToString("0.#") + "/10";
                if (meta.Votes > 0) rv += " (" + CompactNum(meta.Votes) + ")";
                stats.Add(new object[] { "star", "RATING", rv });
            }
            bool steamGame = Config.AppIdFor(key) != null;

            double cardH = pad + headerH + 10 + vh + 12 + 46
                + (dt != null ? dt.Height + 10 : 0) + 46 + 12
                + (mt != null ? 96 : 0);   // now playing player row

            // beside the wheel, on whichever side has room (pop-out fans stay clear)
            // and never underneath the floating card panel
            double gap = _outer + 110;
            double xMax = Math.Max(16, ActualWidth - w - 16);
            double x = Center.X + gap;
            if (x > xMax || HeroOverlapsAvoid(x, w))
            {
                double lx0 = Center.X - gap - w;
                if (lx0 >= 16 && !HeroOverlapsAvoid(lx0, w))
                {
                    x = lx0;
                }
                else if (HeroOverlapsAvoid(lx0, w))
                {
                    // left of the wheel is blocked by the card panel: sit to the left of it,
                    // or flush against the right screen edge when that side has no room
                    double lx1 = AvoidRect.Left - 16 - w;
                    if (lx1 >= 16) x = lx1;
                    else
                    {
                        x = xMax;
                        if (HeroOverlapsAvoid(x, w)) x = Math.Max(16, AvoidRect.Left - 16 - w);
                    }
                }
                else
                {
                    x = xMax;
                }
            }
            double y = Clamp(Center.Y - cardH * 0.5, 44, Math.Max(44, ActualHeight - cardH - 24));
            x += (x > Center.X ? 1 : -1) * 10 * (1 - t);

            dc.PushOpacity(t);
            try
            {
                Rect card = new Rect(x, y, w, cardH);
                _cardRect = card;
                _cardVisible = true;

                // panel: dark translucent, chamfered TL/TR/BR corners, glowing border
                Geometry body = ChamferRect(card, 16);
                dc.DrawGeometry(Solid(Color.FromArgb(0xE2, 13, 12, 24)), null, body);
                dc.DrawGeometry(null, new Pen(Solid(Color.FromArgb(0x42, acc.R, acc.G, acc.B)), 6), body);
                dc.DrawGeometry(null, new Pen(Solid(Color.FromArgb(0xC8, accB.R, accB.G, accB.B)), 1.3), body);

                // "///" slash decoration, top right
                Pen slash = new Pen(Solid(Color.FromArgb(0x8C, accB.R, accB.G, accB.B)), 2);
                slash.StartLineCap = PenLineCap.Round; slash.EndLineCap = PenLineCap.Round;
                if (slash.CanFreeze) slash.Freeze();
                for (int s = 0; s < 3; s++)
                {
                    double sx = x + w - pad - 18 + s * 7;
                    dc.DrawLine(slash, new Point(sx, y + pad + 4), new Point(sx + 8, y + pad - 8));
                }

                // header: logo tile + italic title + publisher chip
                double hy = y + pad;
                ImageSource ico = _icons != null && hoverIdx < _icons.Length ? _icons[hoverIdx] : null;
                Rect tile = new Rect(x + pad, hy, 40, 40);
                Geometry tg = RoundedRect(tile, 10);
                dc.DrawGeometry(Solid(Color.FromArgb(0x50, acc.R, acc.G, acc.B)),
                    new Pen(Solid(Color.FromArgb(0x66, accB.R, accB.G, accB.B)), 1), tg);
                if (ico != null)
                {
                    double iw = ico.Width <= 0 ? 1 : ico.Width, ih = ico.Height <= 0 ? 1 : ico.Height;
                    double fit = Math.Min(32 / iw, 32 / ih);
                    dc.PushClip(tg);
                    dc.DrawImage(ico, new Rect(tile.X + (40 - iw * fit) * 0.5,
                        tile.Y + (40 - ih * fit) * 0.5, iw * fit, ih * fit));
                    dc.Pop();
                }
                dc.DrawText(title, new Point(x + pad + 52, hy - 2));
                if (chip != null)
                {
                    double cy = hy + 27;
                    DrawCrosshair(dc, x + pad + 58, cy + 7, 4, accB);
                    FormattedText cf = new FormattedText(chip,
                        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        _typeFaceSmall, 10 * FontScale,
                        Solid(Color.FromArgb(0xC8, 0xC9, 0xCC, 0xD6)), _ppd);
                    cf.MaxTextWidth = vw - 74; cf.Trimming = TextTrimming.CharacterEllipsis;
                    dc.DrawText(cf, new Point(x + pad + 68, cy));
                }

                // hero media: 16:9 art (or live trailer)
                Rect vr = new Rect(x + pad, hy + headerH + 10, vw, vh);
                Geometry vg = ChamferRect(vr, 10);
                dc.DrawGeometry(Solid(Color.FromArgb(255, 8, 7, 16)), null, vg);
                bool playing = _videoOn && _video != null && _videoFor == key;
                _btnPlay = Rect.Empty; _btnStop = Rect.Empty;
                ImageSource heroArt = null;
                if (_pinnedChild >= 0 && _artSubFor == _pinnedChild && _art != null) heroArt = _art;
                else if (_sliceArt != null && hoverIdx < _sliceArt.Length) heroArt = _sliceArt[hoverIdx];
                if (playing)
                {
                    VideoDrawing vd = new VideoDrawing();
                    vd.Player = _video;
                    vd.Rect = vr;
                    dc.DrawDrawing(vd);
                }
                else
                {
                    dc.PushClip(vg);
                    if (heroArt != null)
                    {
                        double iw = heroArt.Width <= 0 ? 1 : heroArt.Width;
                        double ih = heroArt.Height <= 0 ? 1 : heroArt.Height;
                        double kk = Math.Max(vw / iw, vh / ih) * 1.06;
                        dc.DrawImage(heroArt, new Rect(vr.X + (vw - iw * kk) * 0.5,
                            vr.Y + (vh - ih * kk) * 0.5, iw * kk, ih * kk));
                    }
                    else
                    {
                        dc.DrawRectangle(Solid(Color.FromArgb(0x50, acc.R, acc.G, acc.B)), null, vr);
                        ImageSource ico2 = ico;
                        if (ico2 != null)
                        {
                            double iw = ico2.Width <= 0 ? 1 : ico2.Width, ih = ico2.Height <= 0 ? 1 : ico2.Height;
                            double fit = Math.Min(72 / iw, 72 / ih);
                            dc.DrawImage(ico2, new Rect(vr.X + (vw - iw * fit) * 0.5,
                                vr.Y + (vh - ih * fit) * 0.5, iw * fit, ih * fit));
                        }
                    }
                    // darken + big circular play button
                    dc.DrawRectangle(Solid(Color.FromArgb(0x60, 5, 4, 12)), null, vr);
                    dc.Pop();   // clip

                    Point pc = new Point(vr.X + vw * 0.5, vr.Y + vh * 0.5);
                    double pr = 30;
                    bool ph = CardHover == "play";
                    bool dl = _videoDlFor == key;
                    dc.DrawEllipse(Solid(Color.FromArgb((byte)(ph ? 0x8C : 0x4E), 255, 255, 255)),
                        new Pen(Solid(Color.FromArgb((byte)(ph ? 0xF0 : 0xB4), 255, 255, 255)), 2), pc, pr, pr);
                    if (dl)
                    {
                        // downloading: rotating arc + percent on the play button
                        double spin = (Environment.TickCount & 0x7FFFFFFF) % 1000 / 1000.0 * 360.0;
                        Pen arc = new Pen(Solid(Color.FromArgb(255, acc.R, acc.G, acc.B)), 4);
                        arc.StartLineCap = PenLineCap.Round; arc.EndLineCap = PenLineCap.Round;
                        if (arc.CanFreeze) arc.Freeze();
                        double a0 = spin, a1 = spin + 110;
                        PathFigure af2 = new PathFigure();
                        af2.StartPoint = Polar(pc, pr - 8, a0);
                        af2.Segments.Add(new ArcSegment(Polar(pc, pr - 8, a1),
                            new Size(pr - 8, pr - 8), 0, (a1 - a0) > 180, SweepDirection.Clockwise, true));
                        PathGeometry ag2 = new PathGeometry(); ag2.Figures.Add(af2);
                        if (ag2.CanFreeze) ag2.Freeze();
                        dc.DrawGeometry(null, arc, ag2);
                        FormattedText pct = new FormattedText(((int)_videoDlPct) + "%",
                            CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                            _typeFaceSmall, 10 * FontScale, Solid(Colors.White), _ppd);
                        pct.TextAlignment = TextAlignment.Center;
                        dc.DrawText(pct, new Point(pc.X, pc.Y - pct.Height * 0.5));
                    }
                    else
                    {
                        PathFigure pf = new PathFigure();
                        pf.StartPoint = new Point(pc.X - 7, pc.Y - 11);
                        pf.Segments.Add(new LineSegment(new Point(pc.X - 7, pc.Y + 11), true));
                        pf.Segments.Add(new LineSegment(new Point(pc.X + 10, pc.Y), true));
                        pf.IsClosed = true;
                        PathGeometry pgeo = new PathGeometry(); pgeo.Figures.Add(pf);
                        if (pgeo.CanFreeze) pgeo.Freeze();
                        dc.DrawGeometry(Solid(Colors.White), null, pgeo);
                    }
                    _btnPlay = new Rect(pc.X - pr - 6, pc.Y - pr - 6, pr * 2 + 12, pr * 2 + 12);
                }
                dc.DrawGeometry(null, new Pen(Solid(Color.FromArgb(0x30, 255, 255, 255)), 1), vg);

                if (playing)
                {
                    // slim progress + stop control while the trailer runs
                    LinearGradientBrush scrim = new LinearGradientBrush();
                    scrim.StartPoint = new Point(0, 0); scrim.EndPoint = new Point(0, 1);
                    scrim.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0));
                    scrim.GradientStops.Add(new GradientStop(Color.FromArgb(0xC0, 4, 3, 10), 1));
                    scrim.Freeze();
                    dc.PushClip(vg);
                    dc.DrawRectangle(scrim, null, new Rect(vr.X, vr.Bottom - 30, vw, 30));
                    dc.Pop();
                    double my = vr.Bottom - 16;
                    double px0 = vr.X + 12, px1 = vr.Right - 12;
                    double frac = 0;
                    if (_video.NaturalDuration.HasTimeSpan && _video.NaturalDuration.TimeSpan.TotalSeconds > 0)
                        frac = _video.Position.TotalSeconds / _video.NaturalDuration.TimeSpan.TotalSeconds;
                    frac = Clamp(frac, 0, 1);
                    Pen track = new Pen(Solid(Color.FromArgb(0x55, 255, 255, 255)), 3);
                    track.StartLineCap = PenLineCap.Round; track.EndLineCap = PenLineCap.Round;
                    dc.DrawLine(track, new Point(px0, my), new Point(px1, my));
                    Pen done = new Pen(Solid(Color.FromArgb(255, acc.R, acc.G, acc.B)), 3);
                    done.StartLineCap = PenLineCap.Round; done.EndLineCap = PenLineCap.Round;
                    dc.DrawLine(done, new Point(px0, my), new Point(px0 + (px1 - px0) * frac, my));
                    // small stop button, top right of the media
                    Point sc = new Point(vr.Right - 20, vr.Top + 20);
                    bool sh = CardHover == "vstop";
                    dc.DrawEllipse(Solid(Color.FromArgb((byte)(sh ? 0xC8 : 0x66), 5, 4, 12)),
                        new Pen(Solid(Color.FromArgb((byte)(sh ? 0xF0 : 0x99), 255, 255, 255)), 1.4), sc, 12, 12);
                    Pen xp = new Pen(Solid(Colors.White), 1.6);
                    xp.StartLineCap = PenLineCap.Round; xp.EndLineCap = PenLineCap.Round;
                    dc.DrawLine(xp, new Point(sc.X - 4, sc.Y - 4), new Point(sc.X + 4, sc.Y + 4));
                    dc.DrawLine(xp, new Point(sc.X + 4, sc.Y - 4), new Point(sc.X - 4, sc.Y + 4));
                    _btnStop = new Rect(sc.X - 16, sc.Y - 16, 32, 32);
                }
                else _btnStop = Rect.Empty;

                // stats row with thin vertical dividers
                double sy = vr.Bottom + 12;
                if (stats.Count > 0)
                {
                    double cw = vw / stats.Count;
                    for (int s = 0; s < stats.Count; s++)
                    {
                        object[] st = stats[s];
                        double sx = x + pad + cw * s;
                        if (s > 0)
                            dc.DrawLine(new Pen(Solid(Color.FromArgb(0x30, 255, 255, 255)), 1),
                                new Point(sx, sy + 4), new Point(sx, sy + 38));
                        double ix = sx + 9;
                        DrawStatIcon(dc, (string)st[0], ix, sy + 21, accB);
                        FormattedText lab = new FormattedText((string)st[1],
                            CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                            _typeFaceSmall, 7.5 * FontScale,
                            Solid(Color.FromArgb(0x87, 0xC9, 0xCC, 0xD6)), _ppd);
                        lab.MaxTextWidth = cw - 26; lab.Trimming = TextTrimming.CharacterEllipsis;
                        dc.DrawText(lab, new Point(sx + 20, sy + 8));
                        FormattedText val = new FormattedText((string)st[2],
                            CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                            _typeFace, 10.5 * FontScale, Solid(Colors.White), _ppd);
                        val.MaxTextWidth = cw - 24; val.Trimming = TextTrimming.CharacterEllipsis;
                        dc.DrawText(val, new Point(sx + 20, sy + 21));
                    }
                }

                // description (2 lines max)
                double dyy = sy + 52;
                if (dt != null)
                {
                    dc.DrawText(dt, new Point(x + pad, dyy));
                    dyy += dt.Height + 10;
                }

                // action row: outlined Launch + three round buttons
                double ay = card.Bottom - 12 - 40;
                double bh = 40;
                double roundW = 38;
                double aw = vw - (roundW * 3 + 8 * 2) - 10;
                Rect lb = new Rect(x + pad, ay, aw, bh);
                bool lh = CardHover == "launch";
                Geometry lg = RoundedRect(lb, bh * 0.5);
                dc.DrawGeometry(Solid(Color.FromArgb((byte)(lh ? 0x5A : 0x2E), acc.R, acc.G, acc.B)), null, lg);
                if (lh)
                    dc.DrawGeometry(null, new Pen(Solid(Color.FromArgb(0x38, acc.R, acc.G, acc.B)), 8), lg);
                dc.DrawGeometry(null, new Pen(Solid(Color.FromArgb(0xE0, accB.R, accB.G, accB.B)), 1.6), lg);
                PathFigure lp = new PathFigure();
                lp.StartPoint = new Point(lb.X + 18, lb.Y + 12);
                lp.Segments.Add(new LineSegment(new Point(lb.X + 18, lb.Y + 28), true));
                lp.Segments.Add(new LineSegment(new Point(lb.X + 31, lb.Y + 20), true));
                lp.IsClosed = true;
                PathGeometry lpg = new PathGeometry(); lpg.Figures.Add(lp);
                if (lpg.CanFreeze) lpg.Freeze();
                dc.DrawGeometry(Solid(Colors.White), null, lpg);
                FormattedText lt = new FormattedText("L A U N C H",
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFace, 12.5 * FontScale,
                    Solid(lh ? Colors.White : Color.FromArgb(0xE0, 0xE8, 0xEA, 0xF4)), _ppd);
                dc.DrawText(lt, new Point(lb.X + 42, lb.Y + (bh - lt.Height) * 0.5));
                _btnLaunch = lb;

                double rx = lb.Right + 10;
                double favX = rx; bool favNow = Config.IsFavorite(key);
                _btnFav = DrawRoundBtn(dc, new Point(favX + roundW * 0.5, ay + bh * 0.5), roundW, CardHover == "fav",
                    delegate
                    {
                        Point hc = new Point(favX + roundW * 0.5, ay + bh * 0.5 + 1);
                        Geometry hg = HeartGeometry(hc, 8);
                        if (hg.CanFreeze) hg.Freeze();
                        if (favNow) dc.DrawGeometry(Solid(acc), new Pen(Solid(accB), 1.2), hg);
                        else dc.DrawGeometry(null, new Pen(Solid(Color.FromArgb(0xD0, 0xE8, 0xEA, 0xF4)), 1.5), hg);
                    });
                rx += roundW + 8;
                double menuX = rx;
                _btnMenu = DrawRoundBtn(dc, new Point(menuX + roundW * 0.5, ay + bh * 0.5), roundW, CardHover == "menu",
                    delegate
                    {
                        for (int d = 0; d < 3; d++)
                            dc.DrawEllipse(Solid(Color.FromArgb(0xD0, 0xE8, 0xEA, 0xF4)), null,
                                new Point(menuX + roundW * 0.5 - 8 + d * 8, ay + bh * 0.5), 1.8, 1.8);
                    });
                rx += roundW + 8;
                if (steamGame)
                {
                    double extX = rx;
                    _btnExt = DrawRoundBtn(dc, new Point(extX + roundW * 0.5, ay + bh * 0.5), roundW, CardHover == "external",
                        delegate
                        {
                            double bx = extX + roundW * 0.5, by = ay + bh * 0.5;
                            Pen bp = new Pen(Solid(Color.FromArgb(0xD0, 0xE8, 0xEA, 0xF4)), 1.5);
                            bp.StartLineCap = PenLineCap.Round; bp.EndLineCap = PenLineCap.Round;
                            bp.LineJoin = PenLineJoin.Miter;
                            dc.DrawLine(bp, new Point(bx - 7, by + 7), new Point(bx - 7, by - 4));
                            dc.DrawLine(bp, new Point(bx - 7, by - 4), new Point(bx + 2, by - 4));
                            dc.DrawLine(bp, new Point(bx - 8, by + 8), new Point(bx + 6, by - 6));
                            dc.DrawLine(bp, new Point(bx, by - 6), new Point(bx + 6, by - 6));
                            dc.DrawLine(bp, new Point(bx + 6, by - 6), new Point(bx + 6, by));
                        });
                }
                else _btnExt = Rect.Empty;

                // "..." popup: two rows, anchored above the menu button
                if (CardMenuOpen)
                {
                    double mw = 190, mh = 64;
                    Rect mr = new Rect(lb.Right - mw, ay - mh - 8, mw, mh);
                    _menuRect = mr;
                    Geometry mg = RoundedRect(mr, 8);
                    dc.DrawGeometry(Solid(Color.FromArgb(0xF2, 15, 13, 28)), null, mg);
                    dc.DrawGeometry(null, new Pen(Solid(Color.FromArgb(0x88, acc.R, acc.G, acc.B)), 1), mg);
                    dc.DrawGeometry(null, new Pen(Solid(Color.FromArgb(0x30, acc.R, acc.G, acc.B)), 5), mg);
                    string musicItem = _music != null && _music.Enabled ? "Music: On" : "Music: Off";
                    string[] rows = new string[] { "Open install folder", musicItem };
                    for (int r2 = 0; r2 < 2; r2++)
                    {
                        Rect rowR = new Rect(mr.X + 3, mr.Y + 3 + r2 * 29, mr.Width - 6, 27);
                        if (r2 == 0) _menuRect = mr;
                        if (r2 == 1) _menuRect2 = rowR;
                        else _menuRect2 = Rect.Empty;
                        bool mh2 = (r2 == 0 && CardHover == "menu1") || (r2 == 1 && CardHover == "menu2");
                        if (mh2)
                            dc.DrawGeometry(Solid(Color.FromArgb(0x38, acc.R, acc.G, acc.B)), null,
                                RoundedRect(rowR, 6));
                        dc.DrawText(new FormattedText("\u25AA  " + rows[r2],
                            CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                            _typeFaceSmall, 11 * FontScale,
                            Solid(mh2 ? Colors.White : Color.FromArgb(0xD8, 0xE8, 0xEA, 0xF4)), _ppd),
                            new Point(mr.X + 12, rowR.Y + (rowR.Height - 15) * 0.5));
                    }
                }
                else { _menuRect = Rect.Empty; _menuRect2 = Rect.Empty; }

                // now playing player row: note tile + cover + NOW PLAYING/title/
                // artist stack, volume %, big pause button, waveform progress line
                _btnMusic = Rect.Empty; _btnVol = Rect.Empty;
                if (mt != null)
                {
                    double rowH = 86;
                    Rect nr = new Rect(x + pad, ay - rowH - 10, vw, rowH);
                    Geometry ng = RoundedRect(nr, 10);
                    dc.DrawGeometry(Solid(Color.FromArgb(0x52, 10, 9, 20)), null, ng);
                    dc.DrawGeometry(null, new Pen(Solid(Color.FromArgb(0x60, acc.R, acc.G, acc.B)), 1), ng);
                    dc.DrawGeometry(null, new Pen(Solid(Color.FromArgb(0x22, accB.R, accB.G, accB.B)), 4), ng);

                    // left: music-note tile + cover tile
                    Rect nt = new Rect(nr.X + 8, nr.Y + 8, 44, 44);
                    Geometry ntg = RoundedRect(nt, 10);
                    dc.DrawGeometry(Solid(Color.FromArgb(0x5C, acc.R, acc.G, acc.B)), null, ntg);
                    dc.DrawGeometry(null, new Pen(Solid(Color.FromArgb(0x9A, accB.R, accB.G, accB.B)), 1.2), ntg);
                    FormattedText noteg = new FormattedText("\u266B",
                        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        _typeFace, 17 * FontScale, Solid(Color.FromArgb(0xE6, accB.R, accB.G, accB.B)), _ppd);
                    dc.DrawText(noteg, new Point(nt.X + (44 - noteg.Width) * 0.5, nt.Y + (44 - noteg.Height) * 0.5));
                    Rect covR = new Rect(nr.X + 58, nr.Y + 8, 44, 44);
                    Geometry covG = RoundedRect(covR, 10);
                    BitmapImage cov = mt.Img;
                    if (cov != null)
                    {
                        dc.PushClip(covG);
                        dc.DrawImage(cov, covR);
                        dc.Pop();
                        dc.DrawGeometry(null, new Pen(Solid(Color.FromArgb(0x60, accB.R, accB.G, accB.B)), 1), covG);
                    }
                    else if (ico != null)
                    {
                        double iw = ico.Width <= 0 ? 1 : ico.Width, ih = ico.Height <= 0 ? 1 : ico.Height;
                        double fit = Math.Min(36 / iw, 36 / ih);
                        dc.PushClip(covG);
                        dc.DrawImage(ico, new Rect(covR.X + (44 - iw * fit) * 0.5,
                            covR.Y + (44 - ih * fit) * 0.5, iw * fit, ih * fit));
                        dc.Pop();
                        dc.DrawGeometry(null, new Pen(Solid(Color.FromArgb(0x60, accB.R, accB.G, accB.B)), 1), covG);
                    }
                    else
                    {
                        dc.DrawGeometry(Solid(Color.FromArgb(0x40, acc.R, acc.G, acc.B)), null, covG);
                        FormattedText noteg2 = new FormattedText("\u266A",
                            CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                            _typeFace, 15 * FontScale, Solid(Color.FromArgb(0xA0, accB.R, accB.G, accB.B)), _ppd);
                        dc.DrawText(noteg2, new Point(covR.X + (44 - noteg2.Width) * 0.5,
                            covR.Y + (44 - noteg2.Height) * 0.5));
                    }

                    // centre: NOW PLAYING eyebrow / track title / OST subtitle
                    double tx = nr.X + 112, tw = nr.Width - 112 - 150;
                    FormattedText np1 = new FormattedText("N O W   P L A Y I N G",
                        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        _typeFaceSmall, 7 * FontScale, Solid(Color.FromArgb(0xF0, accB.R, accB.G, accB.B)), _ppd);
                    np1.MaxTextWidth = tw; np1.Trimming = TextTrimming.CharacterEllipsis;
                    dc.DrawText(np1, new Point(tx, nr.Y + 8));
                    FormattedText np2 = new FormattedText(mt.Title ?? "Now Playing",
                        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        _typeFace, 13 * FontScale, Solid(Colors.White), _ppd);
                    np2.MaxTextWidth = tw; np2.Trimming = TextTrimming.CharacterEllipsis;
                    dc.DrawText(np2, new Point(tx, nr.Y + 20));
                    string sub = string.IsNullOrEmpty(mt.Artist) ? (key + " OST") : mt.Artist;
                    FormattedText np3 = new FormattedText(sub,
                        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        _typeFaceSmall, 9.5 * FontScale, Solid(Color.FromArgb(0x9A, 0xC9, 0xCC, 0xD6)), _ppd);
                    np3.MaxTextWidth = tw; np3.Trimming = TextTrimming.CharacterEllipsis;
                    dc.DrawText(np3, new Point(tx, nr.Y + 42));

                    // right: speaker icon + volume % (click to set), remembered
                    Rect vz = new Rect(nr.Right - 148, nr.Y + 10, 76, 24);
                    bool vuh = CardHover == "vol";
                    Pen sp = new Pen(Solid(vuh ? Colors.White : Color.FromArgb(0xD8, 0xE8, 0xEA, 0xF4)), 1.6);
                    sp.StartLineCap = PenLineCap.Round; sp.EndLineCap = PenLineCap.Round;
                    double sx0 = vz.X + 4, syc = vz.Y + 12;
                    dc.DrawLine(sp, new Point(sx0, syc - 3), new Point(sx0, syc + 3));
                    PathFigure sf = new PathFigure();
                    sf.StartPoint = new Point(sx0 + 2, syc - 3);
                    sf.Segments.Add(new LineSegment(new Point(sx0 + 7, syc - 7), true));
                    sf.Segments.Add(new LineSegment(new Point(sx0 + 7, syc + 7), true));
                    sf.Segments.Add(new LineSegment(new Point(sx0 + 2, syc + 3), true));
                    sf.IsClosed = true;
                    PathGeometry sfg = new PathGeometry(); sfg.Figures.Add(sf);
                    if (sfg.CanFreeze) sfg.Freeze();
                    dc.DrawGeometry(Solid(vuh ? Colors.White : Color.FromArgb(0xD8, 0xE8, 0xEA, 0xF4)), null, sfg);
                    dc.DrawLine(sp, new Point(sx0 + 10, syc - 4), new Point(sx0 + 10, syc + 4));
                    if (_music.Vol > 0.05)
                        dc.DrawLine(sp, new Point(sx0 + 12.5, syc - 6.5), new Point(sx0 + 12.5, syc + 6.5));
                    FormattedText vp = new FormattedText(Math.Round(_music.Vol * 100) + "%",
                        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        _typeFaceSmall, 10.5 * FontScale,
                        Solid(vuh ? Colors.White : Color.FromArgb(0xE8, 0xE8, 0xEA, 0xF4)), _ppd);
                    dc.DrawText(vp, new Point(sx0 + 18, vz.Y + (vz.Height - vp.Height) * 0.5));
                    _btnVol = new Rect(vz.X - 4, vz.Y - 4, vz.Width + 8, vz.Height + 8);

                    // big pause / play round button
                    Point mc2 = new Point(nr.Right - 30, nr.Y + 30);
                    bool muh = CardHover == "music";
                    dc.DrawEllipse(Solid(Color.FromArgb((byte)(muh ? 0x8C : 0x44), acc.R, acc.G, acc.B)),
                        new Pen(Solid(Color.FromArgb((byte)(muh ? 0xF0 : 0x90), accB.R, accB.G, accB.B)), 1.6),
                        mc2, 17, 17);
                    if (_music.IsPlaying)
                    {
                        dc.DrawRoundedRectangle(Solid(Colors.White), null,
                            new Rect(mc2.X - 5.5, mc2.Y - 6.5, 4, 13), 1.5, 1.5);
                        dc.DrawRoundedRectangle(Solid(Colors.White), null,
                            new Rect(mc2.X + 1.5, mc2.Y - 6.5, 4, 13), 1.5, 1.5);
                    }
                    else
                    {
                        PathFigure mp = new PathFigure();
                        mp.StartPoint = new Point(mc2.X - 4, mc2.Y - 6.5);
                        mp.Segments.Add(new LineSegment(new Point(mc2.X - 4, mc2.Y + 6.5), true));
                        mp.Segments.Add(new LineSegment(new Point(mc2.X + 6.5, mc2.Y), true));
                        mp.IsClosed = true;
                        PathGeometry mpg = new PathGeometry(); mpg.Figures.Add(mp);
                        if (mpg.CanFreeze) mpg.Freeze();
                        dc.DrawGeometry(Solid(Colors.White), null, mpg);
                    }
                    _btnMusic = new Rect(mc2.X - 21, mc2.Y - 21, 42, 42);

                    // waveform progress line along the bottom of the row
                    double wy = nr.Bottom - 12;
                    int bars = 56;
                    double pitch = (vw - 16) / (bars - 1);
                    double x0w = nr.X + 8;
                    double prog = _music.Progress;
                    bool pl = _music.IsPlaying;
                    double tm = (Environment.TickCount & 0x7FFFFFFF) / 1000.0;
                    Pen wavA = new Pen(Solid(Color.FromArgb(0xE8, accB.R, accB.G, accB.B)), 2);
                    wavA.StartLineCap = PenLineCap.Round; wavA.EndLineCap = PenLineCap.Round;
                    Pen wavB = new Pen(Solid(Color.FromArgb(0x40, 255, 255, 255)), 2);
                    wavB.StartLineCap = PenLineCap.Round; wavB.EndLineCap = PenLineCap.Round;
                    for (int bi = 0; bi < bars; bi++)
                    {
                        double f = bi / (double)(bars - 1);
                        double wave = 0.5 + 0.5 * Math.Sin(bi * 0.62 + tm * 4.2) *
                            Math.Sin(bi * 1.31 - tm * 2.1);
                        wave = 0.25 + 0.75 * wave;
                        if (!pl) wave = 0.3 + 0.12 * Math.Sin(bi * 0.62);
                        double amp = (1.5 + wave * (pl ? 9.5 : 3.0)) * (0.75 + 0.25 * Math.Sin(f * 3.14159));
                        double bx = x0w + pitch * bi;
                        dc.DrawLine(f <= prog ? wavA : wavB,
                            new Point(bx, wy - amp), new Point(bx, wy + amp * 0.4));
                    }
                    // progress diamond at the far left
                    Point dg = new Point(nr.X + 3, wy);
                    PathFigure df = new PathFigure();
                    df.StartPoint = new Point(dg.X, dg.Y - 4);
                    df.Segments.Add(new LineSegment(new Point(dg.X + 4, dg.Y), true));
                    df.Segments.Add(new LineSegment(new Point(dg.X, dg.Y + 4), true));
                    df.Segments.Add(new LineSegment(new Point(dg.X - 4, dg.Y), true));
                    df.IsClosed = true;
                    PathGeometry dfg = new PathGeometry(); dfg.Figures.Add(df);
                    if (dfg.CanFreeze) dfg.Freeze();
                    dc.DrawGeometry(Solid(Color.FromArgb(0xF0, accB.R, accB.G, accB.B)), null, dfg);
                }
            }
            finally { dc.Pop(); }
            if (EaseOutCubic(_infoT) < 0.02) _cardVisible = false;
        }

        /// <summary>Chamfered rectangle: cut top-left, top-right and bottom-right
        /// corners, sharp bottom-left (the target's sci-fi panel shape).</summary>
        static Geometry ChamferRect(Rect r, double c)
        {
            PathFigure f = new PathFigure();
            f.StartPoint = new Point(r.Left + c, r.Top);
            f.Segments.Add(new LineSegment(new Point(r.Right - c, r.Top), true));
            f.Segments.Add(new LineSegment(new Point(r.Right, r.Top + c), true));
            f.Segments.Add(new LineSegment(new Point(r.Right, r.Bottom - c), true));
            f.Segments.Add(new LineSegment(new Point(r.Right - c, r.Bottom), true));
            f.Segments.Add(new LineSegment(new Point(r.Left, r.Bottom), true));
            f.Segments.Add(new LineSegment(new Point(r.Left, r.Top + c), true));
            f.IsClosed = true;
            PathGeometry g = new PathGeometry();
            g.Figures.Add(f);
            if (g.CanFreeze) g.Freeze();
            return g;
        }

        static Geometry HeartGeometry(Point c, double s)
        {
            PathFigure f = new PathFigure();
            f.StartPoint = new Point(c.X, c.Y + s * 0.62);
            f.Segments.Add(new BezierSegment(
                new Point(c.X - s * 1.25, c.Y - s * 0.15), new Point(c.X - s * 0.5, c.Y - s * 1.05),
                new Point(c.X, c.Y - s * 0.38), true));
            f.Segments.Add(new BezierSegment(
                new Point(c.X + s * 0.5, c.Y - s * 1.05), new Point(c.X + s * 1.25, c.Y - s * 0.15),
                new Point(c.X, c.Y + s * 0.62), true));
            f.IsClosed = true;
            PathGeometry g = new PathGeometry();
            g.Figures.Add(f);
            if (g.CanFreeze) g.Freeze();
            return g;
        }

        /// <summary>Round action button (heart / ... / external). Returns its hit rect.</summary>
        Rect DrawRoundBtn(DrawingContext dc, Point c, double d, bool hovered, Action draw)
        {
            dc.DrawEllipse(Solid(Color.FromArgb((byte)(hovered ? 0x5A : 0x28), 255, 255, 255)),
                new Pen(Solid(Color.FromArgb((byte)(hovered ? 0xE8 : 0x88), _accentBright.R, _accentBright.G, _accentBright.B)), 1.4),
                c, d * 0.5, d * 0.5);
            draw();
            return new Rect(c.X - d * 0.5 - 3, c.Y - d * 0.5 - 3, d + 6, d + 6);
        }

        void DrawStatIcon(DrawingContext dc, string kind, double cx, double cy, Color c)
        {
            Pen p = new Pen(Solid(Color.FromArgb(0xD8, c.R, c.G, c.B)), 1.4);
            p.StartLineCap = PenLineCap.Round; p.EndLineCap = PenLineCap.Round;
            if (p.CanFreeze) p.Freeze();
            if (kind == "clock")
            {
                dc.DrawEllipse(null, p, new Point(cx, cy), 6, 6);
                dc.DrawLine(p, new Point(cx, cy), new Point(cx, cy - 3.4));
                dc.DrawLine(p, new Point(cx, cy), new Point(cx + 2.4, cy + 1.4));
            }
            else if (kind == "hour")
            {
                dc.DrawLine(p, new Point(cx - 5, cy - 6), new Point(cx + 5, cy - 6));
                dc.DrawLine(p, new Point(cx - 5, cy + 6), new Point(cx + 5, cy + 6));
                dc.DrawLine(p, new Point(cx - 5, cy - 6), new Point(cx + 5, cy + 6));
                dc.DrawLine(p, new Point(cx + 5, cy - 6), new Point(cx - 5, cy + 6));
            }
            else if (kind == "win")
            {
                dc.DrawRectangle(Solid(Color.FromArgb(0xD8, c.R, c.G, c.B)), null, new Rect(cx - 6, cy - 6, 5, 5));
                dc.DrawRectangle(Solid(Color.FromArgb(0xD8, c.R, c.G, c.B)), null, new Rect(cx + 1, cy - 6, 5, 5));
                dc.DrawRectangle(Solid(Color.FromArgb(0xD8, c.R, c.G, c.B)), null, new Rect(cx - 6, cy + 1, 5, 5));
                dc.DrawRectangle(Solid(Color.FromArgb(0xD8, c.R, c.G, c.B)), null, new Rect(cx + 1, cy + 1, 5, 5));
            }
            else if (kind == "star")
            {
                PathFigure f = new PathFigure();
                for (int i = 0; i < 10; i++)
                {
                    double r = (i % 2) == 0 ? 6.4 : 2.8;
                    double a = -90 + i * 36;
                    Point pt = Polar(new Point(0, 0), r, a);
                    pt = new Point(cx + pt.X, cy + pt.Y);
                    if (i == 0) f.StartPoint = pt; else f.Segments.Add(new LineSegment(pt, true));
                }
                f.IsClosed = true;
                PathGeometry g = new PathGeometry(); g.Figures.Add(f);
                if (g.CanFreeze) g.Freeze();
                dc.DrawGeometry(null, p, g);
            }
        }

        void DrawCrosshair(DrawingContext dc, double cx, double cy, double r, Color c)
        {
            Pen p = new Pen(Solid(Color.FromArgb(0xE8, c.R, c.G, c.B)), 1.2);
            if (p.CanFreeze) p.Freeze();
            dc.DrawEllipse(null, p, new Point(cx, cy), r, r);
            dc.DrawLine(p, new Point(cx - r - 3, cy), new Point(cx - r + 1, cy));
            dc.DrawLine(p, new Point(cx + r - 1, cy), new Point(cx + r + 3, cy));
            dc.DrawLine(p, new Point(cx, cy - r - 3), new Point(cx, cy - r + 1));
            dc.DrawLine(p, new Point(cx, cy + r - 1), new Point(cx, cy + r + 3));
        }

        static string CompactNum(double v)
        {
            if (v >= 1e6) return (v / 1e6).ToString("0.#") + "M";
            if (v >= 1e3) return (v / 1e3).ToString("0.#") + "K";
            return ((int)v).ToString();
        }

        // ------------------------------------------------------------------
        // Trailer preview: the Steam store serves HLS playlists only these
        // days, so clicking play downloads the segments once (official Steam
        // CDN) and stitches them into Game Groups\Trailers\<game>.mp4, then
        // plays that locally. Subsequent clicks are instant.
        // ------------------------------------------------------------------
        public void ToggleTrailer(ItemConfig it)
        {
            if (_videoOn) { StopTrailer(); return; }
            if (it == null) return;
            string key = it.Label ?? "";

            string file = TrailerPathFor(key);
            if (File.Exists(file)) { PlayVideo(file, key); return; }

            // second click while downloading cancels the download
            if (_videoDlFor == key) { _videoDlCancel = true; _videoDlFor = null; return; }

            Config.GameMeta meta = Config.MetaFor(it.Label);
            if (meta == null || string.IsNullOrEmpty(meta.Trailer)) return;
            StartTrailerDownload(meta.Trailer, key);
        }

        static string TrailerPathFor(string key)
        {
            try
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder(key.Length);
                foreach (char c in key.ToLowerInvariant())
                    sb.Append(char.IsLetterOrDigit(c) ? c : '_');
                return Path.Combine(Config.GroupsRoot, "Trailers", sb.ToString() + ".mp4");
            }
            catch { return null; }
        }

        void StartTrailerDownload(string masterUrl, string key)
        {
            StopTrailer();
            _videoDlCancel = false;
            _videoDlFor = key;
            _videoDlPct = 0;
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                try { System.Net.ServicePointManager.SecurityProtocol = (System.Net.SecurityProtocolType)3072; } catch { }
                try
                {
                    System.Net.WebClient wc = new System.Net.WebClient();
                    try { wc.Headers[System.Net.HttpRequestHeader.UserAgent] = "Mozilla/5.0 (radial-launcher trailer)"; } catch { }

                    // master playlist -> first variant (smallest size)
                    Uri master = new Uri(masterUrl);
                    string m3u = wc.DownloadString(master);
                    Uri variant = null;
                    string[] lines = m3u.Replace("\r", "").Split('\n');
                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (lines[i].StartsWith("#EXT-X-STREAM-INF") && i + 1 < lines.Length)
                        {
                            string v = lines[i + 1].Trim();
                            if (v.Length > 0 && !v.StartsWith("#")) { variant = new Uri(master, v); break; }
                        }
                    }
                    if (variant == null) throw new Exception("no variant playlist");

                    // variant playlist -> init segment + media segments
                    string v3 = wc.DownloadString(variant);
                    string[] sl = v3.Replace("\r", "").Split('\n');
                    Uri init = null;
                    List<string> segs = new List<string>();
                    for (int i = 0; i < sl.Length; i++)
                    {
                        string line = sl[i].Trim();
                        if (line.StartsWith("#EXT-X-MAP:URI=\""))
                        {
                            string u = line.Substring("#EXT-X-MAP:URI=\"".Length);
                            int q = u.IndexOf('"');
                            if (q > 0) u = u.Substring(0, q);
                            init = new Uri(variant, u);
                        }
                        else if (line.Length > 0 && !line.StartsWith("#")) segs.Add(line);
                    }
                    if (segs.Count == 0) throw new Exception("no segments");

                    string file = TrailerPathFor(key);
                    if (file == null) throw new Exception("bad path");
                    Directory.CreateDirectory(Path.GetDirectoryName(file));

                    long total = 0;
                    using (System.IO.FileStream fs = new System.IO.FileStream(
                        file, System.IO.FileMode.Create, System.IO.FileAccess.Write))
                    {
                        if (init != null) { byte[] ib = wc.DownloadData(init); fs.Write(ib, 0, ib.Length); total += ib.Length; }
                        for (int i = 0; i < segs.Count; i++)
                        {
                            if (_videoDlCancel) throw new Exception("cancelled");
                            byte[] b = wc.DownloadData(new Uri(variant, segs[i]));
                            fs.Write(b, 0, b.Length);
                            total += b.Length;
                            if (total > 180L * 1024 * 1024) throw new Exception("too big");
                            _videoDlPct = 100.0 * (i + 1) / segs.Count;
                        }
                    }
                    if (_videoDlCancel) { try { File.Delete(file); } catch { } _videoDlFor = null; return; }
                    _videoDlFor = null;
                    Dispatcher.BeginInvoke(new Action(delegate()
                    {
                        PlayVideo(file, key);
                    }), new object[0]);
                }
                catch
                {
                    if (_videoDlCancel)
                    {
                        string file = TrailerPathFor(key);
                        if (file != null) try { File.Delete(file); } catch { }
                    }
                    _videoDlFor = null;
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        void PlayVideo(string file, string key)
        {
            try
            {
                StopTrailer();
                _videoFor = key;
                System.Windows.Media.MediaPlayer m = new System.Windows.Media.MediaPlayer();
                m.Open(new Uri(file));
                m.Volume = 0.5;
                m.MediaFailed += delegate(object s, System.Windows.Media.ExceptionEventArgs e)
                {
                    StopTrailer();
                };
                m.MediaEnded += delegate
                {
                    try { if (_video != null) { _video.Position = TimeSpan.Zero; _video.Play(); } } catch { }
                };
                _video = m;
                m.Play();
                _videoOn = true;
                if (_music != null) _music.Duck(true);   // music ducks under the trailer
            }
            catch
            {
                StopTrailer();
            }
        }

        public void StopTrailer()
        {
            _videoDlFor = null;
            _videoDlCancel = true;
            _videoOn = false;
            _videoFor = null;
            if (_music != null) _music.Duck(false);   // music comes back up
            if (_video != null)
            {
                try { _video.Stop(); _video.Close(); } catch { }
                _video = null;
            }
        }

        // ------------------------------------------------------------------
        // Now Playing (streamed soundtrack previews)
        // ------------------------------------------------------------------
        public void ToggleMusic() { if (_music != null) _music.Toggle(); }
        public void ToggleMusicEnabled() { if (_music != null) _music.SetEnabled(!_music.Enabled); }
        public void StopMusic() { if (_music != null) _music.StopAll(); }

        /// <summary>Volume zone on the player row clicked: x position = level.</summary>
        public void ClickMusicVolume(Point p)
        {
            if (_music == null || _btnVol.Width <= 0) return;
            double f = (p.X - _btnVol.X) / _btnVol.Width;
            _music.SetVolume(f);
        }

        /// <summary>Hero-card hit areas: null when the cursor is off the card,
        /// "" when on the card body (consumes the click), otherwise a button id
        /// (launch / fav / menu / menu1 / external / play / vstop).</summary>
        public string CardHitTest(Point p)
        {
            if (!_cardVisible) return null;
            if (_menuRect.Width > 0 && _menuRect.Contains(p))
                return (_menuRect2.Width > 0 && _menuRect2.Contains(p)) ? "menu2" : "menu1";
            if (_btnLaunch.Width > 0 && _btnLaunch.Contains(p)) return "launch";
            if (_btnFav.Width > 0 && _btnFav.Contains(p)) return "fav";
            if (_btnMenu.Width > 0 && _btnMenu.Contains(p)) return "menu";
            if (_btnExt.Width > 0 && _btnExt.Contains(p)) return "external";
            if (_btnStop.Width > 0 && _btnStop.Contains(p)) return "vstop";
            if (_btnMusic.Width > 0 && _btnMusic.Contains(p)) return "music";
            if (_btnVol.Width > 0 && _btnVol.Contains(p)) return "vol";
            if (_btnPlay.Width > 0 && _btnPlay.Contains(p)) return "play";
            if (_cardRect.Contains(p)) return CardMenuOpen ? "dismiss" : "";
            return null;
        }

        /// <summary>Effective franchise child index: uses the real hover when on a
        /// pop-out, otherwise the last child during the card's grace period so
        /// the card stays on the sub-game while the cursor transits to it.</summary>
        public ItemConfig HoverItem
        {
            get
            {
                int idx = _targetHover;
                if (idx < 0 && _lastHoverForCard >= 0 && _infoT >= 0.02) idx = _lastHoverForCard;
                if (_items == null || idx < 0 || idx >= _items.Count) return null;
                if (_pinnedChild >= 0 && _items[idx].Franchise != null
                    && _pinnedChild < _items[idx].Franchise.Count)
                    return _items[idx].Franchise[_pinnedChild];
                return _items[idx];
            }
        }


        void DrawItems(DrawingContext dc, int n)
        {
            double mid = (InnerRadius + _outer) * 0.5;
            double chord = 2.0 * (mid - 12) * Math.Sin(Math.PI / n);
            double labelWidth = Clamp(chord * 0.9, 74, 168);

            for (int i = 0; i < n; i++)
            {
                double h = _hoverA[i];
                double angle = SliceCenterAngle(i);
                double r = mid + 12 * h;
                Point anchor = Polar(Center, r, angle);

                // iOS-style rounded-square tile: icon fills the tile, no border
                double tile = TileSizeBase + 4 * h;
                Rect tr = new Rect(anchor.X - tile * 0.5, anchor.Y - tile * 0.5 - 2, tile, tile);
                double corner = tile * 0.22;

                bool artSlice = HeroDisc && _sliceArt != null && i < _sliceArt.Length && _sliceArt[i] != null;
                if (!artSlice)
                {
                // soft drop shadow
                Rect shadowR = new Rect(tr.X + 1.5, tr.Y + 3, tr.Width, tr.Height);
                Geometry shadowGeo = RoundedRect(shadowR, corner);
                dc.DrawGeometry(Solid(Color.FromArgb((byte)(55 * (0.6 + 0.4 * h)), 0, 0, 0)), null, shadowGeo);

                // subtle accent-tinted backdrop
                Geometry backGeo = RoundedRect(tr, corner);
                LinearGradientBrush backBrush = new LinearGradientBrush();
                backBrush.StartPoint = new Point(0, 0);
                backBrush.EndPoint = new Point(0, 1);
                backBrush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(95 + 40 * h), 0x12, 0x14, 0x1B), 0));
                backBrush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(110 + 50 * h), _accent.R, _accent.G, _accent.B), 1));
                backBrush.Freeze();
                dc.DrawGeometry(backBrush, null, backGeo);

                // clip icon to rounded tile
                Geometry clipGeo = RoundedRect(tr, corner);
                dc.PushClip(clipGeo);

                ImageSource icon = _icons[i];
                if (icon != null)
                {
                    double iw = icon.Width <= 0 ? tile : icon.Width;
                    double ih = icon.Height <= 0 ? tile : icon.Height;
                    double fit = Math.Min(tile / iw, tile / ih) * (1.0 + 0.06 * h);
                    Rect ir = new Rect(
                        anchor.X - iw * fit * 0.5,
                        anchor.Y - 2 - ih * fit * 0.5,
                        iw * fit, ih * fit);
                    dc.DrawImage(icon, ir);
                }
                else
                {
                    DrawMonogram(dc, _items[i].Label, anchor.X, anchor.Y - 2);
                }
                dc.Pop();
                }

                // Label layout: top + selected slices keep the pill above the
                // art; side slices get a dark pill with the game icon riding
                // its left edge; the bottom slice is plain text under the disc.
                bool isTop = SliceIsTop(i, n);
                bool isBottom = SliceIsBottom(i, n);
                bool sel = i == _targetHover && h > 0.5;
                bool iconPill = artSlice && !isTop && !isBottom && !sel;
                bool plainUnder = artSlice && isBottom && !sel;

                Color labelCol = Lerp(Color.FromArgb(0xD4, 0xDA, 0xDD, 0xE4), Colors.White, h);
                double chipH = 19 * FontScale;
                Point lp = Polar(Center, _outer - 24 + 5 * h, angle);
                double lx = artSlice ? lp.X : anchor.X;
                double chipTop = artSlice ? lp.Y - chipH * 0.5 : anchor.Y + tile * 0.5 + 4;
                FormattedText ft = new FormattedText(_items[i].Label,
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFace, 12.5 * FontScale, Solid(labelCol), _ppd);
                ft.MaxTextWidth = labelWidth;
                ft.MaxTextHeight = 18 * FontScale + 2;
                ft.Trimming = TextTrimming.CharacterEllipsis;
                ft.TextAlignment = TextAlignment.Center;

                if (plainUnder)
                {
                    // bottom slice: no pill, plain text just under the artwork
                    Point bp = Polar(Center, _outer + 27, angle);
                    dc.DrawText(ft, new Point(bp.X - labelWidth * 0.5, bp.Y - ft.Height * 0.5));
                    if (_hubCount != null && _hubCount[i] > 0)
                    {
                        FormattedText cf = new FormattedText(
                            _hubCount[i] + (_hubCount[i] == 1 ? " Game" : " Games"),
                            CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                            _typeFaceSmall, 9.5 * FontScale,
                            Solid(Lerp(Color.FromArgb(0x8D, 0xDA, 0xDD, 0xE8),
                                       Color.FromArgb(0xD6, 0xFF, 0xFF, 0xFF), h)), _ppd);
                        cf.TextAlignment = TextAlignment.Center;
                        dc.DrawText(cf, new Point(bp.X - labelWidth * 0.5,
                            bp.Y + ft.Height * 0.5 + 2.5));
                    }
                }
                else if (iconPill && _icons[i] != null)
                {
                    // side slice: dark pill with the game icon sitting on its edge
                    double iPill = 15, gap = 5;
                    double cw = iPill + gap + Math.Min(ft.Width, labelWidth) + 13;
                    Rect chip = new Rect(lx - cw * 0.5, chipTop, cw, chipH);
                    dc.DrawRoundedRectangle(Solid(Color.FromArgb(170, 5, 6, 9)), null, chip, 9.5, 9.5);
                    if (h > 0.04)
                    {
                        Pen chipEdge = new Pen(Solid(Color.FromArgb(
                            (byte)(190 * h), _accentBright.R, _accentBright.G, _accentBright.B)), 1.2);
                        if (chipEdge.CanFreeze) chipEdge.Freeze();
                        dc.DrawRoundedRectangle(null, chipEdge, chip, 9.5, 9.5);
                    }
                    ImageSource pic = _icons[i];
                    double pw = pic.Width <= 0 ? iPill : pic.Width;
                    double ph = pic.Height <= 0 ? iPill : pic.Height;
                    double pf = Math.Min(iPill / pw, iPill / ph);
                    double pcx = chip.Left, pcy = chipTop + chipH * 0.5;
                    dc.DrawEllipse(Solid(Color.FromArgb(210, 8, 6, 18)),
                        new Pen(Solid(Color.FromArgb(90, 255, 255, 255)), 1),
                        new Point(pcx, pcy), iPill * 0.74, iPill * 0.74);
                    dc.DrawImage(pic, new Rect(
                        pcx - pw * pf * 0.5, pcy - ph * pf * 0.5, pw * pf, ph * pf));
                    ft.TextAlignment = TextAlignment.Left;
                    dc.DrawText(ft, new Point(chip.Left + iPill + gap,
                        chipTop + (chipH - ft.Height) * 0.5));
                }
                else
                {
                    // pill above the artwork (top + selected slices) or chip
                    // under the tile when no art is downloaded
                    if (_capsuleA > 0 || artSlice)
                    {
                        double cw = Math.Min(ft.Width, labelWidth) + 16;
                        Rect chip = new Rect(lx - cw * 0.5, chipTop, cw, chipH);
                        double capA = artSlice ? Math.Max(_capsuleA, 150.0) : _capsuleA;
                        dc.DrawRoundedRectangle(Solid(Color.FromArgb((byte)capA, 5, 6, 9)), null, chip, 9.5, 9.5);
                        if (artSlice && h > 0.04)
                        {
                            Pen chipEdge = new Pen(Solid(Color.FromArgb(
                                (byte)(200 * h), _accentBright.R, _accentBright.G, _accentBright.B)), 1.2);
                            if (chipEdge.CanFreeze) chipEdge.Freeze();
                            dc.DrawRoundedRectangle(null, chipEdge, chip, 9.5, 9.5);
                        }
                    }
                    dc.DrawText(ft, new Point(lx - labelWidth * 0.5,
                        chipTop + (chipH - ft.Height) * 0.5));
                }

                // hub group: "N Games" count under the label (hero UI)
                if (!plainUnder && _hubCount != null && _hubCount[i] > 0)
                {
                    FormattedText cf = new FormattedText(
                        _hubCount[i] + (_hubCount[i] == 1 ? " Game" : " Games"),
                        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        _typeFaceSmall, 9.5 * FontScale,
                        Solid(Lerp(Color.FromArgb(0x8D, 0xDA, 0xDD, 0xE8),
                                   Color.FromArgb(0xD6, 0xFF, 0xFF, 0xFF), h)), _ppd);
                    cf.TextAlignment = TextAlignment.Center;
                    dc.DrawText(cf, new Point(lx - labelWidth * 0.5,
                        chipTop + chipH + 2.5));
                }

                // franchise badge: how many more games this series hides
                if (_frCount != null && _frCount[i] > 0)
                {
                    int extra = _frCount[i];
                    Point bc = new Point(tr.Right - 5, tr.Top + 5);
                    double br = 9 + 1.5 * h;
                    RadialGradientBrush bg = new RadialGradientBrush();
                    bg.MappingMode = BrushMappingMode.Absolute;
                    bg.Center = bc;
                    bg.GradientOrigin = bc;
                    bg.RadiusX = br; bg.RadiusY = br;
                    bg.GradientStops.Add(new GradientStop(Color.FromArgb(255, _accentBright.R, _accentBright.G, _accentBright.B), 0));
                    bg.GradientStops.Add(new GradientStop(Color.FromArgb(255, _accent.R, _accent.G, _accent.B), 1));
                    bg.Freeze();
                    dc.DrawEllipse(bg, new Pen(Solid(Color.FromArgb(200, 0, 0, 0)), 1.2), bc, br, br);
                    FormattedText bf = new FormattedText("+" + extra, CultureInfo.CurrentUICulture,
                        FlowDirection.LeftToRight, _typeFace, 9.5 * FontScale, Solid(Colors.White), _ppd);
                    bf.TextAlignment = TextAlignment.Center;
                    dc.DrawText(bf, new Point(bc.X, bc.Y - bf.Height * 0.5));
                }
            }
        }

        // ------------------------------------------------------------------
        // Franchise pop-outs: small slices beyond the wheel edge that appear
        // when hovering a slice whose game belongs to a series.
        // ------------------------------------------------------------------
        void DrawFranchisePopups(DrawingContext dc, int n)
        {
            if (_frCount == null) return;
            double sliceSpan = 360.0 / n;

            for (int i = 0; i < n; i++)
            {
                int m = _frCount[i];
                if (m == 0) continue;
                double h = _hoverA[i];
                if (h < 0.03) continue;
                double tIdx = EaseOutCubic(Clamp(h, 0, 1));
                double fan = FanSpan(m);
                double parentAngle = SliceCenterAngle(i);
                double r0 = _outer - 4 + 10 * tIdx;
                double r1 = _outer + 6 + 50 * tIdx;
                double midR = (r0 + r1) * 0.5;

                for (int j = 0; j < m; j++)
                {
                    // tiny stagger so the fan pops in like a fan of cards
                    double tj = EaseOutCubic(Clamp(h * 1.25 - j * 0.08, 0, 1));
                    if (tj <= 0.01) continue;
                    double a = FanChildAngle(parentAngle, fan, m, j);
                    double span = fan / m;
                    double a0 = a - span * 0.5 + 0.9;
                    double a1 = a + span * 0.5 - 0.9;

                    bool lit = _subA > 0.01 && _subPC == i && _subIC == j;
                    double litT = lit ? EaseOutCubic(_subA) : 0;

                    Geometry wedge = SliceGeometry(Center, r0, r1 + 6 * litT, a0, a1);
                    Color fillIn = Lerp(
                        Color.FromArgb((byte)(70 * tj), _accent.R, _accent.G, _accent.B),
                        Color.FromArgb((byte)(190 * tj), _accentBright.R, _accentBright.G, _accentBright.B), litT);
                    Color fillOut = Lerp(
                        Color.FromArgb((byte)(120 * tj), _accent.R, _accent.G, _accent.B),
                        Color.FromArgb(230, _accentBright.R, _accentBright.G, _accentBright.B), litT);
                    dc.DrawGeometry(WheelRadial(fillIn, fillOut),
                        new Pen(Solid(Color.FromArgb((byte)((120 + 110 * litT) * tj), 255, 255, 255)), 1.2),
                        wedge);

                    // icon tile at the wedge's mid-radius
                    double rr = midR + 4 * litT;
                    Point anchor = Polar(Center, rr, a);
                    double tile = 18 + 8 * tj + 3 * litT;
                    Rect tr = new Rect(anchor.X - tile * 0.5, anchor.Y - tile * 0.5, tile, tile);
                    double corner = tile * 0.24;
                    Geometry shadowGeo = RoundedRect(new Rect(tr.X + 1, tr.Y + 2, tr.Width, tr.Height), corner);
                    dc.PushOpacity(tj);
                    dc.DrawGeometry(Solid(Color.FromArgb(60, 0, 0, 0)), null, shadowGeo);
                    Geometry clipGeo = RoundedRect(tr, corner);
                    dc.PushClip(clipGeo);
                    ImageSource icon = _frIcons[i][j];
                    if (icon != null)
                    {
                        double iw = icon.Width <= 0 ? tile : icon.Width;
                        double ih = icon.Height <= 0 ? tile : icon.Height;
                        double fit = Math.Min(tile / iw, tile / ih);
                        dc.DrawImage(icon, new Rect(
                            anchor.X - iw * fit * 0.5, anchor.Y - ih * fit * 0.5,
                            iw * fit, ih * fit));
                    }
                    else
                    {
                        DrawMonogram(dc, _items[i].Franchise[j].Label, anchor.X, anchor.Y);
                    }
                    dc.Pop(); // clip

                    // small label just beyond the wedge's outer edge
                    double labelR = r1 + 12 + 6 * litT;
                    Point lp = Polar(Center, labelR, a);
                    FormattedText lf = new FormattedText(_items[i].Franchise[j].Label,
                        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        _typeFaceSmall, 9 * FontScale, Solid(Color.FromArgb((byte)(205 * tj), 0xE8, 0xE9, 0xF0)), _ppd);
                    lf.MaxTextWidth = Math.Max(46, span * labelR * Math.PI / 180.0 * 1.6);
                    lf.MaxTextHeight = 12 * FontScale;
                    lf.Trimming = TextTrimming.CharacterEllipsis;
                    lf.TextAlignment = TextAlignment.Center;
                    dc.PushOpacity(tj);
                    dc.DrawText(lf, new Point(lp.X - lf.MaxTextWidth * 0.5, lp.Y - lf.Height * 0.5));
                    dc.Pop();
                }
            }
        }

        static Geometry RoundedRect(Rect r, double radius)
        {
            double d = radius * 2;
            PathFigure f = new PathFigure();
            f.StartPoint = new Point(r.X + radius, r.Y);
            f.Segments.Add(new LineSegment(new Point(r.Right - radius, r.Y), true));
            f.Segments.Add(new QuadraticBezierSegment(new Point(r.Right, r.Y), new Point(r.Right, r.Y + radius), true));
            f.Segments.Add(new LineSegment(new Point(r.Right, r.Bottom - radius), true));
            f.Segments.Add(new QuadraticBezierSegment(new Point(r.Right, r.Bottom), new Point(r.Right - radius, r.Bottom), true));
            f.Segments.Add(new LineSegment(new Point(r.X + radius, r.Bottom), true));
            f.Segments.Add(new QuadraticBezierSegment(new Point(r.X, r.Bottom), new Point(r.X, r.Bottom - radius), true));
            f.Segments.Add(new LineSegment(new Point(r.X, r.Y + radius), true));
            f.Segments.Add(new QuadraticBezierSegment(new Point(r.X, r.Y), new Point(r.X + radius, r.Y), true));
            f.IsClosed = true;
            PathGeometry g = new PathGeometry();
            g.Figures.Add(f);
            if (g.CanFreeze) g.Freeze();
            return g;
        }

        void DrawMonogram(DrawingContext dc, string label, double cx, double cy)
        {
            string letter = string.IsNullOrEmpty(label) ? "?" : label.Substring(0, 1).ToUpperInvariant();
            var ft = new FormattedText(letter, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                _typeFace, 17 * FontScale, Solid(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)), _ppd);
            dc.DrawText(ft, new Point(cx - ft.Width * 0.5, cy - ft.Height * 0.5));
        }

        void DrawSpinSlice(DrawingContext dc)
        {
            if (_spinA < 0.01 || _targetHover < 0 || _items == null || _targetHover >= _items.Count) return;
            return; // disabled: rotating hover slice removed per user request
            int hi = _targetHover;
            double sliceSpan = 360.0 / _items.Count;
            double pad = Math.Min(_slicePad, sliceSpan * 0.25);
            double center = SliceCenterAngle(hi) + _spinAngle;
            double span = Math.Min(sliceSpan * 0.6, 18);
            double a0 = center - span * 0.5;
            double a1 = center + span * 0.5;
            double r0 = _outer + 8;
            double r1 = _outer + 46;

            // glow
            Geometry wedge = SliceGeometry(Center, r0 - 6, r1 + 6, a0, a1);
            RadialGradientBrush glow = new RadialGradientBrush();
            glow.MappingMode = BrushMappingMode.Absolute;
            glow.Center = Center; glow.GradientOrigin = Center;
            glow.RadiusX = r1; glow.RadiusY = r1;
            Color ac = _artAccent == Colors.Transparent ? _accent : _artAccent;
            glow.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(100 * _spinA), ac.R, ac.G, ac.B), (r0 - 6) / r1));
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(0, ac.R, ac.G, ac.B), 1.0));
            if (glow.CanFreeze) glow.Freeze();
            dc.DrawGeometry(glow, null, wedge);

            // slice body
            Geometry body = SliceGeometry(Center, r0, r1, a0, a1);
            RadialGradientBrush fill = new RadialGradientBrush();
            fill.MappingMode = BrushMappingMode.Absolute;
            fill.Center = Center; fill.GradientOrigin = Center;
            fill.RadiusX = r1; fill.RadiusY = r1;
            fill.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(200 * _spinA), 0x0a, 0x0b, 0x10), r0 / r1));
            fill.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(220 * _spinA), ac.R, ac.G, ac.B), (r0 + r1) * 0.5 / r1));
            fill.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(60 * _spinA), ac.R, ac.G, ac.B), 1.0));
            if (fill.CanFreeze) fill.Freeze();
            dc.DrawGeometry(fill, new Pen(Solid(Color.FromArgb((byte)(180 * _spinA), 255, 255, 255)), 1.2), body);

            // artwork inside (clipped to the slice).
            // Locked to the slice's own frame: it rotates WITH the slice, so relative to the
            // slice it never moves or spins. Image "up" points away from the wheel centre.
            if (_art != null)
            {
                double iw = _art.Width <= 0 ? 2 : _art.Width;
                double ih = _art.Height <= 0 ? 2 : _art.Height;
                double midR = (r0 + r1) * 0.5;
                double sliceW = midR * (span * Math.PI / 180.0);   // tangential size of the slice
                double sliceH = r1 - r0;                            // radial size of the slice
                double fit = Math.Max(sliceW / iw, sliceH / ih);    // cover the slice, keep aspect
                double aw = iw * fit, ah = ih * fit;
                Point mid = Polar(Center, midR, center);

                dc.PushClip(body);
                dc.PushTransform(new RotateTransform(center + 90, mid.X, mid.Y));
                dc.PushOpacity(_spinA);
                dc.DrawImage(_art, new Rect(mid.X - aw * 0.5, mid.Y - ah * 0.5, aw, ah));
                dc.Pop(); // opacity
                dc.Pop(); // rotate
                dc.Pop(); // clip
            }
        }

        void DrawCenter(DrawingContext dc)
        {
            // subtle inner divider ring
            dc.DrawEllipse(null, new Pen(Solid(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)), 1),
                Center, InnerRadius - 1, InnerRadius - 1);

            Geometry circle = new EllipseGeometry(Center, CenterRadius, CenterRadius);

            // glassy gradient with an upward highlight
            RadialGradientBrush cb = new RadialGradientBrush();
            cb.MappingMode = BrushMappingMode.Absolute;
            cb.Center = Center;
            cb.GradientOrigin = new Point(Center.X, Center.Y - CenterRadius * 0.75);
            cb.RadiusX = CenterRadius * 2.1;
            cb.RadiusY = CenterRadius * 2.1;
            cb.GradientStops.Add(new GradientStop(_centerIn, 0));
            cb.GradientStops.Add(new GradientStop(Lerp(_centerIn, _centerOut, 0.55), 0.6));
            cb.GradientStops.Add(new GradientStop(_centerOut, 1));
            cb.Freeze();
            Color centerStrokeCol = Lerp(_centerStroke, Color.FromArgb(255, _accentBright.R, _accentBright.G, _accentBright.B), _centerHover);
            if (_glitch && (_frame % 34) < 3)
            {
                // green glitch flicker on the center ring
                centerStrokeCol = Color.FromArgb(255, 0x35, 0xFF, 0x9D);
            }
            dc.DrawGeometry(cb, new Pen(Solid(centerStrokeCol), 2), circle);

            // Living covers: hovered game's artwork fills the centre (Ken Burns drift)
            if (!HeroDisc || HeroCenterArt) DrawCenterArt(dc);

            if (HeroDisc)
            {
                // violet glow + solid ring around the hub
                Pen halo = new Pen(Solid(Color.FromArgb(0x46, _accent.R, _accent.G, _accent.B)), 9);
                if (halo.CanFreeze) halo.Freeze();
                dc.DrawEllipse(null, halo, Center, CenterRadius + 1, CenterRadius + 1);
                Pen hring = new Pen(Solid(Color.FromArgb(255, _accent.R, _accent.G, _accent.B)), 2.8);
                if (hring.CanFreeze) hring.Freeze();
                dc.DrawEllipse(null, hring, Center, CenterRadius, CenterRadius);
            }

            if (_group == null) return;

            bool gamble = _centerMode == "gamble";
            bool back = _centerMode == "back";
            double chord = CenterRadius * 2 * 0.78;

            if (gamble)
            {
                // ---- hero restyle: purple holo dice, still the gamble ----
                double hue = 266;
                double shimmerA = 0.55 + 0.45 * Math.Sin(_frame / 7.0);
                double wob = Math.Sin(_frame / 11.0) * 3.0;
                double dsz = 44 + 3 * _centerHover;
                double dx = Center.X, dy = Center.Y - 2;

                dc.PushTransform(new RotateTransform(wob, dx, dy));

                // dice body: dark tile with a hue-cycling holographic sheen
                Rect dr = new Rect(dx - dsz * 0.5, dy - dsz * 0.5, dsz, dsz);
                Geometry diceGeo = RoundedRect(dr, dsz * 0.24);
                LinearGradientBrush diceFill = new LinearGradientBrush();
                diceFill.StartPoint = new Point(0, 0);
                diceFill.EndPoint = new Point(0, 1);
                diceFill.GradientStops.Add(new GradientStop(Color.FromArgb(225, 0x18, 0x1A, 0x26), 0));
                diceFill.GradientStops.Add(new GradientStop(Color.FromArgb(235, 0x0C, 0x0E, 0x16), 1));
                diceFill.Freeze();
                dc.DrawGeometry(diceFill, null, diceGeo);
                dc.PushOpacity(0.35 + 0.3 * _centerHover * shimmerA + 0.2);
                Color holo = Hsv(hue, 0.75, 1.0, 215);
                dc.DrawGeometry(Solid(Color.FromArgb((byte)(120 + 90 * shimmerA), holo.R, holo.G, holo.B)),
                    null, RoundedRect(new Rect(dr.X + 1.5, dr.Y + 1.5, dr.Width - 3, dr.Height - 3), dsz * 0.20));
                dc.Pop();
                Pen diceEdge = new Pen(Solid(Color.FromArgb(
                    (byte)(150 + 90 * _centerHover), holo.R, holo.G, holo.B)), 1.6);
                if (diceEdge.CanFreeze) diceEdge.Freeze();
                dc.DrawGeometry(null, diceEdge, diceGeo);

                // pips: holographic dots
                double pip = 3.4;
                double[] fr = { 0.28, 0.5, 0.72 };
                Point[] pips =
                {
                    new Point(dx - dsz*0.5 + dsz*fr[0], dy - dsz*0.5 + dsz*fr[0]),
                    new Point(dx + dsz*0.5 - dsz*fr[0], dy - dsz*0.5 + dsz*fr[0]),
                    new Point(dx,          dy),
                    new Point(dx - dsz*0.5 + dsz*fr[0], dy + dsz*0.5 - dsz*fr[0]),
                    new Point(dx + dsz*0.5 - dsz*fr[0], dy + dsz*0.5 - dsz*fr[0]),
                };
                foreach (Point pipPt in pips)
                {
                    Color pc = Hsv((hue + 20) % 360, 0.35, 1.0, 235);
                    dc.DrawEllipse(Solid(pc), null, pipPt, pip, pip);
                }
                dc.Pop(); // rotate transform

                // label: mock wording, gamble behaviour
                FormattedText gt = new FormattedText("S P I N",
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFace, 10.5 * FontScale,
                    Solid(Color.FromArgb(
                        (byte)(190 + 60 * shimmerA),
                        _accentBright.R, _accentBright.G, _accentBright.B)), _ppd);
                gt.TextAlignment = TextAlignment.Center;
                dc.DrawText(gt, new Point(dx - gt.Width * 0.5, dy + dsz * 0.5 + 8));
                FormattedText gt2 = new FormattedText("random game",
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFaceSmall, 8.5 * FontScale,
                    Solid(Color.FromArgb(0x84, 0xC9, 0xCC, 0xD6)), _ppd);
                gt2.TextAlignment = TextAlignment.Center;
                dc.DrawText(gt2, new Point(dx - gt2.Width * 0.5, dy + dsz * 0.5 + 22));
                return;
            }

            if (back)
            {
                // ---- back hub: chevron on top, then the item count and the
                // group name stacked below. Single label (bug fix: "Back" used
                // to overlap the group name when a group icon was present) —
                // the chevron alone is the back affordance. ----
                double ax = Center.X, ay = Center.Y - 32;
                double s2 = 1 + 0.12 * _centerHover;
                PathFigure af = new PathFigure();
                af.StartPoint = new Point(ax + 7 * s2, ay - 12 * s2);
                af.Segments.Add(new LineSegment(new Point(ax - 7 * s2, ay), true));
                af.Segments.Add(new LineSegment(new Point(ax + 7 * s2, ay + 12 * s2), true));
                PathGeometry ag = new PathGeometry();
                ag.Figures.Add(af);
                Pen apen = new Pen(Solid(Lerp(
                    Color.FromArgb(0xD8, 0xE6, 0xE7, 0xEC),
                    Color.FromArgb(255, _accentBright.R, _accentBright.G, _accentBright.B), _centerHover)), 3);
                apen.StartLineCap = PenLineCap.Round;
                apen.EndLineCap = PenLineCap.Round;
                apen.LineJoin = PenLineJoin.Round;
                if (apen.CanFreeze) apen.Freeze();
                dc.DrawGeometry(null, apen, ag);

                FormattedText ct = new FormattedText(_items.Count.ToString(CultureInfo.CurrentUICulture),
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFace, 19 * FontScale, Solid(Lerp(
                        Color.FromArgb(0xE8, 0xE6, 0xE7, 0xEC),
                        Color.FromArgb(255, _accentBright.R, _accentBright.G, _accentBright.B), _centerHover)), _ppd);
                ct.TextAlignment = TextAlignment.Center;
                dc.DrawText(ct, new Point(ax - ct.Width * 0.5, Center.Y - 13));

                FormattedText name = new FormattedText(_group.Name ?? "Group",
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFace, 11.5 * FontScale, Solid(Color.FromArgb(0xD0, 0xE6, 0xE7, 0xEC)), _ppd);
                name.MaxTextWidth = chord;
                name.MaxTextHeight = 26;
                name.Trimming = TextTrimming.CharacterEllipsis;
                name.TextAlignment = TextAlignment.Center;
                dc.DrawText(name, new Point(Center.X - chord * 0.5, Center.Y + 16));
            }
            else
            {
                // ---- group hub: mark on top, then count + name stacked ----
                if (_groupIcon != null)
                {
                    double box = 26;
                    double iw = _groupIcon.Width <= 0 ? box : _groupIcon.Width;
                    double ih = _groupIcon.Height <= 0 ? box : _groupIcon.Height;
                    double fit = Math.Min(box / iw, box / ih);
                    Rect ir = new Rect(
                        Center.X - iw * fit * 0.5,
                        Center.Y - 36 - ih * fit * 0.5,
                        iw * fit, ih * fit);
                    dc.DrawImage(_groupIcon, ir);
                }
                else
                {
                    if (HeroDisc) DrawCompassStar(dc, Center.X, Center.Y - 30, 18 + 3 * _centerHover);
                    else DrawMonogram(dc, _group.Name, Center.X, Center.Y - 30);
                }

                FormattedText ct = new FormattedText(_items.Count.ToString(CultureInfo.CurrentUICulture),
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFace, 19 * FontScale, Solid(Color.FromArgb(0xE8, 0xE6, 0xE7, 0xEC)), _ppd);
                ct.TextAlignment = TextAlignment.Center;
                dc.DrawText(ct, new Point(Center.X - ct.Width * 0.5, Center.Y - 13));

                FormattedText name = new FormattedText(_group.Name ?? "Group",
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFace, 11.5 * FontScale, Solid(Color.FromArgb(0xD0, 0xE6, 0xE7, 0xEC)), _ppd);
                name.MaxTextWidth = chord;
                name.MaxTextHeight = 26;
                name.Trimming = TextTrimming.CharacterEllipsis;
                name.TextAlignment = TextAlignment.Center;
                dc.DrawText(name, new Point(Center.X - chord * 0.5, Center.Y + 16));
            }
        }

        // ------------------------------------------------------------------
        // Hero-UI: right-side panel for hovered hub groups + window chrome
        // ------------------------------------------------------------------
        void DrawGroupPanel(DrawingContext dc, int n)
        {
            if (_targetHover < 0 || _targetHover >= n || _items == null) return;
            if (_subPT >= 0) return;                            // pop-out open: don't cover it
            if (_hubCount == null || _hubCount[_targetHover] <= 0) return;
            GroupConfig sub = LoadSubCached(_items[_targetHover].Wheel);
            if (sub == null || sub.Items.Count == 0) return;

            double t = EaseOutCubic(_infoT);
            if (t < 0.02) return;

            double w = 318, pad = 18;
            int rows = Math.Min(4, sub.Items.Count);
            double x = Math.Max(ActualWidth - w - 60, 20);
            double y = Math.Max(36, (ActualHeight - 480) / 2);
            double cardH = 214 + rows * 34;

            dc.PushOpacity(t);
            try
            {
                Rect card = new Rect(x, y, w, cardH);
                Geometry body = RoundedRect(card, 16);
                // glow rim, then body, then bright rim
                dc.DrawGeometry(null, new Pen(
                    Solid(Color.FromArgb(0x30, _accent.R, _accent.G, _accent.B)), 6), body);
                dc.DrawGeometry(Solid(Color.FromArgb(0xEC, 10, 11, 16)), null, body);
                dc.DrawGeometry(null, new Pen(
                    Solid(Color.FromArgb(0x78, _accentBright.R, _accentBright.G, _accentBright.B)), 1.3), body);

                // header: emblem + name + count
                double hy = y + 18;
                Rect emblem = new Rect(x + pad, hy, 42, 42);
                ImageSource icon = _icons[_targetHover];
                if (icon != null)
                {
                    double iw = icon.Width <= 0 ? 42 : icon.Width;
                    double ih = icon.Height <= 0 ? 42 : icon.Height;
                    double fit = Math.Min(38 / iw, 38 / ih);
                    dc.DrawImage(icon, new Rect(
                        emblem.X + (42 - iw * fit) * 0.5,
                        emblem.Y + (42 - ih * fit) * 0.5, iw * fit, ih * fit));
                }
                else DrawMonogram(dc, _items[_targetHover].Label,
                    emblem.X + emblem.Width * 0.5, emblem.Y + emblem.Height * 0.5);

                FormattedText title = new FormattedText(_items[_targetHover].Label,
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFace, 20 * FontScale, Solid(Colors.White), _ppd);
                title.MaxTextWidth = w - pad * 2 - 56;
                title.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(title, new Point(emblem.Right + 12, emblem.Y + 1));
                FormattedText count = new FormattedText(
                    sub.Items.Count + (sub.Items.Count == 1 ? " Game" : " Games"),
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFaceSmall, 11 * FontScale,
                    Solid(Color.FromArgb(0x9E, 0xC9, 0xCC, 0xD6)), _ppd);
                dc.DrawText(count, new Point(emblem.Right + 12, emblem.Y + 27));

                // banner art: the first game in the group that has artwork
                double bx = x + pad, by = hy + 52;
                double bw = w - pad * 2, bh = 106;
                string bannerPath = null;
                foreach (ItemConfig gi in sub.Items)
                {
                    string p = Config.ArtFor(gi.Label);
                    if (!string.IsNullOrEmpty(p) && File.Exists(p)) { bannerPath = p; break; }
                }
                if (bannerPath == null)                             // group with no linked art: try hand-dropped backdrops
                    foreach (ItemConfig gi in sub.Items)
                    {
                        string pb = BackdropsPathFor(gi.Label);
                        if (pb != null) { bannerPath = pb; break; }
                    }
                Geometry bframe = RoundedRect(new Rect(bx, by, bw, bh), 10);
                ImageSource art = null;
                if (bannerPath != null) { try { art = Icons.Get(bannerPath); } catch { art = null; } }
                if (art != null)
                {
                    dc.PushClip(bframe);
                    double aw = art.Width <= 0 ? 1 : art.Width;
                    double ah = art.Height <= 0 ? 1 : art.Height;
                    double fit2 = Math.Max(bw / aw, bh / ah);
                    dc.DrawImage(art, new Rect(
                        bx + (bw - aw * fit2) * 0.5, by + (bh - ah * fit2) * 0.5, aw * fit2, ah * fit2));
                    dc.Pop();
                }
                else
                {
                    // no art yet: show the group emblem inside the banner plate
                    dc.DrawGeometry(Solid(Color.FromArgb(0x3C, _accent.R, _accent.G, _accent.B)), null, bframe);
                    if (icon != null)
                    {
                        double iw = icon.Width <= 0 ? 1 : icon.Width;
                        double ih = icon.Height <= 0 ? 1 : icon.Height;
                        double fit2 = Math.Min(64 / iw, 64 / ih);
                        dc.DrawImage(icon, new Rect(
                            bx + (bw - iw * fit2) * 0.5, by + (bh - ih * fit2) * 0.5, iw * fit2, ih * fit2));
                    }
                }
                dc.DrawGeometry(null, new Pen(Solid(Color.FromArgb(0x30, 255, 255, 255)), 1), bframe);

                // rows: first games with mini cover thumbnails
                double ry = by + bh + 14;
                for (int r2 = 0; r2 < rows; r2++)
                {
                    ItemConfig gi = sub.Items[r2];
                    double tw = 46, th = 27;
                    Rect tr2 = new Rect(x + pad, ry, tw, th);
                    string thumbPath = Config.ArtFor(gi.Label);
                    ImageSource ti = null;
                    if (!string.IsNullOrEmpty(thumbPath)) { try { ti = Icons.Get(thumbPath); } catch { ti = null; } }
                    Geometry tg2 = RoundedRect(tr2, 5);
                    if (ti != null)
                    {
                        dc.PushClip(tg2);
                        double aw = ti.Width <= 0 ? 1 : ti.Width;
                        double ah = ti.Height <= 0 ? 1 : ti.Height;
                        double fit3 = Math.Max(tw / aw, th / ah);
                        dc.DrawImage(ti, new Rect(
                            tr2.X + (tw - aw * fit3) * 0.5, tr2.Y + (th - ah * fit3) * 0.5,
                            aw * fit3, ah * fit3));
                        dc.Pop();
                    }
                    else
                    {
                        dc.DrawGeometry(Solid(Color.FromArgb(0x46, _accent.R, _accent.G, _accent.B)), null, tg2);
                        string mono = string.IsNullOrEmpty(gi.Label) ? "?" :
                            gi.Label.Substring(0, 1).ToUpperInvariant();
                        FormattedText mf = new FormattedText(mono,
                            CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                            _typeFace, 10 * FontScale, Solid(Colors.White), _ppd);
                        mf.TextAlignment = TextAlignment.Center;
                        dc.DrawText(mf, new Point(tr2.X + tw * 0.5, tr2.Y + (th - mf.Height) * 0.5));
                    }
                    dc.DrawGeometry(null, new Pen(Solid(Color.FromArgb(0x3C, 255, 255, 255)), 1), tg2);

                    FormattedText rl = new FormattedText(gi.Label,
                        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        _typeFace, 12.5 * FontScale, Solid(Color.FromArgb(0xE4, 0xE8, 0xEA, 0xF0)), _ppd);
                    rl.MaxTextWidth = w - pad * 2 - tw - 12;
                    rl.Trimming = TextTrimming.CharacterEllipsis;
                    dc.DrawText(rl, new Point(tr2.Right + 12, tr2.Y + (th - rl.Height) * 0.5));
                    ry += 34;
                }

                // divider + "Press [Enter] to open"
                double dy2 = card.Bottom - 44;
                dc.DrawLine(new Pen(Solid(Color.FromArgb(0x22, 255, 255, 255)), 1),
                    new Point(x + pad, dy2), new Point(x + w - pad, dy2));
                FormattedText p1 = new FormattedText("Press",
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFaceSmall, 11 * FontScale,
                    Solid(Color.FromArgb(0xA8, 0xC9, 0xCC, 0xD6)), _ppd);
                FormattedText p2 = new FormattedText("Enter",
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFace, 10.5 * FontScale, Solid(Colors.White), _ppd);
                FormattedText p3 = new FormattedText("to open",
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFaceSmall, 11 * FontScale,
                    Solid(Color.FromArgb(0xA8, 0xC9, 0xCC, 0xD6)), _ppd);
                double rowW = p1.Width + 8 + p2.Width + 15 + 8 + p3.Width;
                double tx = x + (w - rowW) * 0.5;
                double ty2 = dy2 + 13;
                dc.DrawText(p1, new Point(tx, ty2));
                tx += p1.Width + 8;
                Rect pill = new Rect(tx, ty2 - 4, p2.Width + 14, 18);
                dc.DrawRoundedRectangle(null,
                    new Pen(Solid(Color.FromArgb(0xC0, 255, 255, 255)), 1.2), pill, 4, 4);
                dc.DrawText(p2, new Point(tx + 7, ty2));
                tx += pill.Width + 8;
                dc.DrawText(p3, new Point(tx, ty2));
            }
            finally { dc.Pop(); }
        }

        /// <summary>Hero-UI custom chrome: minimize / maximize / close.</summary>
        public Rect ChromeRect(int id)
        {
            double right = ActualWidth - 10;
            return new Rect(right - (4 - id) * 44 + 8, 6, 40, 28);
        }

        public int ChromeHit(Point p)
        {
            for (int id = 3; id >= 1; id--)
            {
                Rect r = ChromeRect(id);
                if (p.X >= r.Left && p.X <= r.Right && p.Y >= r.Top && p.Y <= r.Bottom) return id;
            }
            return 0;
        }

        void DrawChrome(DrawingContext dc)
        {
            for (int id = 1; id <= 3; id++)
            {
                Rect r = ChromeRect(id);
                bool hot = ChromeHover == id;
                byte a = hot ? (byte)0xEE : (byte)0x9A;
                double cx = r.X + r.Width * 0.5, cy = r.Y + r.Height * 0.5;
                if (hot)
                    dc.DrawRectangle(Solid(Color.FromArgb(0x30, 255, 255, 255)), null, r);
                Pen pen = new Pen(Solid(Color.FromArgb(a, 0xE6, 0xE7, 0xEC)), 1.6);
                pen.StartLineCap = PenLineCap.Round;
                pen.EndLineCap = PenLineCap.Round;
                if (pen.CanFreeze) pen.Freeze();
                if (id == 1)            // minimize: horizontal line
                {
                    dc.DrawLine(pen, new Point(cx - 6, cy), new Point(cx + 6, cy));
                }
                else if (id == 2)       // maximize: outlined square
                {
                    Geometry sq = RoundedRect(new Rect(cx - 5.5, cy - 5.5, 11, 11), 1.5);
                    dc.DrawGeometry(null, pen, sq);
                }
                else                    // close: X
                {
                    dc.DrawLine(pen, new Point(cx - 5, cy - 5), new Point(cx + 5, cy + 5));
                    dc.DrawLine(pen, new Point(cx + 5, cy - 5), new Point(cx - 5, cy + 5));
                }
            }
        }

        void DrawFooter(DrawingContext dc, int n)
        {
            double y = Center.Y + _outer + 22;

            if (_pageCount > 1)
            {
                double gap = 15;
                double x0 = Center.X - (_pageCount - 1) * gap * 0.5;
                for (int i = 0; i < _pageCount; i++)
                {
                    Brush dot = i == _page ? Solid(Color.FromArgb(0xE6, _accent.R, _accent.G, _accent.B))
                                           : Solid(Color.FromArgb(0x46, 0xFF, 0xFF, 0xFF));
                    // active dot is a bit bigger
                    double r = i == _page ? 3.4 : 2.4;
                    dc.DrawEllipse(dot, null, new Point(x0 + i * gap, y), r, r);
                }
            }

            string hint;
            if (_pageCount > 1)
            {
                hint = "Scroll = pages \u00B7 T timeline \u00B7 C order \u00B7 W wrapped \u00B7 hold V to talk";
            }
            else if (_centerMode == "gamble")
            {
                hint = "Center dice = gamble \u00B7 T timeline \u00B7 C order \u00B7 W wrapped \u00B7 hold V to talk \u00B7 Esc";
            }
            else
            {
                hint = "Click a slice to launch \u00B7 Hover a series for its games \u00B7 T timeline \u00B7 C order \u00B7 hold V to talk \u00B7 Esc";
            }
            if (_centerMode == "back") hint = hint.Replace("\u00B7 Esc", "\u00B7 Center = back \u00B7 Esc");
            var ft = new FormattedText(hint, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                _typeFaceSmall, 10.5 * FontScale, Solid(Color.FromArgb(0x7A, 0xFF, 0xFF, 0xFF)), _ppd);
            ft.MaxTextWidth = Math.Max(320, ActualWidth - 40);
            ft.TextAlignment = TextAlignment.Center;
            dc.DrawText(ft, new Point(Center.X - ft.MaxTextWidth * 0.5, y + 10));
        }

        /// <summary>Steam playtime formatted as hours.</summary>
        static string HoursText(double minutes)
        {
            double h = minutes / 60.0;
            if (h >= 10) return h.ToString("0") + " h";
            return h.ToString("0.#") + " h";
        }

        /// <summary>Living covers: artwork of the hovered game fills the centre
        /// with a slow Ken Burns drift + a scrim so the label stays readable.</summary>
        void DrawCenterArt(DrawingContext dc)
        {
            if (_art == null || _targetHover < 0 || _targetHover != _artFor) return;
            int n = _items == null ? 0 : _items.Count;
            if (n == 0 || _targetHover >= n) return;

            double chord = CenterRadius * 2 * 0.78;

            Geometry artClip = new EllipseGeometry(Center, CenterRadius - 1.4, CenterRadius - 1.4);
            if (artClip.CanFreeze) artClip.Freeze();
            dc.PushClip(artClip);
            double kb = 1.0 + 0.05 * Math.Sin(_frame / 120.0);   // slow zoom drift
            double iw = _art.Width <= 0 ? 2 : _art.Width;
            double ih = _art.Height <= 0 ? 2 : _art.Height;
            double cover = Math.Max(CenterRadius * 2 / iw, CenterRadius * 2 / ih) * kb;
            Rect ar = new Rect(Center.X - iw * cover * 0.5, Center.Y - ih * cover * 0.5,
                iw * cover, ih * cover);
            dc.DrawImage(_art, ar);

            // vertical scrim toward the lower arc so the label stays readable
            LinearGradientBrush scrim = new LinearGradientBrush();
            scrim.StartPoint = new Point(0, 0);
            scrim.EndPoint = new Point(0, 1);
            scrim.GradientStops.Add(new GradientStop(Color.FromArgb(0, 8, 9, 14), 0.42));
            scrim.GradientStops.Add(new GradientStop(Color.FromArgb(200, 8, 9, 14), 1));
            scrim.Freeze();
            dc.DrawEllipse(scrim, null, Center, CenterRadius, CenterRadius);
            dc.Pop(); // clip

            // hovered game's name pinned to the lower arc of the circle
            FormattedText hl = new FormattedText(_items[_targetHover].Label,
                CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                _typeFace, 10 * FontScale, Solid(Color.FromArgb(0xF2, 255, 255, 255)), _ppd);
            hl.MaxTextWidth = chord;
            hl.Trimming = TextTrimming.CharacterEllipsis;
            hl.TextAlignment = TextAlignment.Center;
            double ly = Center.Y + CenterRadius * 0.64;
            dc.DrawText(hl, new Point(Center.X - chord * 0.5, ly - hl.Height * 0.5));
        }

        /// <summary>Kick off the info-card fade for the hovered slice.</summary>
        void DrawInfoCard(DrawingContext dc, int n)
        {
            if (_infoT < 0.02 || _targetHover < 0 || _targetHover >= n || _items == null) return;
            double t = EaseOutCubic(_infoT);
            ItemConfig it = _items[_targetHover];
            if (it == null) return;
            // hub group slice: the right-side hero panel shows its games instead
            if (_hubCount != null && _hubCount[_targetHover] > 0) return;

            string desc = it.Desc;
            if (desc != null)
            {
                desc = desc.Trim();
                if (desc.Length > 240) desc = desc.Substring(0, 240) + "\u2026";
            }

            // meta line: playtime · year · universe
            string meta = "";
            double mins = Config.MinutesFor(it.Label);
            if (mins > 0) meta = HoursText(mins) + "  \u00B7  ";
            if (!string.IsNullOrEmpty(it.Date) && it.Date.Length >= 4 && char.IsDigit(it.Date[0]))
            {
                string year = it.Date.Substring(0, 4);
                if (meta.Length == 0) meta = "";
                meta += year;
            }
            else if (mins > 0) meta = meta.TrimEnd(' ', '\u00B7', ' ');

            dc.PushOpacity(t);
            try
            {
                double w = Math.Min(450, Math.Max(240, ActualWidth - 80));
                double x = Center.X - w * 0.5;
                double y = Center.Y + _outer + 44 + 8 * (1 - t);
                double lineH = 13.5 * FontScale;
                double descLines = string.IsNullOrEmpty(desc) ? 0 : 2;
                double pad = 12;
                double cardH = pad + 19 * FontScale
                    + (descLines > 0 ? descLines * lineH + 6 : 0)
                    + (meta.Length > 0 ? 15 * FontScale + 4 : 0) + pad - 4;

                Rect card = new Rect(x, y, w, cardH);
                dc.DrawRoundedRectangle(
                    Solid(Color.FromArgb(232, 10, 11, 16)), 
                    new Pen(Solid(Color.FromArgb(90, _accent.R, _accent.G, _accent.B)), 1.2),
                    card, 12, 12);

                // title
                FormattedText title = new FormattedText(it.Label,
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFace, 13.5 * FontScale, Solid(Colors.White), _ppd);
                title.MaxTextWidth = w - pad * 2 - (string.IsNullOrEmpty(it.Universe) ? 0 : 74);
                title.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(title, new Point(x + pad, y + pad - 3));

                // universe chip (top-right)
                if (!string.IsNullOrEmpty(it.Universe))
                {
                    FormattedText ut = new FormattedText("\u2726 " + it.Universe,
                        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        _typeFaceSmall, 8.5 * FontScale,
                        Solid(Color.FromArgb(235, _accentBright.R, _accentBright.G, _accentBright.B)), _ppd);
                    double uw = ut.Width + 12;
                    double uy = y + pad - 5;
                    dc.DrawRoundedRectangle(
                        Solid(Color.FromArgb(60, _accent.R, _accent.G, _accent.B)),
                        new Pen(Solid(Color.FromArgb(120, _accentBright.R, _accentBright.G, _accentBright.B)), 1),
                        new Rect(x + w - pad - uw, uy, uw, 17), 8.5, 8.5);
                    dc.DrawText(ut, new Point(x + w - pad - uw + 6, uy));
                }

                double cy2 = y + pad + 19 * FontScale - 2;
                if (descLines > 0)
                {
                    FormattedText dt = new FormattedText(desc,
                        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        _typeFaceSmall, 10.5 * FontScale,
                        Solid(Color.FromArgb(0xC8, 0xC9, 0xCC, 0xD4)), _ppd);
                    dt.MaxTextWidth = w - pad * 2;
                    dt.MaxTextHeight = descLines * lineH + 2;
                    dt.Trimming = TextTrimming.CharacterEllipsis;
                    dc.DrawText(dt, new Point(x + pad, cy2));
                    cy2 += descLines * lineH + 5;
                }
                if (meta.Length > 0)
                {
                    FormattedText mt = new FormattedText(meta,
                        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        _typeFaceSmall, 10 * FontScale,
                        Solid(Color.FromArgb(230, _accentBright.R, _accentBright.G, _accentBright.B)), _ppd);
                    dc.DrawText(mt, new Point(x + pad, cy2));
                }
            }
            finally { dc.Pop(); }
        }

        /// <summary>Steam playtime as a pill "above the franchise slice", also
        /// shown for pop-out children when the cursor is on one.</summary>
        void DrawPlaytimeWedge(DrawingContext dc, int n)
        {
            if (_closing || _frCount == null || n == 0) return;

            string label = null;
            double angle = 0;
            double t = 0;

            if (_subPT >= 0 && _subPT < n && _subIC >= 0 &&
                _items[_subPT].Franchise != null && _subIC < _items[_subPT].Franchise.Count &&
                _frCount[_subPT] > 0)
            {
                label = _items[_subPT].Franchise[_subIC].Label;
                double fan = FanSpan(_frCount[_subPT]);
                angle = FanChildAngle(SliceCenterAngle(_subPT), fan, _frCount[_subPT], _subIC);
                t = Math.Max(_subA, Math.Min(1, _hoverA[_subPT]));
            }
            else if (_targetHover >= 0 && _targetHover < n && _frCount[_targetHover] > 0)
            {
                label = _items[_targetHover].Label;
                angle = SliceCenterAngle(_targetHover);
                t = _hoverA[_targetHover];
            }
            if (string.IsNullOrEmpty(label) || t < 0.05) return;

            double mins = Config.MinutesFor(label);
            if (mins <= 0) return;

            double a = angle * Math.PI / 180.0;
            double radius = _outer + 88;
            Point c = new Point(Center.X + radius * Math.Cos(a), Center.Y + radius * Math.Sin(a));
            double pw = 54, ph = 17;
            Rect pillR = new Rect(c.X - pw * 0.5, c.Y - ph * 0.5, pw, ph);

            dc.PushOpacity(Math.Min(1, t * 1.4));
            try
            {
                Geometry pill = RoundedRect(pillR, ph * 0.5);
                dc.DrawGeometry(
                    Solid(Color.FromArgb(215, _accent.R, _accent.G, _accent.B)),
                    new Pen(Solid(Color.FromArgb(235, _accentBright.R, _accentBright.G, _accentBright.B)), 1.2),
                    pill);
                FormattedText ft = new FormattedText(HoursText(mins),
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFace, 10 * FontScale, Solid(Colors.White), _ppd);
                ft.TextAlignment = TextAlignment.Center;
                dc.DrawText(ft, new Point(c.X - ft.Width * 0.5, c.Y - ft.Height * 0.5));
            }
            finally { dc.Pop(); }
        }

        /// <summary>Franchises as constellations: thin star lines from the
        /// series anchor out to each pop-out "planet", twinkling stars.</summary>
        void DrawConstellations(DrawingContext dc, int n)
        {
            if (_frCount == null) return;
            double mid = (InnerRadius + _outer) * 0.5;
            for (int i = 0; i < n && i < _frCount.Length; i++)
            {
                int m = _frCount[i];
                if (m == 0 || _items[i].Franchise == null) continue;
                double h = _hoverA[i];
                if (h < 0.04) continue;
                double parentAngle = SliceCenterAngle(i);
                Point from = Polar(Center, mid, parentAngle);
                double tIdx = EaseOutCubic(Clamp(h, 0, 1));
                double r0 = _outer - 4 + 10 * tIdx;
                double r1 = _outer + 6 + 50 * tIdx;
                double midR = (r0 + r1) * 0.5;
                double fan = FanSpan(m);

                for (int j = 0; j < m; j++)
                {
                    double tj = EaseOutCubic(Clamp(h * 1.25 - j * 0.08, 0, 1));
                    if (tj <= 0.02) continue;
                    double a = FanChildAngle(parentAngle, fan, m, j);
                    Point to = Polar(Center, midR, a);
                    bool lit = _subA > 0.03 && _subPC == i && _subIC == j;
                    byte alpha = (byte)Math.Min(220, 66 * tj * (lit ? 2.4 : 1));
                    Pen linePen = new Pen(Solid(Color.FromArgb(alpha,
                        _accentBright.R, _accentBright.G, _accentBright.B)), 1.1);
                    if (linePen.CanFreeze) linePen.Freeze();
                    dc.DrawLine(linePen, from, to);

                    // twinkling "planet" star at the pop-out anchor
                    double tw = 1.2 + 0.9 * Math.Sin(_frame / 9.0 + j * 1.7);
                    dc.DrawEllipse(Solid(Color.FromArgb(
                        (byte)(195 * tj), _accentBright.R, _accentBright.G, _accentBright.B)),
                        null, to, Math.Max(0.6, tw), Math.Max(0.6, tw));
                    dc.DrawEllipse(Solid(Color.FromArgb((byte)(230 * tj), 255, 255, 255)),
                        null, to, 1, 1);
                }

                // system star in the parent slice
                double glowR = 3.4 + 2.2 * h;
                dc.DrawEllipse(Solid(Color.FromArgb((byte)(120 * h),
                    _accentBright.R, _accentBright.G, _accentBright.B)), null, from, glowR, glowR);
                dc.DrawEllipse(Solid(Color.FromArgb((byte)(255 * h), 255, 255, 255)),
                    null, from, 1.7, 1.7);
            }
        }

        /// <summary>Multiverse: dashed links between same-universe primaries.</summary>
        void DrawUniverseLinks(DrawingContext dc, int n)
        {
            if (_items == null) return;
            // radius outside the centre circle so the links stay visible
            double mid = Math.Max(InnerRadius + 34, _outer * 0.72);
            for (int i = 0; i < n; i++)
            {
                string ui = _items[i].Universe;
                if (string.IsNullOrEmpty(ui)) continue;
                for (int j = i + 1; j < n; j++)
                {
                    if (string.IsNullOrEmpty(_items[j].Universe) || _items[j].Universe != ui) continue;
                    Point a = Polar(Center, mid, SliceCenterAngle(i));
                    Point b = Polar(Center, mid, SliceCenterAngle(j));
                    int alpha = 52 + (int)(16 * Math.Sin(_frame / 19.0 + i));
                    Pen p = new Pen(Solid(Color.FromArgb((byte)alpha,
                        _accentBright.R, _accentBright.G, _accentBright.B)), 1.2);
                    p.DashStyle = DashStyles.Dash;
                    if (p.CanFreeze) p.Freeze();
                    dc.DrawLine(p, a, b);
                    Color dot = Color.FromArgb(190, _accentBright.R, _accentBright.G, _accentBright.B);
                    dc.DrawEllipse(Solid(dot), null, a, 2, 2);
                    dc.DrawEllipse(Solid(dot), null, b, 2, 2);
                }
            }
        }

        void DrawListening(DrawingContext dc)
        {
            if (!_listening) return;
            double pulse = 0.5 + 0.5 * Math.Sin(_frame / 3.5);
            double R = CenterRadius + 6 + 3 * pulse;
            Pen p = new Pen(Solid(Color.FromArgb(
                (byte)(110 + 110 * pulse), _accentBright.R, _accentBright.G, _accentBright.B)), 2.6);
            if (p.CanFreeze) p.Freeze();
            dc.DrawEllipse(null, p, Center, R, R);

            FormattedText ft = new FormattedText("Listening\u2026",
                CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                _typeFace, 11 * FontScale, Solid(Colors.White), _ppd);
            ft.TextAlignment = TextAlignment.Center;
            double ty = Center.Y - CenterRadius - 30;
            dc.DrawRoundedRectangle(Solid(Color.FromArgb(190, 10, 11, 16)), null,
                new Rect(Center.X - ft.Width * 0.5 - 9, ty - 4, ft.Width + 18, ft.Height + 8), 10, 10);
            dc.DrawText(ft, new Point(Center.X - ft.Width * 0.5, ty));
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            _ppd = newDpi.PixelsPerDip;
            base.OnDpiChanged(oldDpi, newDpi);
        }
    }
}

