using System.Reactive;
using AcwrApp.Core;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>What fills the main window: the calendar (with the ratio chart), the heatmap, or the Rides map.</summary>
public enum MainView
{
    Calendar,
    Heatmap,
    Rides,
}

/// <summary>
/// The Calendar | Heatmap | Rides switch. The heatmap's options take the side panel; with the Rides map the day stays
/// in the side panel.
/// </summary>
public partial class MainWindowViewModel
{
    private MainView _view = MainView.Calendar;
    private HeatmapViewModel? _heatmap;
    private RidesMapViewModel? _ridesMap;
    private bool _ridesStale;

    public MainView View
    {
        get => _view;
        set
        {
            if (_view == value) return;
            _view = value;
            if (value == MainView.Heatmap) EnsureHeatmap();
            if (value == MainView.Rides) EnsureRidesMap();
            if (_heatmap != null) _heatmap.IsActive = value == MainView.Heatmap;
            this.RaisePropertyChanged(nameof(View));
            this.RaisePropertyChanged(nameof(IsCalendarView));
            this.RaisePropertyChanged(nameof(IsHeatmapShowing));
            this.RaisePropertyChanged(nameof(IsRidesShowing));
        }
    }

    public bool IsCalendarView => _view == MainView.Calendar;
    public bool IsHeatmapShowing => _view == MainView.Heatmap;
    public bool IsRidesShowing => _view == MainView.Rides;

    /// <summary>The heatmap, made the first time it's shown (it loads tracks) and kept after that.</summary>
    public HeatmapViewModel? Heatmap => _heatmap;

    /// <summary>The Rides map, made the first time it's shown and kept after that.</summary>
    public RidesMapViewModel? RidesMap => _ridesMap;

    private ReactiveCommand<Unit, Unit>? _calendarCmd, _heatmapCmd, _ridesCmd;
    public ReactiveCommand<Unit, Unit> ShowCalendarViewCommand => _calendarCmd ??= ReactiveCommand.Create(() => { View = MainView.Calendar; });
    public ReactiveCommand<Unit, Unit> ShowHeatmapViewCommand => _heatmapCmd ??= ReactiveCommand.Create(ShowHeatmap);
    public ReactiveCommand<Unit, Unit> ShowRidesViewCommand => _ridesCmd ??= ReactiveCommand.Create(() => { View = MainView.Rides; });

    public void ShowHeatmap() => View = MainView.Heatmap;

    private void EnsureHeatmap()
    {
        if (_heatmap != null) return;
        _heatmap = new HeatmapViewModel(this);
        this.RaisePropertyChanged(nameof(Heatmap));
    }

    private void EnsureRidesMap()
    {
        if (_ridesMap == null)
        {
            _ridesMap = new RidesMapViewModel(this, MapTiles);
            this.RaisePropertyChanged(nameof(RidesMap));
            TracksChanged += OnTracksChangedForRides;
            _ = _ridesMap.LoadAsync();
        }
        else if (_ridesStale)
        {
            _ridesStale = false;
            _ = _ridesMap.LoadAsync();
        }
    }

    /// <summary>New tracks: the Rides map reloads them when it's next shown (or soon, if it's showing).</summary>
    private void OnTracksChangedForRides()
    {
        _ridesStale = true;
        if (!IsRidesShowing) return;
        _ridesReload?.Cancel();
        var cts = _ridesReload = new CancellationTokenSource();
        _ = Later();
        async Task Later()
        {
            try { await Task.Delay(TimeSpan.FromSeconds(4), cts.Token); } catch (OperationCanceledException) { return; }
            if (_ridesStale && IsRidesShowing && _ridesMap != null) { _ridesStale = false; await _ridesMap.LoadAsync(); }
        }
    }
    private CancellationTokenSource? _ridesReload;

    /// <summary>Puts one ride in focus on the Rides map, with its day in the side panel.</summary>
    private void ShowRideInMap(Workout ride, IReadOnlyList<GeoPoint> points)
    {
        EnsureRidesMap();
        _ridesMap!.Focus(ride, points);
        View = MainView.Rides;
        var day = DateOnly.FromDateTime(ride.StartLocal);
        if (day < GridStart || day > GridEnd) ShowMonth(new DateOnly(day.Year, day.Month, 1));
        Select(day);
        RightTabIndex = 0;
    }

    /// <summary>Earlier (-1) or later (+1) ride with a GPS track than the one in focus (or the selected day).</summary>
    public void StepRide(int direction)
    {
        var rides = _store.Live
            .Where(w => !w.IsVirtual && (w.HasTrack || (w.HasGps && w.GarminActivityId != null && _garmin.HasKey)))
            .OrderBy(w => w.StartLocal)
            .ToList();
        if (rides.Count == 0) return;
        var from = _ridesMap?.Focused?.StartLocal ?? _selectedDate.ToDateTime(direction > 0 ? TimeOnly.MaxValue : TimeOnly.MinValue);
        var next = direction < 0 ? rides.LastOrDefault(w => w.StartLocal < from) : rides.FirstOrDefault(w => w.StartLocal > from);
        if (next == null)
        {
            StatusText = direction < 0 ? "That's your earliest ride with a GPS track." : "That's your latest ride with a GPS track.";
            return;
        }
        _ = ShowRideMapAsync(next);
    }

    /// <summary>Back to the calendar on that ride's day, with the day open in the side panel.</summary>
    public void GoToDay(Workout ride)
    {
        var day = DateOnly.FromDateTime(ride.StartLocal);
        View = MainView.Calendar;
        if (day < GridStart || day > GridEnd) ShowMonth(new DateOnly(day.Year, day.Month, 1));
        Select(day);
        RightTabIndex = 0;
    }
}
