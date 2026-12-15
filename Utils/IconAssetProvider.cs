using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace YTPlayer.Utils
{
    internal static class IconAssetProvider
    {
        private static readonly object IconLock = new object();
        private static Icon? _cachedIcon;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public static Icon GetAppIcon()
        {
            lock (IconLock)
            {
                if (_cachedIcon != null)
                {
                    return _cachedIcon;
                }

                _cachedIcon = LoadIconFromPng() ?? SystemIcons.Application;
                return _cachedIcon;
            }
        }

        public static bool TryApplyFormIcon(Form? form)
        {
            if (form == null || form.IsDisposed)
            {
                return false;
            }

            try
            {
                form.Icon = GetAppIcon();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static Icon? LoadIconFromPng()
        {
            IntPtr hIcon = IntPtr.Zero;
            try
            {
                using var stream = typeof(IconAssetProvider).Assembly.GetManifestResourceStream("YTPlayer.Icon.png");
                if (stream == null) return null;
                using Image source = Image.FromStream(stream);
                int targetSize = ResolveTargetSize(source);
                using Bitmap bitmap = new Bitmap(source, new Size(targetSize, targetSize));
                hIcon = bitmap.GetHicon();
                using Icon unsafeIcon = Icon.FromHandle(hIcon);
                return (Icon)unsafeIcon.Clone();
            }
            catch
            {
                return null;
            }
            finally
            {
                if (hIcon != IntPtr.Zero)
                {
                    _ = DestroyIcon(hIcon);
                }
            }
        }

        private static int ResolveTargetSize(Image source)
        {
            int maxSide = Math.Max(source.Width, source.Height);
            if (maxSide <= 0)
            {
                return 32;
            }

            if (maxSide >= 256)
            {
                return 256;
            }

            if (maxSide >= 128)
            {
                return 128;
            }

            if (maxSide >= 64)
            {
                return 64;
            }

            return 32;
        }
    }
}
