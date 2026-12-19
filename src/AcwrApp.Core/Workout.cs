using System.Text.Json.Serialization;

namespace AcwrApp.Core;

/// <summary>Where a workout came from.</summary>
public enum WorkoutSource
{
    Manual,
    Garmin,
    FitFile,
    Csv,

    /// <summary>A ride you've planned but not done yet. Never counts towards the ratio.</summary>
    Planned,

    /// <summary>From Strava's "Download your data" archive.</summary>
    Strava,

    /// <summary>From a GPX or TCX file.</summary>
    GpsFile,
}

/// <summary>
/// One training session. Fields that come from Garmin or a file are kept apart from what you type in
/// (<see cref="Rpe"/>, <see cref="TssOverride"/>, <see cref="Notes"/>), so a re-sync never overwrites your entries.
/// </summary>
public sealed class Workout
{
    /// <summary>Our own ID, stable across syncs.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public WorkoutSource Source { get; set; }

    /// <summary>Garmin Connect's activity ID, when known. Used to match re-syncs and file imports.</summary>
    public long? GarminActivityId { get; set; }

    /// <summary>
    /// Seconds spent at each heart rate (1-bpm bands), from the workout's file: for TSS from time in heart-rate zones.
    /// Null when it hasn't been read (or the workout has no heart rate).
    /// </summary>
    public Dictionary<int, double>? HrHistogram { get; set; }

    /// <summary>The file has been looked at for heart rate (so it isn't downloaded again just for that).</summary>
    public bool HrDataFetched { get; set; }

    /// <summary>Strava's activity ID, when it came from (or was matched by) a Strava export. Used to match re-imports.</summary>
    public long? StravaActivityId { get; set; }

    /// <summary>Start time on the wall clock where the workout happened (no time zone).</summary>
    public DateTime StartLocal { get; set; }

    public string Name { get; set; } = "";

    /// <summary>Garmin activity type key, e.g. "track_cycling", "road_biking", "running", "strength_training".</summary>
    public string TypeKey { get; set; } = "";

    /// <summary>Session duration in seconds (Garmin's timer time). Used for session RPE.</summary>
    public double DurationSeconds { get; set; }

    public double? DistanceMeters { get; set; }
    public double? AverageHr { get; set; }
    public double? AveragePower { get; set; }
    public double? NormalizedPower { get; set; }
    public double? IntensityFactor { get; set; }

    /// <summary>Training Stress Score from Garmin or the file. Garmin only computes it with a power meter and an FTP set.</summary>
    public double? Tss { get; set; }

    /// <summary>Garmin's own EPOC-based "training load" for the activity. Shown for reference only.</summary>
    public double? GarminTrainingLoad { get; set; }

    /// <summary>
    /// Mean-maximal power: seconds → best average watts held that long in this ride (see <see cref="PowerCurve"/>).
    /// Null until worked out from the ride's second-by-second power.
    /// </summary>
    public Dictionary<int, double>? PowerCurve { get; set; }

    /// <summary>The ride's detailed file was already fetched from Garmin (so a ride without power isn't fetched again).</summary>
    public bool PowerDataFetched { get; set; }

    /// <summary>Recorded with GPS (Garmin reports a start position, or the file has positions).</summary>
    public bool HasGps { get; set; }

    /// <summary>The GPS track is saved (in the tracks folder, see <see cref="TrackStore"/>).</summary>
    public bool HasTrack { get; set; }

    /// <summary>The ride's file was already fetched from Garmin for its GPS track.</summary>
    public bool TrackFetched { get; set; }

    /// <summary>A track just read from a file, waiting to be saved by <see cref="TrackStore.SavePending"/>.</summary>
    [JsonIgnore] public List<GeoPoint>? PendingTrack { get; set; }

    /// <summary>
    /// A ride in a virtual world (Zwift, MyWhoosh, Rouvy…): Garmin types these "virtual_ride". Their GPS tracks are of
    /// the game's map, often placed somewhere you've never been.
    /// </summary>
    [JsonIgnore]
    public bool IsVirtual => TypeKey.Contains("virtual", StringComparison.OrdinalIgnoreCase)
                             || Name.Contains("Virtual Cycling", StringComparison.OrdinalIgnoreCase)
                             || Name.Contains("Zwift", StringComparison.OrdinalIgnoreCase);

