namespace Qisland.Core;

/// <summary>
/// 岛的接触影和环境影。每层软影沿用 Elevation 的轮廓分布，外圈逐步减淡。
/// 扩展值是单侧模糊范围，独立于岛体的鼠标命中区域。
/// </summary>
public static class IslandShadow
{
    public const int ContactContours = 6, AmbientContours = 12;
    public const double AmbientSpread = 16, AmbientDrop = 12;
    public const double BottomExtent = AmbientSpread + AmbientDrop;

    public static ElevationSpec Contact(double progress)
    {
        var p = Math.Clamp(progress, 0, 1);
        var opacity = 0.24 + 0.02 * p;
        return new(ContactContours, 3.5 + p, 2 + 1.5 * p, opacity, opacity);
    }

    public static ElevationSpec Ambient(double progress)
    {
        var p = Math.Clamp(progress, 0, 1);
        var opacity = 0.20 * p;
        return new(AmbientContours, 4 + (AmbientSpread - 4) * p, 2 + (AmbientDrop - 2) * p, opacity, opacity);
    }

    public static double ContourOpacity(int index, ElevationSpec spec)
    {
        // 各权重和为 1，按 Elevation 的透射率公式叠加。最外一圈的透明度最低。
        var weight = 2.0 * (spec.N - index) / (spec.N * (spec.N + 1));
        return 1 - Math.Pow(1 - spec.ALight, weight);
    }

    /// <summary>
    /// 软影的外沿包络（相对胶囊四边外扩 Spread、下移 Drop、圆角加 Spread）：两层影里取更外的那个。
    /// 阴影画在岛窗口里面，窗口区域要整块罩住这层包络，否则区域会把软影裁掉。
    /// </summary>
    public static (double Spread, double Drop) Hull(double progress)
    {
        var ambient = Ambient(progress);
        var contact = Contact(progress);
        return (Math.Max(ambient.S, contact.S), Math.Max(ambient.D, contact.D));
    }
}
