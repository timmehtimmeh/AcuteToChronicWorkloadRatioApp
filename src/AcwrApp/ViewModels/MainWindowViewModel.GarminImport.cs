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
        bool reporting = true;
        try
        {
            var progress = new Progress<string>(s => { if (reporting) StatusText = s; });
            var all = await GarminSync.FetchBetweenAsync(_garmin.GetActivitiesAsync, from, to, progress, CancellationToken.None);
            reporting = false;
            var fetched = all.Where(_settings.KeepFromGarmin).ToList();
            var merge = _store.Merge(fetched);
            if (GarminSync.Newest(all) is { } newest &&
                (_settings.LastSyncedActivityStart is null || newest > _settings.LastSyncedActivityStart))
                _settings.LastSyncedActivityStart = newest;
            SaveSettings();
            TssEstimator.Apply(_store.All, _settings.Ftp);
            SaveNow();
            BuildCalendar();
            Recompute();
            Select(_selectedDate);
            Checkpoint($"import {what} from Garmin");
            StatusText = $"Garmin: {fetched.Count} activities from {what} ({merge.Added} new, {merge.Updated} already here)" +
                         LeftOutText(all.Count - fetched.Count) + ".";
            RaiseTracksChanged();
            if (ActivityDetailFetcher.Candidates(_store.All, _today()).Count > 0)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = FetchDetailsAsync());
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
        }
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
