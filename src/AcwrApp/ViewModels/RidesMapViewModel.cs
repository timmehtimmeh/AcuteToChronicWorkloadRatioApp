using System.Globalization;
using System.Reactive;
using AcwrApp.Controls;
using AcwrApp.Core;
using AcwrApp.Services.Maps;
using Avalonia.Media;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>
/// The Rides map: all your rides with GPS tracks on a street map. Click a line to see which ride it is (several close
/// together are colour-coded and listed). One ride can be in focus (Show map on a workout, or Show this ride): drawn in
/// blue, the others faint behind it, with Earlier / Later ride to step through them.
/// </summary>
public sealed class RidesMapViewModel : ReactiveObject
{
    private readonly MainWindowViewModel _host;
    private int _rangeIndex = 1;
    private bool _showOthers = true, _isLoading;
    private List<(Workout Ride, PickableTrack Track)> _all = new();
    private Workout? _focused;
    private IReadOnlyList<IReadOnlyList<GeoPoint>>? _focusTrack;
    private IReadOnlyList<PickedRide> _picks = Array.Empty<PickedRide>();
    private string _countText = "", _pickNote = "";

    /// <summary>Colours for rides a click picked: distinct from each other and from the faint orange.</summary>
    public static readonly Color[] PickColors =
    {
        Color.Parse("#1E78D7"), Color.Parse("#C026D3"), Color.Parse("#15803D"),
        Color.Parse("#7C3AED"), Color.Parse("#0E7490"), Color.Parse("#B91C1C"),
    };

    public RidesMapViewModel(MainWindowViewModel host, TileCache tiles)
    {
        _host = host;
        Tiles = tiles;
        ShowAllCommand = ReactiveCommand.Create(ShowAll);
        EarlierCommand = ReactiveCommand.Create(() => _host.StepRide(-1));
        LaterCommand = ReactiveCommand.Create(() => _host.StepRide(+1));
        ClearPicksCommand = ReactiveCommand.Create(() => SetPicks(Array.Empty<PickedRide>(), ""));
        GoToFocusedDayCommand = ReactiveCommand.Create(() => { if (_focused is { } f) _host.GoToDay(f); });
    }

    public TileCache Tiles { get; }

    // ---- Map style ----

    /// <summary>The looks after "Match system" in <see cref="StyleNames"/>.</summary>
    public static readonly MapStyle[] Styles = { MapStyle.Street, MapStyle.Light, MapStyle.Dark };
    public IReadOnlyList<string> StyleNames { get; } = new[] { "Match system (default)", "Street map", "Light", "Dark" };

