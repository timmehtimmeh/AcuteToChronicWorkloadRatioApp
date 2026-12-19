namespace AcwrApp.Core;

/// <summary>How TSS is estimated from heart rate for workouts without power (Settings → Ratio).</summary>
public enum HrTssMethod
{
    /// <summary>From the workout's average heart rate: hours × (avg HR ÷ LTHR)² × 100.</summary>
    Average,

    /// <summary>
    /// From the time spent at each heart rate: every stretch counts by its own (HR ÷ LTHR)², so hard intervals weigh
    /// more than in an average. Falls back to the average for a workout whose heart-rate samples aren't here.
    /// </summary>
    Zones,
}

/// <summary>Heart-rate TSS settings: a usable lactate threshold heart rate turns it on.</summary>
public sealed record HrTssOptions(int Lthr, HrTssMethod Method)
{
    public const int MinLthr = 100, MaxLthr = 220;

    public static bool IsValidLthr(int? lthr) => lthr is >= MinLthr and <= MaxLthr;

    /// <summary>The options for these settings, or null when heart-rate TSS is off (no usable LTHR).</summary>
    public static HrTssOptions? From(int? lthr, HrTssMethod method) => IsValidLthr(lthr) ? new HrTssOptions(lthr!.Value, method) : null;
}

/// <summary>
/// TSS from heart rate, for workouts without power. Like power TSS, an hour at threshold scores 100: the intensity is
/// heart rate ÷ lactate threshold heart rate (LTHR). Heart rate lags behind short efforts, so sprints and short
/// intervals are undercounted either way.
/// </summary>
public static class HeartRateTss
{
    /// <summary>Seconds at each heart rate (1-bpm bands) from timestamped samples. Gaps over 10 s (pauses) count as
    /// 1 s. Null with under a minute of heart rate.</summary>
    public static Dictionary<int, double>? Histogram(IReadOnlyList<(DateTime Time, double Bpm)> samples)
    {
        var s = samples.Where(x => x.Bpm is >= 30 and <= 250).OrderBy(x => x.Time).ToList();
        if (s.Count < 2) return null;
        var hist = new Dictionary<int, double>();
        double total = 0;
        for (int i = 0; i < s.Count; i++)
        {
            double dt = i + 1 < s.Count ? (s[i + 1].Time - s[i].Time).TotalSeconds : 1;
            if (dt <= 0) continue;
            if (dt > 10) dt = 1; // a pause or a dropout: don't credit the gap
            int bpm = (int)Math.Round(s[i].Bpm);
            hist[bpm] = hist.GetValueOrDefault(bpm) + dt;
            total += dt;
        }
        return total >= 60 ? hist : null;
    }

    /// <summary>Adds one histogram into another (multisport files, several sessions).</summary>
    public static Dictionary<int, double>? Merge(IEnumerable<Dictionary<int, double>?> parts)
    {
        Dictionary<int, double>? all = null;
        foreach (var p in parts)
        {
            if (p is null) continue;
            all ??= new Dictionary<int, double>();
            foreach (var (bpm, sec) in p) all[bpm] = all.GetValueOrDefault(bpm) + sec;
        }
        return all;
    }

    public static double FromAverage(double averageHr, double seconds, int lthr)
    {
        double intensity = averageHr / lthr;
        return seconds / 3600.0 * intensity * intensity * 100;
    }

    /// <summary>Each band's time × (its HR ÷ LTHR)² × 100, added up. <paramref name="seconds"/> scales it to the
    /// workout's duration when the samples cover a different time (a watch that also counted paused time, say).</summary>
    public static double FromHistogram(IReadOnlyDictionary<int, double> hist, int lthr, double? seconds = null)
    {
        double total = hist.Values.Sum(), tss = 0;
        foreach (var (bpm, sec) in hist)
        {
            double intensity = (double)bpm / lthr;
            tss += sec / 3600.0 * intensity * intensity * 100;
        }
        return seconds is > 0 && total > 0 ? tss * seconds.Value / total : tss;
    }

    /// <summary>Joe Friel's cycling heart-rate zones as fractions of LTHR: Z1 below 81 %, Z2 81–89 %, Z3 90–93 %,
    /// Z4 94–99 %, Z5a 100–102 %, Z5b 103–106 %, Z5c above 106 %.</summary>
    public static readonly (string Name, double UpTo)[] Zones =
    {
        ("Z1", 0.81), ("Z2", 0.90), ("Z3", 0.94), ("Z4", 1.00), ("Z5a", 1.03), ("Z5b", 1.07), ("Z5c", double.MaxValue),
    };

    /// <summary>Seconds in each of <see cref="Zones"/> for a histogram and LTHR.</summary>
    public static double[] ZoneSeconds(IReadOnlyDictionary<int, double> hist, int lthr)
    {
        var z = new double[Zones.Length];
        foreach (var (bpm, sec) in hist)
        {
            double f = (double)bpm / lthr;
            int i = Array.FindIndex(Zones, x => f < x.UpTo);
            z[i < 0 ? Zones.Length - 1 : i] += sec;
        }
        return z;
    }

    /// <summary>"mostly Z2", or "Z2 and Z3": the one or two zones with the most time.</summary>
    public static string MainZones(IReadOnlyDictionary<int, double> hist, int lthr)
    {
        var z = ZoneSeconds(hist, lthr);
        double total = z.Sum();
        var top = Enumerable.Range(0, z.Length).OrderByDescending(i => z[i]).ToList();
        if (total <= 0) return "";
        return z[top[0]] / total >= 0.6 ? $"mostly {Zones[top[0]].Name}" : $"{Zones[Math.Min(top[0], top[1])].Name} and {Zones[Math.Max(top[0], top[1])].Name}";
    }
}
