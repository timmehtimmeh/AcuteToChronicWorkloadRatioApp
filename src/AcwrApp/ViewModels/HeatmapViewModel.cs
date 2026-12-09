using System.Reactive;
using AcwrApp.Core;
using AcwrApp.Services.Maps;
using Avalonia.Media.Imaging;
using ReactiveUI;

namespace AcwrApp.ViewModels;

/// <summary>The heatmap export window: what to include, how it looks, preview and export.</summary>
public sealed class HeatmapViewModel : ReactiveObject
{
    private static readonly HeatmapRange[] Ranges =
        { HeatmapRange.Last30Days, HeatmapRange.Last90Days, HeatmapRange.Last365Days, HeatmapRange.Last50Rides, HeatmapRange.Last200Rides, HeatmapRange.All };
    private static readonly MapStyle[] Styles = { MapStyle.Dark, MapStyle.Light, MapStyle.Street, MapStyle.Black, MapStyle.Transparent };
    private static readonly (int W, int H)[] Sizes = { (1920, 1080), (3840, 2160), (2048, 2048), (1290, 2796) };

    private readonly MainWindowViewModel _host;
    private int _rangeIndex = 2, _activityIndex, _areaIndex, _styleIndex, _colorIndex, _sizeIndex;
    private bool _showCaption = true;
    private Bitmap? _preview;
    private string _status = "";
    private bool _isBusy;

