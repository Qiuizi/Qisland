using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Qisland.App.Design;

/// <summary>DWM 系统背景类型：长驻窗口用 Mica，瞬时浮层（托盘）用 Acrylic。</summary>
public enum GlassKind
{
    /// <summary>DWMSBT_MAINWINDOW：设置窗这类长驻窗口的底层。</summary>
    Mica = 2,
    /// <summary>DWMSBT_TRANSIENTWINDOW：托盘 flyout 这类瞬时浮层。</summary>
    Acrylic = 3,
}

/// <summary>
/// 系统材质：长驻窗口（设置）用 Mica，瞬时浮层（托盘面板）用 Acrylic。
/// 两者都由 DWM 在窗口后面合成，WPF 内容层不挂任何 Effect / CacheMode / OpacityMask，200% 下文字仍然清晰。
/// 回退：layered 窗口（AllowsTransparency）、系统 build &lt; 22621、系统「透明效果」关闭、或任一 DWM 调用失败 → 返回 false，
/// 调用方保持原来的不透明 Surface；深浅主题切换时可以重复调用。
/// </summary>
public static class Glass
{
    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmSystemBackdropType = 38;

    /// <summary>给已经创建 HWND 的窗口套上 DWM 系统背景；成功才改窗口底色，失败完全不碰窗口。</summary>
    public static bool TryApply(Window w, bool dark, GlassKind kind = GlassKind.Acrylic)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (w.AllowsTransparency || hwnd == IntPtr.Zero || !Supported()) return false;
        try
        {
            var useDark = dark ? 1 : 0;
            if (Native.DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref useDark, sizeof(int)) != 0) return false;
            var margins = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            if (Native.DwmExtendFrameIntoClientArea(hwnd, ref margins) != 0) return false;
            var backdrop = (int)kind;
            if (Native.DwmSetWindowAttribute(hwnd, DwmSystemBackdropType, ref backdrop, sizeof(int)) != 0) return false;
            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
                target.BackgroundColor = Colors.Transparent;
            // 窗口本身全透明；Acrylic 的 Tint 由调用方铺在托盘 Surface 上，只叠一层；Mica 自带系统着色，不再叠 Tint。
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
    private static readonly SolidColorBrush HairlineLight = Frozen(0x12, 0x00, 0x00, 0x00);
    private static readonly SolidColorBrush HairlineDark = Frozen(0x14, 0xFF, 0xFF, 0xFF);

    /// <summary>托盘 Acrylic 上的窗口底 Tint（Mica 不用，系统已带着色）。</summary>
    public static Brush Tint(bool dark) => dark ? TintDark : TintLight;

    /// <summary>1px 分隔 / 描边。</summary>
    public static Brush Hairline(bool dark) => dark ? HairlineDark : HairlineLight;

    private static SolidColorBrush Frozen(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }
}
