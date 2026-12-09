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

    /// <summary>Opens the Power tab with this ride on the curve.</summary>
    public void ShowOnPowerCurve(Workout ride)
    {
        if (ride.Date != _selectedDate) Select(ride.Date);
        Power.Show(ride);
        RightTabIndex = 2;
    }

    /// <summary>
    /// Downloads the detailed file of each synced ride with power that doesn't have a power curve yet (once per
    /// ride), then refreshes the curve and the FTP estimate.
    /// </summary>
    public async Task FetchPowerDataAsync()
    {
        if (Power.IsFetching) return;
        if (!_garmin.HasKey)
        {
            Power.FetchStatus = "Add your Garmin key in Settings to download detailed power data.";
            StatusText = Power.FetchStatus;
            return;
        }
        var rides = PowerDataFetcher.Candidates(_store.All, _today());
        if (rides.Count == 0) return;

        Power.IsFetching = true;
        try
        {
            var progress = new Progress<(int Done, int Total)>(p =>
                Power.FetchStatus = $"Downloading power data from Garmin: {p.Done} of {p.Total} rides…");
            int got = await PowerDataFetcher.FetchAsync(_garmin, rides, progress, CancellationToken.None);
            StatusText = $"Power data downloaded for {got} of {rides.Count} rides.";
        }
        catch (Core.Garmin.GarminException ex)
        {
            StatusText = "Power data download stopped: " + ex.Message;
        }
        catch (Exception ex)
        {
            StatusText = "Power data download stopped: " + ex.Message;
        }
        finally
        {
            Power.IsFetching = false;
            Power.FetchStatus = "";
            TssEstimator.Apply(_store.All, _settings.Ftp); // NP may have been filled in
            SaveNow();
            AcceptWithoutUndo(); // fetched data isn't an edit to undo
            RefreshAllDays();
            Recompute();
            Select(_selectedDate);
        }
    }
}