    /// <summary>A bike ride of any kind (road, track, gravel, mountain, indoor, virtual…).</summary>
    [JsonIgnore]
    public bool IsRide
    {
        get
        {
            var k = TypeKey.ToLowerInvariant();
            return k.Contains("cycl") || k.Contains("bik") || k.Contains("ride") || k.Contains("spin");
        }
    }

    /// <summary>Has power data, so a power curve can be worked out for it.</summary>
    [JsonIgnore] public bool HasPower => AveragePower is not null || NormalizedPower is not null || PowerCurve is not null;

    /// <summary>Perceived effort (1–10) recorded on the watch after the activity, when Garmin has it.</summary>
    public int? GarminRpe { get; set; }

    /// <summary>Perceived exertion (1–10) entered on Strava, from a Strava export.</summary>
    public int? StravaRpe { get; set; }

    // ---- What you enter ----

    /// <summary>Your perceived effort, 1–10. Takes precedence over <see cref="GarminRpe"/>.</summary>
    public int? Rpe { get; set; }

    /// <summary>A TSS you typed in, e.g. for a session without a power meter. Takes precedence over <see cref="Tss"/>.</summary>
    public double? TssOverride { get; set; }

    public string Notes { get; set; } = "";

    /// <summary>Removed by you. Kept as a marker so a Garmin re-sync doesn't bring it back.</summary>
    public bool IsDeleted { get; set; }

    // ---- Planned rides ----

    /// <summary>Planned ride you said you skipped. No more reminders for it.</summary>
    public bool PlanSkipped { get; set; }

    /// <summary>0 = no reminder yet, 1 = the evening reminder went out, 2 = the next-morning one too.</summary>
    public int PlanRemindersSent { get; set; }

    [JsonIgnore] public bool IsPlanned => Source == WorkoutSource.Planned;

    /// <summary>A planned rest day (no load).</summary>
    [JsonIgnore] public bool IsRestDay => IsPlanned && TypeKey == "rest";

    // ---- Derived ----

    /// <summary>
    /// TSS worked out from power and your FTP when Garmin/the file had none (or 0). Not saved: it's recalculated
    /// whenever the workouts load or your FTP changes. See <see cref="TssEstimator"/>.
    /// </summary>
    [JsonIgnore] public double? EstimatedTss { get; set; }

    /// <summary>How <see cref="EstimatedTss"/> was worked out, e.g. "NP 240 W at FTP 250 W".</summary>
    [JsonIgnore] public string EstimatedTssBasis { get; set; } = "";

    /// <summary>
    /// The RPE a rule gives this workout when nothing else does (a short workout counts as RPE 1, if that's turned on in
    /// Settings → Ratio). Worked out again each time, never saved, so changing or switching off the rule undoes it.
    /// </summary>
    [JsonIgnore] public int? AutoRpe { get; set; }

    [JsonIgnore] public int? EffectiveRpe => Rpe ?? GarminRpe ?? StravaRpe ?? AutoRpe;
    [JsonIgnore] public bool RpeFromShortRule => Rpe is null && GarminRpe is null && StravaRpe is null && AutoRpe is not null;
    [JsonIgnore] public bool RpeFromWatch => Rpe is null && GarminRpe is not null;
    [JsonIgnore] public bool RpeFromStrava => Rpe is null && GarminRpe is null && StravaRpe is not null;

    /// <summary>Your override, else the imported TSS, else the estimate from power and FTP.</summary>
    [JsonIgnore] public double? EffectiveTss => TssOverride ?? Tss ?? EstimatedTss;

    [JsonIgnore] public bool TssIsEstimated => TssOverride is null && Tss is null && EstimatedTss is not null;
    [JsonIgnore] public DateOnly Date => DateOnly.FromDateTime(StartLocal);
    [JsonIgnore] public double DurationMinutes => DurationSeconds / 60.0;

    /// <summary>A session-RPE load worked out from the TSS, for a workout with no RPE (see
    /// <see cref="MissingRpeEstimate"/>); not saved.</summary>
    [JsonIgnore] public double? EstimatedSessionRpe { get; set; }

    [JsonIgnore] public bool SessionRpeIsEstimated => EffectiveRpe is null && EstimatedSessionRpe is not null;

    /// <summary>Foster's session RPE: effort (1–10) × duration in minutes. Without an effort, the estimate from TSS
    /// when that's turned on; otherwise null.</summary>
    [JsonIgnore] public double? SessionRpeLoad => EffectiveRpe is { } r ? r * DurationMinutes : EstimatedSessionRpe;

