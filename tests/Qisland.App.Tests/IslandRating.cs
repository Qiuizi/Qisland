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
            var title = Nodes(Body()).OfType<TextBlock>().FirstOrDefault(t => t.Text == "意见反馈");
            Assert(title != null, "manual entry title is unified as 意见反馈");
            Assert(Nodes(Body()).OfType<TextBlock>().Any(t => t.Text.Contains("选填")), "star label marks optional");
            Assert(later.Content is TextBlock, "manual mail fallback is a plain text link, not a peer chip");
            var laterLink = (TextBlock)later.Content;
            Assert(laterLink.Text == "邮件反馈" && laterLink.FontSize <= 12 && laterLink.Foreground == Theme.Secondary &&
                laterLink.TextDecorations.Count > 0, "manual mail fallback stays visibly low-priority");
            Assert(!submit.IsEnabled, "submit disabled when empty");
            // 仅选星级就能启用提交
            var star3 = Control<Button>("Star3");
            Assert(AutomationProperties.GetName(star3)?.StartsWith("3 星") == true, "star3 accessible name");
            star3.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(submit.IsEnabled, "stars alone enable submit");
            var desc = Control<TextBlock>("StarDesc");
            Assert(desc.Visibility == Visibility.Visible && desc.Text.Contains("3 星"), "star description shown");
            // 同星再点一次取消评分：清空描述，没有其他内容时不能提交
            star3.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(!submit.IsEnabled, "same star clicked twice cancels rating and disables empty submit");
            Assert(desc.Visibility == Visibility.Collapsed && desc.Text.Length == 0, "cancel clears star description");
            // 取消评分后保留分类/标签/正文，并可继续提交
            star3.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(desc.Text.Contains("3 星"), "cancelled star can be picked again");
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
            // 取消已选星级：清空描述，但保留分类/标签/正文，提交仍可用
            var star2 = Control<Button>("Star2");
            star2.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(desc.Visibility == Visibility.Visible && desc.Text.Contains("2 星"), "star2 selected with content");
            star2.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(desc.Visibility == Visibility.Collapsed && desc.Text.Length == 0, "second star2 click cancels and clears description");
            Assert(kindText.Foreground == System.Windows.Media.Brushes.White, "kind stays selected after star cancel");
            Assert(note.Text == "希望天气卡片能显示湿度", "note stays intact after star cancel");
            Assert(submit.IsEnabled, "note keeps submit enabled after star cancel");

            // 关闭后清空
            var close = Control<Button>("Close");
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(Get("_toolSheet") == null, "close dismisses the card");
            note = null;

            // 仅分类不算内容：没有星级/标签/正文时不能提交
            Assert(island.OpenRatingCard("manual") == null, "manual card reopens for kind-only check");
            var kindOnlyText = Nodes(Body()).OfType<TextBlock>().Single(t => t.Text == "性能");
            var kindOnlyBtn = (kindOnlyText.Parent as Border)?.Parent as Button;
            kindOnlyBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(!Control<Button>("Submit").IsEnabled, "kind alone does not enable submit (matches server empty-feedback rule)");
            island.ClickRatingTag("自动隐藏");
            Assert(Control<Button>("Submit").IsEnabled, "tag alone enables submit without stars");
            Control<Button>("Close").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(Get("_toolSheet") == null, "kind-only card closes");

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

            // 手动评分成功后也应停止主动邀请（RatingInvites.MarkRated）；设置页补发成功走 App.MarkFeedbackSubmitted()
            var markDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "qisland-rating-mark-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(markDir);
            try
            {
                app.MarkFeedbackSubmitted();
                var invitesField = typeof(App).GetField("_feedbackInvites", flags)!.GetValue(app) as FeedbackInvites;
                Assert(invitesField != null && invitesField.Snapshot.Rated, "App.MarkFeedbackSubmitted marks invite state rated (retry/settings path)");
                var manualInvites = new FeedbackInvites(markDir, "5.5.0", () => new DateTime(2026, 12, 3));
                island.RatingInvites = manualInvites;
                Put("_hidden", false);
                Assert(island.OpenRatingCard("manual") == null, "manual card opens for mark test");
                manualInvites.MarkRated();
                Assert(!manualInvites.ShouldInviteNow(), "manual rating marks rated and stops invites");
                island.FindRatingButton("Close")?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally
            {
                try { Directory.Delete(markDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }

            // 场景自动隐藏（含全屏）下主动打开：临时唤出岛并打开卡片
            Put("_hidden", true);
            Assert(island.OpenRatingCard("manual") == null, "manual entry wakes a scene-hidden island and opens the card");
            Assert(Get("_hidden") is false && Get("_toolSheet") != null, "island temporarily shown while the card is open");
            island.FindRatingButton("Close")?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(Get("_toolSheet") == null, "card closes after wake");
            // 手动隐藏仍给解释而不是硬开卡片
            Put("_manualHide", true);
            Put("_hidden", true);
            Assert(island.OpenRatingCard("manual") is { Length: > 0 }, "manually hidden island explains instead of opening");
            Assert(Get("_toolSheet") == null, "manually hidden island does not open the card");
            Put("_manualHide", false);
            Put("_hidden", false);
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

    /// <summary>真实本机回环端到端测试：卡片 UI/FeedbackSender → 回环服务端，验证来源、回执、冲突与草稿队列。</summary>
    internal static int RunE2E(string endpoint)
    {
        var oldEp = Environment.GetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT");
        var dir = Path.Combine(Path.GetTempPath(), "qisland-fb-e2e-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var oldDataDir = App.DataDir;
        var originalLook = Theme.Current;
        var oldSync = System.Threading.SynchronizationContext.Current;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            App.DataDir = dir;
            // 真实 WPF 应用中 await 会回到 Dispatcher；测试手动泵 Dispatcher 前先安装对应同步上下文。
            System.Threading.SynchronizationContext.SetSynchronizationContext(
                new System.Windows.Threading.DispatcherSynchronizationContext(System.Windows.Threading.Dispatcher.CurrentDispatcher));
            Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", endpoint);
            if (!Qisland.Core.FeedbackSubmit.IsConfigured)
                throw new InvalidOperationException("endpoint rejected: " + endpoint);
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var island = new IslandWindow(new ActivityStore(), warmIcons: false);
            try
            {
                typeof(App).GetField("_window", flags)!.SetValue(app, island);
                typeof(IslandWindow).GetField("_hidden", flags)!.SetValue(island, false);
                var invites = new FeedbackInvites(dir, "5.5.0");
                island.RatingInvites = invites;

                void PumpUntil(Func<bool> cond, string what, int timeoutMs = 8000)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    while (!cond() && sw.ElapsedMilliseconds < timeoutMs)
                    {
                        var frame = new System.Windows.Threading.DispatcherFrame();
                        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                            System.Windows.Threading.DispatcherPriority.Background, new Action(() => frame.Continue = false));
                        System.Windows.Threading.Dispatcher.PushFrame(frame);
                        if (!cond()) System.Threading.Thread.Sleep(15);
                    }
                    if (!cond()) throw new InvalidOperationException("timeout waiting for " + what + " status=" + island.RatingStatusText());
                }

                // 1) 手动评分卡片真实提交 → app-manual；成功后标记已评价（停止主动邀请）
                if (island.OpenRatingCard("manual") != null) throw new InvalidOperationException("open manual card failed");
                island.ClickRatingStar(4);
                island.ClickRatingTag("性能");
                island.FindRatingNote()!.Text = "卡片手动端到端";
                if (!island.ClickRatingSubmit()) throw new InvalidOperationException("manual submit not enabled");
                PumpUntil(() => !island.RatingSheetOpen, "manual card close after success");
                if (!invites.Snapshot.Rated) throw new InvalidOperationException("manual rating did not mark Rated");
                Console.WriteLine("E2E step1 manual card ok"); Console.Out.Flush();

                // 2) 主动邀请卡片真实提交 → app-invite
                if (island.OpenRatingCard("invite") != null) throw new InvalidOperationException("open invite card failed");
                island.ClickRatingStar(5);
                island.ClickRatingTag("自动隐藏");
                island.FindRatingNote()!.Text = "卡片邀请端到端";
                if (!island.ClickRatingSubmit()) throw new InvalidOperationException("invite submit not enabled");
                PumpUntil(() => !island.RatingSheetOpen, "invite card close after success");
                Console.WriteLine("E2E step2 invite card ok"); Console.Out.Flush();

                // 3) 未配置端点：本地保存草稿；编辑换用新幂等键并更新草稿内容，如实提示尚未发送
                Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", "off");
                if (island.OpenRatingCard("manual") != null) throw new InvalidOperationException("open manual card for draft failed");
                island.ClickRatingStar(3);
                island.FindRatingNote()!.Text = "draft-edit-e2e";
                if (!island.ClickRatingSubmit()) throw new InvalidOperationException("draft submit not enabled");
                PumpUntil(() => island.RatingStatusText().Contains("已保存到本地草稿"), "unconfigured draft saved status");
                var draftBeforeEdit = Qisland.Core.FeedbackSubmit.LoadPending(Qisland.Core.FeedbackSubmit.PendingPaths(dir)[0]);
                if (draftBeforeEdit == null || Qisland.Core.FeedbackSubmit.PendingPaths(dir).Length != 1)
                    throw new InvalidOperationException("draft not saved");
                var originalKey = draftBeforeEdit.IdempotencyKey;
                island.FindRatingNote()!.Text = "draft-edited-e2e";
                PumpUntil(() => island.RatingStatusText().Contains("尚未发送"), "edited draft status");
                if (Qisland.Core.FeedbackSubmit.PendingPaths(dir).Length != 1)
                    throw new InvalidOperationException($"edited draft should stay as exactly one rotated file, got {Qisland.Core.FeedbackSubmit.PendingPaths(dir).Length}");
                var draftAfterEdit = Qisland.Core.FeedbackSubmit.LoadPending(Qisland.Core.FeedbackSubmit.PendingPaths(dir)[0]);
                if (draftAfterEdit == null || draftAfterEdit.Note != "draft-edited-e2e" || draftAfterEdit.IdempotencyKey == originalKey)
                    throw new InvalidOperationException("edited draft content/key not rotated correctly");
                island.FindRatingButton("Close")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Console.WriteLine("E2E step3 draft edit ok"); Console.Out.Flush();

                // 新契约下编辑草稿会合法留存；清空队列，隔离步骤 4 的计数断言。
                foreach (var f in Qisland.Core.FeedbackSubmit.PendingPaths(dir)) Qisland.Core.FeedbackSubmit.TryDeletePending(f, dir);

                // 4) 未配置保存后恢复服务，再次点击提交：成功并移除同键草稿
                Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", "off");
                if (island.OpenRatingCard("manual") != null) throw new InvalidOperationException("open manual card for resubmit failed");
                island.ClickRatingStar(2);
                island.FindRatingNote()!.Text = "draft-resubmit-e2e";
                if (!island.ClickRatingSubmit()) throw new InvalidOperationException("resubmit not enabled");
                PumpUntil(() => island.RatingStatusText().Contains("已保存到本地草稿"), "resubmit draft saved");
                if (Qisland.Core.FeedbackSubmit.PendingPaths(dir).Length != 1) throw new InvalidOperationException("resubmit draft missing");
                Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", endpoint);
                if (!island.ClickRatingSubmit()) throw new InvalidOperationException("resubmit second click not enabled");
                PumpUntil(() => !island.RatingSheetOpen, "resubmit close after success");
                if (Qisland.Core.FeedbackSubmit.PendingPaths(dir).Length != 0)
                    throw new InvalidOperationException("successful direct submit left stale pending draft");
                Console.WriteLine("E2E step4 resubmit ok"); Console.Out.Flush();

                // 5) 同一幂等键同内容重放成功且只入库一次；同键改内容返回冲突且不显示成功
                var key = "e2e-" + Guid.NewGuid().ToString("N")[..16];
                var p = Qisland.Core.FeedbackSubmit.Create("performance", 4, new[] { "自动隐藏", "开机自启" }, "端到端联调测试", "5.5.0", "performance", key)!;
                var o1 = FeedbackSender.SendDetailedAsync(p, dir).GetAwaiter().GetResult();
                if (!o1.Ok) throw new InvalidOperationException("first send failed: " + o1.Error);
                var o2 = FeedbackSender.SendDetailedAsync(p, dir).GetAwaiter().GetResult();
                if (!o2.Ok) throw new InvalidOperationException("exact replay failed: " + o2.Error);
                var pChanged = p with { Note = "端到端联调测试-改内容" };
                var o3 = FeedbackSender.SendDetailedAsync(pChanged, dir).GetAwaiter().GetResult();
                if (o3.Ok || !o3.Conflict || o3.Error != "conflict")
                    throw new InvalidOperationException($"changed content same key was not rejected as conflict: ok={o3.Ok} err={o3.Error}");

                // 6) 待重发队列重试成功只删对应项
                var key2 = "e2e-retry-" + Guid.NewGuid().ToString("N")[..12];
                var p2 = Qisland.Core.FeedbackSubmit.Create("suggestion", null, new[] { "其他" }, "待重发队列联调", "5.5.0", "invite", key2)!;
                Qisland.Core.FeedbackSubmit.SavePending(p2, dir);
                var report = FeedbackSender.RetryPendingDetailedAsync(dir).GetAwaiter().GetResult();
                if (report.Sent != 1 || report.Left != 0) throw new InvalidOperationException($"retry mismatch: sent={report.Sent} left={report.Left}");
                app.MarkFeedbackSubmitted();
                Console.WriteLine($"PASS rating-e2e: cardManual+cardInvite+draftEdit+resubmit+conflict+retry key={key} retryKey={key2}");
                Console.Out.Flush();
                return 0;
            }
            finally
            {
                Console.WriteLine("E2E closing island..."); Console.Out.Flush();
                island.Close();
                Console.WriteLine("E2E closed island"); Console.Out.Flush();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", oldEp);
            App.DataDir = oldDataDir;
            Theme.Apply(originalLook);
            System.Threading.SynchronizationContext.SetSynchronizationContext(oldSync);
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
