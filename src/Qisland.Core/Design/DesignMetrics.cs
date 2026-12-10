namespace Qisland.Core;

/// <summary>
/// 设计 tokens 与纯数学公式的唯一来源（不依赖 WPF，SelfTest 可直接测）。
/// 数值与公式见 docs/design/capsule-alignment-and-elevation.md 第 2、3、5、6 节。
/// </summary>
public static class DesignMetrics
{
    /// <summary>4pt 网格（以 8pt 为主）。</summary>
    public static class Space
    {
        public const double Hairline = 2;
        public const double Xs = 4;
        public const double S = 6;
        public const double M = 8;
        public const double L = 12;
        public const double Xl = 16;
        public const double Xxl = 20;
        public const double Xxxl = 24;
        public const double Max = 32;

        public static readonly IReadOnlyList<double> All = [2, 4, 6, 8, 12, 16, 20, 24, 32];
    }

    /// <summary>控件高度。</summary>
    public static class ControlHeight
    {
        public const double XS = 24;
        public const double S = 28;
        public const double M = 32;
        public const double L = 36;
    }

    public static class Switch
    {
        public const double Width = 40;
        public const double Height = 20;
        public const double Knob = 12;
        public const double HoverKnob = 14;
        public const double PressedWidth = 16;
        public const double Inset = 4;
    }

    /// <summary>圆角。圆角规则见 docs/design/texture-redesign.md §4.1。</summary>
    public static class Radius
    {
        /// <summary>R1 卡片 / 弹层。</summary>
        public const double Card = 10;
        /// <summary>R2 控件（按钮、输入框、下拉、列表行底板）。</summary>
        public const double Control = 6;
        /// <summary>R3 内层底板下限。</summary>
        public const double InnerMin = 4;
        public const double Sheet = 18;
        /// <summary>R0 窗口。</summary>
        public const double Window = 8;

        /// <summary>
        /// 胶囊 R = H/2。只用于开关、分段控件、筛选 chip / 标签、每屏最多一个主操作和岛本体
        /// （texture-redesign §4.1）。
        /// </summary>
        public static double Capsule(double h) => h / 2;

        /// <summary>同心内圆角 = 外圆角 − 内缩，且不小于 <see cref="InnerMin"/>（texture-redesign §4.1 R3）。</summary>
        public static double Inner(double outerRadius, double inset) => Math.Max(InnerMin, outerRadius - inset);
    }

    /// <summary>字号阶梯。</summary>
    public static class TypeRamp
    {
        public const double Caption = 11;
        public const double Footnote = 11.5;
        public const double Body = 12.5;
        public const double Callout = 13;
        public const double Headline = 13.5;
        public const double Title3 = 15;
        public const double Title2 = 17;
        public const double Title1 = 20;
    }

    public enum IconScaleKind { S, M, L }

    /// <summary>图标相对字号的倍数（Fluent 墨迹约占 em 87%，由 SF Symbols 比例换算）。</summary>
    public static class IconScale
    {
        public const double S = 0.92;
        public const double M = 1.08;
        public const double L = 1.38;

        public static double Of(IconScaleKind kind) => kind switch
        {
            IconScaleKind.S => S,
            IconScaleKind.L => L,
            _ => M,
        };
    }

    private static double RoundAway(double v) => Math.Round(v, MidpointRounding.AwayFromZero);

    /// <summary>
    /// 胶囊左右内边距：文字侧 round(max(8, 0.40H))；图标侧视觉更重，收紧为 round(max(6, 0.30H))。
    /// </summary>
    public static double CapsulePadding(double h, bool iconSide)
        => RoundAway(Math.Max(iconSide ? 6 : 8, (iconSide ? 0.30 : 0.40) * h));

    /// <summary>图标与文字间距：字形 round(max(4, 0.40f))；方块 / 位图 round(0.60f)。</summary>
    public static double IconTextGap(double fontSize, bool tile)
        => tile ? RoundAway(0.60 * fontSize) : RoundAway(Math.Max(4, 0.40 * fontSize));

    /// <summary>图标字号 = f × S/M/L，四舍五入到 0.5。</summary>
    public static double IconSize(double fontSize, IconScaleKind kind = IconScaleKind.M)
        => Math.Round(fontSize * IconScale.Of(kind) * 2, MidpointRounding.AwayFromZero) / 2;

    /// <summary>
    /// 文字垂直光学居中位移（负值 = 上移）。含中文按中文字面中心（k = 0.034），
    /// 纯拉丁按 cap height 中心（k = Baseline − CapsHeight/2 − LineSpacing/2，Segoe UI Variable = 0.064）。
    /// 运行时传入字体度量；量不到时（NaN / 0）退回文档实测常量。
    /// </summary>
    public static double TextNudge(
        double fontSize,
        bool cjk,
        double baseline = double.NaN,
        double capsHeight = double.NaN,
        double lineSpacing = double.NaN)
    {
        var fallback = cjk ? 0.034 : 0.064;
        double k;
        if (cjk)
        {
            k = fallback;
        }
        else if (double.IsFinite(baseline) && baseline > 0 &&
                 double.IsFinite(capsHeight) && capsHeight > 0 &&
                 double.IsFinite(lineSpacing) && lineSpacing > 0)
        {
            k = baseline - capsHeight / 2 - lineSpacing / 2;
        }
        else
        {
            k = fallback;
        }

        // 字体度量异常时不要把人眼可见的偏移放大成错位。
        if (k <= 0 || k > 0.2) k = fallback;
        return -fontSize * k;
    }

