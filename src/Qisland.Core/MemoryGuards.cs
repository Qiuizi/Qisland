using System.Buffers.Binary;
using System.Net.Http;

namespace Qisland.Core;

/// <summary>系统内存提交余量快照（MiB）。</summary>
public readonly record struct MemoryStatusSnapshot(
    double CommitAvailMb,
    double CommitLimitMb,
    int MemoryLoadPercent,
    bool IsValid = true)
{
    public double CommitAvailRatio => CommitLimitMb > 0 ? Math.Clamp(CommitAvailMb / CommitLimitMb, 0, 1) : 1;
}

/// <summary>
/// 内存压力分阶段控制：
/// Stage 0 = 正常；
/// Stage 1 = 恢复过渡（暂停新增重任务仍保持或玻璃降频过渡，避免反复抖动）；
/// Stage 2 = 高压（暂停新图片编码、触发可重建缓存释放、显著降低玻璃刷新频率）。
/// 纯状态机，便于注入低内存信号隔离测试。
/// </summary>
public sealed class MemoryPressureController
{
    public const double DefaultLowCommitAvailMb = 512.0;
    public const double DefaultLowCommitRatio = 0.08;
    public const double DefaultRecoverCommitAvailMb = 768.0;
    public const double DefaultRecoverCommitRatio = 0.12;
    public const int DefaultRecoverSamples = 2;

    public int Stage { get; private set; }
    public bool LowMemory => Stage >= 2;
    public bool PauseHeavyTasks => Stage >= 1;
    public string LastReason { get; private set; } = "";
    private int _calmCount;

    public readonly record struct Transition(int PreviousStage, int CurrentStage, bool ShouldReleaseCaches, string Reason)
    {
        public bool Changed => PreviousStage != CurrentStage;
    }

    public static bool IsLow(MemoryStatusSnapshot s,
        double lowAvailMb = DefaultLowCommitAvailMb,
        double lowRatio = DefaultLowCommitRatio)
    {
        if (!s.IsValid || s.CommitLimitMb <= 0) return false;
        return s.CommitAvailMb <= lowAvailMb || s.CommitAvailRatio <= lowRatio;
    }

    public static bool IsRecovered(MemoryStatusSnapshot s,
        double recoverAvailMb = DefaultRecoverCommitAvailMb,
        double recoverRatio = DefaultRecoverCommitRatio)
    {
        if (!s.IsValid || s.CommitLimitMb <= 0) return true;
        return s.CommitAvailMb >= recoverAvailMb && s.CommitAvailRatio >= recoverRatio;
    }

    /// <summary>喂入一次内存快照（含可选注入信号），返回阶段变化与是否需要立刻释放可重建缓存。</summary>
    public Transition Evaluate(MemoryStatusSnapshot snapshot, bool injectedLowSignal = false,
        int recoverSamples = DefaultRecoverSamples)
    {
        var prev = Stage;
        var low = injectedLowSignal || IsLow(snapshot);
        if (low)
        {
            _calmCount = 0;
            Stage = 2;
            LastReason = injectedLowSignal
                ? "injected-low-memory"
                : $"commit-avail={snapshot.CommitAvailMb:0}MB/{snapshot.CommitLimitMb:0}MB ({snapshot.CommitAvailRatio * 100:0.0}%)";
            // 进入高压（或信号持续在高压）时：从 <2 跃迁到 2 必须立刻触发缓存清理。
            return new Transition(prev, Stage, ShouldReleaseCaches: prev < 2, LastReason);
        }

        if (Stage == 0)
        {
            _calmCount = 0;
            return new Transition(0, 0, ShouldReleaseCaches: false, "");
        }

        if (!IsRecovered(snapshot))
        {
            _calmCount = 0;
            return new Transition(prev, Stage, ShouldReleaseCaches: false, LastReason);
        }

        _calmCount++;
        if (Stage == 2 && _calmCount >= 1)
        {
            // 第一阶段恢复：解除高压标记，保留玻璃降频与重任务暂停，避免抖动。
            Stage = 1;
            _calmCount = 0;
            LastReason = "recovering-stage-1";
            return new Transition(prev, Stage, ShouldReleaseCaches: false, LastReason);
        }

        if (Stage == 1 && _calmCount >= Math.Max(1, recoverSamples))
        {
            Stage = 0;
            _calmCount = 0;
            LastReason = "";
            return new Transition(prev, Stage, ShouldReleaseCaches: false, "recovered");
        }

        return new Transition(prev, Stage, ShouldReleaseCaches: false, LastReason);
    }

