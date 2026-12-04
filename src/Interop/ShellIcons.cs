using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NotchIsland.Interop;

// App icons as the Start menu shows them, looked up by app id (AUMID) through shell:AppsFolder. Works for Store
// apps and desktop apps alike, with full alpha.
public static class ShellIcons
{
    static readonly Dictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Size size, int flags, out IntPtr bitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Size
    {
        public int Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Bitmap
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPixel;
        public IntPtr Bits;
    }

    const int BiggerSizeOk = 0x1;
    const int IconOnly = 0x4;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr bindContext, [In] ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    [DllImport("gdi32.dll")]
    static extern int GetObject(IntPtr handle, int size, out Bitmap bitmap);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr handle);

    public static ImageSource ForApp(string appId, int pixels = 64)
    {
        if (string.IsNullOrEmpty(appId))
            return null;
        string key = $"{appId}|{pixels}";
        if (Cache.TryGetValue(key, out var known))
            return known;
        ImageSource image = null;
        try
        {
            image = Load(@"shell:AppsFolder\" + appId, pixels);
        }
        catch
        {
        }
        Cache[key] = image;
        return image;
    }

    static ImageSource Load(string path, int pixels)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory);
        try
        {
            if (factory.GetImage(new Size { Width = pixels, Height = pixels }, IconOnly | BiggerSizeOk, out var hbitmap) != 0 || hbitmap == IntPtr.Zero)
                return null;
            try
            {
                return ToBitmapSource(hbitmap);
            }
            finally
            {
                DeleteObject(hbitmap);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
        }
    }

    // The shell hands back a premultiplied 32-bit DIB section; copying its bits keeps the transparency that
    // CreateBitmapSourceFromHBitmap would lose.
    static BitmapSource ToBitmapSource(IntPtr hbitmap)
    {
        if (GetObject(hbitmap, Marshal.SizeOf<Bitmap>(), out var bm) == 0 || bm.Bits == IntPtr.Zero || bm.BitsPixel != 32)
        {
            var fallback = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(hbitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            fallback.Freeze();
            return fallback;
        }
        int stride = bm.WidthBytes;
        var source = BitmapSource.Create(bm.Width, bm.Height, 96, 96, PixelFormats.Pbgra32, null, bm.Bits, stride * bm.Height, stride);
        // DIB sections are stored bottom-up.
        var flipped = new TransformedBitmap(source, new ScaleTransform(1, -1));
        var frozen = new WriteableBitmap(flipped);
        frozen.Freeze();
        return frozen;
    }
}
