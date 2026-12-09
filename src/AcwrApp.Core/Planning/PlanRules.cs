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

public static class PlanRules
{
    public static PlanStatus Status(Workout plan, bool done, DateOnly today) =>
        done ? PlanStatus.Done
        : plan.PlanSkipped ? PlanStatus.Skipped
        : plan.Date < today ? PlanStatus.Missed
        : PlanStatus.Upcoming;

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
