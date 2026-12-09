namespace AcwrApp.Core;

/// <summary>
/// A ride the planner can suggest. TSS comes from duration and intensity factor (hours × IF² × 100), so it doesn't
/// depend on your FTP; session RPE is RPE × minutes.
/// </summary>
public sealed record RideOption(string Name, string TypeKey, int Minutes, double IntensityFactor, int Rpe, string Description)
{
    public double Tss => Minutes / 60.0 * IntensityFactor * IntensityFactor * 100;
    public double SessionRpe => Rpe * Minutes;
    public bool IsRest => Minutes == 0;
    public bool IsHard => Rpe >= 7;
    public double Load(LoadMetric metric) => metric == LoadMetric.Tss ? Tss : SessionRpe;

    /// <summary>"Endurance, 1:30".</summary>
    public string Label => IsRest ? "Rest day" : $"{Name}, {Minutes / 60}:{Minutes % 60:00}";

    /// <summary>"≈69 TSS · RPE 3".</summary>
    public string Targets => IsRest ? "No riding" : $"≈{Tss:0} TSS · RPE {Rpe}";

    /// <summary>A planned workout for the calendar.</summary>
    public Workout ToPlannedWorkout(DateOnly date) => new()
    {
        Source = WorkoutSource.Planned,
        StartLocal = date.ToDateTime(new TimeOnly(8, 0)),
        Name = IsRest ? "Rest day" : Name,
        TypeKey = IsRest ? "rest" : TypeKey,
        DurationSeconds = Minutes * 60,
        Rpe = IsRest ? null : Rpe,
        TssOverride = IsRest ? 0 : Math.Round(Tss),
        Notes = Description,
    };
}

/// <summary>The kinds of ride the planner picks from, each in a few lengths.</summary>
public static class RideCatalog
{
    public static readonly RideOption Rest = new("Rest day", "rest", 0, 0, 0, "Day off the bike.");

    private sealed record Template(string Name, string TypeKey, double IF, int Rpe, int[] Minutes, string Description);

    private static readonly Template[] Templates =
    {
        new("Recovery spin", "road_biking", 0.55, 2, new[] { 30, 45, 60 }, "Very easy, conversational, high cadence."),
        new("Endurance", "road_biking", 0.68, 3, new[] { 60, 90, 120, 150 }, "Steady zone 2; you could talk in full sentences."),
        new("Long endurance", "road_biking", 0.70, 4, new[] { 180, 210, 240 }, "Long steady ride; eat and drink on the bike."),
        new("Tempo", "road_biking", 0.80, 5, new[] { 60, 75, 90, 120 }, "Sustained zone 3, comfortably hard."),
        new("Threshold intervals", "road_biking", 0.88, 7, new[] { 60, 75, 90 }, "E.g. 3 × 12 min at FTP with 5 min easy between."),
        new("VO2 max intervals", "road_biking", 0.86, 8, new[] { 60, 75 }, "E.g. 5 × 4 min hard with 4 min easy between."),
        new("Track session", "track_cycling", 0.82, 8, new[] { 60, 90, 120 }, "Sprints and efforts at the velodrome with full recoveries."),
        new("Hard group ride", "road_biking", 0.85, 7, new[] { 90, 120, 150 }, "Fast group ride or race simulation."),
    };

    /// <summary>Every option, rest day first.</summary>
    public static IReadOnlyList<RideOption> All { get; } = new[] { Rest }
        .Concat(Templates.SelectMany(t => t.Minutes.Select(m => new RideOption(t.Name, t.TypeKey, m, t.IF, t.Rpe, t.Description))))
        .ToList();

    public static IEnumerable<RideOption> Rides => All.Where(o => !o.IsRest);
}
