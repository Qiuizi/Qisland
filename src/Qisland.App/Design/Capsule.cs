using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Qisland.Core;

namespace Qisland.App.Design;

/// <summary>
/// 胶囊（H/2）与圆角矩形（R2=6）两种形状：左右内边距按公式（图标侧收紧），上下不手写。
/// 文档：docs/design/capsule-alignment-and-elevation.md 第 2.4 节、texture-redesign.md §4.1。
/// </summary>
public static class Capsule
{
    /// <summary>
    /// 把 Border 变成高为 height 的胶囊：高度、圆角 H/2、左右 Padding 按公式；上下 0。
    /// 只给胶囊类控件用（开关、分段、chip / 标签、每屏最多一个主操作、岛本体）；
    /// 按钮、输入框、列表行底板等用 <see cref="Rect"/>。
    /// leadingIcon / trailingIcon 表示哪一侧紧贴图标，那一侧用更小的 padding。
    /// </summary>
    public static Border Apply(Border border, double height, bool leadingIcon, bool trailingIcon = false)
        => Shape(border, height, DesignMetrics.Radius.Capsule(height), leadingIcon, trailingIcon);

    /// <summary>
    /// 把 Border 变成高为 height 的圆角矩形（默认 R2=6）：高度、圆角 = radius、左右 Padding 按公式；
    /// 上下 0。leadingIcon / trailingIcon 表示哪一侧紧贴图标，那一侧用更小的 padding。
    /// </summary>
    public static Border Rect(Border border, double height, bool leadingIcon = false, bool trailingIcon = false, double radius = DesignMetrics.Radius.Control)
        => Shape(border, height, radius, leadingIcon, trailingIcon);

    /// <summary>Apply / Rect 共用的形状逻辑，避免两份实现走偏。</summary>
    private static Border Shape(Border border, double height, double radius, bool leadingIcon, bool trailingIcon)
    {
        var textPad = DesignMetrics.CapsulePadding(height, false);
        var iconPad = DesignMetrics.CapsulePadding(height, true);

        border.Height = height;
        border.CornerRadius = new CornerRadius(radius);
        border.Padding = new Thickness(leadingIcon ? iconPad : textPad, 0, trailingIcon ? iconPad : textPad, 0);
        border.SnapsToDevicePixels = true;
        // 保险：固定高度后，子元素若仍是默认的 Stretch，在横向 StackPanel / Grid 里会从顶部开始画，
        // 文字和图标就贴顶了。形状只有一个内容块，统一让它在本高度内垂直居中。
        if (border.Child is FrameworkElement child && child.VerticalAlignment == VerticalAlignment.Stretch)
            child.VerticalAlignment = VerticalAlignment.Center;
        return border;
    }

    /// <summary>
    /// 构造「字形图标 + 文字」的水平排列：图标字号随文字、间距按图标类型取公式值，
    /// 两侧都走 Align 的光学对齐（共用文字参考线）。返回的 StackPanel 可直接放进胶囊。
    /// </summary>
    public static StackPanel IconLabel(
        string glyph,
        string text,
        double fontSize,
        bool tile = false,
        Brush? foreground = null)
    {
        var icon = new TextBlock
        {
            Text = glyph,
            FontFamily = Theme.Icons,
            FontSize = DesignMetrics.IconSize(fontSize),
            Foreground = foreground,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Align.Icon(icon, fontSize, Align.IsCjk(text));

        var label = new TextBlock
        {
            Text = text,
            FontFamily = Theme.Text,
            FontSize = fontSize,
            Foreground = foreground,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(DesignMetrics.IconTextGap(fontSize, tile), 0, 0, 0),
        };
        Align.Text(label);

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Children.Add(icon);
        panel.Children.Add(label);
        return panel;
    }
}
