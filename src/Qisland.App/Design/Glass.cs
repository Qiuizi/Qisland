using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Qisland.App.Design;

/// <summary>
/// 液态玻璃：设置窗 / 托盘面板这类非 layered 窗口直接借 DWM 系统背景（Acrylic），
/// 模糊由系统在窗口后面合成，WPF 内容层不挂任何 Effect / CacheMode / OpacityMask，200% 下文字仍然清晰。
/// 回退：layered 窗口（AllowsTransparency）、系统 build &lt; 22621、系统「透明效果」关闭、或任一 DWM 调用失败 → 返回 false，
/// 调用方保持原来的不透明 Surface；深浅主题切换时可以重复调用。
/// </summary>
public static class Glass
{
    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmSystemBackdropType = 38;
    private const int BackdropTransientWindow = 3;   // DWMSBT_TRANSIENTWINDOW（Acrylic）

    /// <summary>给已经创建 HWND 的窗口套上 DWM 系统背景；成功才改窗口底色，失败完全不碰窗口。</summary>
    public static bool TryApply(Window w, bool dark)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (w.AllowsTransparency || hwnd == IntPtr.Zero || !Supported()) return false;
        try
        {
            var useDark = dark ? 1 : 0;
            if (Native.DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref useDark, sizeof(int)) != 0) return false;
            var margins = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            if (Native.DwmExtendFrameIntoClientArea(hwnd, ref margins) != 0) return false;
            var backdrop = BackdropTransientWindow;
            if (Native.DwmSetWindowAttribute(hwnd, DwmSystemBackdropType, ref backdrop, sizeof(int)) != 0) return false;
            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
                target.BackgroundColor = Colors.Transparent;
            // 窗口本身全透明；Tint 由调用方铺在自己的内容表面（卡片 / 托盘 Surface）上，只叠一层。
            w.Background = Brushes.Transparent;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool Supported()
    {
        if (Environment.OSVersion.Version.Build < 22621) return false;
        try
        {
            var v = Registry.GetValue(
                @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "EnableTransparency", 1);
            if (v is int i && i == 0) return false;
        }
        catch
        {
            // 读不到设置就不挡，交给 DWM 调用结果决定。
        }
        return true;
    }

    // ───────────── tokens（文档 4.2；冻结的 Brush） ─────────────

    private static readonly SolidColorBrush TintLight = Frozen(0x8C, 0xF2, 0xF4, 0xF7);
    private static readonly SolidColorBrush TintDark = Frozen(0x8C, 0x1C, 0x1C, 0x1E);
    private static readonly SolidColorBrush CardLight = Frozen(0x9E, 0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush CardDark = Frozen(0x0F, 0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush CardHoverLight = Frozen(0xC7, 0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush CardHoverDark = Frozen(0x1A, 0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush HairlineLight = Frozen(0x12, 0x00, 0x00, 0x00);
    private static readonly SolidColorBrush HairlineDark = Frozen(0x14, 0xFF, 0xFF, 0xFF);
    private static readonly Brush RimLight = Rim(0xB3, 0x33);
    private static readonly Brush RimDark = Rim(0x24, 0x0A);

    /// <summary>窗口底，覆在 Acrylic 上。</summary>
    public static Brush Tint(bool dark) => dark ? TintDark : TintLight;

    /// <summary>内容卡片：半透明白。</summary>
    public static Brush Card(bool dark) => dark ? CardDark : CardLight;

    /// <summary>卡片悬停。</summary>
    public static Brush CardHover(bool dark) => dark ? CardHoverDark : CardHoverLight;

    /// <summary>1px 高光描边：上亮下暗的垂直渐变。</summary>
    public static Brush Rim(bool dark) => dark ? RimDark : RimLight;

    /// <summary>分隔线。</summary>
    public static Brush Hairline(bool dark) => dark ? HairlineDark : HairlineLight;

    private static LinearGradientBrush Rim(byte top, byte bottom)
    {
        var b = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(top, 0xFF, 0xFF, 0xFF), 0),
                new GradientStop(Color.FromArgb(bottom, 0xFF, 0xFF, 0xFF), 1),
            },
        };
        b.Freeze();
        return b;
    }

    private static SolidColorBrush Frozen(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }
}
