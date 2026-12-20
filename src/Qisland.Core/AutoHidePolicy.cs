using System.Text.Json;
using System.Text.Json.Serialization;

namespace Qisland.Core;

public enum AutoHideMode
{
    Compat,
    Smart,
    Strict,
}

public enum AutoHideScope
{
    IslandScreen,
    AnyScreen,
}

public enum DisplayPlacementMode
{
    FollowForeground,
    FixedMonitor,
}

public enum HideReason
{
    None,
    Manual,
    HideList,
    Scene,
}

public enum WakeSource
{
    VolumeOsd,
    BrightnessOsd,
    LockOsd,
    Notification,
    EdgeHover,
    ToolTip,
    Hotkey,
    Cue,
}

public sealed record AutoHideSettings(
    bool Enabled = true,
    AutoHideMode Mode = AutoHideMode.Compat,
    AutoHideScope Scope = AutoHideScope.IslandScreen,
    DisplayPlacementMode Placement = DisplayPlacementMode.FollowForeground,
    string? FixedMonitorName = null,
    bool HideOnSplit = true,
    bool HideOnMaximized = false,
    bool HideOnNearFullscreen = false,
    bool HideOnSmallWindowOcclusion = false,
    bool AllowVolumeOsdWhenHidden = true,
    bool AllowBrightnessOsdWhenHidden = true,
    bool AllowNotificationWhenHidden = false,
    bool AllowEdgeHoverWhenHidden = true,
    bool AllowToolTipWhenHidden = true)
{
    public const string FileName = "auto-hide.json";

    /// <summary>切换模式预设时同步推荐的场景开关；仍可在设置页逐项微调。</summary>
    public AutoHideSettings WithModePreset(AutoHideMode mode) => mode switch
    {
        AutoHideMode.Compat => this with
        {
            Mode = mode,
            HideOnSplit = true,
            HideOnMaximized = false,
            HideOnNearFullscreen = false,
            HideOnSmallWindowOcclusion = false,
        },
        AutoHideMode.Smart => this with
        {
            Mode = mode,
            HideOnSplit = true,
            HideOnMaximized = true,
            HideOnNearFullscreen = true,
            HideOnSmallWindowOcclusion = true,
        },
        AutoHideMode.Strict => this with
        {
            Mode = mode,
            HideOnSplit = true,
            HideOnMaximized = true,
            HideOnNearFullscreen = true,
            HideOnSmallWindowOcclusion = true,
        },
        _ => this with { Mode = mode },
    };

    public bool EffectiveHideOnSplit => HideOnSplit;
    public bool EffectiveHideOnMaximized => Mode == AutoHideMode.Compat ? HideOnMaximized : HideOnMaximized;
    public bool EffectiveHideOnNearFullscreen => HideOnNearFullscreen;
    public bool EffectiveHideOnSmallWindowOcclusion => HideOnSmallWindowOcclusion;

    public bool EffectiveAllowWake(WakeSource source) => source switch
    {
        WakeSource.Hotkey => true,
        _ when Mode == AutoHideMode.Strict => false,
        WakeSource.VolumeOsd => AllowVolumeOsdWhenHidden,
        WakeSource.BrightnessOsd => AllowBrightnessOsdWhenHidden,
        WakeSource.Notification => AllowNotificationWhenHidden,
        WakeSource.EdgeHover => AllowEdgeHoverWhenHidden,
        WakeSource.ToolTip => AllowToolTipWhenHidden,
        WakeSource.Cue => true,
        _ => false,
    };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AutoHideSettings Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new AutoHideSettings();
        try { return JsonSerializer.Deserialize<AutoHideSettings>(json, JsonOpts) ?? new AutoHideSettings(); }
        catch { return new AutoHideSettings(); }
    }

    public string Serialize() => JsonSerializer.Serialize(this, JsonOpts);

    public static AutoHideSettings Load(string dataDir)
    {
        try
        {
            var path = Path.Combine(dataDir, FileName);
            return File.Exists(path) ? Parse(File.ReadAllText(path)) : new AutoHideSettings();
        }
        catch { return new AutoHideSettings(); }
    }

    public bool Save(string dataDir)
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            return AtomicFile.TryWrite(Path.Combine(dataDir, FileName), System.Text.Encoding.UTF8.GetBytes(Serialize()), out _);
        }
        catch { return false; }
    }

    public static string ModeName(AutoHideMode mode) => mode switch
    {
        AutoHideMode.Smart => "智能避让（推荐）",
        AutoHideMode.Strict => "严格隐藏",
        _ => "兼容",
    };

    public static string ModeDescription(AutoHideMode mode) => mode switch
    {
        AutoHideMode.Smart => "包含兼容模式，另加普通最大化、近全屏（≥95% 工作区）与小窗遮挡胶囊 ≥50%（持续 200ms）",
        AutoHideMode.Strict => "在智能避让基础上，隐藏期间禁止音量、亮度、通知、顶边悬停和工具提示唤醒岛；仅热键可临时呼出",
        _ => "升级默认。保留全屏视频、F11、游戏、演示和同屏分窗铺满；普通最大化仍显示",
    };
}

