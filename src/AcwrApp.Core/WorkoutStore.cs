using System.Text.Json;
using System.Text.Json.Serialization;

namespace AcwrApp.Core;

/// <summary>What happened when imported workouts were merged into the store.</summary>
/// <param name="Restored">Workouts you'd removed that came back because you imported them again yourself.</param>
public sealed record MergeResult(int Added, int Updated, int SkippedDeleted, int Restored = 0)
{
    public int Total => Added + Updated + SkippedDeleted + Restored;
}

/// <summary>
/// All your workouts, kept in one JSON file. Imports are merged: a workout that's already here (same Garmin
/// activity ID, or the same start time and a similar duration) is updated instead of duplicated, and your RPE,
/// TSS override and notes are never touched by an import.
/// </summary>
public sealed class WorkoutStore
{
    /// <summary>Two records are the same workout if they start within this much of each other.</summary>
    public static readonly TimeSpan SameStartTolerance = TimeSpan.FromMinutes(2);

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly List<Workout> _workouts = new();

    public WorkoutStore(string filePath) => FilePath = filePath;

    public string FilePath { get; }

    /// <summary>Every workout, including ones you removed (check <see cref="Workout.IsDeleted"/>).</summary>
    public IReadOnlyList<Workout> All => _workouts;

    /// <summary>Workouts you've done (not planned) and haven't removed.</summary>
    public IEnumerable<Workout> Live => _workouts.Where(w => !w.IsDeleted && !w.IsPlanned);

    /// <summary>Planned rides you haven't removed, done or not.</summary>
    public IEnumerable<Workout> Planned => _workouts.Where(w => !w.IsDeleted && w.IsPlanned);

    /// <summary>Workouts done on a day.</summary>
    public IEnumerable<Workout> On(DateOnly date) =>
        Live.Where(w => w.Date == date).OrderBy(w => w.StartLocal);

    /// <summary>Planned rides on a day.</summary>
    public IEnumerable<Workout> PlannedOn(DateOnly date) =>
        Planned.Where(w => w.Date == date).OrderBy(w => w.StartLocal);

    /// <summary>A planned ride counts as done once any real workout is recorded on its day.</summary>
    public bool IsDone(Workout plan) => Live.Any(w => w.Date == plan.Date);

    public PlanStatus StatusOf(Workout plan, DateOnly today) => PlanRules.Status(plan, IsDone(plan), today);

    public void Load()
    {
        _workouts.Clear();
        if (!File.Exists(FilePath)) return;
        var json = File.ReadAllText(FilePath);
        if (string.IsNullOrWhiteSpace(json)) return;
        var file = JsonSerializer.Deserialize<StoreFile>(json, JsonOptions);
        if (file?.Workouts != null) _workouts.AddRange(file.Workouts);
    }

