using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Qisland.Core;

namespace Qisland.App.Design;

/// <summary>
/// 统一动效 helper：所有时长、弹簧参数都取 <see cref="DesignMetrics.Motion"/>，这里不另写一套数字。
/// MOTION-CLEANUP：一次性动画全部经 <see cref="Run"/> 启动，Completed 里用 <see cref="Snap"/> 清掉动画时钟并写回终值，
/// 文字不会长期停在合成层；需要被其他代码持有引用的 Transform（例如 Switch 的 TranslateTransform）只清动画、不置 null。
/// 精简动效时直接跳到终态。
/// </summary>
public static class Motion
{
    private static bool Reduced => IslandWindow.ReducedMotion;

    /// <summary>清掉动画时钟，把属性写回本地终值。全文件只有这里和 Run 直接调用 BeginAnimation。</summary>
    private static void Snap(DependencyObject target, DependencyProperty prop, object final)
    {
        if (target is IAnimatable animatable) animatable.BeginAnimation(prop, null);
        target.SetValue(prop, final);
    }

    /// <summary>启动一条一次性动画；播完自动 Snap，并执行可选的收尾（清掉临时 Transform 等）。</summary>
    private static void Run(DependencyObject target, DependencyProperty prop, AnimationTimeline anim, object final, Action? after = null, Func<bool>? current = null)
    {
        anim.Completed += (_, _) =>
        {
            // 快速按下/松开时旧动画的 Completed 可能晚到：不是最新一代就不要把新动画清掉。
            if (current != null && !current()) return;
            Snap(target, prop, final);
            after?.Invoke();
        };
        if (target is IAnimatable animatable) animatable.BeginAnimation(prop, anim);
    }

    private static IEasingFunction SpringEaseFor(double response, double zeta, int milliseconds) =>
        new SpringEase { Response = response, Zeta = zeta, Seconds = milliseconds / 1000.0, EasingMode = EasingMode.EaseIn };

    // ───────────── 按下缩放 / 松开回弹（文档 6：0.97，response 0.18，ζ 0.80） ─────────────

    /// <summary>
    /// 按下缩到 0.97，松开（或移出）弹回 1。和岛上的 Pressable 手感接近，但参数统一走 Motion token。
    /// 已经是别的 Transform 的元素不抢（返回原元素）；精简动效时不挂 Transform，文字保持正常渲染。
    /// </summary>
    public static T Press<T>(T el, double pressed = DesignMetrics.Motion.PressScale) where T : FrameworkElement
    {
        if (Reduced) return el;
        if (el.RenderTransform is not (null or MatrixTransform { Matrix.IsIdentity: true })) return el;
        var st = new ScaleTransform(1, 1);
        el.RenderTransformOrigin = new Point(0.5, 0.5);
        el.RenderTransform = st;
        var generation = 0;

        void To(double value)
        {
            var mine = ++generation;

            // Done() 松回 1 后会拆掉 Transform；再次按下时把 st 挂回去，否则动画作用在已脱离元素的 Transform 上，第二次按下不会缩放。
            if (el.RenderTransform is null or MatrixTransform { Matrix.IsIdentity: true })
            {
                Snap(st, ScaleTransform.ScaleXProperty, 1.0);
                Snap(st, ScaleTransform.ScaleYProperty, 1.0);
                el.RenderTransform = st;
            }
            else if (!ReferenceEquals(el.RenderTransform, st))
            {
                // 元素已经被别的代码换成了别的非 identity Transform：不抢，放弃本次缩放。
                return;
            }

            void Done()
            {
                if (mine != generation) return;
                // 按下态要停住 0.97；只有松回 1 之后才拆 Transform，保证按住时缩放仍在。
                // 不碰 Opacity：禁用态的 0.4 由调用方维护，回弹不能把它改回 1。
                if (value < 0.999 || st.HasAnimatedProperties || !ReferenceEquals(el.RenderTransform, st)) return;
                el.RenderTransform = null;
            }

            var x = SpringEase.Animation(value, DesignMetrics.Motion.PressResponse, DesignMetrics.Motion.PressDampingRatio);
            var y = (DoubleAnimation)x.Clone();
            Run(st, ScaleTransform.ScaleXProperty, x, value, Done, () => mine == generation);
            Run(st, ScaleTransform.ScaleYProperty, y, value, Done, () => mine == generation);
        }

        el.PreviewMouseLeftButtonDown += (_, _) => To(pressed);
        el.PreviewMouseLeftButtonUp += (_, _) => To(1);
        el.MouseLeave += (_, _) => { if (st.ScaleX < 0.999) To(1); };
        return el;
    }

