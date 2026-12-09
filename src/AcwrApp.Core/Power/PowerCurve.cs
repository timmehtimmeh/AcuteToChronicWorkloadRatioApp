namespace AcwrApp.Core;

/// <summary>A point on a power curve: the best average power held for a duration.</summary>
/// <param name="Source">The ride it came from (for a best-of curve), or null.</param>
public sealed record CurvePoint(int Seconds, double Watts, Workout? Source = null);

/// <summary>
/// Mean-maximal power: for each of a set of durations, the highest average power held for that long. Each ride
/// gets one from its second-by-second power, and the best of all rides in a window is your power curve (often
/// called a critical power curve).
/// </summary>
public static class PowerCurve
{
    /// <summary>The durations stored for every ride, 1 second to 4 hours.</summary>
    public static readonly int[] Durations =
    {
        1, 2, 3, 5, 8, 10, 15, 20, 30, 45, 60, 90, 120, 180, 240, 300, 420, 600, 720, 900,
        1200, 1800, 2400, 3600, 5400, 7200, 10800, 14400,
    };

    /// <summary>Longest gap filled with zeros (a long stop shouldn't make the array huge).</summary>
    private const int MaxGapFill = 3600;

    /// <summary>
    /// The ride's mean-maximal power at each of <see cref="Durations"/> it's long enough for. Power is resampled to
    /// one value a second: short dropouts (up to 5 s) hold the last value; longer gaps (stops, auto-pause) count as
    /// zero watts so efforts on either side of a stop aren't joined up. Null with under 10 seconds of data.
    /// </summary>
    public static Dictionary<int, double>? FromSamples(IReadOnlyList<(DateTime Time, double Watts)> samples)
    {
        if (samples.Count < 2) return null;
        var ordered = samples.OrderBy(s => s.Time).ToList();

        var perSecond = new List<double>(ordered.Count + 16);
        for (int i = 0; i < ordered.Count; i++)
        {
            double w = Math.Clamp(ordered[i].Watts, 0, 3000);
            perSecond.Add(w);
            if (i + 1 >= ordered.Count) break;
            int gap = (int)Math.Round((ordered[i + 1].Time - ordered[i].Time).TotalSeconds);
            if (gap <= 1) continue;
            double fill = gap <= 5 ? w : 0;
            for (int k = 1; k < Math.Min(gap, MaxGapFill); k++) perSecond.Add(fill);
        }
        return FromPerSecond(perSecond);
    }

    /// <summary>Mean-maximal power from one-value-per-second data.</summary>
    public static Dictionary<int, double>? FromPerSecond(IReadOnlyList<double> watts)
    {
        int n = watts.Count;
        if (n < 10) return null;
        var prefix = new double[n + 1];
        for (int i = 0; i < n; i++) prefix[i + 1] = prefix[i] + watts[i];

        var curve = new Dictionary<int, double>();
        foreach (int d in Durations)
        {
            if (d > n) break;
            double best = 0;
            for (int end = d; end <= n; end++)
            {
                double sum = prefix[end] - prefix[end - d];
                if (sum > best) best = sum;
            }
            if (best > 0) curve[d] = Math.Round(best / d, 1);
        }
        return curve.Count > 0 ? curve : null;
    }

    /// <summary>
    /// The best power at each duration over the given rides, with the ride it came from. Durations nobody reached
    /// are left out.
    /// </summary>
    public static IReadOnlyList<CurvePoint> Best(IEnumerable<Workout> rides)
    {
        var best = new Dictionary<int, CurvePoint>();
        foreach (var w in rides)
        {
            if (w.PowerCurve is not { } c) continue;
            foreach (var (d, p) in c)
                if (!best.TryGetValue(d, out var cur) || p > cur.Watts) best[d] = new CurvePoint(d, p, w);
        }
        return best.Values.OrderBy(p => p.Seconds).ToList();
    }

