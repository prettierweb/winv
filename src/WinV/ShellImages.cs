using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinV;

public static class ShellImages
{
    // A preview someone is waiting to see goes ahead of the icons filling in behind it.
    static readonly BlockingCollection<(string Path, int Size, bool Only, Action<BitmapSource> Done)> Queue = new(), Urgent = new();

    static ShellImages()
    {
        var worker = new Thread(Run) { IsBackground = true, Name = "ShellImages" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    // thumbnailOnly: a real picture of the file's contents or nothing, never its type icon
    public static void Request(string path, int size, Action<BitmapSource> done, bool urgent = false, bool thumbnailOnly = false) =>
        (urgent ? Urgent : Queue).Add((path, size, thumbnailOnly, done));

    static void Run()
    {
        var lanes = new[] { Urgent, Queue };
        while (true)
        {
            BlockingCollection<(string Path, int Size, bool Only, Action<BitmapSource> Done)>.TakeFromAny(lanes, out var job);
            var (path, size, only, done) = job;
            try
            {
                var image = Load(path, size, only);
                if (image != null) done(image);
            }
            catch (Exception ex) { Log.Error(ex); }
        }
    }

    static BitmapSource? Load(string path, int size, bool only = false)
    {
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var factory) != 0)
            return null;
        try
        {
            if (factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_BIGGERSIZEOK | (only ? SIIGBF_THUMBNAILONLY : 0), out var hbm) != 0) return null;
            try { return FromDib(hbm); }
            finally { DeleteObject(hbm); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }

    static BitmapSource? FromDib(IntPtr hbm)
    {
        if (GetObject(hbm, Marshal.SizeOf<DIBSECTION>(), out DIBSECTION dib) == 0) return null;
        var bm = dib.dsBm;
        if (bm.bmBitsPixel != 32 || bm.bmBits == IntPtr.Zero) return null;

        int w = bm.bmWidth, h = bm.bmHeight, stride = bm.bmWidthBytes;
        var src = new byte[stride * h];
        Marshal.Copy(bm.bmBits, src, 0, src.Length);

        var pixels = src;
        if (dib.dsBmih.biHeight > 0)
        {
            pixels = new byte[src.Length];
            for (int y = 0; y < h; y++) Buffer.BlockCopy(src, y * stride, pixels, (h - 1 - y) * stride, stride);
        }

        bool hasAlpha = false;
        for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] != 0) { hasAlpha = true; break; }
        if (!hasAlpha) for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

        var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        image.Freeze();
        return image;
    }

    const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_THUMBNAILONLY = 0x8;

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAP
    {
        public int bmType, bmWidth, bmHeight, bmWidthBytes;
        public ushort bmPlanes, bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DIBSECTION
    {
        public BITMAP dsBm;
        public BITMAPINFOHEADER dsBmih;
        public uint dsBitfields0, dsBitfields1, dsBitfields2;
        public IntPtr dshSection;
        public uint dsOffset;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr pbc,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItemImageFactory ppv);

    [DllImport("gdi32.dll")]
    static extern int GetObject(IntPtr h, int size, out DIBSECTION obj);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr h);
}
