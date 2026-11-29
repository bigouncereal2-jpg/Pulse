using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pulse.Interop;

namespace Pulse.Services;

public static class IconCache
{
    static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? Get(string? path) =>
        string.IsNullOrEmpty(path) ? null : Cache.GetOrAdd(path, Load);

    static ImageSource? Load(string path)
    {
        try
        {
            var info = new Native.SHFILEINFO();
            Native.SHGetFileInfoW(path, 0, ref info, (uint)Marshal.SizeOf<Native.SHFILEINFO>(), Native.SHGFI_ICON | Native.SHGFI_LARGEICON);
            if (info.hIcon == IntPtr.Zero) return null;
            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                var bmp = new WriteableBitmap(src);
                bmp.Freeze();
                return bmp;
            }
            finally { Native.DestroyIcon(info.hIcon); }
        }
        catch { return null; }
    }
}
