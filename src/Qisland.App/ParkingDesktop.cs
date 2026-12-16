using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Qisland.App;

// A private, numeric HWND property disappears with that window, unlike an
// HWND + PID lookup. Do not let a recycled handle select another document.
internal sealed class ParkingDesktop : IParkingDesktop
{
    private const string Marker = "Qisland.Parked.6d86d908-1b86-4a5d-91f1-ce2bdd4aab4b";
    // WINDOWPLACEMENT.rcNormalPosition uses workspace coordinates. Never feed
    // these numbers to SetWindowPos, which would move a window by the taskbar.
    [StructLayout(LayoutKind.Sequential)]
    internal struct Placement
    {
        internal uint Length, Flags, Show;
        internal Native.POINT Min, Max;
        internal Native.RECT Normal;

        internal static Placement Empty => new() { Length = (uint)Marshal.SizeOf<Placement>() };
    }

    private sealed record Saved(Placement Placement, nint Monitor, Native.MONITORINFO Area, ImageSource? Icon);
    private readonly Dictionary<ParkTarget, Saved> _parked = [];
    internal ImageSource? IconFor(ParkTarget target) => _parked.GetValueOrDefault(target)?.Icon;

    private static ImageSource? ReadIcon(nint h)
    {
        // Obtain a copy, not the class-owned native handle. Do not synchronously
        // send WM_GETICON to a potentially hung application on the UI thread.
        var icon = GetClassLongPtr(h, -14 /*GCLP_HICON*/);
        if (icon == 0) icon = GetClassLongPtr(h, -34 /*GCLP_HICONSM*/);
        if (icon == 0 || (icon = CopyIcon(icon)) == 0) return null;
        try
        {
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(40, 40));
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or COMException or System.ComponentModel.Win32Exception)
        { return null; }
        finally { DestroyIcon(icon); }
    }

    private static Native.MONITORINFO Area() => new() { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
    internal static bool SameBounds(Native.RECT a, Native.RECT b) =>
        a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

    public ParkTarget? Foreground()
    {
        var h = Native.GetForegroundWindow();
        if (h == 0 || h == GetShellWindow() || GetWindow(h, 4 /*GW_OWNER*/) != 0 ||
            !IsWindowVisible(h) || !IsWindowEnabled(h) || IsIconic(h) ||
            (Native.GetWindowLongPtr(h, -16) & 0x00020000 /*WS_MINIMIZEBOX*/) == 0 ||
            (Native.GetWindowLongPtr(h, -20) & 0x80 /*WS_EX_TOOLWINDOW*/) != 0) return null;
        var tid = GetWindowThreadProcessId(h, out var pid);
        if (tid == 0 || pid == 0 || pid == Environment.ProcessId) return null;
        var cls = new StringBuilder(256);
        if (GetClassName(h, cls, cls.Capacity) == 0 ||
            cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "#32770") return null;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return new(h, pid, tid, Random.Shared.Next(1, int.MaxValue), process.ProcessName, IsZoomed(h));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    public bool Minimize(ParkTarget t)
    {
        var place = Placement.Empty;
        var mon = Native.MonitorFromWindow(t.Handle, 0);
        var area = Area();
        if (mon == 0 || !Matches(t) || !Native.GetMonitorInfo(mon, ref area) ||
            !GetWindowPlacement(t.Handle, ref place) || place.Normal.Right <= place.Normal.Left ||
            place.Normal.Bottom <= place.Normal.Top || Native.GetForegroundWindow() != t.Handle) return false;
        var saved = new Saved(place, mon, area, ReadIcon(t.Handle));
        if (!Matches(t) || !SetProp(t.Handle, Marker, t.Token)) return false;
        if (SameWindow(t) && Native.GetForegroundWindow() == t.Handle && ShowWindowAsync(t.Handle, 6))
        {
            _parked[t] = saved;
            return true;
        }
        Forget(t);
        return false;
    }

    private static bool Matches(ParkTarget t) =>
        GetWindowThreadProcessId(t.Handle, out var pid) == t.Thread && pid == t.Pid;
    public bool SameWindow(ParkTarget t) => Matches(t) && GetProp(t.Handle, Marker) == t.Token;
    public bool Minimized(ParkTarget t) => IsIconic(t.Handle);
    public bool Restore(ParkTarget t)
    {
        if (!_parked.TryGetValue(t, out var saved) || !SameWindow(t) || !IsIconic(t.Handle)) return false;
        var area = Area();
        var current = Placement.Empty;
        // A normal system restore preserves snap groups. Only repair placement
        // when the app moved while minimized AND the original workspace is valid.
        // After a display was removed, Windows chooses a reachable fallback.
        if (Native.GetMonitorInfo(saved.Monitor, ref area) &&
            SameBounds(saved.Area.rcMonitor, area.rcMonitor) && SameBounds(saved.Area.rcWork, area.rcWork) &&
            GetWindowPlacement(t.Handle, ref current) &&
            (!SameBounds(saved.Placement.Normal, current.Normal) ||
             Native.MonitorFromWindow(t.Handle, 0) != saved.Monitor))
        {
            var desired = saved.Placement;
            desired.Flags = 4; // WPF_ASYNCWINDOWPLACEMENT; never wait for another input queue.
            desired.Show = t.Maximized ? 3u : 1u;
            return SameWindow(t) && IsIconic(t.Handle) && SetWindowPlacement(t.Handle, ref desired);
        }
        return SameWindow(t) && IsIconic(t.Handle) && ShowWindowAsync(t.Handle, t.Maximized ? 3 : 9);
    }

    public void Forget(ParkTarget t)
    {
        _parked.Remove(t);
        if (SameWindow(t)) RemoveProp(t.Handle, Marker);
    }

    [DllImport("user32")] private static extern bool GetWindowPlacement(nint h, ref Placement placement);
    [DllImport("user32")] private static extern bool SetWindowPlacement(nint h, ref Placement placement);
    [DllImport("user32", EntryPoint="GetClassLongPtrW")] private static extern nint GetClassLongPtr(nint h, int index);
    [DllImport("user32")] private static extern nint CopyIcon(nint icon);
    [DllImport("user32")] private static extern bool DestroyIcon(nint icon);

    [DllImport("user32")] private static extern bool ShowWindowAsync(nint h, int command);
    [DllImport("user32")] private static extern nint GetShellWindow();
    [DllImport("user32")] private static extern nint GetWindow(nint h, uint command);
    [DllImport("user32")] private static extern bool IsZoomed(nint h);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32")] private static extern bool IsWindowEnabled(nint h);
    [DllImport("user32")] private static extern bool IsIconic(nint h);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32", CharSet=CharSet.Unicode)] private static extern int GetClassName(nint h, StringBuilder name, int max);
    [DllImport("user32", CharSet=CharSet.Unicode)] private static extern bool SetProp(nint h, string name, nint token);
    [DllImport("user32", CharSet=CharSet.Unicode)] private static extern nint GetProp(nint h, string name);
    [DllImport("user32", CharSet=CharSet.Unicode)] private static extern nint RemoveProp(nint h, string name);
}
