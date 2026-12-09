using System.Text;

namespace AcwrApp.Core;

/// <summary>A position in degrees (WGS 84).</summary>
public readonly record struct GeoPoint(double Lat, double Lon);

/// <summary>A latitude/longitude box.</summary>
public readonly record struct GeoBounds(double South, double West, double North, double East)
{
    public double CenterLat => (South + North) / 2;
    public double CenterLon => (West + East) / 2;
    public bool Contains(GeoPoint p) => p.Lat >= South && p.Lat <= North && p.Lon >= West && p.Lon <= East;

    public static GeoBounds? Of(IEnumerable<GeoPoint> points)
    {
        double s = 90, n = -90, w = 180, e = -180;
        bool any = false;
        foreach (var p in points)
        {
            any = true;
            s = Math.Min(s, p.Lat); n = Math.Max(n, p.Lat);
            w = Math.Min(w, p.Lon); e = Math.Max(e, p.Lon);
        }
        return any ? new GeoBounds(s, w, n, e) : null;
    }

    /// <summary>The box grown by a fraction of its size on every side (with a small minimum).</summary>
    public GeoBounds Pad(double fraction)
    {
        double dLat = Math.Max((North - South) * fraction, 0.002), dLon = Math.Max((East - West) * fraction, 0.002);
        return new GeoBounds(South - dLat, West - dLon, North + dLat, East + dLon);
    }
}

/// <summary>GPS track helpers: simplifying, measuring and compact text encoding.</summary>
public static class Track
{
    private const double EarthRadius = 6371000;

    /// <summary>FIT stores positions in "semicircles": 2³¹ semicircles = 180°.</summary>
    public static double FromSemicircles(int s) => s * (180.0 / 2147483648.0);

    public static double DistanceMeters(GeoPoint a, GeoPoint b)
    {
        double dLat = (b.Lat - a.Lat) * Math.PI / 180, dLon = (b.Lon - a.Lon) * Math.PI / 180;
        double h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                   Math.Cos(a.Lat * Math.PI / 180) * Math.Cos(b.Lat * Math.PI / 180) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * EarthRadius * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    public static double LengthMeters(IReadOnlyList<GeoPoint> pts)
    {
        double d = 0;
        for (int i = 1; i < pts.Count; i++) d += DistanceMeters(pts[i - 1], pts[i]);
        return d;
    }

    /// <summary>
    /// Douglas–Peucker simplification: drops points that are within <paramref name="toleranceMeters"/> of the line
    /// through their neighbours, so a two-hour ride keeps its shape with a few hundred points instead of thousands.
    /// </summary>
    public static List<GeoPoint> Simplify(IReadOnlyList<GeoPoint> pts, double toleranceMeters = 4)
    {
        if (pts.Count < 3) return pts.ToList();
        // Flatten to metres around the first point (fine for anything ride-sized).
        double lat0 = pts[0].Lat * Math.PI / 180, kx = Math.Cos(lat0) * EarthRadius * Math.PI / 180, ky = EarthRadius * Math.PI / 180;
        var xs = pts.Select(p => p.Lon * kx).ToArray();
        var ys = pts.Select(p => p.Lat * ky).ToArray();

        var keep = new bool[pts.Count];
        keep[0] = keep[^1] = true;
        var stack = new Stack<(int, int)>();
        stack.Push((0, pts.Count - 1));
        double tol2 = toleranceMeters * toleranceMeters;
        while (stack.Count > 0)
        {
            var (a, b) = stack.Pop();
            double dx = xs[b] - xs[a], dy = ys[b] - ys[a], len2 = dx * dx + dy * dy;
            int idx = -1;
            double maxD = 0;
            for (int i = a + 1; i < b; i++)
            {
                double px = xs[i] - xs[a], py = ys[i] - ys[a];
                double t = len2 > 0 ? Math.Clamp((px * dx + py * dy) / len2, 0, 1) : 0;
                double ex = px - t * dx, ey = py - t * dy, d2 = ex * ex + ey * ey;
                if (d2 > maxD) { maxD = d2; idx = i; }
            }
            if (idx >= 0 && maxD > tol2)
            {
                keep[idx] = true;
                stack.Push((a, idx));
                stack.Push((idx, b));
            }
        }
        var result = new List<GeoPoint>();
        for (int i = 0; i < pts.Count; i++) if (keep[i]) result.Add(pts[i]);
        return result;
    }

    /// <summary>Encodes points with Google's polyline algorithm (5 decimal places, about 1 m).</summary>
    public static string Encode(IReadOnlyList<GeoPoint> pts)
    {
        var sb = new StringBuilder(pts.Count * 6);
        long lastLat = 0, lastLon = 0;
        foreach (var p in pts)
        {
            long lat = (long)Math.Round(p.Lat * 1e5), lon = (long)Math.Round(p.Lon * 1e5);
            Write(sb, lat - lastLat);
            Write(sb, lon - lastLon);
            lastLat = lat;
            lastLon = lon;
        }
        return sb.ToString();

        static void Write(StringBuilder sb, long v)
        {
            v = v < 0 ? ~(v << 1) : v << 1;
            while (v >= 0x20)
            {
                sb.Append((char)((0x20 | (v & 0x1f)) + 63));
                v >>= 5;
            }
            sb.Append((char)(v + 63));
        }
    }

    public static List<GeoPoint> Decode(string encoded)
    {
        var pts = new List<GeoPoint>();
        int i = 0;
        long lat = 0, lon = 0;
        while (i < encoded.Length)
        {
            lat += Read(encoded, ref i);
            if (i >= encoded.Length) break;
            lon += Read(encoded, ref i);
            pts.Add(new GeoPoint(lat / 1e5, lon / 1e5));
        }
        return pts;

        static long Read(string s, ref int i)
        {
            long result = 0;
            int shift = 0;
            int b;
            do
            {
                b = s[i++] - 63;
                result |= (long)(b & 0x1f) << shift;
                shift += 5;
            } while (b >= 0x20 && i < s.Length);
            return (result & 1) != 0 ? ~(result >> 1) : result >> 1;
        }
    }

    /// <summary>Drops obvious GPS glitches: points at 0,0 and jumps faster than 150 km/h from the previous point.</summary>
    public static List<GeoPoint> Clean(IReadOnlyList<(DateTime Time, GeoPoint Point)> samples)
    {
        var result = new List<GeoPoint>();
        (DateTime Time, GeoPoint Point)? last = null;
        foreach (var s in samples.OrderBy(s => s.Time))
        {
            if (Math.Abs(s.Point.Lat) < 1e-6 && Math.Abs(s.Point.Lon) < 1e-6) continue;
            if (last is { } l)
            {
                double secs = Math.Max(1, (s.Time - l.Time).TotalSeconds);
                if (DistanceMeters(l.Point, s.Point) / secs > 42) continue;
            }
            result.Add(s.Point);
            last = s;
        }
        return result;
    }
}

/// <summary>
/// GPS tracks, one small text file per workout (<c>tracks/&lt;id&gt;.polyline</c> in the data folder), kept out of
/// workouts.json so that file stays small.
/// </summary>
public sealed class TrackStore
{
    public TrackStore(string folder) => Folder = folder;

