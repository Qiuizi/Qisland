using System.Runtime.InteropServices;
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
    public bool ClickLocked { get; private set; }
    public bool ClickLockHotkeyActive { get; private set; }
    public event Action? ClickLockChanged;

    /// <summary>主动邀请用的只读快照：岛当前是否隐藏 / 是否点击穿透（供 App 判断能不能展示邀请）。</summary>
    internal bool IsHiddenForInvite => _hidden;
    internal bool ClickLockedForInvite => ClickLocked;
    /// <summary>是否有进行中的工具/编辑/拖动/滑动/动画/待确认操作，用于避免主动邀请打断交互。</summary>
    internal bool IsInteractingForInvite => _toolSheet != null || _editing || _dragging || _swiping || _animating || (Approvals?.Pending.Count ?? 0) > 0;

    private void SetupClickLock()
    {
        if (SnapshotMode) return;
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
        if (!on) _clickThrough = false;
        ApplyClickLockStyle();
        if (!on && _hwnd != IntPtr.Zero)
        {
            // 解锁后先把跨进程穿透样式收回（即使 ShowLock 的 OSD 动画还在跑）；
            // 之后由 Poll 按鼠标是否在岛上重新维护，避免残留 TRANSPARENT 让胶囊点击漏到下层。
            Native.SetExStyle(_hwnd, Native.WS_EX_TRANSPARENT, false);
        }
        App.Log($"点击穿透锁定：{(on ? "开" : "关")}（{from}）");
        ShowLock("点击穿透", on);
        ClickLockChanged?.Invoke();
    }

    private bool _animLayered;

    /// <summary>
    /// 动画期间主窗保持整窗区域（避免逐帧 SetWindowRgn 留下旧轮廓），临时加上 WS_EX_LAYERED，
    /// 让 Poll 维护的 WS_EX_TRANSPARENT 能跨进程把透明角落的鼠标让给下层窗口；停稳后收回区域并撤掉样式。
    /// </summary>
    private void ApplyAnimationLayered(bool on)
    {
        if (_animLayered == on || _hwnd == IntPtr.Zero) return;
        _animLayered = on;
        ApplyClickLockStyle();
    }

    private void ApplyClickLockStyle()
    {
        var on = ClickLocked;
        var layered = on || _animLayered;
        if (on) _clickThrough = true;
        // 先记录期望的穿透状态：WPF 处理分层样式变更时可能用缓存的旧扩展样式覆盖 TRANSPARENT，
        // KeepLayered 会按 _clickThrough 把它改回来。
        Native.SetExStyle(_hwnd, Native.WS_EX_LAYERED, layered);
        if (layered)
        {
            // 分层窗口要先给一次不透明度，不然 DWM 认为还没内容、整块不画
            SetLayeredWindowAttributes(_hwnd, 0, 255, 0x2 /*LWA_ALPHA*/);
            Native.SetExStyle(_hwnd, Native.WS_EX_TRANSPARENT, _clickThrough);
        }
        _sys?.SetClickLock(on);
        // 摘掉 / 加上 LAYERED 后让 DWM 重新取一次画面（不挪不改大小不激活）
        SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020 /*NOSIZE|NOMOVE|NOZORDER|NOACTIVATE|FRAMECHANGED*/);
        var ex = (long)Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
        if (layered && (ex & Native.WS_EX_LAYERED) == 0) App.Log("点击穿透锁定：分层样式没加上，胶囊本身可能仍会挡鼠标");
    }

    /// <summary>WndProc 里调用：穿透锁定 / 动画分层期间别让 WPF 把 WS_EX_LAYERED 摘掉。</summary>
    private bool KeepLayered(int msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg != 0x007C /*WM_STYLECHANGING*/ || wParam.ToInt64() != Native.GWL_EXSTYLE || !(ClickLocked || _animLayered)) return false;
        var styleNew = Marshal.ReadInt32(lParam, 4);   // STYLESTRUCT { styleOld, styleNew }
        styleNew |= Native.WS_EX_LAYERED;
        // 穿透位由 _clickThrough 决定（锁定=true，动画/解锁时按光标位置维护），不让 WPF 的旧缓存覆盖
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
