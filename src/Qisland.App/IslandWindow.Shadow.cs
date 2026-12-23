using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Qisland.Core;

namespace Qisland.App;

public sealed partial class IslandWindow
{
    private readonly Canvas _shadowHost = new() { Width = WinW, Height = WinH, IsHitTestVisible = false };
    private readonly Path[] _ambientShadow = new Path[IslandShadow.AmbientContours];
    private readonly Path[] _contactShadow = new Path[IslandShadow.ContactContours];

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

    // 阴影画在岛窗口最底层，不另开「逐像素透明」的分层窗口：那种窗口由 WPF 软件合成、更新经 UI 线程回投，
    // 弹簧一快就跟不上，旧阴影洞和旧轮廓会留在新胶囊后面（看起来像另一个窗口没跟着动）。
    // 放进同一棵视觉树后，阴影和胶囊同一帧提交给 DWM，形状逐帧一致；窗口区域罩住阴影包络（见 UpdateHitRegion）。
    private void SetupShadowSurface()
    {
        _shadowHost.RenderTransform = _rootShift;
        _root.Children.Insert(0, _shadowHost);
    }

    // 胶囊几何换新实例，并把所有引用它的元素（壳体、高光、裁剪、阴影排除区）一起换掉：
    // 只改同一个 RectangleGeometry 的属性时，WPF 脏区按新外沿算，旧轮廓的外弧不会被擦掉。
    private void SetPillGeometry(Rect shell, double radius)
    {
        _pillGeo = new RectangleGeometry(shell, radius, radius);
        _pill.Data = _pillGeo;
        _sheen.Data = _pillGeo;
        _specHost.Clip = _pillGeo;
        _glass.Host.Clip = _pillGeo;
        _shadowHost.Clip = new CombinedGeometry(GeometryCombineMode.Exclude,
            new RectangleGeometry(new Rect(-WinW, -WinH, WinW * 3, WinH * 3)), _pillGeo);
    }

    private void UpdateIslandShadow(Rect shell, double radius, double progress, double opacity)
    {
        // 动画期间不画阴影（Perf.NoShadow 原本只是排查开关，实测这是唯一能保证零残留的方式：
        // 阴影层 18 条轮廓每帧随弹簧换几何，WPF 增量呈现会在旧轮廓外沿留下细弧残影；
        // 胶囊本体换新几何后已干净，阴影留到停稳那一帧以最终形状一次性出现）。
        var suppressForAnimation = _animating;
        var visible = SnapshotMode
            ? !suppressForAnimation
            : ShouldShowIslandShadow(IsVisible, WindowState, _hidden, opacity, suppressForAnimation);
        var visibility = visible ? Visibility.Visible : Visibility.Hidden;
        if (_shadowHost.Visibility != visibility) _shadowHost.Visibility = visibility;

        var ambient = IslandShadow.Ambient(progress);
        var collapseAmbient = !_animating && _mode != Mode.Expanded && ambient.ALight == 0;
        if (visible || collapseAmbient) ApplyIslandShadowBand(_ambientShadow, shell, radius, ambient, collapseAmbient);
        if (!visible) return;

        // 整层随 _root.Opacity 一起淡入淡出；单独再乘一次会变成平方。
        ApplyIslandShadowBand(_contactShadow, shell, radius, IslandShadow.Contact(progress), collapse: false);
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

            var (spread, drop) = DesignMetrics.ShadowLayer(i, spec);
            var rect = new Rect(shell.X - spread, shell.Y - spread + drop,
                shell.Width + 2 * spread, shell.Height + 2 * spread);
            var corner = radius + spread;
            // 换一份新几何，不原地改 Rect：原地改的几何在 WPF 增量呈现（脏区重绘）里旧外沿不算「受损区域」，
            // 弹簧收缩时上一帧的影子会留在屏幕上（看起来像另一个框没跟着缩）。新 Data 会让旧包围盒一起进脏区。
            if (path.Data is RectangleGeometry geometry && geometry.Rect == rect && geometry.RadiusX == corner && geometry.RadiusY == corner) continue;
            path.Data = new RectangleGeometry(rect, corner, corner);
        }
    }
}