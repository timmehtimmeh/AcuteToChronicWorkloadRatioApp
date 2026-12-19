using AcwrApp.Core;
using ReactiveUI;

namespace AcwrApp.ViewModels;

public sealed partial class MainWindowViewModel
{
    private int _rightTabIndex;

    /// <summary>The Power tab: power curve, FTP estimate, ride comparison.</summary>
    public PowerViewModel Power { get; private set; } = null!;

    /// <summary>Which tab of the right-hand panel is showing (0 Day, 1 Plan ahead, 2 Power).</summary>
    public int RightTabIndex { get => _rightTabIndex; set => this.RaiseAndSetIfChanged(ref _rightTabIndex, value); }

    internal IReadOnlyList<Workout> LiveWorkouts => _store.Live.ToList();

    private string _detailsStatus = "";

    /// <summary>Progress of the Garmin details download, for the heatmap window.</summary>
    public string DetailsStatus
    {
        get => _detailsStatus;
        private set
        {
            this.RaiseAndSetIfChanged(ref _detailsStatus, value);
            this.RaisePropertyChanged(nameof(SyncButtonToolTip));
        }
    }

    public bool IsFetchingDetails => Power.IsFetching;

    /// <summary>
    /// Goes to a ride: the calendar shows its month with its day selected, and the Power tab shows it on the curve.
    /// </summary>
    public void GoToRide(Workout ride)
    {
        if (ride.Date < GridStart || ride.Date > GridEnd) ShowMonth(new DateOnly(ride.Date.Year, ride.Date.Month, 1));
        ShowOnPowerCurve(ride);
    }

    /// <summary>Opens the Power tab with this ride on the curve.</summary>
    public void ShowOnPowerCurve(Workout ride)
    {
        if (ride.Date != _selectedDate) Select(ride.Date);
        Power.Show(ride);
        RightTabIndex = 2;
    }

    /// <summary>GPS tracks, one small file per activity.</summary>
    public TrackStore Tracks { get; }

    /// <summary>Raised on the UI thread when GPS tracks have been added (e.g. while downloading from Garmin).</summary>
    public event Action? TracksChanged;

    private void RaiseTracksChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() => TracksChanged?.Invoke());

    /// <summary>
    /// Downloads, once per activity, the file of each synced activity that still needs its power curve or GPS track,
    /// then refreshes the power curve, the FTP estimate and the map data.
    /// </summary>
    public async Task FetchDetailsAsync()
    {
        if (Power.IsFetching) return;
        DetailsStatus = "";
        if (!_garmin.HasKey)
        {
            Power.FetchStatus = "Add your Garmin key in Settings to download ride details.";
            StatusText = Power.FetchStatus;
            if (!IsBusy) RingFinish(false);
            return;
        }
        var rides = ActivityDetailFetcher.Candidates(_store.All, _today(), WantHrSamples, HrSince);
        if (rides.Count == 0)
        {
            if (!IsBusy) RingFinish(true);
            return;
        }

        Power.IsFetching = true;
        if (!IsBusy && !_ringShown) RingStart();
        bool ok = false;
        // Progress messages arrive asynchronously: once the download has finished, a late one mustn't bring the
        // "Downloading…" text back.
        bool reporting = true;
        try
        {
            var progress = new Progress<(int Done, int Total)>(p =>
            {
                if (!reporting) return;
                Power.FetchStatus = $"Downloading ride details from Garmin: {p.Done} of {p.Total}…";
                DetailsStatus = Power.FetchStatus;
                DetailsProgress(p.Done, p.Total);
            });
            var r = await ActivityDetailFetcher.FetchAsync(_garmin, rides, progress, CancellationToken.None,
                w => { if (Tracks.SavePending(new[] { w }) > 0) RaiseTracksChanged(); });
            StatusText = $"GPS tracks and power data downloaded for {rides.Count - r.NoFile - r.Failed:#,0} of {rides.Count:#,0} activities" +
                         (r.NoFile > 0 ? $"; Garmin has no file for {r.NoFile:#,0}" : "") +
                         (r.Failed > 0 ? $"; {r.Failed:#,0} failed and will be tried again on the next sync" : "") + ".";
            ok = true;
        }
        catch (Exception ex)
        {
            int done = Math.Max(_detailsDone, 0);
            _ringNote = $"The download of GPS tracks and power data stopped after {done:#,0} of {rides.Count:#,0}: {ex.Message} " +
                        "Sync Garmin carries on from where it stopped.";
            StatusText = "GPS track and power data download stopped: " + ex.Message;
        }
        finally
        {
            reporting = false;
            Power.IsFetching = false;
            Power.FetchStatus = "";
            DetailsStatus = "";
            Tracks.SavePending(_store.All);
            RaiseTracksChanged();
            TssEstimator.Apply(_store.All, _settings.Ftp, HrTss); // NP may have been filled in
            SaveNow();
            AcceptWithoutUndo(); // fetched data isn't an edit to undo
            RefreshAllDays();
            Recompute();
            Select(_selectedDate);
            if (!IsBusy) RingFinish(ok);
        }
    }
}
