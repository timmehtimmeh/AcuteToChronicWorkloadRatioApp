using System.Globalization;

namespace AcwrApp.Core.Import;

/// <summary>What an import from a Strava export should take.</summary>
/// <param name="RidesOnly">Only bike rides (of any kind).</param>
/// <param name="SkipVirtual">Leave out rides in virtual worlds (Zwift, MyWhoosh…).</param>
public sealed record StravaImportOptions(bool RidesOnly, bool SkipVirtual)
{
    public bool Includes(Workout w) => (!RidesOnly || w.IsRide) && !(SkipVirtual && w.IsVirtual);
}

/// <summary>The result of reading a Strava export.</summary>
public sealed record StravaImportResult(IReadOnlyList<Workout> Workouts, int WithFiles, int LeftOut, IReadOnlyList<string> Problems);

/// <summary>
/// Turns a Strava "Download your data" export into workouts: each row of activities.csv (name, type, date, effort),
/// with the GPS track, power and heart rate from its activity file when it has one. Without a usable activities.csv
/// (say, an export in another language), every file in the activities folder is read on its own.
/// </summary>
public static class StravaArchiveImporter
{
    /// <summary>The workout a CSV row describes, before its file is read: enough to filter and match it.</summary>
    public static Workout FromCsv(StravaActivity a) => new()
    {
        Source = WorkoutSource.Strava,
        StravaActivityId = a.Id,
        StartLocal = ToLocal(a.StartUtc),
        Name = a.Name,
        TypeKey = TypeKeyFor(a.Type),
        DurationSeconds = a.MovingSeconds ?? a.ElapsedSeconds ?? 0,
        DistanceMeters = a.DistanceMeters,
        AverageHr = a.AverageHr,
        AveragePower = a.AverageWatts,
        NormalizedPower = a.WeightedWatts,
        StravaRpe = a.Rpe,
        Notes = a.Description,
    };