    /// <summary>One ride's curve as points.</summary>
    public static IReadOnlyList<CurvePoint> Of(Workout w) =>
        w.PowerCurve?.OrderBy(kv => kv.Key).Select(kv => new CurvePoint(kv.Key, kv.Value, w)).ToList()
        ?? (IReadOnlyList<CurvePoint>)Array.Empty<CurvePoint>();

    /// <summary>"5 s", "1 min", "1 h 30".</summary>
    public static string Label(int seconds) => seconds switch
    {
        < 60 => $"{seconds} s",
        < 3600 when seconds % 60 == 0 => $"{seconds / 60} min",
        < 3600 => $"{seconds / 60}:{seconds % 60:00} min",
        _ when seconds % 3600 == 0 => $"{seconds / 3600} h",
        _ => $"{seconds / 3600} h {seconds % 3600 / 60:00}",
    };
}

/// <summary>An FTP estimate from a power curve, with the numbers behind it.</summary>
/// <param name="Ftp">The estimate in watts, or null when the curve doesn't have long enough efforts.</param>
/// <param name="Method">How <paramref name="Ftp"/> was worked out.</param>
/// <param name="CriticalPower">From the two-parameter critical power model fitted to 3–20 minute bests.</param>
/// <param name="WPrime">W′ (joules): the work you can do above critical power before tiring.</param>
public sealed record FtpEstimate(
    int? Ftp,
    string Method,
    double? CriticalPower,
    double? WPrime,
    double? Best20Min,
    double? Best60Min,
    int ModelPoints);

public static class FtpEstimator
{
    /// <summary>Durations used to fit the critical power model (3 to 20 minutes).</summary>
    public static readonly int[] ModelDurations = { 180, 240, 300, 420, 600, 720, 900, 1200 };

    /// <summary>
    /// FTP is estimated as 95% of the best 20-minute power (the usual field-test rule). Without a 20-minute effort
    /// it falls back to critical power from the model, then to the best hour. Critical power and W′ come from fitting
    /// work = CP × time + W′ to the 3–20 minute bests (the two-parameter model).
    /// </summary>
    public static FtpEstimate Estimate(IReadOnlyList<CurvePoint> best)
    {
        double? At(int s) => best.FirstOrDefault(p => p.Seconds == s)?.Watts;
        var b20 = At(1200);
        var b60 = At(3600);

        var pts = best.Where(p => ModelDurations.Contains(p.Seconds)).ToList();
        double? cp = null, wPrime = null;
        if (pts.Count >= 3)
        {
            // Least squares on work (J) against time (s): slope = CP, intercept = W′.
            double n = pts.Count;
            double sx = pts.Sum(p => (double)p.Seconds), sy = pts.Sum(p => p.Watts * p.Seconds);
            double sxx = pts.Sum(p => (double)p.Seconds * p.Seconds), sxy = pts.Sum(p => p.Seconds * p.Watts * p.Seconds);
            double denom = n * sxx - sx * sx;
            if (denom > 0)
            {
                double slope = (n * sxy - sx * sy) / denom;
                double intercept = (sy - slope * sx) / n;
                if (slope > 0 && intercept > 0) { cp = slope; wPrime = intercept; }
            }
        }

        if (b20 is { } t) return new FtpEstimate((int)Math.Round(0.95 * t), "95% of your best 20 minutes", cp, wPrime, b20, b60, pts.Count);
        if (cp is { } c) return new FtpEstimate((int)Math.Round(c), "critical power from your 3–20 minute bests", cp, wPrime, b20, b60, pts.Count);
        if (b60 is { } h) return new FtpEstimate((int)Math.Round(h), "your best hour", cp, wPrime, b20, b60, pts.Count);
        return new FtpEstimate(null, "", cp, wPrime, b20, b60, pts.Count);
    }

    /// <summary>The critical power model's predicted power for a duration: CP + W′ / t.</summary>
    public static double ModelPower(double cp, double wPrime, double seconds) => cp + wPrime / seconds;
}
