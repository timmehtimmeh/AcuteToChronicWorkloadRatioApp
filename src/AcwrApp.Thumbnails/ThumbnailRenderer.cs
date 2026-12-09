using System.Reflection;

namespace AcwrApp.Thumbnails;

/// <summary>
/// Draws the backup file's icon at any size, with the number of rides in its dark band ("412 rides"). Pure managed
/// code (no GDI, no fonts at run time): the icon and the digits were rendered ahead of time (Resources/), and here
/// they're scaled and composited.
/// </summary>
internal static class ThumbnailRenderer
{
    private const int BaseSize = 256;

    private sealed record Glyph(int Width, int Height, int Ascent, byte[] Alpha);

    private static readonly Lazy<byte[]> Base = new(() => Load("thumb-base.rgba"));
    private static readonly Lazy<byte[]> Plain = new(() => Load("thumb-plain.rgba"));
    private static readonly Lazy<Dictionary<string, Glyph>> Glyphs = new(LoadGlyphs);

    private static byte[] Load(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("Missing resource " + name);
        var bytes = new byte[s.Length];
        s.ReadExactly(bytes);
        return bytes;
    }

    private static Dictionary<string, Glyph> LoadGlyphs()
    {
        var data = Load("glyphs.bin");
        var r = new BinaryReader(new MemoryStream(data));
        var d = new Dictionary<string, Glyph>();
        int n = r.ReadInt32();
        for (int i = 0; i < n; i++)
        {
            var key = System.Text.Encoding.UTF8.GetString(r.ReadBytes(r.ReadUInt16()));
            int w = r.ReadInt32(), h = r.ReadInt32(), asc = r.ReadInt32();
            d[key] = new Glyph(w, h, asc, r.ReadBytes(w * h));
        }
        return d;
    }

    /// <summary>
    /// The icon as <paramref name="size"/>×<paramref name="size"/> pixels, 32-bit BGRA with premultiplied alpha,
    /// top row first. Without a ride count (an older backup) it's the plain file icon.
    /// </summary>
    public static byte[] Render(int size, int? rides)
    {
        size = Math.Clamp(size, 8, 2048);
        // Premultiplied RGBA floats, so scaling doesn't leave dark fringes around transparent edges.
        var canvas = Scale(ToPremultiplied(rides is null ? Plain.Value : Base.Value, BaseSize), BaseSize, size);
        if (rides is { } count) DrawCount(canvas, size, count);
        var bgra = new byte[size * size * 4];
        for (int i = 0; i < size * size; i++)
        {
            bgra[i * 4] = ToByte(canvas[i * 4 + 2]);
            bgra[i * 4 + 1] = ToByte(canvas[i * 4 + 1]);
            bgra[i * 4 + 2] = ToByte(canvas[i * 4]);
            bgra[i * 4 + 3] = ToByte(canvas[i * 4 + 3]);
        }
        return bgra;
    }