public readonly record struct MonitorSample(
    long Handle,
    string DeviceName,
    Box MonitorRect,
    Box WorkRect,
    bool IsPrimary = false);

public readonly record struct WindowSample(
    long Handle,
    uint Pid,
    Box WinRect,
    Box? VisibleRect,
    string ClassName,
    bool Visible,
    bool Iconic,
    bool Cloaked,
    bool Zoomed,
    bool Captioned,
    bool IsSelf,
    long MonitorHandle)
{
    public Box EffectiveRect => VisibleRect is { } v && v.Right > v.Left && v.Bottom > v.Top ? v : WinRect;
}

    public readonly record struct SceneEvidence(
        bool FullscreenOnScreen,
        bool SplitCoversScreen,
        bool MaximizedOnScreen,
        bool NearFullscreenOnScreen,
        bool SmallWindowOccludesCapsule,
        bool FullscreenAnyScreen,
        int NotifyState,
        bool HasWindowEvidenceOnIslandScreen)
    {
        public bool OcclusionPendingDwell { get; init; }
        public long OccludingWindowHandle { get; init; }
    }

public readonly record struct AutoHideDecision(
    bool ShouldHide,
    HideReason Reason,
    bool ClearOverride,
    bool IsStrictHidden);

/// <summary>纯几何与窗口排除规则（物理像素），与岛窗口本身解耦便于隔离测试。</summary>
public static class AutoHideGeometry
{
    public const double NearFullscreenRatio = 0.95;
    public const double CapsuleOcclusionRatio = 0.50;
    public const int SmallWindowDwellMs = 200;

    public static long Area(Box b)
    {
        long w = (long)b.Right - b.Left;
        long h = (long)b.Bottom - b.Top;
        return w <= 0 || h <= 0 ? 0 : w * h;
    }

    public static long IntersectionArea(Box a, Box b)
    {
        int l = Math.Max(a.Left, b.Left);
        int t = Math.Max(a.Top, b.Top);
        int r = Math.Min(a.Right, b.Right);
        int bt = Math.Min(a.Bottom, b.Bottom);
        return r <= l || bt <= t ? 0 : (long)(r - l) * (bt - t);
    }

    public static double CoverageRatio(Box target, Box coveredBy)
    {
        long targetArea = Area(target);
        if (targetArea <= 0) return 0;
        return Math.Clamp((double)IntersectionArea(target, coveredBy) / targetArea, 0, 1);
    }

    public static bool IsExcludedClass(string? className) => className is
        "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
        or "#32768" or "tooltips_class32" or "SysShadow"
        or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland"
        or "MultitaskingViewFrame" or "ForegroundStaging" or "EdgeUiInputTopWndClass"
        or "XamlExplorerHostIslandWindow" or "TaskSwitcherWnd" or "TaskSwitcherOverlayWnd";

    public static bool IsExcluded(WindowSample w)
    {
        if (w.Handle == 0 || w.IsSelf || !w.Visible || w.Iconic || w.Cloaked) return true;
        if (IsExcludedClass(w.ClassName)) return true;
        return Area(w.EffectiveRect) <= 0;
    }

    /// <summary>近全屏：可见区域覆盖工作区 ≥ 95% 且与岛收起区域相交。</summary>
    public static bool IsNearFullscreen(Box visible, Box workArea, Box collapsedIslandRect) =>
        CoverageRatio(workArea, visible) >= NearFullscreenRatio && IntersectionArea(visible, collapsedIslandRect) > 0;

