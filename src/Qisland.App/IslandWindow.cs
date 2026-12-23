using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Qisland.App.Design;
using Qisland.Core;

namespace Qisland.App;

/// <summary>
/// 灵动岛窗口。窗口本身固定尺寸、永不移动，所有形变只发生在里面的胶囊上：
/// 用 GPU 合成（DWM 玻璃 + 透明背景），不走 AllowsTransparency 的软件分层窗口。
/// </summary>
public sealed partial class IslandWindow : Window
{
    private enum Mode { Idle, Compact, Expanded }

    private const double WinW = 680, WinH = 600, TopGap = 10;
    private const double IdleH = 34, CompactH = 36, ExpandedW = 452, RowH = 56;
    private const double PageInset = IslandLayout.ExpandedInset;
    private const double PageContentW = ExpandedW - 2 * PageInset;
    internal static double ExpandedShellRadius => IslandLayout.ExpandedRadius(ExpandedW, Theme.ExpandedRadius);
    internal static CornerRadius ExpandedCardCorners => new(IslandLayout.InnerRadius(ExpandedShellRadius, PageInset));
    private const int MaxRows = 3;
    // 胶囊里左侧图标离边缘的距离：胶囊两端是半圆，图标贴得太近会显得挤在弧线上
    private const double PillInset = 14;

    private readonly ActivityStore _store;
    private readonly bool _layered;