    public HeatmapViewModel(MainWindowViewModel host)
    {
        _host = host;
        var idle = this.WhenAnyValue(x => x.IsBusy, b => !b);
        PreviewCommand = ReactiveCommand.CreateFromTask(PreviewAsync, idle);
        DownloadCommand = ReactiveCommand.CreateFromTask(async () => { await _host.FetchDetailsAsync(); RefreshCounts(); }, idle);
        _host.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.DetailsStatus)) this.RaisePropertyChanged(nameof(MissingText));
        };
        RefreshCounts();
    }

    // ---- Options (pull-downs) ----

    public IReadOnlyList<string> RangeOptions { get; } = new[] { "Last 30 days", "Last 90 days", "Last 365 days", "Last 50 rides", "Last 200 rides", "All rides" };
    public IReadOnlyList<string> ActivityOptions { get; } = new[] { "Rides only", "All activities with GPS" };
    public IReadOnlyList<string> AreaOptions { get; } = new[] { "Where I ride most", "Fit every ride", "Same area as the ride map" };
    public IReadOnlyList<string> StyleOptions { get; } = new[] { "Dark map", "Light map", "Street map (OpenStreetMap)", "Black, no map", "Transparent, no map" };
    public IReadOnlyList<string> ColorOptions { get; } = HeatPalette.All.Select(p => p.Name).ToList();
    public IReadOnlyList<string> SizeOptions { get; } = new[] { "1920 × 1080 (HD)", "3840 × 2160 (4K)", "2048 × 2048 (square)", "1290 × 2796 (phone)" };

    public int RangeIndex { get => _rangeIndex; set { this.RaiseAndSetIfChanged(ref _rangeIndex, value); RefreshCounts(); } }
    public int ActivityIndex { get => _activityIndex; set { this.RaiseAndSetIfChanged(ref _activityIndex, value); RefreshCounts(); } }
    public int AreaIndex { get => _areaIndex; set { this.RaiseAndSetIfChanged(ref _areaIndex, value); this.RaisePropertyChanged(nameof(AreaNote)); } }
    public int StyleIndex { get => _styleIndex; set => this.RaiseAndSetIfChanged(ref _styleIndex, value); }
    public int ColorIndex { get => _colorIndex; set => this.RaiseAndSetIfChanged(ref _colorIndex, value); }
    public int SizeIndex { get => _sizeIndex; set => this.RaiseAndSetIfChanged(ref _sizeIndex, value); }
    public bool ShowCaption { get => _showCaption; set => this.RaiseAndSetIfChanged(ref _showCaption, value); }

    public string AreaNote => AreaIndex == 2 && _host.LastMapView is null
        ? "Open a ride on the map first (Show map on a ride); until then this uses where you ride most."
        : "";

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

    public void RefreshCounts()
    {
        _count = Pick(Ranges[_rangeIndex]).Count;
        _missing = ActivityDetailFetcher.TrackCandidates(_host.LiveWorkouts).Count;
        this.RaisePropertyChanged(nameof(CountText));
        this.RaisePropertyChanged(nameof(MissingText));
        this.RaisePropertyChanged(nameof(HasMissing));
    }

    private List<Workout> Pick(HeatmapRange range) =>
        HeatmapSelection.Pick(_host.LiveWorkouts, range, ridesOnly: _activityIndex == 0, _host.TodayDate);

    // ---- Preview and export ----

    public Bitmap? Preview { get => _preview; private set { var old = _preview; this.RaiseAndSetIfChanged(ref _preview, value); old?.Dispose(); this.RaisePropertyChanged(nameof(HasPreview)); } }
    public bool HasPreview => Preview != null;
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }
    public bool IsBusy { get => _isBusy; private set => this.RaiseAndSetIfChanged(ref _isBusy, value); }

    public ReactiveCommand<Unit, Unit> PreviewCommand { get; }
    public ReactiveCommand<Unit, Unit> DownloadCommand { get; }

    public string SuggestedFileName(bool all) =>
        $"heatmap-{(all ? "all-rides" : RangeOptions[_rangeIndex].ToLowerInvariant().Replace(' ', '-'))}-{_host.TodayDate:yyyy-MM-dd}.png";

    private async Task PreviewAsync()
    {
        var png = await RenderAsync(all: false, previewScale: true);
        if (png != null) Preview = new Bitmap(new MemoryStream(png));
    }

    /// <summary>Renders and saves to <paramref name="path"/>. <paramref name="all"/>: every ride, fitted to all of them.</summary>
    public async Task ExportAsync(string path, bool all)
    {
        var png = await RenderAsync(all, previewScale: false);
        if (png == null) return;
        await File.WriteAllBytesAsync(path, png);
        Status = $"Saved {Path.GetFileName(path)}.";
        Preview = new Bitmap(new MemoryStream(png));
    }

    private async Task<byte[]?> RenderAsync(bool all, bool previewScale)
    {
        var range = all ? HeatmapRange.All : Ranges[_rangeIndex];
        var picked = Pick(range);
        if (picked.Count == 0)
        {
            Status = "There are no activities with GPS tracks to draw. Sync with Garmin or import FIT files first.";
            return null;
        }

        IsBusy = true;
        try
        {
            Status = $"Loading {picked.Count:#,0} tracks…";
            var tracks = await Task.Run(() => picked
                .Select(w => (IReadOnlyList<GeoPoint>?)_host.Tracks.Load(w.Id))
                .Where(t => t is { Count: > 1 })
                .Select(t => t!)
                .ToList());

            GeoBounds? area = all || _areaIndex == 1 ? HeatmapSelection.AllBounds(tracks)
                : _areaIndex == 2 && _host.LastMapView is { } view ? view
                : HeatmapSelection.DensestArea(tracks);
            if (area is not { } bounds)
            {
                Status = "Couldn't work out an area to show.";
                return null;
            }

            var (w, h) = Sizes[_sizeIndex];
            if (previewScale)
            {
                double f = Math.Min(1, 960.0 / Math.Max(w, h));
                (w, h) = ((int)(w * f), (int)(h * f));
            }
            var caption = _showCaption ? HeatmapSelection.Caption(picked, _activityIndex == 0) : "";
            var opts = new HeatmapOptions(w, h, Styles[_styleIndex], HeatPalette.All[_colorIndex], bounds, caption);
            var progress = new Progress<string>(s => Status = s);
            using var bmp = await HeatmapRenderer.RenderAsync(tracks, opts, _host.MapTiles, progress, CancellationToken.None);
            var png = await Task.Run(() => HeatmapRenderer.EncodePng(bmp));
            Status = previewScale ? $"Preview of {HeatmapSelection.Caption(picked, _activityIndex == 0)}" : "";
            if (TileCache.HasTiles(opts.Style) && _host.MapTiles.LastError is { } err)
                Status += (Status.Length > 0 ? "\n" : "") + $"Some of the map couldn't be downloaded ({err}), so parts may be blank.";
            return png;
        }
        catch (Exception ex)
        {
            Status = "Couldn't draw the heatmap: " + ex.Message;
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
