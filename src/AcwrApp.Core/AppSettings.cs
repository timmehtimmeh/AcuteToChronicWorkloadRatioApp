using System.Text.Json;

namespace AcwrApp.Core;

/// <summary>Your choices, saved between runs.</summary>
/// <summary>How far back the first Garmin sync (and Import now) goes.</summary>
public enum GarminPeriod
{
    /// <summary>The last <see cref="AppSettings.FirstSyncDays"/> days.</summary>
    LastDays,
    /// <summary>From <see cref="AppSettings.ImportFrom"/> to <see cref="AppSettings.ImportTo"/>.</summary>
    DateRange,
    /// <summary>Everything Garmin has.</summary>
    Everything,
}

/// <summary>Which ratio methods the app offers.</summary>
public enum MethodChoice
{
    /// <summary>Show EWMA and rolling averages side by side and let you switch between them.</summary>
    Both,
    EwmaOnly,
    RollingOnly,
}

public sealed class AppSettings
{
    public AcwrMethod Method { get; set; } = AcwrMethod.Ewma;
    public int AcuteDays { get; set; } = 7;
    public int ChronicDays { get; set; } = 28;
    public bool Uncoupled { get; set; }

    /// <summary>Your cycling FTP in watts, used to estimate TSS for workouts that have power but no TSS.</summary>
    public int? Ftp { get; set; }

    /// <summary>Where <see cref="Ftp"/> came from: "Garmin" or "Manual". A typed FTP isn't replaced by a sync.</summary>
    public string? FtpSource { get; set; }

    /// <summary>When <see cref="Ftp"/> was last set or fetched.</summary>
    public DateTime? FtpUpdated { get; set; }

    /// <summary>Remind me about planned rides that haven't been recorded.</summary>
    public bool RemindersEnabled { get; set; } = true;

    /// <summary>When on the planned day to send the reminder, "HH:mm".</summary>
    public string ReminderTime { get; set; } = "19:00";

    /// <summary>Closing the window keeps the app running in the tray so reminders can still go out.</summary>
    public bool KeepRunningInTray { get; set; } = true;

    /// <summary>Plan tab: how many days to plan.</summary>
    public int PlanDays { get; set; } = 3;

    /// <summary>Plan tab: exactly this many rest days in a suggested plan, or null to let the planner decide.</summary>
    public int? PlanRestDays { get; set; }

    /// <summary>Plan tab: the ratio to aim for inside the green zone.</summary>
    public double PlanTarget { get; set; } = 1.1;

    public TimeOnly ReminderTimeOfDay =>
        TimeOnly.TryParseExact(ReminderTime, "HH:mm", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var t) ? t : new TimeOnly(19, 0);

    /// <summary>First column of the calendar.</summary>
    public DayOfWeek WeekStartsOn { get; set; } = DayOfWeek.Monday;

    /// <summary>On the first Garmin sync, how far back to fetch. Needs to cover at least the chronic window.</summary>
    public int FirstSyncDays { get; set; } = 120;

    /// <summary>How far back the first sync and Import now go.</summary>
    public GarminPeriod GarminPeriod { get; set; } = GarminPeriod.LastDays;
    public DateOnly? ImportFrom { get; set; }
    public DateOnly? ImportTo { get; set; }

    /// <summary>Show distances in miles rather than kilometres (the heatmap's caption).</summary>
    public bool DistanceInMiles { get; set; }

    /// <summary>
    /// The look the user picked for the Rides map ("Street", "Light" or "Dark"); null (the default) means light or dark
    /// to match the system's theme.
    /// </summary>
    public string? RidesMapStyle { get; set; }

    /// <summary>Leave virtual rides (Zwift, MyWhoosh…) out when getting activities from Garmin.</summary>
    public bool GarminSkipVirtual { get; set; }

    /// <summary>Only get rides from Garmin (no runs, gym sessions or other activities).</summary>
    public bool GarminRidesOnly { get; set; }

    /// <summary>
    /// Folders on this computer whose new activity files are imported automatically (Zwift's, a Dropbox folder the
    /// Wahoo app saves to…). Paths on this computer, so restoring a backup from another one keeps this computer's.
    /// </summary>
    public List<string> AutoImportFolders { get; set; } = new();

