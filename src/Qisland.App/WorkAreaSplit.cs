using System.Runtime.InteropServices;
using Qisland.Core;

namespace Qisland.App;

/// <summary>Geometry only. A single maximized window on a work area with a
/// visible taskbar keeps the original behavior; it cannot complete a split.</summary>
internal static class TileCoverage
{
    internal const int Limit = 32;

    public static bool Candidate(Box work, Box frame, bool snapped, out Box tile)
    {
        tile = new(Math.Max(work.Left, frame.Left), Math.Max(work.Top, frame.Top),
            Math.Min(work.Right, frame.Right), Math.Min(work.Bottom, frame.Bottom));
        if (tile.Left >= tile.Right || tile.Top >= tile.Bottom || tile == work) return false;
        // Don't count a window spanning monitors as an adjacent snap tile.
        const int t = FullscreenRule.VisibleTolerance;
        if (frame.Left < work.Left - t || frame.Top < work.Top - t ||
            frame.Right > work.Right + t || frame.Bottom > work.Bottom + t) return false;
        int edges = (tile.Left == work.Left ? 1 : 0) + (tile.Right == work.Right ? 1 : 0)
            + (tile.Top == work.Top ? 1 : 0) + (tile.Bottom == work.Bottom ? 1 : 0);
        // Also support manually tiled / FancyZones layouts touching the work area.
        return snapped || edges >= 2;
    }

    public static bool Fills(Box work, ReadOnlySpan<Box> tiles)
    {
        if (tiles.Length is < 2 or > Limit || work.Left >= work.Right || work.Top >= work.Bottom) return false;
        // In each vertical strip, extend the covered y interval from the top.
        // Overlap can never compensate for a hole, even a single physical pixel.
        for (int x = work.Left; x < work.Right; )
        {
            int next = work.Right;
            foreach (var box in tiles)
            {
                if (box.Left > x) next = Math.Min(next, box.Left);
                if (box.Right > x) next = Math.Min(next, box.Right);
            }
            int y = work.Top;
            while (y < work.Bottom)
            {
                int start = y;
                foreach (var box in tiles)
                    if (box.Left <= x && x < box.Right && box.Top <= y && y < box.Bottom)
                        y = box.Bottom;
                if (y == start) return false;
            }
            x = next;
        }
        return true;
    }
}

/// <summary>Called by the existing visibility tick only. No titles, content,
/// process names or new hooks/timers. Fail open when bounds are unavailable.</summary>
internal sealed class WorkAreaSplit
{
    private readonly Box[] _tiles = new Box[TileCoverage.Limit];
    private readonly EnumProc _visit;
    private IntPtr _monitor, _foreground;
    private Box _work;
    private int _count;
    private bool _covered;
    private bool _supportsSnap = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362);

    public WorkAreaSplit() => _visit = Visit;

    public bool Covers(IntPtr fg, IntPtr monitor)
    {
        var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (monitor == IntPtr.Zero || !Native.GetMonitorInfo(monitor, ref info)) return false;
        _monitor = monitor;
        _foreground = fg;
        var w = info.rcWork;
        _work = new(w.Left, w.Top, w.Right, w.Bottom);
        if (!Read(fg, out _tiles[0])) return false;
        _count = 1;
        _covered = false;
        EnumWindows(_visit, IntPtr.Zero);
        return _covered;
    }

    private bool Visit(IntPtr hwnd, IntPtr unused)
    {
        if (hwnd == _foreground || !Read(hwnd, out _tiles[_count])) return true;
        _count++;
        _covered = TileCoverage.Fills(_work, _tiles.AsSpan(0, _count));
        return !_covered && _count < _tiles.Length;
    }

    private bool Read(IntPtr hwnd, out Box tile)
    {
        tile = default;
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || Native.IsZoomed(hwnd)
            || Native.MonitorFromWindow(hwnd, 0) != _monitor || GetWindow(hwnd, 4 /*GW_OWNER*/) != IntPtr.Zero)
            return false;
        const long ignore = Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT;
        if (((long)Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE) & ignore) != 0) return false;
        if (GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid == Environment.ProcessId) return false;
        bool snapped = false;
        if (_supportsSnap)
        {
            try { snapped = IsWindowArranged(hwnd); }
            catch (EntryPointNotFoundException) { _supportsSnap = false; }
        }
        // An unsnapped fallback must be a normal resizable application window,
        // never a shell surface, tooltip or desktop background.
        if (!snapped && ((long)Native.GetWindowLongPtr(hwnd, -16) & 0x00040000 /*WS_THICKFRAME*/) == 0) return false;
        if (DwmGetWindowAttribute(hwnd, 14 /*DWMWA_CLOAKED*/, out int cloaked, 4) != 0 || cloaked != 0) return false;
        if (DwmGetWindowAttribute(hwnd, 9 /*DWMWA_EXTENDED_FRAME_BOUNDS*/, out Native.RECT frame, 16) != 0) return false;
        return TileCoverage.Candidate(_work, new(frame.Left, frame.Top, frame.Right, frame.Bottom), snapped, out tile);
    }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr unused);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr unused);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowArranged(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int data, int bytes);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out Native.RECT data, int bytes);
}
