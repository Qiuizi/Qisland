using System.IO;
using Qisland.Core;

namespace Qisland.App;

/// <summary>停靠位置 / 极简模式（layout.txt）。托盘里不再放停靠菜单，在设置 → 外观与停靠里改。</summary>
public sealed partial class App
{
    private static string LayoutFile => Path.Combine(DataDir, "layout.txt");

    private static void LoadLayout()
    {
        var pref = IslandLayout.Parse(File.Exists(LayoutFile) ? SafeRead(LayoutFile) : null);
        IslandWindow.LoadLayout(pref);
        if (pref.Dock != DockSide.Top || pref.Minimal) Log($"停靠：{DockName(pref.Dock)}{(pref.Minimal ? " · 极简" : "")}");
    }

    internal static void SaveLayout(DockSide dock, bool minimal)
    {
        try { File.WriteAllText(LayoutFile, IslandLayout.Serialize(dock, minimal)); }
        catch (Exception ex) { Log("保存 layout.txt: " + ex.Message); }
    }

    internal static string DockName(DockSide d) => d switch { DockSide.Left => "左侧", DockSide.Right => "右侧", _ => "顶部居中" };

    internal event Action? AppearanceChanged;

    public void SetLayout(DockSide dock, bool minimal)
    {
        _window?.ApplyLayout(dock, minimal);
        AppearanceChanged?.Invoke();
    }

    internal void SetMotion(IslandWindow.MotionPref pref)
    {
        _window?.SetMotionPref(pref);
        AppearanceChanged?.Invoke();
    }

    internal void SetGlassBackground(GlassMode mode)
    {
        _window?.SetGlassMode(mode);
        AppearanceChanged?.Invoke();
    }

    /// <summary>设置页镜像的完整命令列表，与托盘随手控制共用操作。</summary>
    private System.Windows.Forms.ContextMenuStrip? _trayMenu;
    private Action? _refreshTray;

    /// <summary>设置窗打开 / 重画前调用：把「开机自启」「检查更新」「跳过这个新版本」的文字和勾选刷成当前状态。</summary>
    internal void RefreshTrayStates() => _refreshTray?.Invoke();
    internal CalendarWatcher? CalendarService => _cal;
    internal AiUsageService? UsageService => _usage;
    internal MailOtpService? MailService => _mail;
    internal PeripheralWatcher? DeviceService => _devices;
    internal WorkBuddyCheckinService? WorkBuddyService => _workBuddy;
    internal IslandWindow? Island => _window;

    /// <summary>用实际托盘视图生成首页与外观页。</summary>
    internal void SnapshotTray(string dir)
    {
        var panel = new TrayControls(this);
        try
        {
            panel.SavePreview(Path.Combine(dir, "50-tray-menu.png"));
            panel.SetAppearancePage(true);
            panel.SavePreview(Path.Combine(dir, "51-tray-appearance.png"));
        }
        finally { panel.Close(); }
    }
    internal LyricsService? LyricsSvc => _lyrics;

    /// <summary>打开（或切到）统一设置窗。</summary>
    public void OpenSettings(int? category = null)
    {
        if (_trayMenu == null) return;
        foreach (System.Windows.Window w in Windows) if (w is SettingsWindow sw) { sw.Show(category); return; }
        new SettingsWindow(this, _trayMenu, category).Show();
    }
}
