using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Threading;

namespace Qisland.App;

/// <summary>
/// 真·透明玻璃的底板。系统亚克力在这台 Win11 上不跟窗口区域走（会糊满整块方形窗口），
/// 所以自己做：把岛自己从截屏里排除（WDA_EXCLUDEFROMCAPTURE），每 50 ms 截岛背后那一小块屏幕，
/// 截的时候顺手缩到 1/4（StretchBlt HALFTONE），在 CPU 上对这张小图做三遍盒式模糊 + 提饱和，
/// 再由 GPU 双线性放大回去——放大本身又是一层柔化，所以看起来像大半径高斯模糊。
/// 形状由外层 Canvas 的 Clip（就是胶囊的几何）决定，弹簧每帧都跟着走，不需要每帧改窗口区域。
/// </summary>
public sealed class GlassBackdrop : IDisposable
{
    private const int Down = 4;
    private readonly Window _win;
    private readonly Func<Rect?> _area;
    private readonly Image _img = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly DispatcherTimer _timer;
    private WriteableBitmap? _wb;
    private IntPtr _memDc, _dib, _bits, _old;
    private int _bw, _bh;
    private byte[] _buf = [], _tmp = [];
    private bool _on;

    public Canvas Host { get; } = new() { IsHitTestVisible = false };
    /// <summary>岛整体被平移（全屏自动隐藏的滑出）时，截屏位置要跟着挪。</summary>
    public Func<double> ShiftY { get; set; } = () => 0;
    /// <summary>岛正在变形时为 true：这时背后的画面基本不变，不必每 50 ms 截一次屏（截屏会和动画抢 UI 线程）。</summary>
    public Func<bool> Animating { get; set; } = () => false;
    private Rect _lastArea;
    private long _lastCap, _slowLogged;

    public GlassBackdrop(Window win, Func<Rect?> area, double width, double height)
    {
        _win = win; _area = area;
        Host.Width = width; Host.Height = height;
        Host.Children.Add(_img);
        RenderOptions.SetBitmapScalingMode(_img, BitmapScalingMode.Linear);
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += (_, _) => Capture();
        Host.Visibility = Visibility.Collapsed;
    }

