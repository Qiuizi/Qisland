using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;

namespace Qisland.App;

/// <summary>
/// 液态玻璃的系统模糊底（思路参考岛仔 composition.rs，C# 自行实现）：
/// 单独一个「底板」窗口——无重定向位图（WS_EX_NOREDIRECTIONBITMAP）、不激活、置顶、点不到——
/// 和岛窗口同位置同大小、z 序紧贴在岛下面；里面只有一块 Windows.UI.Composition 视觉，
/// 用系统亚克力那支宿主背景画刷（实时模糊身后的桌面），按岛的圆角胶囊裁剪，跟着弹簧逐帧改形状。
/// 模糊由 DWM 自己做：不截屏、不在本进程里算模糊、不往 WPF 里贴图；停稳后什么都不跑。
/// 合成器跑在单独的后台线程（专用 DispatcherQueue）：每帧的合成提交不占 WPF 的 UI 线程，
/// UI 线程只把最新的形状记下来、投递一次（没处理完的不重复投递）。
/// 胶囊与边缘带的坐标都放在 _motion 容器里（原点 = 胶囊左上角），所有裁剪共用同一份局部几何，
/// 每帧只改几何 Size/CornerRadius 与容器位移；边缘折射带只在停稳帧整组放下并显示，
/// 动画期间只保留 30% 磨砂的胶囊本体，避免每帧挪 20 条窄条把 UI 合成拖慢。
/// 岛的着色、高光、描边和文字仍由上层 WPF 画。
/// </summary>
internal sealed class SystemGlass : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct DQOptions { public int dwSize, threadType, apartmentType; }
    [DllImport("CoreMessaging.dll")] private static extern int CreateDispatcherQueueController(DQOptions o, out IntPtr controller);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(int ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out Native.RECT r);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    private delegate int CreateTargetFn(IntPtr self, IntPtr hwnd, int topmost, out IntPtr target);

    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200;
    private static IntPtr _dqc;
    private static Windows.System.DispatcherQueue? _queue;

    private readonly IntPtr _island;
    private IntPtr _hwnd;
    private Compositor? _comp;
    private DesktopWindowTarget? _target;
    private ContainerVisual? _root;
    // 胶囊坐标都在 _motion 的局部坐标里（原点 = 胶囊左上角）：几何只改 Size/CornerRadius，
    // 位移改 _motion.Offset；所有裁剪共用同一份局部几何，不再每帧改 21 个 Clip.Offset。
    private ContainerVisual? _motion;
    private ContainerVisual? _bandsRoot;
    private SpriteVisual? _pill;
    // 液态玻璃的边缘折射带：宿主背景模糊不能进遮罩画刷（系统报参数错误），所以用几圈「贴边的窄条」叠出来：
    // 每圈四条（上下左右），宽度递增、各自半透明，越靠外沿叠得越厚 → 外沿磨砂、往里渐清，中间通透。窄条都套胶囊的圆角裁剪。
    // 五圈、每圈只淡淡一层：越往里台阶越小，看起来接近连续的渐变（外沿约七成磨砂，往里逐级变清）
    private static readonly (float px, float op)[] Rings = [(5, 0.26f), (10, 0.24f), (16, 0.22f), (23, 0.2f), (32, 0.17f)];
    private readonly List<SpriteVisual> _bands = [];
    private volatile bool _liquid;
    private bool _edgeFailed;
    private CompositionRoundedRectangleGeometry? _geo;
    private bool _shown;
    private volatile bool _solid, _dark;
    // 边缘折射带只在停稳时整组显示并定位：动画每帧挪 20 条窄条在 DWM 合成里太贵，
    // 动画期间只留 30% 磨砂的胶囊本体（几何与位置仍逐帧同步），停稳当帧再补上边缘带。
    private bool _bandsSettled;
    private (float x, float y, float w, float h, float r, float o, float sx, float sy) _last = (-1, -1, -1, -1, -1, -1, -1, -1);
    private (float x, float y, float w, float h, float r, float o, float sx, float sy) _applied = (-1, -1, -1, -1, -1, -1, -1, -1);
    private readonly object _gate = new();
    private (float x, float y, float w, float h, float r, float o, float sx, float sy) _want;
    private bool _wantAnim;
    private bool _pending;
    private long _reqGen, _doneGen;
    public bool Ok { get; private set; }

    public SystemGlass(IntPtr island) => _island = island;

    /// <summary>建底板窗口和合成视觉；失败（老系统、合成不可用）返回 false，调用方退回截屏模糊。</summary>
    public bool Create()
    {
        if (Ok) return true;
        try
        {
            if (_queue == null)
            {
                // 专用线程（DQTYPE_THREAD_DEDICATED）+ STA；全进程共用一个，底板重建时复用
                Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(new DQOptions { dwSize = 12, threadType = 1, apartmentType = 2 }, out _dqc));
                _queue = WinRT.MarshalInspectable<Windows.System.DispatcherQueueController>.FromAbi(_dqc).DispatcherQueue;
            }
            // NOREDIRECTIONBITMAP | TOOLWINDOW | NOACTIVATE | TOPMOST | TRANSPARENT；STATIC 类对命中测试回 HTTRANSPARENT
            _hwnd = CreateWindowExW(0x00200000 | 0x80 | 0x08000000 | 0x8 | 0x20, "Static", "", 0x80000000 /*WS_POPUP*/, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero) return false;
            var on = 1;
            DwmSetWindowAttribute(_hwnd, 17 /*DWMWA_USE_HOSTBACKDROPBRUSH*/, ref on, 4);
            var noRound = 1; DwmSetWindowAttribute(_hwnd, 33 /*DWMWA_WINDOW_CORNER_PREFERENCE*/, ref noRound, 4);
            Exception? err = null;
            var hwnd = _hwnd;
            using var done = new ManualResetEventSlim();
            if (!_queue.TryEnqueue(() =>
            {
                try { Build(hwnd); } catch (Exception e) { err = e; }
                done.Set();
            })) throw new InvalidOperationException("合成线程不可用");
            if (!done.Wait(3000)) throw new TimeoutException("合成线程没响应");
            if (err != null) throw err;
            Ok = true;
            Follow();
            if (_locked) SetClickLock(true);
            if (ExcludeFromCapture) ApplyCaptureHide();
            return true;
        }
        catch (Exception ex)
        {
            App.Log("系统模糊不可用，退回截屏模糊: " + ex.Message);
            Dispose();
            return false;
        }
    }

    /// <summary>在合成线程上建合成器、窗口目标和裁成胶囊的模糊视觉。</summary>
    private void Build(IntPtr hwnd)
    {
        _comp = new Compositor();
        var unk = ((WinRT.IWinRTObject)_comp).NativeObject.ThisPtr;
        var iid = new Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"); // ICompositorDesktopInterop
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unk, ref iid, out var interop));
        try
        {
            var create = Marshal.GetDelegateForFunctionPointer<CreateTargetFn>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(interop), 3 * IntPtr.Size));
            Marshal.ThrowExceptionForHR(create(interop, hwnd, 0, out var t));
            _target = WinRT.MarshalInspectable<DesktopWindowTarget>.FromAbi(t);
            Marshal.Release(t);
        }
        finally { Marshal.Release(interop); }
        _root = _comp.CreateContainerVisual();
        _target.Root = _root;
        _motion = _comp.CreateContainerVisual();
        _root.Children.InsertAtTop(_motion);
        _pill = _comp.CreateSpriteVisual();
        _geo = _comp.CreateRoundedRectangleGeometry();
        _pill.Clip = _comp.CreateGeometricClip(_geo);
        _motion.Children.InsertAtTop(_pill);
        try
        {
            _bandsRoot = _comp.CreateContainerVisual();
            _bandsRoot.IsVisible = false;
            _motion.Children.InsertAtTop(_bandsRoot);
            foreach (var (_, op) in Rings)
                for (var side = 0; side < 4; side++)
                {
                    var b = _comp.CreateSpriteVisual();
                    b.Clip = _comp.CreateGeometricClip(_geo);
                    b.Opacity = op;
                    b.IsVisible = false;
                    _bandsRoot.Children.InsertAtTop(b);
                    _bands.Add(b);
                }
        }
        catch (Exception ex) { _bands.Clear(); _edgeFailed = true; App.Log("液态玻璃边缘带不可用: " + ex.Message); }
        _root.Opacity = 0;
        ApplyBrush();
    }

    /// <summary>关了「透明效果」：画实色（和系统亚克力一样的退化），颜色按深浅色。</summary>
    public void SetSolid(bool solid, bool dark)
    {
        if (!Ok || (solid == _solid && dark == _dark && _brushSet)) return;
        _solid = solid; _dark = dark; _brushSet = true;
        _queue?.TryEnqueue(ApplyBrush);
    }

    private bool _brushSet;

    /// <summary>一条边缘窄条（_motion 局部坐标，原点为胶囊左上角）：精灵放在那块，裁剪共用局部胶囊几何。</summary>
    private static void Place(SpriteVisual b, float x, float y, float w, float h)
    {
        b.Offset = new Vector3(x, y, 0);
        b.Size = new Vector2(Math.Max(0, w), Math.Max(0, h));
    }

    /// <summary>液态玻璃：中间只留三成磨砂，模糊集中在边缘一圈（折射带）；磨砂玻璃：整块模糊。</summary>
    public void SetLiquid(bool liquid)
    {
        if (!Ok || liquid == _liquid) return;
        _liquid = liquid;
        _queue?.TryEnqueue(ApplyBrush);
    }

    private void ApplyBrush()
    {
        if (_comp == null || _pill == null) return;
        var liquid = _liquid && !_solid;
        _pill.Opacity = liquid ? 0.3f : 1f;
        if (_bands.Count > 0 && !_edgeFailed)
        {
            try
            {
                if (liquid && _bands[0].Brush == null)
                {
                    var blur = _comp.CreateHostBackdropBrush();
                    foreach (var b in _bands) b.Brush = blur;
                }
                UpdateBandVisibility();
                if (liquid && _bandsSettled) PlaceBands(_applied);
            }
            catch (Exception ex)
            {
                App.Log("液态玻璃边缘带不可用: " + ex.Message);
                _edgeFailed = true; foreach (var b in _bands) b.IsVisible = false;
            }
        }
        _pill.Brush = _solid
            ? _comp.CreateColorBrush(_dark ? Windows.UI.Color.FromArgb(255, 0x2A, 0x2A, 0x2E) : Windows.UI.Color.FromArgb(255, 0xEE, 0xEF, 0xF3))
            : _comp.CreateHostBackdropBrush();
    }

    /// <summary>
    /// 每帧（ApplyFrame）在 UI 线程调：胶囊在岛窗口里的位置大小（物理像素）、整体透明度、藏起时的平移、是否在动画中。
    /// 和上一帧一样就不碰合成；看不见时把底板窗口藏掉，DWM 不再为它合成模糊。
    /// </summary>
    public void Update(double x, double y, double w, double h, double r, double opacity, double shiftX, double shiftY, bool animating)
    {
        if (!Ok || _geo == null || _pill == null || _motion == null || _root == null) return;
        var visible = opacity > 0.01 && w > 1 && h > 1;
        Show(visible);
        if (!visible) return;
        var k = ((float)x, (float)y, (float)w, (float)h, (float)r, (float)Math.Round(opacity, 3), (float)shiftX, (float)shiftY);
        if (k == _last && animating == _wantAnim) return;
        _last = k;
        // 同步等到合成线程把这一帧的形状提交完再回到 WPF 渲染：底板与主窗同一帧进 DWM，
        // 否则（只投递不等待）动画中底板会落后 1–2 帧，帧里能看到上一帧的旧轮廓。
        // 最多等 8ms，合成线程偶发卡顿也不会把 UI 线程拖死；下一帧会继续补最新形状。
        lock (_gate)
        {
            _want = k;
            _wantAnim = animating;
            var gen = ++_reqGen;
            if (!_pending && _queue != null && _queue.TryEnqueue(Apply)) _pending = true;
            var sw = Stopwatch.StartNew();
            while (_doneGen < gen)
            {
                if (!_pending && _queue != null && _queue.TryEnqueue(Apply)) _pending = true;
                var left = 8 - (int)sw.ElapsedMilliseconds;
                if (left <= 0 || !_pending) break;
                Monitor.Wait(_gate, Math.Max(1, left));
            }
        }
    }

    /// <summary>合成线程：取最新形状写进视觉（同一批里提交给 DWM）。</summary>
    private void Apply()
    {
        (float x, float y, float w, float h, float r, float o, float sx, float sy) k;
        bool anim;
        long gen;
        lock (_gate) { k = _want; anim = _wantAnim; _pending = false; gen = _reqGen; }
        if (_geo == null || _pill == null || _motion == null || _root == null)
        {
            lock (_gate) { if (_doneGen < gen) _doneGen = gen; Monitor.PulseAll(_gate); }
            return;
        }
        _applied = k;
        ApplyGeom(k);
        if (anim)
        {
            if (_bandsSettled) { _bandsSettled = false; UpdateBandVisibility(); }
        }
        else
        {
            _bandsSettled = true;
            PlaceBands(k);
            UpdateBandVisibility();
        }
        lock (_gate) { if (_doneGen < gen) _doneGen = gen; Monitor.PulseAll(_gate); }
    }

    /// <summary>把最新形状写进视觉：几何只改局部 Size/CornerRadius，位移交给 _motion 容器。</summary>
    private void ApplyGeom((float x, float y, float w, float h, float r, float o, float sx, float sy) k)
    {
        if (_geo == null || _pill == null || _motion == null || _root == null) return;
        _geo.Offset = new Vector2(0, 0);
        _geo.Size = new Vector2(Math.Max(0, k.w), Math.Max(0, k.h));
        _geo.CornerRadius = new Vector2(k.r, k.r);
        _motion.Offset = new Vector3(k.x, k.y, 0);
        _pill.Size = new Vector2(k.w + 2, k.h + 2);
        _root.Opacity = k.o;
        _root.Offset = new Vector3(k.sx, k.sy, 0);
    }

    /// <summary>把五圈边缘折射带贴到当前胶囊四边（_motion 局部坐标）。</summary>
    private void PlaceBands((float x, float y, float w, float h, float r, float o, float sx, float sy) k)
    {
        if (_bands.Count != Rings.Length * 4) return;
        for (var i = 0; i < Rings.Length; i++)
        {
            var t = Math.Min(Rings[i].px, Math.Min(k.w, k.h) / 2);
            Place(_bands[i * 4 + 0], 0, 0, k.w, t);                 // 上
            Place(_bands[i * 4 + 1], 0, k.h - t, k.w, t);           // 下
            Place(_bands[i * 4 + 2], 0, t, t, k.h - 2 * t);         // 左
            Place(_bands[i * 4 + 3], k.w - t, t, t, k.h - 2 * t);   // 右
        }
    }

    private void UpdateBandVisibility()
    {
        var on = _liquid && !_solid && _bandsSettled && !_edgeFailed && _bands.Count == Rings.Length * 4;
        if (_bandsRoot != null) _bandsRoot.IsVisible = on;
        if (!on || _bands.Count == 0) return;
        foreach (var b in _bands) if (!b.IsVisible) b.IsVisible = true;
    }

    public void Show(bool on)
    {
        if (!Ok || on == _shown) return;
        _shown = on;
        if (on) { Follow(); ShowWindow(_hwnd, 4 /*SW_SHOWNOACTIVATE*/); Below(); }
        else ShowWindow(_hwnd, 0);
    }

    /// <summary>
    /// 命中区域跟岛窗口一致（坐标相对窗口左上角，两个窗口同位置同大小）。
    /// 只管点击落在哪：系统模糊本身不吃区域裁剪（见 IslandWindow.SetGlass 上面的说明），模糊形状仍由合成视觉的裁剪决定。
    /// 区域句柄交给系统，调用方不再释放；底板不可用时这里负责删掉。
    /// </summary>
    public bool SetRegion(IntPtr rgn)
    {
        if (rgn == IntPtr.Zero) return false;
        if (Ok && _hwnd != IntPtr.Zero && SetWindowRgn(_hwnd, rgn, false) != 0) return true;
        DeleteObject(rgn);
        return false;
    }
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);

    private bool _locked;
    private bool _hitPassthrough;

    /// <summary>
    /// 岛的穿透锁定 / 动画期间命中穿透：底板本来就回 HTTRANSPARENT，但那只对同线程有效，别的程序照样被它挡住；
    /// 加上 WS_EX_LAYERED（它已有 WS_EX_TRANSPARENT），系统命中测试才会跳过它。合成视觉照常画，模糊不受影响。
    /// 动画期间岛窗口逐帧收紧 region、底板维持整窗 region，靠这层样式保证透明区域不挡下层应用。
    /// </summary>
    public void SetClickLock(bool on)
    {
        _locked = on;
        ApplyLayeredStyle();
    }

    /// <summary>动画期间让底板整体从系统命中测试里跳过（跨进程有效），停稳后恢复。</summary>
    public void SetHitPassthrough(bool on)
    {
        if (_hitPassthrough == on) return;
        _hitPassthrough = on;
        ApplyLayeredStyle();
    }

    private void ApplyLayeredStyle()
    {
        if (!Ok || _hwnd == IntPtr.Zero) return;
        var on = _locked || _hitPassthrough;
        var ex = (long)Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE);
        var want = on ? ex | Native.WS_EX_LAYERED : ex & ~(long)Native.WS_EX_LAYERED;
        if (want != ex) Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(want));
        if (on) SetLayeredWindowAttributes(_hwnd, 0, 255, 0x2 /*LWA_ALPHA*/);
        // 样式变了要让 DWM 重新取一次画面（不挪不改大小不激活）
        SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020 /*NOSIZE|NOMOVE|NOZORDER|NOACTIVATE|FRAMECHANGED*/);
    }

    /// <summary>「截图录屏时隐藏」：底板也一起排除，不然截图里会留一块没有岛的模糊。</summary>
    public static bool ExcludeFromCapture { get; set; }
    public void ApplyCaptureHide()
    {
        if (Ok && _hwnd != IntPtr.Zero) SetWindowDisplayAffinity(_hwnd, ExcludeFromCapture ? 0x11u : 0u);
    }
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);

    /// <summary>和岛窗口对齐（位置、大小）并压在它正下方。</summary>
    public void Follow()
    {
        if (!Ok || !GetWindowRect(_island, out var r)) return;
        SetWindowPos(_hwnd, _island, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    /// <summary>z 序：紧贴岛下面（岛被顶到最上层、置顶被别人摘掉补回之后都要再压一次）。</summary>
    public void Below()
    {
        if (!Ok || !_shown) return;
        if (GetWindow(_island, 2 /*GW_HWNDNEXT*/) == _hwnd) return;
        SetWindowPos(_hwnd, _island, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    public void Dispose()
    {
        Ok = false;
        void Free()
        {
            try { if (_target != null) { _target.Root = null; _target.Dispose(); } } catch { }
            _target = null; _pill = null; _bands.Clear(); _geo = null; _motion = null; _bandsRoot = null; _root = null;
            try { _comp?.Dispose(); } catch { }
            _comp = null;
        }
        if (_comp != null && _queue != null)
        {
            using var done = new ManualResetEventSlim();
            if (_queue.TryEnqueue(() => { Free(); done.Set(); })) done.Wait(1000);
        }
        else Free();
        if (_hwnd != IntPtr.Zero) { DestroyWindow(_hwnd); _hwnd = IntPtr.Zero; }
        _shown = false;
    }
}