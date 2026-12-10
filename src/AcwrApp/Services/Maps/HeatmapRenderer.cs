using AcwrApp.Core;
using SkiaSharp;

namespace AcwrApp.Services.Maps;

/// <summary>A heatmap colour scheme: from rarely-ridden (start) to most-ridden (end).</summary>
public sealed record HeatPalette(string Name, (double At, string Color)[] Stops)
{
    public static readonly HeatPalette[] All =
    {
        new("Fire", new[] { (0.0, "#7A0000"), (0.35, "#D42A00"), (0.65, "#FF8A00"), (0.85, "#FFD54A"), (1.0, "#FFFFFF") }),
        new("Ice", new[] { (0.0, "#0B3D91"), (0.4, "#1E7BFF"), (0.7, "#32D0FF"), (1.0, "#EFFFFF") }),
        new("Sunset", new[] { (0.0, "#5B0E7A"), (0.4, "#D0247C"), (0.7, "#FF6A3D"), (1.0, "#FFE066") }),
        new("Neon green", new[] { (0.0, "#0A5A1E"), (0.5, "#1FD655"), (1.0, "#E3FFB0") }),
        new("Viridis", new[] { (0.0, "#440154"), (0.33, "#31688E"), (0.66, "#35B779"), (1.0, "#FDE725") }),
        new("White", new[] { (0.0, "#7F8790"), (1.0, "#FFFFFF") }),
        new("Ink (for light maps)", new[] { (0.0, "#6E7FA3"), (0.5, "#2B3A67"), (1.0, "#0B1026") }),
    };

    public SKColor At(double t)
    {
        t = Math.Clamp(t, 0, 1);
        for (int i = 1; i < Stops.Length; i++)
        {
            if (t > Stops[i].At) continue;
            var (a, ca) = Stops[i - 1];
            var (b, cb) = Stops[i];
            double f = b > a ? (t - a) / (b - a) : 0;
            var x = SKColor.Parse(ca);
            var y = SKColor.Parse(cb);
            return new SKColor((byte)(x.Red + (y.Red - x.Red) * f), (byte)(x.Green + (y.Green - x.Green) * f), (byte)(x.Blue + (y.Blue - x.Blue) * f));
        }
        return SKColor.Parse(Stops[^1].Color);
    }
}

/// <param name="Area">The part of the world to show; it's fitted inside the image (keeping the aspect ratio).</param>
/// <param name="Caption">Text for the bottom-left corner, or empty for none.</param>
/// <param name="Margin">How much of the image <paramref name="Area"/> may fill: below 1 leaves a border; 1 shows
/// exactly that area (used for a view you've panned and zoomed to).</param>
/// <param name="CaptionColor">Colour for the title and caption; null picks white or dark grey to suit the background.</param>
/// <param name="Title">Your own line of text, drawn larger above the caption; empty for none.</param>
/// <param name="MaxZoom">The closest zoom to draw at. A small preview of a bigger export uses less, so that it never
/// shows more detail (a smaller area) than the export can.</param>
public sealed record HeatmapOptions(int Width, int Height, MapStyle Style, HeatPalette Palette, GeoBounds Area, string Caption,
    double Margin = 0.96, SKColor? CaptionColor = null, string Title = "", double MaxZoom = HeatmapRenderer.MaxZoom);

/// <summary>
/// Draws a heatmap: the map (or a plain background) with every track on top, coloured by how many different rides
/// passed through each pixel. Each ride counts once per pixel however often it went round, so a velodrome session
/// of 80 laps doesn't swamp everything else. Counts are shown on a log scale, with a soft glow underneath.
/// </summary>
public static class HeatmapRenderer
{
    /// <param name="tracksDrawn">If given, set to how many of the tracks came into the picture.</param>
    public static async Task<SKBitmap> RenderAsync(IReadOnlyList<IReadOnlyList<GeoPoint>> tracks, HeatmapOptions o,
        TileCache tiles, IProgress<string>? progress, CancellationToken ct, System.Runtime.CompilerServices.StrongBox<int>? tracksDrawn = null)
    {
        int w = o.Width, h = o.Height;
        var (zoom, left, top) = Frame(o);

        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(o.Style switch
        {
            MapStyle.Transparent => SKColors.Transparent,
            MapStyle.Black => SKColors.Black,
            MapStyle.Dark => new SKColor(0x1B, 0x1D, 0x22),
            _ => new SKColor(0xE8, 0xE6, 0xE1),
        });

        if (TileCache.HasTiles(o.Style))
        {
            progress?.Report("Fetching map tiles…");
            await DrawTilesAsync(canvas, tiles, o.Style, zoom, left, top, w, h, ct);
        }

        progress?.Report($"Drawing {tracks.Count:#,0} tracks…");
        var (heat, drawn) = await Task.Run(() => Accumulate(tracks, zoom, left, top, w, h, ct), ct);
        if (tracksDrawn != null) tracksDrawn.Value = drawn;

        progress?.Report("Colouring…");
        using var heatBmp = Colorize(heat, w, h, o.Palette);
        bool darkBase = o.Style is MapStyle.Dark or MapStyle.Black or MapStyle.Transparent;
        float scale = Math.Max(1f, Math.Max(w, h) / 1920f);

        // Glow first, blurred, then the sharp lines on top.
        using (var glow = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(3.5f * scale, 3.5f * scale), Color = SKColors.White.WithAlpha(150), BlendMode = darkBase ? SKBlendMode.Screen : SKBlendMode.SrcOver })
            canvas.DrawBitmap(heatBmp, 0, 0, glow);
        using (var sharp = new SKPaint { IsAntialias = true })
            canvas.DrawBitmap(heatBmp, 0, 0, sharp);

