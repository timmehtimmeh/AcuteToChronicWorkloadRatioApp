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
    /// Days without workouts count as zero load. Deleted workouts are ignored, and so are planned rides unless
    /// <paramref name="extra"/> passes them in (that's how projections are made).
    /// </summary>
    /// <param name="extra">Planned rides to treat as done, for a projection.</param>
    public static IReadOnlyList<AcwrDay> Compute(
        IEnumerable<Workout> workouts, LoadMetric metric, AcwrOptions options, DateOnly through,
        IEnumerable<Workout>? extra = null)
    {
        var opt = options.Validated();
        var live = workouts.Where(w => !w.IsDeleted && !w.IsPlanned).ToList();
        if (extra != null) live.AddRange(extra);
        if (live.Count == 0) return Array.Empty<AcwrDay>();

        var first = live.Min(w => w.Date);
        if (through < first) return Array.Empty<AcwrDay>();

        int n = through.DayNumber - first.DayNumber + 1;
        var (loads, missing) = DailyLoads(live, metric, first, n);

        var projector = LoadProjector.Start(opt, LoadProjector.SeedFor(loads, opt));
        var result = new AcwrDay[n];
        for (int i = 0; i < n; i++) result[i] = projector.Step(first.AddDays(i), loads[i], missing[i]);
        return result;
    }

    /// <summary>Total load per day from <paramref name="first"/>, and how many workouts lacked a value.</summary>
    internal static (double[] Loads, int[] Missing) DailyLoads(IEnumerable<Workout> workouts, LoadMetric metric, DateOnly first, int days)
    {
        var loads = new double[days];
        var missing = new int[days];
        foreach (var w in workouts)
        {
            int i = w.Date.DayNumber - first.DayNumber;
            if (i < 0 || i >= days) continue;
            if (w.Load(metric) is { } l && l > 0) loads[i] += l;
            else if (w.Load(metric) is null && !w.IsRestDay) missing[i]++;
        }
        return (loads, missing);
    }

    /// <summary>Workouts in the chronic window ending on <paramref name="date"/> that have no value for the metric.</summary>
    public static int MissingInWindow(IEnumerable<Workout> workouts, LoadMetric metric, DateOnly date, int days) =>
        MissingWorkouts(workouts, metric, date, days).Count;

    /// <summary>The workouts behind <see cref="MissingInWindow"/>, oldest first.</summary>
    public static List<Workout> MissingWorkouts(IEnumerable<Workout> workouts, LoadMetric metric, DateOnly date, int days) =>
        workouts.Where(w => !w.IsDeleted && !w.IsPlanned && w.Date <= date && w.Date > date.AddDays(-days) && w.Load(metric) is null)
            .OrderBy(w => w.StartLocal)
            .ToList();
}
