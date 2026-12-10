using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Qisland.Core;

namespace Qisland.App;

public sealed partial class IslandWindow
{
    private const int SwHide = 0, SwShowNoActivate = 4;
    private readonly Canvas _shadowHost = new() { Width = WinW, Height = WinH, IsHitTestVisible = false };
    private readonly Path[] _ambientShadow = new Path[IslandShadow.AmbientContours];
    private readonly Path[] _contactShadow = new Path[IslandShadow.ContactContours];
    private HwndSource? _shadowSurface;
    private (int X, int Y, int W, int H)? _shadowBounds;
    private bool _shadowShown;

    private void BuildShadow()
    {
        // 玻璃主题透过壳体时，也只看见背景。减去的是完整的岛体几何。
        _shadowHost.Clip = new CombinedGeometry(GeometryCombineMode.Exclude,
            new RectangleGeometry(new Rect(-WinW, -WinH, WinW * 3, WinH * 3)), _pillGeo);
        AddContours(_ambientShadow);
        AddContours(_contactShadow);

        void AddContours(Path[] band)
        {
            for (var i = 0; i < band.Length; i++)
            {
                var geometry = new RectangleGeometry();
                var fill = new SolidColorBrush(Colors.Black) { Opacity = 0 };
                var path = new Path { Data = geometry, Fill = fill };
                band[i] = path;
                _shadowHost.Children.Add(path);
            }
        }
    }

    private void SetupShadowSurface()
    {
        if (SnapshotMode) { _root.Children.Insert(0, _shadowHost); return; }
        if (!Native.GetWindowRect(_hwnd, out var rect)) return;
        var window = new HwndSourceParameters("Qisland shadow")
        {
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP
            ExtendedWindowStyle = Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT | 0x8,
            UsesPerPixelOpacity = true,
            PositionX = rect.Left, PositionY = rect.Top,
            Width = 1, Height = 1,
        };
        try { _shadowSurface = new HwndSource(window); }
        catch (System.ComponentModel.Win32Exception) { return; }
        _shadowHost.RenderTransform = _rootShift;
        _shadowSurface.RootVisual = new Canvas { Children = { _shadowHost }, IsHitTestVisible = false };
        IsVisibleChanged += (_, _) => RefreshShadowSurface();
        StateChanged += (_, _) => RefreshShadowSurface();
        Closed += (_, _) => { HideShadowSurface(); _shadowSurface?.Dispose(); _shadowSurface = null; };
    }

    private void RefreshShadowSurface() =>
        UpdateIslandShadow(_pillGeo.Rect, _pillGeo.RadiusX, Math.Clamp(_expOp.Value, 0, 1), _root.Opacity);

    private void HideShadowSurface()
    {
        if (!_shadowShown || _shadowSurface is not { } shadow) return;
        ShowWindow(shadow.Handle, SwHide);
        _shadowShown = false;
    }

    private void FollowShadow(bool restack = false)
    {
        if (!_shadowShown || _shadowSurface is not { } shadow || !Native.GetWindowRect(_hwnd, out var rect)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        // 顶部窗口收起后可能变矮，阴影画布仍保留展开所需的空间。
        var side = (int)Math.Ceiling(IslandShadow.AmbientSpread * dpi.DpiScaleX);
        var bounds = (rect.Left - side, rect.Top, (int)Math.Ceiling(WinW * dpi.DpiScaleX) + 2 * side,
            (int)Math.Ceiling((WinH + IslandShadow.BottomExtent) * dpi.DpiScaleY));
        var left = side / dpi.DpiScaleX;
        if (Canvas.GetLeft(_shadowHost) != left) Canvas.SetLeft(_shadowHost, left);
        var sameBounds = _shadowBounds == bounds;
        if (!restack && sameBounds) return;
        var flags = 0x0010u | 0x0200u; // NOACTIVATE | NOOWNERZORDER
        if (sameBounds) flags |= 0x0001u | 0x0002u; // NOSIZE | NOMOVE
        if (SetWindowPos(shadow.Handle, _hwnd, bounds.Item1, bounds.Item2, bounds.Item3, bounds.Item4, flags))
            _shadowBounds = bounds;
    }

    private void ApplyShadowCaptureHide()
    {
        if (_shadowSurface is { } shadow)
            SetWindowDisplayAffinity(shadow.Handle, SystemGlass.ExcludeFromCapture || _glassRender == GlassRender.Capture ? 0x11u : 0u);
    }

    private void UpdateIslandShadow(Rect shell, double radius, double progress, double opacity)
    {
        if (!SnapshotMode && _shadowSurface == null) return;
        var suppressForAnimation = Perf.NoShadow && _animating;
        var visible = SnapshotMode
            ? !suppressForAnimation
            : !shell.IsEmpty && ShouldShowIslandShadow(IsVisible, WindowState, _hidden, opacity, suppressForAnimation);
        if (SnapshotMode)
        {
            var visibility = visible ? Visibility.Visible : Visibility.Hidden;
            if (_shadowHost.Visibility != visibility) _shadowHost.Visibility = visibility;
        }
        else if (!visible) HideShadowSurface();

        var ambient = IslandShadow.Ambient(progress);
        var collapseAmbient = !_animating && _mode != Mode.Expanded && ambient.ALight == 0;
        if (visible || collapseAmbient) ApplyIslandShadowBand(_ambientShadow, shell, radius, ambient, collapseAmbient);
        if (!visible) return;

        if (_shadowHost.Opacity != opacity) _shadowHost.Opacity = opacity;
        ApplyIslandShadowBand(_contactShadow, shell, radius, IslandShadow.Contact(progress), collapse: false);
        if (!_shadowShown && _shadowSurface is { } shadow)
        {
            ShowWindow(shadow.Handle, SwShowNoActivate);
            _shadowShown = true;
            FollowShadow(restack: true);
        }
    }

    internal static bool ShouldShowIslandShadow(bool islandVisible, WindowState state, bool hidden,
        double opacity, bool suppressForAnimation) =>
        islandVisible && state != WindowState.Minimized && !hidden && opacity >= 0.01 && !suppressForAnimation;

    internal static void ApplyIslandShadowBand(Path[] band, Rect shell, double radius, ElevationSpec spec, bool collapse)
    {
        var visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
        for (var i = 0; i < band.Length; i++)
        {
            var path = band[i];
            if (path.Visibility != visibility) path.Visibility = visibility;
            var fill = (SolidColorBrush)path.Fill;
            var opacity = IslandShadow.ContourOpacity(i, spec);
            if (fill.Opacity != opacity) fill.Opacity = opacity;
            if (spec.ALight == 0) continue;

            var geometry = (RectangleGeometry)path.Data;
            var (spread, drop) = DesignMetrics.ShadowLayer(i, spec);
            var rect = new Rect(shell.X - spread, shell.Y - spread + drop,
                shell.Width + 2 * spread, shell.Height + 2 * spread);
            if (geometry.Rect != rect) geometry.Rect = rect;
            var corner = radius + spread;
            if (geometry.RadiusX != corner) geometry.RadiusX = corner;
            if (geometry.RadiusY != corner) geometry.RadiusY = corner;
        }
    }

    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
}
