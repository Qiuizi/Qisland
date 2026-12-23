using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Qisland.App;
using Qisland.Core;

namespace Qisland.App.Tests;

/// <summary>收起态 Idle / Compact 接替时序：旧层先淡到几乎不可见，新层才出现；形体弹簧照常平滑推进。</summary>
internal static class RestHandoffTests
{
    private const BindingFlags BF = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int _failed;

    private static void Check(bool cond, string msg)
    {
        if (cond) return;
        _failed++;
        Console.WriteLine("FAIL_CHECK " + msg);
    }

    public static int Run()
    {
        _failed = 0;
        // 纯函数闸门：旧层 ≥ 4% 时新层完全不显示，旧层归零后新层才完全放出。
        Check(IslandMotion.RestHandoffGate(1.0) == 0, "gate(1) == 0");
        Check(IslandMotion.RestHandoffGate(0.04) == 0, "gate(0.04) == 0");
        Check(IslandMotion.RestHandoffGate(0.0) == 1, "gate(0) == 1");
        Check(IslandMotion.RestHandoffGate(0.03) < IslandMotion.RestHandoffGate(0.01), "gate 随旧层透明度降低单调放开");

        var store = new ActivityStore();
        var island = new IslandWindow(store, warmIcons: false) { SnapshotMode = true };
        var type = typeof(IslandWindow);
        object? Field(string n) => type.GetField(n, BF)!.GetValue(island);
        void Call(string n, params object?[] a) => type.GetMethods(BF).First(m => m.Name == n && m.GetParameters().Length == a.Length).Invoke(island, a);
        void SetMode(string m) => Call("SetMode", Enum.Parse(type.GetNestedType("Mode", BindingFlags.NonPublic)!, m));
        bool Animating() => Field("_animating") is true;
        var idle = (Grid)Field("_idle")!;
        var compact = (Grid)Field("_compact")!;
        var wSpring = (Spring)Field("_w")!;
        var lastRender = TimeSpan.Zero;
        var frames = 0;
        var maxOverlap = 0.0;

        void Drive(int maxFrames)
        {
            for (var i = 0; i < maxFrames && Animating(); i++)
            {
                lastRender += TimeSpan.FromSeconds(1.0 / 60);
                var args = Activator.CreateInstance(typeof(RenderingEventArgs), BF, null, [lastRender], null);
                Call("OnRendering", null, args);
                frames++;
                // 旧层还明显可见（>4%）时，新层必须为 0；之后旧层最多只剩 4% 的残影。
                if (idle.Opacity > 0.041 && compact.Opacity > 0.041) maxOverlap = Math.Max(maxOverlap, Math.Min(idle.Opacity, compact.Opacity));
            }
        }

        try
        {
            // 让基础状态停稳在 Idle：idle 可见，compact 隐藏。
            island.SettleNow();
            Call("ApplyFrame");
            Drive(120);
            Check(idle.Opacity > 0.99 && compact.Opacity < 0.01, $"起点 Idle：idle={idle.Opacity:0.000} compact={compact.Opacity:0.000}");

            // Idle → Compact：新层在旧层降到 4% 前必须保持 0，形体宽度按弹簧逐帧过渡而非瞬跳。
            SetMode("Compact");
            Check(Animating(), "Idle→Compact 启动动画");
            var startW = wSpring.Value;
            var targetW = wSpring.Target;
            Check(Math.Abs(targetW - startW) > 10, $"Idle→Compact 目标宽 {targetW:0.0} 区别于起点 {startW:0.0}");
            Drive(3);
            Check(wSpring.Value > startW && wSpring.Value < targetW - 0.5, $"形体宽度逐帧过渡 {startW:0.0}→{wSpring.Value:0.0}→{targetW:0.0}");
            var sawCompactZeroWhileIdleVisible = false;
            for (var i = 0; i < 200 && Animating(); i++)
            {
                lastRender += TimeSpan.FromSeconds(1.0 / 60);
                var args = Activator.CreateInstance(typeof(RenderingEventArgs), BF, null, [lastRender], null);
                Call("OnRendering", null, args);
                frames++;
                if (idle.Opacity > 0.041)
                {
                    Check(compact.Opacity <= 0.0001, $"Idle 仍可见时 Compact 不出现（idle={idle.Opacity:0.000}, compact={compact.Opacity:0.000}）");
                    sawCompactZeroWhileIdleVisible = true;
                }
                if (idle.Opacity > 0.041 && compact.Opacity > 0.041) maxOverlap = Math.Max(maxOverlap, Math.Min(idle.Opacity, compact.Opacity));
            }
            Check(sawCompactZeroWhileIdleVisible, "Idle→Compact 期间存在旧层淡出、新层未出现的阶段");
            Check(!Animating() && idle.Opacity < 0.01 && compact.Opacity > 0.99, $"Idle→Compact 停稳：idle={idle.Opacity:0.000} compact={compact.Opacity:0.000}");
            Check(Math.Abs(wSpring.Value - targetW) < 0.05, $"Idle→Compact 形体停在目标宽 {wSpring.Value:0.0}");

            // Compact → Idle：反向同样先收旧层再放新层。
            SetMode("Idle");
            for (var i = 0; i < 200 && Animating(); i++)
            {
                lastRender += TimeSpan.FromSeconds(1.0 / 60);
                var args = Activator.CreateInstance(typeof(RenderingEventArgs), BF, null, [lastRender], null);
                Call("OnRendering", null, args);
                frames++;
                if (compact.Opacity > 0.041)
                    Check(idle.Opacity <= 0.0001, $"Compact 仍可见时 Idle 不出现（idle={idle.Opacity:0.000}, compact={compact.Opacity:0.000}）");
                if (idle.Opacity > 0.041 && compact.Opacity > 0.041) maxOverlap = Math.Max(maxOverlap, Math.Min(idle.Opacity, compact.Opacity));
            }
            Check(!Animating() && compact.Opacity < 0.01 && idle.Opacity > 0.99, $"Compact→Idle 停稳：idle={idle.Opacity:0.000} compact={compact.Opacity:0.000}");

            // 中途折返：淡出未完成就切回，不应把两层同时放出。
            SetMode("Compact");
            for (var i = 0; i < 5 && Animating(); i++)
            {
                lastRender += TimeSpan.FromSeconds(1.0 / 60);
                var args = Activator.CreateInstance(typeof(RenderingEventArgs), BF, null, [lastRender], null);
                Call("OnRendering", null, args);
            }
            SetMode("Idle");
            for (var i = 0; i < 200 && Animating(); i++)
            {
                lastRender += TimeSpan.FromSeconds(1.0 / 60);
                var args = Activator.CreateInstance(typeof(RenderingEventArgs), BF, null, [lastRender], null);
                Call("OnRendering", null, args);
                frames++;
                if (idle.Opacity > 0.041 && compact.Opacity > 0.041) maxOverlap = Math.Max(maxOverlap, Math.Min(idle.Opacity, compact.Opacity));
            }
            Check(maxOverlap <= 0.041, $"整个接替过程中两层同时可见均不超过 4.1%（实测 {maxOverlap:0.000}）");
            Check(idle.Opacity > 0.99 && compact.Opacity < 0.01, $"折返后回到 Idle：idle={idle.Opacity:0.000} compact={compact.Opacity:0.000}");
            Console.WriteLine($"REST_HANDOFF_OK frames={frames} maxOverlap={maxOverlap:0.000}");
        }
        finally
        {
            island.SettleNow();
            island.Close();
        }
        return _failed == 0 ? 0 : 1;
    }
}