    public void Save()
    {
        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(new StoreFile { Workouts = _workouts.OrderBy(w => w.StartLocal).ToList() }, JsonOptions);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, FilePath, overwrite: true); // never leave a half-written file
    }

    public void Add(Workout w) => _workouts.Add(w);

    /// <summary>Deletes a workout outright (used for planned rides, which have nothing to re-sync).</summary>
    public bool Remove(Workout w) => _workouts.Remove(w);

    /// <summary>Replaces every workout (used by undo/redo).</summary>
    public void ReplaceAll(IEnumerable<Workout> workouts)
    {
        _workouts.Clear();
        _workouts.AddRange(workouts);
    }

    public Workout? Find(string id) => _workouts.FirstOrDefault(w => w.Id == id);

    /// <summary>
    /// Deletes planned rides from <paramref name="today"/> on that haven't happened yet (nothing recorded that day).
    /// Past plans stay as history. Returns how many were removed.
    /// </summary>
    public int ClearUpcomingPlans(DateOnly today)
    {
        var doomed = UpcomingPlans(today).ToHashSet();
        return _workouts.RemoveAll(doomed.Contains);
    }

    /// <summary>Planned rides from <paramref name="today"/> on with nothing recorded on their day yet.</summary>
    public IEnumerable<Workout> UpcomingPlans(DateOnly today)
    {
        var doneDays = Live.Select(w => w.Date).ToHashSet();
        return Planned.Where(p => p.Date >= today && !doneDays.Contains(p.Date));
    }

    /// <summary>
    /// Adds new workouts and refreshes the measured fields of ones already here. With <paramref name="fillGapsOnly"/>
    /// (files that turned up in an auto-import folder), ones already here only get what they're missing. Workouts you
    /// removed stay removed (so a sync doesn't bring them back), unless <paramref name="bringBackRemoved"/>: files you
    /// picked yourself, which you mean to have here.
    /// </summary>
    public MergeResult Merge(IEnumerable<Workout> incoming, bool fillGapsOnly = false, bool bringBackRemoved = false)
    {
        int added = 0, updated = 0, skipped = 0, restored = 0;
        foreach (var w in incoming)
        {
            if (w.IsPlanned) continue;
            var match = FindMatch(w);
            if (match == null)
            {
                _workouts.Add(w);
                added++;
            }
            else if (match.IsDeleted && bringBackRemoved)
            {
                match.IsDeleted = false;
                if (match.HasTrack) w.PendingTrack = null; // the track from before is still saved
                match.UpdateMeasuredFieldsFrom(w);
                restored++;
            }
            else if (match.IsDeleted)
            {
                skipped++;
            }
            else
            {
                // A Strava export of something that's already here from Garmin or a file only fills the gaps.
                if ((fillGapsOnly || w.Source == WorkoutSource.Strava) && match.HasTrack) w.PendingTrack = null; // nothing new to save
                if (fillGapsOnly || (w.Source == WorkoutSource.Strava && match.Source != WorkoutSource.Strava)) match.FillGapsFrom(w);
                else match.UpdateMeasuredFieldsFrom(w);
                updated++;
            }
        }
        return new MergeResult(added, updated, skipped, restored);
    }

    /// <summary>
    /// Adds a backup from another computer to what's here. Workouts not here yet are added as they are (planned and
    /// removed ones too). For ones that are, what you entered on the other computer fills in what's missing here
    /// (RPE, TSS override, notes) and nothing here is overwritten. Returns the counts and, for each backup workout
    /// that matched one here, the id it matched (so its GPS track can be stored under that id).
    /// </summary>
    public (int Added, int Filled, Dictionary<string, string> MatchedIds) MergeBackup(IEnumerable<Workout> backup)
    {
        int added = 0, filled = 0;
        var matched = new Dictionary<string, string>();
        foreach (var b in backup)
        {
            var match = Find(b.Id)
                ?? (b.IsPlanned
                    ? _workouts.FirstOrDefault(x => x.IsPlanned && x.Date == b.Date && x.Name == b.Name)
                    : FindMatch(b));
            if (match == null)
            {
                _workouts.Add(b);
                added++;
                continue;
            }
            matched[b.Id] = match.Id;
            bool any = false;
            if (match.Rpe is null && b.Rpe is not null) { match.Rpe = b.Rpe; any = true; }
            if (match.TssOverride is null && b.TssOverride is not null) { match.TssOverride = b.TssOverride; any = true; }
            if (match.Notes.Length == 0 && b.Notes.Length > 0) { match.Notes = b.Notes; any = true; }
            if (match.PowerCurve is null && b.PowerCurve is not null)
            {
                match.PowerCurve = b.PowerCurve;
                match.PowerDataFetched = true;
            }
            if (any) filled++;
        }
        return (added, filled, matched);
    }

    /// <summary>The workout here that <paramref name="w"/> would be merged into, if any (removed ones included).</summary>
    public Workout? WouldMatch(Workout w) => FindMatch(w);

    private Workout? FindMatch(Workout w)
    {
        if (w.StravaActivityId is { } sid)
        {
            var bySid = _workouts.FirstOrDefault(x => x.StravaActivityId == sid);
            if (bySid != null) return bySid;
        }
        if (w.GarminActivityId is { } id)
        {
            var byId = _workouts.FirstOrDefault(x => x.GarminActivityId == id);
            if (byId != null) return byId;
        }

        // A FIT or CSV export of an activity that's also synced from Garmin (or imported twice).
        return _workouts
            .Where(x => x.Source is not (WorkoutSource.Manual or WorkoutSource.Planned))
            .Where(x => x.GarminActivityId is null || w.GarminActivityId is null)
            .Where(x => x.StravaActivityId is null || w.StravaActivityId is null)
            .Where(x => (x.StartLocal - w.StartLocal).Duration() <= SameStartTolerance)
            .Where(x => SimilarDuration(x.DurationSeconds, w.DurationSeconds))
            .OrderBy(x => (x.StartLocal - w.StartLocal).Duration())
            .FirstOrDefault();
    }

    private static bool SimilarDuration(double a, double b)
    {
        if (a <= 0 || b <= 0) return true;
        return Math.Abs(a - b) <= Math.Max(120, 0.1 * Math.Max(a, b));
    }

    private sealed class StoreFile
    {
        public int Version { get; set; } = 1;
        public List<Workout> Workouts { get; set; } = new();
    }
}