    /// <summary>小窗口遮挡：可见区域覆盖收起胶囊面积 ≥ 50%。</summary>
    public static bool OccludesCapsule(Box visible, Box collapsedIslandRect) =>
        CoverageRatio(collapsedIslandRect, visible) >= CapsuleOcclusionRatio;

    /// <summary>普通最大化（含任务栏自动隐藏时铺满屏幕的带标题栏窗口）。</summary>
    public static bool IsMaximizedCovering(WindowSample w, MonitorSample mon, Box collapsedIslandRect)
    {
        if (IsExcluded(w) || !w.Zoomed) return false;
        return IntersectionArea(w.EffectiveRect, collapsedIslandRect) > 0
               || CoverageRatio(mon.WorkRect, w.EffectiveRect) >= NearFullscreenRatio;
    }

    /// <summary>固定显示器选择：指定设备名存在则返回它；否则回退主屏；再否则返回第一块。</summary>
    public static MonitorSample? ResolveMonitor(IReadOnlyList<MonitorSample> monitors, DisplayPlacementMode placement,
        string? fixedMonitorName, long currentOrForegroundHandle)
    {
        if (monitors.Count == 0) return null;
        if (placement == DisplayPlacementMode.FixedMonitor && !string.IsNullOrWhiteSpace(fixedMonitorName))
        {
            foreach (var m in monitors)
                if (string.Equals(m.DeviceName, fixedMonitorName, StringComparison.OrdinalIgnoreCase))
                    return m;
            // 固定屏拔出：回退主屏
            foreach (var m in monitors)
                if (m.IsPrimary) return m;
            return monitors[0];
        }
        foreach (var m in monitors)
            if (m.Handle == currentOrForegroundHandle) return m;
        foreach (var m in monitors)
            if (m.IsPrimary) return m;
        return monitors[0];
    }

    /// <summary>计算收起态固定胶囊区域（物理像素），隐藏后仍可准确判定遮挡。</summary>
    public static Box CollapsedCapsuleRectPx(MonitorSample mon, double dpiScale, bool sideDock, bool dockRight,
        double idleWidthDip, double idleHeightDip, double topGapDip)
    {
        var m = mon.MonitorRect;
        var w = mon.WorkRect;
        int capW = Math.Max(4, (int)Math.Round(idleWidthDip * dpiScale));
        int capH = Math.Max(4, (int)Math.Round(idleHeightDip * dpiScale));
        if (!sideDock)
        {
            int top = (w.Top > m.Top + 1 ? w.Top : m.Top) + (int)Math.Round(topGapDip * dpiScale);
            int left = m.Left + (m.Right - m.Left - capW) / 2;
            return new Box(left, top, left + capW, top + capH);
        }
        int sideTop = w.Top + (w.Bottom - w.Top - capH) / 2;
        int sideLeft = dockRight ? w.Right - capW : w.Left;
        return new Box(sideLeft, sideTop, sideLeft + capW, sideTop + capH);
    }

