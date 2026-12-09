namespace AcwrApp.Core;

/// <summary>Web Mercator maths for 256-pixel map tiles (the projection every web map uses).</summary>
public static class WebMercator
{
    public const int TileSize = 256;
    public const double MaxLat = 85.05112878;

    /// <summary>World pixel X at a (possibly fractional) zoom.</summary>
    public static double X(double lon, double zoom) => (lon + 180) / 360 * TileSize * Math.Pow(2, zoom);

    /// <summary>World pixel Y at a (possibly fractional) zoom.</summary>
    public static double Y(double lat, double zoom)
    {
        lat = Math.Clamp(lat, -MaxLat, MaxLat) * Math.PI / 180;
        return (1 - Math.Log(Math.Tan(lat) + 1 / Math.Cos(lat)) / Math.PI) / 2 * TileSize * Math.Pow(2, zoom);
    }

    public static double Lon(double x, double zoom) => x / (TileSize * Math.Pow(2, zoom)) * 360 - 180;

    public static double Lat(double y, double zoom)
    {
        double n = Math.PI - 2 * Math.PI * y / (TileSize * Math.Pow(2, zoom));
        return 180 / Math.PI * Math.Atan(Math.Sinh(n));
    }

    /// <summary>The (fractional) zoom at which <paramref name="area"/> fits in width × height pixels.</summary>
    public static double ZoomToFit(GeoBounds area, double width, double height, double maxZoom = 18)
    {
        double dx = X(area.East, 0) - X(area.West, 0);
        double dy = Y(area.South, 0) - Y(area.North, 0);
        double zx = dx > 0 ? Math.Log2(width / dx) : maxZoom;
        double zy = dy > 0 ? Math.Log2(height / dy) : maxZoom;
        return Math.Clamp(Math.Min(zx, zy), 1, maxZoom);
    }
}
