using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace RadialLauncher
{
    // Floating card view beside the wheel: search, grid/list, sort, art cards.
    internal class CardPanel : Border
    {
        public const double PanelWidth = 440;
        readonly WrapPanel _cards = new WrapPanel();
        readonly TextBox _search = new TextBox();
        readonly ScrollViewer _scroll = new ScrollViewer();
        readonly Action<ItemConfig> _open;
        readonly Action<ItemConfig, ImageSource> _hover;
        readonly Border _gridBtn, _listBtn, _sortBtn;
        List<ItemConfig> _items = new List<ItemConfig>();
        static bool _list;
        static int _sort; // 0 = A-Z, 1 = Z-A, 2 = recently played
        static readonly Dictionary<string, ImageSource> Headers = new Dictionary<string, ImageSource>();

        public bool Typing { get { return _search.IsKeyboardFocused; } }

        static Brush Argb(byte a, byte r, byte g, byte b) { return new SolidColorBrush(Color.FromArgb(a, r, g, b)); }
        static readonly Brush Dim = Argb(255, 150, 154, 175);
        static readonly Brush Line = Argb(40, 255, 255, 255);
        Color _accent = Color.FromRgb(70, 200, 230);
        Brush _glow = new LinearGradientBrush(Color.FromRgb(70, 200, 230), Color.FromRgb(140, 100, 240), 45);

        public CardPanel(Action<ItemConfig> open, Action<ItemConfig, ImageSource> hover = null)
        {
            _open = open;
            _hover = hover;
            Width = PanelWidth;
            Padding = new Thickness(16);
            CornerRadius = new CornerRadius(20);
            Background = Argb(240, 28, 29, 42);
            BorderBrush = Line;
            BorderThickness = new Thickness(1);
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Top;

            _search.Background = Brushes.Transparent;
            _search.BorderThickness = new Thickness(0);
            _search.Foreground = Brushes.White;
            _search.CaretBrush = Brushes.White;
            _search.VerticalAlignment = VerticalAlignment.Center;
            _search.Margin = new Thickness(32, 0, 6, 0);

            TextBlock hint = Text("Search games...", 13, Dim);
            hint.Margin = new Thickness(35, 0, 0, 0);
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.IsHitTestVisible = false;
            _search.TextChanged += delegate
            {
                hint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
                Fill();
            };

            Path lens = Icon("M5.5,0 A5.5,5.5 0 1 1 5.4,0 M9.5,9.5 L14,14");
            lens.HorizontalAlignment = HorizontalAlignment.Left;
            lens.Margin = new Thickness(11, 0, 0, 0);

            Grid box = new Grid();
            box.Children.Add(hint);
            box.Children.Add(_search);
            box.Children.Add(lens);
            Border field = new Border();
            field.Height = 38;
            field.CornerRadius = new CornerRadius(10);
            field.Background = Argb(14, 255, 255, 255);
            field.BorderBrush = Line;
            field.BorderThickness = new Thickness(1);
            field.Child = box;

            _gridBtn = Button("M0,0 H5 V5 H0 Z M9,0 H14 V5 H9 Z M0,9 H5 V14 H0 Z M9,9 H14 V14 H9 Z",
                "Grid view", delegate { _list = false; Fill(); });
            _listBtn = Button("M0,2 H1 M4,2 H14 M0,7 H1 M4,7 H14 M0,12 H1 M4,12 H14",
                "List view", delegate { _list = true; Fill(); });
            _sortBtn = Button("M3,0 V13 M0,10 L3,13 L6,10 M8,2 H16 M8,6 H14 M8,10 H12",
                "Sort", ShowSortMenu);

            DockPanel top = new DockPanel();
            top.Margin = new Thickness(0, 0, 0, 14);
            foreach (Border b in new Border[] { _sortBtn, _listBtn, _gridBtn })
            {
                DockPanel.SetDock(b, Dock.Right);
                top.Children.Add(b);
            }
            field.Margin = new Thickness(0, 0, 6, 0);
            top.Children.Add(field);

            _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            _scroll.Content = _cards;

            DockPanel dock = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);
            dock.Children.Add(_scroll);
            Child = dock;

            // keep the wheel from reacting to clicks / scrolling over the panel
            MouseMove += delegate(object s, MouseEventArgs e) { e.Handled = true; };
            MouseUp += delegate(object s, MouseButtonEventArgs e) { if (e.ChangedButton == MouseButton.Left) e.Handled = true; };
            MouseWheel += delegate(object s, MouseWheelEventArgs e) { e.Handled = true; };
        }

        public void Show(GroupConfig group, Color? accent = null)
        {
            if (accent.HasValue)
            {
                _accent = accent.Value;
                Background = Argb(240, (byte)(20 + _accent.R * 0.12), (byte)(20 + _accent.G * 0.12), (byte)(30 + _accent.B * 0.12));
                BorderBrush = Argb(95, _accent.R, _accent.G, _accent.B);
                _glow = new LinearGradientBrush(_accent, Color.FromRgb(
                    (byte)Math.Min(255, _accent.R + 55),
                    (byte)Math.Min(255, _accent.G + 55),
                    (byte)Math.Min(255, _accent.B + 55)), 45);
            }
            else
            {
                Background = Argb(240, 28, 29, 42);
                BorderBrush = Line;
                _glow = new LinearGradientBrush(Color.FromRgb(70, 200, 230), Color.FromRgb(140, 100, 240), 45);
            }
            _items = new List<ItemConfig>();
            GroupConfig source = group;
            // the hub only holds genre wheels, so list every game instead
            if (group.Items.Count > 0 && !string.IsNullOrEmpty(group.Items[0].Wheel))
                source = Config.LoadSubWheel("All Games", group) ?? group;
            foreach (ItemConfig it in source.Items)
            {
                _items.Add(it);
                if (it.Franchise != null) _items.AddRange(it.Franchise);
            }
            _search.Text = "";
            Fill();
        }

        int Compare(ItemConfig a, ItemConfig b)
        {
            if (_sort == 2)
            {
                int c = Config.LastPlayedEpoch(b.Label).CompareTo(Config.LastPlayedEpoch(a.Label));
                if (c != 0) return c;
            }
            int n = string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase);
            return _sort == 1 ? -n : n;
        }

        void ShowSortMenu()
        {
            ContextMenu menu = new ContextMenu();
            string[] labels = new string[] { "Name (A - Z)", "Name (Z - A)", "Recently Played" };
            for (int i = 0; i < labels.Length; i++)
            {
                int idx = i;
                MenuItem mi = new MenuItem();
                mi.Header = labels[i];
                mi.IsCheckable = true;
                mi.IsChecked = (_sort == idx);
                mi.Click += delegate { _sort = idx; Fill(); };
                menu.Items.Add(mi);
            }
            menu.PlacementTarget = _sortBtn;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        void Fill()
        {
            Brush active = Argb(45, _accent.R, _accent.G, _accent.B);
            _gridBtn.Background = _list ? Brushes.Transparent : active;
            _listBtn.Background = _list ? active : Brushes.Transparent;
            _sortBtn.ToolTip = "Sorted: " + new string[] { "A to Z", "Z to A", "recently played" }[_sort];
            _items.Sort(Compare);
            _cards.Children.Clear();
            string q = _search.Text.Trim();
            foreach (ItemConfig item in _items)
            {
                if (q.Length > 0 && (item.Label ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                _cards.Children.Add(Card(item));
            }
            _scroll.ScrollToTop();
        }

        static TextBlock Text(string s, double size, Brush color)
        {
            TextBlock t = new TextBlock();
            t.Text = s;
            t.FontSize = size;
            t.Foreground = color;
            t.FontFamily = new FontFamily("Segoe UI");
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            return t;
        }

        static Path Icon(string data)
        {
            Path p = new Path();
            p.Data = Geometry.Parse(data);
            p.Stroke = Dim;
            p.StrokeThickness = 1.5;
            p.VerticalAlignment = VerticalAlignment.Center;
            p.HorizontalAlignment = HorizontalAlignment.Center;
            return p;
        }

        static Border Button(string icon, string tip, Action click)
        {
            Border b = new Border();
            b.Width = 34;
            b.Height = 38;
            b.CornerRadius = new CornerRadius(8);
            b.Background = Brushes.Transparent;
            b.Cursor = Cursors.Hand;
            b.ToolTip = tip;
            b.Child = Icon(icon);
            b.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; click(); };
            return b;
        }

        // the real launch target: Steam/Epic items are .url files holding a URI
        static string Target(ItemConfig item)
        {
            string p = item.Path ?? "";
            try
            {
                if (p.EndsWith(".url", StringComparison.OrdinalIgnoreCase) && File.Exists(p))
                    foreach (string line in File.ReadAllLines(p))
                        if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) return line.Substring(4).Trim();
            }
            catch { }
            return p;
        }

        static string Store(string target)
        {
            string t = target.ToLowerInvariant();
            if (t.StartsWith("steam:") || t.Contains("\\steamapps\\")) return "Steam";
            if (t.StartsWith("com.epicgames") || t.Contains("\\epic games\\")) return "Epic";
            if (t.StartsWith("origin") || t.Contains("\\ea games\\") || t.Contains("\\electronic arts\\")) return "EA App";
            if (t.StartsWith("uplay:") || t.Contains("\\ubisoft")) return "Ubisoft";
            if (t.Contains("\\gog ")) return "GOG";
            if (t.Contains("\\xboxgames\\") || t.StartsWith("shell:appsfolder")) return "Xbox";
            return "PC";
        }

        // wide header art; small icons in the Art folder are only the fallback
        static void SetArt(Image img, ItemConfig item, string target)
        {
            string art = Config.ArtFor(item.Label);
            if (!string.IsNullOrEmpty(art) && File.Exists(art))
            {
                try
                {
                    BitmapImage bi = new BitmapImage();
                    bi.BeginInit();
                    bi.UriSource = new Uri(art);
                    bi.DecodePixelWidth = 460;
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.EndInit();
                    bi.Freeze();
                    Place(img, bi);
                    return;
                }
                catch { }
            }
            ImageSource fallback = Icons.Get(art ?? item.IconPath ?? item.Path);
            Match m = Regex.Match(target, @"steam://rungameid/(\d+)");
            if (!m.Success) { Place(img, fallback); return; }
            string id = m.Groups[1].Value;
            ImageSource cached;
            if (Headers.TryGetValue(id, out cached)) { Place(img, cached); return; }
            try
            {
                BitmapImage bi = new BitmapImage(new Uri("https://cdn.cloudflare.steamstatic.com/steam/apps/" + id + "/header.jpg"));
                if (!bi.IsDownloading) { Headers[id] = bi; Place(img, bi); return; }
                Place(img, fallback);
                bi.DownloadCompleted += delegate { Headers[id] = bi; Place(img, bi); };
                bi.DownloadFailed += delegate { Headers[id] = fallback; };
            }
            catch { Place(img, fallback); }
        }

        // fill the banner with wide art, keep square icons whole
        static void Place(Image img, ImageSource src)
        {
            img.Source = src;
            bool wide = src != null && src.Height > 0 && src.Width / src.Height > 1.3;
            img.Stretch = wide ? Stretch.UniformToFill : Stretch.Uniform;
        }

        UIElement Card(ItemConfig item)
        {
            string target = Target(item);
            double artW = _list ? 108 : 181, artH = _list ? 50 : 85;

            Image img = new Image();
            img.HorizontalAlignment = HorizontalAlignment.Center;
            SetArt(img, item, target);
            Grid art = new Grid();
            art.Width = artW;
            art.Height = artH;
            art.Background = Argb(60, 0, 0, 0);
            art.Clip = new RectangleGeometry(new Rect(0, 0, artW, artH), 7, 7);
            art.Children.Add(img);

            TextBlock name = Text(item.Label, 13, Brushes.White);
            name.FontWeight = FontWeights.SemiBold;
            name.Margin = new Thickness(0, _list ? 0 : 8, 0, 6);

            Border badge = new Border();
            badge.Background = Argb(20, 255, 255, 255);
            badge.CornerRadius = new CornerRadius(4);
            badge.Padding = new Thickness(7, 2, 7, 2);
            badge.HorizontalAlignment = HorizontalAlignment.Left;
            badge.Child = Text(Store(target), 11, Dim);

            Path play = new Path();
            play.Data = Geometry.Parse("M0,0 L11,6.5 L0,13 Z");
            play.Fill = Dim;
            play.HorizontalAlignment = HorizontalAlignment.Right;
            play.VerticalAlignment = VerticalAlignment.Center;
            play.Margin = new Thickness(0, 0, 4, 0);

            Grid foot = new Grid();
            foot.Children.Add(badge);
            foot.Children.Add(play);

            StackPanel info = new StackPanel();
            info.VerticalAlignment = VerticalAlignment.Center;
            info.Children.Add(name);
            info.Children.Add(foot);

            DockPanel body = new DockPanel();
            DockPanel.SetDock(art, _list ? Dock.Left : Dock.Top);
            if (_list) info.Margin = new Thickness(10, 0, 0, 0);
            body.Children.Add(art);
            body.Children.Add(info);

            Border card = new Border();
            card.Width = _list ? 400 : 197;
            card.Margin = new Thickness(3);
            card.Padding = new Thickness(6.5);
            card.CornerRadius = new CornerRadius(12);
            card.Background = Argb(14, 255, 255, 255);
            card.BorderBrush = Line;
            card.BorderThickness = new Thickness(1.5);
            card.Cursor = Cursors.Hand;
            card.ToolTip = item.Label;
            card.Child = body;
            card.MouseEnter += delegate { card.BorderBrush = _glow; play.Fill = Brushes.White; if (_hover != null) _hover(item, img.Source); };
            card.MouseLeave += delegate { card.BorderBrush = Line; play.Fill = Dim; };
            card.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; _open(item); };
            return card;
        }
    }
}
