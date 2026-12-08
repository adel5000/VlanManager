using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace VlanManager.App;

/// <summary>Lays children out left to right, wrapping onto new lines.</summary>
public sealed partial class WrapPanel : Panel
{
    public double Spacing { get; set; } = 6;

    protected override Size MeasureOverride(Size available)
    {
        foreach (var child in Children) child.Measure(new Size(available.Width, double.PositiveInfinity));
        return Layout(available.Width, null);
    }

    protected override Size ArrangeOverride(Size final)
    {
        Layout(final.Width, (child, at) => child.Arrange(new Rect(at, child.DesiredSize)));
        return final;
    }

    private Size Layout(double width, Action<UIElement, Point>? place)
    {
        double x = 0, y = 0, line = 0, widest = 0;
        foreach (var child in Children)
        {
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > width)
            {
                x = 0;
                y += line + Spacing;
                line = 0;
            }
            place?.Invoke(child, new Point(x, y));
            x += size.Width + Spacing;
            line = Math.Max(line, size.Height);
            widest = Math.Max(widest, x - Spacing);
        }
        return new Size(widest, y + line);
    }
}
