using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace AcwrApp.Controls;

/// <summary>
/// A vertical stack that only shows the children that fit completely in the height it's given, so nothing spills over
/// what's below (such as a day's ratio pills). When some don't fit, a "+2 more" line takes the last slot, or
/// "3 workouts" when none fit at all.
/// </summary>
public sealed class FitStackPanel : Panel
{
    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<FitStackPanel, double>(nameof(Spacing), 2);
    public static readonly StyledProperty<IBrush?> MoreBrushProperty =
        AvaloniaProperty.Register<FitStackPanel, IBrush?>(nameof(MoreBrush), Brushes.Gray);

    public static readonly DirectProperty<FitStackPanel, int> HiddenCountProperty =
        AvaloniaProperty.RegisterDirect<FitStackPanel, int>(nameof(HiddenCount), p => p.HiddenCount);

    /// <summary>Whether a "+2 more" line says what didn't fit (on by default). Off: the extra lines just aren't shown.</summary>
    public static readonly StyledProperty<bool> ShowMoreProperty =
        AvaloniaProperty.Register<FitStackPanel, bool>(nameof(ShowMore), true);

    public double Spacing { get => GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }
    public bool ShowMore { get => GetValue(ShowMoreProperty); set => SetValue(ShowMoreProperty, value); }
    public IBrush? MoreBrush { get => GetValue(MoreBrushProperty); set => SetValue(MoreBrushProperty, value); }

    private const double MoreFontSize = 10.5;
    private int _hidden;

    /// <summary>The "+2 more" line: a visual child of the panel's own, not one of the items.</summary>
    private readonly TextBlock _more = new() { FontSize = MoreFontSize, IsHitTestVisible = false };

    /// <summary>How many children didn't fit at the last layout.</summary>
    public int HiddenCount { get => _hidden; private set => SetAndRaise(HiddenCountProperty, ref _hidden, value); }

    static FitStackPanel()
    {
        AffectsMeasure<FitStackPanel>(SpacingProperty, ShowMoreProperty);
    }

    public FitStackPanel()
    {
        ClipToBounds = true;
        VisualChildren.Add(_more);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MoreBrushProperty) _more.Foreground = MoreBrush;
    }

    private double MoreHeight => new FormattedText("+9 more", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        Typeface.Default, MoreFontSize, Brushes.Gray).Height;

    /// <summary>How many children to show in <paramref name="height"/>, whether a "more" line goes below them, and the height used.</summary>
    private (int Shown, bool More, double Used) Fit(double height)
    {
        var kids = Children.Where(c => c.IsVisible).ToList();
        double Stack(int k) => kids.Take(k).Sum(c => c.DesiredSize.Height) + Spacing * Math.Max(0, k - 1);

        int all = 0;
        while (all < kids.Count && Stack(all + 1) <= height + 0.5) all++;
        if (all == kids.Count || !ShowMore) return (all, false, Stack(all));

        // Not all fit: leave room for the "more" line.
        double room = height - MoreHeight;
        if (room < -0.5) return (0, false, 0);
        int k = 0;
        while (k < kids.Count && Stack(k + 1) + Spacing <= room + 0.5) k++;
        double used = k > 0 ? Stack(k) + Spacing : 0;
        return (k, true, used + MoreHeight);
    }

    protected override Size MeasureOverride(Size available)
    {
        if (!VisualChildren.Contains(_more)) VisualChildren.Add(_more);
        foreach (var c in Children) c.Measure(new Size(available.Width, double.PositiveInfinity));
        var (shown, _, used) = Fit(available.Height);
        double width = Children.Where(c => c.IsVisible).Take(shown).Select(c => c.DesiredSize.Width).DefaultIfEmpty(0).Max();
        return new Size(width, used);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (shown, more, _) = Fit(final.Height);
        double y = 0;
        int i = 0, hidden = 0;
        foreach (var c in Children)
        {
            if (!c.IsVisible) continue;
            if (i++ < shown)
            {
                c.Arrange(new Rect(0, y, final.Width, c.DesiredSize.Height));
                y += c.DesiredSize.Height + Spacing;
            }
            else
            {
                hidden++;
                c.Arrange(new Rect(0, final.Height + 1000, 0, 0)); // out of sight (and clipped)
            }
        }
        HiddenCount = hidden;
        _more.IsVisible = more && hidden > 0;
        if (_more.IsVisible)
        {
            int total = shown + hidden;
            _more.Text = shown > 0 ? $"+{hidden} more" : total == 1 ? "1 workout" : $"{total} workouts";
            _more.Measure(new Size(final.Width, double.PositiveInfinity));
            _more.Arrange(new Rect(2, shown > 0 ? y : 0, Math.Max(0, final.Width - 2), _more.DesiredSize.Height));
        }
        return final;
    }
}
