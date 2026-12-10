using System.ComponentModel;
using System.Reactive;
using System.Reactive.Linq;
using AcwrApp.Core;
using AcwrApp.Services.Maps;
using Avalonia.Media.Imaging;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>
/// The heatmap export window: what to include, how it looks, and export. The preview draws as soon as the window
/// opens, redraws when an option changes, and refreshes every few seconds while tracks are downloading.
/// </summary>
public sealed class HeatmapViewModel : ReactiveObject
{
    private static readonly HeatmapRange[] Ranges =
    {
        HeatmapRange.Last30Days, HeatmapRange.Last90Days, HeatmapRange.Last365Days, HeatmapRange.ThisYear,
        HeatmapRange.Year, HeatmapRange.Last50Rides, HeatmapRange.Last200Rides, HeatmapRange.All,
    };
    private static readonly MapStyle[] Styles = { MapStyle.Dark, MapStyle.Light, MapStyle.Street, MapStyle.Black, MapStyle.Transparent };
    private static readonly (int W, int H)[] Sizes = { (1920, 1080), (3840, 2160), (2048, 2048), (1290, 2796) };

    /// <summary>Wait after an option changes before redrawing, so flicking through a list draws once.</summary>
    private static readonly TimeSpan OptionDelay = TimeSpan.FromMilliseconds(300);
    /// <summary>At most one redraw this often while tracks are arriving.</summary>
    private static readonly TimeSpan DownloadRefresh = TimeSpan.FromSeconds(3);

    private readonly MainWindowViewModel _host;
    private readonly Dictionary<string, IReadOnlyList<GeoPoint>?> _trackCache = new();
    private int _rangeIndex = 2, _activityIndex, _areaIndex, _styleIndex, _colorIndex, _sizeIndex;
    private bool _showCaption = true;
    private Bitmap? _preview;
    private string _status = "", _previewNote = "";
    private bool _isBusy, _isUpdating, _isDownloading;

    public HeatmapViewModel(MainWindowViewModel host)
    {
        _host = host;
        _year = host.TodayDate.Year - 1;
        var canDownload = this.WhenAnyValue(x => x.IsBusy, x => x.IsDownloading, (busy, dl) => !busy && !dl);
        DownloadCommand = ReactiveCommand.CreateFromTask(() => _host.FetchDetailsAsync(), canDownload);
        BackToRidesCommand = ReactiveCommand.Create(() => { AreaIndex = 0; });
        var canDownloadYear = this.WhenAnyValue(x => x.IsBusy, x => x.IsDownloading, x => x.IsDownloadingYear,
            (busy, dl, year) => !busy && !dl && !year);
        DownloadYearCommand = ReactiveCommand.CreateFromTask(DownloadYearAsync, canDownloadYear);
        _isDownloading = _host.Power.IsFetching;
        _host.PropertyChanged += OnHostChanged;
        _host.Power.PropertyChanged += OnPowerChanged;
        _host.TracksChanged += OnTracksChanged;
        RefreshCounts();
        SchedulePreview(TimeSpan.Zero);
    }

    /// <summary>Stops listening to the main window (call when the window closes).</summary>
    public void Detach()
    {
        _host.PropertyChanged -= OnHostChanged;
        _host.Power.PropertyChanged -= OnPowerChanged;
        _host.TracksChanged -= OnTracksChanged;
        _scheduled?.Cancel();
    }

