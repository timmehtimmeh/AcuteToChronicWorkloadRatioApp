using System.Text.Json;

namespace AcwrApp.Core;

/// <summary>Your choices, saved between runs.</summary>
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

    /// <summary>First column of the calendar.</summary>
    public DayOfWeek WeekStartsOn { get; set; } = DayOfWeek.Monday;

    /// <summary>On the first Garmin sync, how far back to fetch. Needs to cover at least the chronic window.</summary>
    public int FirstSyncDays { get; set; } = 120;

    /// <summary>Newest activity start seen on the last Garmin sync; later syncs stop a little before it.</summary>
    public DateTime? LastSyncedActivityStart { get; set; }

    public AcwrOptions ToOptions() => new AcwrOptions(AcuteDays, ChronicDays, Method, Uncoupled).Validated();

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
