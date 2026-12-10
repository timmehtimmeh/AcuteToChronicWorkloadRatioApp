using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace AcwrApp.Controls;

/// <summary>
/// A small circular progress indicator: a faint track with an arc that fills clockwise from the top
/// (<see cref="Value"/>, 0–1), a short arc that spins while <see cref="IsIndeterminate"/>, or a full ring with a tick
/// when <see cref="IsDone"/>.
/// </summary>
public sealed class ProgressRing : Control
{
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<ProgressRing, double>(nameof(Value));
    public static readonly StyledProperty<bool> IsIndeterminateProperty =
        AvaloniaProperty.Register<ProgressRing, bool>(nameof(IsIndeterminate));
    public static readonly StyledProperty<bool> IsDoneProperty =
        AvaloniaProperty.Register<ProgressRing, bool>(nameof(IsDone));
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<ProgressRing, IBrush?>(nameof(Foreground), Brushes.White);
    public static readonly StyledProperty<double> ThicknessProperty =
        AvaloniaProperty.Register<ProgressRing, double>(nameof(Thickness), 2.6);

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public bool IsIndeterminate { get => GetValue(IsIndeterminateProperty); set => SetValue(IsIndeterminateProperty, value); }
    public bool IsDone { get => GetValue(IsDoneProperty); set => SetValue(IsDoneProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public double Thickness { get => GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }

    private DispatcherTimer? _spin;
    private double _angle;
    private bool _attached;

    static ProgressRing()
    {
        AffectsRender<ProgressRing>(ValueProperty, IsIndeterminateProperty, IsDoneProperty, ForegroundProperty, ThicknessProperty);
    }

    public ProgressRing()
    {
        Width = Height = 20;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsIndeterminateProperty || change.Property == IsVisibleProperty || change.Property == IsDoneProperty)
            UpdateSpin();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        UpdateSpin();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        _spin?.Stop();
    }

    private void UpdateSpin()
    {
        bool spin = IsIndeterminate && !IsDone && IsVisible && _attached;
        if (spin && _spin == null)
        {
            _spin = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) =>
            {
                _angle = (_angle + 6) % 360; // one turn a second
                InvalidateVisual();
            });
        }
        if (spin) _spin!.Start(); else _spin?.Stop();
    }

    public override void Render(DrawingContext ctx)
    {
        var brush = Foreground ?? Brushes.White;
        double t = Thickness, size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= t * 2) return;
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        double r = size / 2 - t / 2;

        var faint = new Pen(new SolidColorBrush(Colors.White, 0.3), t);
        if (brush is ISolidColorBrush sc) faint = new Pen(new SolidColorBrush(sc.Color, sc.Opacity * 0.3), t);
        var strong = new Pen(brush, t, lineCap: PenLineCap.Round);

        if (IsDone)
        {
            ctx.DrawEllipse(null, new Pen(brush, t), c, r, r);
            // Tick, sized to the ring.
            var tick = new StreamGeometry();
            using (var g = tick.Open())
            {
                g.BeginFigure(new Point(c.X - r * 0.45, c.Y + r * 0.03), false);
                g.LineTo(new Point(c.X - r * 0.12, c.Y + r * 0.36));
                g.LineTo(new Point(c.X + r * 0.48, c.Y - r * 0.32));
                g.EndFigure(false);
            }
            ctx.DrawGeometry(null, new Pen(brush, t * 0.95, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), tick);
            return;
        }

        ctx.DrawEllipse(null, faint, c, r, r);
        if (IsIndeterminate)
            DrawArc(ctx, strong, c, r, _angle, 95);
        else if (Value > 0)
            // At least a short stub, so the first few percent of a long download are visible.
            DrawArc(ctx, strong, c, r, 0, Math.Max(Math.Clamp(Value, 0, 1) * 360, 14));
    }

    /// <summary>An arc starting <paramref name="startDeg"/> clockwise from 12 o'clock.</summary>
    private static void DrawArc(DrawingContext ctx, IPen pen, Point c, double r, double startDeg, double sweepDeg)
    {
        if (sweepDeg >= 359.9)
        {
            ctx.DrawEllipse(null, pen, c, r, r);
            return;
        }
        static Point At(Point c, double r, double deg)
        {
            double a = (deg - 90) * Math.PI / 180;
            return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a));
        }
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(At(c, r, startDeg), false);
            g.ArcTo(At(c, r, startDeg + sweepDeg), new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise);
            g.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, geo);
    }
}
