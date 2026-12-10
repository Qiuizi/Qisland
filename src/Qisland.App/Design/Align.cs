using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Qisland.Core;

namespace Qisland.App.Design;

/// <summary>
/// 文字 / 图标的光学对齐：文字按字体度量补偿到参考线，图标先按墨迹包围盒居中再对到同一条参考线。
/// 文档：docs/design/capsule-alignment-and-elevation.md 第 2.1–2.3 节。
/// </summary>
public static class Align
{
    private sealed class TextState
    {
        public Thickness Base;
    }

    private sealed class IconState
    {
        public Thickness Base;
        public double TextSize;
        public bool Cjk;
        public bool BesideUncorrectedText;
        public bool CenterInLineBox;
    }

    private static readonly ConditionalWeakTable<TextBlock, TextState> Texts = new();
    private static readonly ConditionalWeakTable<TextBlock, IconState> Icons = new();
    private static readonly Dictionary<(string family, double size, bool cjk), double> NudgeCache = new();
    private static readonly Dictionary<(string glyph, string font, int weight, double size, bool lineBox), (double dx, double dy)> InkCache = new();

    /// <summary>文本里是否含中文（含中文就看中文字面中心，不看 cap height）。</summary>
    public static bool IsCjk(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var ch in text)
        {
            if ((ch >= '一' && ch <= '鿿') ||
                (ch >= '　' && ch <= '〿') ||
                (ch >= '＀' && ch <= '￯'))
                return true;
        }
        return false;
    }

    /// <summary>设置文字的光学居中边距。保留原 Margin 的左右和内容，只在上下加补偿。</summary>
    public static void Text(TextBlock tb)
    {
        if (tb == null) return;
        if (!Texts.TryGetValue(tb, out var state))
        {
            state = new TextState { Base = tb.Margin };
            Texts.Add(tb, state);
            // 度量 / DPI 要等真正进视觉树才准，Loaded 时再修正一次（幂等：始终从原 Margin 重算）。
            tb.Loaded += (_, _) => ApplyText(tb);
        }
        ApplyText(tb);
    }

    private static void ApplyText(TextBlock tb)
    {
        if (!Texts.TryGetValue(tb, out var state)) return;
        var size = tb.FontSize > 0 ? tb.FontSize : DesignMetrics.TypeRamp.Callout;
        var cjk = IsCjk(tb.Text);
        var nudge = DesignMetrics.Snap(NudgeFor(tb.FontFamily, size, cjk), Dpi(tb));
        tb.Margin = new Thickness(
            state.Base.Left,
            state.Base.Top + nudge,
            state.Base.Right,
            state.Base.Bottom - nudge);
    }

    /// <summary>
    /// 图标（Fluent 字形）按墨迹包围盒居中。相邻文字若已调用 <see cref="Text"/>（默认），
    /// 它的光学中心已经落在几何中线上，图标就不再叠加文字 nudge；只有旁边文字
    /// 没有校正时才传 besideUncorrectedText=true 让图标跟它同一条参考线。
    /// textSize 是旁边文字的字号，不是图标自己的字号；cjk 用来选文字的参考线。
    /// </summary>
    public static void Icon(TextBlock glyph, double textSize, bool cjk = false, bool besideUncorrectedText = false, bool centerInLineBox = false)
    {
        if (glyph == null) return;
        if (!Icons.TryGetValue(glyph, out var state))
        {
            state = new IconState
            {
                Base = glyph.Margin,
                TextSize = textSize,
                Cjk = cjk,
                BesideUncorrectedText = besideUncorrectedText,
            };
            Icons.Add(glyph, state);
            glyph.Loaded += (_, _) =>
            {
                if (Icons.TryGetValue(glyph, out var s))
                    ApplyIcon(glyph, s);
            };
        }
        state.TextSize = textSize;
        state.Cjk = cjk;
        state.BesideUncorrectedText = besideUncorrectedText;
        state.CenterInLineBox = centerInLineBox;
        ApplyIcon(glyph, state);
    }

    private static void ApplyIcon(TextBlock glyph, IconState state)
    {
        var optical = Optical(glyph.Text);
        var size = Math.Round(DesignMetrics.IconSize(state.TextSize) * optical.scale * 2, MidpointRounding.AwayFromZero) / 2;
        size = Math.Max(1, size);
        glyph.FontSize = size;

        var (inkX, inkY) = InkOffset(glyph, size, state.CenterInLineBox);
        var dpi = Dpi(glyph);
        var textNudge = state.BesideUncorrectedText ? NudgeFor(Theme.Text, state.TextSize, state.Cjk) : 0;
        var nudgeY = DesignMetrics.Snap(textNudge + inkY + optical.dy * size, dpi);
        var nudgeX = DesignMetrics.Snap(inkX + optical.dx * size, dpi);

        glyph.Margin = new Thickness(
            state.Base.Left + nudgeX,
            state.Base.Top + nudgeY,
            state.Base.Right - nudgeX,
            state.Base.Bottom - nudgeY);
    }

    /// <summary>会变化的数字统一等宽，避免跳动。</summary>
    public static void Numeric(TextBlock tb) => Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);

    private static double NudgeFor(FontFamily family, double size, bool cjk)
    {
        var key = (family.Source, size, cjk);
        if (NudgeCache.TryGetValue(key, out var cached)) return cached;

        var nudge = DesignMetrics.TextNudge(size, cjk);
        try
        {
            var typeface = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            nudge = DesignMetrics.TextNudge(size, cjk, family.Baseline, typeface.CapsHeight, family.LineSpacing);
        }
        catch
        {
            // 字体不可用时保持文档实测常量。
        }

        if (NudgeCache.Count > 256) NudgeCache.Clear();
        NudgeCache[key] = nudge;
        return nudge;
    }

    /// <summary>单个字形墨迹中心相对 em 方框中心的偏移（DIP）。按 (glyph, size) 缓存。</summary>
    private static (double dx, double dy) InkOffset(TextBlock glyph, double em, bool centerInLineBox)
    {
        var text = glyph.Text;
        if (string.IsNullOrEmpty(text) || em <= 0) return (0, 0);
        var key = (text, glyph.FontFamily.Source, glyph.FontWeight.ToOpenTypeWeight(), em, centerInLineBox);
        if (InkCache.TryGetValue(key, out var cached)) return cached;

        double dx = 0, dy = 0;
        try
        {
            var typeface = new Typeface(glyph.FontFamily, glyph.FontStyle, glyph.FontWeight, glyph.FontStretch);
            var formatted = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                em,
                Brushes.Black,
                Dpi(glyph));
            var bounds = formatted.BuildGeometry(new Point(0, 0)).Bounds;
            if (bounds.Width > 0 && bounds.Height > 0 &&
                double.IsFinite(bounds.Left) && double.IsFinite(bounds.Top))
            {
                // 通知图标位于自动量宽高的 TextBlock，参照它实际使用的行框。
                var width = centerInLineBox ? formatted.WidthIncludingTrailingWhitespace : em;
                var height = centerInLineBox ? formatted.Height : em;
                dx = width / 2 - (bounds.Left + bounds.Width / 2);
                dy = height / 2 - (bounds.Top + bounds.Height / 2);
            }
        }
        catch
        {
            // 字体没有这个字形时不做墨迹补偿，保持几何居中。
        }

        var result = (dx, dy);
        if (InkCache.Count > 512) InkCache.Clear();
        InkCache[key] = result;
        return result;
    }

    /// <summary>光学修正表（文档 2.3，按码点）：Δx / Δy 单位为 iconEm 的比例，正值 = 向右 / 向下。</summary>
    private static (double dx, double dy, double scale) Optical(string? text)
    {
        if (string.IsNullOrEmpty(text)) return (0, 0, 1);
        var cp = char.ConvertToUtf32(text, 0);
        return cp switch
        {
            0xE768 => (0, 0, 1.0),           // 播放三角：Fluent 已自带 +3%
            0xE7BA => (0, -0.02, 1.0),       // 朝上三角 / 警告
            0xE896 => (0, -0.03, 1.0),       // 下载：底部有横杠，上移
            0xE753 => (0, -0.02, 1.0),       // 云 / 天气
            0xEA8F => (0, 0.02, 1.0),        // 铃铛
            0xE72B or 0xE76C => (0, 0, 1.0), // 箭头 / 返回 / 雪佛龙
            0xE823 or 0xE77B or 0xE916 => (0, 0, 1.06), // 时钟 / 头像等圆形图标：放大 6% 与方形并排更平衡
            _ => (0, 0, 1.0),
        };
    }

    private static double Dpi(Visual visual)
    {
        try { return VisualTreeHelper.GetDpi(visual).PixelsPerDip; }
        catch { return 1.0; }
    }
}
