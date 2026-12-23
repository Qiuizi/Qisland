using System.Runtime.InteropServices;
using System.Windows.Media;
using Qisland.Core;

namespace Qisland.App;

/// <summary>
/// 整岛点击穿透锁定 + 截图录屏时隐藏。
/// · 穿透锁定（参考 pyisland 托盘里的「鼠标穿透」）：打开后整座岛连同胶囊本身都不接鼠标，点击、悬停、滚轮全部落到下面的窗口，
///   岛也不再因为悬停展开、顶边呼出；通知、音乐照常显示。快捷键 Ctrl+Alt+Shift+Q（和隐藏岛的 Ctrl+Alt+Q 挨着）或托盘 / 设置里开关。
///   不跨重启保存：重启后岛总是能点的，免得忘了锁过、以为岛坏了。
///   做法同小糖岛仔（MIT）：WS_EX_LAYERED + WS_EX_TRANSPARENT。非分层窗口的 WS_EX_TRANSPARENT 不会把点击让给别的程序，
///   而 WPF（没开 AllowsTransparency）会在 WM_STYLECHANGING 里把 LAYERED 去掉，所以锁定期间在 WndProc 里把它护住。
/// · 截图录屏时隐藏（参考小糖岛仔 0.6.70，默认关）：SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)，
///   截图、录屏、共享屏幕里看不到岛，自己屏幕上照常显示。
/// </summary>
public sealed partial class IslandWindow
{
    private const int ClickLockHotkeyId = 0x5152;
    public const string ClickLockHotkeyText = "Ctrl+Alt+Shift+Q";
    private Native.LowLevelMouseProc? _hitMouseHookProc;
    private IntPtr _hitMouseHook;
    private int _hitMouseHookErrors;
    public bool ClickLocked { get; private set; }
    public bool ClickLockHotkeyActive { get; private set; }
    public event Action? ClickLockChanged;

    /// <summary>主动邀请用的只读快照：岛当前是否隐藏 / 是否点击穿透（供 App 判断能不能展示邀请）。</summary>
    internal bool IsHiddenForInvite => _hidden;
    internal bool ClickLockedForInvite => ClickLocked;
    /// <summary>是否有进行中的工具/编辑/拖动/滑动/动画/待确认操作，用于避免主动邀请打断交互。</summary>
    internal bool IsInteractingForInvite => _toolSheet != null || _editing || _dragging || _swiping || _animating || (Approvals?.Pending.Count ?? 0) > 0;

    /// <summary>
    /// 低层鼠标「移动」钩子：物理鼠标移动时用事件自带的新坐标立刻同步穿透位，不等 16ms 定时器。
    /// 只处理 WM_MOUSEMOVE，不处理按键消息，也不改「主窗常驻分层 + WS_EX_TRANSPARENT + 真实圆角几何」方案；
    /// 用 lParam 里的目标点（此时系统光标还没移动），避免 GetCursorPos 拿到旧位置。
    /// </summary>
    private void InstallHitMouseHook()
    {
        if (SnapshotMode || _hitMouseHook != IntPtr.Zero) return;
        _hitMouseHookProc = HitMouseHook;
        _hitMouseHook = Native.SetWindowsHookEx(14 /*WH_MOUSE_LL*/, _hitMouseHookProc, Native.GetModuleHandle(null), 0);
        if (_hitMouseHook == IntPtr.Zero) App.Log($"低层鼠标移动钩子安装失败：{Marshal.GetLastWin32Error()}，穿透同步仍由定时器维护");
    }

    private void RemoveHitMouseHook()
    {
        if (_hitMouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_hitMouseHook);
        _hitMouseHook = IntPtr.Zero;
        _hitMouseHookProc = null;
    }

