namespace AcwrApp.Core;

/// <summary>Which workouts go into a heatmap.</summary>
public enum HeatmapRange { Last30Days, Last90Days, Last365Days, Last50Rides, Last200Rides, All, ThisYear, Year }

/// <summary>Which part of the map the heatmap shows.</summary>
public enum HeatmapArea
{
    /// <summary>The area around the place with the most riding, so one-off trips far away don't shrink it.</summary>
    WhereIRideMost,
    /// <summary>Everything the selected rides cover.</summary>
    AllSelected,
    /// <summary>The area currently shown in the ride map window.</summary>
    RideMapView,
}

public static class HeatmapSelection
{
    /// <summary>The workouts in range that have a GPS track, newest first.</summary>
    /// <param name="year">For <see cref="HeatmapRange.Year"/>: the calendar year to show.</param>
    /// <param name="includeVirtual">Include virtual rides (Zwift and the like), whose tracks are of the game's map.</param>
    public static List<Workout> Pick(IEnumerable<Workout> workouts, HeatmapRange range, bool ridesOnly, DateOnly today,
        int? year = null, bool includeVirtual = true)
    {
        var withTracks = workouts
            .Where(w => !w.IsDeleted && !w.IsPlanned && w.HasTrack && (!ridesOnly || w.IsRide) && (includeVirtual || !w.IsVirtual))
            .OrderByDescending(w => w.StartLocal)
            .ToList();
        return range switch
        {
            HeatmapRange.Last30Days => withTracks.Where(w => w.Date > today.AddDays(-30)).ToList(),
            HeatmapRange.Last90Days => withTracks.Where(w => w.Date > today.AddDays(-90)).ToList(),
            HeatmapRange.Last365Days => withTracks.Where(w => w.Date > today.AddDays(-365)).ToList(),
            HeatmapRange.Last50Rides => withTracks.Take(50).ToList(),
            HeatmapRange.Last200Rides => withTracks.Take(200).ToList(),
            HeatmapRange.ThisYear => withTracks.Where(w => w.Date.Year == today.Year).ToList(),
            HeatmapRange.Year => withTracks.Where(w => w.Date.Year == (year ?? today.Year)).ToList(),
            _ => withTracks,
        };
    }

    /// <summary>The bounds of every point.</summary>
    public static GeoBounds? AllBounds(IReadOnlyList<IReadOnlyList<GeoPoint>> tracks) =>
        GeoBounds.Of(tracks.SelectMany(t => t))?.Pad(0.04);

    /// <summary>
    /// The area around where you ride most: the 0.25° grid cell with the most track points, then the extent of the
    /// riding within about 60 km of it (trimming the outer 1% so a single long ride doesn't stretch it).
    /// </summary>
    public static GeoBounds? DensestArea(IReadOnlyList<IReadOnlyList<GeoPoint>> tracks)
    {
        // Each track's footprint: the ~200 m squares it passes through, each counted once. Counting raw GPS points
        // instead would let one velodrome session (thousands of points going round the same oval) outweigh a
        // whole season of road rides.
        var all = tracks.SelectMany(Footprint).ToList();
        if (all.Count == 0) return null;
        const double cell = 0.25;
        var best = all
            .GroupBy(p => ((int)Math.Floor(p.Lat / cell), (int)Math.Floor(p.Lon / cell)))
            .OrderByDescending(g => g.Count())
            .First();
        // Centre on the middle of what's in that square (the square's own centre could be out at sea), then take
        // everything within 40 km: a one-off ride in the mountains doesn't stretch the map.
        var center = new GeoPoint(Median(best.Select(p => p.Lat)), Median(best.Select(p => p.Lon)));
        var near = all.Where(p => Track.DistanceMeters(p, center) < 40_000).ToList();
        if (near.Count < 2) return AllBounds(tracks);

        double Pct(List<double> v, double q) => v[Math.Clamp((int)Math.Round(q * (v.Count - 1)), 0, v.Count - 1)];
        var lats = near.Select(p => p.Lat).OrderBy(x => x).ToList();
        var lons = near.Select(p => p.Lon).OrderBy(x => x).ToList();
        return new GeoBounds(Pct(lats, 0.01), Pct(lons, 0.01), Pct(lats, 0.99), Pct(lons, 0.99)).Pad(0.05);
    }

    private static double Median(IEnumerable<double> values)
    {
        var v = values.OrderBy(x => x).ToList();
        return v[v.Count / 2];
    }

    /// <summary>The centres of the ~200 m squares a track passes through, once each (straight stretches filled in).</summary>
    internal static IEnumerable<GeoPoint> Footprint(IReadOnlyList<GeoPoint> track)
    {
        const double step = 0.002;
        var seen = new HashSet<(int, int)>();
        for (int i = 0; i < track.Count; i++)
        {
            var a = i == 0 ? track[0] : track[i - 1];
            var b = track[i];
            int n = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(b.Lat - a.Lat), Math.Abs(b.Lon - a.Lon)) / step));
            for (int k = 1; k <= n; k++)
            {
                double t = (double)k / n;
                var key = ((int)Math.Floor((a.Lat + (b.Lat - a.Lat) * t) / step), (int)Math.Floor((a.Lon + (b.Lon - a.Lon) * t) / step));
                if (seen.Add(key)) yield return new GeoPoint((key.Item1 + 0.5) * step, (key.Item2 + 0.5) * step);
            }
        }
    }

    /// <summary>"253 rides · Jan 2025 – Dec 2026 · 9,480 km" (or miles).</summary>
    public static string Caption(IReadOnlyList<Workout> picked, bool ridesOnly, bool miles = false)
    {
        if (picked.Count == 0) return "";
        var first = picked.Min(w => w.StartLocal);
        var last = picked.Max(w => w.StartLocal);
        string noun = ridesOnly ? (picked.Count == 1 ? "ride" : "rides") : (picked.Count == 1 ? "activity" : "activities");
        string span = first.ToString("MMM yyyy") == last.ToString("MMM yyyy")
            ? last.ToString("MMM yyyy")
            : $"{first:MMM yyyy} – {last:MMM yyyy}";
        double meters = picked.Sum(w => w.DistanceMeters ?? 0);
        string distance = meters <= 0 ? "" : miles ? $" · {meters / 1609.344:#,0} mi" : $" · {meters / 1000:#,0} km";
        return $"{picked.Count:#,0} {noun} · {span}" + distance;
    }
}
