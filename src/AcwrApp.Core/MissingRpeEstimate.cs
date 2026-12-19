namespace AcwrApp.Core;

/// <summary>
/// Optionally gives workouts that have a TSS but no RPE an estimated session-RPE load: their TSS × your own typical
/// session-RPE load per TSS point (the median over workouts that have both). Without it, a workout with no RPE counts
/// as zero session-RPE load, which pulls the chronic load down and can push the session-RPE ratio up when you start
/// entering RPE again. Your own RPE, your watch's, Strava's and the short-workout rule always come first, and the
/// estimate isn't saved: it's worked out again whenever the numbers change.
/// </summary>
public static class MissingRpeEstimate
{
    /// <summary>Your typical session-RPE load per TSS point: the median over done workouts that have an RPE (not an
    /// estimate) and a TSS. Null with fewer than 3 of them.</summary>
    public static double? RpePerTss(IEnumerable<Workout> workouts)
    {
        var ratios = workouts
            .Where(w => !w.IsDeleted && !w.IsPlanned && w.EffectiveRpe is not null && w.SessionRpeLoad is > 0 && w.EffectiveTss is > 0)
            .Select(w => w.SessionRpeLoad!.Value / w.EffectiveTss!.Value)
            .OrderBy(x => x)
            .ToList();
        return ratios.Count >= 3 ? ratios[ratios.Count / 2] : null;
    }

    /// <summary>Would this workout get an estimate (done, no RPE from anywhere, a TSS to go on)?</summary>
    public static bool Covers(Workout w) =>
        !w.IsDeleted && !w.IsPlanned && !w.IsRestDay && w.DurationSeconds > 0 && w.EffectiveRpe is null && w.EffectiveTss is > 0;

    /// <summary>Sets <see cref="Workout.EstimatedSessionRpe"/> on every workout it covers when <paramref name="on"/>,
    /// and clears it everywhere else. Returns how many got one.</summary>
    public static int Apply(IReadOnlyCollection<Workout> workouts, bool on)
    {
        foreach (var w in workouts) w.EstimatedSessionRpe = null;
        if (!on || RpePerTss(workouts) is not { } k) return 0;
        int n = 0;
        foreach (var w in workouts)
        {
            if (!Covers(w)) continue;
            w.EstimatedSessionRpe = w.EffectiveTss!.Value * k;
            n++;
        }
        return n;
    }

    /// <summary>Workouts that have a TSS but no RPE (whether or not the estimate is on).</summary>
    public static int CountCovered(IEnumerable<Workout> workouts) => workouts.Count(Covers);
}
