namespace AcwrApp.Core;

public enum CheckVerdict
{
    /// <summary>Every ratio stays in the green zone.</summary>
    Go,
    /// <summary>Nothing goes above 1.3, but at least one ratio stays under 0.8: safe, just lighter than usual.</summary>
    GoEasy,
    /// <summary>At least one ratio would go above 1.3.</summary>
    NoGo,
    /// <summary>No history to compare against.</summary>
    NotEnoughData,
}

/// <summary>How one metric comes out for the ride being checked.</summary>
/// <param name="Load">The ride's load in this metric.</param>
/// <param name="LoadEstimated">True when the load was worked out from the other metric using your history.</param>
/// <param name="MaxLoad">The most load that day that keeps this ratio at or under 1.3.</param>
/// <param name="MinLoad">The least load that day that gets this ratio to 0.8, or null if even a big ride wouldn't.</param>
public sealed record MetricCheck(
    LoadMetric Metric,
    bool Evaluated,
    double Load,
    bool LoadEstimated,
    double? Ratio,
    double MaxLoad,
    double? MinLoad);

/// <param name="LimitTss">The most TSS that day that keeps both ratios at or under 1.3, counting the session-RPE load a
/// ride that size usually brings (when you entered a TSS).</param>
/// <param name="LimitMinutes">The longest ride at your RPE that keeps both ratios at or under 1.3 (when you entered
/// an RPE and a duration).</param>
/// <param name="RpePerTss">Session-RPE load per TSS point in your recent rides: how one is estimated from the other.</param>
public sealed record RideCheckResult(
    CheckVerdict Verdict,
    IReadOnlyList<MetricCheck> Metrics,
    RideOption? Alternative,
    double? AlternativeRpeRatio,
    double? AlternativeTssRatio,
    string Summary,
    double? LimitTss = null,
    double? LimitMinutes = null,
    int? Rpe = null,
    double? RpePerTss = null);

/// <summary>
/// What a day allows before you enter a ride: the most load that keeps both ratios at or under 1.3, and the least
/// that gets them to 0.8 (null when no ride that day would). Each limit counts both ratios: a TSS comes with the
/// session-RPE load a ride that size usually brings for you, and the other way round.
/// </summary>
/// <param name="TssMax">Most TSS that day (null without TSS history and no way to convert).</param>
/// <param name="TssMin">Least TSS to get out of the easy zone (0 = even a rest day keeps you green).</param>
/// <param name="SrpeMax">Most session-RPE load (RPE × minutes) that day.</param>
/// <param name="SrpeMin">Least session-RPE load to get out of the easy zone.</param>
public sealed record DayAllowance(
    DateOnly Date,
    double? TssMax,
    double? TssMin,
    double? SrpeMax,
    double? SrpeMin,
    double? RpePerTss,
    double? TssRatioIfRest,
    double? SrpeRatioIfRest)
{
    public bool HasAny => TssMax is not null || SrpeMax is not null;

    /// <summary>Nothing more that day keeps every ratio at or under 1.3.</summary>
    public bool RestOnly => (TssMax ?? 1) <= 0.5 || (SrpeMax ?? 1) <= 0.5;

    /// <summary>A rest day (nothing more) keeps every ratio in the green.</summary>
    public bool RestIsGreen => (TssRatioIfRest is not null || SrpeRatioIfRest is not null)
                               && !(TssRatioIfRest < AcwrCalculator.LowBelow) && !(SrpeRatioIfRest < AcwrCalculator.LowBelow)
                               && !(TssRatioIfRest > AcwrCalculator.HighAbove) && !(SrpeRatioIfRest > AcwrCalculator.HighAbove);

    /// <summary>No amount that day lands both ratios in the green (the least for 0.8 is over the most for 1.3).</summary>
    public bool GreenOutOfReach => TssMin is { } a && TssMax is { } b ? a > b : SrpeMin is { } c && SrpeMax is { } d && c > d;
}