    /// <summary>玻璃背景最小截屏间隔（ms），随压力阶段降低刷新频率。</summary>
    public int GlassMinIntervalMs(bool slow, bool cpuDegraded, int normalMs)
    {
        if (Stage >= 2) return 1000;
        if (Stage == 1) return Math.Max(normalMs, 400);
        if (slow) return cpuDegraded ? 1000 : 240;
        if (cpuDegraded) return 200;
        return normalMs;
    }

    public void Reset()
    {
        Stage = 0;
        _calmCount = 0;
        LastReason = "";
    }
}

/// <summary>剪贴板图像预检与限制常量。</summary>
public static class ClipImageBudget
{
    public const int MaxClipImages = 3;
    public const long MaxClipPixels = 16_000_000L;
    public const long MaxPngCacheBytes = 64L * 1024 * 1024;
    public const long MaxCoverBytes = 8L * 1024 * 1024;
    /// <summary>未压缩 DIB/位图的安全预检上限（16M × 4B + 1 MiB 头部余量）。</summary>
    public const long MaxRawBitmapBytes = MaxClipPixels * 4 + 1024 * 1024;
    /// <summary>压缩 PNG 流的安全预检上限（与总缓存预算对齐）。</summary>
    public const long MaxPrecheckPngBytes = MaxPngCacheBytes;

    public readonly record struct PrecheckResult(bool Allowed, int Width, int Height, string Reason);

    public static PrecheckResult CheckDimensions(int width, int height, long maxPixels = MaxClipPixels)
    {
        if (width <= 0 || height <= 0)
            return new PrecheckResult(false, width, height, "invalid-dimensions");
        long pixels = (long)width * height;
        if (pixels > maxPixels)
            return new PrecheckResult(false, width, height, "pixels-exceeded");
        return new PrecheckResult(true, width, height, "");
    }

