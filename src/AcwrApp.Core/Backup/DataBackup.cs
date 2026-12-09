using System.IO.Compression;
using System.Text.Json;

namespace AcwrApp.Core.Backup;

/// <summary>What's in a backup file.</summary>
public sealed record BackupContents(
    DateTime CreatedUtc,
    string Computer,
    List<Workout> Workouts,
    AppSettings? Settings,
    Dictionary<string, string> Tracks)
{
    public int WorkoutCount => Workouts.Count(w => !w.IsDeleted && !w.IsPlanned);
    public int PlannedCount => Workouts.Count(w => !w.IsDeleted && w.IsPlanned);
}

/// <summary>
/// A single file with everything needed to carry on on another computer: workouts (with your RPE, notes, TSS
/// overrides, planned rides and power curves), settings and GPS tracks. It's a zip with JSON inside. The Garmin key
/// isn't included: it's encrypted for this computer only, so you add it again on the new one. Map tiles are left out
/// too; they download again as needed.
/// </summary>
public static class DataBackup
{
    public const string Extension = ".acwrbackup";
    private const string ManifestName = "acwr-backup.json";
    private const int Format = 1;

    private sealed class Manifest
    {
        public string App { get; set; } = "AcuteToChronicWorkloadRatioApp";
        public int Format { get; set; } = DataBackup.Format;
        public DateTime CreatedUtc { get; set; }
        public string Computer { get; set; } = "";
        public int Workouts { get; set; }
        public int Rides { get; set; }
        public int Tracks { get; set; }
    }

    private sealed class WorkoutsFile
    {
        public int Version { get; set; } = 1;
        public List<Workout> Workouts { get; set; } = new();
    }

    /// <summary>Writes a backup. Returns the number of workouts and tracks written.</summary>
    public static (int Workouts, int Tracks) Write(Stream output, IEnumerable<Workout> workouts, AppSettings settings,
        TrackStore tracks, DateTime createdUtc, string computer)
    {
        var list = workouts.OrderBy(w => w.StartLocal).ToList();
        int rides = list.Count(w => !w.IsDeleted && !w.IsPlanned && w.IsRide);
        int done = list.Count(w => !w.IsDeleted && !w.IsPlanned);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        // The counts also go in the zip's comment, at the very end of the file, where the Windows thumbnail handler
        // reads them without unpacking anything (to draw the ride count on the file's icon).
        zip.Comment = Summary(rides, done);
        int trackCount = 0;
        foreach (var w in list.Where(w => w.HasTrack))
        {
            if (tracks.ReadRaw(w.Id) is not { } raw) continue;
            WriteText(zip, $"tracks/{w.Id}.polyline", raw);
            trackCount++;
        }
        WriteText(zip, "workouts.json", JsonSerializer.Serialize(new WorkoutsFile { Workouts = list }, WorkoutStore.JsonOptions));
        WriteText(zip, "settings.json", JsonSerializer.Serialize(settings, WorkoutStore.JsonOptions));
        WriteText(zip, ManifestName, JsonSerializer.Serialize(new Manifest
        {
            CreatedUtc = createdUtc, Computer = computer, Workouts = list.Count, Rides = rides, Tracks = trackCount,
        }, WorkoutStore.JsonOptions));
        return (list.Count, trackCount);
    }

    /// <summary>The zip comment: "acwr-backup;rides=412;workouts=455".</summary>
    public static string Summary(int rides, int workouts) => $"acwr-backup;rides={rides};workouts={workouts}";

    private static void WriteText(ZipArchive zip, string name, string text)
    {
        using var s = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        using var w = new StreamWriter(s);
        w.Write(text);
    }

    /// <summary>True if the file is one of our backups (whatever it's named).</summary>
    public static bool IsBackup(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            return zip.GetEntry(ManifestName) != null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Reads a backup. Throws <see cref="InvalidDataException"/> if it isn't one or is damaged.</summary>
    public static BackupContents Read(Stream input)
    {
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        var manifest = Deserialize<Manifest>(zip, ManifestName)
            ?? throw new InvalidDataException("This isn't a backup from this app.");
        if (manifest.Format > Format)
            throw new InvalidDataException("This backup was made by a newer version of the app. Update the app first.");
        var workouts = Deserialize<WorkoutsFile>(zip, "workouts.json")?.Workouts
            ?? throw new InvalidDataException("The backup has no workouts file.");
        var settings = Deserialize<AppSettings>(zip, "settings.json");
        var tracks = new Dictionary<string, string>();
        foreach (var e in zip.Entries.Where(e => e.FullName.StartsWith("tracks/", StringComparison.Ordinal)
                                                 && e.FullName.EndsWith(".polyline", StringComparison.Ordinal)))
        {
            var id = Path.GetFileNameWithoutExtension(e.Name);
            if (id.Length == 0 || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue; // never write outside the folder
            using var r = new StreamReader(e.Open());
            tracks[id] = r.ReadToEnd();
        }
        return new BackupContents(manifest.CreatedUtc, manifest.Computer, workouts, settings, tracks);
    }

    private static T? Deserialize<T>(ZipArchive zip, string name) where T : class
    {
        var entry = zip.GetEntry(name);
        if (entry == null) return null;
        try
        {
            using var s = entry.Open();
            return JsonSerializer.Deserialize<T>(s, WorkoutStore.JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The backup's {name} is damaged: {ex.Message}");
        }
    }
}
