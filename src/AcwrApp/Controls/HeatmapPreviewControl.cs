using AcwrApp.Core;
using AcwrApp.Services.Maps;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace AcwrApp.Controls;

/// <summary>
/// The heatmap preview, which you can pan (drag) and zoom (scroll, double-click, or the + / − keys). While you move it
/// the current picture slides and scales straight away; when you stop, <see cref="ViewChanged"/> reports the area now
/// in the frame so a sharp picture can be drawn for it. A new <see cref="Source"/> for that same area slots in without
/// a jump; a picture of a different area (another map-area option, say) resets the view to it.
/// </summary>
public sealed class HeatmapPreviewControl : Control
{
    public static readonly StyledProperty<Bitmap?> SourceProperty =
        AvaloniaProperty.Register<HeatmapPreviewControl, Bitmap?>(nameof(Source));

    /// <summary>The part of the world <see cref="Source"/> covers, edge to edge.</summary>
    public static readonly StyledProperty<GeoBounds?> SourceAreaProperty =
        AvaloniaProperty.Register<HeatmapPreviewControl, GeoBounds?>(nameof(SourceArea));

    /// <summary>The closest Web Mercator zoom <see cref="Source"/> can be drawn at, in its own pixels: you can't zoom
    /// the view in past it (a closer picture couldn't be drawn).</summary>
    public static readonly StyledProperty<double> MaxSourceZoomProperty =
        AvaloniaProperty.Register<HeatmapPreviewControl, double>(nameof(MaxSourceZoom), HeatmapRenderer.MaxZoom);

    public static readonly StyledProperty<IBrush?> BackgroundProperty =
        AvaloniaProperty.Register<HeatmapPreviewControl, IBrush?>(nameof(Background), Brushes.Transparent);

    static HeatmapPreviewControl()
    {
        AffectsRender<HeatmapPreviewControl>(SourceProperty, SourceAreaProperty, BackgroundProperty);
        FocusableProperty.OverrideDefaultValue<HeatmapPreviewControl>(true);
    }

