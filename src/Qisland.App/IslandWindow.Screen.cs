using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Qisland.Core;

namespace Qisland.App;

/// <summary>
/// 屏幕与显隐决策：
/// · 多显示器：支持「跟随前台窗口」或「固定显示器」（拔出时回退主屏），按目标屏 DPI 居中。
/// · 自动隐藏：通过 AutoHideDecisionEngine 统一决策，支持兼容 / 智能避让 / 严格隐藏及独立场景开关。
/// · 优先级（高到低）：手动隐藏 > 程序隐藏名单（冲突隐藏优先）> 明确临时呼出 > 全屏也显示名单 > 场景隐藏。
/// · 事件驱动：前台切换 / 窗口位置变化 / 最小化 / 拖拽结束 WinEventHook + 60ms 短防抖 + 1s 低频兜底，无每帧枚举。
/// · Ctrl+Alt+Q：隐藏时临时呼出（离开场景/切换窗口/再按一次结束）；平时一键手动隐藏/显示。
/// </summary>
public sealed partial class IslandWindow
{
    private IntPtr _monitor;
    private Native.RECT _monRect;
    private bool _winAtTop;
    private bool _manualHide;
    private IntPtr _override;           // 用热键叫回来的那个窗口
    private IntPtr _lastFg;
    private readonly Dictionary<(uint pid, IntPtr window), string> _procNames = new();
    private HashSet<string> _showList = new(StringComparer.OrdinalIgnoreCase), _hideList = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _listsStamp = DateTime.MinValue;
    private long _listsCheckedAt = long.MinValue;
    private IntPtr _powerNotify;
    private const int HotkeyId = 0x5149;

    public static string FullscreenListPath => Path.Combine(App.DataDir, "fullscreen.txt");

    // 统一自动隐藏设置（持久化在 auto-hide.json）
    private static AutoHideSettings? _autoHide;
    public static AutoHideSettings AutoHide
    {
        get => _autoHide ??= AutoHideSettings.Load(App.DataDir);
        set => TrySetAutoHide(value, out _);
    }

    /// <summary>原子保存自动隐藏设置；保存失败时回滚内存值并返回 false。</summary>
    public static bool TrySetAutoHide(AutoHideSettings value, out string? error)
    {
        var previous = _autoHide ?? AutoHideSettings.Load(App.DataDir);
        if (!value.Save(App.DataDir))
        {
            _autoHide = previous;
            error = "保存自动隐藏设置失败（可能被占用或无写入权限），已回滚";
            App.Log(error);
            return false;
        }
        _autoHide = value;
        error = null;
        AutoHideChanged?.Invoke(value);
        return true;
    }
    public static event Action<AutoHideSettings>? AutoHideChanged;

    private readonly OcclusionDwellTracker _occlusionDwell = new(AutoHideGeometry.SmallWindowDwellMs);
    private readonly DispatcherTimer _visDebounceTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
    private readonly List<IntPtr> _winEventHooks = new();
    private WinEventProc? _winEventProc;
    private bool _winEventsHooked;
    private bool _visHookedToSettings;
    private HideReason _lastHideReason;

    /// <summary>隔离测试注入：替代真实窗口/显示器/通知状态枚举。</summary>
    internal Func<(MonitorSample IslandMon, Box CollapsedRect, WindowSample? Foreground, IReadOnlyList<WindowSample> Candidates, bool SplitCovers, int NotifyState, IReadOnlyDictionary<long, MonitorSample>? AllMonitors)>? SceneSamplerForTest { get; init; }
    internal Func<long>? NowMsForTest { get; init; }

    private long NowMs => NowMsForTest?.Invoke() ?? Environment.TickCount64;