/// <summary>Go / no-go for a ride you're thinking of doing on a given day.</summary>
public static class RideCheck
{
    /// <summary>How much load <paramref name="date"/> has room for, before any ride is entered.</summary>
    public static DayAllowance Allowance(IReadOnlyCollection<Workout> all, DateOnly today, DateOnly date, AcwrOptions options)
    {
        var opt = options.Validated();
        if (date < today) date = today;
        var baseline = Baseline.Build(all, today, date.AddDays(-1), opt);
        var recorded = all.Where(w => !w.IsDeleted && !w.IsPlanned && w.Date == date).ToList();
        var srpe = Evaluate(baseline, LoadMetric.SessionRpe, date, recorded, null, false);
        var tss = Evaluate(baseline, LoadMetric.Tss, date, recorded, null, false);
        bool hasS = baseline.HasRpe, hasT = baseline.HasTss;
        var k = baseline.RpePerTss is > 0 ? baseline.RpePerTss : null;

        double? RatioIfRest(LoadMetric m, bool has) => has
            ? baseline.For(m).RatioIf(date, recorded.Sum(w => w.Load(m) ?? 0))
            : null;

        double? Max(MetricCheck own, bool hasOwn, MetricCheck other, bool hasOther, Func<double, double> toOwn)
        {
            var caps = new List<double>();
            if (hasOwn) caps.Add(own.MaxLoad);
            if (hasOther && k is not null) caps.Add(toOwn(other.MaxLoad));
            return caps.Count > 0 ? caps.Min() : null;
        }
        double? Min(MetricCheck own, bool hasOwn, MetricCheck other, bool hasOther, Func<double, double> toOwn)
        {
            var needs = new List<double?>();
            if (hasOwn) needs.Add(own.MinLoad);
            if (hasOther && k is not null) needs.Add(other.MinLoad is { } m ? toOwn(m) : null);
            if (needs.Count == 0 || needs.Any(n => n is null)) return null;
            return needs.Max();
        }

        bool tssUsable = hasT || hasS && k is not null, srpeUsable = hasS || hasT && k is not null;
        return new DayAllowance(date,
            tssUsable ? Max(tss, hasT, srpe, hasS, x => x / k!.Value) : null,
            tssUsable ? Min(tss, hasT, srpe, hasS, x => x / k!.Value) : null,
            srpeUsable ? Max(srpe, hasS, tss, hasT, x => x * k!.Value) : null,
            srpeUsable ? Min(srpe, hasS, tss, hasT, x => x * k!.Value) : null,
            k, RatioIfRest(LoadMetric.Tss, hasT), RatioIfRest(LoadMetric.SessionRpe, hasS));
    }

    private const double MaxSearchLoad = 5000;