    /// <summary>
    /// Reads the export. <paramref name="progress"/> gets (done, total) as activities are read; the files are read a
    /// few at a time in parallel.
    /// </summary>
    public static StravaImportResult Read(StravaArchive archive, StravaImportOptions options,
        IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
    {
        var problems = new List<string>();
        var rows = archive.ReadActivities();
        if (rows.Count == 0) return ReadFilesOnly(archive, options, progress, ct);

        var wanted = rows.Select(r => (Row: r, Csv: FromCsv(r))).Where(x => options.Includes(x.Csv)).ToList();
        int leftOut = rows.Count - wanted.Count;
        var result = new Workout[wanted.Count];
        int withFiles = 0, done = 0;

        // Read files one at a time (a zip can't be read from several threads), parse them in parallel.
        const int Batch = 24;
        for (int start = 0; start < wanted.Count; start += Batch)
        {
            ct.ThrowIfCancellationRequested();
            var batch = Enumerable.Range(start, Math.Min(Batch, wanted.Count - start)).Select(i =>
            {
                var (row, _) = wanted[i];
                byte[]? bytes = null;
                string? problem = null;
                if (row.FileName is { } f)
                {
                    try { bytes = archive.ReadActivityFile(f); if (bytes is null) problem = $"{f}: not in the export"; }
                    catch (Exception ex) { problem = $"{f}: {ex.Message}"; }
                }
                return (Index: i, Bytes: bytes, Problem: problem);
            }).ToList();

            var parsed = new (Workout W, bool FromFile, string? Problem)[batch.Count];
            Parallel.For(0, batch.Count, new ParallelOptions { CancellationToken = ct }, k =>
            {
                var (i, bytes, problem) = batch[k];
                var (row, csv) = wanted[i];
                Workout? fromFile = null;
                if (bytes != null)
                {
                    try { fromFile = ReadFile(bytes, row.FileName!, csv.StartLocal); }
                    catch (Exception ex) { problem = $"{row.FileName}: {ex.Message}"; }
                }
                parsed[k] = (fromFile is null ? csv : Combine(csv, fromFile), fromFile != null, problem);
            });
            for (int k = 0; k < batch.Count; k++)
            {
                result[batch[k].Index] = parsed[k].W;
                if (parsed[k].FromFile) withFiles++;
                if (parsed[k].Problem is { } p) problems.Add(p);
            }
            done += batch.Count;
            progress?.Report((done, wanted.Count));
        }
        return new StravaImportResult(result, withFiles, leftOut, problems);
    }

    /// <summary>No usable activities.csv: every activity file on its own, its Strava ID from the file name.</summary>
    private static StravaImportResult ReadFilesOnly(StravaArchive archive, StravaImportOptions options,
        IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        var files = archive.ActivityFiles().Where(IsActivityFile).ToList();
        var list = new List<Workout>();
        var problems = new List<string>();
        int leftOut = 0, done = 0;
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var bytes = archive.ReadActivityFile(f);
                var w = bytes is null ? null : ReadFile(bytes, f, null);
                if (w is null) problems.Add($"{f}: no activity in it");
                else
                {
                    w.Source = WorkoutSource.Strava;
                    w.GarminActivityId = null;
                    w.StravaActivityId = IdFromFileName(f);
                    if (options.Includes(w)) list.Add(w); else leftOut++;
                }
            }
            catch (Exception ex) { problems.Add($"{f}: {ex.Message}"); }
            progress?.Report((++done, files.Count));
        }
        return new StravaImportResult(list, list.Count, leftOut, problems);
    }

    private static bool IsActivityFile(string f)
    {
        var n = f.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? f[..^3] : f;
        return n.EndsWith(".fit", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".gpx", StringComparison.OrdinalIgnoreCase)
            || n.EndsWith(".tcx", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"activities/1234567890.fit.gz" → 1234567890.</summary>
    public static long? IdFromFileName(string f)
    {
        var name = Path.GetFileName(f);
        int dot = name.IndexOf('.');
        return long.TryParse(dot > 0 ? name[..dot] : name, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    /// <summary>One activity file (FIT, GPX or TCX, already un-gzipped). For a FIT file with several sessions, the one
    /// that starts nearest <paramref name="near"/> (or the longest).</summary>
    private static Workout? ReadFile(byte[] bytes, string fileName, DateTime? near)
    {
        var n = fileName.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? fileName[..^3] : fileName;
        var ext = Path.GetExtension(n).ToLowerInvariant();
        switch (ext)
        {
            case ".fit":
                // Not the real file name: Strava names files by its own ID, which mustn't be taken for Garmin's.
                var sessions = FitImporter.Read(bytes, "strava.fit");
                if (sessions.Count == 0) return null;
                return near is { } t
                    ? sessions.OrderBy(s => (s.StartLocal - t).Duration()).First()
                    : sessions.OrderByDescending(s => s.DurationSeconds).First();
            case ".gpx": return GpsFileReader.ReadGpx(bytes);
            case ".tcx": return GpsFileReader.ReadTcx(bytes);
            default: return null;
        }
    }

    /// <summary>The CSV row's name, type, effort and notes on top of what the file measured.</summary>
    private static Workout Combine(Workout csv, Workout file)
    {
        file.Source = WorkoutSource.Strava;
        file.GarminActivityId = null;
        file.StravaActivityId = csv.StravaActivityId;
        if (csv.Name.Length > 0) file.Name = csv.Name;
        // The file's own type is often more exact (a Garmin knows it was the track); Strava's "Ride" is generic.
        if (file.TypeKey.Length == 0 || file.TypeKey is "cycling" or "running" or "generic" or "training") file.TypeKey = csv.TypeKey;
        if (file.DurationSeconds <= 0) file.DurationSeconds = csv.DurationSeconds;
        file.DistanceMeters ??= csv.DistanceMeters;
        file.AverageHr ??= csv.AverageHr;
        file.AveragePower ??= csv.AveragePower;
        file.NormalizedPower ??= csv.NormalizedPower;
        file.StravaRpe = csv.StravaRpe;
        file.Notes = csv.Notes;
        return file;
    }

    private static DateTime ToLocal(DateTime utc) =>
        DateTime.SpecifyKind(DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime(), DateTimeKind.Unspecified);

    /// <summary>Strava's activity types ("Ride", "Virtual Ride", "Weight Training"…) as Garmin-style type keys.</summary>
    public static string TypeKeyFor(string stravaType)
    {
        var t = stravaType.Trim();
        return t.ToLowerInvariant() switch
        {
            "ride" or "biking" or "cycling" => "cycling",
            "virtual ride" or "virtualride" => "virtual_ride",
            "e-bike ride" or "ebikeride" => "e_bike_ride",
            "mountain bike ride" or "mountainbikeride" => "mountain_biking",
            "gravel ride" or "gravelride" => "gravel_cycling",
            "e-mountain bike ride" or "emountainbikeride" => "e_mountain_biking",
            "handcycle" => "hand_cycling",
            "velomobile" => "velomobile_ride",
            "run" or "running" => "running",
            "virtual run" or "virtualrun" => "virtual_run",
            "trail run" or "trailrun" => "trail_running",
            "weight training" or "weighttraining" => "strength_training",
            "swim" or "swimming" => "swimming",
            "walk" or "walking" => "walking",
            "hike" or "hiking" => "hiking",
            "" => "",
            _ => string.Join('_', t.ToLowerInvariant().Split(new[] { ' ', '-' }, StringSplitOptions.RemoveEmptyEntries)),
        };
    }
}
