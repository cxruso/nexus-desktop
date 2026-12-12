using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace NexusDesktop.Windows.Launching;

/// <summary>
/// Saves the icon Explorer shows for a shell item (a program, a folder, a Start-menu app) as a PNG with transparency.
/// Uses IShellItemImageFactory, which gives the large (256 px) icon where the app has one.
/// </summary>
public static class ShellIcons
{
    /// <summary>Writes the item's icon to pngPath; returns false (and writes nothing) if the item has no icon.</summary>
    public static bool SavePng(string parsingName, int size, string pngPath)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out var factory) != 0 || factory == null) return false;
        IntPtr hbmp = IntPtr.Zero;
        try
        {
            // icon only (never a content thumbnail); a smaller icon may be scaled up
            if (factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK, out hbmp) != 0 || hbmp == IntPtr.Zero) return false;
            using var bmp = FromAlphaBitmap(hbmp);
            if (bmp == null) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);
            var tmp = pngPath + ".tmp";
            bmp.Save(tmp, ImageFormat.Png);
            File.Move(tmp, pngPath, true);
            return true;
        }
        finally
        {
            if (hbmp != IntPtr.Zero) DeleteObject(hbmp);
            Marshal.ReleaseComObject(factory);
        }
    }

    // Bitmap.FromHbitmap drops the alpha channel; copy the 32-bit pixels (premultiplied, as the shell returns them).
    static Bitmap FromAlphaBitmap(IntPtr hbmp)
    {
        var ds = new DIBSECTION();
        if (GetObject(hbmp, Marshal.SizeOf<DIBSECTION>(), ref ds) == 0 || ds.dsBm.bmBitsPixel != 32 || ds.dsBm.bmBits == IntPtr.Zero) return null;
        var bm = ds.dsBm;
        int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
        bool bottomUp = ds.biHeight > 0;   // the header keeps the sign; BITMAP.bmHeight is always positive
        var dst = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        var data = dst.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var row = new byte[w * 4];
            for (int y = 0; y < h; y++)
            {
                int srcY = bottomUp ? h - 1 - y : y;
                Marshal.Copy(bm.bmBits + srcY * bm.bmWidthBytes, row, 0, row.Length);
                Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, row.Length);
            }
        }
        finally { dst.UnlockBits(data); }
        return dst;
    }

    const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_ICONONLY = 0x4;

    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }

    [StructLayout(LayoutKind.Sequential)]
    struct DIBSECTION
    {
        public BITMAP dsBm;
        public int biSize, biWidth, biHeight; public ushort biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        public uint bf0, bf1, bf2; public IntPtr dshSection; public uint dsOffset;
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int size, ref DIBSECTION ds);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
}
