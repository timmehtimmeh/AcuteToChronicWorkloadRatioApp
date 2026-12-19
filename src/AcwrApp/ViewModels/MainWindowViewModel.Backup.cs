using System.Globalization;
using AcwrApp.Core;
using AcwrApp.Core.Backup;
using AcwrApp.Services;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>Exporting everything to one file, and restoring it on another computer.</summary>
public partial class MainWindowViewModel
{
    public string SuggestedBackupName => $"workload-ratio-backup-{_today():yyyy-MM-dd}{DataBackup.Extension}";

    /// <summary>Writes a backup of all workouts, settings and GPS tracks to <paramref name="path"/>.</summary>
    public async Task ExportBackupAsync(string path)
    {
        IsBusy = true;
        try
        {
            SaveNow();
            var workouts = _store.All.ToList();
            var tmp = path + ".tmp";
            var (n, tracks) = await Task.Run(() =>
            {
                using (var f = File.Create(tmp))
                    return DataBackup.Write(f, workouts, _settings, Tracks, DateTime.UtcNow, Environment.MachineName);
            });
            File.Move(tmp, path, overwrite: true);
            StatusText = $"Saved {Path.GetFileName(path)}: {workouts.Count(w => !w.IsDeleted && !w.IsPlanned):#,0} workouts, " +
                         $"{tracks:#,0} GPS tracks and your settings.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = "Couldn't save the backup: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Reads a backup file; null (with the reason in the status bar) if it can't be read.</summary>
    public async Task<BackupContents?> ReadBackupAsync(string path)
    {
        try
        {
            return await Task.Run(() =>
            {
                using var f = File.OpenRead(path);
                return DataBackup.Read(f);
            });
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            StatusText = $"Couldn't read {Path.GetFileName(path)}: {ex.Message}";
            return null;
        }
    }

    /// <summary>
    /// Puts a backup in place. <paramref name="replace"/>: this computer ends up exactly like the backup (workouts and
    /// settings). Otherwise the backup is added to what's here: new workouts come in and, for ones already here, your
    /// RPE, notes and TSS overrides fill in what's missing. Either way the current data is saved to the
    /// <c>backups</c> folder first, and Ctrl+Z undoes it.
    /// </summary>
    public void RestoreBackup(BackupContents b, bool replace)
    {
        var safety = SaveSafetyCopy();

        int tracksWritten = 0;
        string summary;
        if (replace)
        {
            _store.ReplaceAll(b.Workouts);
            if (b.Settings != null)
            {
                var folders = _settings.AutoImportFolders; // paths on this computer, not the backup's
                _settings.CopyFrom(b.Settings);
                _settings.AutoImportFolders = folders;
            }
            foreach (var (id, text) in b.Tracks)
            {
                Tracks.WriteRaw(id, text);
                tracksWritten++;
            }
            foreach (var w in _store.All) w.HasTrack = Tracks.Has(w.Id);
            summary = $"Restored {b.WorkoutCount:#,0} workouts, {b.PlannedCount:#,0} planned rides, {tracksWritten:#,0} GPS tracks and your settings";
        }
        else
        {
            var (added, filled, matched) = _store.MergeBackup(b.Workouts);
            foreach (var (backupId, text) in b.Tracks)
            {
                var id = matched.GetValueOrDefault(backupId, backupId);
                if (_store.Find(id) is not { } w || Tracks.Has(id)) continue;
                Tracks.WriteRaw(id, text);
                w.HasTrack = true;
                w.TrackFetched = true;
                tracksWritten++;
            }
            summary = $"Added {added:#,0} workouts from the backup, filled in RPE or notes on {filled:#,0} and added {tracksWritten:#,0} GPS tracks";
        }

        TssEstimator.Apply(_store.All, _settings.Ftp, HrTss);
        SaveNow();
        SaveSettings();
        Checkpoint(replace ? "restore a backup" : "add a backup");
        foreach (var name in new[] { nameof(Ftp), nameof(FtpStatus), nameof(MethodIndex), nameof(IsRolling),
                     nameof(AcuteDays), nameof(ChronicDays), nameof(Uncoupled), nameof(MethodDescription),
                     nameof(ShortWorkoutRpeOn), nameof(ShortWorkoutMinutes), nameof(ShortWorkoutSummary),
                     nameof(Lthr), nameof(HrTss), nameof(HrTssMethodIndex), nameof(HrTssSummary),
                     nameof(EstimateMissingRpe), nameof(MissingRpeSummary) })
            this.RaisePropertyChanged(name);
        ShowMonth(_displayMonth); // rebuilds the calendar (the week may start on another day now)
        RefreshReminderBar();
        if (tracksWritten > 0) RaiseTracksChanged();
        StatusText = summary + (safety != null ? $". Your previous data is in backups{Path.DirectorySeparatorChar}{Path.GetFileName(safety)} (Ctrl+Z also undoes this)." : ".");
    }

    /// <summary>Saves the current data to the backups folder before it's replaced. Returns the file, or null.</summary>
    private string? SaveSafetyCopy()
    {
        try
        {
            var dir = Path.Combine(AppPaths.DataDir, "backups");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"before-restore-{DateTime.Now.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture)}{DataBackup.Extension}");
            using var f = File.Create(path);
            DataBackup.Write(f, _store.All, _settings, Tracks, DateTime.UtcNow, Environment.MachineName);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
