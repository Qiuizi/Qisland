namespace Qisland.Core;

/// <summary>
/// 岛的点击命中判定：和渲染共用同一份圆角胶囊 / 圆形气泡几何，只把「看得见、点得到的本体」算作命中。
/// 软影、悬停容差、窗口矩形都不在这里——它们不是可点击的真实形体。
/// 坐标一律是窗口内 DIP（左上角为原点），由调用方完成物理像素 → DIP、窗口位置与位移的换算。
/// </summary>
public static class IslandHit
{
    /// <summary>点是否落在圆角矩形内（圆角半径按短边一半夹紧，和 WPF RectangleGeometry 的圆角一致）。</summary>
    public static bool InRoundedRect(double x, double y, double left, double top, double width, double height, double radius)
    {
        if (width <= 0 || height <= 0) return false;
        if (x < left || x > left + width || y < top || y > top + height) return false;
        var r = Math.Clamp(radius, 0, Math.Min(width, height) / 2);
        if (r <= 0) return true;
        // 圆心取圆角矩形内部离该点最近的「圆角圆心格」上的点：在直边带里距离为 0，在圆角区就是到该角圆心的距离。
        var cx = Math.Clamp(x, left + r, left + width - r);
        var cy = Math.Clamp(y, top + r, top + height - r);
        var dx = x - cx;
        var dy = y - cy;
        return dx * dx + dy * dy <= r * r + 1e-9;
    }

    /// <summary>点是否落在圆内（气泡 / 侧边小圆）。</summary>
    public static bool InCircle(double x, double y, double centerX, double centerY, double radius)
    {
        if (radius <= 0) return false;
        var dx = x - centerX;
        var dy = y - centerY;
        return dx * dx + dy * dy <= radius * radius + 1e-9;
    }

    /// <summary>
    /// 悬停判定：在真实圆角形状外再放宽 <paramref name="slop"/> DIP（给「够得着」的容差），
    /// 只用于胀大 / 悬停展开等触发，不参与点击穿透。
    /// </summary>
    public static bool InHoverRoundedRect(double x, double y, double left, double top, double width, double height, double radius, double slop)
    {
        if (slop < 0) slop = 0;
        return InRoundedRect(x, y, left - slop, top - slop, width + 2 * slop, height + 2 * slop, radius + slop);
    }
}