namespace AcwrApp.Core;

/// <summary>
/// The loads up to (and including) a given day, ready to be stepped forward: your recorded workouts plus any planned
/// rides from today onwards that haven't happened yet (a projection assumes you'll do them).
/// </summary>
public sealed class Baseline
{
    private readonly IReadOnlyList<Workout> _assumed;

    private Baseline(LoadProjector rpe, LoadProjector tss, IReadOnlyList<Workout> assumed, double? rpePerTss)
    {
        Rpe = rpe;
        Tss = tss;
        _assumed = assumed;
        RpePerTss = rpePerTss;
    }

    public LoadProjector Rpe { get; }
    public LoadProjector Tss { get; }

    /// <summary>True when there's chronic load to compare against for that metric.</summary>
    public bool HasRpe => Rpe.Chronic > 1e-9;
    public bool HasTss => Tss.Chronic > 1e-9;

    /// <summary>
    /// Your typical session-RPE load per TSS point (median over workouts that have both), used to fill in whichever
    /// one a go/no-go check leaves out. Null with fewer than 3 such workouts.
    /// </summary>
    public double? RpePerTss { get; }

    public LoadProjector For(LoadMetric m) => m == LoadMetric.Tss ? Tss : Rpe;
    public bool Has(LoadMetric m) => m == LoadMetric.Tss ? HasTss : HasRpe;

    /// <summary>Load already fixed on a day: recorded workouts plus planned rides that are still to come.</summary>
    public double FixedLoad(DateOnly date, LoadMetric metric) =>
        _assumed.Where(w => w.Date == date).Sum(w => w.Load(metric) ?? 0);

    public IEnumerable<Workout> FixedOn(DateOnly date) => _assumed.Where(w => w.Date == date);

    /// <summary>Loads through <paramref name="through"/> inclusive.</summary>
    public static Baseline Build(IReadOnlyCollection<Workout> all, DateOnly today, DateOnly through, AcwrOptions options)
    {
        var opt = options.Validated();
        var actual = all.Where(w => !w.IsDeleted && !w.IsPlanned).ToList();
        var assumed = actual.Concat(PlanRules.Pending(all, today)).ToList();

        var history = assumed.Where(w => w.Date <= through).ToList();
        var rpe = Project(history, LoadMetric.SessionRpe, opt, through);
        var tss = Project(history, LoadMetric.Tss, opt, through);

        var ratios = actual
            .Where(w => w.SessionRpeLoad is > 0 && w.EffectiveTss is > 0)
            .Select(w => w.SessionRpeLoad!.Value / w.EffectiveTss!.Value)
            .OrderBy(x => x)
            .ToList();
        double? k = ratios.Count >= 3 ? ratios[ratios.Count / 2] : null;

        return new Baseline(rpe, tss, assumed, k);
    }

    private static LoadProjector Project(List<Workout> history, LoadMetric metric, AcwrOptions opt, DateOnly through)
    {
        if (history.Count == 0) return LoadProjector.Start(opt, 0);
        var first = history.Min(w => w.Date);
        int n = Math.Max(0, through.DayNumber - first.DayNumber + 1);
        var (loads, _) = AcwrCalculator.DailyLoads(history, metric, first, n);
        var p = LoadProjector.Start(opt, LoadProjector.SeedFor(loads, opt));
        for (int i = 0; i < n; i++) p.Step(first.AddDays(i), loads[i]);
        return p;
    }
}