    /// <summary>仅读取 DIB/DIBV5 头部进行像素和字节数预检，避免整图解码。</summary>
    public static PrecheckResult PrecheckDib(ReadOnlySpan<byte> header, long streamLength, long maxPixels = MaxClipPixels)
    {
        if (streamLength <= 0 || streamLength > MaxRawBitmapBytes)
            return new PrecheckResult(false, 0, 0, streamLength <= 0 ? "empty-dib" : "dib-bytes-exceeded");
        if (header.Length < 40)
            return new PrecheckResult(false, 0, 0, "dib-header-too-short");
        uint biSize = BinaryPrimitives.ReadUInt32LittleEndian(header[..4]);
        if (biSize < 40 || biSize > streamLength)
            return new PrecheckResult(false, 0, 0, "dib-header-invalid");
        int w = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(4, 4));
        int hRaw = BinaryPrimitives.ReadInt32LittleEndian(header.Slice(8, 4));
        if (hRaw == int.MinValue)
            return new PrecheckResult(false, w, 0, "invalid-height");
        int h = Math.Abs(hRaw);
        var dim = CheckDimensions(w, h, maxPixels);
        if (!dim.Allowed) return dim;
        ushort bpp = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(14, 2));
        if (bpp is not (1 or 4 or 8 or 16 or 24 or 32))
            return new PrecheckResult(false, w, h, "dib-bpp-unsupported");
        uint compression = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(16, 4));
        uint biSizeImage = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(20, 4));
        // BI_RGB(0) / BI_BITFIELDS(3) 时检查声明像素是否超过预算，且实际流长度必须覆盖头部+像素数据（拒绝截断 DIB）。
        if (compression is 0 or 3)
        {
            long rowBytes = (((long)w * bpp + 31) / 32) * 4;
            long expectedPixelsBytes = rowBytes * h;
            if (expectedPixelsBytes > MaxRawBitmapBytes)
                return new PrecheckResult(false, w, h, "dib-expanded-bytes-exceeded");
            if (streamLength < (long)biSize + expectedPixelsBytes)
                return new PrecheckResult(false, w, h, "dib-truncated");
        }
        else if (biSizeImage > 0 && streamLength < (long)biSize + biSizeImage)
        {
            return new PrecheckResult(false, w, h, "dib-truncated");
        }
        return new PrecheckResult(true, w, h, "");
    }

    /// <summary>仅读取 PNG IHDR 头部（前 24 字节）进行像素和流长度预检。</summary>
    public static PrecheckResult PrecheckPng(ReadOnlySpan<byte> header, long streamLength, long maxPixels = MaxClipPixels)
    {
        if (streamLength <= 0 || streamLength > MaxPrecheckPngBytes)
            return new PrecheckResult(false, 0, 0, streamLength <= 0 ? "empty-png" : "png-bytes-exceeded");
        ReadOnlySpan<byte> sig = [137, 80, 78, 71, 13, 10, 26, 10];
        if (header.Length < 24 || !header[..8].SequenceEqual(sig))
            return new PrecheckResult(false, 0, 0, "png-header-invalid");
        if (header[12] != 'I' || header[13] != 'H' || header[14] != 'D' || header[15] != 'R')
            return new PrecheckResult(false, 0, 0, "png-ihdr-missing");
        uint w = BinaryPrimitives.ReadUInt32BigEndian(header.Slice(16, 4));
        uint h = BinaryPrimitives.ReadUInt32BigEndian(header.Slice(20, 4));
        if (w == 0 || h == 0 || w > int.MaxValue || h > int.MaxValue)
            return new PrecheckResult(false, 0, 0, "png-dimensions-invalid");
        return CheckDimensions((int)w, (int)h, maxPixels);
    }

    /// <summary>若无法安全预检 BMP/DIB/PNG，返回 false 以跳过历史记录（保留系统剪贴板）。</summary>
    public static bool CanSafelyPrecheck(bool hasDibHeader, bool hasPngHeader) => hasDibHeader || hasPngHeader;
}

/// <summary>超过上限时立即中止写入的内存流，用于限制 PNG 编码峰值。</summary>
public sealed class BoundedWriteStream : Stream
{
    private readonly MemoryStream _inner = new();
    public long MaxBytes { get; }
    public bool Exceeded { get; private set; }

    public BoundedWriteStream(long maxBytes)
    {
        if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        MaxBytes = maxBytes;
    }

    public override bool CanRead => false;
    public override bool CanSeek => true;
    public override bool CanWrite => true;
    public override long Length => _inner.Length;
    public override long Position { get => _inner.Position; set => _inner.Position = value; }

    public override void Flush() => _inner.Flush();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void SetLength(long value)
    {
        if (value > MaxBytes)
        {
            Exceeded = true;
            throw new IOException($"Stream exceeded limit of {MaxBytes} bytes.");
        }
        _inner.SetLength(value);
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        long targetPos = _inner.Position + count;
        if (targetPos > MaxBytes)
        {
            Exceeded = true;
            throw new IOException($"Stream exceeded limit of {MaxBytes} bytes.");
        }
        _inner.Write(buffer, offset, count);
    }

