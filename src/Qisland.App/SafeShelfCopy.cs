using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Qisland.Core;
using NativeData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace Qisland.App;

/// <summary>The original file shelf is unchanged unless explicitly switched to COPY-only.
/// This object exports a basename and snapshot bytes, never the source path or an item ID.</summary>
internal static class SafeShelfCopy
{
    internal const int Limit = 16 * 1024 * 1024;
    internal const string PreferenceName = "shelf-copy-only.txt";
    internal enum Route { Legacy, CopyOnly, Blocked }
    private static readonly ConcurrentDictionary<string, Route> Routes = new(StringComparer.OrdinalIgnoreCase);
    internal static Route ModeFor(string dir) => Routes.GetOrAdd(dir, LoadMode);
    private static Route LoadMode(string dir)
    {
        try
        {
            var p = Path.Combine(dir, PreferenceName);
            using var f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (f.Length != 1) return Route.Blocked;
            return f.ReadByte() switch { '0' => Route.Legacy, '1' => Route.CopyOnly, _ => Route.Blocked };
        }
        catch (FileNotFoundException) { return Route.Legacy; }
        catch (DirectoryNotFoundException) { return Route.Legacy; }
        catch (IOException) { return Route.Blocked; }
        catch (UnauthorizedAccessException) { return Route.Blocked; }
    }
    internal static bool TrySet(string dir, bool on)
    {
        if (DiyFiles.Snapshot) return false;
        try
        {
            if (!AtomicFile.TryWrite(Path.Combine(dir, PreferenceName), [(byte)(on ? '1' : '0')], out _)) return false;
            Routes[dir] = on ? Route.CopyOnly : Route.Legacy;
            return true;
        }
        catch { return false; }
    }

    internal enum Result { Prepared, Copied, NotCopied, Unsupported, TooLarge, Busy }
    internal static Result Drag(string source)
    {
        var status = Prepare(source, out var snapshot);
        if (snapshot is null) return status;
        var init = OleInitialize(IntPtr.Zero);
        if (init < 0) return Result.NotCopied;
        try
        {
            if (snapshot.ToNative() is not { } payload) return Result.NotCopied;
            var hr = DoDragDrop(payload, new CopySource(), Copy, out var effect);
            return hr == Drop && effect == Copy ? Result.Copied : Result.NotCopied;
        }
        catch (COMException) { return Result.NotCopied; }
        finally { OleUninitialize(); }
    }

    internal sealed class Snapshot
    {
        private readonly string _basename;
        private readonly byte[] _body;
        internal Snapshot(string basename, byte[] body) { _basename = basename; _body = body; }
        internal NativeData? ToNative() => Formats.TryCreate() is { } f ? new VirtualFile(f, _basename, _body) : null;
    }

