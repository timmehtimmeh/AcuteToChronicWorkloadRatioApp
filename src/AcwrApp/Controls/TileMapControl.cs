using System.Globalization;
using AcwrApp.Core;
using AcwrApp.Services.Maps;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace AcwrApp.Controls;

/// <summary>
/// A slippy map: map tiles with one or more GPS tracks on top. Drag to pan, scroll or double-click to zoom. Zooms to
/// fit whenever the tracks change.
/// </summary>
public sealed class TileMapControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<IReadOnlyList<GeoPoint>>?> TracksProperty =
        AvaloniaProperty.Register<TileMapControl, IReadOnlyList<IReadOnlyList<GeoPoint>>?>(nameof(Tracks));
    public static readonly StyledProperty<MapStyle> MapStyleProperty =
        AvaloniaProperty.Register<TileMapControl, MapStyle>(nameof(MapStyle), MapStyle.Street);
    public static readonly StyledProperty<TileCache?> TilesProperty =
        AvaloniaProperty.Register<TileMapControl, TileCache?>(nameof(Tiles));
    public static readonly StyledProperty<Color> TrackColorProperty =
        AvaloniaProperty.Register<TileMapControl, Color>(nameof(TrackColor), Color.Parse("#E5484D"));

    public IReadOnlyList<IReadOnlyList<GeoPoint>>? Tracks { get => GetValue(TracksProperty); set => SetValue(TracksProperty, value); }

    public static readonly StyledProperty<IReadOnlyList<IReadOnlyList<GeoPoint>>?> FaintTracksProperty =
        AvaloniaProperty.Register<TileMapControl, IReadOnlyList<IReadOnlyList<GeoPoint>>?>(nameof(FaintTracks));

    /// <summary>Other rides, drawn thin and faint under <see cref="Tracks"/> (not fitted to).</summary>
    public IReadOnlyList<IReadOnlyList<GeoPoint>>? FaintTracks { get => GetValue(FaintTracksProperty); set => SetValue(FaintTracksProperty, value); }

    public static readonly StyledProperty<IReadOnlyList<MapHighlight>?> HighlightsProperty =
        AvaloniaProperty.Register<TileMapControl, IReadOnlyList<MapHighlight>?>(nameof(Highlights));

    /// <summary>Rides drawn on top in their own colours (the ones a click picked).</summary>
    public IReadOnlyList<MapHighlight>? Highlights { get => GetValue(HighlightsProperty); set => SetValue(HighlightsProperty, value); }

    /// <summary>
    /// A click on the map (not a drag): where, and how many metres one screen pixel covers there (for "near the
    /// click").
    /// </summary>
    public event Action<GeoPoint, double>? MapClicked;

    private List<GeoBounds?>? _faintBoxes; // each faint track's box, to skip the ones off screen
    public MapStyle MapStyle { get => GetValue(MapStyleProperty); set => SetValue(MapStyleProperty, value); }
    public TileCache? Tiles { get => GetValue(TilesProperty); set => SetValue(TilesProperty, value); }
    public Color TrackColor { get => GetValue(TrackColorProperty); set => SetValue(TrackColorProperty, value); }

    private double _lat = 32.74, _lon = -117.14, _zoom = 11; // San Diego until there's a track
    private Point? _dragStart, _pressAt;
    private (double Lat, double Lon) _dragCenter;
    private readonly Dictionary<string, Bitmap?> _bitmaps = new();
    private readonly HashSet<string> _loading = new();

    static TileMapControl()
    {
        AffectsRender<TileMapControl>(FaintTracksProperty, HighlightsProperty, TracksProperty, MapStyleProperty, TrackColorProperty);
    }

    public TileMapControl()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    /// <summary>The area on screen now (used by the heatmap's "same area as the ride map").</summary>
    public GeoBounds ViewBounds
    {
        get
        {
            double cx = WebMercator.X(_lon, _zoom), cy = WebMercator.Y(_lat, _zoom);
            double hw = Bounds.Width / 2, hh = Bounds.Height / 2;
            return new GeoBounds(WebMercator.Lat(cy + hh, _zoom), WebMercator.Lon(cx - hw, _zoom),
                WebMercator.Lat(cy - hh, _zoom), WebMercator.Lon(cx + hw, _zoom));
        }
    }

    public event Action? ViewChanged;

    public void ZoomBy(double delta, Point? about = null)
    {
        var at = about ?? Bounds.Center;
        // Keep the point under the cursor fixed while zooming.
        double cx = WebMercator.X(_lon, _zoom), cy = WebMercator.Y(_lat, _zoom);
        double px = cx + (at.X - Bounds.Width / 2), py = cy + (at.Y - Bounds.Height / 2);
        double lonAt = WebMercator.Lon(px, _zoom), latAt = WebMercator.Lat(py, _zoom);
        _zoom = Math.Clamp(_zoom + delta, 2, TileCache.MaxZoom);
        double nx = WebMercator.X(lonAt, _zoom) - (at.X - Bounds.Width / 2);
        double ny = WebMercator.Y(latAt, _zoom) - (at.Y - Bounds.Height / 2);
        _lon = WebMercator.Lon(nx, _zoom);
        _lat = WebMercator.Lat(ny, _zoom);
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    /// <summary>Shows <paramref name="area"/> as large as fits.</summary>
    public void FitTo(GeoBounds area)
    {
        if (Bounds.Width < 10 || Bounds.Height < 10) { _pendingFit = area; return; }
        var bounds = area.Pad(0.05);
        _zoom = Math.Min(WebMercator.ZoomToFit(bounds, Bounds.Width, Bounds.Height, 17), TileCache.MaxZoom);
        _lat = WebMercator.Lat((WebMercator.Y(bounds.North, _zoom) + WebMercator.Y(bounds.South, _zoom)) / 2, _zoom);
        _lon = bounds.CenterLon;
        _pendingFit = null;
        InvalidateVisual();
        ViewChanged?.Invoke();
    }
    private GeoBounds? _pendingFit;

    public void FitToTracks()
    {
        if (Tracks is not { Count: > 0 } || Bounds.Width < 10 || Bounds.Height < 10) return;
        var b = GeoBounds.Of(Tracks.SelectMany(t => t));
        if (b is not { } bounds) return;
        bounds = bounds.Pad(0.08);
        _zoom = WebMercator.ZoomToFit(bounds, Bounds.Width, Bounds.Height, 17);
        _lat = WebMercator.Lat((WebMercator.Y(bounds.North, _zoom) + WebMercator.Y(bounds.South, _zoom)) / 2, _zoom);
        _lon = bounds.CenterLon;
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TracksProperty) FitToTracks();
        if (change.Property == FaintTracksProperty)
            _faintBoxes = FaintTracks?.Select(t => GeoBounds.Of(t)).ToList();
        if (change.Property == BoundsProperty && change.OldValue is Rect old && (old.Width < 10 || old.Height < 10))
        {
            if (_pendingFit is { } area) FitTo(area);
            else FitToTracks();
        }
    }

    private Point ToScreen(double lat, double lon)
    {
        double cx = WebMercator.X(_lon, _zoom), cy = WebMercator.Y(_lat, _zoom);
        return new Point(WebMercator.X(lon, _zoom) - cx + Bounds.Width / 2, WebMercator.Y(lat, _zoom) - cy + Bounds.Height / 2);
    }

    public override void Render(DrawingContext ctx)
    {
        var bg = MapStyle == MapStyle.Dark ? Color.Parse("#1B1D22") : Color.Parse("#E8E6E1");
        ctx.FillRectangle(new SolidColorBrush(bg), new Rect(Bounds.Size));

        if (Tiles is { } tiles && TileCache.HasTiles(MapStyle)) DrawTiles(ctx, tiles);

        if (FaintTracks is { Count: > 0 } faint)
        {
            var thin = new Pen(new SolidColorBrush(Color.Parse("#F97316"), MapStyle == MapStyle.Dark ? 0.45 : 0.38), 2,
                lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            var view = new Rect(Bounds.Size).Inflate(50);
            var onScreen = ViewBounds.Pad(0.1);
            for (int k = 0; k < faint.Count; k++)
            {
                var t = faint[k];
                if (t.Count < 2) continue;
                if (_faintBoxes is { } boxes && k < boxes.Count && boxes[k] is { } fb &&
                    (fb.North < onScreen.South || fb.South > onScreen.North || fb.East < onScreen.West || fb.West > onScreen.East)) continue;
                var geo = new StreamGeometry();
                bool any = false;
                using (var g = geo.Open())
                {
                    var first = ToScreen(t[0].Lat, t[0].Lon);
                    g.BeginFigure(first, false);
                    any |= view.Contains(first);
                    for (int i = 1; i < t.Count; i++)
                    {
                        var pt = ToScreen(t[i].Lat, t[i].Lon);
                        any |= view.Contains(pt);
                        g.LineTo(pt);
                    }
                    g.EndFigure(false);
                }
                if (any) ctx.DrawGeometry(null, thin, geo);
            }
        }

        if (Tracks is { Count: > 0 } tracks)
        {
            var casing = new Pen(new SolidColorBrush(Colors.White, 0.85), 6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            var pen = new Pen(new SolidColorBrush(TrackColor), 3.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            foreach (var t in tracks.Where(t => t.Count > 1))
            {
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(ToScreen(t[0].Lat, t[0].Lon), false);
                    for (int i = 1; i < t.Count; i++) g.LineTo(ToScreen(t[i].Lat, t[i].Lon));
                    g.EndFigure(false);
                }
                ctx.DrawGeometry(null, casing, geo);
                ctx.DrawGeometry(null, pen, geo);
                ctx.DrawEllipse(new SolidColorBrush(Color.Parse("#2F9E55")), new Pen(Brushes.White, 2), ToScreen(t[0].Lat, t[0].Lon), 6, 6);
                ctx.DrawEllipse(new SolidColorBrush(Color.Parse("#1F2937")), new Pen(Brushes.White, 2), ToScreen(t[^1].Lat, t[^1].Lon), 6, 6);
            }
        }

        if (Highlights is { Count: > 0 } hl)
        {
            foreach (var h in hl.Where(h => h.Points.Count > 1))
            {
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(ToScreen(h.Points[0].Lat, h.Points[0].Lon), false);
                    for (int i = 1; i < h.Points.Count; i++) g.LineTo(ToScreen(h.Points[i].Lat, h.Points[i].Lon));
                    g.EndFigure(false);
                }
                ctx.DrawGeometry(null, new Pen(new SolidColorBrush(Colors.White, 0.9), 7, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geo);
                ctx.DrawGeometry(null, new Pen(new SolidColorBrush(h.Color), 4, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geo);
            }
        }

        var credit = TileCache.Attribution(MapStyle);
        if (credit.Length > 0)
        {
            var t = new FormattedText(credit, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 11, Brushes.Black);
            var box = new Rect(Bounds.Width - t.Width - 10, Bounds.Height - t.Height - 6, t.Width + 8, t.Height + 4);
            ctx.FillRectangle(new SolidColorBrush(Colors.White, 0.75), box);
            ctx.DrawText(t, new Point(box.X + 4, box.Y + 2));
        }
    }

    private void DrawTiles(DrawingContext ctx, TileCache tiles)
    {
        int z = (int)Math.Clamp(Math.Floor(_zoom), 0, TileCache.MaxZoom);
        double scale = Math.Pow(2, _zoom - z), size = WebMercator.TileSize * scale;
        double cx = WebMercator.X(_lon, z) * scale, cy = WebMercator.Y(_lat, z) * scale;
        double left = cx - Bounds.Width / 2, top = cy - Bounds.Height / 2;
        int x0 = (int)Math.Floor(left / size), x1 = (int)Math.Floor((left + Bounds.Width) / size);
        int y0 = (int)Math.Floor(top / size), y1 = (int)Math.Floor((top + Bounds.Height) / size);
        int n = 1 << z;

        for (int ty = Math.Max(0, y0); ty <= Math.Min(n - 1, y1); ty++)
            for (int tx = x0; tx <= x1; tx++)
            {
                var dest = new Rect(tx * size - left, ty * size - top, size + 0.5, size + 0.5);
                var key = $"{MapStyle}/{z}/{tx}/{ty}";
                if (_bitmaps.TryGetValue(key, out var bmp))
                {
                    if (bmp != null) ctx.DrawImage(bmp, new Rect(bmp.Size), dest);
                    continue;
                }
                if (_loading.Add(key)) _ = LoadTile(tiles, MapStyle, z, tx, ty, key);
            }
    }

    private async Task LoadTile(TileCache tiles, MapStyle style, int z, int x, int y, string key)
    {
        var bytes = await tiles.GetAsync(style, z, x, y);
        Bitmap? bmp = null;
        if (bytes != null)
        {
            try { bmp = new Bitmap(new MemoryStream(bytes)); } catch { bmp = null; }
        }
        if (bmp == null)
        {
            // Offline or the server said no: leave the tile blank and try again in a little while rather than
            // remembering it as missing.
            await Task.Delay(TimeSpan.FromSeconds(8));
            Dispatcher.UIThread.Post(() => { _loading.Remove(key); InvalidateVisual(); });
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (_bitmaps.Count > 600)
            {
                foreach (var b in _bitmaps.Values) b?.Dispose();
                _bitmaps.Clear();
            }
            _bitmaps[key] = bmp;
            _loading.Remove(key);
            InvalidateVisual();
        });
    }

    // ---- Panning and zooming ----

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.ClickCount == 2) { ZoomBy(1, e.GetPosition(this)); return; }
        _dragStart = e.GetPosition(this);
        _pressAt = _dragStart;
        _dragCenter = (_lat, _lon);
        e.Pointer.Capture(this);
        Cursor = new Cursor(StandardCursorType.SizeAll);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragStart is not { } start) return;
        var d = e.GetPosition(this) - start;
        double x = WebMercator.X(_dragCenter.Lon, _zoom) - d.X, y = WebMercator.Y(_dragCenter.Lat, _zoom) - d.Y;
        _lon = WebMercator.Lon(x, _zoom);
        _lat = WebMercator.Lat(y, _zoom);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragStart = null;
        e.Pointer.Capture(null);
        Cursor = Cursor.Default;
        ViewChanged?.Invoke();
        // A click, not a drag: report where.
        if (_pressAt is { } at && e.InitialPressMouseButton == MouseButton.Left)
        {
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - at.X) + Math.Abs(p.Y - at.Y) < 5)
            {
                double cx = WebMercator.X(_lon, _zoom) + (p.X - Bounds.Width / 2), cy = WebMercator.Y(_lat, _zoom) + (p.Y - Bounds.Height / 2);
                var geo = new GeoPoint(WebMercator.Lat(cy, _zoom), WebMercator.Lon(cx, _zoom));
                double metersPerPixel = 156_543.034 * Math.Cos(geo.Lat * Math.PI / 180) / Math.Pow(2, _zoom) * (256.0 / WebMercator.TileSize);
                MapClicked?.Invoke(geo, metersPerPixel);
            }
        }
        _pressAt = null;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        ZoomBy(e.Delta.Y * 0.5, e.GetPosition(this));
        e.Handled = true;
    }
}

/// <summary>A ride drawn on top of a map in its own colour.</summary>
public sealed record MapHighlight(IReadOnlyList<GeoPoint> Points, Color Color);
