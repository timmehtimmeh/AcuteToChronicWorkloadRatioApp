using System.Collections.Concurrent;
using System.Net.Http.Headers;
using SkiaSharp;

namespace AcwrApp.Services.Maps;

/// <summary>Background map styles. All the maps come from OpenStreetMap; Dark and Light are recoloured here.</summary>
public enum MapStyle
{
    /// <summary>OpenStreetMap darkened to greys: good under heatmaps.</summary>
    Dark,
    /// <summary>OpenStreetMap washed out to light greys.</summary>
    Light,
    /// <summary>The standard OpenStreetMap map.</summary>
    Street,
    /// <summary>No map: plain black (heatmaps only).</summary>
    Black,
    /// <summary>No map: transparent PNG (heatmaps only).</summary>
    Transparent,
}

/// <summary>
/// Downloads OpenStreetMap tiles and keeps them on disk (<c>map-tiles</c> in the data folder) for 30 days, so each
/// tile is fetched once. Requests identify the app, as the OpenStreetMap tile policy asks, and at most two run at a
/// time. The dark and light styles are made from the same tiles, so they need no extra downloads or API keys.
/// Maps must credit OpenStreetMap; <see cref="Attribution"/> gives the text.
/// </summary>
public sealed class TileCache
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
    public const int MaxZoom = 18;

    private static readonly HttpClient Http = CreateClient();
    private readonly SemaphoreSlim _gate = new(2, 2);
    private readonly ConcurrentDictionary<string, Task<byte[]?>> _inFlight = new();

    public TileCache(string folder) => Folder = folder;

    public string Folder { get; }

    /// <summary>Why the last download failed, or null. Shown when a map comes out blank.</summary>
    public string? LastError { get; private set; }

    public static bool HasTiles(MapStyle s) => s is MapStyle.Dark or MapStyle.Light or MapStyle.Street;

    public static string Attribution(MapStyle s) => HasTiles(s) ? "© OpenStreetMap contributors" : "";

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AcuteToChronicWorkloadRatioApp", "1.0"));
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("(+https://github.com/timmehtimmeh/AcuteToChronicWorkloadRatioApp)"));
        return c;
    }

    /// <summary>The tile's PNG bytes, from disk if we have it, otherwise downloaded. Null if it can't be had.</summary>
    public Task<byte[]?> GetAsync(MapStyle style, int z, int x, int y, CancellationToken ct = default)
    {
        if (!HasTiles(style) || z < 0 || z > MaxZoom) return Task.FromResult<byte[]?>(null);
        int n = 1 << z;
        if (y < 0 || y >= n) return Task.FromResult<byte[]?>(null);
        x = ((x % n) + n) % n; // wrap around the date line
        return style == MapStyle.Street
            ? Once($"osm/{z}/{x}/{y}", () => SourceAsync(z, x, y, ct))
            : Once($"{style}/{z}/{x}/{y}", () => RecolouredAsync(style, z, x, y, ct));
    }

    private Task<byte[]?> Once(string key, Func<Task<byte[]?>> load)
    {
        return _inFlight.GetOrAdd(key, _ => Run());

        async Task<byte[]?> Run()
        {
            try { return await load(); }
            finally { _inFlight.TryRemove(key, out _); }
        }
    }

    private string PathFor(string layer, int z, int x, int y) =>
        Path.Combine(Folder, layer, z.ToString(), x.ToString(), y + ".png");

    private static bool Fresh(string path) => File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < MaxAge;

    private async Task<byte[]?> SourceAsync(int z, int x, int y, CancellationToken ct)
    {
        var path = PathFor("osm", z, x, y);
        try
        {
            if (Fresh(path)) return await File.ReadAllBytesAsync(path, ct);
            await _gate.WaitAsync(ct);
            try
            {
                using var resp = await Http.GetAsync($"https://tile.openstreetmap.org/{z}/{x}/{y}.png", ct);
                if (!resp.IsSuccessStatusCode)
                    throw new HttpRequestException($"the map server answered {(int)resp.StatusCode} {resp.ReasonPhrase}");
                var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(path, bytes, ct);
                LastError = null;
                return bytes;
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LastError = ex is TaskCanceledException ? "the map server didn't answer in time" : ex.Message;
            // Offline or refused: an old cached copy is better than nothing.
            try { if (File.Exists(path)) return await File.ReadAllBytesAsync(path, CancellationToken.None); }
            catch { /* ignore */ }
            return null;
        }
    }

    private async Task<byte[]?> RecolouredAsync(MapStyle style, int z, int x, int y, CancellationToken ct)
    {
        var path = PathFor(style.ToString().ToLowerInvariant(), z, x, y);
        try
        {
            if (Fresh(path)) return await File.ReadAllBytesAsync(path, ct);
        }
        catch { /* fall through and rebuild */ }
        var source = await GetAsync(MapStyle.Street, z, x, y, ct);
        if (source == null) return null;
        var bytes = await Task.Run(() => Recolour(source, style), ct);
        if (bytes == null) return null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, bytes, ct);
        }
        catch { /* the tile is still usable */ }
        return bytes;
    }

    /// <summary>
    /// Turns a standard OpenStreetMap tile into greys. Dark: land dark grey, roads lighter, water and buildings
    /// darker still, with a faint cool tint. Light: everything washed towards white.
    /// </summary>
    internal static byte[]? Recolour(byte[] png, MapStyle style)
    {
        using var src = SKBitmap.Decode(png);
        if (src == null) return null;
        using var bmp = src.Copy(SKColorType.Rgba8888);
        if (bmp == null) return null;

        var lut = new (byte R, byte G, byte B)[256];
        for (int i = 0; i < 256; i++)
        {
            double l = i / 255.0;
            if (style == MapStyle.Dark)
            {
                double t = Math.Clamp((l - 0.55) / 0.45, 0, 1);
                double v = 14 + 66 * t * t * t;
                lut[i] = ((byte)v, (byte)(v + 1), (byte)Math.Min(255, v + 5));
            }
            else
            {
                double v = 255 - (255 - i) * 0.42;
                lut[i] = ((byte)v, (byte)v, (byte)v);
            }
        }

        var pixels = new byte[bmp.ByteCount];
        System.Runtime.InteropServices.Marshal.Copy(bmp.GetPixels(), pixels, 0, pixels.Length);
        for (int o = 0; o < pixels.Length; o += 4)
        {
            int lum = (pixels[o] * 54 + pixels[o + 1] * 183 + pixels[o + 2] * 19) >> 8; // Rec. 709 weights
            var c = lut[Math.Min(255, lum)];
            pixels[o] = c.R; pixels[o + 1] = c.G; pixels[o + 2] = c.B; pixels[o + 3] = 255;
        }
        System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bmp.GetPixels(), pixels.Length);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
