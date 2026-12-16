using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Qisland.App;

internal readonly record struct SessionKey(uint Pid, string Instance, string Device = "");
internal readonly record struct MixerRow(SessionKey Key, string Name, int Percent, bool Muted, bool Active = true);

internal interface ISessionReader
{
    void Visit(Func<MixerRow, Func<float, bool>, bool> visitor);
}

// No timer, endpoint volume interface, or retained COM object. The UI receives
// only these values. Refresh on demand; a distinct instance ID, even at the
// same index, on the same PID, must never receive a stale slider change.
internal sealed class SessionMixer(ISessionReader source)
{
    // The island may be reopened while an earlier read is completing. Serialize
    // visits so two threads cannot share/release the same native session RCW.
    private readonly object _gate = new();
    internal List<MixerRow> Read()
    {
        var rows = new List<MixerRow>();
        lock (_gate) source.Visit((row, _) => { if (Eligible(row)) rows.Add(row); return false; });
        return rows.OrderByDescending(row => row.Active).ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(row => row.Key.Pid).ToList();
    }
    private static bool Eligible(MixerRow row) => row.Key.Pid != 0 && !string.IsNullOrEmpty(row.Key.Instance) &&
        row.Percent is >= 0 and <= 100;
    internal bool Change(MixerRow target, int value)
    {
        if (value is < 0 or > 100 || !Eligible(target)) return false;
        bool done = false;
        lock (_gate) source.Visit((row, write) =>
        {
            if (row.Key != target.Key || !Eligible(row)) return false;
            // A hardware/app change since opening the sheet invalidates this gesture.
            if (row.Percent == target.Percent && row.Muted == target.Muted)
                done = row.Percent == value || write(value / 100f);
            return true;
        });
        return done;
    }
}

// Called on an MTA pool thread. All interfaces are released on that same
// thread, including on a removed device or a session disappearing mid-scan.
// Slot order: mmdeviceapi.h, audiopolicy.h, audioclient.h (Windows SDK).
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class DefaultOutputSessions : ISessionReader
{
    public void Visit(Func<MixerRow, Func<float, bool>, bool> visitor)
    {
        var devices = (IDevices)new DeviceEnumerator();
        try
        {
            Check(devices.GetDefaultAudioEndpoint(0 /*render*/, 1 /*multimedia*/, out var device));
            try
            {
                Check(device.GetId(out var endpoint));
                if (string.IsNullOrEmpty(endpoint)) return;
                var iid = typeof(IManager).GUID;
                Check(device.Activate(ref iid, 23, 0, out var manager));
                try
                {
                    Check(((IManager)manager).GetSessionEnumerator(out var sessions));
                    try { VisitSessions(sessions, endpoint, visitor); }
                    finally { Marshal.ReleaseComObject(sessions); }
                }
                finally { Marshal.ReleaseComObject(manager); }
            }
            finally { Marshal.ReleaseComObject(device); }
        }
        finally { Marshal.ReleaseComObject(devices); }
    }

    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    private static void VisitSessions(ISessions sessions, string endpoint, Func<MixerRow, Func<float, bool>, bool> visitor)
    {
        Check(sessions.GetCount(out int count));
        for (int i = 0; i < count; i++)
        {
            if (sessions.GetSession(i, out var raw) != 0 || raw is null) continue;
            try
            {
                if (raw is not IControl control || raw is not ISimpleVolume volume ||
                    control.GetState(out int state) != 0 || state is not (0 or 1) ||
                    control.IsSystemSoundsSession() != 1 /*S_FALSE*/ ||
                    control.GetProcessId(out uint pid) != 0 /*skip multi-process*/ || pid == 0 ||
                    control.GetSessionInstanceIdentifier(out var id) != 0 || string.IsNullOrEmpty(id) ||
                    volume.GetMasterVolume(out float level) != 0 || !float.IsFinite(level) ||
                    volume.GetMute(out bool muted) != 0) continue;
                using var process = Process.GetProcessById((int)pid);
                var row = new MixerRow(new(pid, id, endpoint), process.ProcessName, (int)Math.Round(level * 100), muted, state == 1);
                // ISimpleAudioVolume.SetMasterVolume is *this session* only.
                // Never unmute as a side effect. Null event context is allowed.
                if (visitor(row, value => volume.SetMasterVolume(value, 0) == 0)) return;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or
                                      System.ComponentModel.Win32Exception or COMException) { }
            finally { Marshal.ReleaseComObject(raw); }
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class DeviceEnumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevices
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out nint devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int ctx, nint args, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
        [PreserveSig] int OpenPropertyStore(uint access, out nint propertyStore);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IManager
    {
        [PreserveSig] int GetAudioSessionControl(nint id, uint flags, out nint control);
        [PreserveSig] int GetSimpleAudioVolume(nint id, uint flags, out nint volume);
        [PreserveSig] int GetSessionEnumerator(out ISessions sessions);
    }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessions
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IControl
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out nint name);
        [PreserveSig] int SetDisplayName(nint name, nint ctx);
        [PreserveSig] int GetIconPath(out nint path);
        [PreserveSig] int SetIconPath(nint path, nint ctx);
        [PreserveSig] int GetGroupingParam(out Guid id);
        [PreserveSig] int SetGroupingParam(ref Guid id, nint ctx);
        [PreserveSig] int RegisterAudioSessionNotification(nint callback);
        [PreserveSig] int UnregisterAudioSessionNotification(nint callback);
        [PreserveSig] int GetSessionIdentifier(out nint id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
    }
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleVolume
    {
        [PreserveSig] int SetMasterVolume(float level, nint context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, nint context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
