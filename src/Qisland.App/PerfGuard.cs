using System.Diagnostics;
using System.Runtime.InteropServices;
using Qisland.Core;

namespace Qisland.App;

/// <summary>
/// 性能护栏：岛自己每 5 秒看一眼自己的 CPU、句柄、线程（GetProcessTimes / GetProcessHandleCount，几微秒）
/// 以及系统提交余量（GlobalMemoryStatusEx），
/// 30 秒平均 CPU 超预算就降级——动画帧率降到 60、频谱条停跳、玻璃背景少截屏、歌词计时器放慢；
/// 回落到预算以下一分钟再恢复。系统提交余量过低时暂停新图片编码、立即释放可重建缓存并降低玻璃刷新频率，
/// 压力解除后分阶段恢复（避免抖动和频繁强 GC / 清工作集）。
/// </summary>
public sealed class PerfGuard
{
    /// <summary>超过这个（占整机 CPU 的百分比，30 秒平均）就降级。</summary>
    public const double Budget = 3.0;
    private const double RestoreBelow = 1.2;
    /// <summary>私有内存目标：超过就（最多 10 分钟一次）丢掉收起状态下用不到的缓存并回收。</summary>
    public const double MemoryTargetMb = 180;
    private static double _memTrigger;
    public static event Action? MemoryPressure;
    public static event Action? MemoryStateChanged;
    private long _lastMemTrim = -1;

    private static readonly MemoryPressureController MemoryController = new();
    public static bool LowMemory => MemoryController.LowMemory;
    public static int MemoryStage => MemoryController.Stage;
    public static bool PauseHeavyTasks => MemoryController.PauseHeavyTasks;
    public static MemoryStatusSnapshot LastMemoryStatus { get; private set; } = new(0, 0, 0, IsValid: false);

    /// <summary>测试注入：替代 GlobalMemoryStatusEx 返回假内存快照。</summary>
    internal static Func<MemoryStatusSnapshot>? MemoryStatusProviderForTest { get; set; }
    /// <summary>测试注入：强制低内存信号（true=低压，false=不强制，null=按快照判定）。</summary>
    internal static bool? InjectedLowMemorySignal { get; set; }
    /// <summary>由 IslandWindow 提供实时剪贴板图像编码计数与 PNG 缓存字节数。</summary>
    internal static Func<(int Encoding, int Pending, long PngBytes)>? ImageTaskStatsProvider { get; set; }

    internal static void UnregisterImageTaskStats(Func<(int Encoding, int Pending, long PngBytes)> provider)
    {
        var cur = ImageTaskStatsProvider;
        if (cur != null && ReferenceEquals(cur.Target, provider.Target) && cur.Method == provider.Method)
            ImageTaskStatsProvider = null;
    }

    public static bool Degraded { get; private set; }
    private static long _benchUntil;
    /// <summary>测速期间（本机调试接口触发）：先恢复全部效果，这段时间里不因为测速本身的 CPU 降级。</summary>
    public static void Bench(int seconds)
    {
        _benchUntil = Environment.TickCount64 + seconds * 1000L;
        if (Degraded) { Degraded = false; App.Log("性能护栏: 测速中，暂不降级"); Changed?.Invoke(); }
    }
    public static event Action? Changed;
    /// <summary>动画该用的帧率：降级时最多 60。</summary>
    public static int Hz => Degraded ? Math.Min(60, App.Hz) : App.Hz;
    public static PerfGuard? Current { get; private set; }

    public static int GlassMinIntervalMs(bool slow, bool cpuDegraded, int normalMs) =>
        MemoryController.GlassMinIntervalMs(slow, cpuDegraded, normalMs);

    public static void ResetMemoryPressureForTest()
    {
        MemoryController.Reset();
        LastMemoryStatus = new(0, 0, 0, IsValid: false);
        MemoryStatusProviderForTest = null;
        InjectedLowMemorySignal = null;
    }