    /// <param name="tss">Expected TSS, if you have one.</param>
    /// <param name="rpe">Expected RPE (1–10); needs <paramref name="minutes"/>.</param>
    public static RideCheckResult Check(
        IReadOnlyCollection<Workout> all, DateOnly today, DateOnly date,
        double? tss, int? rpe, double? minutes, AcwrOptions options)
    {
        var opt = options.Validated();
        if (date < today) date = today;
        var baseline = Baseline.Build(all, today, date.AddDays(-1), opt);

        // Already recorded on the day (e.g. a morning ride when checking an evening one) stays; a planned ride on
        // the day is replaced by the one being checked.
        var recorded = all.Where(w => !w.IsDeleted && !w.IsPlanned && w.Date == date).ToList();

        bool userTss = tss is not null;
        bool userRpe = rpe is not null && minutes is > 0;
        double? srpe = rpe is { } r && minutes is { } m && m > 0 ? r * m : null;
        bool srpeEstimated = false, tssEstimated = false;
        if (srpe is null && tss is { } t && baseline.RpePerTss is { } k1) { srpe = t * k1; srpeEstimated = true; }
        if (tss is null && srpe is { } s && !srpeEstimated && baseline.RpePerTss is { } k2) { tss = s / k2; tssEstimated = true; }

        var metrics = new List<MetricCheck>
        {
            Evaluate(baseline, LoadMetric.SessionRpe, date, recorded, srpe, srpeEstimated),
            Evaluate(baseline, LoadMetric.Tss, date, recorded, tss, tssEstimated),
        };
        var used = metrics.Where(x => x.Evaluated).ToList();

        if (used.Count == 0)
        {
            string why = tss is null && srpe is null
                ? "Enter an expected TSS, or an RPE and a duration."
                : "There's no history yet for the numbers you entered, so there's nothing to compare against.";
            return new RideCheckResult(CheckVerdict.NotEnoughData, metrics, null, null, null, why);
        }

        var verdict = used.Any(x => x.Ratio > AcwrCalculator.HighAbove) ? CheckVerdict.NoGo
            : used.Any(x => x.Ratio < AcwrCalculator.LowBelow) ? CheckVerdict.GoEasy
            : CheckVerdict.Go;

        RideOption? alt = null;
        double? altRpe = null, altTss = null;
        if (verdict == CheckVerdict.NoGo)
        {
            alt = FindAlternative(baseline, date, recorded, used, out altRpe, out altTss);
        }

        // One limit, in the terms you entered, that respects both ratios. Each metric's own maximum isn't enough on
        // its own: a ride's session-RPE load comes with it, so a TSS under the TSS limit can still be too much for
        // the session-RPE ratio.
        var k = baseline.RpePerTss is > 0 ? baseline.RpePerTss : null;
        var srpeCheck = metrics[0];
        var tssCheck = metrics[1];
        double? limitTss = null, limitMinutes = null;
        if (userTss)
        {
            var caps = new List<double>();
            if (tssCheck.Evaluated) caps.Add(tssCheck.MaxLoad);
            if (!userRpe && srpeCheck.Evaluated && k is { } perTss) caps.Add(srpeCheck.MaxLoad / perTss);
            if (caps.Count > 0) limitTss = caps.Min();
        }
        if (userRpe && rpe is { } rpeValue)
        {
            var caps = new List<double>();
            if (srpeCheck.Evaluated) caps.Add(srpeCheck.MaxLoad);
            if (!userTss && tssCheck.Evaluated && k is { } perTss2) caps.Add(tssCheck.MaxLoad * perTss2);
            if (caps.Count > 0) limitMinutes = caps.Min() / rpeValue;
        }

        var result = new RideCheckResult(verdict, metrics, alt, altRpe, altTss, "", limitTss, limitMinutes, userRpe ? rpe : null, k);
        return result with { Summary = Summarize(result, used, tss) };
    }

    private static MetricCheck Evaluate(Baseline b, LoadMetric metric, DateOnly date, List<Workout> recorded, double? load, bool estimated)
    {
        var proj = b.For(metric);
        double already = recorded.Sum(w => w.Load(metric) ?? 0);
        double RatioAt(double extra) => proj.RatioIf(date, already + extra) ?? 0;

        double max = RatioAt(0) > AcwrCalculator.HighAbove ? 0 : Bisect(x => RatioAt(x) <= AcwrCalculator.HighAbove);
        double? min = RatioAt(0) >= AcwrCalculator.LowBelow ? 0
            : RatioAt(MaxSearchLoad) < AcwrCalculator.LowBelow ? null
            : Bisect(x => RatioAt(x) < AcwrCalculator.LowBelow);

        if (load is not { } l || !b.Has(metric))
            return new MetricCheck(metric, false, load ?? 0, estimated, null, max, min);
        return new MetricCheck(metric, true, l, estimated, RatioAt(l), max, min);
    }

    /// <summary>The largest x in [0, MaxSearchLoad] for which <paramref name="ok"/> holds (ok is true at 0, false past the answer).</summary>
    private static double Bisect(Func<double, bool> ok)
    {
        double lo = 0, hi = MaxSearchLoad;
        if (ok(hi)) return hi;
        for (int i = 0; i < 50; i++)
        {
            double mid = (lo + hi) / 2;
            if (ok(mid)) lo = mid; else hi = mid;
        }
        return lo;
    }

