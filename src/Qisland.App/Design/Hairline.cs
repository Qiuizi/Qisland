using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Qisland.App.Design;

/// <summary>随窗口 DPI 换算的一物理像素描边或水平分隔线。</summary>
internal sealed class Hairline : Border
{
    private bool _divider;

    public bool Divider
    {
        get => _divider;
        set { _divider = value; ApplyDpi(VisualTreeHelper.GetDpi(this)); }
    }

    public Hairline()
    {
        SnapsToDevicePixels = true;
        ApplyDpi(VisualTreeHelper.GetDpi(this));
        Loaded += (_, _) => ApplyDpi(VisualTreeHelper.GetDpi(this));
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ApplyDpi(newDpi);
    }

    private void ApplyDpi(DpiScale dpi)
    {
        BorderThickness = Divider ? new Thickness(0) : new Thickness(1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY, 1 / dpi.DpiScaleX, 1 / dpi.DpiScaleY);
        if (Divider) Height = 1 / dpi.DpiScaleY;
    }
}