    /// <summary>Count workouts shorter than <see cref="ShortWorkoutMinutes"/> as RPE 1 when they have no RPE.</summary>
    public bool ShortWorkoutRpeOn { get; set; }

    /// <summary>Give workouts with a TSS but no RPE a session-RPE load estimated from their TSS.</summary>
    public bool EstimateMissingRpe { get; set; }

    /// <summary>Lactate threshold heart rate: when set, workouts without power get a TSS from heart rate.</summary>
    public int? Lthr { get; set; }

    public HrTssMethod HrTssMethod { get; set; } = HrTssMethod.Average;

    /// <summary>Download new versions by themselves and install them on quitting or when the window goes to the tray.</summary>
    public bool AutoUpdate { get; set; } = true;

    public int ShortWorkoutMinutes { get; set; } = ShortWorkoutRpe.DefaultMinutes;

    /// <summary>Sections of Settings you've collapsed (e.g. "backup"), so they stay collapsed next time.</summary>
    public List<string> CollapsedSettingsSections { get; set; } = new();

    /// <summary>Whether an activity from Garmin passes the two filters above.</summary>
    public bool KeepFromGarmin(Workout w) => !(GarminSkipVirtual && w.IsVirtual) && !(GarminRidesOnly && !w.IsRide);

    /// <summary>The span <see cref="GarminPeriod"/> stands for, as of <paramref name="now"/>.</summary>
    public (DateTime From, DateTime To) GarminSpan(DateTime now) => GarminPeriod switch
    {
        GarminPeriod.Everything => (DateTime.MinValue, now),
        GarminPeriod.DateRange => (
            (ImportFrom ?? DateOnly.FromDateTime(now).AddYears(-1)).ToDateTime(TimeOnly.MinValue),
            (ImportTo ?? DateOnly.FromDateTime(now)).ToDateTime(TimeOnly.MaxValue)),
        _ => (now.Date.AddDays(-Math.Max(FirstSyncDays, ChronicDays + 7)), now),
    };

    /// <summary>Share of the window's width the right-hand panel takes (you drag the border to change it).</summary>
    public double? SidePanelShare { get; set; }

    /// <summary>Share of the left side's height the ratio chart takes (you drag the border to change it).</summary>
    public double? ChartShare { get; set; }

    /// <summary>Sync with Garmin automatically every this many hours (0 = off). Once a day unless you change it.</summary>
    public int AutoSyncHours { get; set; } = 24;

    /// <summary>When the last successful Garmin sync finished (manual or automatic).</summary>
    public DateTime? LastSyncUtc { get; set; }

    /// <summary>Newest activity start seen on the last Garmin sync; later syncs stop a little before it.</summary>
    public DateTime? LastSyncedActivityStart { get; set; }

    /// <summary>Copies every setting from <paramref name="other"/> (restoring a backup).</summary>
    public void CopyFrom(AppSettings other)
    {
        foreach (var p in typeof(AppSettings).GetProperties().Where(p => p.CanRead && p.CanWrite))
            p.SetValue(this, p.GetValue(other));
    }

    /// <summary>Offer both methods (and switch with <see cref="Method"/>), or just one.</summary>
    public MethodChoice MethodChoice { get; set; } = MethodChoice.Both;

    /// <summary>The method in use: <see cref="Method"/>, unless only one is offered.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public AcwrMethod EffectiveMethod => MethodChoice switch
    {
        MethodChoice.EwmaOnly => AcwrMethod.Ewma,
        MethodChoice.RollingOnly => AcwrMethod.RollingAverage,
        _ => Method,
    };

    public AcwrOptions ToOptions() => new AcwrOptions(AcuteDays, ChronicDays, EffectiveMethod, Uncoupled).Validated();

    public static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), WorkoutStore.JsonOptions) ?? new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A damaged settings file just means defaults.
        }
        return new AppSettings();
    }

    public void Save(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, WorkoutStore.JsonOptions));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not being able to save settings shouldn't stop the app.
        }
    }
}