    // ───────────── 悬停底色（文档 6：120 ms 缓出） ─────────────

    /// <summary>
    /// 悬停底色渐变。动画的是每次新建的专属 SolidColorBrush，绝不动 Theme 里冻结的共享 Brush；
    /// 图标 / 文字不跟着变透明。传进来的两个 Brush 不是纯色时退回即时换色。
    /// </summary>
    public static void Hover(Border b, Brush normal, Brush hover)
    {
        if (normal is not SolidColorBrush ns || hover is not SolidColorBrush hs)
        {
            b.MouseEnter += (_, _) => b.Background = hover;
            b.MouseLeave += (_, _) => b.Background = normal;
            return;
        }
        b.Background = new SolidColorBrush(ns.Color);
        b.MouseEnter += (_, _) => Tint(b, hs.Color, animate: true, milliseconds: DesignMetrics.Motion.HoverMilliseconds);
        b.MouseLeave += (_, _) => Tint(b, ns.Color, animate: true, milliseconds: DesignMetrics.Motion.HoverMilliseconds);
    }

    /// <summary>底色过渡到目标色（悬停 120 ms / 选中 220 ms 弹簧由调用方选）。每次新建专属 Brush，Completed 里写回终色。</summary>
    public static void Tint(Border b, Color target, bool animate = true, int milliseconds = DesignMetrics.Motion.HoverMilliseconds, IEasingFunction? easing = null)
    {
        var start = b.Background is SolidColorBrush current ? current.Color : Colors.Transparent;
        var brush = new SolidColorBrush(start);
        b.Background = brush;
        if (Reduced || !animate || start == target)
        {
            Snap(brush, SolidColorBrush.ColorProperty, target);
            return;
        }
        var anim = new ColorAnimation(target, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = easing ?? new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Run(brush, SolidColorBrush.ColorProperty, anim, target);
    }

    public static void Tint(Border b, Brush target, bool animate = true, int milliseconds = DesignMetrics.Motion.HoverMilliseconds, IEasingFunction? easing = null)
    {
        if (target is SolidColorBrush s) Tint(b, s.Color, animate, milliseconds, easing);
        else b.Background = target;
    }

    // ───────────── 开关 / 分段选中（文档 6：0.26 / 0.78） ─────────────

    /// <summary>开关滑块：保留 TranslateTransform 引用，只清动画时钟；开关的其它代码还能继续拿这个 Transform。</summary>
    public static void Toggle(TranslateTransform tt, double to)
    {
        if (Reduced)
        {
            Snap(tt, TranslateTransform.XProperty, to);
            return;
        }
        var anim = SpringEase.Animation(to, DesignMetrics.Motion.ToggleResponse, DesignMetrics.Motion.ToggleDampingRatio);
        Run(tt, TranslateTransform.XProperty, anim, to);
    }

    /// <summary>分段选中块 / 导航选中胶囊的底色：Toggle 弹簧 220 ms。</summary>
    public static void Toggle(Border b, Brush target, bool animate = true) =>
        Tint(b, target, animate, DesignMetrics.Motion.ToggleMilliseconds,
            SpringEaseFor(DesignMetrics.Motion.ToggleResponse, DesignMetrics.Motion.ToggleDampingRatio, DesignMetrics.Motion.ToggleMilliseconds));

    /// <summary>局部尺寸或透明度过渡，精简动效时直接到终值。</summary>
    internal static void Hover(DependencyObject target, DependencyProperty property, double value, bool animate)
    {
        if (Reduced || !animate || Equals(target.GetValue(property), value))
        {
            Snap(target, property, value);
            return;
        }
        var animation = new DoubleAnimation(value, TimeSpan.FromMilliseconds(DesignMetrics.Motion.HoverMilliseconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Run(target, property, animation, value);
    }

    // ───────────── 设置切页（文档 6：200 ms 淡入 + 上移 8） ─────────────

    /// <summary>新页淡入并从下方 8 DIP 升上来；结束后 Opacity=1、RenderTransform 恢复成调用前的对象（通常是 null）。</summary>
    public static void PageIn(FrameworkElement el)
    {
        if (Reduced) return;
        var original = el.RenderTransform;
        var tt = new TranslateTransform(0, DesignMetrics.Motion.PageLift);
        el.RenderTransform = tt;
        el.Opacity = 0;
        var pending = 2;
        void Done()
        {
            if (--pending > 0) return;
            el.Opacity = 1;
            if (ReferenceEquals(el.RenderTransform, tt)) el.RenderTransform = original;
        }
        var dur = TimeSpan.FromMilliseconds(DesignMetrics.Motion.PageMilliseconds);
        var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
        Run(el, UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease }, 1.0, Done);
        Run(tt, TranslateTransform.YProperty, new DoubleAnimation(DesignMetrics.Motion.PageLift, 0, dur) { EasingFunction = ease }, 0.0, Done);
    }

    // ───────────── 弹窗浮起（文档 6：0.30 / 0.82，10 DIP） ─────────────

    /// <summary>
    /// 卡片（和它的阴影兄弟层）从下方 10 DIP 浮起并淡入；两个属性都结束才拆临时 Transform。
    /// 阴影是独立兄弟层，动画互不影响。
    /// </summary>
    public static void Sheet(FrameworkElement card, FrameworkElement? shadow = null)
    {
        if (Reduced) return;
        var cardTt = new TranslateTransform(0, DesignMetrics.Motion.SheetLift);
        card.RenderTransform = cardTt;
        card.Opacity = 0;

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(DesignMetrics.Motion.SheetMilliseconds))
        {
            EasingFunction = SpringEaseFor(DesignMetrics.Motion.SheetResponse, DesignMetrics.Motion.SheetDampingRatio, DesignMetrics.Motion.SheetMilliseconds),
        };
        var rise = SpringEase.Animation(0, DesignMetrics.Motion.SheetResponse, DesignMetrics.Motion.SheetDampingRatio, from: DesignMetrics.Motion.SheetLift);

        void AnimatePair(FrameworkElement el, TranslateTransform tt)
        {
            var pending = 2;
            void Done()
            {
                if (--pending > 0) return;
                el.Opacity = 1;
                if (ReferenceEquals(el.RenderTransform, tt)) el.RenderTransform = null;
            }
            Run(el, UIElement.OpacityProperty, (DoubleAnimation)fade.Clone(), 1.0, Done);
            Run(tt, TranslateTransform.YProperty, (DoubleAnimation)rise.Clone(), 0.0, Done);
        }

        AnimatePair(card, cardTt);
        if (shadow != null)
        {
            var shadowTt = new TranslateTransform(0, DesignMetrics.Motion.SheetLift);
            shadow.RenderTransform = shadowTt;
            shadow.Opacity = 0;
            AnimatePair(shadow, shadowTt);
        }
    }

    /// <summary>给没有明确 hover 色的元素造一个接近原色的悬停色（深色上更亮、浅色上更暗）；只用于纯色 Brush。</summary>
    public static Brush Lift(Brush brush)
    {
        if (brush is not SolidColorBrush s) return brush;
        var c = s.Color;
        var lighten = c.R + c.G + c.B < 384;
        byte Shift(byte v) => (byte)Math.Clamp(lighten ? v + 0x1F : v - 0x1F, 0, 255);
        var lifted = new SolidColorBrush(Color.FromArgb(c.A, Shift(c.R), Shift(c.G), Shift(c.B)));
        lifted.Freeze();
        return lifted;
    }
}