    public HeatmapPreviewControl()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.SizeAll);
        _settle = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _settle.Tick += (_, _) => { _settle.Stop(); EmitView(); };
    }

    public Bitmap? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public GeoBounds? SourceArea { get => GetValue(SourceAreaProperty); set => SetValue(SourceAreaProperty, value); }
    public IBrush? Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public double MaxSourceZoom { get => GetValue(MaxSourceZoomProperty); set => SetValue(MaxSourceZoomProperty, value); }

    /// <summary>The area in the frame after you've panned or zoomed.</summary>
    public event Action<GeoBounds>? ViewChanged;

    // The view: the frame's centre and a Web Mercator zoom at which one world pixel is one screen pixel.
    private double _lat, _lon, _zoom;
    private bool _hasView;

    // The areas this control has asked for since it last fitted a picture (newest last). Pictures of any of them are
    // answers to a pan or zoom, which may arrive late, after you've moved on: they must not move the view back.
    private readonly List<GeoBounds> _emitted = new();
    private readonly Avalonia.Threading.DispatcherTimer _settle;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceAreaProperty)
        {
            // A picture of an area we asked for (after a pan or zoom): keep the view, it already matches or has moved
            // on. Anything else (another map-area option, say): show the new picture whole.
            if (SourceArea is { } a && !Asked(a)) FitTo(a);
        }
        else if (change.Property == SourceProperty)
        {
            // The first picture, or one after none: there's no view yet to keep.
            if (!_hasView && SourceArea is { } a) FitTo(a);
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (SourceArea is { } a && _emitted.Count == 0) FitTo(a);
    }

    private bool Asked(GeoBounds a) => _emitted.Any(e => Same(a, e));

    private static bool Same(GeoBounds a, GeoBounds b)
    {
        double tol = Math.Max(a.North - a.South, a.East - a.West) * 0.002;
        return Math.Abs(a.North - b.North) < tol && Math.Abs(a.South - b.South) < tol
            && Math.Abs(a.West - b.West) < tol && Math.Abs(a.East - b.East) < tol;
    }

    private static bool Finite(GeoBounds b) =>
        double.IsFinite(b.North) && double.IsFinite(b.South) && double.IsFinite(b.East) && double.IsFinite(b.West);

    /// <summary>
    /// Keeps the view on the map: not zoomed out past the whole world filling the frame, the centre no further than
    /// the date line east or west, and no further north or south than the map goes.
    /// </summary>
    private void ClampView(Rect f)
    {
        if (!double.IsFinite(_zoom) || !double.IsFinite(_lat) || !double.IsFinite(_lon))
        {
            if (SourceArea is { } a && Finite(a)) FitTo(a);
            return;
        }
        _zoom = Math.Max(_zoom, Math.Log2(Math.Max(1, f.Width) / WebMercator.TileSize));
        _lon = Math.Clamp(_lon, -180, 180);
        // The frame's top and bottom edges stay inside the map where they can.
        double worldH = WebMercator.TileSize * Math.Pow(2, _zoom), half = f.Height / 2;
        double cy = WebMercator.Y(_lat, _zoom);
        cy = worldH > f.Height ? Math.Clamp(cy, half, worldH - half) : worldH / 2;
        _lat = WebMercator.Lat(cy, _zoom);
    }

    /// <summary>The rectangle the picture fills: the image's shape, as large as fits, centred.</summary>
    private Rect FrameRect()
    {
        if (Source is not { } src || src.Size.Width <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0) return default;
        double aspect = src.Size.Width / src.Size.Height;
        double w = Bounds.Width, h = w / aspect;
        if (h > Bounds.Height) { h = Bounds.Height; w = h * aspect; }
        return new Rect((Bounds.Width - w) / 2, (Bounds.Height - h) / 2, w, h);
    }

    private void FitTo(GeoBounds area)
    {
        var f = FrameRect();
        if (f.Width <= 0 || !Finite(area)) { _hasView = false; return; }
        _zoom = WebMercator.ZoomToFit(area, f.Width, f.Height, 22);
        _lon = WebMercator.Lon((WebMercator.X(area.West, _zoom) + WebMercator.X(area.East, _zoom)) / 2, _zoom);
        _lat = WebMercator.Lat((WebMercator.Y(area.North, _zoom) + WebMercator.Y(area.South, _zoom)) / 2, _zoom);
        _hasView = true;
        _emitted.Clear();
        InvalidateVisual();
    }

    private Point ToScreen(double lat, double lon, Rect f) => new(
        f.Center.X + WebMercator.X(lon, _zoom) - WebMercator.X(_lon, _zoom),
        f.Center.Y + WebMercator.Y(lat, _zoom) - WebMercator.Y(_lat, _zoom));

    private GeoPoint ToGeo(Point p, Rect f) => new(
        WebMercator.Lat(WebMercator.Y(_lat, _zoom) + p.Y - f.Center.Y, _zoom),
        WebMercator.Lon(WebMercator.X(_lon, _zoom) + p.X - f.Center.X, _zoom));

    /// <summary>The area inside the frame now.</summary>
    public GeoBounds? ViewBounds
    {
        get
        {
            var f = FrameRect();
            if (!_hasView || f.Width <= 0) return null;
            var nw = ToGeo(f.TopLeft, f);
            var se = ToGeo(f.BottomRight, f);
            return new GeoBounds(se.Lat, nw.Lon, nw.Lat, se.Lon);
        }
    }

    public override void Render(DrawingContext ctx)
    {
        // The bands beside the picture take the mouse too (scroll and drag work anywhere in the preview).
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var f = FrameRect();
        if (f.Width <= 0) return;
        using (ctx.PushClip(f))
        {
            if (Background != null) ctx.FillRectangle(Background, f);
            if (Source is { } src && SourceArea is { } a && _hasView)
            {
                var tl = ToScreen(a.North, a.West, f);
                var br = ToScreen(a.South, a.East, f);
                ctx.DrawImage(src, new Rect(src.Size), new Rect(tl, br));
            }
        }
    }

    // ---- Panning and zooming ----

    private Point? _dragFrom;
    private double _dragX, _dragY; // world pixels of the centre when the drag started

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!_hasView || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        if (e.ClickCount == 2)
        {
            ZoomBy(1, e.GetPosition(this));
            e.Handled = true;
            return;
        }
        _dragFrom = e.GetPosition(this);
        _dragX = WebMercator.X(_lon, _zoom);
        _dragY = WebMercator.Y(_lat, _zoom);
        e.Pointer.Capture(this);
        _settle.Stop();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragFrom is not { } from) return;
        var d = e.GetPosition(this) - from;
        _lon = WebMercator.Lon(_dragX - d.X, _zoom);
        _lat = WebMercator.Lat(_dragY - d.Y, _zoom);
        ClampView(FrameRect());
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragFrom is not { } from) return;
        _dragFrom = null;
        e.Pointer.Capture(null);
        if (Math.Abs((e.GetPosition(this) - from).X) + Math.Abs((e.GetPosition(this) - from).Y) > 2) _settle.Start();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!_hasView) return;
        ZoomBy(e.Delta.Y * 0.5, e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var f = FrameRect();
        if (!_hasView || f.Width <= 0) return;
        double step = f.Width / 8;
        switch (e.Key)
        {
            case Key.Add or Key.OemPlus: ZoomBy(0.5, f.Center); break;
            case Key.Subtract or Key.OemMinus: ZoomBy(-0.5, f.Center); break;
            case Key.Left: PanBy(-step, 0); break;
            case Key.Right: PanBy(step, 0); break;
            case Key.Up: PanBy(0, -step); break;
            case Key.Down: PanBy(0, step); break;
            default: return;
        }
        e.Handled = true;
    }

    private void PanBy(double dx, double dy)
    {
        _lon = WebMercator.Lon(WebMercator.X(_lon, _zoom) + dx, _zoom);
        _lat = WebMercator.Lat(WebMercator.Y(_lat, _zoom) + dy, _zoom);
        ClampView(FrameRect());
        InvalidateVisual();
        _settle.Stop();
        _settle.Start();
    }

    /// <summary>Zooms by <paramref name="delta"/> levels, keeping the point under <paramref name="about"/> still.</summary>
    public void ZoomBy(double delta, Point about)
    {
        var f = FrameRect();
        if (!_hasView || f.Width <= 0) return;
        var at = ToGeo(about, f);
        // Not past what the picture (and so the export) can be drawn at: the next picture would come back wider and
        // the view would jump out again.
        double maxZoom = MaxSourceZoom + Math.Log2(f.Width / Math.Max(1, Source?.PixelSize.Width ?? 1));
        _zoom = Math.Clamp(_zoom + delta, 1, Math.Max(2, maxZoom));
        _lon = WebMercator.Lon(WebMercator.X(at.Lon, _zoom) - (about.X - f.Center.X), _zoom);
        _lat = WebMercator.Lat(WebMercator.Y(at.Lat, _zoom) - (about.Y - f.Center.Y), _zoom);
        ClampView(f);
        InvalidateVisual();
        _settle.Stop();
        _settle.Start();
    }

    private void EmitView()
    {
        if (_dragFrom != null || ViewBounds is not { } b || !Finite(b)) return;
        _emitted.Add(b);
        if (_emitted.Count > 50) _emitted.RemoveAt(0);
        ViewChanged?.Invoke(b);
    }
}
