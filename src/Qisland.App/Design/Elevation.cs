using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Qisland.Core;
using ElevationLevel = Qisland.Core.Elevation;

namespace Qisland.App.Design;

/// <summary>
/// 多层阴影：返回一个只含叠层 Border 的 Grid（自身不接收命中，也绝不包住内容），
/// 由调用方作为内容的兄弟元素放在内容后面。文档：docs/design/capsule-alignment-and-elevation.md 第 3 节。
/// </summary>
public static class Elevation
{
    /// <summary>
    /// 按层级生成阴影层。margin 是内容表面在同一父容器里的 Margin；
    /// 每层在它外面再扩 k_i、下移 d_i（d_i 用 TranslateTransform 效果等价地写进 Margin）。
    /// </summary>
    public static Grid Build(ElevationLevel level, CornerRadius r, Thickness margin, bool dark, double dpiScale)
    {
        var grid = new Grid
        {
            IsHitTestVisible = false,
            SnapsToDevicePixels = true,
        };

        var effective = DesignMetrics.EffectiveLayers(level, dpiScale);
        if (effective <= 0) return grid;

        // 高 DPI 下减少层数：用 N_eff 重新摊平 t，边缘总浓度仍是 A。
        var spec = DesignMetrics.Get(level) with { N = effective };
        var alpha = DesignMetrics.LayerAlpha(spec, dark);
        var brush = new SolidColorBrush(Color.FromArgb(
            (byte)Math.Round(alpha * 255, MidpointRounding.AwayFromZero), 0, 0, 0));
        brush.Freeze();

        for (var i = 0; i < effective; i++)
        {
            var (spread, drop) = DesignMetrics.ShadowLayer(i, spec);
            grid.Children.Add(new Border
            {
                IsHitTestVisible = false,
                Background = brush,
                CornerRadius = new CornerRadius(
                    Math.Max(0, r.TopLeft + spread),
                    Math.Max(0, r.TopRight + spread),
                    Math.Max(0, r.BottomRight + spread),
                    Math.Max(0, r.BottomLeft + spread)),
                Margin = new Thickness(
                    margin.Left - spread,
                    margin.Top - spread + drop,
                    margin.Right - spread,
                    margin.Bottom - spread - drop),
            });
        }

        return grid;
    }
}