    public void Enable(IntPtr hwnd, bool on)
    {
        if (_closed || on == _on) return;
        _on = on;
        Interlocked.Increment(ref _generation);
        // 把自己排除在截屏之外，否则会截到自己、越叠越糊。副作用：录屏/截图里看不到岛（只在玻璃主题下）。
        SetWindowDisplayAffinity(hwnd, on || KeepExcluded ? 0x11u : 0u);
        Host.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on) { Capture(); _timer.Start(); }
        else StopCapture(closing: false);
    }

    public void Dispose()
    {
        if (_closed) return;
        _on = false;
        Interlocked.Increment(ref _generation);
        StopCapture(closing: true);
    }

    private void StopCapture(bool closing)
    {
        _timer.Stop();
        _img.Source = null;
        _wb = null;
        lock (_gate)
        {
            _closed = closing;
            _req = _readyReq = null;
            _ready = _spare = null;
            // Never join a capture waiting on DWM from the UI thread.
            if (_worker != null) _kick.Set();
            else if (closing) _kick.Dispose();
        }
    }

    private void Capture()
    {
        if (!_on) return;
        var area = _area();
        if (area is not { } a || a.Width < 4 || a.Height < 4) return;
        // 变形动画期间，只要上一张截图还盖得住岛的最终范围就沿用它（省电，轻薄本上尤其明显）；
        // 范围变大（展开）时必须先补一张够大的，否则新长出来的部分是空的。
        // 但最多沿用 150 ms：鼠标在展开的岛上移动、翻页时也会触发动画，如果一直沿用，
        // 背后切了窗口、滚了页面，玻璃里还是展开那一刻的旧画面，看起来就像影子错了位。
        if (Perf.NoGlassAnim && Animating() && _wb != null) return;
        if (Animating() && _wb != null && Covers(_lastArea, a) && Environment.TickCount64 - _lastCap < 150) return;
        // 收起静止时不必 20 fps 盯着背后：降到约 4 fps，背后真变了也只晚 1/4 秒，CPU 省下大半
        // 低内存或恢复过渡期间进一步降低刷新频率，减轻 DWM / 位图分配压力
        var slow = !Animating() && Slow();
        var minInterval = PerfGuard.GlassMinIntervalMs(slow, PerfGuard.Degraded, 50);
        if (minInterval > 50 && _wb != null && Covers(_lastArea, a) && Environment.TickCount64 - _lastCap < minInterval) return;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(_win).Handle;
        if (!Native.GetWindowRect(hwnd, out var wr)) return;
        var s = VisualTreeHelper.GetDpi(_win).DpiScaleX;
        int sx = wr.Left + (int)Math.Floor(a.X * s), sy = wr.Top + (int)Math.Floor((a.Y + ShiftY()) * s);
        int sw = (int)Math.Ceiling(a.Width * s), sh = (int)Math.Ceiling(a.Height * s);
        _lastArea = a; _lastCap = Environment.TickCount64;
        IslandWindow.Stats.Count("cap");
        // 截屏 + 模糊放到后台线程：GDI 读屏要等 DWM，在 UI 线程上做会直接吃掉动画帧。
        lock (_gate) _req = new Req(sx, sy, sw, sh, a, s, _generation, Theme.BlurStrength);
        EnsureWorker();
        _kick.Set();
    }

    private sealed record Req(int Sx, int Sy, int Sw, int Sh, Rect A, double S, int Generation, float Blur);
    private readonly object _gate = new();
    private readonly AutoResetEvent _kick = new(false);
    private Req? _req;
    private Thread? _worker;
    private byte[]? _ready, _spare;
    private int _readyW, _readyH;
    private Req? _readyReq;
    private byte[]? _prev;
    private Req? _prevReq;
    private int _generation;
    private volatile bool _closed;
    private int _applyQueued;

    private void EnsureWorker()
    {
        if (_worker != null) return;
        _worker = new Thread(() =>
        {
            try { WorkerLoop(); }
            finally { ReleaseCaptureBuffers(); _kick.Dispose(); }
        }) { IsBackground = true, Name = "Qisland glass", Priority = ThreadPriority.BelowNormal };
        _worker.Start();
    }

    private void WorkerLoop()
    {
        while (true)
        {
            _kick.WaitOne();
            Req? r;
            lock (_gate)
            {
                if (_closed) return;
                r = _req;
                _req = null;
            }
            if (r == null) { ReleaseCaptureBuffers(); continue; }
            var sw0 = System.Diagnostics.Stopwatch.StartNew();
            try { CaptureCore(r); }
            catch (Exception ex) { App.Log("glass: " + ex.Message); }
            var ms = sw0.Elapsed.TotalMilliseconds;
            var now = Environment.TickCount64;
            if (ms > 12 && now - _slowLogged > 60000) { _slowLogged = now; App.Log($"glass capture {ms:0.0} ms（后台线程）"); }
        }
    }

    private static bool Covers(Rect big, Rect a) =>
        a.Left >= big.Left - 0.5 && a.Top >= big.Top - 0.5 && a.Right <= big.Right + 0.5 && a.Bottom <= big.Bottom + 0.5;

    /// <summary>岛的目标尺寸刚变：立刻按新范围补一张背景，赶在动画前几帧之内。</summary>
    /// <summary>测速对照：临时撤掉 / 恢复「截图时排除本窗口」。</summary>
    public void Affinity(bool on) { var h = new System.Windows.Interop.WindowInteropHelper(_win).Handle; SetWindowDisplayAffinity(h, (on && _on) || KeepExcluded ? 0x11u : 0u); }

    /// <summary>用户打开了「截图录屏时隐藏」：关掉截屏模糊时也别把排除撤掉。</summary>
    public static bool KeepExcluded { get; set; }

    public void Refresh() { _lastCap = 0; Capture(); }

    /// <summary>释放可重建的玻璃缓存字节（不阻塞 UI 线程，不影响当前显示）。</summary>
    public void TrimCache()
    {
        lock (_gate)
        {
            _ready = _spare = null;
            _readyReq = null;
            if (_worker != null && _req == null) _kick.Set();
        }
    }

    /// <summary>岛收起且没在动时返回 true，截屏降频。</summary>
    public Func<bool> Slow { get; set; } = () => false;

    // 后台线程：截屏、缩小、模糊，结果交给 UI 线程只做一次 WritePixels（约 60 KB，很便宜）
    private void CaptureCore(Req r)
    {
        int bw = Math.Max(4, r.Sw / Down), bh = Math.Max(4, r.Sh / Down);
        if ((bw != _bw || bh != _bh) && !Alloc(bw, bh)) return;
        var screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return;
        try
        {
            SetStretchBltMode(_memDc, 4); // HALFTONE：缩小时取平均，不会闪烁
            SetBrushOrgEx(_memDc, 0, 0, IntPtr.Zero);
            if (!StretchBlt(_memDc, 0, 0, bw, bh, screen, r.Sx, r.Sy, r.Sw, r.Sh, 0x00CC0020)) return;
        }
        finally { ReleaseDC(IntPtr.Zero, screen); }
        if (!GdiFlush() || r.Generation != Volatile.Read(ref _generation)) return;
        var n = bw * bh * 4;
        Marshal.Copy(_bits, _buf, 0, n);
        // 背后没变（桌面静止是常态）就什么都不做：不模糊、不 WritePixels，WPF 也就不用重画整个窗口
        // An identical background after switching back to glass still needs
        // a fresh bitmap. DPI, blur and capture generation belong to the key.
        if (_prev is { } pv && pv.Length == n && r == _prevReq && _buf.AsSpan(0, n).SequenceEqual(pv)) return;
        if (_prev == null || _prev.Length != n) _prev = new byte[n];
        Buffer.BlockCopy(_buf, 0, _prev, 0, n);
        _prevReq = r;
        // 主题包的 blur（0–1）按比例放大 / 缩小三遍盒式模糊的半径；默认 0.6 就是原来的 2、2、1
        var k = r.Blur / 0.6f;
        ReadOnlySpan<int> radii = [2, 2, 1];
        foreach (var r0 in radii) { var rr = (int)Math.Round(r0 * k); if (rr > 0) Blur(_buf, _tmp, bw, bh, Math.Min(rr, 6)); }
        Saturate(_buf, n, 1.35);
        lock (_gate)
        {
            if (_closed || r.Generation != _generation) return;
            var dst = _spare is { } sp && sp.Length == n ? sp : new byte[n];
            _spare = null;
            Buffer.BlockCopy(_buf, 0, dst, 0, n);
            if (_ready != null && _ready.Length == n) _spare = _ready;
            _ready = dst; _readyW = bw; _readyH = bh; _readyReq = r;
        }
        if (Interlocked.Exchange(ref _applyQueued, 1) == 0)
            _win.Dispatcher.BeginInvoke(DispatcherPriority.Render, Apply);
    }

    private void Apply()
    {
        Interlocked.Exchange(ref _applyQueued, 0);
        byte[]? px; int bw, bh; Req? r;
        lock (_gate) { px = _ready; bw = _readyW; bh = _readyH; r = _readyReq; _ready = null; }
        if (px == null || r == null || !_on || r.Generation != _generation) return;
        if (_wb == null || _wb.PixelWidth != bw || _wb.PixelHeight != bh)
        {
            _wb = new WriteableBitmap(bw, bh, 96, 96, PixelFormats.Bgr32, null);
            _img.Source = _wb;
        }
        _wb.WritePixels(new Int32Rect(0, 0, bw, bh), px, bw * 4, 0);
        IslandWindow.Stats.Count("glass");
        lock (_gate) if (_spare == null) _spare = px;
        var s = r.S;
        Canvas.SetLeft(_img, Math.Floor(r.A.X * s) / s);
        Canvas.SetTop(_img, Math.Floor(r.A.Y * s) / s);
        _img.Width = bw * Down / s; _img.Height = bh * Down / s;
    }

    /// <summary>可分离盒式模糊（横一遍、竖一遍），三遍近似高斯。图很小（约 110×140），一遍不到 0.3 ms。</summary>
    private static void Blur(byte[] p, byte[] t, int w, int h, int r)
    {
        var d = 2 * r + 1;
        for (var y = 0; y < h; y++)
            for (var c = 0; c < 3; c++)
            {
                int row = y * w * 4, sum = 0;
                for (var i = -r; i <= r; i++) sum += p[row + Math.Clamp(i, 0, w - 1) * 4 + c];
                for (var x = 0; x < w; x++)
                {
                    t[row + x * 4 + c] = (byte)(sum / d);
                    sum += p[row + Math.Min(x + r + 1, w - 1) * 4 + c] - p[row + Math.Max(x - r, 0) * 4 + c];
                }
            }
        for (var x = 0; x < w; x++)
            for (var c = 0; c < 3; c++)
            {
                int sum = 0;
                for (var i = -r; i <= r; i++) sum += t[Math.Clamp(i, 0, h - 1) * w * 4 + x * 4 + c];
                for (var y = 0; y < h; y++)
                {
                    p[y * w * 4 + x * 4 + c] = (byte)(sum / d);
                    sum += t[Math.Min(y + r + 1, h - 1) * w * 4 + x * 4 + c] - t[Math.Max(y - r, 0) * w * 4 + x * 4 + c];
                }
            }
    }

    /// <summary>苹果的玻璃会把背后的颜色「提纯」一点，这里按亮度把色彩往外推。</summary>
    private static void Saturate(byte[] p, int n, double k)
    {
        for (var i = 0; i < n; i += 4)
        {
            double b = p[i], g = p[i + 1], r = p[i + 2];
            var l = 0.299 * r + 0.587 * g + 0.114 * b;
            p[i] = (byte)Math.Clamp(l + (b - l) * k, 0, 255);
            p[i + 1] = (byte)Math.Clamp(l + (g - l) * k, 0, 255);
            p[i + 2] = (byte)Math.Clamp(l + (r - l) * k, 0, 255);
            p[i + 3] = 255;
        }
    }

    // Native objects are created, used and freed only on the capture thread.
    private void ReleaseCaptureBuffers()
    {
        Free();
        _prev = null;
        _prevReq = null;
        _buf = _tmp = [];
    }

    private bool Alloc(int w, int h)
    {
        Free();
        var screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return false;
        try { _memDc = CreateCompatibleDC(screen); }
        finally { ReleaseDC(IntPtr.Zero, screen); }
        if (_memDc == IntPtr.Zero) return false;
        var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        _dib = CreateDIBSection(_memDc, ref bi, 0, out _bits, IntPtr.Zero, 0);
        if (_dib == IntPtr.Zero || _bits == IntPtr.Zero) { Free(); return false; }
        _old = SelectObject(_memDc, _dib);
        if (_old == IntPtr.Zero || _old == -1) { Free(); return false; }
        _bw = w; _bh = h;
        _buf = new byte[w * h * 4]; _tmp = new byte[w * h * 4];
        return true;
    }

    private void Free()
    {
        if (_memDc != IntPtr.Zero)
        {
            if (_old != IntPtr.Zero && _old != -1) SelectObject(_memDc, _old);
            DeleteDC(_memDc);
            _memDc = _bits = _old = IntPtr.Zero;
        }
        if (_dib != IntPtr.Zero) { Native.DeleteObject(_dib); _dib = IntPtr.Zero; }
        _bw = _bh = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight; public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bi, uint usage, out IntPtr bits, IntPtr sec, uint off);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr old);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr d, int dx, int dy, int dw, int dh, IntPtr s, int sx, int sy, int sw, int sh, uint rop);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
}
