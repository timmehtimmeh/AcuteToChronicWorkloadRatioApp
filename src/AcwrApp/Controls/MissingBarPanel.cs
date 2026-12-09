using Avalonia;
using Avalonia.Controls;

namespace AcwrApp.Controls;

/// <summary>
/// Lays out the "missing RPE/TSS" bar: the first child is the title, the last is the Stop highlighting button and
/// the ones in between are the workouts, which flow into rows. It tries three arrangements and uses whichever is
/// shortest at the current width (ties go to the earlier one):
/// <list type="number">
/// <item>one row: title, the workouts, then the button on the right;</item>
/// <item>title on top, the workouts across the full width, the button at the bottom right (at the end of the
/// last row of workouts if there's room for it there);</item>
/// <item>title and button on the top row, the workouts across the full width below.</item>
/// </list>
/// </summary>
public sealed class MissingBarPanel : Panel
{
    public static readonly StyledProperty<double> ItemSpacingProperty =
        AvaloniaProperty.Register<MissingBarPanel, double>(nameof(ItemSpacing), 14);

    public static readonly StyledProperty<double> LineSpacingProperty =
        AvaloniaProperty.Register<MissingBarPanel, double>(nameof(LineSpacing), 2);

    public static readonly StyledProperty<double> SectionSpacingProperty =
        AvaloniaProperty.Register<MissingBarPanel, double>(nameof(SectionSpacing), 6);

    static MissingBarPanel() =>
        AffectsMeasure<MissingBarPanel>(ItemSpacingProperty, LineSpacingProperty, SectionSpacingProperty);

    public double ItemSpacing { get => GetValue(ItemSpacingProperty); set => SetValue(ItemSpacingProperty, value); }
    public double LineSpacing { get => GetValue(LineSpacingProperty); set => SetValue(LineSpacingProperty, value); }
    public double SectionSpacing { get => GetValue(SectionSpacingProperty); set => SetValue(SectionSpacingProperty, value); }

    /// <summary>Which arrangement was picked last time (1–3), for tests.</summary>
    public int ChosenLayout { get; private set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var c in Children) c.Measure(Size.Infinity);
        double width = double.IsInfinity(availableSize.Width)
            ? Children.Sum(c => c.DesiredSize.Width + ItemSpacing)
            : availableSize.Width;
        var (_, size, _) = Best(width);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (layout, size, rects) = Best(finalSize.Width);
        ChosenLayout = layout;
        for (int i = 0; i < Children.Count; i++) Children[i].Arrange(rects[i]);
        return new Size(finalSize.Width, size.Height);
    }

    private (int Layout, Size Size, Rect[] Rects) Best(double width)
    {
        (int, Size, Rect[])? best = null;
        for (int layout = 1; layout <= 3; layout++)
        {
            if (Arrange(layout, width) is not { } r) continue;
            if (best is null || r.Size.Height < best.Value.Item2.Height - 0.5) best = (layout, r.Size, r.Rects);
        }
        return best ?? (2, default, Children.Select(_ => default(Rect)).ToArray());
    }

    /// <summary>Positions for one arrangement, or null if it can't fit at this width.</summary>
    private (Size Size, Rect[] Rects)? Arrange(int layout, double width)
    {
        int n = Children.Count;
        if (n < 2) return null;
        var rects = new Rect[n];
        var title = Children[0].DesiredSize;
        var button = Children[n - 1].DesiredSize;
        var items = Enumerable.Range(1, n - 2).Select(i => Children[i].DesiredSize).ToList();

        switch (layout)
        {
            case 1:
            {
                double listX = title.Width + SectionSpacing * 2;
                double listW = width - listX - button.Width - SectionSpacing * 2;
                if (listW < items.Select(s => s.Width).DefaultIfEmpty(0).Max()) return null;
                var (listRects, listH, _) = Flow(items, listW);
                double h = Math.Max(Math.Max(title.Height, button.Height), listH);
                rects[0] = new Rect(0, (h - title.Height) / 2, title.Width, title.Height);
                for (int i = 0; i < listRects.Count; i++)
                    rects[i + 1] = listRects[i].Translate(new Vector(listX, (h - listH) / 2));
                rects[n - 1] = new Rect(width - button.Width, (h - button.Height) / 2, button.Width, button.Height);
                return (new Size(width, h), rects);
            }
            case 2:
            {
                if (items.Any(s => s.Width > width) || title.Width > width) return null;
                rects[0] = new Rect(0, 0, title.Width, title.Height);
                double top = title.Height + SectionSpacing;
                var (listRects, listH, lastLine) = Flow(items, width);
                for (int i = 0; i < listRects.Count; i++) rects[i + 1] = listRects[i].Translate(new Vector(0, top));
                double h;
                // On the last row of workouts if it has room, otherwise on its own row underneath.
                if (listRects.Count > 0 && lastLine.Right + SectionSpacing * 2 + button.Width <= width)
                {
                    double y = top + lastLine.Y + (lastLine.Height - button.Height) / 2;
                    rects[n - 1] = new Rect(width - button.Width, Math.Max(top, y), button.Width, button.Height);
                    h = Math.Max(top + listH, rects[n - 1].Bottom);
                }
                else
                {
                    double y = top + listH + (listRects.Count > 0 ? SectionSpacing : 0);
                    rects[n - 1] = new Rect(width - button.Width, y, button.Width, button.Height);
                    h = y + button.Height;
                }
                return (new Size(width, h), rects);
            }
            default:
            {
                if (title.Width + SectionSpacing * 2 + button.Width > width || items.Any(s => s.Width > width)) return null;
                double head = Math.Max(title.Height, button.Height);
                rects[0] = new Rect(0, (head - title.Height) / 2, title.Width, title.Height);
                rects[n - 1] = new Rect(width - button.Width, (head - button.Height) / 2, button.Width, button.Height);
                double top = head + SectionSpacing;
                var (listRects, listH, _) = Flow(items, width);
                for (int i = 0; i < listRects.Count; i++) rects[i + 1] = listRects[i].Translate(new Vector(0, top));
                return (new Size(width, listRects.Count > 0 ? top + listH : head), rects);
            }
        }
    }

    /// <summary>Flows the workouts into rows of the given width. Returns their positions, the total height and
    /// the extent of the last row.</summary>
    private (List<Rect> Rects, double Height, Rect LastLine) Flow(IReadOnlyList<Size> items, double width)
    {
        var rects = new List<Rect>();
        double x = 0, y = 0, lineH = 0;
        int lineStart = 0;
        void EndLine()
        {
            // Centre each item in its row.
            for (int j = lineStart; j < rects.Count; j++)
                rects[j] = rects[j].WithY(y + (lineH - rects[j].Height) / 2);
        }
        for (int i = 0; i < items.Count; i++)
        {
            var s = items[i];
            if (x > 0 && x + s.Width > width)
            {
                EndLine();
                y += lineH + LineSpacing;
                x = 0;
                lineH = 0;
                lineStart = i;
            }
            rects.Add(new Rect(x, y, s.Width, s.Height));
            x += s.Width + ItemSpacing;
            lineH = Math.Max(lineH, s.Height);
        }
        EndLine();
        double lastRight = rects.Count > 0 ? rects[^1].Right : 0;
        return (rects, rects.Count > 0 ? y + lineH : 0, new Rect(0, y, lastRight, lineH));
    }
}
