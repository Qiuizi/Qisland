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
    private readonly IReadOnlyList<BitmapFrame> _logoFrames;
    private const double PanelWidth = 320;
    private string? _skipTag;
    private System.Drawing.Point? _anchor;
    private ToggleButton? _portableAutoToggle;
    private TextBlock? _portableAutoState;
    private Button? _portableRepairBtn;
    private TextBlock? _portableAutoErrorText;
    private string? _portableAutoError;
    private Action<PortableAutostartSnapshot>? _onPortableAutoChanged;

    public TrayControls(App app)
    {
        _app = app;
        InitializeComponent();
        using var stream = typeof(App).Assembly.GetManifestResourceStream("qisland.ico");
        _logoFrames = stream == null ? [] : BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
        UpdateLogo(VisualTreeHelper.GetDpi(this).DpiScaleX);
        BuildAppearanceChoices();
        BuildPortableAutostartRow();
        ApplyPalette();
        Version.Text = $"v{Updater.Current}";
        RefreshSwitches();
        RefreshUpdateAffordance();
        FitHeight();
        SourceInitialized += (_, _) =>
        {
            DialogKit.ApplyNativeCorners(this);
            var hwnd = new WindowInteropHelper(this).Handle;
            var borderColor = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE，客户区已有 1px 描边
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));
            ApplyGlass();
        };
        DpiChanged += (_, e) =>
        {
            UpdateLogo(e.NewDpi.DpiScaleX);
            Dispatcher.BeginInvoke(() => { if (IsLoaded) { ApplyGlass(); FitHeight(); } });
        };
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
                        RefreshSwitches();
                        FitHeight();
                    }
                });
            }
            catch { }
        };
        Theme.ThemeChanged += _onThemeChanged;
        Features.Changed += OnFeatureChanged;
        _app.AppearanceChanged += OnAppearanceChanged;
        _app.UpdateStateChanged += OnUpdateStateChanged;
        Deactivated += Dismiss;
        Closing += (_, _) => Deactivated -= Dismiss;
        Loaded += (_, _) =>
        {
            if (app.Island is { } island) island.ClickLockChanged += RefreshSwitches;
            UpdateLogo(VisualTreeHelper.GetDpi(this).DpiScaleX);
            Through.Focus();
        };
        Closed += (_, _) =>
        {
            if (app.Island is { } island) island.ClickLockChanged -= RefreshSwitches;
            if (_onPortableAutoChanged != null && App.PortableAutostart != null)
                App.PortableAutostart.Changed -= _onPortableAutoChanged;
            _app.UpdateStateChanged -= OnUpdateStateChanged;
            _app.AppearanceChanged -= OnAppearanceChanged;
            Features.Changed -= OnFeatureChanged;
            Theme.ThemeChanged -= _onThemeChanged;
        };
    }

    private void OnUpdateStateChanged() => RefreshUpdateAffordance();

    private void OnFeatureChanged(string key)
    {
        if (key is Features.HideFromCapture or Features.Clock12 or Features.OledShift)
            Dispatcher.BeginInvoke(() => { if (IsLoaded) RefreshSwitches(); });
    }

    private void OnAppearanceChanged() { RefreshSwitches(); FitHeight(); }

    private void Dismiss(object? sender, EventArgs e) => Close();

    private void ApplyPalette()
    {
        Resources["Surface"] = Background = DialogKit.Surface;
        Resources["Ink"] = Foreground = DialogKit.Fg;
        // 颜色全部取 DialogKit 令牌；深浅主题切换沿用现有的 Theme.ThemeChanged → ApplyPalette 刷新入口。
        Resources["Hint"] = DialogKit.Sub;
        Resources["CardFill"] = DialogKit.OpaqueCardFill;
        Resources["CardStroke"] = DialogKit.CardStroke;
        Resources["Divider"] = DialogKit.Divider;
        Resources["ControlFill"] = DialogKit.ControlFill;
        Resources["ControlFillHover"] = DialogKit.ControlFillHover;
        Resources["ControlStroke"] = DialogKit.ControlStroke;
        Resources["Hover"] = DialogKit.SubtleHover;
        Resources["Pressed"] = DialogKit.SubtlePressed;
        Resources["Accent"] = DialogKit.Accent;
        Resources["ChoiceFill"] = DialogKit.AccentSoft;
        Resources["SegmentTrack"] = DialogKit.SegmentTrack;
        Resources["PaneStroke"] = Glass.Hairline(DialogKit.Dark);
        Resources["FocusRing"] = DialogKit.Accent;
        DialogKit.ApplyWindowResources(this);
        foreach (var card in new[] { QuickCard, ThemeCard, DockCard, MotionCard }) DialogKit.ApplyOpaqueTextSurface(card);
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
        AppearanceIcon.Content = FluentIcons.Create(FluentIcon.PaintBrush, size, DialogKit.Sub);
        AppearanceChevron.Content = FluentIcons.Create(FluentIcon.ChevronRight, 14, DialogKit.Sub);
        FeedbackChevron.Content = FluentIcons.Create(FluentIcon.ChevronRight, 14, DialogKit.Sub);
        RatingChevron.Content = FluentIcons.Create(FluentIcon.ChevronRight, 14, DialogKit.Sub);
        BackIcon.Content = FluentIcons.Create(FluentIcon.ChevronRight, size, DialogKit.Sub);
        BackIcon.FlowDirection = FlowDirection.RightToLeft;
        LayoutIcon.Content = FluentIcons.Create(FluentIcon.PuzzlePiece, size, DialogKit.Sub);
        LayoutChevron.Content = FluentIcons.Create(FluentIcon.ChevronRight, 14, DialogKit.Sub);
    }

    /// <summary>成功套上 Acrylic 时 Surface 换成半透明 Tint；失败保持原来的不透明表面。</summary>
    private void ApplyGlass()
    {
        // 托盘是瞬时浮层，按微软材质分工继续用 Acrylic（长驻的设置窗走 Mica，不经过这里）。
        var ok = Glass.TryApply(this, DialogKit.Dark);
        // 窗口本身透明，Surface 这一层负责 Tint，只叠一层，避免浓度翻倍。
        Background = ok ? Brushes.Transparent : DialogKit.Surface;
        Resources["Surface"] = ok ? Glass.Tint(DialogKit.Dark) : DialogKit.Surface;
        TextOptions.SetTextRenderingMode(this, ok ? TextRenderingMode.Grayscale : TextRenderingMode.Auto);
    }

    private void BuildAppearanceChoices()
    {
        foreach (var (choice, look) in new[]
        {
            (DarkChoice, Theme.Look.Dark), (LightChoice, Theme.Look.Light),
            (FrostedChoice, Theme.Look.Glass), (LiquidChoice, Theme.Look.Liquid),
        })
        {
            (Brush Tile, Brush Pill, Brush Dot) colors = look switch
            {
                Theme.Look.Dark => (new SolidColorBrush(Color.FromRgb(47, 48, 52)), Brushes.Black, DialogKit.Accent),
                Theme.Look.Light => (new SolidColorBrush(Color.FromRgb(229, 232, 237)), Brushes.White, DialogKit.Accent),
                Theme.Look.Liquid => (
                    new LinearGradientBrush(Color.FromRgb(232, 241, 249), Color.FromRgb(174, 194, 216), 30),
                    new LinearGradientBrush(Colors.White, Color.FromArgb(115, 255, 255, 255), 90),
                    new SolidColorBrush(Color.FromRgb(109, 135, 161))),
                _ => (new SolidColorBrush(Color.FromRgb(180, 196, 219)), new SolidColorBrush(Color.FromArgb(170, 241, 247, 255)), Brushes.White),
            };
            var label = Theme.LookName(look);
            var preview = new StackPanel { Margin = new Thickness(1, 3, 1, 2) };
            preview.Children.Add(new Border
            {
                Width = 48, Height = 24, CornerRadius = new CornerRadius(5), Background = colors.Tile,
                Child = new Border
                {
                    Width = 33, Height = 11, CornerRadius = new CornerRadius(5.5), Background = colors.Pill,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new System.Windows.Shapes.Ellipse
                    {
                        Width = 4, Height = 4, Fill = colors.Dot, HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0),
                    },
                },
            });
            preview.Children.Add(new TextBlock { Text = label, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) });
            choice.Tag = look;
            choice.Content = preview;
            AutomationProperties.SetName(choice, label);
        }
        foreach (var (dock, label) in new[] { (DockSide.Top, "顶部"), (DockSide.Left, "左侧"), (DockSide.Right, "右侧") })
            AddChoice(DockChoices, "TrayDock", dock, label, () => _app.SetLayout(dock, IslandWindow.Minimal));
        foreach (var motion in Enum.GetValues<IslandWindow.MotionPref>())
            AddChoice(MotionChoices, "TrayMotion", motion, IslandWindow.MotionName(motion), () => _app.SetMotion(motion));
        foreach (var (mode, label) in new[] { (GlassMode.System, "系统模糊"), (GlassMode.Capture, "截屏模糊"), (GlassMode.Off, "不模糊") })
            AddChoice(GlassChoices, "TrayGlass", mode, label, () => _app.SetGlassBackground(mode)).ToolTip = GlassPref.Name(mode);
        Clock12.Tag = Features.Clock12;
        Oled.Tag = Features.OledShift;
    }

    private RadioButton AddChoice(Panel group, string name, object value, string label, Action select)
    {
        var choice = new RadioButton { GroupName = name, Tag = value, Content = label, Style = (Style)FindResource("Choice") };
        AutomationProperties.SetName(choice, label);
        choice.Click += (_, _) => select();
        group.Children.Add(choice);
        return choice;
    }

    private static void SelectChoice(Panel group, object selected)
    {
        foreach (RadioButton choice in group.Children) choice.IsChecked = Equals(choice.Tag, selected);
    }

    internal void SetAppearancePage(bool show)
    {
        HomePage.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        AppearancePage.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        RefreshSwitches();
        PageScroll.ScrollToTop();
        FitHeight();
        if (IsLoaded) (show ? Back : AppearanceLink).Focus();
    }

    private void OpenAppearance(object sender, RoutedEventArgs e) => SetAppearancePage(true);
    private void ReturnHome(object sender, RoutedEventArgs e) => SetAppearancePage(false);
    private void SelectLook(object sender, RoutedEventArgs e) =>
        _app.SetLook((Theme.Look)((RadioButton)sender).Tag);

    private void RefreshSwitches()
    {
        var locked = _app.Island?.ClickLocked == true;
        Through.IsChecked = locked;
        ThroughState.Text = locked ? "鼠标操作下方窗口" : "鼠标可以操作岛";
        Through.ToolTip = _app.Island?.ClickLockHotkeyActive == true ? IslandWindow.ClickLockHotkeyText : null;
        SetStatus(Through, locked);
        Minimal.IsChecked = IslandWindow.Minimal;
        SetStatus(Minimal, IslandWindow.Minimal);
        AppearanceMinimal.IsChecked = IslandWindow.Minimal;
        SetStatus(AppearanceMinimal, IslandWindow.Minimal);
        Capture.IsChecked = Features.On(Features.HideFromCapture);
        SetStatus(Capture, Capture.IsChecked == true);
        foreach (var toggle in new[] { Clock12, Oled })
        {
            toggle.IsChecked = Features.On((string)toggle.Tag);
            SetStatus(toggle, toggle.IsChecked == true);
        }
        SelectChoice(ThemeChoices, Theme.Current);
        GlassOptions.Visibility = LiquidChoice.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SelectChoice(GlassChoices, IslandWindow.GlassModePref);
        SelectChoice(DockChoices, IslandWindow.Dock);
        SelectChoice(MotionChoices, IslandWindow.MotionMode);
        RefreshPortableAutostartRow();
    }

    private void BuildPortableAutostartRow()
    {
        if (!App.IsPortable || App.PortableAutostart == null || QuickCard.Child is not StackPanel stack) return;
        stack.Children.Add(new Hairline { Divider = true, Background = DialogKit.Divider, Margin = new Thickness(8, 2, 8, 2) });
        var title = new TextBlock { Text = "登录 Windows 后启动", FontSize = 13, TextWrapping = TextWrapping.NoWrap };
        _portableAutoState = new TextBlock { FontSize = 11.5, Foreground = DialogKit.Sub, TextWrapping = TextWrapping.NoWrap };
        var textCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        textCol.Children.Add(title);
        textCol.Children.Add(_portableAutoState);
        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition());
        content.Children.Add(textCol);
        _portableAutoToggle = new ToggleButton
        {
            Height = 44,
            Style = (Style)FindResource("SwitchRow"),
            Content = content,
        };
        AutomationProperties.SetName(_portableAutoToggle, "登录 Windows 后启动");
        _portableAutoToggle.Click += (_, _) =>
        {
            var svc = App.PortableAutostart;
            if (svc == null) return;
            var snap = svc.Inspect();
            var turnOn = snap.Status != PortableAutostartStatus.Enabled;
            var res = svc.SetEnabled(turnOn);
            _portableAutoError = res.Ok ? null : res.Message;
            RefreshPortableAutostartRow();
            FitHeight();
        };
        stack.Children.Add(_portableAutoToggle);
        _portableRepairBtn = new Button
        {
            Content = "修复路径",
            Style = (Style)FindResource("TextButton"),
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 8, 4),
            Visibility = Visibility.Collapsed,
        };
        _portableRepairBtn.Click += (_, _) =>
        {
            var res = App.PortableAutostart?.RepairPath();
            if (res is { } r) _portableAutoError = r.Ok ? null : r.Message;
            RefreshPortableAutostartRow();
            FitHeight();
        };
        stack.Children.Add(_portableRepairBtn);
        _portableAutoErrorText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = DialogKit.Danger,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 0, 12, 6),
            Visibility = Visibility.Collapsed,
        };
        stack.Children.Add(_portableAutoErrorText);
        _onPortableAutoChanged = _ => Dispatcher.BeginInvoke(() => { if (IsLoaded) { RefreshPortableAutostartRow(); FitHeight(); } });
        App.PortableAutostart.Changed += _onPortableAutoChanged;
    }

    private void RefreshPortableAutostartRow()
    {
        if (_portableAutoToggle == null || _portableAutoState == null || App.PortableAutostart == null) return;
        var snap = App.PortableAutostart.Inspect();
        _portableAutoToggle.IsChecked = snap.Enabled;
        _portableAutoState.Text = PortableAutostartPolicy.StatusText(snap.Status);
        _portableAutoState.Foreground = DialogKit.Sub;
        _portableAutoToggle.ToolTip = _portableAutoError ?? snap.Message;
        SetStatus(_portableAutoToggle, snap.Enabled);
        if (_portableRepairBtn != null)
            _portableRepairBtn.Visibility = snap.CanRepairPath ? Visibility.Visible : Visibility.Collapsed;
        if (_portableAutoErrorText != null)
        {
            var hasError = !string.IsNullOrEmpty(_portableAutoError);
            _portableAutoErrorText.Text = hasError ? "失败：" + _portableAutoError : "";
            _portableAutoErrorText.Visibility = hasError ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>视觉上不再写「已开启 / 已关闭」，但无障碍信息保留在 ItemStatus 上。</summary>
    private static void SetStatus(ToggleButton row, bool on) =>
        AutomationProperties.SetItemStatus(row, on ? "已开启" : "已关闭");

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
        var maxHeight = double.PositiveInfinity;
        var width = PanelWidth;
        if (_anchor is { } anchor)
        {
            var area = Forms.Screen.FromPoint(anchor).WorkingArea;
            var scale = MonitorScale(anchor);
            var gap = Math.Ceiling(4 * scale);
            width = Math.Min(PanelWidth, Math.Max(1, area.Width - 2 * gap) / scale);
            maxHeight = Math.Max(1, area.Height - 2 * gap) / scale;
        }
        Width = Surface.Width = width;
        Surface.Measure(new Size(width, maxHeight));
        Height = Math.Min(maxHeight, Math.Ceiling(Surface.DesiredSize.Height));
        PlaceWindow();
    }

    private void ToggleThrough(object sender, RoutedEventArgs e)
    {
        _app.Island?.SetClickLock(Through.IsChecked == true, "托盘");
        RefreshSwitches();
    }

    private void ToggleMinimal(object sender, RoutedEventArgs e)
    {
        _app.SetLayout(IslandWindow.Dock, ((ToggleButton)sender).IsChecked == true);
        RefreshSwitches();
    }

    private void ToggleCapture(object sender, RoutedEventArgs e)
    {
        Features.Set(Features.HideFromCapture, Capture.IsChecked == true);
        RefreshSwitches();
    }

    private void ToggleFeature(object sender, RoutedEventArgs e)
    {
        var toggle = (ToggleButton)sender;
        Features.Set((string)toggle.Tag, toggle.IsChecked == true);
        RefreshSwitches();
    }

    // No clipboard, system details, attachments, automatic submission or telemetry.
    // Opening a mail draft still takes a separate action; the mail client owns Send.
    private void OfferFeedback(object sender, RoutedEventArgs e)
    {
        var island = _app.Island;
        if (island == null) return;
        if (island.OpenFeedbackFromTray() is { } warning)
        {
            FeedbackAvailability.Text = warning;
            FeedbackAvailability.Visibility = Visibility.Visible;
            FitHeight();
            return;
        }
        Close();
    }

    // 评分卡片入口（匿名提交）：设置页、主动邀请、托盘「评价 Qisland」都走这里。
    private void OfferRating(object sender, RoutedEventArgs e)
    {
        var island = _app.Island;
        if (island == null) return;
        if (island.OpenRatingCard("manual") is { } warning)
        {
            RatingAvailability.Text = warning;
            RatingAvailability.Visibility = Visibility.Visible;
            FitHeight();
            return;
        }
        Close();
    }


    private void OpenSettings(object sender, RoutedEventArgs e) { Close(); _app.OpenSettings(); }
    private void OpenLayout(object sender, RoutedEventArgs e) { Close(); _app.OpenSettings(SettingsWindow.LayoutCategoryIndex); }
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
            if (AppearancePage.Visibility == Visibility.Visible) SetAppearancePage(false);
            else Close();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    internal void ShowAt(System.Drawing.Point anchor)
    {
        _anchor = anchor;
        FitHeight();
        SourceInitialized += (_, _) => PlaceWindow();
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
        var scale = MonitorScale(anchor);
        var width = (int)Math.Ceiling(Width * scale);
        var height = (int)Math.Ceiling(Height * scale);
        var gap = (int)Math.Ceiling(4 * scale);
        var bounds = PopupBounds(area, anchor, width, height, gap);
        SetWindowPos(hwnd, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0004 | 0x0010);
    }

    internal static System.Drawing.Rectangle PopupBounds(System.Drawing.Rectangle area, System.Drawing.Point anchor, int width, int height, int gap)
    {
        width = Math.Min(width, area.Width);
        height = Math.Min(height, area.Height);
        var x = anchor.X <= area.Left ? anchor.X + gap : anchor.X - width - gap;
        var y = anchor.Y - height - gap >= area.Top ? anchor.Y - height - gap : anchor.Y + gap;
        if (anchor.X <= area.Left || anchor.X >= area.Right) y = anchor.Y - height / 2;
        return new System.Drawing.Rectangle(Math.Clamp(x, area.Left, area.Right - width),
            Math.Clamp(y, area.Top, area.Bottom - height), width, height);
    }

    private static double MonitorScale(System.Drawing.Point anchor)
    {
        var monitor = MonitorFromPoint(new Native.POINT { X = anchor.X, Y = anchor.Y }, 2);
        return GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1.0;
    }

    private void UpdateLogo(double scale)
    {
        var pixels = Logo.Width * scale;
        Logo.Source = _logoFrames.OrderBy(f => f.PixelWidth < pixels).ThenBy(f => Math.Abs(f.PixelWidth - pixels)).FirstOrDefault();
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
