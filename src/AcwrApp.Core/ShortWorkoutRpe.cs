namespace AcwrApp.Core;

/// <summary>
/// Optionally counts short workouts (a warm-up, a few minutes on the rollers, a ride cut short) as RPE 1, so they don't
/// ask for an effort and still add their small load to the ratio. Your own RPE, your watch's and Strava's always win.
/// </summary>
public static class ShortWorkoutRpe
{
    public const int Rpe = 1;
    public const int DefaultMinutes = 10;
    public const int MinMinutes = 1, MaxMinutes = 60;

    /// <summary>Does the rule cover this workout (shorter than <paramref name="underMinutes"/>, done, not a rest day)?</summary>
    public static bool Covers(Workout w, int underMinutes) =>
        !w.IsPlanned && !w.IsRestDay && w.DurationSeconds > 0 && w.DurationSeconds < underMinutes * 60.0;

    /// <summary>Gives every workout the rule covers its RPE of 1 (<paramref name="underMinutes"/> null: the rule is off).</summary>
    public static void Apply(IEnumerable<Workout> workouts, int? underMinutes)
    {
        foreach (var w in workouts)
            w.AutoRpe = underMinutes is { } m && Covers(w, m) ? Rpe : null;
    }

    /// <summary>How many workouts (not removed) are short enough and have no RPE of their own, the watch's or Strava's.</summary>
    public static int CountWithoutRpe(IEnumerable<Workout> workouts, int underMinutes) =>
        workouts.Count(w => !w.IsDeleted && Covers(w, underMinutes) && w.Rpe is null && w.GarminRpe is null && w.StravaRpe is null);
}
