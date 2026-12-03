using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Qisland.Core;

namespace Qisland.App;

/// <summary>
/// 崩溃转储（minidump）：未处理异常把进程带走之前，把当时所有线程的栈和模块信息写到 %APPDATA%\Qisland\crashdumps。
/// 只存在本机，不上传、不外发；只留最近几份、总量封顶（见 <see cref="DumpRetention"/>）。
/// 写转储本身出任何错都吞掉，绝不影响后面的自动重启。原生层直接崩掉（托管处理链走不到）的情况它管不到，那种只能靠 WER 的 LocalDumps。
/// </summary>
internal static class CrashDumps
{
    private const int FatalKeep = 3, UiKeep = 1;
    private const long FatalMaxBytes = 300L << 20, UiMaxBytes = 120L << 20;
    private static int _writing;
    private static long _lastUiTick = -1;

    public static string Dir => Path.Combine(App.DataDir, "crashdumps");

    /// <summary>fatal：进程要没了，一定写。非 fatal（界面线程上被兜住的异常）：6 小时最多一份，别因为同一个问题反复写大文件。</summary>
    public static string? TryWrite(string reason, bool fatal = true)
    {
        if (Interlocked.Exchange(ref _writing, 1) == 1) return null;
        try
        {
            if (!fatal)
            {
                var now = Environment.TickCount64;
                if (_lastUiTick >= 0 && now - _lastUiTick < 6 * 3_600_000L) return null;
                _lastUiTick = now;
            }
            Directory.CreateDirectory(Dir);
            var prefix = fatal ? "qisland-crash" : "qisland-ui";
            var path = Path.Combine(Dir, $"{prefix}-{DateTime.Now:yyyyMMdd-HHmmss}-{DumpRetention.SafeReason(reason)}.dmp");
            bool ok;
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                ok = MiniDumpWriteDump(Process.GetCurrentProcess().Handle, (uint)Environment.ProcessId, fs.SafeFileHandle.DangerousGetHandle(),
                    Flags, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                fs.Flush();
            }
            var size = ok ? new FileInfo(path).Length : 0;
            if (!ok || size > (fatal ? FatalMaxBytes : UiMaxBytes)) { try { File.Delete(path); } catch { } App.Log(ok ? $"崩溃转储超过 {(fatal ? FatalMaxBytes : UiMaxBytes) >> 20} MB 上限，已丢弃" : $"崩溃转储没写成（错误码 {Marshal.GetLastWin32Error()}）"); return null; }
            DumpRetention.Prune(Dir, prefix + "-*.dmp", fatal ? FatalKeep : UiKeep, fatal ? FatalMaxBytes : UiMaxBytes);
            App.Log($"崩溃转储已写入 crashdumps\\{Path.GetFileName(path)}（{size / 1048576.0:0.0} MB，只存在本机，不会上传）");
            return path;
        }
        catch (Exception ex) { try { App.Log("崩溃转储: " + ex.GetType().Name + ": " + ex.Message); } catch { } return null; }
        finally { Interlocked.Exchange(ref _writing, 0); }
    }

    // 线程栈 + 模块 + 句柄 + 线程信息 + 间接引用内存（让托管栈更易读）；不含完整进程内存。
    private const uint Flags = 0x1 /*DataSegs*/ | 0x4 /*HandleData*/ | 0x20 /*UnloadedModules*/ | 0x40 /*IndirectlyReferencedMemory*/ | 0x100 /*ProcessThreadData*/ | 0x1000 /*ThreadInfo*/;

    [DllImport("dbghelp.dll", SetLastError = true)]
    private static extern bool MiniDumpWriteDump(IntPtr hProcess, uint processId, IntPtr hFile, uint dumpType, IntPtr exceptionParam, IntPtr userStreamParam, IntPtr callbackParam);
}