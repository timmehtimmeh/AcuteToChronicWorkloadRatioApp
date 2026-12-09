namespace AcwrApp.Core;

public enum AcwrMethod
{
    /// <summary>Exponentially weighted moving averages (Williams et al., 2017).</summary>
    Ewma,

    /// <summary>Plain rolling averages: mean of the last 7 days ÷ mean of the last 28 days.</summary>
    RollingAverage,
}

/// <summary>How the ratio is worked out.</summary>
/// <param name="AcuteDays">Length of the acute (fatigue) window. Usually 7.</param>
/// <param name="ChronicDays">Length of the chronic (fitness) window. Usually 28.</param>
/// <param name="Uncoupled">
/// Rolling averages only: leave the acute week out of the chronic window, so the chronic average covers days 8–28.
/// </param>
public sealed record AcwrOptions(
    int AcuteDays = 7,
    int ChronicDays = 28,
    AcwrMethod Method = AcwrMethod.Ewma,
    bool Uncoupled = false)
{
    public AcwrOptions Validated()
    {
        int acute = Math.Clamp(AcuteDays, 1, 60);
        int chronic = Math.Clamp(ChronicDays, acute + 1, 180);
        return this with { AcuteDays = acute, ChronicDays = chronic };
    }
}

/// <summary>One day of the series. Acute and chronic are average load per day.</summary>
/// <param name="Load">Total load on this day.</param>
/// <param name="Ratio">Acute ÷ chronic, or null when chronic is zero.</param>
/// <param name="HasEnoughHistory">
/// False until a full chronic window of data exists; the ratio is unreliable (usually too high) before then.
/// </param>
/// <param name="WorkoutsMissingLoad">Workouts on this day that have no value for the metric (no RPE, or no TSS).</param>
public sealed record AcwrDay(
    DateOnly Date,
    double Load,
    double Acute,
    double Chronic,
    double? Ratio,
    bool HasEnoughHistory,
    int WorkoutsMissingLoad);

public enum AcwrZone
{
    None,
    /// <summary>Below 0.8: load is dropping relative to what you're used to.</summary>
    Low,
    /// <summary>0.8–1.3: the commonly cited "sweet spot".</summary>
    Optimal,
    /// <summary>1.3–1.5: ramping up quickly.</summary>
    High,
    /// <summary>Above 1.5: a spike well beyond your recent norm.</summary>
    VeryHigh,
}

public static class AcwrCalculator
{
    public const double LowBelow = 0.8;
    public const double HighAbove = 1.3;
    public const double VeryHighAbove = 1.5;

    public static AcwrZone Classify(double? ratio) => ratio switch
    {
        null => AcwrZone.None,
        < LowBelow => AcwrZone.Low,
        <= HighAbove => AcwrZone.Optimal,
        <= VeryHighAbove => AcwrZone.High,
        _ => AcwrZone.VeryHigh,
    };

    /// <summary>
    /// Works out the series for every day from the first workout through <paramref name="through"/>.
    /// Days without workouts count as zero load. Deleted workouts are ignored.
    /// </summary>
    public static IReadOnlyList<AcwrDay> Compute(
        IEnumerable<Workout> workouts, LoadMetric metric, AcwrOptions options, DateOnly through)
    {
        var opt = options.Validated();
        var live = workouts.Where(w => !w.IsDeleted).ToList();
        if (live.Count == 0) return Array.Empty<AcwrDay>();

        var first = live.Min(w => w.Date);
        if (through < first) return Array.Empty<AcwrDay>();

        int n = through.DayNumber - first.DayNumber + 1;
        var loads = new double[n];
        var missing = new int[n];
        foreach (var w in live)
        {
            int i = w.Date.DayNumber - first.DayNumber;
            if (i < 0 || i >= n) continue;
            if (w.Load(metric) is { } l && l > 0) loads[i] += l;
            else if (w.Load(metric) is null) missing[i]++;
        }

        var result = new AcwrDay[n];
        if (opt.Method == AcwrMethod.Ewma) ComputeEwma(loads, opt, result, first, missing);
        else ComputeRolling(loads, opt, result, first, missing);
        return result;
    }

    private static void ComputeRolling(double[] loads, AcwrOptions opt, AcwrDay[] result, DateOnly first, int[] missing)
    {
        int a = opt.AcuteDays, c = opt.ChronicDays;
        // prefix[i] = sum of loads[0..i-1]; days before the first workout count as zero.
        var prefix = new double[loads.Length + 1];
        for (int i = 0; i < loads.Length; i++) prefix[i + 1] = prefix[i] + loads[i];
        double Sum(int fromInclusive, int toInclusive) =>
            toInclusive < 0 ? 0 : prefix[toInclusive + 1] - prefix[Math.Max(fromInclusive, 0)];

        for (int i = 0; i < loads.Length; i++)
        {
            double acute = Sum(i - a + 1, i) / a;
            double chronic = opt.Uncoupled
                ? Sum(i - c + 1, i - a) / (c - a)
                : Sum(i - c + 1, i) / c;
            result[i] = Make(first.AddDays(i), loads[i], acute, chronic, i >= c - 1, missing[i]);
        }
    }

    private static void ComputeEwma(double[] loads, AcwrOptions opt, AcwrDay[] result, DateOnly first, int[] missing)
    {
        double la = 2.0 / (opt.AcuteDays + 1);
        double lc = 2.0 / (opt.ChronicDays + 1);

        // Start both averages at the mean daily load of the first chronic window instead of zero. Starting at
        // zero makes the chronic average lag for weeks, which inflates every early ratio.
        int seedDays = Math.Min(opt.ChronicDays, loads.Length);
        double seed = 0;
        for (int i = 0; i < seedDays; i++) seed += loads[i];
        seed /= opt.ChronicDays;

        double acute = seed, chronic = seed;
        for (int i = 0; i < loads.Length; i++)
        {
            acute = loads[i] * la + (1 - la) * acute;
            chronic = loads[i] * lc + (1 - lc) * chronic;
            result[i] = Make(first.AddDays(i), loads[i], acute, chronic, i >= opt.ChronicDays - 1, missing[i]);
        }
    }

    private static AcwrDay Make(DateOnly date, double load, double acute, double chronic, bool enough, int missing) =>
        new(date, load, acute, chronic, chronic > 1e-9 ? acute / chronic : null, enough, missing);

    /// <summary>Workouts in the chronic window ending on <paramref name="date"/> that have no value for the metric.</summary>
    public static int MissingInWindow(IEnumerable<Workout> workouts, LoadMetric metric, DateOnly date, int days) =>
        workouts.Count(w => !w.IsDeleted && w.Date <= date && w.Date > date.AddDays(-days) && w.Load(metric) is null);
}