    /// <summary>对一组窗口样例评估场景证据（纯函数，可用于离线测试 94%/96%、49%/51%、桌面/菜单排除等）。</summary>
    public static SceneEvidence EvaluateWindows(
        MonitorSample islandMonitor,
        Box collapsedIslandRect,
        WindowSample? foreground,
        IReadOnlyList<WindowSample> candidates,
        bool splitCoversIslandScreen,
        int notifyState,
        IReadOnlyDictionary<long, MonitorSample>? allMonitors = null)
    {
        bool fsOnScreen = false;
        bool maxOnScreen = false;
        bool nearFsOnScreen = false;
        bool smallOccludes = false;
        long occludingHandle = 0;
        bool fsAnyScreen = notifyState is 3 or 4;
        bool hasRealFsEvidenceOnIsland = splitCoversIslandScreen;

        // 判断前台是否是桌面/任务栏/菜单/切窗等系统浮层：此时绝不能把背景里被遮蔽的最大化/全屏窗口当成活动窗口。
        bool fgIsDesktopOrMenu = foreground is { } fgRaw
            && (IsExcludedClass(fgRaw.ClassName) || !fgRaw.Visible || fgRaw.Iconic || fgRaw.Cloaked);
        Box? fgCoveringRect = foreground is { } fgVis && !IsExcluded(fgVis) ? fgVis.EffectiveRect : null;

        void Classify(WindowSample w, MonitorSample? wm, bool isForeground)
        {
            if (IsExcluded(w)) return;
            var eff = w.EffectiveRect;

            if (wm is { } mon)
            {
                bool isFs = FullscreenRule.IsFullscreen(w.WinRect, mon.MonitorRect, w.Zoomed, w.Captioned,
                    w.ClassName, notifyState: 0, w.VisibleRect, mon.WorkRect);
                if (isFs)
                {
                    fsAnyScreen = true;
                    if (w.MonitorHandle == islandMonitor.Handle)
                    {
                        fsOnScreen = true;
                        hasRealFsEvidenceOnIsland = true;
                        return; // 互斥分类：已判全屏
                    }
                }
            }

            if (w.MonitorHandle != islandMonitor.Handle) return;

            // 互斥分类（最大化 -> 近全屏 -> 小窗局部遮挡），避免关闭某个场景开关后被下一类规则重新命中。
            if (IsMaximizedCovering(w, islandMonitor, collapsedIslandRect))
            {
                maxOnScreen = true;
                return;
            }
            if (IsNearFullscreen(eff, islandMonitor.WorkRect, collapsedIslandRect))
            {
                nearFsOnScreen = true;
                return;
            }
            if (OccludesCapsule(eff, collapsedIslandRect))
            {
                smallOccludes = true;
                if (occludingHandle == 0 || isForeground) occludingHandle = w.Handle;
            }
        }

        if (foreground is { } fg && !IsExcluded(fg))
        {
            MonitorSample? fgMon = fg.MonitorHandle == islandMonitor.Handle
                ? islandMonitor
                : allMonitors != null && allMonitors.TryGetValue(fg.MonitorHandle, out var found) ? found : null;
            Classify(fg, fgMon, isForeground: true);
        }

        // 检查同屏/跨屏候选窗口：桌面/菜单在前台时不将背景最大化/全屏误当成活动窗口；
        // 且跳过被前台窗口完全遮蔽的背景窗口。
        foreach (var w in candidates)
        {
            if (IsExcluded(w)) continue;
            if (fgIsDesktopOrMenu && w.MonitorHandle == islandMonitor.Handle) continue;
            if (fgCoveringRect is { } cov && w.MonitorHandle == foreground?.MonitorHandle && CoverageRatio(w.EffectiveRect, cov) >= 0.99)
                continue;
            MonitorSample? wm = w.MonitorHandle == islandMonitor.Handle
                ? islandMonitor
                : allMonitors != null && allMonitors.TryGetValue(w.MonitorHandle, out var found) ? found : null;
            Classify(w, wm, isForeground: false);
        }

        return new SceneEvidence(fsOnScreen, splitCoversIslandScreen, maxOnScreen, nearFsOnScreen,
            smallOccludes, fsAnyScreen, notifyState, hasRealFsEvidenceOnIsland)
        {
            OccludingWindowHandle = occludingHandle,
        };
    }
}

/// <summary>小窗口覆盖 ≥50% 胶囊面积的 200ms 持续计时器（更换遮挡窗口时重置计时）。</summary>
public sealed class OcclusionDwellTracker
{
    public int DwellMs { get; }
    private long _sinceMs = -1;
    private long _lastHandle;

    public OcclusionDwellTracker(int dwellMs = AutoHideGeometry.SmallWindowDwellMs) => DwellMs = dwellMs;

    public bool Update(bool occluding, long nowMs, out int remainingMs) =>
        Update(occluding, _lastHandle, nowMs, out remainingMs);

    public bool Update(bool occluding, long occludingHandle, long nowMs, out int remainingMs)
    {
        if (!occluding)
        {
            _sinceMs = -1;
            _lastHandle = 0;
            remainingMs = 0;
            return false;
        }
        if (_sinceMs < 0 || occludingHandle != _lastHandle)
        {
            _sinceMs = nowMs;
            _lastHandle = occludingHandle;
        }
        long elapsed = nowMs - _sinceMs;
        if (elapsed >= DwellMs)
        {
            remainingMs = 0;
            return true;
        }
        remainingMs = (int)Math.Max(1, DwellMs - elapsed);
        return false;
    }

    public void Reset() { _sinceMs = -1; _lastHandle = 0; }
}

