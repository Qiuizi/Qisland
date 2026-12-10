using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Qisland.App.Design;

internal sealed class FluentScrollThumb : Border
{
    public static readonly DependencyProperty OrientationProperty = ScrollBar.OrientationProperty.AddOwner(typeof(FluentScrollThumb),
        new FrameworkPropertyMetadata(Orientation.Vertical, (d, _) => ((FluentScrollThumb)d).Orient()));

    public static readonly DependencyProperty ExpandedProperty = DependencyProperty.Register(nameof(Expanded), typeof(bool), typeof(FluentScrollThumb),
        new FrameworkPropertyMetadata(false, (d, _) => ((FluentScrollThumb)d).Paint(((FluentScrollThumb)d).IsLoaded)));

    public Orientation Orientation { get => (Orientation)GetValue(OrientationProperty); set => SetValue(OrientationProperty, value); }
    public bool Expanded { get => (bool)GetValue(ExpandedProperty); set => SetValue(ExpandedProperty, value); }

    public FluentScrollThumb()
    {
        IsHitTestVisible = false;
        SizeChanged += (_, e) => CornerRadius = new CornerRadius(Math.Min(e.NewSize.Width, e.NewSize.Height) / 2);
        Orient();
    }

    private void Orient()
    {
        BeginAnimation(WidthProperty, null);
        BeginAnimation(HeightProperty, null);
        Width = Height = double.NaN;
        HorizontalAlignment = Orientation == Orientation.Vertical ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        VerticalAlignment = Orientation == Orientation.Vertical ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        Paint(animate: false);
    }

    private void Paint(bool animate)
    {
        Motion.Hover(this, Orientation == Orientation.Vertical ? WidthProperty : HeightProperty, Expanded ? 7 : 3, animate);
        Motion.Hover(this, OpacityProperty, Expanded ? 1 : 0.58, animate);
    }
}