    /// <summary>吸附到物理像素：round(v × dpi) / dpi。</summary>
    public static double Snap(double v, double dpiScale)
    {
        if (!(dpiScale > 0) || !double.IsFinite(dpiScale)) return v;
        return Math.Round(v * dpiScale, MidpointRounding.AwayFromZero) / dpiScale;
    }

    /// <summary>同心嵌套：inset = (H − s)/2，内圆角 r = R − inset（≥ 0）。</summary>
    public static (double inset, double innerRadius) Concentric(double outerH, double innerSize)
    {
        var inset = (outerH - innerSize) / 2;
        return (inset, Math.Max(0, outerH / 2 - inset));
    }

    // ───────────── 阴影层级（文档 3.2） ─────────────

    /// <summary>层级表（文档 3.2）。</summary>
    public static ElevationSpec Get(Elevation level) => level switch
    {
        Elevation.E1 => new ElevationSpec(2, 2, 1, 0.16, 0.30),
        Elevation.E2 => new ElevationSpec(4, 5, 1.5, 0.14, 0.28),
        Elevation.E3 => new ElevationSpec(6, 14, 4, 0.14, 0.28),
        Elevation.E4 => new ElevationSpec(8, 16, 4, 0.18, 0.36),
        _ => new ElevationSpec(0, 0, 0, 0, 0),
    };

    /// <summary>
    /// 第 i 层（i = 0..N−1，t = (i+1)/N）：k_i = S·t^1.6（内层密、外层疏），d_i = D·t（越大的层落得越远）。
    /// </summary>
    public static (double spread, double drop) ShadowLayer(int i, ElevationSpec spec)
    {
        if (spec.N <= 0) return (0, 0);
        var t = (Math.Clamp(i, 0, spec.N - 1) + 1.0) / spec.N;
        return (spec.S * Math.Pow(t, 1.6), spec.D * t);
    }

    /// <summary>每层透明度：叠 N 层后边缘总浓度正好为 A。</summary>
    public static double LayerAlpha(Elevation level, bool dark) => LayerAlpha(Get(level), dark);

    public static double LayerAlpha(ElevationSpec spec, bool dark)
    {
        if (spec.N <= 0) return 0;
        var a = Math.Clamp(dark ? spec.ADark : spec.ALight, 0, 1);
        return 1 - Math.Pow(1 - a, 1.0 / spec.N);
    }

    /// <summary>高 DPI 下按物理像素密度减少层数：clamp(floor(S × dpi / 1.5), 2, N)；E0 为 0。</summary>
    public static int EffectiveLayers(Elevation level, double dpiScale)
    {
        var spec = Get(level);
        if (spec.N <= 0) return 0;
        var scale = dpiScale > 0 && double.IsFinite(dpiScale) ? dpiScale : 1.0;
        return Math.Clamp((int)Math.Floor(spec.S * scale / 1.5), 2, spec.N);
    }

    /// <summary>两档阴影之间插值（岛 E2 ↔ 展开 E4）。N 取整，其余线性。</summary>
    public static ElevationSpec Lerp(ElevationSpec a, ElevationSpec b, double p)
    {
        var t = Math.Clamp(double.IsFinite(p) ? p : 0, 0, 1);
        return new ElevationSpec(
            (int)Math.Round(a.N + (b.N - a.N) * t, MidpointRounding.AwayFromZero),
            a.S + (b.S - a.S) * t,
            a.D + (b.D - a.D) * t,
            a.ALight + (b.ALight - a.ALight) * t,
            a.ADark + (b.ADark - a.ADark) * t);
    }

    // ───────────── 动效 tokens（文档第 6 节，本步只定义常量） ─────────────

    public static class Motion
    {
        public const double PressScale = 0.97;
        public const double PressResponse = 0.18;
        public const double PressDampingRatio = 0.80;
        public const int PressMilliseconds = 150;

        public const int HoverMilliseconds = 120;

        public const double ToggleResponse = 0.26;
        public const double ToggleDampingRatio = 0.78;
        public const int ToggleMilliseconds = 220;

        public const int PageMilliseconds = 200;
        public const double PageLift = 8;

        public const double SheetResponse = 0.30;
        public const double SheetDampingRatio = 0.82;
        public const int SheetMilliseconds = 260;
        public const double SheetLift = 10;

        /// <summary>岛展开收起保持现有弹簧：0.32 / 0.72，不改行为。</summary>
        public const double IslandResponse = 0.32;
        public const double IslandDampingRatio = 0.72;
    }
}

/// <summary>阴影层级（文档 3.2）。</summary>
public enum Elevation { E0, E1, E2, E3, E4 }

/// <summary>一层级阴影的完整参数：N 层、扩展 S、下移 D、浅色 / 深色边缘总浓度 A。</summary>
public readonly record struct ElevationSpec(int N, double S, double D, double ALight, double ADark);