/// <summary>统一显隐决策引擎（唯一真源）：所有自动隐藏规则、名单冲突与严格模式唤醒都走这里。</summary>
public static class AutoHideDecisionEngine
{
    /// <summary>找出同时出现在 show 和 hide 名单中的程序（忽略大小写，按 hide 优先）。</summary>
    public static List<string> FindConflicts(IEnumerable<string> show, IEnumerable<string> hide)
    {
        var hideSet = new HashSet<string>(hide.Where(s => !string.IsNullOrWhiteSpace(s)), StringComparer.OrdinalIgnoreCase);
        return show.Where(s => !string.IsNullOrWhiteSpace(s) && hideSet.Contains(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool EvaluateSceneHide(AutoHideSettings settings, SceneEvidence evidence, bool smallWindowDwellMet)
    {
        if (!settings.Enabled) return false;

        // 任意屏模式：全局演示/独占信号或其他屏全屏均可直接隐藏。
        if (settings.Scope == AutoHideScope.AnyScreen)
        {
            if (evidence.NotifyState is 3 or 4 || evidence.FullscreenAnyScreen) return true;
        }
        else
        {
            // 同屏模式：全局演示信号无法定位屏幕时，必须补充该屏窗口证据（不能因为异屏演示误藏本屏）。
            if (evidence.FullscreenOnScreen) return true;
            if (evidence.NotifyState is 3 or 4 && evidence.HasWindowEvidenceOnIslandScreen) return true;
        }

        if (evidence.SplitCoversScreen && settings.HideOnSplit) return true;

        return (settings.HideOnMaximized && evidence.MaximizedOnScreen)
               || (settings.HideOnNearFullscreen && evidence.NearFullscreenOnScreen)
               || (settings.HideOnSmallWindowOcclusion && evidence.SmallWindowOccludesCapsule && smallWindowDwellMet);
    }

    /// <summary>
    /// 优先级从高到低：
    /// 1. 手动隐藏
    /// 2. 程序隐藏名单（名单冲突时隐藏优先）
    /// 3. 明确临时呼出（离开当前隐藏场景、切换目标窗口或再次按键时结束）
    /// 4. 全屏也显示名单
    /// 5. 场景隐藏
    /// </summary>
    public static AutoHideDecision Decide(
        AutoHideSettings settings,
        bool manualHide,
        bool inHideList,
        bool inShowList,
        long fgHandle,
        long overrideHandle,
        SceneEvidence evidence,
        bool smallWindowDwellMet)
    {
        bool sceneHide = EvaluateSceneHide(settings, evidence, smallWindowDwellMet);
        bool overrideValid = overrideHandle != 0 && overrideHandle == fgHandle && sceneHide;
        bool clearOverride = overrideHandle != 0 && !overrideValid;

        bool hide;
        HideReason reason;
        if (manualHide)
        {
            hide = true;
            reason = HideReason.Manual;
            clearOverride = overrideHandle != 0;
        }
        else if (inHideList)
        {
            // 冲突时 hide 名单永远优先于 show 名单与临时呼出。
            hide = true;
            reason = HideReason.HideList;
        }
        else if (overrideValid)
        {
            hide = false;
            reason = HideReason.None;
        }
        else if (inShowList)
        {
            hide = false;
            reason = HideReason.None;
        }
        else if (sceneHide)
        {
            hide = true;
            reason = HideReason.Scene;
        }
        else
        {
            hide = false;
            reason = HideReason.None;
        }

        return new AutoHideDecision(hide, reason, clearOverride,
            IsStrictHidden: hide && settings.Mode == AutoHideMode.Strict);
    }

    /// <summary>判断是否允许某来源在当前显隐状态下唤醒岛。</summary>
    public static bool CanWake(AutoHideMode mode, bool isHidden, bool manualHide, WakeSource source) =>
        CanWake(new AutoHideSettings(Mode: mode), isHidden, manualHide, source);

    /// <summary>按完整设置判断是否允许某来源在当前显隐状态下唤醒岛（严格模式强制禁止除热键外的所有来源）。</summary>
    public static bool CanWake(AutoHideSettings settings, bool isHidden, bool manualHide, WakeSource source)
    {
        if (source == WakeSource.Hotkey) return true;
        if (manualHide) return false;
        if (!isHidden) return true;
        return settings.EffectiveAllowWake(source);
    }
}
