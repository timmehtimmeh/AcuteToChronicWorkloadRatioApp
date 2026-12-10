using System.Reactive;
using AcwrApp.Core;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>Which view fills the main window: the calendar (with the ratio chart) or the map.</summary>
public enum MainView
{
    Calendar,
    Map,
}

/// <summary>
/// The Calendar | Map switch. Map shows the heatmap of your rides (its options take the side panel), or one ride's
/// track when you pressed Show map on a workout (the day stays in the side panel).
/// </summary>
public partial class MainWindowViewModel
{
    private MainView _view = MainView.Calendar;
    private HeatmapViewModel? _heatmap;
    private RideMapViewModel? _rideMap;

    public MainView View
    {
        get => _view;
        set
        {
            if (_view == value) return;
            _view = value;
            if (value == MainView.Calendar) RideMap = null;
            if (value == MainView.Map && RideMap == null) EnsureHeatmap();
            if (_heatmap != null) _heatmap.IsActive = IsHeatmapShowing;
            this.RaisePropertyChanged(nameof(View));
            RaiseViewFlags();
        }
    }

    public bool IsCalendarView => _view == MainView.Calendar;
    public bool IsMapView => _view == MainView.Map;
    public bool IsHeatmapShowing => _view == MainView.Map && _rideMap == null;
    public bool IsRideMapShowing => _view == MainView.Map && _rideMap != null;

    /// <summary>The heatmap, made the first time Map is opened (it loads tracks) and kept after that.</summary>
    public HeatmapViewModel? Heatmap => _heatmap;

    /// <summary>The ride shown in the Map view, or null for the heatmap.</summary>
    public RideMapViewModel? RideMap
    {
        get => _rideMap;
        private set
        {
            this.RaiseAndSetIfChanged(ref _rideMap, value);
            if (_heatmap != null) _heatmap.IsActive = IsHeatmapShowing;
            RaiseViewFlags();
        }
    }

    private ReactiveCommand<Unit, Unit>? _showCalendarCommand, _showMapCommand;
    public ReactiveCommand<Unit, Unit> ShowCalendarViewCommand => _showCalendarCommand ??= ReactiveCommand.Create(() => { View = MainView.Calendar; });

    /// <summary>The Map button (and "Heatmap of all rides" from a ride): the heatmap.</summary>
    public ReactiveCommand<Unit, Unit> ShowMapViewCommand => _showMapCommand ??= ReactiveCommand.Create(ShowHeatmap);

    public void ShowHeatmap()
    {
        RideMap = null;
        EnsureHeatmap();
        View = MainView.Map;
        _heatmap!.IsActive = true;
    }

    private void EnsureHeatmap()
    {
        if (_heatmap != null) return;
        _heatmap = new HeatmapViewModel(this);
        this.RaisePropertyChanged(nameof(Heatmap));
    }

    /// <summary>Shows one ride in the Map view, and the rides around it faintly once they've loaded.</summary>
    private void ShowRideInMap(RideMapViewModel map)
    {
        RideMap = map;
        View = MainView.Map;
        RightTabIndex = 0; // its day stays open beside the map
        _ = map.LoadOthersAsync(() => OtherTracksNear(map.Ride, map.Tracks));
    }

    /// <summary>
    /// The other rides with a GPS track that come near this one (newest first, at most 400, simplified for drawing).
    /// Virtual rides are left out: their tracks are somewhere else entirely.
    /// </summary>
    private IReadOnlyList<IReadOnlyList<GeoPoint>> OtherTracksNear(Workout ride, IReadOnlyList<IReadOnlyList<GeoPoint>> tracks)
    {
        if (GeoBounds.Of(tracks.SelectMany(t => t)) is not { } b) return Array.Empty<IReadOnlyList<GeoPoint>>();
        var near = b.Pad(1.0);
        var others = _store.Live
            .Where(w => w.Id != ride.Id && w.HasTrack && !w.IsVirtual)
            .OrderByDescending(w => w.StartLocal)
            .ToList();
        var result = new List<IReadOnlyList<GeoPoint>>();
        foreach (var w in others)
        {
            if (result.Count >= 400) break;
            var pts = Tracks.Load(w.Id);
            if (pts is not { Count: > 1 } || GeoBounds.Of(pts) is not { } ob) continue;
            if (ob.North < near.South || ob.South > near.North || ob.East < near.West || ob.West > near.East) continue;
            result.Add(Track.Simplify(pts, 15));
        }
        return result;
    }

    private void RaiseViewFlags()
    {
        this.RaisePropertyChanged(nameof(IsCalendarView));
        this.RaisePropertyChanged(nameof(IsMapView));
        this.RaisePropertyChanged(nameof(IsHeatmapShowing));
        this.RaisePropertyChanged(nameof(IsRideMapShowing));
    }
}