    private readonly Canvas _root = new() { Width = WinW, Height = WinH };
    // 胶囊、阴影都是 Path + RectangleGeometry：每帧只改几何参数，只触发重绘，不触发布局。
    // 几何每帧换新实例而不是原地改 Rect：原地修改时 WPF 增量呈现只按新外沿算脏区，
    // 弹簧收缩后上一帧留下的外沿弧线不会被重绘，屏幕上就挂着旧胶囊的边（旧构建实测有残弧）。
    private RectangleGeometry _pillGeo = new();
    private RectangleGeometry _rimGeo = new();
    private static Brush ShellFill => Theme.Current == Theme.Look.Dark && Theme.Pack?.Background == null ? Brushes.Black : Theme.Pill;
    private readonly Path _pill = new() { Fill = ShellFill };
    private static readonly Brush ShellRim = Theme.Freeze(new LinearGradientBrush(
        Color.FromArgb(26, 255, 255, 255), Color.FromArgb(10, 255, 255, 255), new Point(0, 0), new Point(0, 1)));
    private readonly Path _rim = new() { Stroke = ShellRim, IsHitTestVisible = false };
    private readonly Path _sheen = new() { IsHitTestVisible = false };
    // 液态玻璃：内圈斜面亮边 + 一团随弹簧晃的镜面高光（其它外观隐藏）
    private RectangleGeometry _innerRimGeo = new();
    private readonly Path _innerRim = new() { StrokeThickness = 1.2, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly System.Windows.Shapes.Ellipse _spec = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly TranslateTransform _specShift = new();
    private readonly Canvas _specHost = new() { IsHitTestVisible = false };
    private readonly Canvas _content = new() { Width = WinW, Height = WinH };
    private readonly ScaleTransform _bubbleScale = new(1, 1);
    private readonly TranslateTransform _bubbleShift = new();
    private bool _expDirty = true;
    private DispatcherOperation? _storeRefresh;
    private int _iconRefreshPending;
    private volatile bool _windowClosed;
    private int _frames, _slowFrames;
    private double _maxDt;
    /// <summary>逐帧统计（帧间隔、UI 线程每帧耗时、改区域 / 改高度 / 布局 / 玻璃贴图 / GC 次数），停稳时写一行日志。</summary>
    internal static readonly FrameStats Stats = new();
    internal Action? FrameAppliedForTest { get; init; }
    internal Action<string?>? ExpandedRebuiltForTest { get; init; }
    private readonly System.Diagnostics.Stopwatch _frameSw = new();
    private readonly Action _frameDone;
    private (long refresh, long frame, long late, long dropped, long missed)? _dwm0;
    /// <summary>把这段动画期间 DWM 自己的合成数据记进统计：dwm 刷新 / 合成帧 / 迟到 / 错过——DWM 也掉的话是整机合成在卡，不是岛。</summary>
    private void DwmDelta()
    {
        if (_dwm0 is not { } a || Native.DwmTiming() is not { } b) return;
        Stats.Count("dwmRefresh", (int)(b.refresh - a.refresh));
        Stats.Count("dwmFrames", (int)(b.frame - a.frame));
        Stats.Count("dwmLate", (int)(b.late - a.late));
        Stats.Count("dwmDropped", (int)(b.dropped - a.dropped));
        Stats.Count("dwmMissed", (int)(b.missed - a.missed));
    }
    private RectangleGeometry _clip = new();
    private readonly Grid _idle = new(), _compact = new(), _expanded = new();
    private readonly Border _bubble = new() { Background = ShellFill, Width = CompactH, Height = CompactH, CornerRadius = new CornerRadius(CompactH / 2) };
    private readonly TranslateTransform _rootShift = new();

    private readonly Spring _w = new(IdleBaseW), _h = new(IdleH), _r = new(IdleH / 2);
    private readonly Spring _idleOp = new(1) { Response = 0.30, DampingRatio = 1, Epsilon = 0.004 };
    private readonly Spring _compactOp = new(0) { Response = 0.30, DampingRatio = 1, Epsilon = 0.004 };
    private readonly Spring _expOp = new(0) { Response = 0.34, DampingRatio = 1, Epsilon = 0.004 };
    private readonly Spring _bubbleOp = new(0) { Response = 0.36, DampingRatio = 0.9, Epsilon = 0.004 };
    private readonly Spring _show = new(1) { Response = 0.40, DampingRatio = 1, Epsilon = 0.004 };
    // Stable for this UI-thread-owned island: the same ordered spring references on every frame.
    private Spring[]? _springs;
    private Spring[] Springs => _springs ??= [_w, _h, _r, _idleOp, _compactOp, _expOp, _bubbleOp, _show, _pageX];

    private Mode _mode = Mode.Idle;
    private bool _animating, _clickThrough = true, _pinned, _hidden;
    private TimeSpan _lastRender;
    private DateTime _hoverSince = DateTime.MaxValue, _outsideSince = DateTime.MinValue;
    // 顶边呼出：停 220 ms、期间挪动不超过 10 DIP；收起的岛上悬停展开：停 180 ms、同样要停稳
    private readonly DwellGate _edgeGate = new(220, 10), _hoverGate = new(180, 10);
    private const double EdgeMarginDip = 24;
    private bool _edgeArmed = true, _edgeSummoned, _edgeShow;
    private DateTime _peekUntil = DateTime.MinValue;
    private string? _lastTopId;
    private DateTime _lastTopUpdated;
    private IntPtr _hwnd;
    private readonly DispatcherTimer _poll = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
    // 主窗一直分层，透明角落靠 WS_EX_TRANSPARENT 跨进程放行；这个轻量节拍只按真实光标位置维护这一位。
    // 和 Poll 分开：几何固定、没有悬停逻辑要跑时也必须继续工作（探针停掉 Poll 固定几何时也不受影响）。
    private readonly DispatcherTimer _hitSync = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private string _clockText = "";
    private WeatherSnapshot? _weather;
    private WeatherDetail? _wx;
    private MediaWatcher? _media;
    public MediaWatcher? Media
    {
        get => _media;
        set
        {
            var old = _media;
            _media = value;
            if (old != null && !ReferenceEquals(old, value)) old.Dispose();
        }
    }
    private Border? _mediaFill;
    private TextBlock? _mediaTime;
    private bool MusicPlaying => Media?.Current is { Playing: true };

    private readonly TextBlock _idleClock = Txt(13.5, FontWeights.SemiBold, Theme.Primary);
    private readonly TextBlock _idleWeatherGlyph = WxGlyph("", 13, Theme.Secondary);
    private readonly TextBlock _idleTemp = WeatherTemperature("", 13, Theme.Secondary);
    // 输入法中 / 英：收起时天气左边一个小字，默认关（托盘里开）
    private readonly TextBlock _idleIme = Txt(11.5, FontWeights.SemiBold, Theme.Tertiary);

    // iOS 的隐私指示：橙点 = 麦克风在用，绿点 = 摄像头在用。只是天气左边的一个小点，不顶掉时间
    private readonly System.Windows.Shapes.Ellipse _micDot = new() { Width = 6, Height = 6, Fill = Theme.Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0x9F, 0x0A))) };
    private readonly System.Windows.Shapes.Ellipse _camDot = new() { Width = 6, Height = 6, Fill = Theme.Freeze(new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58))) };

    public void SetPrivacyDots(bool mic, bool cam, string tip)
    {
        _micDot.ToolTip = _camDot.ToolTip = tip.Length > 0 ? tip : null;
        var micVisibility = mic ? Visibility.Visible : Visibility.Collapsed;
        var camVisibility = cam ? Visibility.Visible : Visibility.Collapsed;
        if (_micDot.Visibility == micVisibility && _camDot.Visibility == camVisibility) return;
        _micDot.Visibility = micVisibility;
        _camDot.Visibility = camVisibility;
        UpdateIdleWidth();
    }

    public void SetIme(string state)
    {
        if (_idleIme.Text == state) return;
        _idleIme.Text = state;
        Align.Text(_idleIme);
        _idleIme.Foreground = state == "中" ? Theme.Secondary : Theme.Tertiary;
        _idleIme.Visibility = state.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateIdleWidth();
    }
    private double _compactW = 260, _expandedH = 140;

    public IslandWindow(ActivityStore store) : this(store, warmIcons: true) { }

    internal IslandWindow(ActivityStore store, bool warmIcons)
    {
        _store = store;
        Perf.Load();   // perf.txt 的排查开关启动时就读（以前只在跑测速时才读，平时写了也不生效）
        _frameDone = () => Stats.Ui(_frameSw.Elapsed.TotalMilliseconds);
        _layered = Environment.GetEnvironmentVariable("QISLAND_LAYERED") == "1";
        Title = "Qisland";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Width = WinW;
        Height = WinH;
        AllowsTransparency = _layered;
        Background = Brushes.Transparent;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

        BuildVisuals();
        Content = _root;
        AddHandler(ToolTipService.ToolTipOpeningEvent, new ToolTipEventHandler((_, e) =>
        {
            if (_hidden && !CanWakeFromHidden(WakeSource.ToolTip)) e.Handled = true;
        }));
        LayoutUpdated += (_, _) => Stats.Count("layout");
        _dpiTimer.Tick += (_, _) => DpiDebounceTick();   // DPI 防抖拍：构造时就挂上，SnapshotMode（测试）也能驱动同一段合并逻辑

        _store.Changed += QueueStoreRefresh;
        // 真实软件图标在后台读好后，重建一次用到图标的地方
        // Startup loads icons concurrently. Coalesce ready notifications instead of
        // rebuilding the visible tree once per icon at normal dispatcher priority.
        void IconsLoaded()
        {
            if (_windowClosed || Interlocked.Exchange(ref _iconRefreshPending, 1) != 0) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                Interlocked.Exchange(ref _iconRefreshPending, 0);
                if (_windowClosed) return;
                RebuildCompact();
                RebuildBubble(_store.Pill());
                if (_mode == Mode.Expanded && !_animating) RebuildExpanded(); else _expDirty = true;
            }));
        }
        AppIcons.Loaded += IconsLoaded;
        if (warmIcons)
            foreach (var src in new[] { "wechat", "qq", "music", "qqmusic", "codex", "deepseek-harness", "doubao", "trae", "workbuddy", "info-station", "spotify", "kugou", "kuwo", "potplayer", "applemusic", "foobar" })
                AppIcons.Warm(src);
        _poll.Tick += (_, _) => Poll();
        _hitSync.Tick += (_, _) => SyncClickThroughFromCursor();
        _tick.Tick += (_, _) => OnSecond();
        SourceInitialized += (_, _) => SetupHwnd();
        SetupPages();
        SetupMotion();
        Loaded += (_, _) => { App.Log($"render tier {RenderCapability.Tier >> 16}, layered={_layered}"); PlaceOnScreen(); OnSecond(); RebuildIdle(); ApplyFrame(); _poll.Start(); _hitSync.Start(); _tick.Start(); };
        void OnDisplaysChanged(object? _, EventArgs args) => WhenOpen(PlaceOnScreen);
        void OnPreferencesChanged(object? _, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            if (e.Category is Microsoft.Win32.UserPreferenceCategory.General or Microsoft.Win32.UserPreferenceCategory.Color or Microsoft.Win32.UserPreferenceCategory.VisualStyle)
                WhenOpen(OnSystemLookChanged);
        }
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnPreferencesChanged;
        LocationChanged += (_, _) => _sys?.Follow();
        SizeChanged += (_, e) =>
        {
            _sys?.Follow();
            // 窗口从收起的小高度变回整高：DWM/WPF 可能沿用旧表面，强制整窗重绘，避免首帧露出上一次展开的残片。
            if (e.NewSize.Height > e.PreviousSize.Height + 0.5 && !SnapshotMode) _root.InvalidateVisual();
        };
        Closed += (_, _) =>
        {
            _windowClosed = true;
            AppIcons.Loaded -= IconsLoaded;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnPreferencesChanged;
            _store.Changed -= QueueStoreRefresh;
            _storeRefresh?.Abort();
            _poll.Stop();
            _hitSync.Stop();
            RemoveHitMouseHook();
            _fitShrinkTimer?.Stop();
            _tick.Stop();
            _dpiTimer.Stop();
            _gestureEnd?.Stop();
            _osdTimer?.Stop();
            CompositionTarget.Rendering -= OnRendering;
            StopPacer();
            CleanupScreenHooks();
            ClearClips();
            RemoveClipListener();
            PerfGuard.UnregisterImageTaskStats(ClipImageTaskStats);
            CloseTools();
            _ai?.Cts.Cancel();
            _ai = null;
            _lyricTimer.Stop();
            Media = null;
            _glass.Dispose();
            _sys?.Dispose();
        };
    }

    // ───────────────────────────── 外壳 ─────────────────────────────

    private void WhenOpen(Action callback)
    {
        if (_windowClosed) return;
        Dispatcher.BeginInvoke(() => { if (!_windowClosed) callback(); });
    }

    private void BuildVisuals()
    {
        _root.RenderTransform = _rootShift;
        BuildShadow();
        _glass = new GlassBackdrop(this, GlassArea, WinW, WinH) { ShiftY = () => _rootShift.Y, Animating = () => _animating && (!_w.IsSettled || !_h.IsSettled), Slow = () => _mode != Mode.Expanded && !_animating };
        _glass.Host.Clip = _pillGeo;
        _root.Children.Add(_glass.Host);
        _pill.Data = _pillGeo;
        _root.Children.Add(_pill);
        _sheen.Data = _pillGeo;
        _root.Children.Add(_sheen);

        _content.Clip = _clip;
        foreach (var layer in new[] { _idle, _compact, _expanded })
        {
            Canvas.SetTop(layer, TopGap);
            layer.RenderTransformOrigin = new Point(0.5, 0);
            layer.RenderTransform = new ScaleTransform(1, 1);
            _content.Children.Add(layer);
        }
        BuildSideIdle();
        _root.Children.Add(_content);

        _bubble.Opacity = 0;
        _bubble.RenderTransformOrigin = new Point(0, 0.5);
        _bubble.RenderTransform = new TransformGroup { Children = { _bubbleScale, _bubbleShift } };
        Canvas.SetTop(_bubble, TopGap);
        _root.Children.Add(_bubble);
        _innerRim.Data = _innerRimGeo;
        _root.Children.Add(_innerRim);
        _spec.RenderTransform = _specShift;
        _specHost.Clip = _pillGeo;
        _specHost.Children.Add(_spec);
        _root.Children.Insert(_root.Children.IndexOf(_sheen) + 1, _specHost);
        _rim.Data = _rimGeo;
        _root.Children.Add(_rim);

        // 空闲：左时钟，右天气
        _idle.Height = IdleH;
        _idle.Width = IdleW;
        Place(_idle, IdleW);
        _idle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _idle.ColumnDefinitions.Add(new ColumnDefinition());
        _idle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // 两端内边距统一交给槽位，光学对齐只补偿时钟的上下位置。
        _idleClock.VerticalAlignment = VerticalAlignment.Center;
        Align.Text(_idleClock);
        Align.Numeric(_idleClock);
        _idleIme.Margin = new Thickness(0, 0, 7, 0);
        _idleIme.VerticalAlignment = VerticalAlignment.Center;
        Align.Text(_idleIme);
        _idleIme.Visibility = Visibility.Collapsed;
        foreach (var dot in new[] { _micDot, _camDot }) { dot.Visibility = Visibility.Collapsed; dot.Margin = new Thickness(0, 0, 6, 0); dot.VerticalAlignment = VerticalAlignment.Center; }
        // 天气图标与气温的间距走 token；Margin 必须在 Align.Icon 之前设好（补偿以当时的 Margin 为基准）。
        _idleWeatherGlyph.Margin = new Thickness(0, 0, DesignMetrics.IconTextGap(13, tile: false), 0);
        Align.Icon(_idleWeatherGlyph, 13);
        _idleWeatherGlyph.Visibility = Visibility.Collapsed;
        _idleWx.Children.Add(_idleWeatherGlyph);
        _idleTemp.VerticalAlignment = VerticalAlignment.Center;
        Align.Text(_idleTemp);
        _idleWx.Children.Add(_idleTemp);
        SetupIdleExtras();

        _pill.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (_osd == OsdKind.Volume && _mode == Mode.Compact) { ShowMixer(); return; }
            if (PillJump()) return;
            _pinned = !_pinned;
            SetMode(_pinned ? Mode.Expanded : DesiredRestMode());
        };
        _bubble.MouseLeftButtonUp += (_, e) => { e.Handled = true; ActivateBubble(); };
        _content.IsHitTestVisible = false;
    }

    /// <summary>阴影层数 / 浓度随展开进度和主题变化时，按当前实际层数重刷一次每层浓度（平时不碰）。</summary>
    private void SetupHwnd()
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        Native.SetExStyle(_hwnd, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT, true);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        SetupShadowSurface();
        _powerNotify = BrightnessWatcher.Register(_hwnd);
        SetupScreen();
        SetupClipboard();
        SetupClickLock();
        if (!SnapshotMode) RegisterParking();
        if (_layered) return;
        // 主窗从显示起一直保持 WS_EX_LAYERED + LWA_ALPHA(255)：点击穿透由 WS_EX_TRANSPARENT 按真实圆角形体
        // 逐帧 / 按光标维护（跨进程生效）。不再在动画、穿透锁定、停稳时临时加减分层样式——运行时切换分层会让
        // DWM 先用旧表面合成一帧，出现「小胶囊叠着上一次的宽框」的残帧（4871621 复验 real-stretch 第 2168 帧）。
        Native.SetExStyle(_hwnd, Native.WS_EX_LAYERED, true);
        SetLayeredWindowAttributes(_hwnd, 0, 255, 0x2 /*LWA_ALPHA*/);

        var src = HwndSource.FromHwnd(_hwnd);
        if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
        var m = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        Native.DwmExtendFrameIntoClientArea(_hwnd, ref m);
        var corner = 1; // DWMWCP_DONOTROUND
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        var border = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_BORDER_COLOR, ref border, sizeof(int));
        var backdrop = 1; // DWMSBT_NONE
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
        SetGlass(Theme.IsGlass);
    }


    // ───────────────────────────── 状态 ─────────────────────────────

    private Mode DesiredRestMode() => OsdActive ? Mode.Compact : _store.HasPill() || MusicPlaying ? Mode.Compact : Mode.Idle;

    public void OnMediaChanged()
    {
        RebuildCompact();
        if (_mode == Mode.Expanded) RebuildExpanded(waitForSettle: true, source: "media");
        else { _expDirty = true; SetMode(DesiredRestMode()); }
    }

    private void SetMode(Mode m)
    {
        var modeChanged = m != _mode;
        var wasExpanded = _mode == Mode.Expanded;
        var opening = m == Mode.Expanded && !wasExpanded;
        if (opening && _toolSheet == null && _parking is { Entries.Count: > 0 })
        {
            var before = _parking.Entries.Count;
            _parking.Prune();
            if (_parking.Entries.Count != before) _expDirty = true;
        }
        if (m != Mode.Expanded && _mode == Mode.Expanded) OnCollapsed();
        // Private sheets are erased immediately on collapse. Reverse into a real
        // page even if the previous height animation has not settled yet.
        if (opening && _expDirty && _expStack == null && _animating && !_rebuildingExpanded) BuildExpandedTree();
        else if (m == Mode.Expanded && _expDirty && !_animating) RebuildExpanded();
        _mode = m;
        if (opening) { StaggerIn(); RaiseTop(); }
        (_w.Target, _h.Target, _r.Target) = m switch
        {
            Mode.Expanded => (_toolWidth, wasExpanded && _animating ? _h.Target : _expandedH, ExpandedShellRadius),
            Mode.Compact => SideCompact ? (IslandLayout.SideW, IslandLayout.SideH, IslandLayout.SideW / 2) : (_compactW, CompactH, CompactH / 2),
            _ => RestSize(),
        };
        // 展开时带一点过冲（宽 ζ0.72、高 ζ0.76），收起临界阻尼更干脆；悬停时先胀大一圈
        ShapeMotion(m, wasExpanded);
        _idleOp.Target = m == Mode.Idle && !Minimal ? 1 : 0;
        _compactOp.Target = m == Mode.Compact ? 1 : 0;
        _expOp.Target = m == Mode.Expanded ? 1 : 0;
        if (ReferenceEquals(_bubble.Tag, this) != AccessoryActive) RebuildBubble(_store.Pill());
        _bubbleOp.Target = BubbleVisible(m) ? 1 : 0;
        _bubble.IsHitTestVisible = m != Mode.Expanded;
        _idle.IsHitTestVisible = false;
        _compact.IsHitTestVisible = false;
        _expanded.IsHitTestVisible = m == Mode.Expanded;
        _content.IsHitTestVisible = m == Mode.Expanded;
        if (!modeChanged && !_animating && Springs.All(s => s.IsSettled)) return;
        if (ReducedMotion)
        {
            _idleOp.Snap(_idleOp.Target);
            _compactOp.Snap(_compactOp.Target);
            _expOp.Snap(_expOp.Target);
            _bubbleOp.Snap(_bubbleOp.Target);
            AfterStep(true);
        }
        if (_glass != null && _glass.Host.Visibility == Visibility.Visible) _glass.Refresh();
        Kick();
    }

    private void QueueStoreRefresh()
    {
        // 合并同一批写入，刷新让渲染和输入先走，写入方也不用等界面重建。
        if (_storeRefresh != null) return;
        _storeRefresh = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _storeRefresh = null;
            OnStoreChanged();
        }));
    }

    private void OnStoreChanged()
    {
        NoteHeld();
        var ranked = _store.Pill();
        var top = ranked.Count > 0 ? ranked[0] : null;
        var newTop = top != null && top.Id != _lastTopId;
        // 新的头条活动：像 iOS 一样先展开“偷看”几秒
        var fresh = top != null && (top.Id != _lastTopId || top.Updated > _lastTopUpdated)
                    && (DateTime.Now - top.Updated).TotalSeconds < 2
                    && (top.Id != _lastTopId || top.Kind is ActivityKind.Done or ActivityKind.Error or ActivityKind.WaitingApproval);
        _lastTopId = top?.Id;
        _lastTopUpdated = top?.Updated ?? DateTime.MinValue;
        RebuildCompact();
        if (newTop && _mode == Mode.Compact && _compactOp.Value > 0.5) CompactSwapIn();
        RebuildBubble(ranked);
        _expDirty = true;
        if (_mode == Mode.Expanded)
        {
            if (!_animating) RebuildExpanded();
        }
        else if (!(fresh && Attend(top!))) SetMode(DesiredRestMode());
    }

    private void OnSecond()
    {
        var now = DateTime.Now;
        var text = now.ToString(Features.On(Features.Clock12) ? "h:mm" : "HH:mm", CultureInfo.InvariantCulture);
        if (text != _clockText)
        {
            _clockText = text;
            _idleClock.Text = text;
            UpdateIdleWidth();
            RebuildSideIdle();
            _expDirty = true;
        }
        if (_expDirty && _mode == Mode.Expanded && !_animating) RebuildExpanded();
        UpdateMediaProgress();
        OnPageSecond();
        TickCapsuleStats();
        CheckFocusDigest();
        if (now.Second % 5 == 0) _store.Expire();
        if (_peekUntil != DateTime.MinValue && now > _peekUntil && !_pinned && !ToolHeld && _hoverSince == DateTime.MaxValue)
        {
            _peekUntil = DateTime.MinValue;
            SetMode(DesiredRestMode());
        }
        UpdateVisibility();
        ContextTick();
        if (now.Second % 2 == 0) GuardTopmost();
        OledTick(now);
    }

    /// <summary>点一行：返回 true 表示已经打开了对应软件。</summary>
    public Func<LiveActivity, bool>? OpenRequested;
    private IReadOnlyList<string> _todos = Array.Empty<string>();

    public void SetTodos(IReadOnlyList<string> todos)
    {
        _todos = todos;
        _expDirty = true;
        if (_mode == Mode.Expanded && (!_animating || _page == Page.Todo) && _page is Page.Todo or Page.Widgets or Page.Home) RebuildExpanded();
    }

    /// <summary>切到还没有数据的城市：先空着，不显示上一个城市的天气。</summary>
    public void ClearWeather()
    {
        _weather = null;
        _wx = null;
        RebuildIdle();
        _expDirty = true;
    }

    public void SetWeather(WeatherSnapshot w, WeatherDetail? detail)
    {
        _weather = w;
        if (detail != null) _wx = detail;
        RebuildIdle();
        if (MusicPlaying && CapsuleStore.Current.IsOn(CapsuleState.Playing, "weather")) RebuildCompact();
        _expDirty = true;
    }

    // ───────────────────────────── 鼠标 ─────────────────────────────

    private void Poll()
    {
        if (_hwnd == IntPtr.Zero || !Native.GetCursorPos(out var p)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var x = (p.X / dpi.DpiScaleX) - Left;
        var y = (p.Y / dpi.DpiScaleY) - Top;
        // 点击穿透只看真实圆角形体（圆角胶囊 + 可见气泡）；先按它维护穿透位，再算带容差的悬停范围。
        SyncClickThrough(x, y);
        var (pillLeft, pillTop) = Origin(_w.Value, _h.Value);
        // 极简小条很细：悬停容差放宽一点，好够着。容差只管胀大 / 悬停展开，不让透明区域挡点击
        var slop = Minimal && _mode == Mode.Idle ? 10 : 6;
        var side = ActiveDock != DockSide.Top;
        var (gx, gy) = (x - _rootShift.X, y - _rootShift.Y);
        var pill = _pillGeo.Rect;
        var inPill = pill.Width > 1 && pill.Height > 1
                     && IslandHit.InHoverRoundedRect(gx, gy, pill.X, pill.Y, pill.Width, pill.Height, _pillGeo.RadiusX, slop);
        var inBubble = false;
        if (_bubble.Opacity > 0.5)
        {
            var diameter = CompactH * _bubbleScale.ScaleX;
            var bx = _bubbleShift.X;
            var by = TopGap + (CompactH - diameter) / 2;
            inBubble = IslandHit.InCircle(gx, gy, bx + diameter / 2, by + diameter / 2, diameter / 2 + slop);
        }
        var onShape = !_clickThrough;                                   // 指针落在真实形体上（SyncClickThrough 刚算过）
        var inside = !_hidden && !ClickLocked && (inPill || inBubble);   // 悬停触发的容差范围；穿透锁定时整座岛都当不在

        var now = DateTime.Now;

        // 鼠标顶到屏幕最上沿、正好在岛的正上方（左右各留 24 DIP），停稳一下就呼出岛；
        // 一路划过去（去点浏览器标签 / 关闭按钮）不算，按着鼠标键（拖窗口到顶部最大化之类）不算；
        // 全屏时岛藏起来也按它本来的位置算，照样能呼出；手动隐藏时不打扰
        var m = _monRect;
        var buttons = (Native.GetAsyncKeyState(0x01) & 0x8000) != 0 || (Native.GetAsyncKeyState(0x02) & 0x8000) != 0;
        var spanL = (int)Math.Round((Left + pillLeft) * dpi.DpiScaleX);
        var spanR = (int)Math.Round((Left + pillLeft + _w.Value) * dpi.DpiScaleX);
        var onEdge = (!_hidden || CanWakeFromHidden(WakeSource.EdgeHover)) && !buttons && !ClickLocked
                     && (side ? OnSideEdge(p, pillTop, _h.Value, dpi)
                              : _winAtTop && EdgeZone.Contains(p.X, p.Y, new Box(m.Left, m.Top, m.Right, m.Bottom), spanL, spanR, (int)Math.Round(EdgeMarginDip * dpi.DpiScaleX)));
        if (!onEdge && (side ? (Dock == DockSide.Left ? p.X > m.Left + 8 : p.X < m.Right - 8) : p.Y > m.Top + 8)) _edgeArmed = true;
        var dipX = (int)Math.Round(p.X / dpi.DpiScaleX); var dipY = (int)Math.Round(p.Y / dpi.DpiScaleY);
        if (_edgeGate.Update(onEdge && _edgeArmed && _mode != Mode.Expanded, dipX, dipY, now))
        {
            _edgeArmed = false; _edgeSummoned = true; _edgeGate.Reset();
            if (_hidden) { _edgeShow = true; _hidden = false; _show.Target = 1; }   // SetMode 启动同一段展开和显隐动画
            SetMode(Mode.Expanded);
        }
        // 从顶边呼出后，鼠标还贴在顶部那一条里就别收回去，给它时间挪进岛
        var keep = _edgeSummoned && (side ? (Dock == DockSide.Left ? p.X <= m.Left + 6 : p.X >= m.Right - 6) : p.Y <= m.Top + 6);
        if (_mode != Mode.Expanded) _edgeSummoned = false;

        if (inside && _mode != Mode.Expanded && (inBubble && AccessoryActive || inPill && _osd == OsdKind.Volume))
        {
            // A nearby click target must not morph out from under the pointer.
            _hoverGate.Reset();
            SetSwell(false);
            return;
        }
        if (inside)
        {
            if (_hoverSince == DateTime.MaxValue) _hoverSince = now;
            _outsideSince = DateTime.MinValue;
            _edgeSummoned = false;
            // 收起的岛：指针停稳一下才展开（擦过去不展开）；已经展开的岛照常。
            // 胀大只给真正踩在形体上的指针：只蹭到容差边 / 软影的指针不能把胶囊“涨到”自己脚下再吃掉点击
            SetSwell(onShape && _mode != Mode.Expanded && !buttons);
            if (_mode != Mode.Expanded && _hoverGate.Update(!buttons, dipX, dipY, now)) { _hoverGate.Reset(); SetMode(Mode.Expanded); }
        }
        else
        {
            _hoverSince = DateTime.MaxValue; _hoverGate.Reset();
            SetSwell(false);
            if (keep) _outsideSince = now;
            else if (_outsideSince == DateTime.MinValue) _outsideSince = now;
            if (_mode == Mode.Expanded && !_pinned && !ToolHeld && !_swiping && !_editing && now > _peekUntil && (now - _outsideSince).TotalMilliseconds > 300)
                SetMode(DesiredRestMode());
        }

        // 鼠标离岛很远时降低轮询频率，空转几乎不耗 CPU
        var far = (y > WinH + 160 || x < -300 || x > WinW + 300) && p.Y > m.Top + 8;
        var want = far && !_animating ? 50 : 16;
        if ((int)_poll.Interval.TotalMilliseconds != want) _poll.Interval = TimeSpan.FromMilliseconds(want);
    }

    /// <summary>
    /// 光标是否踩在真实可点击形体上（圆角胶囊本体 + 可见的圆形气泡），窗口内 DIP 坐标。
    /// Poll、逐帧同步和 _hitSync 都用这一份判定；软影、容差、窗口矩形都不算。
    /// </summary>
    private bool PointHitsIsland(double x, double y)
    {
        if (_hidden || ClickLocked) return false;
        var (gx, gy) = (x - _rootShift.X, y - _rootShift.Y);   // _pillGeo / 气泡在 _root 坐标里，显隐滑动由 _rootShift 平移
        var pill = _pillGeo.Rect;
        if (IslandHit.InRoundedRect(gx, gy, pill.X, pill.Y, pill.Width, pill.Height, _pillGeo.RadiusX)) return true;
        if (_bubble.Opacity > 0.5)
        {
            var diameter = CompactH * _bubbleScale.ScaleX;
            var bx = _bubbleShift.X;
            var by = TopGap + (CompactH - diameter) / 2;
            return IslandHit.InCircle(gx, gy, bx + diameter / 2, by + diameter / 2, diameter / 2);
        }
        return false;
    }

    /// <summary>
    /// 按真实圆角形状维护 WS_EX_TRANSPARENT（主窗一直分层，这一位跨进程生效）：
    /// 光标在形体上 → 关穿透，接住点击（不必等 16 ms 的 Poll）；光标在圆角外沿 / 软影 / 窗口空白 → 立刻恢复穿透。
    /// </summary>
    private void SyncClickThrough(double x, double y)
    {
        if (_hwnd == IntPtr.Zero) return;
        var inside = PointHitsIsland(x, y);
        if (inside == !_clickThrough) return;
        _clickThrough = !inside;
        Native.SetExStyle(_hwnd, Native.WS_EX_TRANSPARENT, _clickThrough);
    }

    private void SyncClickThroughFromCursor()
    {
        if (_hwnd == IntPtr.Zero || !Native.GetCursorPos(out var p)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        SyncClickThrough((p.X / dpi.DpiScaleX) - Left, (p.Y / dpi.DpiScaleY) - Top);
    }

    // ───────────────────────────── 动画 ─────────────────────────────

    private TimeSpan _animStart;

    // 弹簧是在 CompositionTarget.Rendering 里手动推的，WPF 只有在有动画要跑时才会按高帧率出帧。
    // 动画期间挂一个看不见的「节拍器」动画，DesiredFrameRate = 屏幕刷新率，让渲染线程跟上 120 Hz。
    private readonly System.Windows.Shapes.Rectangle _pacer = new() { Width = 1, Height = 1, Opacity = 0, IsHitTestVisible = false };
    private void StartPacer()
    {
        if (_pacer.Parent == null) _root.Children.Add(_pacer);
        var a = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(a, PerfGuard.Hz);
        _pacer.BeginAnimation(WidthProperty, a);
        Native.FastTimers(Perf.Has("hires")); // 实测对这台机器出帧无改善，只留作测速开关
    }
    private void StopPacer() { _pacer.BeginAnimation(WidthProperty, null); Native.FastTimers(false); }

    private void Kick()
    {
        if (_windowClosed) return;
        if (ReducedMotion)
        {
            _w.Snap(_w.Target);
            _h.Snap(_h.Target);
            _r.Snap(_r.Target);
            ApplyFrame();
        }
        if (_animating) return;
        _animating = true;
        _lastRender = TimeSpan.Zero;
        // 动画首帧整窗重绘一遍：之前停稳时留下的表面只覆盖了胶囊附近，不整窗清一次容易露出旧画面残片。
        if (!_layered && !SnapshotMode) _root.InvalidateVisual();
        CompositionTarget.Rendering += OnRendering;
        StartPacer();
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var t = ((RenderingEventArgs)e).RenderingTime;
        if (t == _lastRender) return;
        var dt = _lastRender == TimeSpan.Zero ? 1.0 / 60 : (t - _lastRender).TotalSeconds;
        if (_frames == 0) { _animStart = t; Stats.Begin(); _dwm0 = Native.DwmTiming(); }
        Stats.Frame(_frames == 0 ? null : dt);
        _frameSw.Restart();
        // Input 优先级排在这一帧的布局 + 渲染提交之后：量到的是 UI 线程这一帧总共忙了多久
        Dispatcher.BeginInvoke(DispatcherPriority.Input, _frameDone);
        _lastRender = t;
        _frames++; if (_frames > 1) { _maxDt = Math.Max(_maxDt, dt); if (dt > FrameStats.SlowThreshold(App.Hz)) _slowFrames++; }
        foreach (var s in Springs) s.Step(dt);
        AfterStep(false);
        var settled = true;
        foreach (var s in Springs) settled &= s.IsSettled;
        ApplyFrame();
        if (_flipping) settled = false; // 翻页残影还在淡出
        if (settled)
        {
            AfterStep(true);
            // 停稳时把弹簧精确归位：否则透明度停在 0.97、缩放停在 0.998，整页文字会被缩放采样而发糊
            foreach (var s in Springs) s.Snap(s.Target);
            CompositionTarget.Rendering -= OnRendering;
            _animating = false;
            StopPacer();
            ApplyFrame(); // 停稳后把窗口区域收回到最终大小
            if (_glass.Host.Visibility == Visibility.Visible) _glass.Refresh(); // 停稳立刻补一张当前背景，不等下一个 50 ms
            if (_afterSettle is { } after) { _afterSettle = null; after(); }
            DwmDelta();
            App.Log(Stats.End(_mode.ToString(), App.Hz));
            _frames = 0; _slowFrames = 0; _maxDt = 0;
            if (_mode != Mode.Expanded) App.TrimSoon();
            else if (!_animating)
            {
                if (_pendingPageFlip is { } flip) GoTo(flip.page, flip.dir);
                else
                {
                    if (_expDirty)
                    {
                        if (_deferredRebuildCaller is { } caller) RebuildExpanded(caller: caller.name, file: caller.file, line: caller.line);
                        else RebuildExpanded();
                    }
                    if (!_animating) RetargetExpandedHeight();
                }
                SchedulePrebuild();
            }
        }
    }

    private void ApplyFrame()
    {
        FrameAppliedForTest?.Invoke();
        StepFlip();
        ApplyPageOffset();
        // 极简小条只有 5 DIP 厚：下限放到 4，半径不超过一半厚度
        var w = Math.Max(4, _w.Value);
        var h = Math.Clamp(_h.Value, 4, WinH - TopGap - 1);
        var capsuleRadius = IslandLayout.CapsuleRadius(w, h);
        var r = _morphing || _mode == Mode.Expanded ? Math.Clamp(_r.Value, 2, capsuleRadius) : capsuleRadius;
        var (left, top) = Origin(w, h);
        var shapeP = Math.Clamp(_expOp.Value, 0, 1);

        var shell = new Rect(left, top, w, h);
        if (_pillGeo.Rect != shell || _pillGeo.RadiusX != r) SetPillGeometry(shell, r);
        // 内容层按「顶部居中」排版，整体平移到胶囊实际位置（侧边停靠时贴边、竖直居中）
        var cl = (WinW - w) / 2;
        var contentClip = new Rect(cl, TopGap, w, h);
        if (_clip.Rect != contentClip || _clip.RadiusX != r) { _clip = new RectangleGeometry(contentClip, r, r); _content.Clip = _clip; }
        _dockShift.X = left - cl; _dockShift.Y = top - TopGap;
        var pixel = 1 / VisualTreeHelper.GetDpi(this).PixelsPerDip;
        _rim.StrokeThickness = pixel;
        _rim.Opacity = 0.8 + 0.2 * shapeP;
        var rimRect = new Rect(left + pixel / 2, top + pixel / 2, Math.Max(0, w - pixel), Math.Max(0, h - pixel));
        var rimRadius = IslandLayout.InnerRadius(r, pixel / 2);
        if (_rimGeo.Rect != rimRect || _rimGeo.RadiusX != rimRadius) { _rimGeo = new RectangleGeometry(rimRect, rimRadius, rimRadius); _rim.Data = _rimGeo; }
        if (_innerRim.Visibility == Visibility.Visible)
        {
            // 内圈亮边离外沿 2.5 DIP；高光在左上，形变时按弹簧离目标的偏差晃一下（停稳就回原位，不跑循环）
            var innerRect = new Rect(left + 2.5, top + 2.5, Math.Max(0, w - 5), Math.Max(0, h - 5));
            var innerRadius = Math.Max(0, r - 2.5);
            if (_innerRimGeo.Rect != innerRect || _innerRimGeo.RadiusX != innerRadius) { _innerRimGeo = new RectangleGeometry(innerRect, innerRadius, innerRadius); _innerRim.Data = _innerRimGeo; }
            var sw = Math.Min(w * 0.55, 220); var sh = Math.Min(h * 0.9, 90);
            _spec.Width = sw; _spec.Height = sh;
            Canvas.SetLeft(_spec, left + w * 0.06); Canvas.SetTop(_spec, top - sh * 0.38);
            _specShift.X = Math.Clamp((_w.Value - _w.Target) * 0.35, -24, 24);
            _specShift.Y = Math.Clamp((_h.Value - _h.Target) * 0.25, -14, 14);
        }

        ApplyLayers(h);

        var bo = Math.Clamp(_bubbleOp.Value, 0, 1);
        _bubble.Opacity = bo;
        var bScale = 0.6 + 0.4 * Math.Clamp(_bubbleOp.Value, 0, 1.2);
        _bubbleScale.ScaleX = _bubbleScale.ScaleY = bScale;
        _bubbleShift.X = left + w + 8 - (1 - _bubbleOp.Value) * 22;

        var show = Math.Clamp(_show.Value, 0, 1);
        var opacity = show * Theme.IslandOpacity;
        if (_root.Opacity != opacity) _root.Opacity = opacity;
        var (shiftX, shiftY) = IslandLayout.HideShift(ActiveDock, show, w, h, TopGap);
        if (_rootShift.X != shiftX) _rootShift.X = shiftX;
        if (_rootShift.Y != shiftY) _rootShift.Y = shiftY;
        UpdateIslandShadow(shell, r, shapeP, SnapshotMode ? 1 : opacity);
        UpdateHitRegion(shell, r, shapeP, bo, show);
        if (_sysOn && _sys != null)
        {
            var s = VisualTreeHelper.GetDpi(this).DpiScaleX;
            _sys.Update(left * s, top * s, w * s, h * s, r * s, show, _rootShift.X * s, _rootShift.Y * s, _animating);
        }
    }

    // ───────────────────────────── 外观 ─────────────────────────────

    internal void ApplyLook(Theme.Look look)
    {
        Theme.Apply(look);
        Theme.ApplyPack(ThemeStore.Active);
        _pill.Fill = ShellFill;
        _bubble.Background = ShellFill;
        _sheen.Fill = Theme.Sheen;
        _sheen.Visibility = Theme.Sheen == null ? Visibility.Collapsed : Visibility.Visible;
        _innerRim.Stroke = Theme.InnerRim;
        _innerRim.Visibility = Theme.InnerRim == null ? Visibility.Collapsed : Visibility.Visible;
        _spec.Fill = Theme.Specular;
        _spec.Visibility = Theme.Specular == null ? Visibility.Collapsed : Visibility.Visible;
        _idleClock.Foreground = Theme.Primary;
        _idleTemp.Foreground = Theme.Secondary;
        _idleWeatherGlyph.Foreground = Theme.Secondary;
        _idleClock.FontFamily = Theme.Text; _idleIme.FontFamily = Theme.Text; _idleCountdown.FontFamily = Theme.Text;
        if (_hwnd != IntPtr.Zero) SetGlass(Theme.IsGlass);
        _pluginCards.Clear();
        _pageHosts.Clear();
        RebuildIdle();
        RebuildSideIdle();
        RebuildCompact();
        if (Side) RebuildSideCompact();
        RebuildBubble(_store.Pill());
        RebuildExpanded();
        _refreshFeedbackPalette?.Invoke();
        _refreshRatingPalette?.Invoke();
        ApplyFrame();
        Theme.NotifyThemeChanged();
    }

    
    // 液态玻璃：系统亚克力模糊铺满窗口，再用窗口区域把它裁成胶囊的形状，跟着弹簧每帧更新
    // 系统模糊（亚克力/背景模糊）在这台 Win11 24H2 上不吃窗口区域裁剪：要么糊满整块窗口，要么关掉透明扩展后露出黑块。
    // 所以玻璃外观不用系统模糊，只用半透明白 + 高光描边 + 顶部反光，窗口始终保持透明扩展。
    private GlassBackdrop _glass = null!;
    private Action? _afterSettle;
    // 玻璃背景：默认系统合成模糊（SystemGlass 底板窗口），Win10 / 合成不可用 / 用户选了截屏时退回 GlassBackdrop 截屏模糊
    internal static GlassMode GlassModePref = GlassMode.System;
    private SystemGlass? _sys;
    private bool _sysOn;
    private GlassRender _glassRender = GlassRender.None;
    internal GlassRender GlassState => _glassRender;

    private void SetGlass(bool on)
    {
        if (_layered || SnapshotMode || _hwnd == IntPtr.Zero) return;
        var want = on ? GlassPref.Resolve(GlassModePref, Environment.OSVersion.Version.Build, SystemLook.TransparencyOn) : GlassRender.None;
        var sys = want is GlassRender.SystemBlur or GlassRender.SystemSolid;
        if (sys)
        {
            _sys ??= new SystemGlass(_hwnd);
            if (!_sys.Create()) { want = SystemLook.TransparencyOn ? GlassRender.Capture : GlassRender.None; sys = false; }
            else { _sys.SetSolid(want == GlassRender.SystemSolid, !SystemLook.AppsLight); _sys.SetLiquid(Theme.IsLiquid); }
        }
        if (!sys) _sys?.Show(false);
        if (sys && !_sysOn) { _lastSysRgn = null; }   // 底板刚打开：下一帧把当前区域也套给它
        _sysOn = sys;
        _glass.Enable(_hwnd, want == GlassRender.Capture);
        _glass.Host.Opacity = Theme.IsLiquid ? 0.4 : 1; // 液态玻璃：截屏模糊只透出四成，中间更通透
        if (want != _glassRender) App.Log($"玻璃背景: {want}（设置 {GlassPref.Serialize(GlassModePref)}，系统 {Environment.OSVersion.Version.Build}，透明效果 {(SystemLook.TransparencyOn ? "开" : "关")}）");
        _glassRender = want;
    }

    /// <summary>托盘 / 设置里换玻璃背景做法。</summary>
    public void SetGlassMode(GlassMode m)
    {
        GlassModePref = m;
        App.SaveGlass(m);
        SetGlass(Theme.IsGlass);
        ApplyFrame();
    }

    /// <summary>系统「透明效果」或深浅色改了：重新决定玻璃背景。</summary>
    private void OnSystemLookChanged()
    {
        SystemLook.Refresh();
        if (!Theme.IsGlass) return;
        if (Theme.IsLiquid) { ApplyLook(Theme.Look.Liquid); return; } // 液态玻璃跟随系统深浅色
        SetGlass(true);
        ApplyFrame();
    }

    /// <summary>要截的那块：当前尺寸和弹簧目标尺寸里更大的那个，再外扩一点，动画途中边缘也有底。</summary>
    private Rect? GlassArea()
    {
        if (_show.Value < 0.02 && _show.Target < 0.5) return null;
        var w = Math.Max(_w.Value, _w.Target) + 16;
        var h = Math.Max(_h.Value, _h.Target) + 12;
        var (gx, gy) = Origin(w - 16, h - 12);
        return new Rect(gx - 8, gy - 4, w, h);
    }

    // 主窗区域恒为整窗，见 UpdateHitRegion 里关于旧表面残留的说明。

    // 非分层岛靠窗口区域把点击还给桌面。这个区域还会硬裁画面：阴影现在画在窗口里，
    // 所以区域取「胶囊 + 软影外沿包络」（圆角同步外扩），软影和圆弧边缘的覆盖像素都保留。
    private void UpdateHitRegion(Rect shell, double radius, double shapeP, double bubbleOp, double show)
    {
        if (_hwnd == IntPtr.Zero || SnapshotMode) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        IslandRegion Shape(Rect bounds, double r) => IslandRegion.Enclose(
            (bounds.Left + _rootShift.X) * dpi.DpiScaleX,
            (bounds.Top + _rootShift.Y) * dpi.DpiScaleY,
            (bounds.Right + _rootShift.X) * dpi.DpiScaleX,
            (bounds.Bottom + _rootShift.Y) * dpi.DpiScaleY,
            r * dpi.DpiScaleX, r * dpi.DpiScaleY);
        var visible = show >= 0.02 || _show.Target > 0.5;
        var diameter = CompactH * _bubbleScale.ScaleX;
        var (spread, drop) = IslandShadow.Hull(shapeP);
        // 动画期间阴影层隐藏，命中区域只罩住胶囊本身（外扩 1.5 DIP 容纳抗锯齿边缘），
        // 不把看不见的软影包络算进去；停稳阴影出现后再扩展到「胶囊 + 软影包络」。
        var margin = _animating ? 1.5 : spread;
        var shift = _animating ? 0 : drop;
        var hull = new Rect(shell.X - margin, shell.Y - margin + shift, shell.Width + 2 * margin, shell.Height + 2 * margin);
        var tight = (Body: visible ? Shape(hull, radius + margin) : default,
            Bubble: visible && bubbleOp > 0.01
                ? (IslandRegion?)Shape(new Rect(_bubbleShift.X, TopGap + (CompactH - diameter) / 2, diameter, diameter), diameter / 2)
                : null);
        // 主窗不使用 SetWindowRgn（保持系统默认的整窗区域）。运行时在「动画→整窗 / 停稳→胶囊+软影包络」之间
        // 来回改窗口区域，会在区域重新放大时把之前被区域挡住的旧表面像素露出来：小胶囊旁边叠着上一次展开的
        // 宽框残片、或下一次展开的头几帧露出上一次展开的顶部（rework-4871621 复验帧 2168 及 r3 四个外观录像）。
        // 画面裁剪由 _pillGeo / _content.Clip / 阴影排除几何各自负责；点击穿透由 WS_EX_TRANSPARENT 按真实
        // 圆角形体维护（见 SyncClickThrough），都不依赖窗口区域。
        if (_animating) SyncClickThroughFromCursor();
        if (visible && !Side) FitHeight(Math.Max(tight.Body.Bottom, tight.Bubble?.Bottom ?? 0), dpi.DpiScaleY);
        // 底板对其它进程的窗口不能只靠 HTTRANSPARENT；停稳时按胶囊本体裁剪并逐帧跟随。
        // 动画期间底板保持整窗 region（避免裁剪它的合成视觉），同时整个窗口加上
        // WS_EX_LAYERED | WS_EX_TRANSPARENT：系统命中测试会直接跳过它，跨进程也不会挡住下层窗口。
        if (_sysOn && _sys != null)
        {
            var bodyKey = _animating ? Shape(new Rect(-_rootShift.X, -_rootShift.Y, WinW, WinH), 0) : Shape(shell, radius);
            var pillKey = (Body: visible ? bodyKey : default, Bubble: _animating ? null : tight.Bubble);
            if (pillKey != _lastSysRgn)
            {
                _lastSysRgn = null;
                if (_sys.SetRegion(pillKey.Body.CreateRegion(pillKey.Bubble))) _lastSysRgn = pillKey;
            }
            _sys.SetHitPassthrough(_animating);
        }
        else
        {
            _lastSysRgn = null;
            _sys?.SetHitPassthrough(false);
        }
    }

    private (IslandRegion Body, IslandRegion? Bubble)? _lastSysRgn;

    // 截图工具（PixPin、Snow Shot…）的「窗口识别」按窗口矩形框选，不看窗口区域：
    // 收起停稳后把窗口本身的高度收到岛 + 阴影那么高（左上角不动，内容不用挪，不会闪），
    // 要展开 / 变高的那一帧先放回整高，再开始动画。
    // 改 WPF 自己的 Height（而不是直接 SetWindowPos），否则 WPF 下次布局会按旧的 Height 把窗口改回去
    private void FitHeight(int needPx, double scale)
    {
        if (SnapshotMode || _layered) return;
        var need = Math.Ceiling(needPx / scale) + 2;
        var cur = Height;
        double want;
        if (_mode == Mode.Expanded || _animating) want = need > cur ? WinH : cur;
        else want = Math.Min(WinH, need);
        if (want < cur - 0.5)
        {
            // 变矮晚两帧再改窗口高度（尤其是强制停稳 SettleNow 从整高一下收到胶囊高）：
            // 同一次调用里内容与 Height 一起变时，DWM 会先拿上一帧的旧表面按新高度裁着合成一帧，
            // 露出上一次展开内容的残片。先让新内容在整高下呈现，再把窗口高度收回来。
            _fitShrink = want;
            _fitShrinkTimer ??= CreateFitShrinkTimer();
            if (!_fitShrinkTimer.IsEnabled) _fitShrinkTimer.Start();
            return;
        }
        CancelFitShrink();
        if (Math.Abs(want - cur) < 0.5) return;
        ApplyFitHeight(want);
    }

    private double _fitShrink = -1;
    private DispatcherTimer? _fitShrinkTimer;

    private void CancelFitShrink()
    {
        _fitShrink = -1;
        _fitShrinkTimer?.Stop();
    }

    private void ApplyFitHeight(double want)
    {
        var cur = Height;
        Height = want;
        Stats.Count("height");
        if (DebugHeight) { Native.GetWindowRect(_hwnd, out var r); App.Log($"window height {cur:0} → {want:0} DIP（实际 {r.Bottom - r.Top} px）"); }
    }

    private DispatcherTimer CreateFitShrinkTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Loaded) { Interval = TimeSpan.FromMilliseconds(45) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var want = _fitShrink;
            _fitShrink = -1;
            if (want < 0 || SnapshotMode || _layered || _windowClosed) return;
            if (_mode == Mode.Expanded || _animating) return;   // 这期间又展开了：保持整高，后面由 FitHeight 自己拉回
            if (Height > want + 0.5) ApplyFitHeight(want);
        };
        return timer;
    }
    private static readonly bool DebugHeight = Environment.GetEnvironmentVariable("QISLAND_DEBUG") == "1" || System.IO.File.Exists(System.IO.Path.Combine(App.DataDir, "debug", "height"));

    private static void Place(FrameworkElement layer, double width) => Canvas.SetLeft(layer, Math.Round((WinW - width) / 2));

    private static void Fade(FrameworkElement layer, double v, bool scale = true, bool keepVisible = false)
    {
        var o = Math.Clamp(v, 0, 1);
        if (o > 0.995) o = 1;
        layer.Opacity = o;
        var vis = o < 0.01 && !keepVisible ? Visibility.Hidden : Visibility.Visible;
        if (layer.Visibility != vis) layer.Visibility = vis;
        var st = (ScaleTransform)layer.RenderTransform;
        var k = scale ? 0.94 + 0.06 * o : 1;
        if (st.ScaleX != k) st.ScaleX = st.ScaleY = k;
    }

    // ───────────────────────────── 内容 ─────────────────────────────

    private void RebuildIdle()
    {
        _idleClock.Text = _clockText;
        try { RebuildIdleWeather(); } finally { RebuildSideIdle(); }
        UpdateIdleExtras();
    }

    private void RebuildIdleWeather()
    {
        if (_weather is { } w)
        {
            _idleWeatherGlyph.Text = Theme.WeatherGlyph(w.Code, Theme.IsNight(DateTime.Now));
            _idleWeatherGlyph.Visibility = Visibility.Visible;
            _idleTemp.Text = $"{w.Temperature:0}°";
            _idleTemp.FontFamily = Theme.DefaultDisplay;
            _idleTemp.FontWeight = FontWeights.Bold;
        }
        else
        {
            _idleWeatherGlyph.Text = "";
            _idleWeatherGlyph.Visibility = Visibility.Collapsed;
            _idleTemp.Text = DateTime.Now.ToString("ddd", new CultureInfo("zh-CN"));
            _idleTemp.FontFamily = Theme.Text;
            _idleTemp.FontWeight = FontWeights.Medium;
        }
        Align.Icon(_idleWeatherGlyph, 13);
        Align.Text(_idleTemp);
    }

    private void RebuildCompact()
    {
        RebuildSideCompact();
        _compactLyric = null;
        _compact.Children.Clear();
        _compact.ColumnDefinitions.Clear();
        if (OsdActive) { BuildOsd(); return; }
        var ranked = _store.Pill();
        if (ranked.Count == 0) { if (MusicPlaying) CompactMusic(Media!.Current!); return; }
        var a = ranked[0];

        _compact.Height = CompactH;
        _compact.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _compact.ColumnDefinitions.Add(new ColumnDefinition());
        _compact.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 紧凑态同心布局：36 高胶囊内嵌 24 图标 → inset 6、内圆角 12；位图应用图标保留原形状，水平 inset 多 2（squircle 光学补偿）。
        var tileInset = DesignMetrics.Concentric(CompactH, 24).inset;
        var tile = Tile(a.Source, 24, 12, centerInLineBox: true);
        if (tile is Image) tileInset += 2;
        tile.Margin = new Thickness(tileInset, 0, 0, 0);
        tile.VerticalAlignment = VerticalAlignment.Center;   // 紧凑胶囊 36 高，图标默认 Stretch 会贴在格子顶部
        _compact.Children.Add(tile);

        var src = Theme.SourceName(a.Source);
        var titleGap = DesignMetrics.IconTextGap(13, tile: true);
        var title = Txt(13, FontWeights.Bold, Theme.Primary);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.TextAlignment = TextAlignment.Center;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Margin = new Thickness(titleGap, 0, titleGap, 0);
        // 左边的图标已经说明了来源（微信、QQ、Codex…），文字只放内容本身，不再跟一个「微信」
        title.Text = string.IsNullOrWhiteSpace(a.Title) ? src : a.Title;
        Align.Text(title);
        Grid.SetColumn(title, 1);
        _compact.Children.Add(title);

        var tail = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (NoticeCountBadge(a) is { } badge)
        {
            badge.Margin = new Thickness(0, 0, 6, 0);
            tail.Children.Add(badge);
        }
        var status = StatusView(a, compact: true);
        status.VerticalAlignment = VerticalAlignment.Center;
        tail.Children.Add(status);
        Grid.SetColumn(tail, 2);
        tail.Margin = new Thickness(0, 0, PillInset + 2, 0);
        _compact.Children.Add(tail);

        tail.Measure(new Size(double.PositiveInfinity, CompactH));
        var textW = MeasureText(title.Text, 13, title.FontWeight);
        _compactW = Math.Clamp(tileInset + 24 + titleGap + Math.Min(textW, 260) + 10 + tail.DesiredSize.Width, 200, 400);
        _compact.Width = _compactW;
        Place(_compact, _compactW);
        if (_mode == Mode.Compact) _w.Target = _compactW;
    }

    private void RebuildBubble(IReadOnlyList<LiveActivity> ranked)
    {
        if (BuildAccessory()) return;
        if (ranked.Count < 2) { _bubble.Child = null; return; }
        if (ranked.Count == 2)
        {
            var t = Tile(ranked[1].Source, 24, 7);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            _bubble.Child = t;
        }
        else
        {
            var tb = Txt(12.5, FontWeights.SemiBold, Theme.Primary);
            tb.Text = $"+{ranked.Count - 1}";
            Align.Text(tb);
            Align.Numeric(tb);
            tb.HorizontalAlignment = HorizontalAlignment.Center;
            tb.VerticalAlignment = VerticalAlignment.Center;
            _bubble.Child = tb;
        }
    }

    private const long AnimatedRebuildInterval = 100;
    // 外部事件源（媒体 / DPI 变化这类系统回调）在非动画态的合并窗口：窗口内的重复触发只置脏不重建。
    // 用户点击 / 翻页 / 配置开关不带 source，不受此限制，保持即时响应。
    private const long ExternalRebuildInterval = 250;
    private bool _rebuildingExpanded;
    private long _lastExpandedRebuild = -AnimatedRebuildInterval;
    private long _lastExternalRebuild = -ExternalRebuildInterval;
    private (string name, string file, int line)? _deferredRebuildCaller;
    private readonly Queue<long> _expandedRebuildTimes = new();
    private long _lastRebuildStormLog = -60_000;

    private bool CanRebuildExpanded(long now) =>
        !_rebuildingExpanded && (!_animating || now - _lastExpandedRebuild >= AnimatedRebuildInterval);

    private void RebuildExpanded(bool waitForSettle = false, string? source = null, bool track = true,
        [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        if (_toolSheet != null) { _expDirty = false; return; }
        var now = Environment.TickCount64;
        if (!CanRebuildExpanded(now) || waitForSettle && _animating
            || source is { } && now - _lastExternalRebuild < ExternalRebuildInterval)
        {
            // 复用停稳分支；收起时留给下次展开，避免同一轮反复排队。
            _expDirty = true;
            _deferredRebuildCaller = (caller, file, line);
            return;
        }
        if (source is { }) _lastExternalRebuild = now;

        _lastExpandedRebuild = now;
        _deferredRebuildCaller = null;
        _rebuildingExpanded = true;
        try
        {
            // 启动预热一轮连建 13 页属于合法批量重建：不进风暴计数，避免误报。
            if (track)
            {
                while (_expandedRebuildTimes.TryPeek(out var oldest) && now - oldest >= 1000) _expandedRebuildTimes.Dequeue();
                _expandedRebuildTimes.Enqueue(now);
                if (_expandedRebuildTimes.Count > 10 && now - _lastRebuildStormLog >= 60_000)
                {
                    _lastRebuildStormLog = now;
                    App.Log($"rebuild storm: {_expandedRebuildTimes.Count}/s, caller={caller} ({System.IO.Path.GetFileName(file)}:{line})");
                }
            }
            BuildExpandedTree();
            ExpandedRebuiltForTest?.Invoke(source);
        }
        finally { _rebuildingExpanded = false; }
    }

    private void BuildExpandedTree()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _expDirty = false;
        _expanded.Children.Clear();
        _expanded.Width = ExpandedW;
        Place(_expanded, ExpandedW);
        var stack = NewExpandedStack();
        _mediaFill = null; _mediaTime = null;
        BuildPage(stack);
        _pageCache.Clear(); // 数据变了：其他页的缓存一律作废
        _pageHosts.Clear();
        _pageHosts[_page] = (_gaugeHost, _timerHost, _dropZone);
        _expStack = stack;
        ApplyPageOffset();
        _expanded.Children.Add(stack);
        _expandedH = MeasureExpanded(stack);
        _expanded.Height = _expandedH;
        _pageCache[_page] = (stack, _expandedH, _mediaFill, _mediaTime);
        // 动画跑完再接收数据刷新测出的高度，避免高度弹簧一直追着变化的目标。
        if (_mode == Mode.Expanded && !_animating) RetargetExpandedHeight();
        if (sw.Elapsed.TotalMilliseconds > 6) App.Log($"rebuild {_page}: {sw.Elapsed.TotalMilliseconds:0.0} ms{(_animating ? "（动画中）" : "")}");
        Stats.Count("rebuild");
        SchedulePrebuild();
    }

    private void RetargetExpandedHeight()
    {
        if (Math.Abs(_h.Target - _expandedH) <= 0.5) return;
        _h.Target = _expandedH;
        Kick();
    }

    // ── 翻页预建：展开着的时候，趁 UI 空闲把左右相邻的页先建好放进缓存，翻过去直接换上（原来每次翻页现建 30–100 ms）
    private readonly Dictionary<Page, (Border? gauge, Border? timer, Border? drop)> _pageHosts = [];
    private bool _prebuildQueued;

    private void SchedulePrebuild()
    {
        if (_prebuildQueued || SnapshotMode) return;
        _prebuildQueued = true;
        Dispatcher.BeginInvoke(() => { _prebuildQueued = false; PrebuildNeighbor(); }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>一次只建一页（不让空闲时的一次预建拖太久），建完如果还有没建的再排下一次。</summary>
    private void PrebuildNeighbor()
    {
        if (_windowClosed || _toolSheet != null || _pendingPageFlip != null || _mode != Mode.Expanded || _animating || _swiping || _editing || _widgetEdit || _expDirty || _dragging) return;
        foreach (var d in new[] { 1, -1 })
        {
            var p = (Page)((int)_page + d);
            if ((int)p < 0 || (int)p > LastPage || p == Page.Widgets || _pageCache.ContainsKey(p)) continue;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var keepPage = _page;
            var keep = (_expStack, _mediaFill, _mediaTime, _gaugeHost, _timerHost, _dropZone);
            try
            {
                _page = p; _mediaFill = null; _mediaTime = null; // a detached prebuild is not navigation
                var stack = NewExpandedStack();
                BuildPage(stack);
                _pageCache[p] = (stack, MeasureExpanded(stack), _mediaFill, _mediaTime);
                _pageHosts[p] = (_gaugeHost, _timerHost, _dropZone);
            }
            finally
            {
                _page = keepPage;
                (_expStack, _mediaFill, _mediaTime, _gaugeHost, _timerHost, _dropZone) = keep;
            }
            if (sw.Elapsed.TotalMilliseconds > 6) App.Log($"prebuild {p}: {sw.Elapsed.TotalMilliseconds:0.0} ms");
            SchedulePrebuild();
            return;
        }
    }

    /// <summary>
    /// 启动时 UI 线程要花一两秒起各个数据源，这期间排上的第一段形变动画会卡成一帧 1 秒。
    /// 起完以后直接把弹簧归位到目标状态，不演这段动画。
    /// </summary>
    public void SettleNow()
    {
        if (!_animating) return;
        foreach (var s in Springs) s.Snap(s.Target);
        CompositionTarget.Rendering -= OnRendering;
        _animating = false;
        StopPacer();
        EndGhost(); _flipping = false; _flipClock.Reset();
        AfterStep(true);
        ApplyFrame();
        _frames = 0; _slowFrames = 0; _maxDt = 0;
    }

    /// <summary>岛最高能长到多高：窗口高度减去顶部间距，再给底部阴影留一点。</summary>
    private const double MaxIslandH = WinH - TopGap - IslandShadow.BottomExtent - 2;

    private static StackPanel NewExpandedStack() => new() { Margin = new Thickness(PageInset), UseLayoutRounding = true };

    private static double MeasureExpanded(StackPanel stack)
    {
        stack.Measure(new Size(ExpandedW, double.PositiveInfinity));
        // DesiredSize 已含 StackPanel 的四边 Margin。
        return Math.Min(MaxIslandH, Math.Ceiling(stack.DesiredSize.Height));
    }

    /// <summary>
    /// 卡片数据变化后重测视口和页面，更新高度弹簧的目标。
    /// </summary>
    private void RefitExpanded()
    {
        if (_toolSheet != null || _expStack == null || _widgetEdit && _page != Page.Widgets) return;
        if (_page == Page.Widgets) ResizeWidgetViewport();
        var want = MeasureExpanded(_expStack);
        if (Math.Abs(want - _expandedH) < 1) return;
        _expandedH = want;
        _expanded.Height = want;
        if (_pageCache.TryGetValue(_page, out var c)) _pageCache[_page] = (c.stack, want, c.fill, c.time);
        if (_mode == Mode.Expanded) { _h.Target = want; Kick(); }
    }

    // 翻页时优先复用已经建好的页面（组件页每秒刷新，始终现建）
    private readonly Dictionary<Page, (StackPanel stack, double h, Border? fill, TextBlock? time)> _pageCache = [];
    private bool NeedsExpandedRebuild(Page page) => _expDirty || page == Page.Widgets || !_pageCache.ContainsKey(page);

    private void ShowPage()
    {
        if (NeedsExpandedRebuild(_page)) { RebuildExpanded(); return; }
        var c = _pageCache[_page];
        (c.stack.Parent as Panel)?.Children.Remove(c.stack);
        _expanded.Children.Clear();
        _mediaFill = c.fill; _mediaTime = c.time;
        (_gaugeHost, _timerHost, _dropZone) = _pageHosts.TryGetValue(_page, out var hosts) ? hosts : (null, null, null);
        _expStack = c.stack;
        ApplyPageOffset();
        _expanded.Children.Add(c.stack);
        _expandedH = c.h;
        _expanded.Height = c.h;
        if (_mode == Mode.Expanded) _h.Target = c.h;
        UpdateMediaProgress();
        RefitExpanded();
        SchedulePrebuild();
        if (_page == Page.Todo && _todoBox != null && _editing) Dispatcher.BeginInvoke(() => _todoBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>
    /// 首页只放「此刻正在发生」的事：审批、音乐、消息和 Agent。
    /// 待办、倒数日、天气、课表和作业各有自己的页或组件，这里不再重复堆一遍。
    /// </summary>
    private void BuildHome(StackPanel stack)
    {
        var ranked = _store.Ranked().Where(a => !a.Id.StartsWith("hw:")).ToList();
        if (_showAllNotices && ranked.Count > 0) { BuildNoticeList(stack, ranked, full: true); return; }
        _showAllNotices = false;
        var music = Media?.Current;

        foreach (var ac in ApprovalCards()) stack.Children.Add(ac);
        if (AiCardView() is { } aiCard) stack.Children.Add(aiCard);
        if (FocusDoneCard() is { } fd) stack.Children.Add(fd);
        if (ranked.Count == 0)
        {
            stack.Children.Add(HeroClock());
            if (music != null) stack.Children.Add(Glassy(MusicWithLyrics(music)));
        }
        else
        {
            if (music != null) stack.Children.Add(Glassy(MusicWithLyrics(music)));
            BuildNoticeList(stack, ranked, full: false);
        }
        if (QuotaCard() is { } qc) stack.Children.Add(qc);
    }

    // 玻璃主题下把一组内容装进半透明卡片；其它主题原样返回，保持原来的无卡片布局
    private static FrameworkElement Glassy(FrameworkElement child, bool footer = false)
    {
        if (Theme.CardRim == null) return child;
        child.Margin = new Thickness(0);
        var b = new Border
        {
            CornerRadius = ExpandedCardCorners,
            Padding = footer ? new Thickness(14, 0, 14, 0) : new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 0, 4), Child = child,
        };
        Theme.Surface(b);
        return b;
    }

    // 首页天气只留一句有用的话：接下来 12 小时第一次可能下雨的时间
    private string? RainText()
    {
        if (_wx is not { } x) return null;
        var h = x.Hours.Take(12).FirstOrDefault(h => h.Rain >= 40);
        if (h == null) return null;
        var when = h.At.Date == DateTime.Today ? h.At.ToString("H时") : "明天" + h.At.ToString("H时");
        return $"{when}起可能有雨";
    }

    private FrameworkElement? RainHint()
    {
        if (RainText() is not { } t) return null;
        var tb = Txt(12, FontWeights.Medium, Theme.Blue);
        tb.Text = "☂ " + t;
        tb.Margin = new Thickness(6, 0, 0, 8);
        return tb;
    }

    private FrameworkElement HeroClock()
    {
        var g = new Grid { Height = 76 };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        var big = new TextBlock { Text = _clockText, FontFamily = Theme.Display, FontSize = 38, FontWeight = FontWeights.SemiBold, Foreground = Theme.Primary };
        var date = Txt(13, FontWeights.Medium, Theme.Secondary);
        date.Text = DateTime.Now.ToString("M月d日 dddd", new CultureInfo("zh-CN"));
        date.Margin = new Thickness(2, -2, 0, 0);
        left.Children.Add(big);
        left.Children.Add(date);
        g.Children.Add(left);
        if (_weather is { } w)
        {
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 6, 0) };
            var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var gl = WxGlyph(Theme.WeatherGlyph(w.Code, Theme.IsNight(DateTime.Now)), 22, Theme.Primary);
            gl.Margin = new Thickness(0, 4, 8, 0);
            line.Children.Add(gl);
            line.Children.Add(new TextBlock { Text = $"{w.Temperature:0}°", FontFamily = Theme.Display, FontSize = 30, FontWeight = FontWeights.Medium, Foreground = Theme.Primary });
            right.Children.Add(line);
            var d = Txt(12.5, FontWeights.Medium, Theme.Secondary);
            var at = App.WeatherLabel.Length > 0 ? App.WeatherLabel + " · " : "";
            d.Text = _wx is { } x
                ? $"{at}{WeatherParser.Describe(w.Code)} · 体感 {w.FeelsLike:0}°"
                : $"{at}{WeatherParser.Describe(w.Code)}  {w.Low:0}° / {w.High:0}°";
            d.HorizontalAlignment = HorizontalAlignment.Right;
            right.Children.Add(d);
            Grid.SetColumn(right, 1);
            g.Children.Add(right);
        }
        return g;
    }

    private FrameworkElement Row(LiveActivity a, out TextBlock ago)
    {
        var g = new Grid { Height = RowH, Background = Brushes.Transparent };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tile = Tile(a.Source, 34, 10, centerInLineBox: true);
        tile.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(tile);

        var (count, detail) = NoticeDetails(a);
        var subtitle = IslandNoticeText.Subtitle(a.Source, Theme.SourceName(a.Source), a.Title, detail, count);
        var mid = NoticeText(a.Title, subtitle);
        if (a.Dispatch == "otp" && a.Title.StartsWith("验证码 ", StringComparison.Ordinal))
        {
            // 验证码大字：等宽数字、字距拉开，一眼能对着输
            var t = (TextBlock)mid.Children[0];
            t.Text = "";
            t.Inlines.Add(new System.Windows.Documents.Run("验证码  ") { FontSize = 12.5, FontWeight = FontWeights.Medium, Foreground = Theme.Secondary });
            t.Inlines.Add(new System.Windows.Documents.Run(a.Title[4..]) { FontSize = 19, FontWeight = FontWeights.Bold, FontFamily = Mono });
        }
        if (a.Progress is { } p)
        {
            var track = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Theme.Fill, Margin = new Thickness(12, 0, 12, 4), VerticalAlignment = VerticalAlignment.Bottom };
            var fill = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Theme.Blue, HorizontalAlignment = HorizontalAlignment.Left };
            track.Child = fill;
            track.SizeChanged += (_, e) => fill.Width = Math.Max(3, e.NewSize.Width * Math.Clamp(p, 0, 1));
            Grid.SetColumn(track, 1);
            g.Children.Add(track);
        }
        Grid.SetColumn(mid, 1);
        g.Children.Add(mid);

        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        var st = StatusView(a, compact: false);
        st.HorizontalAlignment = HorizontalAlignment.Right;
        right.Children.Add(st);
        ago = Txt(12, FontWeights.Normal, Theme.Secondary);
        Align.Numeric(ago);
        ago.HorizontalAlignment = HorizontalAlignment.Right;
        ago.Margin = new Thickness(0, 3, 0, 0);
        right.Children.Add(ago);
        Grid.SetColumn(right, 2);
        g.Children.Add(right);

        var canOpen = CanOpenItem(a);
        if (a.Dispatch == "otp" && a.Title.StartsWith("验证码 ", StringComparison.Ordinal))
        {
            var chips = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var close = Chip("关闭", () => _store.Remove(a.Id), "收起这条验证码"); close.Margin = new Thickness(0, 4, 6, 0);
            chips.Children.Add(close);
            chips.Children.Add(Chip("复制", () => CopyOtp(a)));
            right.Children.Add(chips);
        }
        if (a.Dispatch is "agenda" or "calendar" && a.OpenUri is { } join) right.Children.Add(Chip("加入", () => Launcher.OpenUri(join, a.Dispatch), "打开会议链接"));
        // QQ 等发系统通知的软件：原通知还在时，给一个去通知中心的入口——点原通知，软件自己会跳到那个会话
        if (a.Dispatch is not "wechat" && a.OpenUri == null && ToastMirror.Current?.Alive(a.Id) == true)
            right.Children.Add(ActionCenterButton());
        if (canOpen) g.Cursor = Cursors.Hand;
        AddHover(g);
        g.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            App.Log($"点击 {a.Id}");
            ActivateItem(a, canOpen);
        };
        if (!a.Sticky)
            g.MouseRightButtonUp += (_, e) => { _store.Remove(a.Id); e.Handled = true; };
        return g;
    }

    // 内部动作只看 Dispatch：外部推送的来源标签写成 otp / download / update 也不会触发对应的内部动作
    private static bool CanOpenItem(LiveActivity a) => a.Dispatch == "otp" || Launcher.CanJump(a) || a.Dispatch is "update" or "system" or "battery" or "device" or "copy" or "download"
        || a.Id == "call" || ActivityDismiss.IsLoginNotice(a.Id);

    internal static bool CanJumpFromPill(LiveActivity a) => a.Dispatch != "otp" && CanOpenItem(a);

    /// <summary>
    /// 收起胶囊直接处理有跳转目标的条目。没有目标或条目是 OTP 时，交给调用方展开列表。
    /// </summary>
    private bool PillJump()
    {
        if (_mode != Mode.Compact || OsdActive) return false;
        var ranked = _store.Pill();
        if (ranked.Count > 0)
        {
            var a = ranked[0];
            if (!CanJumpFromPill(a)) return false;
            App.Log($"点击胶囊 {a.Id}");
            ActivateItem(a, true);
            return true;
        }
        if (MusicPlaying && Media?.Current is { } m) { App.Log("点击胶囊 媒体"); Launcher.OpenMedia(m); return true; }
        return false;
    }

    /// <summary>列表和胶囊点击共用消费规则，先收起提醒，再尝试跳转。</summary>
    private void ActivateItem(LiveActivity a, bool canOpen)
    {
        if (a.Dispatch == "otp") { CopyOtp(a); return; }
        var dismiss = ActivityDismiss.OnClick(a.Kind, a.Dispatch, a.Id, a.Sticky);
        if (dismiss)
        {
            _store.Consume(a);
            RestAfterActivation();
        }
        if (!canOpen) return;
        try
        {
            if (OpenRequested?.Invoke(a) != true) { App.Log($"跳转 {a.Dispatch}: 点击条目后未能打开目标"); return; }
        }
        catch (Exception ex)
        {
            App.Log($"跳转 {a.Dispatch}: 打开目标失败（{ex.GetType().Name}）");
            return;
        }
        if (a.Dispatch is "wechat" or "qq") MessengerFlash.ClearFlash(a.Dispatch, _store);
        if (!dismiss) RestAfterActivation();
    }

    private void RestAfterActivation()
    {
        _pinned = false;
        _peekUntil = DateTime.MinValue;
        SetMode(DesiredRestMode());
    }

    // 主页上的待办：点圆圈直接完成，点文字或"还有 N 件"跳到待办页
    private FrameworkElement TodoBlock()
    {
        var sp = new StackPanel { Margin = new Thickness(2, 6, 0, 0) };
        var open = Todo?.Items.Where(i => !i.Done).ToList();
        for (var k = 0; k < Math.Min(3, _todos.Count); k++)
        {
            var it = open != null && k < open.Count ? open[k] : null;
            var line = new StackPanel { Orientation = Orientation.Horizontal, Height = 24, Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var dot = new Border
            {
                Width = 13, Height = 13, CornerRadius = new CornerRadius(6.5), BorderThickness = new Thickness(1.4),
                BorderBrush = Theme.Tertiary, Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
            };
            line.Children.Add(dot);
            var tx = Txt(13, FontWeights.Normal, Theme.Primary);
            tx.Text = _todos[k];
            tx.VerticalAlignment = VerticalAlignment.Center;
            tx.MaxWidth = ExpandedW - 70;
            line.Children.Add(tx);
            dot.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (it == null) return;
                dot.Background = Theme.Blue; dot.BorderBrush = Theme.Blue;
                tx.Foreground = Theme.Tertiary; tx.TextDecorations = TextDecorations.Strikethrough;
                var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(380) };
                t.Tick += (_, _) => { t.Stop(); Todo?.SetDone(it, true); };
                t.Start();
            };
            line.MouseLeftButtonUp += (_, e) => { if (!e.Handled) { e.Handled = true; GoTo(Page.Todo, 1); } };
            sp.Children.Add(line);
        }
        if (_todos.Count > 3)
        {
            var more = Txt(11.5, FontWeights.Medium, Theme.Tertiary);
            more.Text = $"还有 {_todos.Count - 3} 件待办";
            more.Margin = new Thickness(23, 0, 0, 0);
            more.Cursor = Cursors.Hand;
            more.MouseLeftButtonUp += (_, e) => { e.Handled = true; GoTo(Page.Todo, 1); };
            sp.Children.Add(more);
        }
        return sp;
    }

    private FrameworkElement Footer()
    {
        var g = new Grid { Height = 40, Margin = new Thickness(0, 2, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
        if (_weather is { } w)
        {
            var gl = WxGlyph(Theme.WeatherGlyph(w.Code, Theme.IsNight(DateTime.Now)), 13, Theme.Secondary);
            gl.Margin = new Thickness(0, 1, 7, 0);
            left.Children.Add(gl);
            var tx = Txt(12.5, FontWeights.Medium, Theme.Secondary);
            tx.Text = $"{w.Temperature:0}°  {WeatherParser.Describe(w.Code)}  {w.Low:0}° / {w.High:0}°";
            left.Children.Add(tx);
            if (RainText() is { } rt)
            {
                var rb = Txt(12.5, FontWeights.Medium, Theme.Blue);
                rb.Text = "   " + rt;
                left.Children.Add(rb);
            }
        }
        g.Children.Add(left);
        var clock = Txt(12.5, FontWeights.Medium, Theme.Secondary);
        clock.Text = DateTime.Now.ToString("M月d日 ddd  HH:mm", new CultureInfo("zh-CN"));
        clock.VerticalAlignment = VerticalAlignment.Center;
        clock.Margin = new Thickness(0, 0, 2, 0);
        Grid.SetColumn(clock, 1);
        g.Children.Add(clock);
        return g;
    }

    // ───────────────────────────── 音乐 ─────────────────────────────

    private static Brush HoverFill => Theme.Hover;
    private static Brush PressFill => Theme.Press;

    // 行悬停给一层很淡的底色（圆角，不画任何分隔线），让「能点」这件事看得见
    private static void AddHover(Grid g)
    {
        var bg = new Border { CornerRadius = new CornerRadius(14), Margin = new Thickness(-8, 2, -8, 2), Background = HoverFill, Opacity = 0, IsHitTestVisible = false };
        Grid.SetColumnSpan(bg, Math.Max(1, g.ColumnDefinitions.Count));
        g.Children.Insert(0, bg);
        g.MouseEnter += (_, _) => { bg.Background = HoverFill; HoverFade(bg, true); };
        g.MouseLeave += (_, _) => HoverFade(bg, false);
        g.PreviewMouseLeftButtonDown += (_, _) => { bg.BeginAnimation(OpacityProperty, null); bg.Opacity = 1; bg.Background = PressFill; };
    }

    // 视频用 16:9 缩略图，音乐用方形封面；没有封面时用来源软件的图标
    private static FrameworkElement ArtTile(MediaState m, double size, double radius)
    {
        if (m.Art == null) return Tile(m.AppSource, size, radius);
        var w = m.Video ? Math.Round(size * 16 / 9) : size;
        return new Border
        {
            Width = w, Height = size, CornerRadius = new CornerRadius(radius),
            Background = new ImageBrush(m.Art) { Stretch = Stretch.UniformToFill },
        };
    }

    private void CompactMusic(MediaState m)
    {
        _compact.Height = CompactH;
        _compact.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _compact.ColumnDefinitions.Add(new ColumnDefinition());
        _compact.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _compactClock = null; _compactQuotaRing = null;
        // 5.0：左 / 右槽按收起胶囊编排放（默认左封面、右频谱，和以前一样）
        var leftW = PlayingSide(CapsuleSlot.Left, m, 0, new Thickness(PillInset, 0, 0, 0));
        var rightW = PlayingSide(CapsuleSlot.Right, m, 2, new Thickness(0, 0, PillInset + 2, 0));
        var showTitle = CapsuleStore.Current.IsOn(CapsuleState.Playing, "title");
        var title = new TextBlock
        {
            FontFamily = Theme.Text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 10, 0),
            HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, // 文字在两侧之间居中，不贴着图标
        };
        var lyr = showTitle ? LiveLyrics : null;
        _compactLyric = null;
        if (lyr != null)
        {
            title.Foreground = Theme.Primary; title.FontWeight = FontWeights.SemiBold;
            title.Text = LyricAt(Lrc.IndexAt(lyr, LyricClock()), lyr).cur;
            title.ToolTip = $"{m.Title}  {m.Artist}";
            _compactLyric = title;
        }
        else if (showTitle)
        {
            title.Inlines.Add(new Run(m.Title) { Foreground = Theme.Primary, FontWeight = FontWeights.SemiBold });
            if (m.Artist.Length > 0) title.Inlines.Add(new Run("  " + m.Artist) { Foreground = Theme.Secondary, FontWeight = FontWeights.Medium });
        }
        if (showTitle) Align.Text(title);
        // 中间槽里除了歌名，也可以放别的项（时间 / 天气 / 额度环）：和歌名排成一排居中
        var centerExtra = 0.0;
        var center = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        foreach (var id in CapsuleStore.Current.Shown(CapsuleState.Playing, CapsuleSlot.Center))
        {
            if (id == "title") { if (showTitle) center.Children.Add(title); continue; }
            if (PlayingItem(id, m, out var w) is not { } el) continue;
            el.VerticalAlignment = VerticalAlignment.Center;
            el.Margin = new Thickness(center.Children.Count == 0 ? 10 : 2, 0, 8, 0);
            center.Children.Add(el);
            centerExtra += w + 10;
        }
        FrameworkElement mid = center.Children.Count == 1 && center.Children[0] == title ? title : center;
        if (mid == title) center.Children.Clear();
        Grid.SetColumn(mid, 1);
        _compact.Children.Add(mid);
        var textW = !showTitle ? 0 : MeasureText(m.Title, 13, FontWeights.SemiBold) + (m.Artist.Length > 0 ? MeasureText("  " + m.Artist, 13, FontWeights.Medium) : 0);
        // 默认编排（左封面 24、右频谱 14）的宽度和 4.3 完全一样；多放的项按实际宽度加上去
        var tileW = m.Art != null && m.Video ? 43 : 24;
        var sides = leftW + rightW - (tileW + 14);
        _compactW = lyr != null
            ? Math.Clamp(LyricCompactW + sides + centerExtra, 200, 520)
            : Math.Clamp(PillInset + leftW + (showTitle ? 10 + Math.Min(textW, 250) + 10 : 12) + centerExtra + rightW + PillInset + 2, showTitle ? 200 : 120, 400 + Math.Max(0, sides + centerExtra));
        _compact.Width = _compactW;
        Place(_compact, _compactW);
        if (_mode == Mode.Compact) _w.Target = _compactW;
    }

    // 三根跳动的频谱条：逐格动画、10 fps，和转圈指示器一样几乎不耗渲染
    private static FrameworkElement Bars(double h)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Height = h };
        double[][] seq = [[0.35, 0.9, 0.55, 1, 0.4, 0.75], [0.8, 0.4, 1, 0.5, 0.9, 0.3], [0.5, 1, 0.3, 0.7, 0.45, 0.95]];
        for (var i = 0; i < 3; i++)
        {
            var st = new ScaleTransform(1, seq[i][0]);
            var r = new Rectangle { Width = 3, Height = h, RadiusX = 1.5, RadiusY = 1.5, Fill = Theme.Red, Margin = new Thickness(i == 0 ? 0 : 2.5, 0, 0, 0), RenderTransform = st, RenderTransformOrigin = new Point(0.5, 1) };
            var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(1.2), RepeatBehavior = RepeatBehavior.Forever };
            for (var k = 0; k < 6; k++) a.KeyFrames.Add(new LinearDoubleKeyFrame(seq[i][k], KeyTime.FromTimeSpan(TimeSpan.FromSeconds(k * 0.2))));
            Timeline.SetDesiredFrameRate(a, 12);
            if (!PerfGuard.Degraded) st.BeginAnimation(ScaleTransform.ScaleYProperty, a);   // 性能护栏降级时频谱条静止
            sp.Children.Add(r);
        }
        return sp;
    }

    private FrameworkElement MusicWithLyrics(MediaState m)
    {
        var card = MusicCard(m);
        FrameworkElement content = card;
        if (CardLyrics() is { } ly)
        {
            var sp = new StackPanel();
            sp.Children.Add(card);
            sp.Children.Add(ly);
            content = sp;
        }
        // 封面取色的柔光垫在卡片（连同歌词）后面
        if (MusicGlow(m) is not { } glow) return content;
        var g = new Grid();
        g.Children.Add(glow);
        g.Children.Add(content);
        return g;
    }

    private FrameworkElement MusicCard(MediaState m)
    {
        var g = new Grid { Height = 74, Background = Brushes.Transparent, Margin = new Thickness(0, 0, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var art = ArtTile(m, 48, 11);
        art.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(MediaSoundTarget(art));

        var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 10, 0) };
        var t = Txt(14, FontWeights.SemiBold, Theme.Primary);
        t.Text = m.Title;
        t.ToolTip = m.Title;
        mid.Children.Add(t);
        var subRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        var sub = Txt(12.5, FontWeights.Normal, Theme.Secondary);
        sub.Text = m.Artist.Length > 0 ? $"{m.Artist} · {m.App}" : m.App;
        sub.MaxWidth = ExpandedW - 230;
        subRow.Children.Add(sub);
        if (m.Sessions > 1)
        {
            // 同时有多个来源在放：点这个小胶囊在它们之间切换
            var sw = new Border { CornerRadius = new CornerRadius(7), Background = Theme.Fill, Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(7, 0, 0, 0), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
            var swp = new StackPanel { Orientation = Orientation.Horizontal };
            swp.Children.Add(Glyph("\uE8AB", 9, Theme.Secondary));
            var swt = Txt(10.5, FontWeights.Medium, Theme.Secondary); swt.Text = $" {m.Sessions}"; swp.Children.Add(swt);
            sw.Child = swp;
            sw.ToolTip = "切换播放来源";
            sw.MouseEnter += (_, _) => sw.Background = HoverFill;
            sw.MouseLeave += (_, _) => sw.Background = Theme.Fill;
            sw.MouseLeftButtonDown += (_, e) => e.Handled = true;
            sw.MouseLeftButtonUp += (_, e) => { e.Handled = true; Media?.Cycle(); };
            subRow.Children.Add(sw);
        }
        mid.Children.Add(subRow);
        if (m.Duration > TimeSpan.FromSeconds(1))
        {
            var line = new Grid { Margin = new Thickness(0, 3, 0, 0) };
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var track = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Theme.Fill, VerticalAlignment = VerticalAlignment.Center };
            var fill = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = ProgressBrush(m), HorizontalAlignment = HorizontalAlignment.Left, Width = 3 };
            // 悬停 / 拖动时进度条末端出现一个小圆点，拖到哪一眼看得见
            var knob = new Ellipse { Width = 9, Height = 9, Fill = fill.Background, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Opacity = 0, IsHitTestVisible = false };
            fill.Tag = knob;
            var trackIn = new Grid { ClipToBounds = false };
            trackIn.Children.Add(fill);
            trackIn.Children.Add(knob);
            track.Child = trackIn;
            track.SizeChanged += (_, _) => UpdateMediaProgress();
            // 进度条本身只有 3 px，外面包一层 14 px 高的透明热区，悬停时变粗，点击或拖动跳转
            var hit = new Grid { Height = 14, Background = Brushes.Transparent };
            hit.Children.Add(track);
            if (m.CanSeek)
            {
                hit.Cursor = Cursors.Hand;
                hit.MouseEnter += (_, _) => { track.Height = 5; fill.Height = 5; track.CornerRadius = fill.CornerRadius = new CornerRadius(2.5); KnobFade(knob, true); };
                hit.MouseLeave += (_, _) => { if (!hit.IsMouseCaptured) { track.Height = 3; fill.Height = 3; track.CornerRadius = fill.CornerRadius = new CornerRadius(1.5); KnobFade(knob, false); } };
                double Frac(MouseEventArgs e) => track.ActualWidth > 0 ? Math.Clamp(e.GetPosition(track).X / track.ActualWidth, 0, 1) : 0;
                hit.MouseLeftButtonDown += (_, e) => { e.Handled = true; hit.CaptureMouse(); _seeking = Frac(e); UpdateMediaProgress(); };
                hit.MouseMove += (_, e) => { if (hit.IsMouseCaptured) { _seeking = Frac(e); UpdateMediaProgress(); } };
                hit.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    if (!hit.IsMouseCaptured) return;
                    hit.ReleaseMouseCapture();
                    if (!hit.IsMouseOver) { track.Height = 3; fill.Height = 3; track.CornerRadius = fill.CornerRadius = new CornerRadius(1.5); KnobFade(knob, false); }
                    var f = Frac(e);
                    _seeking = null;
                    Media?.Seek(f);
                    UpdateMediaProgress();
                };
            }
            line.Children.Add(hit);
            var time = Txt(10.5, FontWeights.Medium, Theme.Tertiary);
            time.Margin = new Thickness(8, 0, 0, 0);
            time.VerticalAlignment = VerticalAlignment.Center;
            Align.Text(time);
            Align.Numeric(time);
            Grid.SetColumn(time, 1);
            line.Children.Add(time);
            mid.Children.Add(line);
            _mediaFill = fill; _mediaTime = time;
        }
        Grid.SetColumn(mid, 1);
        g.Children.Add(mid);

        var ctl = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        ctl.Children.Add(MediaButton("\uE892", 15, () => Skip(-1)));
        ctl.Children.Add(MediaButton(m.Playing ? "\uE769" : "\uE768", 19, () => Media?.Toggle()));
        ctl.Children.Add(MediaButton("\uE893", 15, () => Skip(1)));
        Grid.SetColumn(ctl, 2);
        g.Children.Add(ctl);

        g.Cursor = Cursors.Hand;
        AddHover(g);
        g.MouseLeftButtonUp += (_, e) => { e.Handled = true; Launcher.OpenMedia(m); };
        TrackIn(m, art, mid);
        UpdateMediaProgress();
        return g;
    }

    private double? _seeking;

    /// <summary>行内的小按钮（复制验证码、去通知中心）：一块淡底的圆角字，点它不会触发整行。</summary>
    private static FrameworkElement Chip(string text, Action act, string? tip = null)
    {
        var tb = Txt(11, FontWeights.SemiBold, Theme.Primary);
        tb.Text = text;
        Align.Text(tb);
        var b = new Border
        {
            Child = tb, Background = Theme.Fill,
            Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0), ToolTip = tip,
        };
        Capsule.Apply(b, DesignMetrics.ControlHeight.XS, leadingIcon: false);   // 24 高真胶囊 R=12，Ptext=10
        Theme.ChipSurface(b);
        Motion.Hover(b, Theme.Fill, PressFill);
        b.MouseLeftButtonDown += (_, e) => e.Handled = true;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; act(); };
        return b;
    }

    /// <summary>复制验证码：标记成「不进剪贴板历史、不给剪贴板监视器」，岛自己的剪贴板记录也不收；复制后这条收掉。</summary>
    private void CopyOtp(LiveActivity a)
    {
        var code = new string(a.Title.Where(char.IsAsciiDigit).ToArray());
        if (code.Length < 4) return;
        try
        {
            var d = new DataObject();
            d.SetData(DataFormats.UnicodeText, code);
            d.SetData("ExcludeClipboardContentFromMonitorProcessing", new System.IO.MemoryStream(new byte[4]));
            d.SetData("CanIncludeInClipboardHistory", new System.IO.MemoryStream(BitConverter.GetBytes(0)));
            d.SetData("CanUploadToCloudClipboard", new System.IO.MemoryStream(BitConverter.GetBytes(0)));
            Clipboard.SetDataObject(d, true);
            App.Log("验证码: 已复制");
        }
        catch (Exception ex) { App.Log("验证码复制失败: " + ex.Message); return; }
        _store.Upsert(new IslandActivity(a.Id, "otp", "已复制验证码", "粘贴即可", ActivityKind.Done, 70, "\uE8C8", DurationSeconds: 4, ResetTtl: true));
    }

    private static FrameworkElement ActionCenterButton() =>
        Chip("通知中心", () => Launcher.OpenUri("ms-actioncenter:", "action-center"), "原通知还在：去通知中心点它，软件会直接跳到那个会话");

    private static FrameworkElement MediaButton(string glyph, double size, Action act)
    {
        var b = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        var tb = Glyph(glyph, size, Theme.Primary);
        tb.HorizontalAlignment = HorizontalAlignment.Center;
        // 纯图标圆钮没有相邻文字：把 size 反推成相邻文字字号，走同一套墨迹包围盒居中。
        Align.Icon(tb, size / DesignMetrics.IconScale.M);
        b.Child = tb;
        b.MouseEnter += (_, _) => b.Background = HoverFill;
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonDown += (_, e) => { b.Background = PressFill; e.Handled = true; };
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; b.Background = HoverFill; act(); };
        return b;
    }

    private void UpdateMediaProgress()
    {
        if (_mediaFill == null || Media?.Current is not { } m || m.Duration <= TimeSpan.Zero) return;
        var pos = _seeking is { } sk ? TimeSpan.FromSeconds(m.Duration.TotalSeconds * sk) : Media.LivePosition();
        if (_mediaFill.Parent is FrameworkElement track && track.ActualWidth > 0)
        {
            _mediaFill.Width = Math.Max(3, track.ActualWidth * Math.Clamp(pos.TotalSeconds / m.Duration.TotalSeconds, 0, 1));
            if (_mediaFill.Tag is FrameworkElement knob) knob.Margin = new Thickness(Math.Clamp(_mediaFill.Width - 4.5, -4.5, track.ActualWidth - 4.5), 0, 0, 0);
        }
        if (_mediaTime != null) _mediaTime.Text = $"{Fmt(pos)} / {Fmt(m.Duration)}";
    }

    private static void KnobFade(UIElement knob, bool on)
    {
        if (ReducedMotion) { knob.BeginAnimation(OpacityProperty, null); knob.Opacity = on ? 1 : 0; return; }
        knob.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(on ? 140 : 220)));
    }

    private static string Fmt(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    // ───────────────────────────── 天气详情 ─────────────────────────────

    private FrameworkElement WeatherStrip()
    {
        var x = _wx!;
        var w = x.Now;
        var sp = new StackPanel { Margin = new Thickness(0, 4, 0, 10) };

        var facts = Txt(12, FontWeights.Medium, Theme.Secondary);
        facts.Text = $"湿度 {w.Humidity:0}%   {x.WindDir} {w.WindSpeed:0} km/h   降水概率 {x.RainChance}%   紫外线 {x.Uv:0}   日出 {x.Sunrise}  日落 {x.Sunset}";
        facts.Margin = new Thickness(2, 0, 0, 10);
        sp.Children.Add(facts);

        var cells = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
        foreach (var h in x.Hours.Take(5))
            cells.Children.Add(WeatherCell(h.At.Date == DateTime.Today ? h.At.ToString("H时") : "明" + h.At.ToString("H时"), h.Code, $"{h.Temp:0}°", h.Rain >= 30 ? $"{h.Rain}%" : null, Theme.IsNight(h.At)));
        if (x.TomorrowHigh != 0 || x.TomorrowLow != 0)
            cells.Children.Add(WeatherCell("明天", x.TomorrowCode, $"{x.TomorrowLow:0}°/{x.TomorrowHigh:0}°", x.TomorrowRain >= 30 ? $"{x.TomorrowRain}%" : null));
        sp.Children.Add(cells);
        return sp;
    }

    private static FrameworkElement WeatherCell(string label, int code, string temp, string? rain, bool night = false)
    {
        var c = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var l = Txt(11, FontWeights.Medium, Theme.Tertiary);
        l.Text = label;
        l.HorizontalAlignment = HorizontalAlignment.Center;
        c.Children.Add(l);
        var g = WxGlyph(Theme.WeatherGlyph(code, night), 16, Theme.Primary);
        g.HorizontalAlignment = HorizontalAlignment.Center;
        g.Margin = new Thickness(0, 5, 0, 4);
        c.Children.Add(g);
        var t = Txt(12.5, FontWeights.SemiBold, Theme.Primary);
        t.Text = temp;
        t.HorizontalAlignment = HorizontalAlignment.Center;
        c.Children.Add(t);
        var r = Txt(10.5, FontWeights.Medium, Theme.Blue);
        r.Text = rain ?? " ";
        r.HorizontalAlignment = HorizontalAlignment.Center;
        c.Children.Add(r);
        return c;
    }

    // ───────────────────────────── 小部件 ─────────────────────────────

    private static FrameworkElement StatusView(LiveActivity a, bool compact)
    {
        switch (a.Kind)
        {
            case ActivityKind.Running when a.Progress is { } p:
                return Ring(p, compact ? 16 : 18);
            case ActivityKind.Running:
                return Spinner(compact ? 15 : 17);
            case ActivityKind.Done:
                return Glyph("\uE73E", compact ? 13 : 14, Theme.Green);
            case ActivityKind.WaitingApproval:
                return Chip("待确认", Theme.Orange);
            case ActivityKind.Error:
                return Chip("出错", Theme.Red);
            case ActivityKind.Warning:
                return Glyph("\uE7BA", compact ? 13 : 14, Theme.Orange);
            default:
                return compact ? new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5), Background = Theme.Blue }
                               : new Border { Width = 0 };
        }
    }

    private static FrameworkElement Chip(string text, Brush color)
    {
        var tb = new TextBlock { Text = text, FontFamily = Theme.Text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = color };
        Align.Text(tb);
        var c = ((SolidColorBrush)color).Color;
        var chip = new Border
        {
            Child = tb,
            Background = Theme.Freeze(new SolidColorBrush(Color.FromArgb(0x2E, c.R, c.G, c.B))),
        };
        Capsule.Apply(chip, DesignMetrics.ControlHeight.XS, leadingIcon: false);   // 24 高真胶囊 R=12
        Theme.ChipSurface(chip);
        return chip;
    }

    // 苹果式 8 辐条活动指示器：本来就是逐格跳动的，10 fps 就够，渲染开销只有连续旋转的几分之一
    private static readonly DoubleAnimationUsingKeyFrames SpinAnim = MakeSpin();
    private static DoubleAnimationUsingKeyFrames MakeSpin()
    {
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(0.8), RepeatBehavior = RepeatBehavior.Forever };
        for (var i = 0; i < 8; i++) a.KeyFrames.Add(new DiscreteDoubleKeyFrame(i * 45, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(i * 0.1))));
        Timeline.SetDesiredFrameRate(a, 10);
        a.Freeze();
        return a;
    }

    private static FrameworkElement Spinner(double size)
    {
        var c = new Canvas { Width = size, Height = size };
        var sw = Math.Max(1.6, size * 0.12);
        var sh = size * 0.28;
        for (var i = 0; i < 8; i++)
        {
            var spoke = new Rectangle
            {
                Width = sw, Height = sh, RadiusX = sw / 2, RadiusY = sw / 2,
                Fill = Theme.Primary, Opacity = 0.18 + 0.82 * (i / 7.0),
                RenderTransform = new RotateTransform(i * 45, sw / 2, size / 2),
            };
            Canvas.SetLeft(spoke, (size - sw) / 2);
            c.Children.Add(spoke);
        }
        var rot = new RotateTransform(0, size / 2, size / 2);
        c.RenderTransform = rot;
        rot.BeginAnimation(RotateTransform.AngleProperty, SpinAnim);
        return c;
    }

    private static FrameworkElement Ring(double p, double size)
    {
        var g = new Grid { Width = size, Height = size };
        g.Children.Add(new Ellipse { Stroke = Theme.Fill, StrokeThickness = 2.2 });
        g.Children.Add(ArcPath(size, Math.Clamp(p, 0.02, 0.999), Theme.Blue, 2.2));
        return g;
    }

    private static Path ArcPath(double size, double fraction, Brush stroke, double thick)
    {
        var r = (size - thick) / 2;
        var c = size / 2;
        var angle = fraction * 2 * Math.PI;
        var start = new Point(c, c - r);
        var end = new Point(c + r * Math.Sin(angle), c - r * Math.Cos(angle));
        var fig = new PathFigure { StartPoint = start, IsClosed = false };
        fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, fraction > 0.5, SweepDirection.Clockwise, true));
        var geo = new PathGeometry([fig]);
        geo.Freeze();
        return new Path { Data = geo, Stroke = stroke, StrokeThickness = thick, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    }

    private static FrameworkElement Tile(string source, double size, double radius, bool centerInLineBox = false)
    {
        // 有真实软件图标就用它（和桌面上的一样），否则用自绘的字形方块
        if (AppIcons.Get(source) is { } icon)
        {
            var img = new System.Windows.Controls.Image { Source = icon, Width = size, Height = size, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }
        var (color, glyph, text) = Theme.Mark(source);
        var top = Color.FromRgb((byte)Math.Min(255, color.R + 22), (byte)Math.Min(255, color.G + 22), (byte)Math.Min(255, color.B + 22));
        var b = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(radius),
            Background = Theme.Freeze(new LinearGradientBrush(top, color, 90)),
        };
        var tb = text != null
            ? new TextBlock { Text = text, FontFamily = new FontFamily("Segoe UI Symbol"), FontSize = size * 0.62, Foreground = Brushes.White, FontWeight = FontWeights.Bold }
            : new TextBlock { Text = glyph, FontFamily = Theme.Icons, FontSize = size * 0.5, Foreground = Brushes.White };
        tb.HorizontalAlignment = HorizontalAlignment.Center;
        tb.VerticalAlignment = VerticalAlignment.Center;
        // 方块里的字形按墨迹包围盒居中（没有相邻文字，用自身字号反推 textSize，避免被 M 比例放大）。
        Align.Icon(tb, (text != null ? size * 0.62 : size * 0.5) / DesignMetrics.IconScale.M, Align.IsCjk(text), centerInLineBox: centerInLineBox);
        b.Child = tb;
        return b;
    }

    private static TextBlock Txt(double size, FontWeight weight, Brush fg) => new()
    {
        FontFamily = Theme.Text, FontSize = size, FontWeight = weight, Foreground = fg,
        TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
    };

    private static TextBlock WxGlyph(string g, double size, Brush fg) => new()
    {
        Text = g, FontFamily = Theme.Symbols, FontSize = size, Foreground = fg, VerticalAlignment = VerticalAlignment.Center,
    };

    private static TextBlock Glyph(string g, double size, Brush fg) => new()
    {
        Text = g, FontFamily = Theme.Icons, FontSize = size, Foreground = fg, VerticalAlignment = VerticalAlignment.Center,
    };

    private double MeasureText(string s, double size, FontWeight w)
    {
        var ft = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(Theme.Text, FontStyles.Normal, w, FontStretches.Normal), size, Brushes.White,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        return ft.WidthIncludingTrailingWhitespace;
    }
}