    private IntPtr HitMouseHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && !_windowClosed && _hwnd != IntPtr.Zero && wParam.ToInt32() == 0x0200 /*WM_MOUSEMOVE*/)
        {
            try
            {
                var info = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                var dpi = VisualTreeHelper.GetDpi(this);
                SyncClickThrough((info.pt.X / dpi.DpiScaleX) - Left, (info.pt.Y / dpi.DpiScaleY) - Top);
            }
            catch (Exception ex)
            {
                if (Interlocked.Increment(ref _hitMouseHookErrors) == 1) App.Log("低层鼠标移动钩子同步失败：" + ex.Message);
            }
        }
        return Native.CallNextHookEx(_hitMouseHook, nCode, wParam, lParam);
    }

    private void SetupClickLock()
    {
        if (SnapshotMode) return;
        InstallHitMouseHook();
        ApplyClickLockHotkey();
        ApplyCaptureHide();
        void LockOptionsChanged(string k)
        {
            if (k == Features.ClickLockHotkey) WhenOpen(ApplyClickLockHotkey);
            else if (k == Features.HideFromCapture) WhenOpen(ApplyCaptureHide);
        }
        Features.Changed += LockOptionsChanged;
        Closed += (_, _) => Features.Changed -= LockOptionsChanged;
    }

    private void ApplyClickLockHotkey()
    {
        if (_hwnd == IntPtr.Zero) return;
        UnregHotKey(_hwnd, ClickLockHotkeyId);
        ClickLockHotkeyActive = false;
        if (Features.On(Features.ClickLockHotkey))
        {
            ClickLockHotkeyActive = RegisterHotKey(_hwnd, ClickLockHotkeyId, 0x0002 | 0x0001 | 0x0004 | 0x4000 /*Ctrl+Alt+Shift, NOREPEAT*/, 0x51 /*Q*/);
            if (!ClickLockHotkeyActive) App.Log($"热键 {ClickLockHotkeyText} 被占用：穿透锁定只能从托盘 / 设置里开关");
        }
        ClickLockChanged?.Invoke();
    }

    public void ToggleClickLock(string from) => SetClickLock(!ClickLocked, from);

    public void SetClickLock(bool on, string from)
    {
        if (on == ClickLocked || _hwnd == IntPtr.Zero || SnapshotMode) return;
        ClickLocked = on;
        if (on) CancelRelay();
        if (on && _mode == Mode.Expanded) { _pinned = false; SetMode(DesiredRestMode()); }
        if (on) { _hoverGate.Reset(); _edgeGate.Reset(); SetSwell(false); }
        ApplyClickLockStyle();
        App.Log($"点击穿透锁定：{(on ? "开" : "关")}（{from}）");
        ShowLock("点击穿透", on);
        ClickLockChanged?.Invoke();
    }

    /// <summary>
    /// 主窗从显示起一直分层（见 SetupHwnd），这里只维护 WS_EX_TRANSPARENT：
    /// 锁定期间整岛穿透；解锁后立刻按「真实圆角形体 + 当前光标位置」重算（之后由 _hitSync / 逐帧同步 / Poll 接着维护）。
    /// 不再临时加减 WS_EX_LAYERED、也不再发 SWP_FRAMECHANGED——运行时切换分层样式会让 DWM 先用旧表面合成一帧残影。
    /// </summary>
    private void ApplyClickLockStyle()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (ClickLocked) _clickThrough = true;
        else if (Native.GetCursorPos(out var p))
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            _clickThrough = !PointHitsIsland((p.X / dpi.DpiScaleX) - Left, (p.Y / dpi.DpiScaleY) - Top);
        }
        Native.SetExStyle(_hwnd, Native.WS_EX_TRANSPARENT, _clickThrough);
        _sys?.SetClickLock(ClickLocked);
    }

    /// <summary>WndProc 里调用：主窗一直分层，别让 WPF 缓存的旧扩展样式把 WS_EX_LAYERED / 穿透位覆盖掉。</summary>
    private bool KeepLayered(int msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg != 0x007C /*WM_STYLECHANGING*/ || wParam.ToInt64() != Native.GWL_EXSTYLE) return false;
        var styleNew = Marshal.ReadInt32(lParam, 4);   // STYLESTRUCT { styleOld, styleNew }
        styleNew |= Native.WS_EX_LAYERED;
        // 穿透位由 _clickThrough 决定（锁定=true，其余按真实圆角形体 + 光标位置维护），不让 WPF 的旧缓存覆盖
        styleNew &= ~Native.WS_EX_TRANSPARENT;
        if (_clickThrough) styleNew |= Native.WS_EX_TRANSPARENT;
        Marshal.WriteInt32(lParam, 4, styleNew);
        return true;
    }

    private bool _captureHideLogged;

    private void ApplyCaptureHide()
    {
        if (_hwnd == IntPtr.Zero) return;
        var on = Features.On(Features.HideFromCapture);
        GlassBackdrop.KeepExcluded = on;
        // 截屏模糊的玻璃背景本来就要把岛排除在截屏外（不然越叠越糊），两者取「或」
        var ok = SetWindowDisplayAffinity(_hwnd, on || _glassRender == GlassRender.Capture ? 0x11u : 0u);
        SystemGlass.ExcludeFromCapture = on;
        _sys?.ApplyCaptureHide();
        if (on || _captureHideLogged) App.Log($"截图录屏时隐藏：{(on ? "开" : "关")}{(ok ? "" : "（没设上：Win10 2004 以下的系统没有这个功能）")}");
        _captureHideLogged = true;
    }

    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);
}