    public double? Load(LoadMetric metric) => metric switch
    {
        LoadMetric.SessionRpe => SessionRpeLoad,
        LoadMetric.Tss => EffectiveTss,
        _ => null,
    };

    /// <summary>"track_cycling" → "Track cycling".</summary>
    [JsonIgnore]
    public string TypeLabel
    {
        get
        {
            if (TypeKey.Length == 0) return "Workout";
        if (TypeKey == "rest") return "Rest day";
            var s = TypeKey.Replace('_', ' ');
            return char.ToUpperInvariant(s[0]) + s[1..];
        }
    }

    /// <summary>Copies the fields that come from Garmin or a file, leaving everything you entered alone.</summary>
    public void UpdateMeasuredFieldsFrom(Workout other)
    {
        if (other.GarminActivityId is not null) GarminActivityId = other.GarminActivityId;
        StartLocal = other.StartLocal;
        if (other.Name.Length > 0) Name = other.Name;
        if (other.TypeKey.Length > 0) TypeKey = other.TypeKey;
        if (other.DurationSeconds > 0) DurationSeconds = other.DurationSeconds;
        DistanceMeters = other.DistanceMeters ?? DistanceMeters;
        AverageHr = other.AverageHr ?? AverageHr;
        AveragePower = other.AveragePower ?? AveragePower;
        NormalizedPower = other.NormalizedPower ?? NormalizedPower;
        IntensityFactor = other.IntensityFactor ?? IntensityFactor;
        Tss = other.Tss ?? Tss;
        GarminTrainingLoad = other.GarminTrainingLoad ?? GarminTrainingLoad;
        GarminRpe = other.GarminRpe ?? GarminRpe;
        PowerCurve = other.PowerCurve ?? PowerCurve;
        PowerDataFetched |= other.PowerDataFetched;
        HasGps |= other.HasGps;
        TrackFetched |= other.TrackFetched;
        if (other.PendingTrack is { Count: > 1 }) PendingTrack = other.PendingTrack;
        StravaActivityId = other.StravaActivityId ?? StravaActivityId;
        StravaRpe = other.StravaRpe ?? StravaRpe;
        if (other.HrHistogram != null) { HrHistogram = other.HrHistogram; HrDataFetched = true; }
        // A Garmin sync is the most complete source, so it wins over a file import.
        if (other.Source == WorkoutSource.Garmin) Source = WorkoutSource.Garmin;
    }

    /// <summary>
    /// For a Strava export of a workout that's already here from Garmin or a file: fills in only what this one is
    /// missing (a track, power, effort, a name), and remembers the Strava ID. Garmin's own data is left as it is.
    /// </summary>
    public void FillGapsFrom(Workout other)
    {
        GarminActivityId ??= other.GarminActivityId;
        StravaActivityId = other.StravaActivityId ?? StravaActivityId;
        StravaRpe = other.StravaRpe ?? StravaRpe;
        GarminRpe ??= other.GarminRpe;
        if (Name.Length == 0) Name = other.Name;
        if (TypeKey.Length == 0 || TypeKey is "cycling" or "running" or "generic") TypeKey = other.TypeKey.Length > 0 ? other.TypeKey : TypeKey;
        if (DurationSeconds <= 0) DurationSeconds = other.DurationSeconds;
        DistanceMeters ??= other.DistanceMeters;
        AverageHr ??= other.AverageHr;
        if (PowerCurve is null && other.PowerCurve is not null)
        {
            PowerCurve = other.PowerCurve;
            PowerDataFetched = true; // no need to fetch it from Garmin any more
            AveragePower ??= other.AveragePower;
            NormalizedPower ??= other.NormalizedPower;
        }
        else
        {
            AveragePower ??= other.AveragePower;
            NormalizedPower ??= other.NormalizedPower;
        }
        Tss ??= other.Tss;
        if (HrHistogram is null && other.HrHistogram != null) { HrHistogram = other.HrHistogram; HrDataFetched = true; }
        HasGps |= other.HasGps;
        if (!HasTrack && other.PendingTrack is { Count: > 1 })
        {
            PendingTrack = other.PendingTrack;
            TrackFetched = true;
        }
    }
}

/// <summary>What a day's load is measured in.</summary>
public enum LoadMetric
{
    /// <summary>Session RPE: perceived effort × minutes.</summary>
    SessionRpe,

    /// <summary>Training Stress Score.</summary>
    Tss,
}
