using AcwrApp.Core;
using AcwrApp.Services;
using AcwrApp.Services.Maps;

namespace AcwrApp.ViewModels;

public sealed partial class MainWindowViewModel
{
    /// <summary>Map tiles, cached on disk.</summary>
    public TileCache MapTiles { get; } = new(AppPaths.TilesDir);

    /// <summary>Raised to open (or update) the ride map window.</summary>
    public event Action<RideMapViewModel>? RideMapRequested;

    /// <summary>The area last shown in the ride map window, for the heatmap's "same area" option.</summary>
    public GeoBounds? LastMapView { get; set; }

    /// <summary>
    /// Shows a ride's GPS track on a map. If its track hasn't been downloaded from Garmin yet, gets that one first.
    /// </summary>
    public async Task ShowRideMapAsync(Workout ride)
    {
        if (!ride.HasTrack && ride.HasGps && ride.GarminActivityId is not null && _garmin.HasKey)
        {
            StatusText = $"Getting the GPS track for {ride.Name} from Garmin…";
            try
            {
                await ActivityDetailFetcher.FetchAsync(_garmin, new[] { ride }, null, CancellationToken.None,
                    w => { if (Tracks.SavePending(new[] { w }) > 0) RaiseTracksChanged(); });
                SaveNow();
                AcceptWithoutUndo();
                Power.Refresh();
            }
            catch (Exception ex)
            {
                StatusText = "Couldn't get the GPS track: " + ex.Message;
                return;
            }
        }

        var points = ride.HasTrack ? Tracks.Load(ride.Id) : null;
        if (points is not { Count: > 1 })
        {
            StatusText = ride.HasGps && !_garmin.HasKey
                ? "Add your Garmin key in Settings to get this ride's GPS track."
                : "This ride has no GPS track.";
            return;
        }
        StatusText = "";
        RideMapRequested?.Invoke(new RideMapViewModel(ride, points, MapTiles, MapStyle.Street));
    }

    /// <summary>
    /// Fetches every activity from one calendar year from Garmin (for a heatmap of an older year), merges them like a
    /// sync, then downloads their GPS tracks in the background. Returns how many activities that year has, or null
    /// if it couldn't ask Garmin.
    /// </summary>
    public async Task<(int Found, int Added)?> DownloadYearAsync(int year)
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
            var fetched = await Core.Garmin.GarminSync.FetchBetweenAsync(_garmin.GetActivitiesAsync,
                new DateTime(year, 1, 1), new DateTime(year, 12, 31, 23, 59, 59), progress, CancellationToken.None);
            reporting = false;
            var merge = _store.Merge(fetched);
            TssEstimator.Apply(_store.All, _settings.Ftp);
            SaveNow();
            RefreshAllDays();
            Recompute();
            Select(_selectedDate);
            Checkpoint($"download {year} from Garmin");
            StatusText = $"Garmin: {fetched.Count} activities from {year} ({merge.Added} new, {merge.Updated} already here).";
            RaiseTracksChanged();
            if (ActivityDetailFetcher.Candidates(_store.All, _today()).Count > 0)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = FetchDetailsAsync());
            return (fetched.Count, merge.Added);
        }
        catch (Exception ex)
        {
            reporting = false;
            StatusText = $"Couldn't download {year} from Garmin: " + ex.Message;
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public bool HasGarminKeyForDownloads => _garmin.HasKey;
}
