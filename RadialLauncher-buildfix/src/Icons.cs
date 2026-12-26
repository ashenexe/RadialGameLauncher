using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RadialLauncher
{
    internal static class Icons
    {
        static readonly Dictionary<string, ImageSource> Cache =
            new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Best icon for a path: custom image file if it is one,
        /// otherwise the icon the Windows shell would show (exe, lnk, folder...).
        /// Returns null when nothing works; the wheel then draws a monogram.
        /// </summary>
        public static ImageSource Get(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            ImageSource cached;
            if (Cache.TryGetValue(path, out cached)) return cached;
            ImageSource img = TryLoadImage(path) ?? LoadShellIcon(path);
            Cache[path] = img;
            return img;
        }

        static ImageSource TryLoadImage(string path)
        {
            string ext = null;
            try { ext = System.IO.Path.GetExtension(path).ToLowerInvariant(); }
            catch { return null; }

            if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" &&
                ext != ".gif" && ext != ".bmp" && ext != ".ico") return null;

            try
            {
                BitmapImage bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                // NOTE: StreamSource + .ico gives a 1x1 frame in WPF's ICO decoder;
                // UriSource loads the real (256px) frame. DecodePixelWidth only for
                // non-ico images (downscale big pngs for cache memory).
                bi.UriSource = new Uri(path);
                if (ext != ".ico") bi.DecodePixelWidth = 256;
                bi.EndInit();
                if (bi.CanFreeze) bi.Freeze();
                return bi;
            }
            catch { return null; }
        }

        /// <summary>Drop cached entries so a replaced icon file is re-read from disk.</summary>
        public static void ClearCache()
        {
            Cache.Clear();
        }

        static ImageSource LoadShellIcon(string path)
        {
            // Resolve target + icon index (handles .lnk IconLocation like "game.exe,2").
            string file = path;
            int index = 0;
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    Type t = Type.GetTypeFromProgID("WScript.Shell");
                    if (t != null)
                    {
                        dynamic shell = Activator.CreateInstance(t);
                        dynamic sc = shell.CreateShortcut(path);
                        string tp = sc.TargetPath;
                        if (!string.IsNullOrEmpty(tp) && File.Exists(tp)) file = tp;
                        string il = sc.IconLocation;
                        if (!string.IsNullOrEmpty(il))
                        {
                            int comma = il.LastIndexOf(',');
                            if (comma >= 0)
                            {
                                string f = il.Substring(0, comma).Trim().Trim('"');
                                string idx = il.Substring(comma + 1).Trim();
                                if (File.Exists(f)) file = f;
                                int parsed;
                                if (int.TryParse(idx, out parsed)) index = parsed;
                            }
                            else
                            {
                                string f = il.Trim().Trim('"');
                                if (File.Exists(f)) file = f;
                            }
                        }
                    }
                }
                catch { }
            }

            // 1. PrivateExtractIcons at 256px (preserves full icon quality & index).
            try
            {
                IntPtr[] icons = new IntPtr[1];
                uint[] ids = new uint[1];
                uint count = Native.PrivateExtractIcons(file, index, 256, 256, icons, ids, 1, 0);
                if (count > 0 && icons[0] != IntPtr.Zero)
                {
                    try
                    {
                        using (System.Drawing.Icon ic = System.Drawing.Icon.FromHandle(icons[0]))
                        using (System.Drawing.Bitmap bmp = ic.ToBitmap())
                        {
                            using (MemoryStream ms = new MemoryStream())
                            {
                                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                                ms.Position = 0;
                                BitmapImage bi = new BitmapImage();
                                bi.BeginInit();
                                bi.CacheOption = BitmapCacheOption.OnLoad;
                                bi.StreamSource = ms;
                                bi.EndInit();
                                if (bi.CanFreeze) bi.Freeze();
                                return bi;
                            }
                        }
                    }
                    finally { Native.DestroyIcon(icons[0]); }
                }
            }
            catch { }

            // 2. .NET Icon (index 0 only).
            if (File.Exists(file))
            {
                try
                {
                    using (System.Drawing.Icon ic = new System.Drawing.Icon(file, 256, 256))
                    using (System.Drawing.Bitmap bmp = ic.ToBitmap())
                    {
                        using (MemoryStream ms = new MemoryStream())
                        {
                            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                            ms.Position = 0;
                            BitmapImage bi = new BitmapImage();
                            bi.BeginInit();
                            bi.CacheOption = BitmapCacheOption.OnLoad;
                            bi.StreamSource = ms;
                            bi.EndInit();
                            if (bi.CanFreeze) bi.Freeze();
                            return bi;
                        }
                    }
                }
                catch { }
            }

            // 3. Fall back to SHGetFileInfo (lower resolution).
            try
            {
                IntPtr hIcon = Native.SHGetIconHandle(path);
                if (hIcon == IntPtr.Zero) return null;
                try
                {
                    BitmapSource src = Imaging.CreateBitmapSourceFromHIcon(
                        hIcon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(48, 48));
                    if (src.CanFreeze) src.Freeze();
                    return src;
                }
                finally { Native.DestroyIcon(hIcon); }
            }
            catch { return null; }
        }
    }
}
