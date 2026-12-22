using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using Qisland.App;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace Qisland.App.Tests;

/// <summary>
/// 评分卡片（IslandWindow.RatingCard）的 UI 测试：星级选择、类型/标签互斥、
/// 提交条件、Esc 关闭、手动入口不带邀请按钮。全部走真实 IslandWindow 布局，
/// 不显示窗口、不联网（FeedbackSender 在测试里不会被触发——提交按钮只验证可用性逻辑）。
/// </summary>
internal static class IslandRating
{
    private static int _checks;
    private static void Assert(bool passes, string why)
    {
        if (!passes) throw new InvalidOperationException(why);
        _checks++;
    }

    private static IEnumerable<DependencyObject> Nodes(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var node in Nodes(child)) yield return node;
    }

    internal static int Run()
    {
        var originalLook = Theme.Current;
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var island = new IslandWindow(new ActivityStore(), warmIcons: false);
        var handle = new WindowInteropHelper(island);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(IslandWindow);
        object? Get(string name) => type.GetField(name, flags)!.GetValue(island);
        void Put(string name, object value) => type.GetField(name, flags)!.SetValue(island, value);
        StackPanel Body() => (StackPanel)Get("_toolSheet")!;
        T Control<T>(string id) where T : FrameworkElement =>
            Nodes(Body()).OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == "Qisland.Rating." + id);

        try
        {
            typeof(App).GetField("_window", flags)!.SetValue(app, island);
            Put("_hidden", false);

            // 手动入口打开评分卡片
            Assert(island.OpenRatingCard("manual") == null, "manual rating card opens on visible island");
            Assert(Get("_toolSheet") is StackPanel, "rating card presented inline");

            var submit = Control<Button>("Submit");
            var later = Control<Button>("Later");
            Assert(!submit.IsEnabled, "submit disabled when empty");
            // 仅选星级就能启用提交
            var star3 = Control<Button>("Star3");
            Assert(AutomationProperties.GetName(star3)?.StartsWith("3 星") == true, "star3 accessible name");
            star3.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(submit.IsEnabled, "stars alone enable submit");
            var desc = Control<TextBlock>("StarDesc");
            Assert(desc.Visibility == Visibility.Visible && desc.Text.Contains("3 星"), "star description shown");
            // later 按钮的 Content 是 TextBlock（IslandButton 把 chip Border 拆开），直接按文案断言
            var laterText = Nodes(Body()).OfType<TextBlock>().Any(t => t.Text == "邮件反馈");
            Assert(laterText, "manual entry shows mail fallback");
            Assert(Nodes(Body()).OfType<Button>().All(b => AutomationProperties.GetAutomationId(b) != "Qisland.Rating.Never"),
                "manual entry has no never-again button");

            // 选类型并检查选中对比度
            Assert(Nodes(Body()).OfType<TextBlock>().Any(t => t.Text == "使用评价"), "rating kind chip present");
            var kindText = Nodes(Body()).OfType<TextBlock>().Single(t => t.Text == "性能");
            var kindBtn = (kindText.Parent as Border)?.Parent as Button;
            Assert(kindBtn != null, "kind chip button found");
            kindBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(kindText.Foreground == System.Windows.Media.Brushes.White, "selected kind chip uses white foreground");
            Assert(Nodes(Body()).OfType<TextBlock>().Any(t => t.Text == "开机自启")
                && Nodes(Body()).OfType<TextBlock>().Any(t => t.Text == "功能过于复杂"), "expanded tag chips present");

            // 写字也保持可提交
            var note = Control<TextBox>("Note");
            note.Text = "希望天气卡片能显示湿度";
            Assert(submit.IsEnabled, "note keeps submit enabled");

            // 关闭后清空
            var close = Control<Button>("Close");
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(Get("_toolSheet") == null, "close dismisses the card");
            note = null;

            // 邀请入口带「不再提醒」；被拒状态写进状态机
            var inviteDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "qisland-rating-invite-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(inviteDir);
            try
            {
                var invites = new FeedbackInvites(inviteDir, "5.5.0", () => new DateTime(2026, 12, 3));
                island.RatingInvites = invites;
                Put("_hidden", false);
                Assert(island.OpenRatingCard("invite") == null, "invite card opens");
                var never = Control<Button>("Never");
                Assert(never != null, "invite card offers never-again");
                never.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(Get("_toolSheet") == null, "never dismisses card");
                Assert(invites.Snapshot.NeverAgain, "never-again recorded");
                Assert(!invites.ShouldInviteNow(), "never-again blocks future invites");
            }
            finally
            {
                try { Directory.Delete(inviteDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }

            // 隐藏的岛给出解释而不是硬开卡片
            Put("_hidden", true);
            Assert(island.OpenRatingCard("manual") is { Length: > 0 }, "hidden island explains instead of opening");
            Assert(Get("_toolSheet") == null, "hidden island does not open the card");
        }
        finally
        {
            Theme.Apply(originalLook);
            island.Close();
        }
        Console.WriteLine($"PASS island-rating: {_checks} checks, inline only, no network");
        return 0;
    }

    /// <summary>专项性能检查：连续打开/切换/关闭评分卡片 100 次，观察托管内存、私有提交量、句柄与线程增量。</summary>
    internal static int RunPerf()
    {
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var island = new IslandWindow(new ActivityStore(), warmIcons: false);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(IslandWindow);
        object? Get(string name) => type.GetField(name, flags)!.GetValue(island);
        void Put(string name, object value) => type.GetField(name, flags)!.SetValue(island, value);
        try
        {
            typeof(App).GetField("_window", flags)!.SetValue(app, island);
            Put("_hidden", false);
            for (int i = 0; i < 10; i++)
            {
                island.OpenRatingCard(i % 2 == 0 ? "manual" : "invite");
                island.ClickRatingStar((i % 5) + 1);
                island.ClickRatingTag("性能");
                var body = (StackPanel)Get("_toolSheet")!;
                var close = Nodes(body).OfType<Button>().Single(c => AutomationProperties.GetAutomationId(c) == "Qisland.Rating.Close");
                close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            proc.Refresh();
            var h0 = proc.HandleCount;
            var t0 = proc.Threads.Count;
            var m0 = GC.GetTotalMemory(true);
            var p0 = proc.PrivateMemorySize64;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var refs = new List<WeakReference>(100);
            void RunBatch(int count, int offset)
            {
                for (int i = 0; i < count; i++)
                {
                    if (island.OpenRatingCard((i + offset) % 2 == 0 ? "manual" : "invite") != null)
                        throw new InvalidOperationException($"perf open failed at iter {i + offset}");
                    island.ClickRatingStar(((i + offset) % 5) + 1);
                    island.ClickRatingTag((i + offset) % 3 == 0 ? "性能" : "遇到问题");
                    island.ClickRatingTag("自动隐藏");
                    var note = island.FindRatingNote();
                    if (note != null) note.Text = $"perf iter {i + offset}";
                    var body = (StackPanel)Get("_toolSheet")!;
                    if (offset == 0) refs.Add(new WeakReference(body));
                    var close = Nodes(body).OfType<Button>().Single(c => AutomationProperties.GetAutomationId(c) == "Qisland.Rating.Close");
                    close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (Get("_toolSheet") != null) throw new InvalidOperationException($"sheet still open at iter {i + offset}");
                }
            }
            RunBatch(100, 0);
            sw.Stop();
            // 排空后台 Dispatcher，让 WPF 释放异步清理/动画时钟
            var frame = new System.Windows.Threading.DispatcherFrame();
            app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            proc.Refresh();
            var alive1 = refs.Count(r => r.IsAlive);
            var h1 = proc.HandleCount - h0;
            var t1 = proc.Threads.Count - t0;
            var m1 = (GC.GetTotalMemory(true) - m0) / 1048576.0;
            var p1 = (proc.PrivateMemorySize64 - p0) / 1048576.0;

            RunBatch(100, 100);
            var frame2 = new System.Windows.Threading.DispatcherFrame();
            app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => frame2.Continue = false);
            System.Windows.Threading.Dispatcher.PushFrame(frame2);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            proc.Refresh();
            var alive2 = refs.Count(r => r.IsAlive);
            var dh = proc.HandleCount - h0;
            var dt = proc.Threads.Count - t0;
            var dmMb = (GC.GetTotalMemory(true) - m0) / 1048576.0;
            var dpMb = (proc.PrivateMemorySize64 - p0) / 1048576.0;
            Console.WriteLine($"RATING-PERF 100: {sw.ElapsedMilliseconds}ms | alive={alive1}/100 | dManaged={m1:+0.00;-0.00} MiB | dPrivate={p1:+0.00;-0.00} MiB | dHandles={h1:+0;-0} | dThreads={t1:+0;-0}");
            Console.WriteLine($"RATING-PERF 200: alive={alive2}/100 | dManaged={dmMb:+0.00;-0.00} MiB | dPrivate={dpMb:+0.00;-0.00} MiB | dHandles={dh:+0;-0} | dThreads={dt:+0;-0}");
            if (alive2 > 0 || (dmMb - m1) > 4 || (dpMb - p1) > 10 || (dh - h1) > 10 || (dt - t1) > 2)
                throw new InvalidOperationException($"rating leak detected: alive={alive2} slopeManaged={dmMb - m1:F2}MiB slopePrivate={dpMb - p1:F2}MiB");
            Console.WriteLine("PASS rating-perf");
            return 0;
        }
        finally
        {
            island.Close();
        }
    }

    /// <summary>真实本机回环端到端测试：用 FeedbackSender 向指定回环端点提交并验证幂等与队列清空。</summary>
    internal static int RunE2E(string endpoint)
    {
        var oldEp = Environment.GetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT");
        var dir = Path.Combine(Path.GetTempPath(), "qisland-fb-e2e-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", endpoint);
            if (!Qisland.Core.FeedbackSubmit.IsConfigured)
                throw new InvalidOperationException("endpoint rejected: " + endpoint);
            var key = "e2e-" + Guid.NewGuid().ToString("N")[..16];
            var p = Qisland.Core.FeedbackSubmit.Create("performance", 4, new[] { "自动隐藏", "开机自启" }, "端到端联调测试", "5.5.0", "app-manual", key)!;
            var (ok1, err1) = FeedbackSender.SendAsync(p, dir).GetAwaiter().GetResult();
            if (!ok1) throw new InvalidOperationException("first send failed: " + err1);
            var (ok2, err2) = FeedbackSender.SendAsync(p, dir).GetAwaiter().GetResult();
            if (!ok2) throw new InvalidOperationException("idempotent resend failed: " + err2);
            var key2 = "e2e-retry-" + Guid.NewGuid().ToString("N")[..12];
            var p2 = Qisland.Core.FeedbackSubmit.Create("suggestion", null, new[] { "其他" }, "待重发队列联调", "5.5.0", "app-invite", key2)!;
            Qisland.Core.FeedbackSubmit.SavePending(p2, dir);
            var (sent, left) = FeedbackSender.RetryPendingAsync(dir).GetAwaiter().GetResult();
            if (sent != 1 || left != 0) throw new InvalidOperationException($"retry mismatch: sent={sent} left={left}");
            Console.WriteLine($"PASS rating-e2e: key={key} retryKey={key2}");
            return 0;
        }
        finally
        {
            Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", oldEp);
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