        DrawLabels(canvas, o, w, h, scale, darkBase);
        canvas.Flush();
        return bmp;
    }

    public const double MaxZoom = 17;

    /// <summary>The zoom level and the image's top-left corner in world pixels at that zoom.</summary>
    private static (double Zoom, double Left, double Top) Frame(HeatmapOptions o)
    {
        double zoom = WebMercator.ZoomToFit(o.Area, o.Width * o.Margin, o.Height * o.Margin, Math.Min(MaxZoom, o.MaxZoom));
        double cx = (WebMercator.X(o.Area.West, zoom) + WebMercator.X(o.Area.East, zoom)) / 2;
        double cy = (WebMercator.Y(o.Area.North, zoom) + WebMercator.Y(o.Area.South, zoom)) / 2;
        return (zoom, cx - o.Width / 2.0, cy - o.Height / 2.0);
    }

    /// <summary>The part of the world the whole image covers (more than <see cref="HeatmapOptions.Area"/> on the
    /// sides where the aspect ratios differ).</summary>
    public static GeoBounds ImageBounds(HeatmapOptions o)
    {
        var (zoom, left, top) = Frame(o);
        return new GeoBounds(WebMercator.Lat(top + o.Height, zoom), WebMercator.Lon(left, zoom),
            WebMercator.Lat(top, zoom), WebMercator.Lon(left + o.Width, zoom));
    }

    public static byte[] EncodePng(SKBitmap bmp)
    {
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static async Task DrawTilesAsync(SKCanvas canvas, TileCache tiles, MapStyle style, double zoom,
        double left, double top, int w, int h, CancellationToken ct)
    {
        // One zoom level sharper than needed on big images, so street names stay crisp.
        int z = (int)Math.Clamp(Math.Floor(zoom) + (w >= 3000 ? 1 : 0), 1, TileCache.MaxZoom);
        double scale = Math.Pow(2, zoom - z), size = WebMercator.TileSize * scale;
        double l = left, t = top;
        int x0 = (int)Math.Floor(l / size), x1 = (int)Math.Floor((l + w) / size);
        int y0 = (int)Math.Max(0, Math.Floor(t / size)), y1 = (int)Math.Min((1 << z) - 1, Math.Floor((t + h) / size));

        var jobs = new List<(int X, int Y, Task<byte[]?> Bytes)>();
        for (int ty = y0; ty <= y1; ty++)
            for (int tx = x0; tx <= x1; tx++)
                jobs.Add((tx, ty, tiles.GetAsync(style, z, tx, ty, ct)));
        await Task.WhenAll(jobs.Select(j => j.Bytes));

        using var paint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High };
        foreach (var (tx, ty, task) in jobs)
        {
            if (task.Result is not { } bytes) continue;
            using var tile = SKBitmap.Decode(bytes);
            if (tile == null) continue;
            var dest = new SKRect((float)(tx * size - l), (float)(ty * size - t), (float)((tx + 1) * size - l + 0.6), (float)((ty + 1) * size - t + 0.6));
            canvas.DrawBitmap(tile, dest, paint);
        }
    }

    /// <summary>For each pixel, how many tracks pass through it (each track counted once); and how many tracks came
    /// into the picture at all.</summary>
    internal static (float[] Counts, int Drawn) Accumulate(IReadOnlyList<IReadOnlyList<GeoPoint>> tracks, double zoom, double left, double top,
        int w, int h, CancellationToken ct)
    {
        var counts = new float[w * h];
        float width = Math.Max(1.3f, w / 1400f);
        using var mask = new SKBitmap(new SKImageInfo(w, h, SKColorType.Alpha8, SKAlphaType.Premul));
        using var canvas = new SKCanvas(mask);
        using var paint = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = width,
            StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round, Color = SKColors.White,
        };
        var screen = new SKRect(0, 0, w, h);
        int drawn = 0;

        foreach (var track in tracks)
        {
            ct.ThrowIfCancellationRequested();
            if (track.Count < 2) continue;
            using var path = new SKPath();
            for (int i = 0; i < track.Count; i++)
            {
                float x = (float)(WebMercator.X(track[i].Lon, zoom) - left), y = (float)(WebMercator.Y(track[i].Lat, zoom) - top);
                if (i == 0) path.MoveTo(x, y); else path.LineTo(x, y);
            }
            var b = path.Bounds;
            b.Inflate(width + 2, width + 2);
            if (!b.IntersectsWith(screen)) continue;
            var r = SKRectI.Round(b);
            r.Intersect(new SKRectI(0, 0, w, h));
            if (r.Width <= 0 || r.Height <= 0) continue;

            drawn++;
            canvas.Save();
            canvas.ClipRect(SKRect.Create(r.Left, r.Top, r.Width, r.Height));
            canvas.Clear(SKColors.Transparent);
            canvas.DrawPath(path, paint);
            canvas.Restore();

            // Add this track's coverage (0–1 per pixel) into the counts.
            var pixels = mask.GetPixelSpan();
            int stride = mask.RowBytes;
            for (int y = r.Top; y < r.Bottom; y++)
            {
                int row = y * stride, outRow = y * w;
                for (int x = r.Left; x < r.Right; x++)
                {
                    byte a = pixels[row + x];
                    if (a != 0) counts[outRow + x] += a / 255f;
                }
            }
        }
        return (counts, drawn);
    }

    private static SKBitmap Colorize(float[] counts, int w, int h, HeatPalette palette)
    {
        // Normalise against the 99.5th percentile so one hot spot (the road out of your driveway) doesn't wash
        // everything else out.
        var nonzero = counts.Where(c => c > 0.05f).ToArray();
        double max = 1;
        if (nonzero.Length > 0)
        {
            Array.Sort(nonzero);
            max = Math.Max(1, nonzero[(int)(0.995 * (nonzero.Length - 1))]);
        }
        double logMax = Math.Log(1 + max);

        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        var span = new byte[w * h * 4];
        for (int i = 0; i < counts.Length; i++)
        {
            float c = counts[i];
            if (c <= 0.02f) continue;
            double t = Math.Clamp(Math.Log(1 + c) / logMax, 0, 1);
            var col = palette.At(t);
            // Edges of a single faint line fade out with the antialiasing coverage.
            double alpha = Math.Clamp(Math.Min(1, c) * (0.55 + 0.45 * t), 0, 1);
            int o = i * 4;
            span[o] = (byte)(col.Red * alpha);
            span[o + 1] = (byte)(col.Green * alpha);
            span[o + 2] = (byte)(col.Blue * alpha);
            span[o + 3] = (byte)(255 * alpha);
        }
        System.Runtime.InteropServices.Marshal.Copy(span, 0, bmp.GetPixels(), span.Length);
        return bmp;
    }

    private static void DrawLabels(SKCanvas canvas, HeatmapOptions o, int w, int h, float scale, bool darkBase)
    {
        var fg = o.CaptionColor ?? (darkBase ? SKColors.White : new SKColor(0x1F, 0x29, 0x37));
        // A soft halo in the opposite brightness keeps the text readable over busy bits of map.
        bool lightText = 0.2126 * fg.Red + 0.7152 * fg.Green + 0.0722 * fg.Blue > 140;
        var shadow = lightText ? SKColors.Black.WithAlpha(170) : SKColors.White.WithAlpha(210);
        using var typeface = SKTypeface.FromFamilyName("Inter", SKFontStyle.Bold) ?? SKTypeface.Default;
        using var paint = new SKPaint { IsAntialias = true, Color = fg };
        using var halo = new SKPaint { IsAntialias = true, Color = shadow, ImageFilter = SKImageFilter.CreateBlur(3 * scale, 3 * scale) };
        float x = 24 * scale, y = h - 24 * scale, maxWidth = w - 48 * scale;

        float? above = null; // cap height of the line below, once one is drawn
        void Line(string text, float size)
        {
            // Long lines shrink to fit the width rather than running off the edge.
            using var measure = new SKPaint { Typeface = typeface, TextSize = size };
            float width = measure.MeasureText(text);
            if (width > maxWidth) size *= maxWidth / width;
            // Stack above the previous line: its cap height, a gap, then room for this line's descenders.
            if (above is { } cap) y -= cap + 9 * scale + size * 0.22f;
            using var font = new SKFont(typeface, size);
            canvas.DrawText(text, x, y, font, halo);
            canvas.DrawText(text, x, y, font, paint);
            above = size * 0.73f;
        }

        // Bottom-up: the caption at the bottom, your title above it.
        if (o.Caption.Length > 0) Line(o.Caption, 22 * scale);
        if (o.Title.Trim().Length > 0) Line(o.Title.Trim(), 34 * scale);

        var credit = TileCache.Attribution(o.Style);
        if (credit.Length > 0)
        {
            using var font = new SKFont(SKTypeface.Default, 12 * scale);
            using var measure = new SKPaint { Typeface = SKTypeface.Default, TextSize = 12 * scale };
            float tw = measure.MeasureText(credit);
            using var bg = new SKPaint { Color = (darkBase ? SKColors.Black : SKColors.White).WithAlpha(150) };
            using var creditPaint = new SKPaint { IsAntialias = true, Color = darkBase ? new SKColor(0xD0, 0xD4, 0xDA) : new SKColor(0x37, 0x41, 0x51) };
            var rect = SKRect.Create(w - tw - 14 * scale, h - 22 * scale, tw + 10 * scale, 18 * scale);
            canvas.DrawRect(rect, bg);
            canvas.DrawText(credit, rect.Left + 5 * scale, rect.Bottom - 5 * scale, font, creditPaint);
        }
    }
}
