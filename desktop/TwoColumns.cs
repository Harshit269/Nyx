using System.Windows;
using System.Windows.Controls;

namespace PhoneBridge;

/// <summary>Cards side by side, each as tall as it needs: opening one moves only the cards under it.</summary>
public sealed class TwoColumns : Panel
{
    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 800 : available.Width;
        return new Size(width, Lay(width, arrange: false));
    }

    protected override Size ArrangeOverride(Size final)
    {
        Lay(final.Width, arrange: true);
        return final;
    }

    double Lay(double width, bool arrange)
    {
        double half = width / 2;
        var bottom = new double[2];
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var c = InternalChildren[i];
            if (!arrange) c.Measure(new Size(half, double.PositiveInfinity));
            int col = i % 2;
            if (arrange) c.Arrange(new Rect(col * half, bottom[col], half, c.DesiredSize.Height));
            bottom[col] += c.DesiredSize.Height;
        }
        return Math.Max(bottom[0], bottom[1]);
    }
}
