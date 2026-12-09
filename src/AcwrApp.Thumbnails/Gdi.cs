using System.Runtime.InteropServices;

namespace AcwrApp.Thumbnails;

/// <summary>Makes the HBITMAP Explorer wants from our pixels (32-bit, top-down, premultiplied alpha).</summary>
internal static unsafe partial class Gdi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateDIBSection(nint hdc, BitmapInfoHeader* pbmi, uint usage, void** ppvBits, nint hSection, uint offset);

    public static nint CreateBitmap(int size, byte[] bgra)
    {
        var header = new BitmapInfoHeader
        {
            Size = sizeof(BitmapInfoHeader), Width = size, Height = -size, // negative: top row first
            Planes = 1, BitCount = 32, Compression = 0, // BI_RGB
        };
        void* bits;
        nint hbmp = CreateDIBSection(0, &header, 0 /* DIB_RGB_COLORS */, &bits, 0, 0);
        if (hbmp == 0 || bits == null) return 0;
        Marshal.Copy(bgra, 0, (nint)bits, size * size * 4);
        return hbmp;
    }
}