    /// <summary>评估一次系统提交余量（可被定时采样或测试直接调用）。</summary>
    public static MemoryPressureController.Transition EvaluateMemoryPressure()
    {
        var snap = MemoryStatusProviderForTest?.Invoke() ?? QuerySystemMemory();
        LastMemoryStatus = snap;
        var transition = MemoryController.Evaluate(snap, injectedLowSignal: InjectedLowMemorySignal == true);
        if (transition.Changed)
        {
            App.Log($"性能护栏: 内存压力阶段 {transition.PreviousStage} → {transition.CurrentStage}（{transition.Reason}）");
            MemoryStateChanged?.Invoke();
        }
        if (transition.ShouldReleaseCaches)
        {
            MemoryPressure?.Invoke();
        }
        return transition;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
    [DllImport("kernel32.dll")] private static extern bool GetProcessHandleCount(IntPtr h, out uint count);

    private static MemoryStatusSnapshot QuerySystemMemory()
    {
        try
        {
            var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (!GlobalMemoryStatusEx(ref ms)) return new(0, 0, 0, IsValid: false);
            return new MemoryStatusSnapshot(
                CommitAvailMb: ms.ullAvailPageFile / 1048576.0,
                CommitLimitMb: ms.ullTotalPageFile / 1048576.0,
                MemoryLoadPercent: (int)ms.dwMemoryLoad,
                IsValid: true);
        }
        catch { return new(0, 0, 0, IsValid: false); }
    }

    private readonly Process _p = Process.GetCurrentProcess();
    private readonly List<double> _samples = [];
    private TimeSpan _lastCpu;
    private long _lastTick;
    private int _n, _calm;
    public double Cpu { get; private set; }
    public double Avg30 { get; private set; }
    public double Peak { get; private set; }
    public int Threads { get; private set; }
    public int Handles { get; private set; }
    public double PrivateMb { get; private set; }

    public PerfGuard() { Current = this; _lastCpu = _p.TotalProcessorTime; _lastTick = Environment.TickCount64; }

    public void Sample()
    {
        var now = Environment.TickCount64;
        var cpu = _p.TotalProcessorTime;
        var wall = now - _lastTick;
        if (wall < 500) return;
        Cpu = (cpu - _lastCpu).TotalMilliseconds / wall / Environment.ProcessorCount * 100;
        _lastCpu = cpu; _lastTick = now;
        _samples.Add(Cpu);
        if (_samples.Count > 12) _samples.RemoveAt(0);
        Avg30 = _samples.TakeLast(6).Average();
        Peak = Math.Max(Peak, Cpu);
        if (GetProcessHandleCount(_p.Handle, out var hc)) Handles = (int)hc;
        _n++;
        if (_n % 12 == 1)   // 线程数要拍系统快照，一分钟一次就够
        {
            _p.Refresh();
            Threads = _p.Threads.Count;
            PrivateMb = _p.PrivateMemorySize64 / 1048576.0;
        }

        // 每 5 秒检查一次系统提交余量，不等待 10 分钟冷却。
        var memTrans = EvaluateMemoryPressure();

        if (!Degraded && _n > 12 && _samples.Count >= 6 && Avg30 > Budget && now > _benchUntil)   // 启动后第一分钟（加载、首帧）不算
        {
            Degraded = true; _calm = 0;
            App.Log($"性能护栏: 30 秒平均 CPU {Avg30:0.0}% 超过 {Budget}% → 降级（60 fps、频谱静止、玻璃少截屏）");
            Changed?.Invoke();
        }
        else if (Degraded)
        {
            _calm = Cpu < RestoreBelow ? _calm + 1 : 0;
            if (_calm >= 12)
            {
                Degraded = false;
                App.Log($"性能护栏: CPU 回落到 {Avg30:0.0}% → 恢复全部效果");
                Changed?.Invoke();
            }
        }
        if (!memTrans.ShouldReleaseCaches && _n % 12 == 1 && PrivateMb > Math.Max(MemoryTargetMb, _memTrigger) && (_lastMemTrim < 0 || now - _lastMemTrim > 10 * 60_000))
        {
            _lastMemTrim = now;
            // 回收一次压不下去的部分（系统合成、运行时本身）是常驻的：下一次要再涨 60 MB 才再回收，
            // 不再每 10 分钟丢一遍页面缓存、又重建一遍
            _memTrigger = PrivateMb + 60;
            App.Log($"性能护栏: 私有内存 {PrivateMb:0} MB 超过 {MemoryTargetMb} MB 目标 → 丢掉页面缓存并回收一次");
            MemoryPressure?.Invoke();
            App.TrimSoon();
        }
        if (Threads > 120 || Handles > 4000) { if (_n % 60 == 1) App.Log($"性能护栏: 线程 {Threads} / 句柄 {Handles} 偏多，可能有泄漏"); }
        if (_n % 120 == 0) { App.Log($"perf: CPU 30s 平均 {Avg30:0.00}%，峰值 {Peak:0.0}%，线程 {Threads}，句柄 {Handles}，私有内存 {PrivateMb:0} MB，提交余量 {LastMemoryStatus.CommitAvailMb:0} MB{(Degraded ? "（CPU降级）" : "")}{(LowMemory ? "（低内存）" : "")}"); Peak = 0; }
    }

    public string Json()
    {
        var (ws, pws, _) = Native.MemoryMb();   // 调试接口才读，不进 5 秒一次的采样
        var (encoding, pending, pngBytes) = ImageTaskStatsProvider?.Invoke() ?? (0, 0, 0);
        var mem = LastMemoryStatus.IsValid ? LastMemoryStatus : QuerySystemMemory();
        return $"{{\"ok\":true,\"cpu\":{Cpu:0.00},\"cpu_avg30\":{Avg30:0.00},\"threads\":{Threads},\"handles\":{Handles},\"private_mb\":{PrivateMb:0.0},\"ws_mb\":{ws:0.0},\"private_ws_mb\":{pws:0.0},\"gc_committed_mb\":{GC.GetGCMemoryInfo().TotalCommittedBytes / 1048576.0:0.0},\"commit_avail_mb\":{mem.CommitAvailMb:0.0},\"commit_limit_mb\":{mem.CommitLimitMb:0.0},\"memory_load_pct\":{mem.MemoryLoadPercent},\"low_memory\":{(LowMemory ? "true" : "false")},\"pressure_stage\":{MemoryStage},\"clip_encoding_count\":{encoding},\"clip_pending_count\":{pending},\"clip_png_bytes\":{pngBytes},\"degraded\":{(Degraded ? "true" : "false")},\"budget\":{Budget},\"memory_target_mb\":{MemoryTargetMb},\"events\":{Counters.Json()}}}";
    }
}
