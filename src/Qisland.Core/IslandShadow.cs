namespace Qisland.Core;

/// <summary>
/// 岛的投影：收起用 E2、展开用 E4（参数见 DesignMetrics），层内按 t^1.6 扩展、t 下移，
/// 叠起来就是从胶囊边缘向外连续变淡的软影。左右、上下扩得一样，只整体往下挪一点点。
/// 收起时扩展必须落在窗口区域的余量里（左右 6、下 11 DIP），否则会被区域硬切成一块直边的板。
/// </summary>
public static class IslandShadow
{
    /// <summary>最大层数（E4）。收起时只用 E2 的前 4 层；保留这个常量是为了让岛一次建满所有阴影 Path。</summary>
    public const int Layers = 8;

    public static readonly double CollapsedSpread = DesignMetrics.Get(Elevation.E2).S;
    public static readonly double ExpandedSpread = DesignMetrics.Get(Elevation.E4).S;
    public static readonly double CollapsedDrop = DesignMetrics.Get(Elevation.E2).D;
    public static readonly double ExpandedDrop = DesignMetrics.Get(Elevation.E4).D;

    private static readonly ElevationSpec Collapsed = DesignMetrics.Get(Elevation.E2);
    private static readonly ElevationSpec Expanded = DesignMetrics.Get(Elevation.E4);

    /// <summary>展开进度 p 对应的 E2→E4 插值规格。</summary>
    public static ElevationSpec Spec(double progress) => DesignMetrics.Lerp(Collapsed, Expanded, progress);

    /// <summary>展开进度 p 对应的实际层数（高 DPI 与层数上限由调用方按需再处理）。</summary>
    public static int LayerCount(double progress) => Spec(progress).N;

    public static (double spread, double drop) Size(double progress)
    {
        var spec = Spec(progress);
        return (spec.S, spec.D);
    }

    /// <summary>第 i 层（0 最小）的矩形和圆角；超出当前层数的层返回空矩形。</summary>
    public static (double x, double y, double w, double h, double r) Layer(int i, double left, double top, double w, double h, double r, double progress)
    {
        var spec = Spec(progress);
        if (i < 0 || i >= spec.N) return (left, top, 0, 0, 0);
        var (spread, drop) = DesignMetrics.ShadowLayer(i, spec);
        return (left - spread, top - spread + drop, w + 2 * spread, h + 2 * spread, r + spread);
    }

    /// <summary>
    /// 每层透明度（0–255）：按主题给的边缘总浓度，叠 N 层后正好等于这个浓度。
    /// 保留原来的签名（按最大层数）；岛内按当前实际层数用下面的重载。
    /// </summary>
    public static byte Alpha(byte themeAlpha) => Alpha(themeAlpha, Layers);

    public static byte Alpha(byte themeAlpha, int layers)
    {
        if (layers <= 0) return 0;
        var a = Math.Clamp(themeAlpha * 1.2 / 255.0, 0, 1);
        var perLayer = 1 - Math.Pow(1 - a, 1.0 / layers);
        return (byte)Math.Clamp(Math.Round(perLayer * 255, MidpointRounding.AwayFromZero), 0, 255);
    }
}