    private const int DpiDebounceMs = 120;
    private readonly DispatcherTimer _dpiTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(DpiDebounceMs) };
    private bool _dpiPending, _dpiDebounce, _dpiHandling;
    private bool _movingTo, _dpiReanchored;
    private double _dpiScaleX;   // 上次已处理的窗口 DPI，用于识别空转事件
    internal Func<(IntPtr monitor, double scale)>? ReadDpiForTest { get; init; }
    internal Action<IntPtr>? MoveForDpiTest { get; init; }

    /// <summary>DpiChanged 入口：只置 pending 并保证有一个防抖拍在排队，绝不 BeginInvoke 堆积。</summary>
    private void OnDpiChanged()
    {
        _dpiPending = true;
        if (_dpiDebounce || _dpiHandling) return;   // 处理期间再来：留在 pending，由收尾拍补一次
        _dpiDebounce = true;
        _dpiTimer.Start();
    }

    private void DpiDebounceTick()
    {
        _dpiTimer.Stop();
        _dpiDebounce = false;
        if (_dpiHandling) return;                   // 处理中产生的新事件：留 pending，这里再排一拍
        if (!_dpiPending) return;
        _dpiPending = false;
        _dpiHandling = true;
        try { HandleDpiChange(); }
        finally
        {
            _dpiHandling = false;
            if (_dpiPending) OnDpiChanged();        // 处理期间又来了事件：补一拍，收敛为止
        }
    }

    private (IntPtr monitor, double scale) ReadDpiState() => ReadDpiForTest?.Invoke()
        ?? (MonitorFromWindow(_hwnd, 2 /*MONITOR_DEFAULTTONEAREST*/), VisualTreeHelper.GetDpi(this).DpiScaleX);

    private void HandleDpiChange()
    {
        var (actual, scale) = ReadDpiState();
        if (actual == _monitor) _dpiReanchored = false;
        else if (!_movingTo && !_dpiReanchored && _monitor != IntPtr.Zero)
        {
            // WPF 按新 DPI 改尺寸时可能跨屏。保留锚点；回到锚点前只纠偏一次，避免回调来回挪窗口。
            _dpiReanchored = true;
            if (MoveForDpiTest is { } move) move(_monitor); else MoveTo(_monitor);
            (_, scale) = ReadDpiState();
        }
        if (Math.Abs(scale - _dpiScaleX) < 0.001) return;
        _dpiScaleX = scale;
        RebuildCompact();
        if (_mode == Mode.Expanded) RebuildExpanded(source: "dpi"); else _expDirty = true;
        ApplyFrame();
    }

    private void SetupScreen()
    {
        if (SnapshotMode) return;
        if (!RegisterHotKey(_hwnd, HotkeyId, 0x0002 | 0x0001 | 0x4000 /*Ctrl+Alt, NOREPEAT*/, 0x51 /*Q*/))
            App.Log("热键 Ctrl+Alt+Q 被占用");
        ApplyAiHotkeys();
        _dpiScaleX = VisualTreeHelper.GetDpi(this).DpiScaleX;
        DpiChanged += (_, _) => OnDpiChanged();
        if (!File.Exists(FullscreenListPath))
        {
            try
            {
                File.WriteAllText(FullscreenListPath,
                    "# 全屏时灵动岛默认自动隐藏。这里可以按程序名单独设置（进程名，不带 .exe，# 开头是注释）\n" +
                    "# show 名单：全屏也照常显示，例如看视频时仍想看到音量条和通知\n" +
                    "# show PotPlayerMini64\n" +
                    "# hide 名单：只要它在前台就隐藏，哪怕不是全屏，例如游戏启动器\n" +
                    "# hide VALORANT-Win64-Shipping\n");
            }
            catch { }
        }
        _visDebounceTimer.Tick += (_, _) =>
        {
            _visDebounceTimer.Stop();
            if (!_windowClosed) UpdateVisibility();
        };
        if (!_visHookedToSettings)
        {
            _visHookedToSettings = true;
            AutoHideChanged += OnAutoHideSettingsChanged;
        }
        HookWinEvents();
    }

    private void OnAutoHideSettingsChanged(AutoHideSettings _)
    {
        if (_windowClosed) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_windowClosed) return;
            _occlusionDwell.Reset();
            PlaceOnScreen();
            UpdateVisibility();
        });
    }

    private void CleanupScreenHooks()
    {
        _visDebounceTimer.Stop();
        if (_visHookedToSettings)
        {
            _visHookedToSettings = false;
            AutoHideChanged -= OnAutoHideSettingsChanged;
        }
        UnhookWinEvents();
        BrightnessWatcher.Unregister(_powerNotify);
        _powerNotify = IntPtr.Zero;
    }

    private void HookWinEvents()
    {
        if (_winEventsHooked || SnapshotMode) return;
        _winEventsHooked = true;
        _winEventProc = OnWinEvent;
        const uint flags = 0x0000 /*WINEVENT_OUTOFCONTEXT*/ | 0x0002 /*WINEVENT_SKIPOWNPROCESS*/;
        (uint min, uint max)[] ranges =
        [
            (0x0003 /*EVENT_SYSTEM_FOREGROUND*/, 0x0003),
            (0x000B /*EVENT_SYSTEM_MOVESIZEEND*/, 0x000B),
            (0x0016 /*EVENT_SYSTEM_MINIMIZESTART*/, 0x0017 /*EVENT_SYSTEM_MINIMIZEEND*/),
            (0x800B /*EVENT_OBJECT_LOCATIONCHANGE*/, 0x800B),
        ];
        foreach (var (min, max) in ranges)
        {
            var hook = SetWinEventHook(min, max, IntPtr.Zero, _winEventProc, 0, 0, flags);
            if (hook != IntPtr.Zero) _winEventHooks.Add(hook);
        }
    }

    private void UnhookWinEvents()
    {
        foreach (var hook in _winEventHooks)
        {
            try { UnhookWinEvent(hook); } catch { }
        }
        _winEventHooks.Clear();
        _winEventsHooked = false;
        _winEventProc = null;
    }

    private void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (_windowClosed || SnapshotMode) return;
        // LOCATIONCHANGE 仅关心顶层窗口自身，忽略子控件/光标移动避免 CPU 开销。
        if (evt == 0x800B && (idObject != 0 /*OBJID_WINDOW*/ || idChild != 0 || hwnd == IntPtr.Zero)) return;
        // 已有 60ms 拍子在排队时直接合并，连 P/Invoke 都不做。
        if (_visDebounceTimer.IsEnabled && _visDebounceTimer.Interval <= TimeSpan.FromMilliseconds(60)) return;
        if (evt == 0x800B && !IsWindowVisible(hwnd)) return;
        ScheduleVisibilityCheck(60);
    }

    private void ScheduleVisibilityCheck(int delayMs)
    {
        if (_windowClosed || SnapshotMode) return;
        var span = TimeSpan.FromMilliseconds(Math.Clamp(delayMs, 16, 1000));
        if (_visDebounceTimer.IsEnabled && _visDebounceTimer.Interval <= span) return;
        _visDebounceTimer.Stop();
        _visDebounceTimer.Interval = span;
        _visDebounceTimer.Start();
    }

    private void LoadLists()
    {
        // 名单文件改动只需一秒内生效；高频位置事件触发时每 500ms 查一次时间戳，避免每次检查都碰文件系统（隔离测试不节流）。
        var nowTick = Environment.TickCount64;
        if (SceneSamplerForTest == null && _listsCheckedAt != long.MinValue && nowTick - _listsCheckedAt < 500) return;
        _listsCheckedAt = nowTick;
        try
        {
            var t = File.GetLastWriteTime(FullscreenListPath);
            if (t == _listsStamp) return;
            _listsStamp = t;
            var show = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var hide = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in File.ReadAllLines(FullscreenListPath))
            {
                var l = raw.Trim();
                if (l.Length == 0 || l.StartsWith('#')) continue;
                var parts = l.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length < 2) continue;
                var name = parts[1].EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1];
                if (parts[0] is "show" or "显示") show.Add(name);
                else if (parts[0] is "hide" or "隐藏") hide.Add(name);
            }
            _showList = show; _hideList = hide;
        }
        catch { }
    }

    private bool CanWakeFromHidden(WakeSource source)
    {
        // 程序隐藏名单优先级高于场景唤醒（通知/音量/顶边/提示）；隐藏名单期间只允许显式热键走自己的通道。
        if (_lastHideReason == HideReason.HideList && source != WakeSource.Hotkey) return false;
        return AutoHideDecisionEngine.CanWake(AutoHide, _hidden, _manualHide, source);
    }

    private void OnHotkey()
    {
        var fg = GetForegroundWindow();
        if (_hidden && !_manualHide)
        {
            _override = fg;
            App.Log("热键：隐藏场景中临时显示");
        }
        else if (_override != IntPtr.Zero && _override == fg && !_manualHide)
        {
            // 临时呼出期间再次按热键：结束临时呼出（恢复隐藏判定）。
            _override = IntPtr.Zero;
            App.Log("热键：结束临时显示");
        }
        else
        {
            _manualHide = !_manualHide;
            _override = IntPtr.Zero;
            App.Log(_manualHide ? "热键：手动隐藏" : "热键：取消手动隐藏");
        }
        UpdateVisibility();
    }

    /// <summary>每秒一次兜底（另由 WinEventHook 短防抖触发）：决定显示 / 隐藏，并按设置跟随或固定显示器。</summary>
    public bool SnapshotMode { get; init; }

    private void UpdateVisibility()
    {
        if (SnapshotMode && SceneSamplerForTest == null) return;
        var settings = AutoHide;
        var fg = SceneSamplerForTest == null ? GetForegroundWindow() : new IntPtr(SceneSamplerForTest().Foreground?.Handle ?? 0);
        if (SceneSamplerForTest == null)
        {
            var fgChanged = fg != _lastFg;
            if (fgChanged)
            {
                _lastFg = fg;
                if (fg != _override) _override = IntPtr.Zero;
            }
            // 前台窗口不变但被拖到另一块屏（跨屏拖动）时也要按实际落屏重算；Follow 内部对单屏/固定屏快速返回。
            if (fgChanged || fg != IntPtr.Zero) Follow(fg);
        }
        LoadLists();
        var proc = SceneSamplerForTest == null ? ProcName(fg) : "";
        var inHideList = proc.Length > 0 && Features.On(Features.HideList) && _hideList.Contains(proc)
                         && (!Features.On(Features.HideOnlyCovering) || CoversIsland(fg));
        var inShowList = proc.Length > 0 && _showList.Contains(proc);

        SceneEvidence evidence;
        bool dwellMet = false;
        if (settings.Enabled)
        {
            evidence = CollectSceneEvidence(settings, fg);
            int remainingDwell = 0;
            dwellMet = _occlusionDwell.Update(
                settings.HideOnSmallWindowOcclusion && evidence.SmallWindowOccludesCapsule,
                evidence.OccludingWindowHandle,
                NowMs, out remainingDwell);
            if (remainingDwell > 0 && SceneSamplerForTest == null)
                ScheduleVisibilityCheck(remainingDwell + 15);
        }
        else
        {
            // 场景自动隐藏关闭：不枚举窗口、不做遮挡 dwell；手动隐藏与程序名单照常生效。
            _occlusionDwell.Reset();
            evidence = default;
        }

        var decision = AutoHideDecisionEngine.Decide(
            settings, _manualHide, inHideList, inShowList,
            fg.ToInt64(), _override.ToInt64(), evidence, dwellMet);

        if (decision.ClearOverride) _override = IntPtr.Zero;

        bool hide = decision.ShouldHide;
        bool sceneHide = decision.Reason == HideReason.Scene;
        var now = DateTime.Now;
        if (_noticeWakeUntil != DateTime.MinValue)
        {
            // 通知唤醒只在“当前仍处于隐藏场景 + 当前设置允许通知唤醒 + 非严格 + 非手动隐藏”时有效；
            // 场景结束、切到严格模式/关闭通知唤醒或手动隐藏都必须立即结束过期唤醒，避免下次进入全屏被旧时间窗放行。
            var wakeAllowed = sceneHide && !_manualHide
                              && AutoHideDecisionEngine.CanWake(settings, isHidden: true, manualHide: false, WakeSource.Notification);
            if (now >= _noticeWakeUntil || !wakeAllowed) _noticeWakeUntil = DateTime.MinValue;
            else if (hide) hide = false;
        }
        // 严格模式切入隐藏时：绝不允许旧的音量/亮度/锁键浮窗或提词器阻止隐藏。
        bool strictEntering = hide && settings.Mode == AutoHideMode.Strict;
        if (_toolKind == ToolKind.Cue && !inHideList && !_manualHide && !strictEntering) hide = false;
        // 用户手动打开的意见反馈/评价卡片正在填写：场景自动隐藏（全屏、普通窗口遮挡）不要中途把它收走；
        // 手动隐藏与程序隐藏名单仍优先。
        if (_toolKind == ToolKind.Feedback && !_manualHide && !inHideList) hide = false;
        if (OsdActive && sceneHide && !strictEntering
            && AutoHideDecisionEngine.CanWake(settings, isHidden: true, manualHide: _manualHide,
                _osd == OsdKind.Brightness ? WakeSource.BrightnessOsd : _osd == OsdKind.Lock ? WakeSource.LockOsd : WakeSource.VolumeOsd))
            hide = false;
        if (strictEntering && OsdActive)
        {
            _osdTimer?.Stop();
            _osd = OsdKind.None;
            _osdFill = null;
            RebuildCompact();
            if (_mode == Mode.Compact) SetMode(DesiredRestMode());
        }
#if DEBUG
        if (Perf.ForceShow && !_manualHide) hide = false;   // 调试版量内存：前台全屏也不藏，量的是岛露出来时的真实占用
#endif
        if (DateTime.Now < _benchShowUntil && !_manualHide) hide = false;   // 本机测速期间：全屏程序在前台也让岛露出来
        var edgeAllowed = _edgeShow && (_mode == Mode.Expanded || _animating) && sceneHide && !_manualHide
                          && AutoHideDecisionEngine.CanWake(settings, isHidden: true, manualHide: false, WakeSource.EdgeHover);
        if (edgeAllowed) hide = false;
        else _edgeShow = false;

        _lastHideReason = decision.Reason;
        if (hide != _hidden)
        {
            _hidden = hide;
            if (SceneSamplerForTest == null)
            {
                var why = decision.Reason switch
                {
                    HideReason.Manual => "手动",
                    HideReason.HideList => "hide 名单",
                    HideReason.Scene => settings.Mode.ToString(),
                    _ => "显示",
                };
                App.Log((hide ? $"岛隐藏：前台 {(proc.Length > 0 ? proc : "?")}" : $"岛显示：前台 {(proc.Length > 0 ? proc : "?")}")
                    + $"（{why}） · {Native.Describe(fg)}");
            }
            _show.Target = hide ? 0 : 1;
            if (hide && _mode == Mode.Expanded && (!_pinned || _toolSheet != null)) SetMode(DesiredRestMode());
            Kick();
        }
    }

    private SceneEvidence CollectSceneEvidence(AutoHideSettings settings, IntPtr fg)
    {
        if (SceneSamplerForTest != null)
        {
            var s = SceneSamplerForTest();
            return AutoHideGeometry.EvaluateWindows(s.IslandMon, s.CollapsedRect, s.Foreground, s.Candidates, s.SplitCovers, s.NotifyState, s.AllMonitors);
        }

        int notifyState = SHQueryUserNotificationState(out var st) == 0 ? st : 0;
        var monitor = MonitorFromWindow(_hwnd, 2);
        var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (monitor == IntPtr.Zero || !Native.GetMonitorInfo(monitor, ref info))
            return new SceneEvidence(false, false, false, false, false, notifyState is 3 or 4, notifyState, false);

        var monSample = new MonitorSample(
            monitor.ToInt64(),
            "",
            new Box(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom),
            new Box(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom));

        var collapsedRect = GetCollapsedAnchorRectPx(monSample);
        var monitors = EnumMonitorSamples();
        var allMonDict = monitors.ToDictionary(m => m.Handle);

        WindowSample? fgSample = fg != IntPtr.Zero && fg != _hwnd ? ReadWindowSample(fg) : null;
        bool splitCovers = settings.HideOnSplit && fg != IntPtr.Zero && fg != _hwnd && _split.Covers(fg, monitor);

        var candidates = new List<WindowSample>();
        bool needEnum = settings.HideOnMaximized || settings.HideOnNearFullscreen || settings.HideOnSmallWindowOcclusion
                        || settings.Scope == AutoHideScope.AnyScreen
                        || notifyState is 3 or 4;
        if (needEnum)
        {
            var selfPid = (uint)Environment.ProcessId;
            EnumWindows((h, _) =>
            {
                if (h == _hwnd || h == fg) return true;
                var ws = ReadWindowSample(h, selfPid);
                if (ws is { } valid && !AutoHideGeometry.IsExcluded(valid))
                {
                    if (settings.Scope == AutoHideScope.AnyScreen || valid.MonitorHandle == monSample.Handle)
                        candidates.Add(valid);
                }
                return candidates.Count < 64;
            }, IntPtr.Zero);
        }

        return AutoHideGeometry.EvaluateWindows(monSample, collapsedRect, fgSample, candidates, splitCovers, notifyState, allMonDict);
    }

    private WindowSample? ReadWindowSample(IntPtr h, uint selfPid = 0)
    {
        if (h == IntPtr.Zero) return null;
        if (selfPid == 0) selfPid = (uint)Environment.ProcessId;
        GetWindowThreadProcessId(h, out var pid);
        bool isSelf = h == _hwnd || pid == selfPid;
        bool visible = IsWindowVisible(h);
        bool iconic = IsIconic(h);
        bool cloaked = DwmGetWindowAttribute(h, 14 /*DWMWA_CLOAKED*/, out int c, 4) == 0 && c != 0;
        var clsSb = new StringBuilder(64);
        GetClassName(h, clsSb, clsSb.Capacity);
        if (!Native.GetWindowRect(h, out var r)) return null;
        Box? vis = DwmGetWindowAttribute(h, 9 /*DWMWA_EXTENDED_FRAME_BOUNDS*/, out Native.RECT d, Marshal.SizeOf<Native.RECT>()) == 0
            ? new Box(d.Left, d.Top, d.Right, d.Bottom)
            : null;
        bool zoomed = Native.IsZoomed(h);
        bool captioned = ((long)Native.GetWindowLongPtr(h, -16) & 0x00C00000) == 0x00C00000;
        var mon = MonitorFromWindow(h, 2);
        return new WindowSample(
            h.ToInt64(), pid,
            new Box(r.Left, r.Top, r.Right, r.Bottom),
            vis, clsSb.ToString(), visible, iconic, cloaked, zoomed, captioned, isSelf, mon.ToInt64());
    }

    private Box GetCollapsedAnchorRectPx(MonitorSample mon)
    {
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double capW = Minimal && ActiveDock == DockSide.Top ? 44 : ActiveDock == DockSide.Top ? IdleBaseW : 40;
        double capH = Minimal && ActiveDock == DockSide.Top ? 5 : ActiveDock == DockSide.Top ? IdleH : 96;
        return AutoHideGeometry.CollapsedCapsuleRectPx(
            mon, dpi, ActiveDock != DockSide.Top, ActiveDock == DockSide.Right, capW, capH, TopGap);
    }

    internal static List<MonitorSample> EnumMonitorSamples()
    {
        var list = new List<MonitorSample>();
        try
        {
            foreach (var s in System.Windows.Forms.Screen.AllScreens)
            {
                var pt = new POINT { X = s.Bounds.Left + s.Bounds.Width / 2, Y = s.Bounds.Top + s.Bounds.Height / 2 };
                var hMon = MonitorFromPoint(pt, 2);
                list.Add(new MonitorSample(
                    hMon.ToInt64(),
                    s.DeviceName,
                    new Box(s.Bounds.Left, s.Bounds.Top, s.Bounds.Right, s.Bounds.Bottom),
                    new Box(s.WorkingArea.Left, s.WorkingArea.Top, s.WorkingArea.Right, s.WorkingArea.Bottom),
                    s.Primary));
            }
        }
        catch { }
        return list;
    }

    private DateTime _benchShowUntil = DateTime.MinValue;

    /// <summary>
    /// 前台窗口有没有盖到岛（「只在挡住岛时才藏」用）：按窗口实际可见边框与收起态固定胶囊区域比（物理像素）。
    /// 最小化不算；读不到边框时按「盖住」算，退回原来的规则。
    /// </summary>
    private bool CoversIsland(IntPtr fg)
    {
        if (fg == IntPtr.Zero || IsIconic(fg)) return false;
        if (DwmGetWindowAttribute(fg, 9 /*DWMWA_EXTENDED_FRAME_BOUNDS*/, out Native.RECT r, Marshal.SizeOf<Native.RECT>()) != 0 && !Native.GetWindowRect(fg, out r)) return true;
        var monitor = MonitorFromWindow(_hwnd, 2);
        var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (monitor == IntPtr.Zero || !Native.GetMonitorInfo(monitor, ref info)) return true;
        var monSample = new MonitorSample(monitor.ToInt64(), "",
            new Box(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom),
            new Box(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom));
        var cap = GetCollapsedAnchorRectPx(monSample);
        return AutoHideGeometry.IntersectionArea(new Box(r.Left, r.Top, r.Right, r.Bottom), cap) > 0;
    }

    private readonly WorkAreaSplit _split = new();

    private void Follow(IntPtr fg)
    {
        if (AutoHide.Placement == DisplayPlacementMode.FixedMonitor) return;
        if (fg == IntPtr.Zero || fg == _hwnd || GetSystemMetrics(80 /*SM_CMONITORS*/) < 2) return;
        var cls = new StringBuilder(64);
        GetClassName(fg, cls, cls.Capacity);
        if (cls.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW" or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland") return;
        var mon = MonitorFromWindow(fg, 2);
        if (mon == _monitor || mon == IntPtr.Zero) return;
        if (_mode == Mode.Expanded || _animating || _hoverSince != DateTime.MaxValue) { _lastFg = IntPtr.Zero; return; }   // 下一秒再试
        MoveTo(mon);
    }

    private void PlaceOnScreen()
    {
        if (SnapshotMode) return;
        var settings = AutoHide;
        if (settings.Placement == DisplayPlacementMode.FixedMonitor)
        {
            var monitors = EnumMonitorSamples();
            var picked = AutoHideGeometry.ResolveMonitor(monitors, settings.Placement, settings.FixedMonitorName, _monitor.ToInt64());
            if (picked is { } p && p.Handle != 0)
            {
                MoveTo(new IntPtr(p.Handle));
                return;
            }
        }
        var mon = _monitor;
        // 显示器拔掉 / 重新排列后旧的句柄会失效：失效就回主屏
        var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (mon == IntPtr.Zero || GetSystemMetrics(80) < 2 || !Native.GetMonitorInfo(mon, ref info)) mon = MonitorFromPoint(new POINT(), 1 /*PRIMARY*/);
        MoveTo(mon);
    }

    // ───────────── 置顶守护 ─────────────
    private int _topLost;
    private void GuardTopmost()
    {
        if (_hwnd == IntPtr.Zero || SnapshotMode) return;
        _sys?.Below();
        if (((long)Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE) & 0x8 /*WS_EX_TOPMOST*/) != 0) return;
        _topLost++;
        if (_topLost <= 3 || _topLost % 50 == 0) App.Log($"置顶被别的程序摘掉了，补回（第 {_topLost} 次）");
        RaiseTop();
    }

    private void RaiseTop()
    {
        if (_hwnd == IntPtr.Zero || SnapshotMode) return;
        SetWindowPos(_hwnd, new IntPtr(-1) /*HWND_TOPMOST*/, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0200 /*NOSIZE|NOMOVE|NOACTIVATE|NOOWNERZORDER*/);
        _sys?.Below();
    }

    /// <summary>睡眠唤醒、解锁、远程桌面连回、改时区之后：重新摆位置、补置顶、刷新时钟和毛玻璃底。</summary>
    public void OnResume()
    {
        PlaceOnScreen();
        RaiseTop();
        _clockText = "";
        OnSecond();
        if (_glass != null && _glass.Host.Visibility == Visibility.Visible) _glass.Refresh();
        ApplyFrame();
    }

    // ───────────── OLED 防烧屏（默认关） ─────────────
    private static readonly int[] OledCycle = [0, 1, 2, 1, 0, -1, -2, -1];
    private int _oledStep, _oledOffset;

    private void OledTick(DateTime now)
    {
        if (now.Second != 30 || now.Minute % 3 != 0) return;
        var on = Features.On(Features.OledShift);
        if (!on && _oledOffset == 0) return;
        if (_mode == Mode.Expanded || _animating || _hoverSince != DateTime.MaxValue) return;
        _oledStep = on ? (_oledStep + 1) % OledCycle.Length : 0;
        _oledOffset = OledCycle[_oledStep];
        MoveTo(_monitor);
    }

    private void MoveTo(IntPtr mon)
    {
        if (_movingTo || _hwnd == IntPtr.Zero || mon == IntPtr.Zero) return;
        var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(mon, ref info)) return;
        if (GetDpiForMonitor(mon, 0, out var dx, out _) != 0) dx = 96;
        var widthPx = (int)Math.Round(WinW * dx / 96.0);
        var m = info.rcMonitor; var w = info.rcWork;
        var shift = (int)Math.Round(_oledOffset * dx / 96.0);
        int x, y;
        if (ActiveDock == DockSide.Top)
        {
            x = m.Left + (m.Right - m.Left - widthPx) / 2 + shift;
            y = w.Top > m.Top + 1 ? w.Top : m.Top;   // 任务栏在顶部时让开它
        }
        else
        {
            var heightPx = (int)Math.Round(WinH * dx / 96.0);
            x = ActiveDock == DockSide.Left ? w.Left : w.Right - widthPx;
            y = w.Top + (w.Bottom - w.Top - heightPx) / 2 + shift;
        }
        if (mon == _monitor && Native.GetWindowRect(_hwnd, out var cur) && cur.Left == x && cur.Top == y) return;
        if (mon != _monitor) _dpiReanchored = false;
        _monitor = mon;
        _monRect = ActiveDock == DockSide.Top ? m : w; _winAtTop = ActiveDock == DockSide.Top && y == m.Top;
        _movingTo = true;
        try { SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010); }
        finally { _movingTo = false; }
    }

    private string ProcName(IntPtr h)
    {
        if (h == IntPtr.Zero) return "";
        GetWindowThreadProcessId(h, out var pid);
        if (pid == 0) return "";
        if (_procNames.TryGetValue((pid, h), out var n)) return n;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            n = process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return ""; }
        if (_procNames.Count >= 200) _procNames.Clear();
        return _procNames[(pid, h)] = n;
    }

    private delegate void WinEventProc(IntPtr hWinEventHook, uint evt, IntPtr hwnd, int idObject, int idChild, uint idEventThread, uint dwmsEventTime);
    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventProc pfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hWinEventHook);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr mon, int type, out uint dx, out uint dy);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out Native.RECT value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
}