    public string Folder { get; }

    private string PathFor(string workoutId) => System.IO.Path.Combine(Folder, workoutId + ".polyline");

    public bool Has(string workoutId) => File.Exists(PathFor(workoutId));

    /// <summary>The stored track as text (an encoded polyline), for backups. Null if there's none.</summary>
    public string? ReadRaw(string workoutId)
    {
        try { return File.Exists(PathFor(workoutId)) ? File.ReadAllText(PathFor(workoutId)) : null; }
        catch (IOException) { return null; }
    }

    /// <summary>Stores a track given as text (from a backup).</summary>
    public void WriteRaw(string workoutId, string encoded)
    {
        Directory.CreateDirectory(Folder);
        var tmp = PathFor(workoutId) + ".tmp";
        File.WriteAllText(tmp, encoded);
        File.Move(tmp, PathFor(workoutId), overwrite: true);
    }

    public void Save(string workoutId, IReadOnlyList<GeoPoint> points)
    {
        Directory.CreateDirectory(Folder);
        var tmp = PathFor(workoutId) + ".tmp";
        File.WriteAllText(tmp, Track.Encode(points));
        File.Move(tmp, PathFor(workoutId), overwrite: true);
    }

    public List<GeoPoint>? Load(string workoutId)
    {
        try
        {
            var path = PathFor(workoutId);
            return File.Exists(path) ? Track.Decode(File.ReadAllText(path)) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Saves the tracks that imports or downloads just attached to workouts (<see cref="Workout.PendingTrack"/>).
    /// Returns how many were saved.
    /// </summary>
    public int SavePending(IEnumerable<Workout> workouts)
    {
        int n = 0;
        foreach (var w in workouts.Where(w => w.PendingTrack is { Count: > 1 }))
        {
            Save(w.Id, w.PendingTrack!);
            w.HasTrack = true;
            w.PendingTrack = null;
            n++;
        }
        return n;
    }
}
