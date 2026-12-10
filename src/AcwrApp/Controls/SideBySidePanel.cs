using Avalonia;
using Avalonia.Controls;

namespace AcwrApp.Controls;

/// <summary>
/// Lays its children out in one row, left to right, for as many as fit the width; the ones after that aren't shown.
/// The first child is always shown. For a line such as "12.4 h  TSS 775" that drops the less important part rather
/// than wrapping or being cut off in a narrow column.
/// </summary>
public sealed class SideBySidePanel : Panel
{
    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<SideBySidePanel, double>(nameof(Spacing), 6);

    public double Spacing { get => GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    static SideBySidePanel()
    {
        AffectsMeasure<SideBySidePanel>(SpacingProperty);
    }

    public SideBySidePanel() => ClipToBounds = true;

    private int _shown;

    protected override Size MeasureOverride(Size available)
    {
        double width = 0, height = 0;
        _shown = 0;
        foreach (var c in Children)
        {
            c.Measure(Size.Infinity);
            if (!c.IsVisible) continue;
            double next = width + (_shown > 0 ? Spacing : 0) + c.DesiredSize.Width;
            if (_shown > 0 && next > available.Width + 0.5) break;
            width = next;
            height = Math.Max(height, c.DesiredSize.Height);
            _shown++;
        }
        return new Size(Math.Min(width, available.Width), height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double x = 0;
        int i = 0;
        foreach (var c in Children)
        {
            if (!c.IsVisible) continue;
            if (i++ < _shown)
            {
                // Bottom-aligned, so text of different sizes shares a baseline (near enough).
                c.Arrange(new Rect(x, final.Height - c.DesiredSize.Height, c.DesiredSize.Width, c.DesiredSize.Height));
                x += c.DesiredSize.Width + Spacing;
            }
            else c.Arrange(new Rect(0, 0, 0, 0));
        }
        return final;
    }
}
