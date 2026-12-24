using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Qisland.App;
using Qisland.Core;

namespace Qisland.App.Tests;

/// <summary>收起态 Idle / Compact 接替时序：旧层先淡到几乎不可见，新层才出现；形体弹簧照常平滑推进。
/// 闸门按上一帧实际可见度串行推进，覆盖动画中断、反向、中途进入 Expanded 及快速重复切换；
/// 回归统计不排除任何 Mode（包括 Expanded）。</summary>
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
        string ModeName() => Field("_mode")?.ToString() ?? "?";
        bool Animating() => Field("_animating") is true;
        var idle = (Grid)Field("_idle")!;
        var compact = (Grid)Field("_compact")!;
        var wSpring = (Spring)Field("_w")!;
        var lastRender = TimeSpan.Zero;
        var frames = 0;
        var maxOverlap = 0.0;      // 两层同时 >4.1% 时的较小值（应始终为 0）
        var worstPair = 0.0;       // 任意帧两层较小透明度（不得超过 4.01%）
        const double Dt = 1.0 / 120;
        const double Limit = 0.0401;

        void Observe(string ctx)
        {
            frames++;
            var i = idle.Opacity;
            var c = compact.Opacity;
            var pair = Math.Min(i, c);
            if (pair > worstPair) worstPair = pair;
            if (i > 0.041 && c > 0.041) maxOverlap = Math.Max(maxOverlap, pair);
            Check(!(i > Limit && c > Limit),
                $"{ctx} [{ModeName()}] 两层同时超过 4%：idle={i:0.000} compact={c:0.000} frame={frames}");
        }

        void Frame(string ctx)
        {
            lastRender += TimeSpan.FromSeconds(Dt);
            var args = Activator.CreateInstance(typeof(RenderingEventArgs), BF, null, [lastRender], null);
            Call("OnRendering", null, args);
            Observe(ctx);
        }

        void Drive(int maxFrames, string ctx)
        {
            for (var i = 0; i < maxFrames && Animating(); i++) Frame(ctx);
        }

        void WaitMs(int ms, string ctx)
        {
            var n = (int)Math.Ceiling(ms / 1000.0 / Dt);
            for (var i = 0; i < n && Animating(); i++) Frame(ctx);
        }

        try
        {
            // 让基础状态停稳在 Idle：idle 可见，compact 隐藏。
            island.SettleNow();
            Call("ApplyFrame");
            Observe("初始 ApplyFrame");
            Drive(240, "初始 Idle");
            Check(idle.Opacity > 0.99 && compact.Opacity < 0.01, $"起点 Idle：idle={idle.Opacity:0.000} compact={compact.Opacity:0.000}");

            // Idle → Compact：新层在旧层降到 4% 前必须保持 0，形体宽度按弹簧逐帧过渡而非瞬跳。
            SetMode("Compact");
            Check(Animating(), "Idle→Compact 启动动画");
            var startW = wSpring.Value;
            var targetW = wSpring.Target;
            Check(Math.Abs(targetW - startW) > 10, $"Idle→Compact 目标宽 {targetW:0.0} 区别于起点 {startW:0.0}");
            for (var i = 0; i < 3; i++) Frame("Idle→Compact 起始");
            Check(wSpring.Value > startW && wSpring.Value < targetW - 0.5, $"形体宽度逐帧过渡 {startW:0.0}→{wSpring.Value:0.0}→{targetW:0.0}");
            var sawCompactZeroWhileIdleVisible = false;
            for (var i = 0; i < 400 && Animating(); i++)
            {
                Frame("Idle→Compact");
                if (idle.Opacity > Limit)
                {
                    Check(compact.Opacity <= 0.0001, $"Idle 仍可见时 Compact 不出现（idle={idle.Opacity:0.000}, compact={compact.Opacity:0.000}）");
                    sawCompactZeroWhileIdleVisible = true;
                }
            }
            Check(sawCompactZeroWhileIdleVisible, "Idle→Compact 期间存在旧层淡出、新层未出现的阶段");
            Check(!Animating() && idle.Opacity < 0.01 && compact.Opacity > 0.99, $"Idle→Compact 停稳：idle={idle.Opacity:0.000} compact={compact.Opacity:0.000}");
            Check(Math.Abs(wSpring.Value - targetW) < 0.05, $"Idle→Compact 形体停在目标宽 {wSpring.Value:0.0}");

            // Compact → Idle：反向同样先收旧层再放新层。
            SetMode("Idle");
            for (var i = 0; i < 400 && Animating(); i++)
            {
                Frame("Compact→Idle");
                if (compact.Opacity > Limit)
                    Check(idle.Opacity <= 0.0001, $"Compact 仍可见时 Idle 不出现（idle={idle.Opacity:0.000}, compact={compact.Opacity:0.000}）");
            }
            Check(!Animating() && compact.Opacity < 0.01 && idle.Opacity > 0.99, $"Compact→Idle 停稳：idle={idle.Opacity:0.000} compact={compact.Opacity:0.000}");

            // 中途折返：淡出未完成就切回，不应把两层同时放出。
            SetMode("Compact");
            for (var i = 0; i < 8 && Animating(); i++) Frame("折返前 Idle→Compact");
            SetMode("Idle");
            Drive(400, "折返 Idle");
            Check(idle.Opacity > 0.99 && compact.Opacity < 0.01, $"折返后回到 Idle：idle={idle.Opacity:0.000} compact={compact.Opacity:0.000}");

            // 复验点：时间与锁定提示交接途中突然进入 Expanded（25/40/60/80/100/120/145/170 ms）。
            // 不按 Mode 过滤任何帧：Expanded 中 Idle 与 Compact 仍不得同时 >4%，且已被遮蔽的 Compact 不得恢复。
            foreach (var wait in new[] { 25, 40, 60, 80, 100, 120, 145, 170 })
            {
                SetMode("Idle");
                island.SettleNow();
                Call("ApplyFrame");
                Observe("中断组复位");
                Check(idle.Opacity > 0.99 && compact.Opacity < 0.01, $"中断组 {wait}ms 复位 Idle：idle={idle.Opacity:0.000} compact={compact.Opacity:0.000}");
                SetMode("Compact");
                WaitMs(wait, $"锁提示交接 {wait}ms");
                Check(Animating(), $"锁提示交接 {wait}ms 应仍在动画中");
                var wBefore = wSpring.Value;
                SetMode("Expanded");
                Check(Animating(), $"交接 {wait}ms 后进入 Expanded 启动动画");
                Frame($"交接 {wait}ms→Expanded 第1帧");
                var wAfter = wSpring.Value;
                Check(Math.Abs(wAfter - wBefore) < Math.Abs(wSpring.Target - wBefore),
                    $"进入 Expanded 仍是弹簧过渡而非瞬跳（{wBefore:0.0}→{wAfter:0.0}→{wSpring.Target:0.0}）");
                if (idle.Opacity > Limit)
                    Check(compact.Opacity <= 0.0001, $"交接 {wait}ms 切入 Expanded 后旧的遮蔽关系保持：idle={idle.Opacity:0.000} compact={compact.Opacity:0.000}");
                Drive(480, $"交接 {wait}ms→Expanded");
                Check(!Animating(), $"交接 {wait}ms→Expanded 动画停稳");
                Check(idle.Opacity < 0.01 && compact.Opacity < 0.01, $"Expanded 停稳后收起层不残留：idle={idle.Opacity:0.000} compact={compact.Opacity:0.000}");
            }

            // 交接中途进入 Expanded，再反向回到 Idle / 再切 Compact：不得把已遮蔽的层突然放出，也不得突然消失。
            SetMode("Idle");
            island.SettleNow();
            Call("ApplyFrame");
            SetMode("Compact");
            WaitMs(60, "反向矩阵 Idle→Compact");
            SetMode("Expanded");
            WaitMs(40, "反向矩阵 →Expanded");
            SetMode("Idle");
            var first = true;
            for (var i = 0; i < 14 && Animating(); i++, first = false)
            {
                Frame("反向矩阵 Expanded→Idle");
                if (first)
                {
                    Check(idle.Opacity > 0.01, $"回到 Idle 后旧 Idle 层重新可见：idle={idle.Opacity:0.000}");
                    Check(compact.Opacity <= 0.0001, $"回到 Idle 不把已遮蔽的 Compact 放出：idle={idle.Opacity:0.000} compact={compact.Opacity:0.000}");
                }
            }
            SetMode("Expanded");
            Drive(480, "反向矩阵 再回 Expanded");
            SetMode("Compact");
            for (var i = 0; i < 12 && Animating(); i++) Frame("反向矩阵 Expanded→Compact");
            SetMode("Idle");
            Drive(480, "反向矩阵 再回 Idle");
            Check(idle.Opacity > 0.99 && compact.Opacity < 0.01, $"反向矩阵收尾 Idle：idle={idle.Opacity:0.000} compact={compact.Opacity:0.000}");

            // 快速重复切换：在交接、展开、收起动画中间连续改目标，逐帧检查所有可见状态（含 Expanded）。
            var rng = new Random(55);
            string[] targets = ["Idle", "Compact", "Expanded"];
            for (var round = 0; round < 18; round++)
            {
                var pick = targets[rng.Next(targets.Length)];
                SetMode(pick);
                var hops = rng.Next(1, 4);
                for (var h = 0; h < hops; h++)
                {
                    var ms = rng.Next(15, 135);
                    WaitMs(ms, $"快速切换 r{round} {ModeName()}");
                    var next = targets[rng.Next(targets.Length)];
                    SetMode(next);
                }
            }
            SetMode("Idle");
            Drive(480, "快速切换收尾 Idle");
            Check(idle.Opacity > 0.99 && compact.Opacity < 0.01, $"快速切换后停在 Idle：idle={idle.Opacity:0.000} compact={compact.Opacity:0.000}");

            Check(worstPair <= Limit, $"所有帧两层较小透明度均不超过 4%（实测最大 {worstPair:0.000}）");
            Check(maxOverlap <= 0.041, $"整个接替与中断过程中两层同时可见均不超过 4.1%（实测 {maxOverlap:0.000}）");
            Console.WriteLine($"REST_HANDOFF_OK frames={frames} maxOverlap={maxOverlap:0.000} worstPair={worstPair:0.000}");
        }
        finally
        {
            island.SettleNow();
            island.Close();
        }
        return _failed == 0 ? 0 : 1;
    }
}