    private static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);

    private static float[] ToPremultiplied(byte[] rgba, int size)
    {
        var f = new float[size * size * 4];
        for (int i = 0; i < size * size; i++)
        {
            float a = rgba[i * 4 + 3] / 255f;
            f[i * 4] = rgba[i * 4] / 255f * a;
            f[i * 4 + 1] = rgba[i * 4 + 1] / 255f * a;
            f[i * 4 + 2] = rgba[i * 4 + 2] / 255f * a;
            f[i * 4 + 3] = a;
        }
        return f;
    }

    /// <summary>Area-averaging resample of a square premultiplied image (good for shrinking; fine for growing).</summary>
    private static float[] Scale(float[] src, int from, int to)
    {
        if (from == to) return src;
        var dst = new float[to * to * 4];
        double k = (double)from / to;
        for (int y = 0; y < to; y++)
        {
            double sy0 = y * k, sy1 = (y + 1) * k;
            for (int x = 0; x < to; x++)
            {
                double sx0 = x * k, sx1 = (x + 1) * k;
                double r = 0, g = 0, b = 0, a = 0, wsum = 0;
                for (int sy = (int)sy0; sy < Math.Min(from, (int)Math.Ceiling(sy1)); sy++)
                {
                    double wy = Math.Min(sy + 1, sy1) - Math.Max(sy, sy0);
                    for (int sx = (int)sx0; sx < Math.Min(from, (int)Math.Ceiling(sx1)); sx++)
                    {
                        double w = wy * (Math.Min(sx + 1, sx1) - Math.Max(sx, sx0));
                        int o = (sy * from + sx) * 4;
                        r += src[o] * w; g += src[o + 1] * w; b += src[o + 2] * w; a += src[o + 3] * w;
                        wsum += w;
                    }
                }
                int d = (y * to + x) * 4;
                if (wsum > 0) { dst[d] = (float)(r / wsum); dst[d + 1] = (float)(g / wsum); dst[d + 2] = (float)(b / wsum); dst[d + 3] = (float)(a / wsum); }
            }
        }
        return dst;
    }

    /// <summary>"412" large and "rides" small, centred in the band at the bottom of the page.</summary>
    private static void DrawCount(float[] canvas, int size, int rides)
    {
        var glyphs = Glyphs.Value;
        string number = rides.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);
        var word = glyphs[rides == 1 ? "ride" : "rides"];
        var digits = number.Select(c => glyphs[c.ToString()]).ToList();

        // In 256-pixel units: digit cap height 34 (the glyphs' cap height is 72 at their resolution), fitting the
        // band's width; the word's ascenders about 12.5.
        double numberScale = 34.0 / 72.0;
        double numberWidth = digits.Sum(g => g.Width - 2) * numberScale;
        if (numberWidth > 150) { numberScale *= 150 / numberWidth; numberWidth = 150; }
        double wordScale = 0.42;
        double f = size / (double)BaseSize;

        double x = 128 - numberWidth / 2;
        foreach (var g in digits)
        {
            Blit(canvas, size, g, (x - 1 * numberScale) * f, (214 - g.Ascent * numberScale) * f, numberScale * f);
            x += (g.Width - 2) * numberScale;
        }
        double wordWidth = (word.Width - 2) * wordScale;
        Blit(canvas, size, word, (128 - wordWidth / 2 - wordScale) * f, (237 - word.Ascent * wordScale) * f, wordScale * f);
    }

    /// <summary>Draws a glyph mask in white at (<paramref name="left"/>, <paramref name="top"/>), scaled by
    /// <paramref name="scale"/>, averaging the mask over each target pixel.</summary>
    private static void Blit(float[] canvas, int size, Glyph g, double left, double top, double scale)
    {
        int x0 = Math.Max(0, (int)Math.Floor(left)), y0 = Math.Max(0, (int)Math.Floor(top));
        int x1 = Math.Min(size, (int)Math.Ceiling(left + g.Width * scale)), y1 = Math.Min(size, (int)Math.Ceiling(top + g.Height * scale));
        double inv = 1 / scale;
        for (int y = y0; y < y1; y++)
        {
            double gy0 = (y - top) * inv, gy1 = (y + 1 - top) * inv;
            for (int x = x0; x < x1; x++)
            {
                double gx0 = (x - left) * inv, gx1 = (x + 1 - left) * inv;
                double sum = 0;
                for (int gy = Math.Max(0, (int)gy0); gy < Math.Min(g.Height, (int)Math.Ceiling(gy1)); gy++)
                {
                    double wy = Math.Min(gy + 1, gy1) - Math.Max(gy, gy0);
                    for (int gx = Math.Max(0, (int)gx0); gx < Math.Min(g.Width, (int)Math.Ceiling(gx1)); gx++)
                        sum += g.Alpha[gy * g.Width + gx] * wy * (Math.Min(gx + 1, gx1) - Math.Max(gx, gx0));
                }
                float a = (float)Math.Clamp(sum / 255.0 / ((gx1 - gx0) * (gy1 - gy0)), 0, 1);
                if (a <= 0) continue;
                int o = (y * size + x) * 4;
                // White text over (premultiplied): out = white·a + out·(1 − a)
                canvas[o] = a + canvas[o] * (1 - a);
                canvas[o + 1] = a + canvas[o + 1] * (1 - a);
                canvas[o + 2] = a + canvas[o + 2] * (1 - a);
                canvas[o + 3] = a + canvas[o + 3] * (1 - a);
            }
        }
    }
}