    private void OnHostChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.DetailsStatus))
        {
            this.RaisePropertyChanged(nameof(MissingText));
            this.RaisePropertyChanged(nameof(HasMissing));
        }
    }

    private void OnPowerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PowerViewModel.IsFetching)) IsDownloading = _host.Power.IsFetching;
    }

    private void OnTracksChanged()
    {
        RefreshCounts();
        // Throttled, not debounced: tracks keep arriving, and the preview should keep up rather than wait for the end.
        // With thousands of rides a redraw takes longer, so leave at least twice that between redraws.
        var gap = _lastDrawTime * 2 > DownloadRefresh ? _lastDrawTime * 2 : DownloadRefresh;
        SchedulePreview(gap, restart: false);
    }

    // ---- Options (pull-downs) ----

    public IReadOnlyList<string> RangeOptions { get; } =
        new[] { "Last 30 days", "Last 90 days", "Last 365 days", "This year", "Select a year…", "Last 50 rides", "Last 200 rides", "All rides" };

    private int _year;

    /// <summary>The year for "Select a year…" (last year to start with).</summary>
    public decimal? Year
    {
        get => _year;
        set
        {
            if (value is not { } v || v < 1980 || v > _host.TodayDate.Year) return;
            if (!Set(ref _year, (int)v)) return;
            RefreshCounts();
            YearStatus = "";
            this.RaisePropertyChanged(nameof(DownloadYearText));
        }
    }

    public int MaxYear => _host.TodayDate.Year;

    // ---- Downloading a year from Garmin ----

    private bool _isDownloadingYear;
    private string _yearStatus = "";

    public ReactiveCommand<Unit, Unit> DownloadYearCommand { get; }
    public bool CanDownloadYears => _host.HasGarminKeyForDownloads;
    public string DownloadYearText => $"Download {_year} from Garmin";
    public bool IsDownloadingYear { get => _isDownloadingYear; private set => this.RaiseAndSetIfChanged(ref _isDownloadingYear, value); }

    /// <summary>What the last year download found, or empty.</summary>
    public string YearStatus
    {
        get => _yearStatus;
        private set
        {
            this.RaiseAndSetIfChanged(ref _yearStatus, value);
            this.RaisePropertyChanged(nameof(HasYearStatus));
        }
    }

    public bool HasYearStatus => YearStatus.Length > 0;

    private async Task DownloadYearAsync()
    {
        int year = _year;
        IsDownloadingYear = true;
        YearStatus = $"Asking Garmin for your activities from {year}…";
        try
        {
            var result = await _host.DownloadYearAsync(year);
            YearStatus = result switch
            {
                null => _host.StatusText,
                { Found: 0 } => $"Garmin has no activities from {year} for you.",
                var (found, added) => $"Found {found} activities from {year} ({added} new). Their GPS tracks are downloading; the preview fills in as they arrive.",
            };
            RefreshCounts();
            SchedulePreview(TimeSpan.Zero);
        }
        finally
        {
            IsDownloadingYear = false;
        }
    }
    public bool IsYearRange => Ranges[_rangeIndex] == HeatmapRange.Year;
    public IReadOnlyList<string> ActivityOptions { get; } = new[] { "Rides only", "All activities with GPS" };
    public IReadOnlyList<string> AreaOptions { get; } = new[] { "Where I ride most", "Fit every ride", "Same area as the ride map", "As shown in the preview" };

    private const int CustomArea = 3;
    private GeoBounds? _customArea;
    private GeoBounds? _previewArea;

    /// <summary>The part of the world the preview picture covers, edge to edge.</summary>
    public GeoBounds? PreviewArea { get => _previewArea; private set => this.RaiseAndSetIfChanged(ref _previewArea, value); }

    /// <summary>
    /// You've panned or zoomed the preview: that view becomes the map area (for the preview and the export) and the
    /// preview is redrawn sharp for it.
    /// </summary>
    public void OnPreviewMoved(GeoBounds view)
    {
        _customArea = view;
        if (_areaIndex != CustomArea)
        {
            _areaIndex = CustomArea;
            this.RaisePropertyChanged(nameof(AreaIndex));
            this.RaisePropertyChanged(nameof(AreaNote));
        }
        SchedulePreview(TimeSpan.Zero);
    }
    public IReadOnlyList<string> StyleOptions { get; } = new[] { "Dark map", "Light map", "Street map (OpenStreetMap)", "Black, no map", "Transparent, no map" };
    public IReadOnlyList<string> ColorOptions { get; } = HeatPalette.All.Select(p => p.Name).ToList();
    public IReadOnlyList<string> SizeOptions { get; } = new[] { "1920 × 1080 (HD)", "3840 × 2160 (4K)", "2048 × 2048 (square)", "1290 × 2796 (phone)" };

    public int RangeIndex
    {
        get => _rangeIndex;
        set
        {
            if (!Set(ref _rangeIndex, value)) return;
            this.RaisePropertyChanged(nameof(IsYearRange));
            RefreshCounts();
        }
    }
    public int ActivityIndex { get => _activityIndex; set { if (Set(ref _activityIndex, value)) RefreshCounts(); } }

    private bool _includeVirtual;

    /// <summary>Include virtual rides (Zwift, MyWhoosh…). Off to start with: their tracks are of the game's map.</summary>
    public bool IncludeVirtual { get => _includeVirtual; set { if (Set(ref _includeVirtual, value)) RefreshCounts(); } }
    public int AreaIndex { get => _areaIndex; set { if (Set(ref _areaIndex, value)) this.RaisePropertyChanged(nameof(AreaNote)); } }
    public int StyleIndex { get => _styleIndex; set => Set(ref _styleIndex, value); }
    public int ColorIndex { get => _colorIndex; set => Set(ref _colorIndex, value); }
    public int SizeIndex { get => _sizeIndex; set => Set(ref _sizeIndex, value); }
    public bool ShowCaption { get => _showCaption; set => Set(ref _showCaption, value); }

    public IReadOnlyList<string> DistanceUnitOptions { get; } = new[] { "km", "miles" };

    /// <summary>The caption's distance in km (0) or miles (1); remembered.</summary>
    public int DistanceUnitIndex
    {
        get => _host.Settings.DistanceInMiles ? 1 : 0;
        set
        {
            bool miles = value == 1;
            if (miles == _host.Settings.DistanceInMiles) return;
            _host.Settings.DistanceInMiles = miles;
            _host.SaveSettings();
            this.RaisePropertyChanged();
            SchedulePreview(OptionDelay);
        }
    }

    private string _titleText = "";
    private int _captionColorIndex;
    private Avalonia.Media.Color _customCaptionColor = Avalonia.Media.Color.Parse("#FF8A00");
    private const int CustomColor = 4;

    /// <summary>Your own line of text, drawn larger above the caption (e.g. "2026 on the bike").</summary>
    public string TitleText { get => _titleText; set => Set(ref _titleText, value ?? ""); }

    public IReadOnlyList<string> CaptionColorOptions { get; } =
        new[] { "Automatic (to suit the map)", "White", "Black", "Heat colour", "Custom…" };

    public int CaptionColorIndex
    {
        get => _captionColorIndex;
        set { if (Set(ref _captionColorIndex, value)) this.RaisePropertyChanged(nameof(IsCustomCaptionColor)); }
    }

    public bool IsCustomCaptionColor => CaptionColorIndex == CustomColor;

    public Avalonia.Media.Color CustomCaptionColor { get => _customCaptionColor; set => Set(ref _customCaptionColor, value); }

    private SkiaSharp.SKColor? CaptionColor => _captionColorIndex switch
    {
        1 => SkiaSharp.SKColors.White,
        2 => new SkiaSharp.SKColor(0x11, 0x14, 0x18),
        3 => HeatPalette.All[_colorIndex].At(0.7),
        CustomColor => new SkiaSharp.SKColor(_customCaptionColor.R, _customCaptionColor.G, _customCaptionColor.B),
        _ => null,
    };

    /// <summary>Sets an option and redraws the preview shortly after.</summary>
    private bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        this.RaisePropertyChanged(name);
        SchedulePreview(OptionDelay);
        return true;
    }

    public string AreaNote => AreaIndex switch
    {
        2 when _host.LastMapView is null => "Open a ride on the map first (Show map on a ride); until then this uses where you ride most.",
        CustomArea when _customArea is null => "Drag the preview to move the map and scroll to zoom; Export saves what's in the frame.",
        _ => "",
    };

    // ---- What's included ----

    private int _count;
    private int _missing;

    public string CountText => _count switch
    {
        0 => "No activities with a GPS track in this range yet.",
        1 => "1 activity with a GPS track.",
        _ => $"{_count:#,0} activities with GPS tracks.",
    };

    public string MissingText => _host.DetailsStatus.Length > 0 ? _host.DetailsStatus
        : _missing == 0 ? ""
        : $"{_missing:#,0} synced activities with GPS haven't had their tracks downloaded from Garmin yet.";

    public bool HasMissing => _missing > 0 || _host.DetailsStatus.Length > 0;

    public bool IsDownloading { get => _isDownloading; private set => this.RaiseAndSetIfChanged(ref _isDownloading, value); }

    public void RefreshCounts()
    {
        _count = Pick(Ranges[_rangeIndex]).Count;
        _missing = ActivityDetailFetcher.TrackCandidates(_host.LiveWorkouts).Count;
        this.RaisePropertyChanged(nameof(CountText));
        this.RaisePropertyChanged(nameof(MissingText));
        this.RaisePropertyChanged(nameof(HasMissing));
    }

    private List<Workout> Pick(HeatmapRange range) =>
        HeatmapSelection.Pick(_host.LiveWorkouts, range, ridesOnly: _activityIndex == 0, _host.TodayDate, _year, _includeVirtual);

    // ---- Preview ----

    public Bitmap? Preview
    {
        get => _preview;
        private set
        {
            var old = _preview;
            this.RaiseAndSetIfChanged(ref _preview, value);
            if (!ReferenceEquals(old, value)) old?.Dispose();
            this.RaisePropertyChanged(nameof(HasPreview));
        }
    }

    public bool HasPreview => Preview != null;

    /// <summary>The closest zoom the preview picture can be drawn at (in its own pixels); the preview control doesn't
    /// let you zoom in past it.</summary>
    public double PreviewMaxZoom { get => _previewMaxZoom; private set => this.RaiseAndSetIfChanged(ref _previewMaxZoom, value); }
    private double _previewMaxZoom = HeatmapRenderer.MaxZoom;

    /// <summary>The preview has been panned or zoomed to where none of the rides are (open sea, say).</summary>
    public bool NoRidesInView { get => _noRidesInView; private set => this.RaiseAndSetIfChanged(ref _noRidesInView, value); }
    private bool _noRidesInView;

    /// <summary>Back from an empty view: the map area goes to where you ride most.</summary>
    public ReactiveCommand<Unit, Unit> BackToRidesCommand { get; }

    /// <summary>True while the preview is being redrawn (the old one stays up meanwhile).</summary>
    public bool IsUpdating { get => _isUpdating; private set => this.RaiseAndSetIfChanged(ref _isUpdating, value); }

    /// <summary>What the preview shows, or why there isn't one.</summary>
    public string PreviewNote { get => _previewNote; private set => this.RaiseAndSetIfChanged(ref _previewNote, value); }

    public string PreviewPlaceholder => IsUpdating ? "Drawing the preview…" : PreviewNote;

    private CancellationTokenSource? _scheduled;
    private bool _drawing, _drawAgain;
    private bool _isActive = true, _stale;

    /// <summary>
    /// Whether the heatmap is on screen (the main window's Map view). While it isn't, changes that would redraw the
    /// preview are only noted, and it redraws once when it's shown again.
    /// </summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value) return;
            _isActive = value;
            if (!value) _scheduled?.Cancel();
            else if (_stale) { _stale = false; SchedulePreview(TimeSpan.Zero); }
        }
    }
    private TimeSpan _lastDrawTime;

    /// <summary>
    /// Redraws the preview after <paramref name="delay"/>. With <paramref name="restart"/> a newer request pushes an
    /// older one back (debounce); without, a request that's already waiting stands (throttle).
    /// </summary>
    private void SchedulePreview(TimeSpan delay, bool restart = true)
    {
        if (!_isActive) { _stale = true; return; } // hidden: redraw once when shown again
        if (_scheduled is { IsCancellationRequested: false } && !restart) return;
        _scheduled?.Cancel();
        var cts = _scheduled = new CancellationTokenSource();
        _ = Later();

        async Task Later()
        {
            try { if (delay > TimeSpan.Zero) await Task.Delay(delay, cts.Token); }
            catch (OperationCanceledException) { return; }
            if (cts.IsCancellationRequested) return;
            cts.Cancel(); // done waiting: lets the next request schedule itself
            await RedrawPreviewAsync();
        }
    }

    /// <summary>One drawing at a time; a request that comes in meanwhile draws once more at the end.</summary>
    private async Task RedrawPreviewAsync()
    {
        if (_drawing) { _drawAgain = true; return; }
        _drawing = true;
        IsUpdating = true;
        this.RaisePropertyChanged(nameof(PreviewPlaceholder));
        try
        {
            do
            {
                _drawAgain = false;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var result = await RenderAsync(all: false, preview: true);
                _lastDrawTime = clock.Elapsed;
                if (result.Png != null)
                {
                    PreviewMaxZoom = result.MaxZoom;
                    Preview = new Bitmap(new MemoryStream(result.Png));
                    PreviewArea = result.Area;
                }
                else Preview = null;
                PreviewNote = result.Note;
                NoRidesInView = result.Png != null && result.TracksDrawn == 0;
            }
            while (_drawAgain);
        }
        finally
        {
            _drawing = false;
            IsUpdating = false;
            this.RaisePropertyChanged(nameof(PreviewPlaceholder));
        }
    }

    // ---- Export ----

    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }
    public bool IsBusy { get => _isBusy; private set => this.RaiseAndSetIfChanged(ref _isBusy, value); }

    public ReactiveCommand<Unit, Unit> DownloadCommand { get; }

    public string SuggestedFileName(bool all) =>
        $"heatmap-{(all ? "all-rides" : Ranges[_rangeIndex] switch
        {
            HeatmapRange.ThisYear => _host.TodayDate.Year.ToString(),
            HeatmapRange.Year => _year.ToString(),
            _ => RangeOptions[_rangeIndex].ToLowerInvariant().Replace(' ', '-'),
        })}-{_host.TodayDate:yyyy-MM-dd}.png";

    /// <summary>Renders full size and saves to <paramref name="path"/>. <paramref name="all"/>: every ride, fitted to all of them.</summary>
    public async Task ExportAsync(string path, bool all)
    {
        IsBusy = true;
        try
        {
            var result = await RenderAsync(all, preview: false);
            if (result.Png == null)
            {
                Status = result.Note;
                return;
            }
            await File.WriteAllBytesAsync(path, result.Png);
            Status = $"Saved {Path.GetFileName(path)}." + (result.Warning is { } w ? "\n" + w : "");
        }
        catch (Exception ex)
        {
            Status = "Couldn't save the heatmap: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private sealed record RenderResult(byte[]? Png, string Note, string? Warning = null, GeoBounds? Area = null,
        int TracksDrawn = -1, double MaxZoom = HeatmapRenderer.MaxZoom);

    private async Task<RenderResult> RenderAsync(bool all, bool preview)
    {
        var range = all ? HeatmapRange.All : Ranges[_rangeIndex];
        var picked = Pick(range);
        if (picked.Count == 0)
        {
            bool anyAtAll = Pick(HeatmapRange.All).Count > 0;
            string when = range switch
            {
                HeatmapRange.Year => $"in {_year}",
                HeatmapRange.ThisYear => $"in {_host.TodayDate.Year}",
                _ => "in this range",
            };
            return new(null, IsDownloading ? "No tracks in this range yet. The preview will fill in as they download."
                : !anyAtAll ? "There are no activities with GPS tracks to draw. Sync with Garmin or import FIT files first."
                : range == HeatmapRange.Year
                    ? $"No activities with GPS tracks {when}. If you rode then, raise \"First sync fetches the last … days\" in Settings → Garmin, press \"Fetch everything again on the next sync\" and sync."
                    : $"No activities with GPS tracks {when}.");
        }

        try
        {
            if (!preview) Status = $"Loading {picked.Count:#,0} tracks…";
            var ids = picked.Select(w => w.Id).ToList();
            var tracks = await Task.Run(() => ids.Select(LoadTrack).Where(t => t is { Count: > 1 }).Select(t => t!).ToList());

            bool custom = !all && _areaIndex == CustomArea && _customArea is not null;
            GeoBounds? area = all || _areaIndex == 1 ? HeatmapSelection.AllBounds(tracks)
                : custom ? _customArea
                : _areaIndex == 2 && _host.LastMapView is { } view ? view
                : HeatmapSelection.DensestArea(tracks);
            if (area is not { } bounds) return new(null, "Couldn't work out an area to show.");

            var (w, h) = Sizes[_sizeIndex];
            double maxZoom = HeatmapRenderer.MaxZoom;
            if (preview)
            {
                double f = Math.Min(1, 960.0 / Math.Max(w, h));
                (w, h) = ((int)(w * f), (int)(h * f));
                // The preview is the export scaled down: it mustn't zoom in further than the export can.
                maxZoom += Math.Log2(f);
            }
            var caption = HeatmapSelection.Caption(picked, _activityIndex == 0, _host.Settings.DistanceInMiles);
            // A panned/zoomed view is shown exactly, edge to edge; the others get a small border.
            var opts = new HeatmapOptions(w, h, Styles[_styleIndex], HeatPalette.All[_colorIndex], bounds, _showCaption ? caption : "",
                Margin: custom ? 1.0 : 0.96, CaptionColor: CaptionColor, Title: _titleText, MaxZoom: maxZoom);
            var drawn = new System.Runtime.CompilerServices.StrongBox<int>();
            IProgress<string>? progress = preview ? null : new Progress<string>(s => Status = s);
            using var bmp = await HeatmapRenderer.RenderAsync(tracks, opts, _host.MapTiles, progress, CancellationToken.None, drawn);
            var png = await Task.Run(() => HeatmapRenderer.EncodePng(bmp));

            string? warning = TileCache.HasTiles(opts.Style) && _host.MapTiles.LastError is { } err
                ? $"Some of the map couldn't be downloaded ({err}), so parts may be blank."
                : null;
            if (!preview) Status = "";
            return new(png, warning ?? "", warning, HeatmapRenderer.ImageBounds(opts), drawn.Value, maxZoom);
        }
        catch (Exception ex)
        {
            return new(null, "Couldn't draw the heatmap: " + ex.Message);
        }
    }

    /// <summary>Tracks don't change once saved, so each is read from disk once per window.</summary>
    private IReadOnlyList<GeoPoint>? LoadTrack(string id)
    {
        lock (_trackCache)
            if (_trackCache.TryGetValue(id, out var cached) && cached != null) return cached;
        var t = _host.Tracks.Load(id);
        lock (_trackCache) _trackCache[id] = t;
        return t;
    }
}
