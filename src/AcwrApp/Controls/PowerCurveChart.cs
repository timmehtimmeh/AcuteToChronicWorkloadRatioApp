using System.Globalization;
using AcwrApp.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;

namespace AcwrApp.Controls;

/// <summary>
/// Power curve on a log time axis (1 s to the longest effort): your best power for each duration, a selected ride
/// over it, the critical power model (dashed) and your FTP. Hover to read the values.
/// </summary>
public sealed class PowerCurveChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<CurvePoint>?> BestProperty =
        AvaloniaProperty.Register<PowerCurveChart, IReadOnlyList<CurvePoint>?>(nameof(Best));
    public static readonly StyledProperty<IReadOnlyList<CurvePoint>?> RideProperty =
        AvaloniaProperty.Register<PowerCurveChart, IReadOnlyList<CurvePoint>?>(nameof(Ride));
    public static readonly StyledProperty<PowerModel?> ModelProperty =
        AvaloniaProperty.Register<PowerCurveChart, PowerModel?>(nameof(Model));
    public static readonly StyledProperty<double?> FtpProperty =
        AvaloniaProperty.Register<PowerCurveChart, double?>(nameof(Ftp));

    public IReadOnlyList<CurvePoint>? Best { get => GetValue(BestProperty); set => SetValue(BestProperty, value); }
    public IReadOnlyList<CurvePoint>? Ride { get => GetValue(RideProperty); set => SetValue(RideProperty, value); }
    /// <summary>The fitted curve. When set it's drawn as the main line and your bests become dots.</summary>
    public PowerModel? Model { get => GetValue(ModelProperty); set => SetValue(ModelProperty, value); }
    public double? Ftp { get => GetValue(FtpProperty); set => SetValue(FtpProperty, value); }

    public static readonly StyledProperty<System.Windows.Input.ICommand?> OpenRideCommandProperty =
        AvaloniaProperty.Register<PowerCurveChart, System.Windows.Input.ICommand?>(nameof(OpenRideCommand));

    /// <summary>Run with the ride (a <see cref="Workout"/>) when you click the "best … (date)" in the hover box.</summary>
    public System.Windows.Input.ICommand? OpenRideCommand { get => GetValue(OpenRideCommandProperty); set => SetValue(OpenRideCommandProperty, value); }

    private const double LeftPad = 44, RightPad = 10, TopPad = 12, BottomPad = 22;
    private static readonly int[] TickSeconds = { 1, 5, 15, 60, 300, 1200, 3600, 14400 };

    private int? _hover;
    private Rect _hoverBox;          // where the hover box was last drawn
    private Workout? _hoverSource;   // the ride behind the best power in it
    private bool _overBox;           // the pointer is on the box (it stays put and can be clicked)

    static PowerCurveChart()
    {
        AffectsRender<PowerCurveChart>(BestProperty, RideProperty, ModelProperty, FtpProperty);
    }

    public PowerCurveChart() => ClipToBounds = true;

    private bool Dark => ActualThemeVariant == ThemeVariant.Dark;
    private IBrush Background => Dark ? new SolidColorBrush(Color.Parse("#212429")) : Brushes.White;
    private IBrush TextBrush => new SolidColorBrush(Color.Parse(Dark ? "#9CA3AF" : "#6B7280"));
    private IPen GridPen => new Pen(new SolidColorBrush(Color.Parse(Dark ? "#363B43" : "#E5E7EB")), 1);
    private Color BestColor => Color.Parse(Dark ? "#4F86F7" : "#2563EB");
    private Color RideColor => Color.Parse(Dark ? "#F5A524" : "#E07A12");

    private Rect Plot => new(LeftPad, TopPad, Math.Max(1, Bounds.Width - LeftPad - RightPad), Math.Max(1, Bounds.Height - TopPad - BottomPad));

    private int MaxSeconds => Math.Max(3600, Best?.Count > 0 ? Best.Max(p => p.Seconds) : 3600);

    private double MaxWatts
    {
        get
        {
            double m = 100;
            if (Best?.Count > 0) m = Math.Max(m, Best.Max(p => p.Watts));
            if (Ride?.Count > 0) m = Math.Max(m, Ride.Max(p => p.Watts));
            return Math.Ceiling(m * 1.08 / 100) * 100;
        }
    }

    private double X(double seconds)
    {
        var p = Plot;
        return p.X + Math.Log(Math.Max(1, seconds)) / Math.Log(MaxSeconds) * p.Width;
    }

    private double Y(double watts)
    {
        var p = Plot;
        return p.Bottom - Math.Clamp(watts / MaxWatts, 0, 1) * p.Height;
    }

    public override void Render(DrawingContext ctx)
    {
        var p = Plot;
        ctx.FillRectangle(Background, new Rect(Bounds.Size));

        // Watts grid
        double step = MaxWatts > 1200 ? 400 : MaxWatts > 600 ? 200 : 100;
        for (double w = 0; w <= MaxWatts; w += step)
        {
            ctx.DrawLine(GridPen, new Point(p.X, Y(w)), new Point(p.Right, Y(w)));
            var t = Text($"{w:0}");
            ctx.DrawText(t, new Point(LeftPad - t.Width - 6, Y(w) - t.Height / 2));
        }
        // Time ticks (labels that would overlap the previous one are skipped)
        double lastRight = double.NegativeInfinity;
        foreach (var s in TickSeconds.Where(s => s <= MaxSeconds))
        {
            ctx.DrawLine(GridPen, new Point(X(s), p.Y), new Point(X(s), p.Bottom));
            var t = Text(PowerCurve.Label(s).Replace(" ", ""));
            double x = Math.Min(X(s) + 3, p.Right - t.Width);
            if (x < lastRight + 6) continue;
            ctx.DrawText(t, new Point(x, p.Bottom + 4));
            lastRight = x + t.Width;
        }

        if (Best is not { Count: > 0 } best)
        {
            var t = Text("Your power curve appears here once rides with power data are synced or imported.", 13);
            var at = new Point(p.Center.X - t.Width / 2, p.Center.Y - t.Height / 2);
            ctx.FillRectangle(Background, new Rect(at.X - 8, at.Y - 4, t.Width + 16, t.Height + 8), 4);
            ctx.DrawText(t, at);
            return;
        }

        // FTP line
        if (Ftp is { } ftp && ftp > 0)
        {
            var pen = new Pen(new SolidColorBrush(Color.Parse("#2F9E55")), 1, new DashStyle(new double[] { 5, 3 }, 0));
            ctx.DrawLine(pen, new Point(p.X, Y(ftp)), new Point(p.Right, Y(ftp)));
            var t = Text($"FTP {ftp:0} W");
            ctx.DrawText(t, new Point(p.Right - t.Width - 4, Y(ftp) - t.Height - 1));
        }

        if (Model is { } model)
        {
            // Smooth fitted curve as the main line; your actual bests as small dots on or under it.
            DrawCurve(ctx, model.Sample(MaxSeconds), BestColor, 2.5, fill: true, dots: false);
            var dotFill = new SolidColorBrush(Background is ISolidColorBrush bg ? bg.Color : Colors.White);
            var dotPen = new Pen(new SolidColorBrush(BestColor, 0.85), 1.3);
            foreach (var pt in best) ctx.DrawEllipse(dotFill, dotPen, new Point(X(pt.Seconds), Y(pt.Watts)), 2.6, 2.6);
        }
        else
        {
            DrawCurve(ctx, best, BestColor, 2.5, fill: true);
        }
        if (Ride is { Count: > 0 } ride) DrawCurve(ctx, ride, RideColor, 2, fill: false);

        DrawHover(ctx);
    }

    private void DrawCurve(DrawingContext ctx, IReadOnlyList<CurvePoint> pts, Color color, double width, bool fill, bool? dots = null)
    {
        var p = Plot;
        var ordered = pts.OrderBy(x => x.Seconds).ToList();
        if (fill && ordered.Count > 1)
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(new Point(X(ordered[0].Seconds), p.Bottom), true);
                foreach (var pt in ordered) g.LineTo(new Point(X(pt.Seconds), Y(pt.Watts)));
                g.LineTo(new Point(X(ordered[^1].Seconds), p.Bottom));
                g.EndFigure(true);
            }
            ctx.DrawGeometry(new SolidColorBrush(color, Dark ? 0.18 : 0.10), null, geo);
        }
        var pen = new Pen(new SolidColorBrush(color), width, lineJoin: PenLineJoin.Round);
        for (int i = 1; i < ordered.Count; i++)
            ctx.DrawLine(pen, new Point(X(ordered[i - 1].Seconds), Y(ordered[i - 1].Watts)), new Point(X(ordered[i].Seconds), Y(ordered[i].Watts)));
        if (dots ?? !fill)
            foreach (var pt in ordered)
                ctx.DrawEllipse(new SolidColorBrush(color), null, new Point(X(pt.Seconds), Y(pt.Watts)), 2.5, 2.5);
    }

    private void DrawHover(DrawingContext ctx)
    {
        _hoverBox = default;
        _hoverSource = null;
        if (_hover is not { } s || Best is null) return;
        var p = Plot;
        var b = Best.FirstOrDefault(x => x.Seconds == s);
        var r = Ride?.FirstOrDefault(x => x.Seconds == s);
        var parts = new List<string> { PowerCurve.Label(s) };
        int bestStart = -1, bestLength = 0;
        if (b != null)
        {
            var bestText = $"best {b.Watts:0} W" + (b.Source != null ? $" ({b.Source.StartLocal.ToString("MMM d", CultureInfo.CurrentCulture)})" : "");
            bestStart = parts.Sum(x => x.Length + 3);
            bestLength = bestText.Length;
            parts.Add(bestText);
        }
        if (r != null) parts.Add($"this ride {r.Watts:0} W" + (b != null ? $" ({r.Watts / b.Watts * 100:0}%)" : ""));
        if (Model is { } m) parts.Add($"curve {m.PowerAt(s):0} W");

        ctx.DrawLine(GridPen, new Point(X(s), p.Y), new Point(X(s), p.Bottom));
        // Too wide for the chart: leave out the curve's value, then use a smaller size.
        FormattedText Make(double size) => new(string.Join("   ", parts), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, size, Brushes.White);
        var t = Make(12);
        if (t.Width + 12 > p.Width && Model != null && parts.Count > 1) { parts.RemoveAt(parts.Count - 1); t = Make(12); }
        if (t.Width + 12 > p.Width) t = Make(11);
        bool clickable = b?.Source != null && OpenRideCommand != null;
        // The best ride's part is a link: underlined (always while the pointer's on the box).
        if (clickable && bestStart >= 0)
        {
            t.SetTextDecorations(TextDecorations.Underline, bestStart, bestLength);
            if (_overBox) t.SetForegroundBrush(new SolidColorBrush(Color.Parse("#93C5FD")), bestStart, bestLength);
        }
        double x = Math.Clamp(X(s) + 8, p.X, Math.Max(p.X, p.Right - t.Width - 12));
        var box = new Rect(x, p.Y + 2, t.Width + 12, t.Height + 6);
        ctx.FillRectangle(new SolidColorBrush(Color.Parse("#1F2937"), 0.92), box, 4);
        ctx.DrawText(t, new Point(box.X + 6, box.Y + 3));
        _hoverBox = box;
        _hoverSource = clickable ? b!.Source : null;
    }

    private FormattedText Text(string s, double size = 11) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, size, TextBrush);

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        // Heading for the hover box (up in its row, between the hover line and its right edge) or on it: keep it
        // where it is, so it can be clicked. Durations can be only a few pixels apart, so otherwise moving towards
        // the box would switch to the next one and the box would slide away.
        bool hold = _hover != null && pos.Y >= _hoverBox.Top - 2 && pos.Y <= _hoverBox.Bottom + 2
                    && pos.X >= _hoverBox.Left - 40 && pos.X <= _hoverBox.Right;
        bool over = hold && _hoverBox.Contains(pos);
        if (over != _overBox)
        {
            _overBox = over;
            Cursor = over && _hoverSource != null ? new Cursor(StandardCursorType.Hand) : null;
            InvalidateVisual();
        }
        if (hold) return;
        int? nearest = null;
        if (Best is { Count: > 0 } && Plot.Contains(pos))
            nearest = PowerCurve.Durations.Where(d => d <= MaxSeconds).OrderBy(d => Math.Abs(X(d) - pos.X)).First();
        if (nearest != _hover) { _hover = nearest; InvalidateVisual(); }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = null;
        _overBox = false;
        Cursor = null;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (_hoverSource is { } ride && _hoverBox.Contains(e.GetPosition(this)) && OpenRideCommand is { } cmd && cmd.CanExecute(ride))
        {
            e.Handled = true;
            _hover = null;
            _overBox = false;
            Cursor = null;
            cmd.Execute(ride);
            InvalidateVisual();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty) InvalidateVisual();
    }
}