    public byte[]? ToBoundedArray() => Exceeded || _inner.Length > MaxBytes ? null : _inner.ToArray();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _inner.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>本地流和 HTTP 响应的限量读取器（默认单份上限 8 MiB，超限返回 null）。</summary>
public static class BoundedStreamReader
{
    public static async Task<byte[]?> ReadStreamAsync(Stream stream, long maxBytes, long knownLength = -1,
        CancellationToken ct = default)
    {
        if (maxBytes <= 0) return null;
        if (knownLength > maxBytes) return null;
        var initial = knownLength is > 0 and <= 65536 ? (int)knownLength : 8192;
        using var ms = new MemoryStream(initial);
        var buf = new byte[Math.Min(65536, maxBytes)];
        long total = 0;
        while (true)
        {
            int toRead = (int)Math.Min(buf.Length, maxBytes - total + 1);
            int n = await stream.ReadAsync(buf.AsMemory(0, toRead), ct).ConfigureAwait(false);
            if (n <= 0) break;
            total += n;
            if (total > maxBytes) return null;
            ms.Write(buf, 0, n);
        }
        return ms.Length == 0 ? null : ms.ToArray();
    }

    public static async Task<byte[]?> ReadHttpAsync(HttpClient client, string url, long maxBytes,
        CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        long known = resp.Content.Headers.ContentLength ?? -1;
        if (known > maxBytes) return null;
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await ReadStreamAsync(stream, maxBytes, known, ct).ConfigureAwait(false);
    }
}

/// <summary>
/// 剪贴板图像编码有界队列：最多 1 个编码中、1 个等待中（等待项只保留最新）。
/// 同时跟踪 PNG 缓存总字节预算（默认 64 MiB）以及低内存暂停开关。
/// 线程安全，纯逻辑可独立隔离测试。
/// </summary>
public sealed class ClipEncodeQueue
{
    public readonly record struct EnqueueResult(bool Accepted, long? SupersededId, bool StartNow, string Reason);
    public readonly record struct CompleteResult(bool Store, long TotalBytes, long? NextId);

    private readonly object _gate = new();
    private readonly long _maxCacheBytes;
    private readonly Dictionary<long, long> _storedBytes = new();
    private readonly LinkedList<long> _storedOrder = new();
    private readonly HashSet<long> _liveIds = new();
    private long _nextSeq;
    private long? _inFlightId;
    private long? _pendingId;
    private long _totalBytes;

    public ClipEncodeQueue(long maxCacheBytes = ClipImageBudget.MaxPngCacheBytes)
    {
        _maxCacheBytes = maxCacheBytes;
    }

    public int InFlightCount { get { lock (_gate) return _inFlightId.HasValue ? 1 : 0; } }
    public int PendingCount { get { lock (_gate) return _pendingId.HasValue ? 1 : 0; } }
    public long TotalPngBytes { get { lock (_gate) return _totalBytes; } }
    public long MaxCacheBytes => _maxCacheBytes;

    public long AllocateId()
    {
        lock (_gate) return ++_nextSeq;
    }

    public EnqueueResult Enqueue(long id, bool paused)
    {
        lock (_gate)
        {
            if (paused) return new EnqueueResult(false, null, false, "low-memory-paused");
            _liveIds.Add(id);
            if (!_inFlightId.HasValue)
            {
                _inFlightId = id;
                return new EnqueueResult(true, null, StartNow: true, "");
            }
            long? superseded = _pendingId;
            if (superseded.HasValue) _liveIds.Remove(superseded.Value);
            _pendingId = id;
            return new EnqueueResult(true, superseded, StartNow: false, "");
        }
    }

    /// <summary>尝试启动下一个等待项；若处于暂停状态则取消等待项并返回其 ID。</summary>
    public CompleteResult Complete(long id, long byteLength, bool paused, out long? cancelledPendingId) =>
        Complete(id, byteLength, paused, out cancelledPendingId, out _);

