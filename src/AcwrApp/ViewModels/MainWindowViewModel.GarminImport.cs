using AcwrApp.Core;
using AcwrApp.Core.Garmin;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>Getting a chosen period from Garmin, and the "leave out virtual rides / non-rides" filters.</summary>
public partial class MainWindowViewModel
{
    /// <summary>The Import from Garmin section of Settings → Garmin.</summary>
    public GarminImportViewModel GarminImport => _garminImport ??= new GarminImportViewModel(this, _settings, SaveSettings);
    private GarminImportViewModel? _garminImport;

    /// <summary>
    /// Fetches every activity that started between <paramref name="from"/> and <paramref name="to"/> from Garmin,
    /// keeps the ones that pass the filters, merges them like a sync, then downloads their GPS tracks and power data
    /// in the background. Returns how many were found (after the filters) and how many were new, or null if it
    /// couldn't ask Garmin.
    /// </summary>
    /// <param name="what">How to name the period in messages ("2025", "everything").</param>
    public async Task<(int Found, int Added)?> ImportFromGarminAsync(DateTime from, DateTime to, string what)
    {
        if (!_garmin.HasKey)
        {
            StatusText = "Add your Garmin Personal API key in Settings first.";
            return null;
        }
        if (IsBusy) return null;
        IsBusy = true;
        RingStart();
        bool ok = false, more = false;
        bool reporting = true;
        try
        {
            var progress = new Progress<string>(s => { if (reporting) StatusText = s; });
            var fraction = new Progress<double?>(f => { if (reporting) RingReport(f); });
            var all = await GarminSync.FetchBetweenAsync(_garmin.GetActivitiesAsync, from, to, progress, CancellationToken.None, fraction);
            reporting = false;
            var fetched = all.Where(_settings.KeepFromGarmin).ToList();
            var merge = _store.Merge(fetched);
            if (GarminSync.Newest(all) is { } newest &&
                (_settings.LastSyncedActivityStart is null || newest > _settings.LastSyncedActivityStart))
                _settings.LastSyncedActivityStart = newest;
            SaveSettings();
            TssEstimator.Apply(_store.All, _settings.Ftp, HrTss);
            SaveNow();
            BuildCalendar();
            Recompute();
            Select(_selectedDate);
            Checkpoint($"import {what} from Garmin");
            if (to >= DateTime.Now.AddDays(-1)) // it came up to today, so it counts as a sync
            {
                _settings.LastSyncUtc = DateTime.UtcNow;
                SaveSettings();
            }
            int details = ActivityDetailFetcher.Candidates(_store.All, _today(), WantHrSamples, HrSince).Count;
            StatusText = ImportSummary(what, fetched.Count, merge, all.Count - fetched.Count, details);
            RaiseTracksChanged();
            more = details > 0;
            if (more)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = FetchDetailsAsync());
            ok = true;
            _garminImport?.RefreshHere();
            return (fetched.Count, merge.Added);
        }
        catch (Exception ex)
        {
            reporting = false;
            StatusText = $"Couldn't import {what} from Garmin: " + ex.Message;
            return null;
        }
        finally
        {
            IsBusy = false;
            RingFinish(ok, more);
        }
    }

    /// <summary>
    /// What an import found, e.g. "Added 12 new activities from 2025 (171 were already here)." or "Nothing new: all
    /// 3,642 activities Garmin has from everything are already here. 1 you'd removed stays removed."
    /// </summary>
    internal string ImportSummary(string what, int found, MergeResult merge, int leftOut, int details)
    {
        string text;
        if (found == 0)
            text = $"Garmin has no activities from {what}" + (leftOut > 0 ? " that pass your filters" : "") + ".";
        else if (merge.Added == 0)
            text = merge.Updated == 0
                ? $"Nothing new: {Count(found, "activity", "activities")} from {what}"
                : $"Nothing new: {(merge.Updated == 1 ? "the 1 activity" : $"all {merge.Updated:#,0} activities")} Garmin has from {what} " +
                  $"{(merge.Updated == 1 ? "is" : "are")} already here";
        else
            text = $"Added {Count(merge.Added, "new activity", "new activities")} from {what}" +
                   (merge.Updated > 0 ? $" ({merge.Updated:#,0} {(merge.Updated == 1 ? "was" : "were")} already here)" : "");
        if (found > 0) text += ".";
        if (merge.SkippedDeleted > 0)
            text += $" {Count(merge.SkippedDeleted, "activity you'd removed stays", "activities you'd removed stay")} removed.";
        if (leftOut > 0)
            text += $" {Count(leftOut, "was", "were")} left out by your filters ({(_settings.GarminSkipVirtual && _settings.GarminRidesOnly ? "virtual rides and non-rides" : _settings.GarminSkipVirtual ? "virtual rides" : "not rides")}).";
        if (details > 0)
            text += $" GPS tracks and power data for {Count(details, "activity", "activities")} are downloading in the background.";
        return text;

        static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n:#,0} {many}";
    }

    /// <summary>", 12 left out by your Garmin filters" (or nothing).</summary>
    internal string LeftOutText(int leftOut) => leftOut <= 0 ? ""
        : $", {leftOut} left out ({(_settings.GarminSkipVirtual && _settings.GarminRidesOnly ? "virtual rides and non-rides"
            : _settings.GarminSkipVirtual ? "virtual rides" : "not rides")})";

    /// <summary>Activities already here that the current filters would leave out.</summary>
    public (int Virtual, int NotRides) CountFilteredHere()
    {
        var live = _store.Live.Where(w => w.Source == WorkoutSource.Garmin).ToList();
        int v = _settings.GarminSkipVirtual ? live.Count(w => w.IsVirtual) : 0;
        int n = _settings.GarminRidesOnly ? live.Count(w => !w.IsRide) : 0;
        return (v, n);
    }

    /// <summary>
    /// Removes (as with Remove on a card, so a re-sync doesn't bring them back) the activities already here that
    /// the filters leave out. Workouts you added yourself or imported from files are kept. Ctrl+Z undoes it. Returns how many.
    /// </summary>
    public int RemoveFilteredHere()
    {
        var doomed = _store.Live.Where(w => w.Source == WorkoutSource.Garmin && !_settings.KeepFromGarmin(w)).ToList();
        if (doomed.Count == 0) return 0;
        foreach (var w in doomed) w.IsDeleted = true;
        SaveNow();
        RefreshAllDays();
        Recompute();
        Select(_selectedDate);
        Checkpoint($"remove {doomed.Count} filtered activities");
        StatusText = $"Removed {doomed.Count} activities your Garmin filters leave out (Ctrl+Z puts them back).";
        RaiseTracksChanged();
        return doomed.Count;
    }
}
