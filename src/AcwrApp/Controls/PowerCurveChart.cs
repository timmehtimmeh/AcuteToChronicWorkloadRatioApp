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
    public static readonly StyledProperty<double?> CriticalPowerProperty =
        AvaloniaProperty.Register<PowerCurveChart, double?>(nameof(CriticalPower));
    public static readonly StyledProperty<double?> WPrimeProperty =
        AvaloniaProperty.Register<PowerCurveChart, double?>(nameof(WPrime));
    public static readonly StyledProperty<double?> FtpProperty =
        AvaloniaProperty.Register<PowerCurveChart, double?>(nameof(Ftp));

    public IReadOnlyList<CurvePoint>? Best { get => GetValue(BestProperty); set => SetValue(BestProperty, value); }
    public IReadOnlyList<CurvePoint>? Ride { get => GetValue(RideProperty); set => SetValue(RideProperty, value); }
    public double? CriticalPower { get => GetValue(CriticalPowerProperty); set => SetValue(CriticalPowerProperty, value); }
    public double? WPrime { get => GetValue(WPrimeProperty); set => SetValue(WPrimeProperty, value); }
    public double? Ftp { get => GetValue(FtpProperty); set => SetValue(FtpProperty, value); }

    private const double LeftPad = 44, RightPad = 10, TopPad = 12, BottomPad = 22;
    private static readonly int[] TickSeconds = { 1, 5, 15, 60, 300, 1200, 3600, 14400 };

    private int? _hover;

    static PowerCurveChart()
    {
        AffectsRender<PowerCurveChart>(BestProperty, RideProperty, CriticalPowerProperty, WPrimeProperty, FtpProperty);
    }

    public PowerCurveChart() => ClipToBounds = true;

    private bool Dark => ActualThemeVariant == ThemeVariant.Dark;
    private IBrush Background => Dark ? new SolidColorBrush(Color.Parse("#212429")) : Brushes.White;
    private IBrush TextBrush => new SolidColorBrush(Color.Parse(Dark ? "#9CA3AF" : "#6B7280"));
    private IPen GridPen => new Pen(new SolidColorBrush(Color.Parse(Dark ? "#363B43" : "#E5E7EB")), 1);
    private Color BestColor => Color.Parse(Dark ? "#4F86F7" : "#2563EB");
    private Color RideColor => Color.Parse(Dark ? "#F5A524" : "#E07A12");
    private Color ModelColor => Color.Parse(Dark ? "#9CA3AF" : "#6B7280");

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

        // Critical power model, 2 to 60 minutes
        if (CriticalPower is { } cp && WPrime is { } wp)
        {
            var pen = new Pen(new SolidColorBrush(ModelColor), 1.2, new DashStyle(new double[] { 3, 3 }, 0));
            Point? prev = null;
            for (double s = 120; s <= Math.Min(3600, MaxSeconds); s *= 1.08)
            {
                var pt = new Point(X(s), Y(FtpEstimator.ModelPower(cp, wp, s)));
                if (prev is { } pp) ctx.DrawLine(pen, pp, pt);
                prev = pt;
            }
        }

        DrawCurve(ctx, best, BestColor, 2.5, fill: true);
        if (Ride is { Count: > 0 } ride) DrawCurve(ctx, ride, RideColor, 2, fill: false);

        DrawHover(ctx);
    }

    private void DrawCurve(DrawingContext ctx, IReadOnlyList<CurvePoint> pts, Color color, double width, bool fill)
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
        if (!fill)
            foreach (var pt in ordered)
                ctx.DrawEllipse(new SolidColorBrush(color), null, new Point(X(pt.Seconds), Y(pt.Watts)), 2.5, 2.5);
    }

    private void DrawHover(DrawingContext ctx)
    {
        if (_hover is not { } s || Best is null) return;
        var p = Plot;
        var b = Best.FirstOrDefault(x => x.Seconds == s);
        var r = Ride?.FirstOrDefault(x => x.Seconds == s);
        var parts = new List<string> { PowerCurve.Label(s) };
        if (b != null) parts.Add($"best {b.Watts:0} W" + (b.Source != null ? $" ({b.Source.StartLocal.ToString("MMM d", CultureInfo.CurrentCulture)})" : ""));
        if (r != null) parts.Add($"this ride {r.Watts:0} W" + (b != null ? $" ({r.Watts / b.Watts * 100:0}%)" : ""));
        if (CriticalPower is { } cp && WPrime is { } wp && s >= 120 && s <= 3600) parts.Add($"model {FtpEstimator.ModelPower(cp, wp, s):0} W");

        ctx.DrawLine(GridPen, new Point(X(s), p.Y), new Point(X(s), p.Bottom));
        var t = new FormattedText(string.Join("   ", parts), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 12, Brushes.White);
        double x = Math.Clamp(X(s) + 8, p.X, Math.Max(p.X, p.Right - t.Width - 12));
        var box = new Rect(x, p.Y + 2, t.Width + 12, t.Height + 6);
        ctx.FillRectangle(new SolidColorBrush(Color.Parse("#1F2937"), 0.92), box, 4);
        ctx.DrawText(t, new Point(box.X + 6, box.Y + 3));
    }

    private FormattedText Text(string s, double size = 11) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, size, TextBrush);

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        int? nearest = null;
        if (Best is { Count: > 0 } && Plot.Contains(pos))
            nearest = PowerCurve.Durations.Where(d => d <= MaxSeconds).OrderBy(d => Math.Abs(X(d) - pos.X)).First();
        if (nearest != _hover) { _hover = nearest; InvalidateVisual(); }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = null;
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThemeVariantScope.ActualThemeVariantProperty) InvalidateVisual();
    }
}