    internal static Result Prepare(string source, out Snapshot? snapshot)
    {
        snapshot = null;
        try
        {
            if (source.Length > 32760 || !Path.IsPathFullyQualified(source)
                || !string.Equals(Path.GetFullPath(source), source, StringComparison.OrdinalIgnoreCase))
                return Result.Unsupported;
            var root = Path.GetPathRoot(source);
            if (root is not { Length: 3 } || root[1] != ':' || root[2] != '\\' || !char.IsAsciiLetter(root[0])
                || GetDriveType(root) != 3) return Result.Unsupported;
            var name = Path.GetFileName(source);
            if (!SafeBasename(name)) return Result.Unsupported;
            foreach (var n in source[root.Length..].Split('\\'))
                if (!SafeBasename(n)) return Result.Unsupported;
            // Refuse indirections and cloud placeholders anywhere in the path.
            const uint prohibited = 0x400 | 0x1000 | 0x40000 | 0x400000;
            for (string? cur = source; cur is not null; cur = Path.GetDirectoryName(cur))
                if (((uint)File.GetAttributes(cur) & prohibited) != 0) return Result.Unsupported;
            using var handle = CreateFile(source, 0x80000000, 1, IntPtr.Zero, 3,
                0x08200000 /* SEQUENTIAL_SCAN | OPEN_REPARSE_POINT */, IntPtr.Zero);
            if (handle.IsInvalid) return Result.Busy;
            var checkedPath = new StringBuilder(32768);
            var written = GetFinalPathNameByHandle(handle, checkedPath, (uint)checkedPath.Capacity, 0);
            if (written is <= 4 or >= 32768 || !checkedPath.ToString().StartsWith(@"\\?\", StringComparison.Ordinal)
                || !string.Equals(checkedPath.ToString()[4..], source, StringComparison.OrdinalIgnoreCase)
                || !GetFileInformationByHandle(handle, out var start)
                || (start.Attributes & (prohibited | 0x10)) != 0)
                return Result.Unsupported;
            if (start.SizeHigh != 0 || start.SizeLow > Limit) return Result.TooLarge;
            using var read = new FileStream(handle, FileAccess.Read, 16384, isAsync: false);
            var bytes = new byte[start.SizeLow];
            read.ReadExactly(bytes);
            if (read.ReadByte() != -1 || !GetFileInformationByHandle(handle, out var end)
                || end.SizeLow != start.SizeLow || end.SizeHigh != start.SizeHigh
                || end.LastWriteHigh != start.LastWriteHigh || end.LastWriteLow != start.LastWriteLow)
                return Result.Busy;
            snapshot = new Snapshot(name, bytes);
            return Result.Prepared;
        }
        catch (OutOfMemoryException) { return Result.Busy; }
        catch (IOException) { return Result.Busy; }
        catch (UnauthorizedAccessException) { return Result.Busy; }
        catch (ArgumentException) { return Result.Unsupported; }
        catch (NotSupportedException) { return Result.Unsupported; }
    }

    internal static bool SafeBasename(string name)
    {
        if (name.Length is < 1 or > 240 || name.EndsWith('.') || name.EndsWith(' ')
            || name.Any(x => char.IsControl(x) || "\\/:<>|\"?*".Contains(x))) return false;
        var first = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (first is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") return false;
        return !(first.Length == 4 && (first.StartsWith("COM", StringComparison.Ordinal)
            || first.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".Contains(first[3]));
    }

    internal static byte[] Descriptor(string name, int byteCount)
    {
        var payload = new byte[4 + 592]; // FILEGROUPDESCRIPTORW with one FILEDESCRIPTORW
        BinaryPrimitives.WriteUInt32LittleEndian(payload, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), 0x80000044); // UNICODE | FILESIZE | ATTRIBUTES
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(40), 0x80); // ordinary file
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(72), checked((uint)byteCount));
        Encoding.Unicode.GetBytes(name.AsSpan(), payload.AsSpan(76, 520));
        return payload;
    }

    private sealed record Formats(short Desc, short Contents, short Preferred, short Performed, short Logical)
    {
        internal static Formats? TryCreate()
        {
            short Register(string name) => unchecked((short)RegisterClipboardFormat(name));
            var f = new Formats(Register("FileGroupDescriptorW"), Register("FileContents"),
                Register("Preferred DropEffect"), Register("Performed DropEffect"), Register("Logical Performed DropEffect"));
            return f.Desc == 0 || f.Contents == 0 || f.Preferred == 0 || f.Performed == 0 || f.Logical == 0 ? null : f;
        }
    }

    internal const int FormatError = unchecked((int)0x80040064);
    private const int MediumError = unchecked((int)0x80040069);
    private const int IndexError = unchecked((int)0x80040068);
    private const int NotImpl = unchecked((int)0x80004001);
    private const int AccessDenied = unchecked((int)0x80070005);
    private const int Drop = 0x00040100, Cancel = 0x00040101;
    private const uint Copy = 1;
    private static COMException Denied(int code) => new("Unsupported COPY-only drag operation.", code);

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class VirtualFile : NativeData
    {
        private readonly Formats _f;
        private readonly byte[] _descriptor;
        private readonly byte[] _data;
        private int _issued;
        internal VirtualFile(Formats f, string basename, byte[] data) { _f = f; _data = data; _descriptor = Descriptor(basename, data.Length); }
        private static FORMATETC Format(short id, int index, TYMED ty) => new()
            { cfFormat = id, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = index, ptd = IntPtr.Zero, tymed = ty };
        private FORMATETC[] Declared() => [Format(_f.Desc, -1, TYMED.TYMED_HGLOBAL), Format(_f.Contents, 0, TYMED.TYMED_ISTREAM),
            Format(_f.Preferred, -1, TYMED.TYMED_HGLOBAL)];
        public int QueryGetData(ref FORMATETC f)
        {
            if (f.ptd != IntPtr.Zero || f.dwAspect != DVASPECT.DVASPECT_CONTENT) return FormatError;
            if (f.cfFormat == _f.Contents)
            {
                if (f.lindex is not (0 or -1)) return IndexError;
                return f.tymed.HasFlag(TYMED.TYMED_ISTREAM) ? 0 : MediumError;
            }
            if (f.cfFormat != _f.Desc && f.cfFormat != _f.Preferred) return FormatError;
            return f.lindex != -1 ? IndexError : f.tymed.HasFlag(TYMED.TYMED_HGLOBAL) ? 0 : MediumError;
        }
        public void GetData(ref FORMATETC f, out STGMEDIUM result)
        {
            var code = QueryGetData(ref f);
            if (code != 0) throw Denied(code);
            if (f.cfFormat == _f.Desc)
                result = Buffer(_descriptor);
            else if (f.cfFormat == _f.Preferred)
                result = Buffer([1, 0, 0, 0]);
            else
            {
                if (Interlocked.Increment(ref _issued) > 3) throw Denied(AccessDenied);
                var stream = SHCreateMemStream(_data, (uint)_data.Length);
                if (stream == IntPtr.Zero) throw new OutOfMemoryException();
                result = new STGMEDIUM { tymed = TYMED.TYMED_ISTREAM, unionmember = stream };
            }
        }
        public void GetDataHere(ref FORMATETC f, ref STGMEDIUM dest)
        {
            if (QueryGetData(ref f) != 0 || f.cfFormat != _f.Contents
                || dest.tymed != TYMED.TYMED_ISTREAM || dest.unionmember == IntPtr.Zero || dest.pUnkForRelease is not null)
                throw Denied(MediumError);
            if (Interlocked.Increment(ref _issued) > 3) throw Denied(AccessDenied);
            var stream = (IStream)Marshal.GetObjectForIUnknown(dest.unionmember);
            var n = Marshal.AllocCoTaskMem(sizeof(int));
            try
            {
                Marshal.WriteInt32(n, 0);
                stream.Write(_data, _data.Length, n);
                if (Marshal.ReadInt32(n) != _data.Length) throw Denied(MediumError);
            }
            finally { Marshal.FreeCoTaskMem(n); }
        }
        public int GetCanonicalFormatEtc(ref FORMATETC f, out FORMATETC target)
        { target = f; target.ptd = IntPtr.Zero; return 0x00040130; }
        public void SetData(ref FORMATETC f, ref STGMEDIUM data, bool release)
        {
            if (f.cfFormat != _f.Performed && f.cfFormat != _f.Logical) throw Denied(NotImpl);
            if (f.ptd != IntPtr.Zero || f.lindex != -1 || f.dwAspect != DVASPECT.DVASPECT_CONTENT
                || f.tymed != TYMED.TYMED_HGLOBAL || data.tymed != TYMED.TYMED_HGLOBAL || GlobalSize(data.unionmember) < 4)
                throw Denied(MediumError);
            var pointer = GlobalLock(data.unionmember);
            if (pointer == IntPtr.Zero) throw Denied(MediumError);
            int effect;
            try { effect = Marshal.ReadInt32(pointer); }
            finally { GlobalUnlock(data.unionmember); }
            if (effect != 0 && effect != Copy) throw Denied(AccessDenied);
            if (release) ReleaseStgMedium(ref data);
        }
        public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
        {
            if (direction != DATADIR.DATADIR_GET) throw Denied(NotImpl);
            var array = Declared();
            Marshal.ThrowExceptionForHR(SHCreateStdEnumFmtEtc((uint)array.Length, array, out var result));
            return result;
        }
        public int DAdvise(ref FORMATETC f, ADVF flags, IAdviseSink sink, out int connection) { connection = 0; return unchecked((int)0x80040003); }
        public void DUnadvise(int connection) => throw Denied(NotImpl);
        public int EnumDAdvise(out IEnumSTATDATA? result) { result = null; return unchecked((int)0x80040003); }
    }

    private static STGMEDIUM Buffer(byte[] bytes)
    {
        var handle = GlobalAlloc(0x42, (nuint)bytes.Length); // MOVEABLE | ZEROINIT
        if (handle == IntPtr.Zero) throw new OutOfMemoryException();
        var ptr = GlobalLock(handle);
        if (ptr == IntPtr.Zero) { GlobalFree(handle); throw new OutOfMemoryException(); }
        try { Marshal.Copy(bytes, 0, ptr, bytes.Length); }
        finally { GlobalUnlock(handle); }
        return new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = handle };
    }

