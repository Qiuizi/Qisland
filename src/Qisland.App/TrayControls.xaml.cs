using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Qisland.App.Design;
using Qisland.Core;
using Forms = System.Windows.Forms;

namespace Qisland.App;

internal partial class TrayControls : Window
{
    private readonly App _app;
    private readonly Action _onThemeChanged;
    private FocusTimer? _timer;
    private string? _skipTag;
    private System.Drawing.Point? _anchor;

    public TrayControls(App app)
    {
        _app = app;
        InitializeComponent();
        ApplyPalette();
        using var stream = typeof(App).Assembly.GetManifestResourceStream("qisland.ico");
        if (stream != null)
        {
            var frames = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
            Logo.Source = frames.OrderBy(f => Math.Abs(f.PixelWidth - 64)).First();
        }
        Version.Text = $"v{Updater.Current}";
        RefreshSwitches();
        RefreshTimerGroup();
        RefreshUpdateAffordance();
        FitHeight();
        // 非 layered 窗口（AllowsTransparency 默认 false）才能用 DWM Acrylic；HWND 就绪后套一次，主题切换时重套。
        SourceInitialized += (_, _) => ApplyGlass();
        // Theme.NotifyThemeChanged 不保证在 UI 线程触发；统一 post 回 UI 线程，窗口已关/Dispatcher 已停时不抛。
        _onThemeChanged = () =>
        {
            try
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (IsLoaded)
                    {
                        ApplyPalette();
                        ApplyGlass();
                    }
                });
            }
            catch { }
        };
        Theme.ThemeChanged += _onThemeChanged;
        _app.UpdateStateChanged += OnUpdateStateChanged;
        AttachTimer();
        Deactivated += Dismiss;
        Closing += (_, _) => Deactivated -= Dismiss;
        Loaded += (_, _) =>
        {
            if (app.Island is { } island) island.ClickLockChanged += RefreshSwitches;
            AttachTimer();
            Through.Focus();
        };
        Closed += (_, _) =>
        {
            if (app.Island is { } island) island.ClickLockChanged -= RefreshSwitches;
            _app.UpdateStateChanged -= OnUpdateStateChanged;
            Theme.ThemeChanged -= _onThemeChanged;
            DetachTimer();
        };
    }

    /// <summary>计时结束事件跟着 FocusTimer 走：面板开着时把预设组换回空闲态。</summary>
    private void AttachTimer()
    {
        var timer = _app.Island?.Timer;
        if (ReferenceEquals(_timer, timer)) return;
        DetachTimer();
        _timer = timer;
        if (_timer != null) _timer.Finished += OnTimerFinished;
    }

    private void DetachTimer()
    {
        if (_timer != null) _timer.Finished -= OnTimerFinished;
        _timer = null;
    }

    private void OnTimerFinished(string label, string? task)
    {
        try { Dispatcher.BeginInvoke(() => { RefreshTimerGroup(); FitHeight(); }); } catch { }
    }

    private void OnUpdateStateChanged() => RefreshUpdateAffordance();

    private void Dismiss(object? sender, EventArgs e) => Close();

    private void ApplyPalette()
    {
        Resources["Surface"] = Background = DialogKit.Surface;
        Resources["Ink"] = Foreground = DialogKit.Fg;
        // 颜色全部取 DialogKit 令牌；深浅主题切换沿用现有的 Theme.ThemeChanged → ApplyPalette 刷新入口。
        Resources["Hint"] = DialogKit.Sub;
        Resources["CardFill"] = DialogKit.CardFill;
        Resources["CardStroke"] = DialogKit.CardStroke;
        Resources["Divider"] = DialogKit.Divider;
        Resources["ControlFill"] = DialogKit.ControlFill;
        Resources["ControlFillHover"] = DialogKit.ControlFillHover;
        Resources["ControlStroke"] = DialogKit.ControlStroke;
        Resources["Hover"] = DialogKit.SubtleHover;
        Resources["Pressed"] = DialogKit.SubtlePressed;
        Resources["Accent"] = DialogKit.Accent;
        Resources["AccentHover"] = DialogKit.AccentHover;
        Resources["SwitchOffStroke"] = DialogKit.SwitchOffStroke;
        Resources["SwitchOffKnob"] = DialogKit.SwitchOffKnob;
        // 旧的 FocusRing 是蓝色；焦点环统一用强调色。
        Resources["FocusRing"] = DialogKit.Accent;
        SetRowIcons();
        FontFamily = Theme.Text;
    }

    /// <summary>三行开关的 Fluent 图标（16，Secondary）；主题切换时随 ApplyPalette 重建以换色。</summary>
    private void SetRowIcons()
    {
        var size = DesignMetrics.Space.Xl;
        ThroughIcon.Content = FluentIcons.Create(FluentIcon.CursorClick, size, DialogKit.Sub);
        MinimalIcon.Content = FluentIcons.Create(FluentIcon.ArrowMinimize, size, DialogKit.Sub);
        CaptureIcon.Content = FluentIcons.Create(FluentIcon.EyeOff, size, DialogKit.Sub);
    }

    /// <summary>成功套上 Acrylic 时 Surface 换成半透明 Tint；失败保持原来的不透明表面。</summary>
    private void ApplyGlass()
    {
        // 托盘是瞬时浮层，按微软材质分工继续用 Acrylic（长驻的设置窗走 Mica，不经过这里）。
        var ok = Glass.TryApply(this, DialogKit.Dark);
        // 窗口本身透明，Surface 这一层负责 Tint，只叠一层，避免浓度翻倍。
        Background = ok ? Brushes.Transparent : DialogKit.Surface;
        Resources["Surface"] = ok ? Glass.Tint(DialogKit.Dark) : DialogKit.Surface;
    }

    private void RefreshSwitches()
    {
        var locked = _app.Island?.ClickLocked == true;
        Through.IsChecked = locked;
        ThroughState.Text = locked ? "鼠标操作下方窗口" : "鼠标可以操作岛";
        Through.ToolTip = _app.Island?.ClickLockHotkeyActive == true ? IslandWindow.ClickLockHotkeyText : null;
        SetStatus(Through, locked);
        Minimal.IsChecked = IslandWindow.Minimal;
        SetStatus(Minimal, IslandWindow.Minimal);
        Capture.IsChecked = Features.On(Features.HideFromCapture);
        SetStatus(Capture, Capture.IsChecked == true);
    }

    /// <summary>视觉上不再写「已开启 / 已关闭」，但无障碍信息保留在 ItemStatus 上。</summary>
    private static void SetStatus(ToggleButton row, bool on) =>
        AutomationProperties.SetItemStatus(row, on ? "已开启" : "已关闭");

    /// <summary>计时运行中只留「取消计时」；空闲时显示四个预设。</summary>
    private void RefreshTimerGroup()
    {
        var running = _app.Island?.Timer is { Active: true };
        TimerIdle.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        TimerRunning.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>底栏的「跳过 vX」跟着现有 FoundUpdateTag 走，隐藏时不占高度。</summary>
    private void RefreshUpdateAffordance()
    {
        _skipTag = _app.FoundUpdateTag;
        Skip.Content = _skipTag == null ? "" : $"跳过 {_skipTag}";
        Skip.Visibility = _skipTag == null ? Visibility.Collapsed : Visibility.Visible;
        FitHeight();
    }

    /// <summary>窗口高度随内容：量一遍内容再设 Height，避免固定高度裁切（跳过按钮显隐时会重算）。</summary>
    private void FitHeight()
    {
        if (Content is not FrameworkElement root) return;
        root.Measure(new Size(Width, double.PositiveInfinity));
        var height = Math.Ceiling(root.DesiredSize.Height);
        if (height > 0) Height = height;
        root.InvalidateMeasure();
    }

    private void ToggleThrough(object sender, RoutedEventArgs e)
    {
        _app.Island?.SetClickLock(Through.IsChecked == true, "托盘");
        RefreshSwitches();
    }

    private void ToggleMinimal(object sender, RoutedEventArgs e)
    {
        _app.SetLayout(IslandWindow.Dock, Minimal.IsChecked == true);
        RefreshSwitches();
    }

    private void ToggleCapture(object sender, RoutedEventArgs e)
    {
        Features.Set(Features.HideFromCapture, Capture.IsChecked == true);
        RefreshSwitches();
    }

    // 四个预设与托盘右键菜单调用同一组 App.StartTimer / App.CancelTimer，不复制计时逻辑。
    private void StartTimer25(object sender, RoutedEventArgs e) => StartTimer(25);
    private void StartTimer50(object sender, RoutedEventArgs e) => StartTimer(50);
    private void StartTimer5(object sender, RoutedEventArgs e) => StartTimer(5);
    private void StartTimer10(object sender, RoutedEventArgs e) => StartTimer(10);

    private void StartTimer(int minutes)
    {
        _app.StartTimer(minutes);
        // App.StartTimer 自己也 post 到 Dispatcher；同一优先级排队，先启动再刷新状态。
        Dispatcher.BeginInvoke(() => { RefreshTimerGroup(); FitHeight(); });
    }

    private void CancelTimer(object sender, RoutedEventArgs e)
    {
        _app.CancelTimer();
        Dispatcher.BeginInvoke(() => { RefreshTimerGroup(); FitHeight(); });
    }

    private void OpenSettings(object sender, RoutedEventArgs e) { Close(); _app.OpenSettings(); }
    private void CheckUpdate(object sender, RoutedEventArgs e) { Close(); _app.CheckForUpdate(); }

    private void SkipUpdate(object sender, RoutedEventArgs e)
    {
        var shownTag = _skipTag;
        Close();
        _app.SkipUpdate(shownTag);
    }

    private void Quit(object sender, RoutedEventArgs e) { Close(); _app.QuitFromTray(); }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    internal void ShowAt(System.Drawing.Point anchor)
    {
        _anchor = anchor;
        FitHeight();
        SourceInitialized += (_, _) =>
        {
            DialogKit.ApplyNativeCorners(this);
            var hwnd = new WindowInteropHelper(this).Handle;
            var borderColor = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));
            PlaceWindow();
        };
        SizeChanged += (_, _) => PlaceWindow();
        Show();
        Activate();
    }

    /// <summary>按内容高度重新摆位：窗口始终贴着托盘图标上方（或下方），高度变化时不裁切、不越出工作区。</summary>
    private void PlaceWindow()
    {
        if (_anchor is not { } anchor) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var area = Forms.Screen.FromPoint(anchor).WorkingArea;
        var monitor = MonitorFromPoint(new Native.POINT { X = anchor.X, Y = anchor.Y }, 2);
        var scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1.0;
        var width = (int)Math.Ceiling((ActualWidth > 0 ? ActualWidth : Width) * scale);
        var height = (int)Math.Ceiling((ActualHeight > 0 ? ActualHeight : Height) * scale);
        var gap = (int)Math.Ceiling(4 * scale);
        var x = Math.Clamp(anchor.X - width, area.Left, Math.Max(area.Left, area.Right - width));
        var y = anchor.Y - height - gap >= area.Top ? anchor.Y - height - gap : anchor.Y + gap;
        y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - height));
        SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, 0x0004 | 0x0010);
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Native.POINT point, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    internal void SavePreview(string path)
    {
        FitHeight();
        Surface.Measure(new Size(Width, Height));
        Surface.Arrange(new Rect(0, 0, Width, Height));
        Surface.UpdateLayout();
        var image = new RenderTargetBitmap((int)Width * 2, (int)Height * 2, 192, 192, PixelFormats.Pbgra32);
        image.Render(Surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
