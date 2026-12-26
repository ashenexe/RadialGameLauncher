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

        // hero-UI restyle: background art, chrome buttons, hub group panel
        BitmapSource _bg;                 // user-supplied background image (Background folder)
        bool _bgTried;
        int[] _hubCount;                  // games inside each hub group slice
        Dictionary<string, GroupConfig> _subCache =
            new Dictionary<string, GroupConfig>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, BitmapSource> _thumbCache =
            new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

        // reference redesign: full-bleed cover art per wedge (null slice = glass fallback)
        ImageSource[] _fills;
        Dictionary<string, BitmapSource> _fillCache =
            new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

        double _outer = 240;
        int _pageCount = 1;
        int _page = 0;
        double _slicePad = 1.6;           // degrees of gap between slices

        double _openT;
        double _closeT;
        bool _closing;
        double _centerHover;

        Color _accent = Color.FromRgb(0x87, 0x3D, 0xFF);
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
            int n = _items.Count;
            _hoverA = new double[n];
            _icons = new ImageSource[n];
            _frCount = new int[n];
            _frIcons = new ImageSource[n][];
            _hubCount = new int[n];
            _fills = new ImageSource[n];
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
                    // reference wheel: group wedges fill with the group's key art
                    _fills[i] = LoadFillBitmap(GroupArtFor(sub));
                }
                else
                {
                    _hubCount[i] = -1;
                    // game wedges fill with the game's own cover art
                    _fills[i] = LoadFillBitmap(Config.ArtFor(_items[i].Label));
                }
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
            _targetHover = _closing ? -1 : rawHover;
            if (_closing) _closeT = Math.Min(1, _closeT + dt / 0.13);
            else _openT = Math.Min(1, _openT + dt / 0.22);
            if (_burstT > 0) _burstT = Math.Max(0, _burstT - dt / 0.35);
            _frame++;

            double k = Math.Min(1, dt * 20);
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
                else if (_targetHover >= 0 && _artSubFor >= 0)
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
            if (i < 0 || _items == null || i >= _items.Count)
            {
                DropArt();
                return;
            }
            if (_artFor == i && _artSubFor == -1) return;
            string artPath = Config.ArtFor(_items[i].Label);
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
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _artBusy = false;
                    if (_targetHover != idx || _subIT >= 0) return;
                    _art = img;
                    _artFor = idx;
                    _artSubFor = -1;
                    _artAccent = acc;
                    ApplyArtAccent(acc);
                    InvalidateVisual();
                }));
            });
        }

        void HoverSubChanged(int parent, int child)
        {
            if (parent < 0 || _items == null || parent >= _items.Count) { DropArt(); return; }
            if (_items[parent].Franchise == null || child < 0 || child >= _items[parent].Franchise.Count)
            {
                DropArt();
                return;
            }
            if (_artFor == parent && _artSubFor == child) return;
            string artPath = Config.ArtFor(_items[parent].Franchise[child].Label);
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
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _artBusy = false;
                    if (_targetHover != p || _subIT != c) return;
                    _art = img;
                    _artFor = p;
                    _artSubFor = c;
                    _artAccent = acc;
                    ApplyArtAccent(acc);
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
            if (_bg != null)
            {
                double iw = _bg.Width <= 0 ? 1 : _bg.Width;
                double ih = _bg.Height <= 0 ? 1 : _bg.Height;
                double fit = Math.Max(ActualWidth / iw, ActualHeight / ih);
                double dw = iw * fit, dh = ih * fit;
                dc.DrawImage(_bg, new Rect((ActualWidth - dw) * 0.5, (ActualHeight - dh) * 0.5, dw, dh));
                // scrim so wheel + text stay readable over the photo
                dc.DrawRectangle(
                    Solid(Color.FromArgb(0x66, 0, 0, 0)), null,
                    new Rect(0, 0, ActualWidth, ActualHeight));
            }
            DrawDim(dc);
            dc.PushTransform(new ScaleTransform(scale, scale, Center.X, Center.Y));
            DrawBloom(dc);
            DrawSlices(dc, n);
            DrawSpinSlice(dc);
            DrawUniverseLinks(dc, n);
            DrawItems(dc, n);
            DrawFranchisePopups(dc, n);
            DrawConstellations(dc, n);
            DrawPlaytimeWedge(dc, n);
            DrawCenter(dc);
            DrawInfoCard(dc, n);
            DrawFooter(dc, n);
            DrawListening(dc);
            dc.Pop();
            dc.Pop();

            // unscaled overlays: hero group panel + window chrome buttons
            dc.PushOpacity(fade);
            if (!_closing) DrawGroupPanel(dc, n);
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
            GroupConfig cached;
            if (_subCache.TryGetValue(name, out cached)) return cached;
            GroupConfig g = Config.LoadSubWheel(name, _group);
            _subCache[name] = g;
            return g;
        }

        /// <summary>First game in a sub-wheel that has local cover art (null if none).</summary>
        static string GroupArtFor(GroupConfig sub)
        {
            if (sub == null || sub.Items == null) return null;
            foreach (ItemConfig gi in sub.Items)
            {
                string p = Config.ArtFor(gi.Label);
                if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
            }
            return null;
        }

        /// <summary>Cached, downscaled decode of an art file for wedge fills.
        /// Decoded small so a 22-slice hub loads instantly and stays light.</summary>
        BitmapSource LoadFillBitmap(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            BitmapSource cached;
            if (_fillCache.TryGetValue(path, out cached)) return cached;
            BitmapSource img = null;
            try
            {
                BitmapImage bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.UriSource = new Uri(path);
                bi.DecodePixelWidth = 520;
                bi.EndInit();
                if (bi.CanFreeze) bi.Freeze();
                img = bi;
            }
            catch { img = null; }
            _fillCache[path] = img;
            return img;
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
            dim.GradientStops.Add(new GradientStop(Color.FromArgb(0x7A, 0, 0, 0), 0.0));
            dim.GradientStops.Add(new GradientStop(Color.FromArgb(0xB4, 0, 0, 0), 0.55));
            dim.GradientStops.Add(new GradientStop(Color.FromArgb(0xE0, 0, 0, 0), 1.0));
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

                // reference wheel: full-bleed cover art fills the wedge when we have it;
                // otherwise the classic glass fill stays. Stroke drawn on top either way.
                Color strokeCol = Lerp(_sliceStroke, _hoverStroke, h);
                Pen pen = new Pen(Solid(strokeCol), _sliceStrokeW + 1.2 * h);
                if (pen.CanFreeze) pen.Freeze();
                ImageSource fillArt = _fills != null && i < _fills.Length ? _fills[i] : null;
                if (fillArt != null)
                {
                    dc.PushClip(geo);
                    double scale = 1.0 + 0.045 * h;
                    double r0 = InnerRadius - 26;                    // bleed under the hub ring
                    double rr = r1 - r0;
                    double midR = (r0 + r1) * 0.5;
                    double arcLen = midR * ((a1 - a0) * Math.PI / 180.0);
                    double wBox = (arcLen + 26) * scale, hBox = (rr + 26) * scale;
                    Point mid = Polar(Center, midR, center);
                    double iw = fillArt.Width <= 0 ? 1 : fillArt.Width;
                    double ih = fillArt.Height <= 0 ? 1 : fillArt.Height;
                    double fitA = Math.Max(wBox / iw, hBox / ih);
                    dc.DrawImage(fillArt, new Rect(
                        mid.X - iw * fitA * 0.5, mid.Y - ih * fitA * 0.5, iw * fitA, ih * fitA));

                    // dark scrim so separators + hub text stay readable, heavier near the hub
                    RadialGradientBrush scrim = new RadialGradientBrush();
                    scrim.MappingMode = BrushMappingMode.Absolute;
                    scrim.Center = Center;
                    scrim.GradientOrigin = Center;
                    scrim.RadiusX = _outer; scrim.RadiusY = _outer;
                    scrim.GradientStops.Add(new GradientStop(Color.FromArgb(0xB0, 0, 0, 0), InnerRadius / _outer));
                    scrim.GradientStops.Add(new GradientStop(Color.FromArgb(0x30, 0, 0, 0), 0.62));
                    scrim.GradientStops.Add(new GradientStop(Color.FromArgb(0x50, 0, 0, 0), 1.0));
                    scrim.Freeze();
                    dc.DrawGeometry(scrim, null, geo);
                    dc.Pop(); // clip
                    dc.DrawGeometry(null, pen, geo);
                }
                else
                {
                    Brush fill = WheelRadial(
                        Lerp(SliceFillIn(i), HoverFillIn(i), h),
                        Lerp(SliceFillOut(i), HoverFillOut(i), h));
                    dc.DrawGeometry(fill, pen, geo);
                }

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
                // outer violet glow
                dc.DrawEllipse(null,
                    new Pen(Solid(Color.FromArgb((byte)(_ringAlpha * 0.35), _accent.R, _accent.G, _accent.B)), 9),
                    Center, _outer + 5, _outer + 5);
                dc.DrawEllipse(null,
                    new Pen(Solid(Color.FromArgb((byte)_ringAlpha, _accentBright.R, _accentBright.G, _accentBright.B)), 1.6),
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

                // reference wheel: when cover art fills this wedge, the art IS the label —
                // no tile, no name chip, no count. Franchise badge still shows below.
                double tile = TileSizeBase + 4 * h;
                Rect tr = new Rect(anchor.X - tile * 0.5, anchor.Y - tile * 0.5 - 2, tile, tile);
                double corner = tile * 0.22;
                if (_fills == null || _fills[i] == null)
                {

                // iOS-style rounded-square tile: icon fills the tile, no border
                tile = TileSizeBase + 4 * h;
                tr = new Rect(anchor.X - tile * 0.5, anchor.Y - tile * 0.5 - 2, tile, tile);
                corner = tile * 0.22;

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

                // Label chip + text under the tile
                Color labelCol = Lerp(Color.FromArgb(0xD4, 0xDA, 0xDD, 0xE4), Colors.White, h);
                double chipH = 19 * FontScale;
                FormattedText ft = new FormattedText(_items[i].Label,
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFace, 12.5 * FontScale, Solid(labelCol), _ppd);
                ft.MaxTextWidth = labelWidth;
                ft.MaxTextHeight = 18 * FontScale + 2;
                ft.Trimming = TextTrimming.CharacterEllipsis;
                ft.TextAlignment = TextAlignment.Center;

                if (_capsuleA > 0)
                {
                    double cw = Math.Min(ft.Width, labelWidth) + 16;
                    Rect chip = new Rect(anchor.X - cw * 0.5, anchor.Y + tile * 0.5 + 4, cw, chipH);
                    dc.DrawRoundedRectangle(Solid(Color.FromArgb((byte)_capsuleA, 5, 6, 9)), null, chip, 9.5, 9.5);
                }
                dc.DrawText(ft, new Point(anchor.X - labelWidth * 0.5,
                    anchor.Y + tile * 0.5 + 4 + (chipH - ft.Height) * 0.5));

                // hub group: "N Games" count under the label (hero UI)
                if (_hubCount != null && _hubCount[i] > 0)
                {
                    FormattedText cf = new FormattedText(
                        _hubCount[i] + (_hubCount[i] == 1 ? " Game" : " Games"),
                        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        _typeFaceSmall, 9.5 * FontScale,
                        Solid(Lerp(Color.FromArgb(0x8D, 0xDA, 0xDD, 0xE8),
                                   Color.FromArgb(0xD6, 0xFF, 0xFF, 0xFF), h)), _ppd);
                    cf.TextAlignment = TextAlignment.Center;
                    dc.DrawText(cf, new Point(anchor.X - labelWidth * 0.5,
                        anchor.Y + tile * 0.5 + 4 + chipH + 2.5));
                }
                } // end no-art fallback branch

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
            DrawCenterArt(dc);

            if (_group == null) return;

            bool gamble = _centerMode == "gamble";
            bool back = _centerMode == "back";
            double chord = CenterRadius * 2 * 0.78;

            if (gamble)
            {
                // ---- reference: dark orb + violet ring + emblem, gamble preserved ----
                double idle = 0.5 + 0.5 * Math.Sin(_frame / 18.0);
                double glow = 0.35 + 0.4 * _centerHover + 0.15 * idle;
                double ringR = CenterRadius + 1.5;

                // outer glow halo (pulsing purple)
                RadialGradientBrush halo = new RadialGradientBrush();
                halo.MappingMode = BrushMappingMode.Absolute;
                halo.Center = Center; halo.GradientOrigin = Center;
                halo.RadiusX = CenterRadius + 16; halo.RadiusY = CenterRadius + 16;
                halo.GradientStops.Add(new GradientStop(
                    Color.FromArgb((byte)(90 * glow), _accent.R, _accent.G, _accent.B), 0.55));
                halo.GradientStops.Add(new GradientStop(
                    Color.FromArgb(0, _accent.R, _accent.G, _accent.B), 1.0));
                halo.Freeze();
                dc.DrawEllipse(halo, null, Center, CenterRadius + 16, CenterRadius + 16);

                // dark translucent orb body
                RadialGradientBrush orb = new RadialGradientBrush();
                orb.MappingMode = BrushMappingMode.Absolute;
                orb.Center = Center; orb.GradientOrigin = new Point(Center.X, Center.Y - CenterRadius * 0.6);
                orb.RadiusX = CenterRadius * 1.6; orb.RadiusY = CenterRadius * 1.6;
                orb.GradientStops.Add(new GradientStop(Color.FromArgb(0xEE, 0x0E, 0x0F, 0x16), 0));
                orb.GradientStops.Add(new GradientStop(Color.FromArgb(0xF2, 0x06, 0x07, 0x0C), 1));
                orb.Freeze();
                dc.DrawEllipse(orb, new Pen(Solid(Color.FromArgb(
                    (byte)(180 + 60 * _centerHover), _accent.R, _accent.G, _accent.B)), 2.2), Center, CenterRadius, CenterRadius);

                // inner violet ring (thinner, glowing)
                Pen innerRing = new Pen(Solid(Color.FromArgb(
                    (byte)(120 + 100 * _centerHover), _accentBright.R, _accentBright.G, _accentBright.B)), 1.2);
                if (innerRing.CanFreeze) innerRing.Freeze();
                dc.DrawEllipse(null, innerRing, Center, ringR - 3, ringR - 3);

                // emblem in the center (RadialLauncher identity)
                if (_groupIcon != null)
                {
                    double box = CenterRadius * 0.95;
                    double iw = _groupIcon.Width <= 0 ? box : _groupIcon.Width;
                    double ih = _groupIcon.Height <= 0 ? box : _groupIcon.Height;
                    double fit = Math.Min(box / iw, box / ih);
                    Rect ir = new Rect(Center.X - iw * fit * 0.5, Center.Y - 4 - ih * fit * 0.5, iw * fit, ih * fit);
                    dc.PushOpacity(0.92);
                    dc.DrawImage(_groupIcon, ir);
                    dc.Pop();
                }
                else
                {
                    DrawMonogram(dc, _group == null ? "RL" : _group.Name, Center.X, Center.Y - 4);
                }

                // tiny hint on hover
                if (_centerHover > 0.25)
                {
                    FormattedText gt = new FormattedText("random game",
                        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        _typeFaceSmall, 8.5 * FontScale,
                        Solid(Color.FromArgb((byte)(0x90 * _centerHover), 0xC9, 0xCC, 0xD6)), _ppd);
                    gt.TextAlignment = TextAlignment.Center;
                    dc.DrawText(gt, new Point(Center.X - gt.Width * 0.5, Center.Y + CenterRadius * 0.55));
                }
                return;
            }

            if (back)
            {
                // ---- back button: chevron + group name ----
                double ax = Center.X, ay = Center.Y - 4;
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

                FormattedText bt = new FormattedText("Back",
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFace, 11 * FontScale, Solid(Color.FromArgb(0xC8, 0xE6, 0xE7, 0xEC)), _ppd);
                bt.TextAlignment = TextAlignment.Center;
                dc.DrawText(bt, new Point(ax - bt.Width * 0.5, ay + 18));
            }
            else if (_groupIcon != null)
            {
                double box = 32;
                double iw = _groupIcon.Width <= 0 ? box : _groupIcon.Width;
                double ih = _groupIcon.Height <= 0 ? box : _groupIcon.Height;
                double fit = Math.Min(box / iw, box / ih);
                Rect ir = new Rect(
                    Center.X - iw * fit * 0.5,
                    Center.Y - 26 - ih * fit * 0.5,
                    iw * fit, ih * fit);
                dc.DrawImage(_groupIcon, ir);
            }
            else
            {
                DrawMonogram(dc, _group.Name, Center.X, Center.Y - 12);
            }

            if (_groupIcon != null || !back)
            {
                FormattedText name = new FormattedText(_group.Name ?? "Group",
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFace, 11.5 * FontScale, Solid(Color.FromArgb(0xD0, 0xE6, 0xE7, 0xEC)), _ppd);
                name.MaxTextWidth = chord;
                name.MaxTextHeight = 26;
                name.Trimming = TextTrimming.CharacterEllipsis;
                name.TextAlignment = TextAlignment.Center;
                dc.DrawText(name, new Point(Center.X - chord * 0.5, Center.Y + 10));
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
                double cx = r.X + r.Width * 0.5, cy = r.Y + r.Height * 0.5;
                double rad = 13;
                // close (id==3) is the prominent glowing one like the mock
                bool isClose = (id == 3);
                Color ringCol = isClose ? _accentBright : Color.FromRgb(0xE6, 0xE7, 0xEC);
                byte ringA = hot ? (byte)0xFF : (byte)(isClose ? 0xDD : 0x88);
                byte fillA = hot ? (byte)0x40 : (byte)0x18;

                if (isClose && hot)
                {
                    // violet glow halo behind close button
                    RadialGradientBrush halo = new RadialGradientBrush();
                    halo.MappingMode = BrushMappingMode.Absolute;
                    halo.Center = new Point(cx, cy); halo.GradientOrigin = new Point(cx, cy);
                    halo.RadiusX = rad + 10; halo.RadiusY = rad + 10;
                    halo.GradientStops.Add(new GradientStop(Color.FromArgb(0x60, _accent.R, _accent.G, _accent.B), 0.4));
                    halo.GradientStops.Add(new GradientStop(Color.FromArgb(0, _accent.R, _accent.G, _accent.B), 1.0));
                    halo.Freeze();
                    dc.DrawEllipse(halo, null, new Point(cx, cy), rad + 10, rad + 10);
                }

                // circular button body
                dc.DrawEllipse(Solid(Color.FromArgb(fillA, 0xFF, 0xFF, 0xFF)), null, new Point(cx, cy), rad, rad);
                Pen ring = new Pen(Solid(Color.FromArgb(ringA, ringCol.R, ringCol.G, ringCol.B)), isClose ? 2 : 1.4);
                if (ring.CanFreeze) ring.Freeze();
                dc.DrawEllipse(null, ring, new Point(cx, cy), rad, rad);

                Pen glyph = new Pen(Solid(Color.FromArgb(
                    (byte)(hot ? 0xFF : 0xDD), 0xE6, 0xE7, 0xEC)), 1.6);
                glyph.StartLineCap = PenLineCap.Round;
                glyph.EndLineCap = PenLineCap.Round;
                if (glyph.CanFreeze) glyph.Freeze();

                if (id == 1)            // minimize: horizontal line
                {
                    dc.DrawLine(glyph, new Point(cx - 5, cy), new Point(cx + 5, cy));
                }
                else if (id == 2)       // maximize: outlined square
                {
                    Geometry sq = RoundedRect(new Rect(cx - 4.5, cy - 4.5, 9, 9), 1.2);
                    dc.DrawGeometry(null, glyph, sq);
                }
                else                    // close: X
                {
                    dc.DrawLine(glyph, new Point(cx - 4.5, cy - 4.5), new Point(cx + 4.5, cy + 4.5));
                    dc.DrawLine(glyph, new Point(cx + 4.5, cy - 4.5), new Point(cx - 4.5, cy + 4.5));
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

            // hover delay: don't swap video/desc on brief passes — only commit after stable
            // (we approximate by gating the fade; _infoT already smooths the transition)

            dc.PushOpacity(t);
            try
            {
                double w = Math.Max(300, Math.Min(520, 0.43 * ActualWidth));
                double x = Math.Max(ActualWidth - w - 40, Center.X + _outer + 24);
                double y = Math.Max(36, (ActualHeight - 520) / 2);
                double pad = 18;

                Rect card = new Rect(x, y, w, 520);
                Geometry body = RoundedRect(card, 14);
                // glow rim + glass body + bright rim
                dc.DrawGeometry(null, new Pen(
                    Solid(Color.FromArgb(0x30, _accent.R, _accent.G, _accent.B)), 8), body);
                dc.DrawGeometry(Solid(Color.FromArgb(0xDD, 8, 9, 14)), null, body);
                dc.DrawGeometry(null, new Pen(
                    Solid(Color.FromArgb(0x60, _accentBright.R, _accentBright.G, _accentBright.B)), 1.2), body);

                // A. title — large serif gold/champagne
                Typeface serif = new Typeface("Georgia");
                FormattedText title = new FormattedText(it.Label,
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    serif, 26 * FontScale, Solid(Color.FromRgb(0xE8, 0xD9, 0xA8)), _ppd);
                title.MaxTextWidth = w - pad * 2;
                title.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(title, new Point(x + pad, y + pad));

                // B. genre pill
                string genre = string.IsNullOrEmpty(it.Universe) ? "Game" : it.Universe;
                FormattedText gt = new FormattedText("\u25C6  " + genre,
                    CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    _typeFaceSmall, 9.5 * FontScale,
                    Solid(Color.FromArgb(0xDD, _accentBright.R, _accentBright.G, _accentBright.B)), _ppd);
                double gw = gt.Width + 16;
                Rect gpill = new Rect(x + pad, y + pad + 34, gw, 20);
                dc.DrawRoundedRectangle(
                    Solid(Color.FromArgb(0x40, _accent.R, _accent.G, _accent.B)),
                    new Pen(Solid(Color.FromArgb(0x90, _accentBright.R, _accentBright.G, _accentBright.B)), 1),
                    gpill, 10, 10);
                dc.DrawText(gt, new Point(gpill.X + 8, gpill.Y + (20 - gt.Height) * 0.5));

                // C. 16:9 media box
                double mx = x + pad, my = y + pad + 62;
                double mw = w - pad * 2, mh = mw * 9.0 / 16.0;
                Rect media = new Rect(mx, my, mw, mh);
                Geometry mframe = RoundedRect(media, 10);

                string artPath = Config.ArtFor(it.Label);
                ImageSource art = null;
                if (!string.IsNullOrEmpty(artPath)) { try { art = Icons.Get(artPath); } catch { art = null; } }
                if (art != null)
                {
                    dc.PushClip(mframe);
                    double aw = art.Width <= 0 ? 1 : art.Width;
                    double ah = art.Height <= 0 ? 1 : art.Height;
                    double fit = Math.Max(mw / aw, mh / ah);
                    dc.DrawImage(art, new Rect(
                        mx + (mw - aw * fit) * 0.5, my + (mh - ah * fit) * 0.5, aw * fit, ah * fit));
                    // cinematic vignette over the still
                    RadialGradientBrush vig = new RadialGradientBrush();
                    vig.MappingMode = BrushMappingMode.Absolute;
                    vig.Center = new Point(mx + mw * 0.5, my + mh * 0.5);
                    vig.GradientOrigin = new Point(mx + mw * 0.5, my + mh * 0.5);
                    vig.RadiusX = mw * 0.75; vig.RadiusY = mh * 0.75;
                    vig.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0, 0, 0), 0.55));
                    vig.GradientStops.Add(new GradientStop(Color.FromArgb(0x88, 0, 0, 0), 1.0));
                    vig.Freeze();
                    dc.DrawRectangle(vig, null, media);
                    dc.Pop();
                }
                else
                {
                    dc.DrawGeometry(Solid(Color.FromArgb(0x30, _accent.R, _accent.G, _accent.B)), null, mframe);
                }
                dc.DrawGeometry(null, new Pen(Solid(Color.FromArgb(0x40, 255, 255, 255)), 1), mframe);

                // D. description
                double dy2 = my + mh + 14;
                if (!string.IsNullOrEmpty(desc))
                {
                    FormattedText dt = new FormattedText(desc,
                        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        _typeFaceSmall, 11 * FontScale,
                        Solid(Color.FromArgb(0xB8, 0xC9, 0xCC, 0xD6)), _ppd);
                    dt.MaxTextWidth = w - pad * 2;
                    dt.MaxTextHeight = 4 * 13 * FontScale;
                    dt.Trimming = TextTrimming.CharacterEllipsis;
                    dc.DrawText(dt, new Point(x + pad, dy2));
                    dy2 += 4 * 13 * FontScale + 6;
                }
                if (meta.Length > 0)
                {
                    FormattedText mt = new FormattedText(meta,
                        CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        _typeFaceSmall, 10 * FontScale,
                        Solid(Color.FromArgb(0xDD, _accentBright.R, _accentBright.G, _accentBright.B)), _ppd);
                    dc.DrawText(mt, new Point(x + pad, dy2));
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

