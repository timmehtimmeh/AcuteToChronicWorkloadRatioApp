using AcwrApp.Core;
using AcwrApp.Core.Import;

namespace AcwrApp.ViewModels;

// Importing Strava's "Download your data" export (the zip, or the folder it unzips to), and auto-import folders.
public partial class MainWindowViewModel
{
    private AutoImportViewModel? _autoImport;

    /// <summary>Settings → Your data → Auto-import folders.</summary>
    public AutoImportViewModel AutoImport =>
        _autoImport ??= new AutoImportViewModel(this, _settings, _saveEnabled ? Path.Combine(Services.AppPaths.DataDir, "auto-import.json") : null);

    /// <summary>
    /// Puts in workouts read from auto-import folders. Ones already here (from Garmin, say) only get what they're
    /// missing. Returns null if there was nothing to do.
    /// </summary>
    internal MergeResult? ApplyAutoImport(IReadOnlyList<Workout> workouts)
    {
        var merge = _store.Merge(workouts, fillGapsOnly: true);
        if (merge.Added == 0 && merge.Updated == 0) return merge;
        if (Tracks.SavePending(_store.All) > 0) RaiseTracksChanged();
        TssEstimator.Apply(_store.All, _settings.Ftp, HrTss);
        SaveNow();
        Checkpoint("auto-import");
        BuildCalendar();
        Recompute();
        if (merge.Added > 0)
            StatusText = $"Auto-imported {merge.Added:#,0} new workout{(merge.Added == 1 ? "" : "s")}" +
                         (workouts.Count == 1 && workouts[0].Name.Length > 0 ? $": {workouts[0].Name}" : "") + ".";
        return merge;
    }

    /// <summary>
    /// Reads what's in a Strava export (activities.csv only, so it's quick) for the sheet that asks before importing.
    /// Null, with a message in the status bar, if it can't be read.
    /// </summary>
    public async Task<StravaImportViewModel?> ScanStravaExportAsync(string path)
    {
        IsBusy = true;
        StatusText = "Reading your Strava export…";
        try
        {
            return await Task.Run(() =>
            {
                using var archive = StravaArchive.Open(path);
                var rows = archive.ReadActivities();
                var csv = rows.Select(r =>
                {
                    var w = StravaArchiveImporter.FromCsv(r);
                    return (w, _store.WouldMatch(w) != null);
                }).ToList();
                int files = rows.Count == 0 ? archive.ActivityFiles().Count : 0;
                return new StravaImportViewModel(path, archive.IsZip, csv, files, _settings.GarminRidesOnly, _settings.GarminSkipVirtual);
            });
        }
        catch (Exception ex)
        {
            StatusText = $"Couldn't read {Path.GetFileName(Path.TrimEndingDirectorySeparator(path))}: {ex.Message}";
            return null;
        }
        finally
        {
            StatusText = StatusText == "Reading your Strava export…" ? "" : StatusText;
            IsBusy = false;
        }
    }

    /// <summary>Imports a Strava export: new activities are added, ones already here only get what they're missing.</summary>
    public async Task ImportStravaExportAsync(string path, StravaImportOptions options)
    {
        IsBusy = true;
        try
        {
            StatusText = "Importing your Strava export…";
            var progress = new Progress<(int Done, int Total)>(p =>
                StatusText = $"Importing your Strava export: {p.Done:#,0} of {p.Total:#,0} activities…");
            var result = await Task.Run(() =>
            {
                using var archive = StravaArchive.Open(path);
                return StravaArchiveImporter.Read(archive, options, progress);
            });

            var merge = _store.Merge(result.Workouts);
            int tracks = Tracks.SavePending(_store.All);
            if (tracks > 0) RaiseTracksChanged();
            TssEstimator.Apply(_store.All, _settings.Ftp, HrTss);
            SaveNow();
            Checkpoint("import a Strava export");
            BuildCalendar();
            Recompute();

            var msg = $"Imported {result.Workouts.Count:#,0} activities from Strava: {merge.Added:#,0} new, " +
                      $"{merge.Updated:#,0} matched ones already here";
            if (merge.SkippedDeleted > 0) msg += $", {merge.SkippedDeleted:#,0} you'd removed left out";
            if (tracks > 0) msg += $"; {tracks:#,0} GPS tracks added";
            if (result.Problems.Count > 0)
                msg += $". {result.Problems.Count:#,0} files couldn't be read (" + string.Join("; ", result.Problems.Take(2)) +
                       (result.Problems.Count > 2 ? "…" : "") + "), their activities came in from the CSV alone";
            StatusText = msg + ".";
        }
        catch (Exception ex)
        {
            StatusText = "Couldn't import the Strava export: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