    /// <summary>提交前强制执行总字节预算（FIFO 淘汰旧项），确保返回时 TotalPngBytes 永不超限。</summary>
    public CompleteResult Complete(long id, long byteLength, bool paused, out long? cancelledPendingId, out long[] evictedIds)
    {
        lock (_gate)
        {
            cancelledPendingId = null;
            List<long>? evicted = null;
            bool isCurrentInFlight = _inFlightId == id;
            if (isCurrentInFlight) _inFlightId = null;

            bool accept = !paused && byteLength > 0 && byteLength <= _maxCacheBytes && _liveIds.Contains(id)
                          && !_storedBytes.ContainsKey(id);
            if (accept)
            {
                // 提交前同步淘汰最旧已存项，确保 TotalPngBytes + byteLength <= _maxCacheBytes。
                while (_totalBytes + byteLength > _maxCacheBytes && _storedOrder.First != null)
                {
                    var oldest = _storedOrder.First.Value;
                    _storedOrder.RemoveFirst();
                    if (_storedBytes.Remove(oldest, out var oldBytes))
                    {
                        _totalBytes = Math.Max(0, _totalBytes - oldBytes);
                        _liveIds.Remove(oldest);
                        (evicted ??= new List<long>()).Add(oldest);
                    }
                }
                if (_totalBytes + byteLength <= _maxCacheBytes)
                {
                    _storedBytes[id] = byteLength;
                    _storedOrder.AddLast(id);
                    _totalBytes += byteLength;
                }
                else
                {
                    accept = false;
                    _liveIds.Remove(id);
                }
            }
            else
            {
                _liveIds.Remove(id);
            }

            long? next = null;
            if (!isCurrentInFlight && _inFlightId.HasValue)
            {
                // Stale completion; don't disturb active item.
            }
            else if (_pendingId.HasValue)
            {
                var candidate = _pendingId.Value;
                _pendingId = null;
                if (paused || !_liveIds.Contains(candidate))
                {
                    cancelledPendingId = candidate;
                    _liveIds.Remove(candidate);
                }
                else
                {
                    next = candidate;
                    _inFlightId = next;
                }
            }
            evictedIds = evicted?.ToArray() ?? [];
            return new CompleteResult(accept, _totalBytes, next);
        }
    }

    /// <summary>当已提升的在途项在启动线程前被删除/清空时释放槽位，并立即尝试提升下一等待项（防止丢失唤醒）。</summary>
    public long? ReleaseInFlight(long id) => ReleaseInFlight(id, paused: false, out _);

    /// <summary>释放指定在途槽位；若存在存活等待项且未暂停，则原子提升为在途并返回其 ID。</summary>
    public long? ReleaseInFlight(long id, bool paused, out long? cancelledPendingId)
    {
        lock (_gate)
        {
            cancelledPendingId = null;
            if (_inFlightId != id) return null;
            _inFlightId = null;
            if (!_pendingId.HasValue) return null;
            var candidate = _pendingId.Value;
            _pendingId = null;
            if (paused || !_liveIds.Contains(candidate))
            {
                cancelledPendingId = candidate;
                _liveIds.Remove(candidate);
                return null;
            }
            _inFlightId = candidate;
            return candidate;
        }
    }

    /// <summary>在完成或显式驱逐时释放字节记账，防止迟到结果复活。</summary>
    public void Remove(long id)
    {
        lock (_gate)
        {
            _liveIds.Remove(id);
            if (_pendingId == id) _pendingId = null;
            if (_storedBytes.Remove(id, out var bytes))
            {
                _storedOrder.Remove(id);
                _totalBytes = Math.Max(0, _totalBytes - bytes);
            }
        }
    }

    /// <summary>清空全部历史项记账；在途任务完成后将因不在 _liveIds 中而被自动丢弃。</summary>
    public long[] ClearAll()
    {
        lock (_gate)
        {
            var ids = _liveIds.ToArray();
            _liveIds.Clear();
            _pendingId = null;
            _storedBytes.Clear();
            _storedOrder.Clear();
            _totalBytes = 0;
            return ids;
        }
    }

    /// <summary>检查若再写入 neededBytes 是否超出总预算，并返回应先释放的字节数。</summary>
    public long BytesToEvictFor(long neededBytes)
    {
        lock (_gate)
        {
            long excess = _totalBytes + neededBytes - _maxCacheBytes;
            return excess > 0 ? excess : 0;
        }
    }

    public bool IsLive(long id)
    {
        lock (_gate) return _liveIds.Contains(id);
    }
}
