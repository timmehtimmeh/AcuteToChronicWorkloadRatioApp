using System.Globalization;
using System.Windows.Input;
using AcwrApp.Core;
using AcwrApp.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace AcwrApp.Controls;

/// <summary>
/// The acute:chronic ratio over time for session RPE and TSS, drawn over the zone bands. Days before a full
/// chronic window of history are drawn faded. Click a day to select it in the calendar.
/// </summary>
public sealed class AcwrChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<AcwrDay>?> RpeSeriesProperty =
        AvaloniaProperty.Register<AcwrChart, IReadOnlyList<AcwrDay>?>(nameof(RpeSeries));
    public static readonly StyledProperty<IReadOnlyList<AcwrDay>?> TssSeriesProperty =
        AvaloniaProperty.Register<AcwrChart, IReadOnlyList<AcwrDay>?>(nameof(TssSeries));
    public static readonly StyledProperty<bool> ShowRpeProperty = AvaloniaProperty.Register<AcwrChart, bool>(nameof(ShowRpe), true);
    public static readonly StyledProperty<bool> ShowTssProperty = AvaloniaProperty.Register<AcwrChart, bool>(nameof(ShowTss), true);
    public static readonly StyledProperty<DateOnly> FromProperty = AvaloniaProperty.Register<AcwrChart, DateOnly>(nameof(From));
    public static readonly StyledProperty<DateOnly> ToProperty = AvaloniaProperty.Register<AcwrChart, DateOnly>(nameof(To));
    public static readonly StyledProperty<DateOnly> TodayProperty = AvaloniaProperty.Register<AcwrChart, DateOnly>(nameof(Today));
    public static readonly StyledProperty<DateOnly> SelectedDateProperty = AvaloniaProperty.Register<AcwrChart, DateOnly>(nameof(SelectedDate));
    public static readonly StyledProperty<ICommand?> DateClickedCommandProperty =
        AvaloniaProperty.Register<AcwrChart, ICommand?>(nameof(DateClickedCommand));

    public IReadOnlyList<AcwrDay>? RpeSeries { get => GetValue(RpeSeriesProperty); set => SetValue(RpeSeriesProperty, value); }
    public IReadOnlyList<AcwrDay>? TssSeries { get => GetValue(TssSeriesProperty); set => SetValue(TssSeriesProperty, value); }
    public bool ShowRpe { get => GetValue(ShowRpeProperty); set => SetValue(ShowRpeProperty, value); }
    public bool ShowTss { get => GetValue(ShowTssProperty); set => SetValue(ShowTssProperty, value); }
    public DateOnly From { get => GetValue(FromProperty); set => SetValue(FromProperty, value); }
    public DateOnly To { get => GetValue(ToProperty); set => SetValue(ToProperty, value); }
    public DateOnly Today { get => GetValue(TodayProperty); set => SetValue(TodayProperty, value); }
    public DateOnly SelectedDate { get => GetValue(SelectedDateProperty); set => SetValue(SelectedDateProperty, value); }
    public ICommand? DateClickedCommand { get => GetValue(DateClickedCommandProperty); set => SetValue(DateClickedCommandProperty, value); }

    private const double YMax = 2.0;
    private const double LeftPad = 34, RightPad = 12, TopPad = 10, BottomPad = 22;

    private static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#6B7280"));
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.Parse("#E5E7EB")), 1);
    private static readonly IPen OnePen = new Pen(new SolidColorBrush(Color.Parse("#9CA3AF")), 1, new DashStyle(new double[] { 4, 3 }, 0));
    private static readonly IPen TodayPen = new Pen(new SolidColorBrush(Color.Parse("#9CA3AF")), 1, new DashStyle(new double[] { 2, 2 }, 0));
    private static readonly IPen SelectedPen = new Pen(new SolidColorBrush(Color.Parse("#2563EB")), 1.5);

    private DateOnly? _hover;

    static AcwrChart()
    {
        AffectsRender<AcwrChart>(RpeSeriesProperty, TssSeriesProperty, ShowRpeProperty, ShowTssProperty,
            FromProperty, ToProperty, TodayProperty, SelectedDateProperty);
    }

    public AcwrChart()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    private int DayCount => Math.Max(1, To.DayNumber - From.DayNumber + 1);
    private Rect Plot => new(LeftPad, TopPad,
        Math.Max(1, Bounds.Width - LeftPad - RightPad), Math.Max(1, Bounds.Height - TopPad - BottomPad));

    private double X(DateOnly d)
    {
        var p = Plot;
        return p.X + (d.DayNumber - From.DayNumber + 0.5) / DayCount * p.Width;
    }

    private double Y(double ratio)
    {
        var p = Plot;
        return p.Bottom - Math.Clamp(ratio, 0, YMax) / YMax * p.Height;
    }

    private DateOnly? DateAt(Point pt)
    {
        var p = Plot;
        if (pt.X < p.X || pt.X > p.Right) return null;
        int i = (int)Math.Floor((pt.X - p.X) / p.Width * DayCount);
        return From.AddDays(Math.Clamp(i, 0, DayCount - 1));
    }

    public override void Render(DrawingContext ctx)
    {
        var p = Plot;
        ctx.FillRectangle(Brushes.White, new Rect(Bounds.Size));

        // Zone bands
        Band(ctx, 0, AcwrCalculator.LowBelow, Palette.ZoneLow, 0.10);
        Band(ctx, AcwrCalculator.LowBelow, AcwrCalculator.HighAbove, Palette.ZoneOptimal, 0.14);
        Band(ctx, AcwrCalculator.HighAbove, AcwrCalculator.VeryHighAbove, Palette.ZoneHigh, 0.14);
        Band(ctx, AcwrCalculator.VeryHighAbove, YMax, Palette.ZoneVeryHigh, 0.12);

        // Y labels
        foreach (var v in new[] { 0.0, 0.8, 1.3, 1.5, 2.0 })
        {
            var t = Text(v.ToString("0.0", CultureInfo.CurrentCulture));
            ctx.DrawText(t, new Point(LeftPad - t.Width - 6, Y(v) - t.Height / 2));
        }
        ctx.DrawLine(OnePen, new Point(p.X, Y(1.0)), new Point(p.Right, Y(1.0)));

        // Month gridlines and labels
        for (var d = From; d <= To; d = d.AddDays(1))
        {
            if (d.Day != 1 && d != From) continue;
            double x = p.X + (double)(d.DayNumber - From.DayNumber) / DayCount * p.Width;
            if (d.Day == 1) ctx.DrawLine(GridPen, new Point(x, p.Y), new Point(x, p.Bottom));
            if (d.Day == 1 || (d == From && d.Day < 20))
            {
                var label = Text(d.ToString("MMM", CultureInfo.CurrentCulture));
                ctx.DrawText(label, new Point(x + 4, p.Bottom + 4));
            }
        }

        if (Today >= From && Today <= To) ctx.DrawLine(TodayPen, new Point(X(Today), p.Y), new Point(X(Today), p.Bottom));
        if (SelectedDate >= From && SelectedDate <= To)
            ctx.DrawLine(SelectedPen, new Point(X(SelectedDate), p.Y), new Point(X(SelectedDate), p.Bottom));

        using (ctx.PushClip(p.Inflate(new Thickness(0, 4))))
        {
            if (ShowTss) DrawSeries(ctx, TssSeries, Palette.TssSeries);
            if (ShowRpe) DrawSeries(ctx, RpeSeries, Palette.RpeSeries);
        }

        DrawHover(ctx);

        if ((RpeSeries?.Count ?? 0) == 0 && (TssSeries?.Count ?? 0) == 0)
        {
            var t = Text("The ratio appears here once you have workouts with RPE or TSS.", 13);
            var at = new Point(p.Center.X - t.Width / 2, p.Center.Y - t.Height / 2);
            ctx.FillRectangle(Brushes.White, new Rect(at.X - 10, at.Y - 4, t.Width + 20, t.Height + 8), 4);
            ctx.DrawText(t, at);
        }
    }

    private void Band(DrawingContext ctx, double from, double to, IBrush brush, double opacity)
    {
        var p = Plot;
        var color = ((ISolidColorBrush)brush).Color;
        var fill = new SolidColorBrush(color, opacity);
        ctx.FillRectangle(fill, new Rect(p.X, Y(to), p.Width, Y(from) - Y(to)));
    }

    private void DrawSeries(DrawingContext ctx, IReadOnlyList<AcwrDay>? series, Color color)
    {
        if (series is null || series.Count == 0) return;
        var solid = new Pen(new SolidColorBrush(color), 2, lineJoin: PenLineJoin.Round);
        var faded = new Pen(new SolidColorBrush(color, 0.35), 2, lineJoin: PenLineJoin.Round);

        Point? prev = null;
        bool prevEnough = false;
        foreach (var d in series)
        {
            if (d.Date < From.AddDays(-1) || d.Date > To.AddDays(1) || d.Date > Today) { prev = null; continue; }
            if (d.Ratio is not { } r) { prev = null; continue; }
            var pt = new Point(X(d.Date), Y(r));
            if (prev is { } pp) ctx.DrawLine(d.HasEnoughHistory && prevEnough ? solid : faded, pp, pt);
            prev = pt;
            prevEnough = d.HasEnoughHistory;
        }

        // Dot on the selected day
        var sel = series.FirstOrDefault(x => x.Date == SelectedDate);
        if (sel?.Ratio is { } sr && SelectedDate >= From && SelectedDate <= To)
            ctx.DrawEllipse(new SolidColorBrush(color), new Pen(Brushes.White, 1.5), new Point(X(SelectedDate), Y(sr)), 4, 4);
    }

    private void DrawHover(DrawingContext ctx)
    {
        if (_hover is not { } h) return;
        var rpe = RpeSeries?.FirstOrDefault(d => d.Date == h);
        var tss = TssSeries?.FirstOrDefault(d => d.Date == h);
        var parts = new List<string> { h.ToString("ddd MMM d", CultureInfo.CurrentCulture) };
        if (ShowRpe) parts.Add("RPE " + (rpe?.Ratio is { } a ? a.ToString("0.00", CultureInfo.CurrentCulture) : "–"));
        if (ShowTss) parts.Add("TSS " + (tss?.Ratio is { } b ? b.ToString("0.00", CultureInfo.CurrentCulture) : "–"));
        var t = new FormattedText(string.Join("   ", parts), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface.Default, 12, Brushes.White);

        var p = Plot;
        double x = Math.Clamp(X(h) + 8, p.X, p.Right - t.Width - 12);
        var box = new Rect(x, p.Y + 2, t.Width + 12, t.Height + 6);
        ctx.FillRectangle(new SolidColorBrush(Color.Parse("#1F2937"), 0.9), box, 4);
        ctx.DrawText(t, new Point(box.X + 6, box.Y + 3));
        ctx.DrawLine(GridPen, new Point(X(h), box.Bottom), new Point(X(h), p.Bottom));
    }

    private static FormattedText Text(string s, double size = 11) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, size, TextBrush);

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var d = DateAt(e.GetPosition(this));
        if (d != _hover)
        {
            _hover = d;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = null;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (DateAt(e.GetPosition(this)) is { } d && DateClickedCommand?.CanExecute(d) == true)
            DateClickedCommand.Execute(d);
    }
}