    /// <summary>
    /// The biggest ride from the catalog that keeps every checked ratio in the green zone (or at least under 1.3),
    /// or a rest day if no ride does.
    /// </summary>
    private static RideOption FindAlternative(Baseline b, DateOnly date, List<Workout> recorded, List<MetricCheck> used,
        out double? rpeRatio, out double? tssRatio)
    {
        (double? Rpe, double? Tss) Ratios(RideOption o)
        {
            double? Of(LoadMetric m) => used.Any(u => u.Metric == m)
                ? b.For(m).RatioIf(date, recorded.Sum(w => w.Load(m) ?? 0) + o.Load(m))
                : null;
            return (Of(LoadMetric.SessionRpe), Of(LoadMetric.Tss));
        }

        bool NotHigh((double? Rpe, double? Tss) r) => !(r.Rpe > AcwrCalculator.HighAbove) && !(r.Tss > AcwrCalculator.HighAbove);
        bool Green((double? Rpe, double? Tss) r) => NotHigh(r) && !(r.Rpe < AcwrCalculator.LowBelow) && !(r.Tss < AcwrCalculator.LowBelow);

        // Use as much of the allowed load as possible: the smaller the leftover headroom, the better.
        double Headroom(RideOption o) => used.Sum(u => u.MaxLoad <= 0 ? 0 : (u.MaxLoad - o.Load(u.Metric)) / u.MaxLoad);

        var candidates = RideCatalog.Rides.Select(o => (Option: o, Ratios: Ratios(o))).ToList();
        var pick = candidates.Where(c => Green(c.Ratios)).OrderBy(c => Headroom(c.Option)).FirstOrDefault();
        if (pick.Option is null) pick = candidates.Where(c => NotHigh(c.Ratios)).OrderBy(c => Headroom(c.Option)).FirstOrDefault();
        if (pick.Option is null) pick = (RideCatalog.Rest, Ratios(RideCatalog.Rest));

        rpeRatio = pick.Ratios.Rpe;
        tssRatio = pick.Ratios.Tss;
        return pick.Option;
    }

    private static string Summarize(RideCheckResult r, List<MetricCheck> used, double? enteredTss)
    {
        string Name(LoadMetric m) => m == LoadMetric.Tss ? "TSS" : "session-RPE";
        var alt = r.Alternative;

        switch (r.Verdict)
        {
            case CheckVerdict.Go:
                return "Go: this ride keeps your ratio in the green zone.";
            case CheckVerdict.GoEasy:
                var low = used.Where(c => c.Ratio < AcwrCalculator.LowBelow).Select(c => Name(c.Metric));
                var min = used.Where(c => c.MinLoad is > 0).Select(c => c.Metric == LoadMetric.Tss ? $"{c.MinLoad:0} TSS" : $"{c.MinLoad:0} session-RPE load");
                return $"Go: safe, but your {string.Join(" and ", low)} ratio{(low.Count() > 1 ? "s stay" : " stays")} under 0.8 (lighter than you're used to)." +
                       (min.Any() ? $" About {string.Join(" / ", min)} would bring it into the green." : "");
            default:
                // Why: each ratio that goes over, and where an estimate is behind it, say so.
                var reasons = used.Where(c => c.Ratio > AcwrCalculator.HighAbove).Select(c =>
                    c.Metric == LoadMetric.SessionRpe && c.LoadEstimated && enteredTss is { } t
                        ? $"a {t:0} TSS ride usually comes with about {c.Load:0} session-RPE load for you, which takes your session-RPE ratio to {c.Ratio:0.00}"
                        : c.Metric == LoadMetric.Tss && c.LoadEstimated
                            ? $"a ride like that usually comes with about {c.Load:0} TSS for you, which takes your TSS ratio to {c.Ratio:0.00}"
                            : $"it takes your {Name(c.Metric)} ratio to {c.Ratio:0.00}");
                var text = $"No go: {string.Join("; and ", reasons)} (above 1.3).";

                // The most you can do that day, in the terms you entered, keeping both ratios in check.
                var limits = new List<string>();
                if (r.LimitTss is { } lt) limits.Add($"{Math.Floor(lt):0} TSS");
                if (r.LimitMinutes is { } lm && r.Rpe is { } rpe) limits.Add($"{FormatMinutes(lm)} at RPE {rpe}");
                if (limits.Count > 0 && (r.LimitTss ?? 1) >= 1 && (r.LimitMinutes ?? 1) >= 1)
                    text += $" The most that keeps both ratios at or under 1.3 that day is about {string.Join(" and ", limits)}.";

                if (alt is { IsRest: true }) text += " Even an easy spin would be too much; take a rest day.";
                else if (alt is not null) text += $" Try {alt.Label} instead ({alt.Targets}).";
                return text;
        }
    }

    private static string FormatMinutes(double minutes)
    {
        int m = (int)Math.Floor(minutes);
        return m >= 60 ? $"{m / 60}:{m % 60:00}" : $"{m} min";
    }
}
