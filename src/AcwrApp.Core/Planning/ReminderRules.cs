namespace AcwrApp.Core;

public enum ReminderKind
{
    /// <summary>On the planned day, at your reminder time.</summary>
    SameDay,
    /// <summary>The next morning, if it still isn't recorded.</summary>
    NextMorning,
}

public sealed record ReminderDue(Workout Plan, ReminderKind Kind);

/// <summary>
/// Which planned rides need a "did you do it?" reminder right now. Each plan gets at most two: one on the day at your
/// reminder time, and one the next morning if nothing was recorded. Rest days, skipped plans and days with a recorded
/// workout get none.
/// </summary>
public static class ReminderRules
{
    public static readonly TimeOnly MorningTime = new(9, 0);

    public static IReadOnlyList<ReminderDue> Due(IReadOnlyCollection<Workout> all, DateTime now, TimeOnly reminderTime)
    {
        var today = DateOnly.FromDateTime(now);
        var time = TimeOnly.FromDateTime(now);
        var doneDays = all.Where(w => !w.IsDeleted && !w.IsPlanned).Select(w => w.Date).ToHashSet();

        var due = new List<ReminderDue>();
        foreach (var p in all.Where(w => w.IsPlanned && !w.IsDeleted && !w.PlanSkipped && !w.IsRestDay))
        {
            if (doneDays.Contains(p.Date)) continue;
            if (p.Date == today && time >= reminderTime && p.PlanRemindersSent == 0)
                due.Add(new ReminderDue(p, ReminderKind.SameDay));
            else if (p.Date == today.AddDays(-1) && time >= MorningTime && p.PlanRemindersSent < 2)
                due.Add(new ReminderDue(p, ReminderKind.NextMorning));
        }
        return due;
    }

    /// <summary>Records that a reminder went out, so it isn't repeated.</summary>
    public static void MarkSent(ReminderDue r) =>
        r.Plan.PlanRemindersSent = r.Kind == ReminderKind.SameDay ? 1 : 2;
}
