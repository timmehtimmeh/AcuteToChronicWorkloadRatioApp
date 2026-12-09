namespace AcwrApp.Core;

public enum PlanStatus
{
    /// <summary>Today or later and nothing recorded yet.</summary>
    Upcoming,
    /// <summary>A real workout was recorded on the planned day.</summary>
    Done,
    /// <summary>You said you skipped it.</summary>
    Skipped,
    /// <summary>The day has passed with nothing recorded.</summary>
    Missed,
}

/// <summary>A planned day whose projected ratio goes above the green zone.</summary>
public sealed record PlanRisk(DateOnly Date, double? RpeRatio, double? TssRatio)
{
    /// <summary>"TSS ratio 1.42" / "session-RPE ratio 1.36 and TSS ratio 1.42".</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (RpeRatio is { } r) parts.Add($"session-RPE ratio {r:0.00}");
        if (TssRatio is { } t) parts.Add($"TSS ratio {t:0.00}");
        return string.Join(" and ", parts);
    }
}

public static class PlanRules
{
    public static PlanStatus Status(Workout plan, bool done, DateOnly today) =>
        done ? PlanStatus.Done
        : plan.PlanSkipped ? PlanStatus.Skipped
        : plan.Date < today ? PlanStatus.Missed
        : PlanStatus.Upcoming;

    /// <summary>
    /// Days with an upcoming planned ride whose projected ratio (all upcoming plans assumed done) goes above 1.3 on
    /// that day, for a metric with a full chronic window of history. The value holds each metric's projected ratio,
    /// or null when that metric stays green.
    /// </summary>
    public static Dictionary<DateOnly, PlanRisk> Risks(IReadOnlyCollection<Workout> all, DateOnly today, AcwrOptions options)
    {
        var pending = Pending(all, today).Where(p => !p.IsRestDay).ToList();
        var result = new Dictionary<DateOnly, PlanRisk>();
        if (pending.Count == 0) return result;

        var through = pending.Max(p => p.Date);
        var rpe = AcwrCalculator.Compute(all, LoadMetric.SessionRpe, options, through, pending).ToDictionary(d => d.Date);
        var tss = AcwrCalculator.Compute(all, LoadMetric.Tss, options, through, pending).ToDictionary(d => d.Date);
        static double? High(AcwrDay? d) => d is { HasEnoughHistory: true, Ratio: > AcwrCalculator.HighAbove } ? d.Ratio : null;

        foreach (var date in pending.Select(p => p.Date).Distinct())
        {
            var r = High(rpe.GetValueOrDefault(date));
            var t = High(tss.GetValueOrDefault(date));
            if (r is not null || t is not null) result[date] = new PlanRisk(date, r, t);
        }
        return result;
    }

    /// <summary>
    /// Planned rides that a projection should assume will happen: not removed or skipped, dated today or later,
    /// and nothing recorded on that day yet.
    /// </summary>
    public static IEnumerable<Workout> Pending(IEnumerable<Workout> all, DateOnly today)
    {
        var list = all.Where(w => !w.IsDeleted).ToList();
        var doneDays = list.Where(w => !w.IsPlanned).Select(w => w.Date).ToHashSet();
        return list.Where(w => w.IsPlanned && !w.PlanSkipped && w.Date >= today && !doneDays.Contains(w.Date));
    }
}
