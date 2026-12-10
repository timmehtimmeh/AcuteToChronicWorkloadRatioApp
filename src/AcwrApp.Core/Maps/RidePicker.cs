namespace AcwrApp.Core;

/// <summary>A ride's track with its bounding box, for picking by clicking on a map.</summary>
public sealed record PickableTrack(string Id, IReadOnlyList<GeoPoint> Points, GeoBounds Box)
{
    public static PickableTrack? Of(string id, IReadOnlyList<GeoPoint> points) =>
        points.Count > 1 && GeoBounds.Of(points) is { } b ? new PickableTrack(id, points, b) : null;
}

/// <summary>Which rides pass near a point on the map (a click).</summary>
public static class RidePicker
{
    /// <summary>
    /// The tracks that come within <paramref name="toleranceMeters"/> of <paramref name="at"/>, closest first, at most
    /// <paramref name="max"/> of them (when more pass that close, the closest ones). All of them by default.
    /// </summary>
    public static List<(string Id, double Meters)> Near(GeoPoint at, double toleranceMeters, IEnumerable<PickableTrack> tracks, int max = int.MaxValue)
    {
        double dLat = toleranceMeters / 111_320.0;
        double dLon = toleranceMeters / (111_320.0 * Math.Max(0.01, Math.Cos(at.Lat * Math.PI / 180)));
        var hits = new List<(string Id, double Meters)>();
        foreach (var t in tracks)
        {
            var b = t.Box;
            if (at.Lat < b.South - dLat || at.Lat > b.North + dLat || at.Lon < b.West - dLon || at.Lon > b.East + dLon) continue;
            double d = DistanceMeters(at, t.Points);
            if (d <= toleranceMeters) hits.Add((t.Id, d));
        }
        return hits.OrderBy(h => h.Meters).Take(max).ToList();
    }

    /// <summary>Shortest distance in metres from a point to a track (its line segments), on a local flat projection.</summary>
    public static double DistanceMeters(GeoPoint p, IReadOnlyList<GeoPoint> track)
    {
        if (track.Count == 0) return double.PositiveInfinity;
        double kx = 111_320.0 * Math.Cos(p.Lat * Math.PI / 180), ky = 110_574.0;
        double best = double.PositiveInfinity;
        double ax = (track[0].Lon - p.Lon) * kx, ay = (track[0].Lat - p.Lat) * ky;
        if (track.Count == 1) return Math.Sqrt(ax * ax + ay * ay);
        for (int i = 1; i < track.Count; i++)
        {
            double bx = (track[i].Lon - p.Lon) * kx, by = (track[i].Lat - p.Lat) * ky;
            double dx = bx - ax, dy = by - ay, len2 = dx * dx + dy * dy;
            double t = len2 > 0 ? Math.Clamp(-(ax * dx + ay * dy) / len2, 0, 1) : 0;
            double cx = ax + t * dx, cy = ay + t * dy;
            double d2 = cx * cx + cy * cy;
            if (d2 < best) best = d2;
            ax = bx; ay = by;
        }
        return Math.Sqrt(best);
    }
}