    /// <summary>
    /// 0: light or dark to match the system's theme (the default, and how to go back to it); otherwise a look the
    /// user picked from <see cref="Styles"/>, remembered in the settings.
    /// </summary>
    public int StyleIndex
    {
        get => _host.Settings.RidesMapStyle is { } name && Enum.TryParse<MapStyle>(name, out var picked)
            && Array.IndexOf(Styles, picked) is var i and >= 0 ? i + 1 : 0;
        set
        {
            if (value == StyleIndex || value < 0 || value > Styles.Length) return;
            _host.Settings.RidesMapStyle = value == 0 ? null : Styles[value - 1].ToString();
            _host.SaveSettings();
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(MapStyle));
        }
    }

    public MapStyle MapStyle => StyleIndex is var i and > 0 ? Styles[i - 1]
        : Palette.IsDark ? MapStyle.Dark : MapStyle.Light;

    /// <summary>The system switched between light and dark: "Match system" follows it.</summary>
    public void OnThemeChanged()
    {
        if (StyleIndex == 0) this.RaisePropertyChanged(nameof(MapStyle));
    }

    // ---- Which rides ----

    public IReadOnlyList<string> RangeOptions { get; } = new[] { "Last 90 days", "Last 365 days", "All rides" };

    public int RangeIndex
    {
        get => _rangeIndex;
        set
        {
            if (value == _rangeIndex || value < 0) return;
            this.RaiseAndSetIfChanged(ref _rangeIndex, value);
            _ = LoadAsync();
        }
    }

    public bool IsLoading { get => _isLoading; private set => this.RaiseAndSetIfChanged(ref _isLoading, value); }

    /// <summary>"214 rides · click a line to see which ride it is".</summary>
    public string CountText { get => _countText; private set => this.RaiseAndSetIfChanged(ref _countText, value); }

    /// <summary>Where all the rides are mostly (to fit the map to when nothing is in focus).</summary>
    public GeoBounds? AllArea { get; private set; }

    /// <summary>Raised when the map should fit <see cref="AllArea"/> (after loading, or Show all rides).</summary>
    public event Action? FitAllRequested;

    /// <summary>Loads the rides' tracks (in the background) for the chosen period.</summary>
    public async Task LoadAsync()
    {
        IsLoading = true;
        CountText = "Loading your rides…";
        int range = _rangeIndex;
        var today = _host.TodayDate;
        var candidates = _host.LiveWorkouts
            .Where(w => w.HasTrack && !w.IsVirtual)
            .Where(w => range == 2 || DateOnly.FromDateTime(w.StartLocal) > today.AddDays(range == 0 ? -90 : -365))
            .OrderByDescending(w => w.StartLocal)
            .ToList();
        var loaded = await Task.Run(() => candidates
            .Select(w => (Ride: w, Track: _host.Tracks.Load(w.Id) is { Count: > 1 } pts ? PickableTrack.Of(w.Id, Track.Simplify(pts, 12)) : null))
            .Where(x => x.Track != null)
            .Select(x => (x.Ride, x.Track!))
            .ToList());
        if (range != _rangeIndex) return; // changed again meanwhile
        _all = loaded;
        AllArea = HeatmapSelection.DensestArea(_all.Select(x => x.Track.Points).ToList()) ?? HeatmapSelection.AllBounds(_all.Select(x => x.Track.Points).ToList());
        IsLoading = false;
        CountText = _all.Count == 0
            ? "No rides with GPS tracks in this period yet."
            : $"{_all.Count:#,0} ride{(_all.Count == 1 ? "" : "s")} · click a line to see which ride it is";
        SetPicks(Array.Empty<PickedRide>(), "");
        this.RaisePropertyChanged(nameof(FaintTracks));
        if (_focused == null) FitAllRequested?.Invoke();
    }

    // ---- The ride in focus ----

    public bool HasFocus => _focused != null;
    public bool NoFocus => _focused == null;
    public Workout? Focused => _focused;

    /// <summary>The focused ride's track (what the map fits to), or nothing.</summary>
    public IReadOnlyList<IReadOnlyList<GeoPoint>>? Tracks => _focusTrack;

    public string Title => _focused is { } r ? (r.Name.Length > 0 ? r.Name : r.TypeLabel) : "";
    public string Subtitle => _focused is { } r && _focusTrack is { Count: > 0 } t ? Details(r, t[0]) : "";
    public string FocusedDayText => _focused is { } r ? "Go to " + r.StartLocal.ToString("ddd MMM d", CultureInfo.CurrentCulture) : "";

    /// <summary>Puts <paramref name="ride"/> in focus.</summary>
    public void Focus(Workout ride, IReadOnlyList<GeoPoint> points)
    {
        _focused = ride;
        _focusTrack = new[] { points };
        SetPicks(Array.Empty<PickedRide>(), "");
        RaiseFocus();
    }

    /// <summary>Back to all rides, fitted to where you ride most.</summary>
    public void ShowAll()
    {
        _focused = null;
        _focusTrack = null;
        SetPicks(Array.Empty<PickedRide>(), "");
        RaiseFocus();
        FitAllRequested?.Invoke();
    }

    public ReactiveCommand<Unit, Unit> ShowAllCommand { get; }
    public ReactiveCommand<Unit, Unit> EarlierCommand { get; }
    public ReactiveCommand<Unit, Unit> LaterCommand { get; }
    public ReactiveCommand<Unit, Unit> GoToFocusedDayCommand { get; }

    /// <summary>With a ride in focus: show the others faintly behind it.</summary>
    public bool ShowOthers
    {
        get => _showOthers;
        set
        {
            this.RaiseAndSetIfChanged(ref _showOthers, value);
            this.RaisePropertyChanged(nameof(FaintTracks));
        }
    }

    /// <summary>The rides drawn faintly: all of them, or with a ride in focus, the others (unless switched off).</summary>
    public IReadOnlyList<IReadOnlyList<GeoPoint>>? FaintTracks =>
        _focused != null && !_showOthers ? null
        : _all.Where(x => x.Ride.Id != _focused?.Id).Select(x => x.Track.Points).ToList();

    private void RaiseFocus()
    {
        foreach (var p in new[] { nameof(HasFocus), nameof(NoFocus), nameof(Focused), nameof(Tracks), nameof(Title), nameof(Subtitle), nameof(FocusedDayText), nameof(FaintTracks) })
            this.RaisePropertyChanged(p);
    }

    // ---- Clicking a line ----

    /// <summary>The rides the last click picked (with their colours), closest first.</summary>
    public IReadOnlyList<PickedRide> Picks => _picks;
    public bool HasPicks => _picks.Count > 0;

    /// <summary>"3 rides pass here" / "No ride there", shown with the picks.</summary>
    public string PickNote { get => _pickNote; private set => this.RaiseAndSetIfChanged(ref _pickNote, value); }

    /// <summary>The picked rides, drawn on top in their colours.</summary>
    public IReadOnlyList<MapHighlight>? Highlights => _picks.Count == 0 ? null
        : _picks.Where(p => !p.IsFocused && p.IsColoured).Select(p => new MapHighlight(p.Points, p.Color)).ToList();

    public ReactiveCommand<Unit, Unit> ClearPicksCommand { get; }

    /// <summary>
    /// A click at <paramref name="at"/>: the rides whose lines pass within about 10 screen pixels of it, closest
    /// first. All of them are listed; the closest <see cref="PickColors"/>.Length are coloured on the map.
    /// </summary>
    public void PickAt(GeoPoint at, double metersPerPixel)
    {
        double tolerance = Math.Max(5, metersPerPixel * 10);
        var pool = _all.Select(x => x.Track).ToList();
        if (_focused != null && _focusTrack is { Count: > 0 } ft && PickableTrack.Of(_focused.Id, ft[0]) is { } focusPick)
            pool.Insert(0, focusPick);
        var hits = RidePicker.Near(at, tolerance, pool.DistinctBy(t => t.Id), int.MaxValue);
        if (hits.Count == 0)
        {
            SetPicks(Array.Empty<PickedRide>(), "");
            return;
        }
        var byId = _all.ToDictionary(x => x.Ride.Id);
        var picks = new List<PickedRide>();
        for (int i = 0; i < hits.Count; i++)
        {
            var id = hits[i].Id;
            Workout ride;
            IReadOnlyList<GeoPoint> points;
            if (_focused?.Id == id && _focusTrack is { Count: > 0 } f) { ride = _focused; points = f[0]; }
            else if (byId.TryGetValue(id, out var x)) { ride = x.Ride; points = x.Track.Points; }
            else continue;
            // Only the closest few get a colour (and a line on the map); the rest are listed with a plain ring.
            Color? color = picks.Count < PickColors.Length ? PickColors[picks.Count] : null;
            picks.Add(new PickedRide(ride, points, color, Details(ride, points), _focused?.Id == id,
                () => _ = _host.ShowRideMapAsync(ride), () => _host.GoToDay(ride)));
        }
        if (picks.Count == 0)
        {
            SetPicks(Array.Empty<PickedRide>(), "");
            return;
        }
        SetPicks(picks, picks.Count == 1 ? "This ride passes here"
            : picks.Count > PickColors.Length ? $"{picks.Count} rides pass here; the {PickColors.Length} closest are coloured"
            : $"{picks.Count} rides pass here, each in its own colour");
    }

    private void SetPicks(IReadOnlyList<PickedRide> picks, string note)
    {
        _picks = picks;
        PickNote = note;
        this.RaisePropertyChanged(nameof(Picks));
        this.RaisePropertyChanged(nameof(HasPicks));
        this.RaisePropertyChanged(nameof(Highlights));
    }

    /// <summary>"Thu Dec 3, 2026 · 08:00 · 2:36 · 61.0 km · 207 TSS · RPE 6".</summary>
    internal static string Details(Workout r, IReadOnlyList<GeoPoint> points)
    {
        var parts = new List<string>
        {
            r.StartLocal.ToString("ddd MMM d, yyyy", CultureInfo.CurrentCulture),
            r.StartLocal.ToString("t", CultureInfo.CurrentCulture),
            Format.Duration(r.DurationSeconds),
        };
        double km = r.DistanceMeters is { } d ? d / 1000 : Track.LengthMeters(points) / 1000;
        parts.Add($"{km:0.0} km");
        if (r.EffectiveTss is { } tss) parts.Add($"{tss:0} TSS");
        if (r.EffectiveRpe is { } rpe) parts.Add($"RPE {rpe}");
        return string.Join(" · ", parts);
    }
}