    // Exposes only native escape / release semantics, not product state.
    internal static bool ProbeDropSource()
    {
        var source = new CopySource();
        IntPtr pointer = Marshal.GetComInterfaceForObject(source, typeof(IShelfCopyDropSource));
        try { return pointer != IntPtr.Zero && source.QueryContinueDrag(false, 1) == 0
            && source.QueryContinueDrag(false, 0) == Drop && source.QueryContinueDrag(true, 1) == Cancel; }
        finally { Marshal.Release(pointer); }
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class CopySource : IShelfCopyDropSource
    {
        public int QueryContinueDrag(bool escape, uint keys) => escape ? Cancel : (keys & 1) == 0 ? Drop : 0;
        public int GiveFeedback(uint effect) => 0x00040102;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoData {
        public uint Attributes, CreatedLow, CreatedHigh, LastAccessLow, LastAccessHigh,
            LastWriteLow, LastWriteHigh, VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern uint GetDriveType(string root);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern SafeFileHandle CreateFile(string path,
        uint access, uint share, IntPtr sec, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, [Out] StringBuilder path, uint size, uint flags);
    [DllImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoData info);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name); // type IDs only; never reads clipboard
    [DllImport("kernel32")] private static extern IntPtr GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32")] private static extern IntPtr GlobalLock(IntPtr block);
    [DllImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalUnlock(IntPtr block);
    [DllImport("kernel32")] private static extern IntPtr GlobalFree(IntPtr block);
    [DllImport("kernel32")] private static extern nuint GlobalSize(IntPtr block);
    [DllImport("shlwapi")] private static extern IntPtr SHCreateMemStream(byte[] data, uint size);
    [DllImport("shell32")] private static extern int SHCreateStdEnumFmtEtc(uint count, FORMATETC[] formats, out IEnumFORMATETC result);
    [DllImport("ole32")] private static extern void ReleaseStgMedium(ref STGMEDIUM data);
    [DllImport("ole32")] private static extern int OleInitialize(IntPtr unused);
    [DllImport("ole32")] private static extern void OleUninitialize();
    [DllImport("ole32")] private static extern int DoDragDrop([MarshalAs(UnmanagedType.Interface)] NativeData data,
        [MarshalAs(UnmanagedType.Interface)] IShelfCopyDropSource source, uint allowed, out uint actual);
}

[ComVisible(true)]
[Guid("00000121-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShelfCopyDropSource
{
    [PreserveSig] int QueryContinueDrag([MarshalAs(UnmanagedType.Bool)] bool escape, uint keys);
    [PreserveSig] int GiveFeedback(uint effect);
}