/// <summary>A ride a click on the map picked: its colour on the map, details, and where it can take you.</summary>
public sealed class PickedRide
{
    private static readonly IBrush PlainRing = new SolidColorBrush(Color.Parse("#9CA3AF"));

    /// <param name="color">Its colour on the map, or null for a ride listed but not coloured (beyond the closest few).</param>
    public PickedRide(Workout ride, IReadOnlyList<GeoPoint> points, Color? color, string details, bool isFocused, Action show, Action goToDay)
    {
        Ride = ride;
        Points = points;
        IsColoured = color.HasValue;
        Color = color ?? Colors.Transparent;
        Brush = color is { } c ? new SolidColorBrush(c) : Brushes.Transparent;
        RingBrush = color is { } c2 ? new SolidColorBrush(c2) : PlainRing;
        DotTip = IsColoured ? null : "Not coloured on the map (only the closest few are). Show this ride to see it.";
        Details = details;
        IsFocused = isFocused;
        Title = ride.Name.Length > 0 ? ride.Name : ride.TypeLabel;
        DayText = "Go to " + ride.StartLocal.ToString("ddd MMM d", CultureInfo.CurrentCulture);
        ShowCommand = ReactiveCommand.Create(show);
        GoToDayCommand = ReactiveCommand.Create(goToDay);
    }

    public Workout Ride { get; }
    public IReadOnlyList<GeoPoint> Points { get; }
    public Color Color { get; }
    public IBrush Brush { get; }
    public IBrush RingBrush { get; }
    public string? DotTip { get; }

    /// <summary>Coloured on the map (one of the closest few); otherwise only listed.</summary>
    public bool IsColoured { get; }
    public string Title { get; }
    public string Details { get; }
    public string DayText { get; }

    /// <summary>The ride already in focus (no "Show this ride").</summary>
    public bool IsFocused { get; }
    public bool CanShow => !IsFocused;

    public ReactiveCommand<Unit, Unit> ShowCommand { get; }
    public ReactiveCommand<Unit, Unit> GoToDayCommand { get; }
}
