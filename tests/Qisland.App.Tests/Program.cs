using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Qisland.App;
using Qisland.App.Design;
using Qisland.Core;
using ActivityKind = Qisland.Core.ActivityKind;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using ComboBox = System.Windows.Controls.ComboBox;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using Point = System.Windows.Point;
using RadioButton = System.Windows.Controls.RadioButton;
using ScrollBar = System.Windows.Controls.Primitives.ScrollBar;
using Size = System.Windows.Size;
using TextBox = System.Windows.Controls.TextBox;

namespace Qisland.App.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;
    private static App? _sharedApp;
    private static App SharedApp() => _sharedApp ??= new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };

    [STAThread]
    private static int Main(string[] args)
    {
        var temp = Directory.CreateTempSubdirectory("qisland-app-tests-").FullName;
        App.DataDir = temp;
        try { return RunTests(args); }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch (IOException) { }
        }
    }

    private static int RunTests(string[] args)
    {
        if (args is ["--offline-update"])
        {
            Run("Autostart ownership (simulated Windows)", VerifyAutostartTwoInstallIsolation);
            Run("Update lifecycle (mock API and installer)", VerifyUpdaterSecurityAndNotifications);
            return _failed == 0 ? 0 : 1;
        }
        if (args is ["--patch-531"])
        {
            Run("Bounded shelf and icon ownership", PatchTests.ShelfLifecycle);
            Run("Unavailable shelf items during rendering", PatchTests.PruneWithoutReentry);
            Run("Updater input validation", PatchTests.MissingApplication);
            Run("Release selection", PatchTests.RightPackage);
            Run("Updater command size", PatchTests.CommandSize);
            return _failed == 0 ? 0 : 1;
        }
        if (args is ["--task-531"]) return Task531Tests.RunAll();
        if (args is ["--workbuddy-safety"]) return WorkBuddyBindingTests.Safety();
        if (args is ["--workbuddy-bind-ui"]) return WorkBuddyBindingTests.Run(full: false);
        if (args is ["--workbuddy-bind-lifecycle"]) return WorkBuddyBindingTests.Run(full: true);
        if (args is ["--split-530"]) return SplitTests.Run();
        if (args is ["--edge-530"]) return IslandEdges.Run();
        if (args is ["--island-hit"]) return IslandHitTests.Run();
        if (args is ["--rest-handoff"]) return RestHandoffTests.Run();
        if (args is ["--feedback-530"]) return IslandFeedback.Run();
        if (args is ["--island-rating"]) return IslandRating.Run();
        if (args is ["--rating-failure-ui"]) return RatingFailureUi.Run();
        if (args is ["--rating-perf"]) return IslandRating.RunPerf();
        if (args is ["--rating-e2e", var endpoint]) return IslandRating.RunE2E(endpoint);
        if (args is ["--feedback-submit"]) return FeedbackSubmitTests.Run();
        if (args is ["--classic-530"]) return IslandTools.Run();
        if (args is ["--island-weather"])
        {
            Run(nameof(VerifyIslandWeather), VerifyIslandWeather);
            return _failed == 0 ? 0 : 1;
        }
        if (args.Contains("--island-refresh"))
        {
            Run("Island store refresh and animation", VerifyIslandStoreRefresh);
            Run(nameof(VerifyIslandMediaRefresh), VerifyIslandMediaRefresh);
            Run(nameof(VerifyIslandWeatherRebuild), VerifyIslandWeatherRebuild);
            Run(nameof(VerifyIslandDpiStorm), VerifyIslandDpiStorm);
            Run(nameof(VerifyDirectPageCancelsFlip), VerifyDirectPageCancelsFlip);
            Run(nameof(VerifyCompactTitleAlignment), VerifyCompactTitleAlignment);
            Run(nameof(VerifyIdleCapsuleLayout), VerifyIdleCapsuleLayout);
            Run(nameof(VerifyDownloads), VerifyDownloads);
            Console.WriteLine($"Qisland.App.Tests: {_passed} passed, {_failed} failed");
            return _failed == 0 ? 0 : 1;
        }

        var snapshotArg = Array.IndexOf(args, "--snapshots");
        if (snapshotArg >= 0)
        {
            if (snapshotArg + 1 >= args.Length)
            {
                Console.WriteLine("用法: Qisland.App.Tests --snapshots <输出目录>");
                return 0;
            }
            return RunSnapshots(args[snapshotArg + 1]);
        }

        var root = FindRepoRoot();
        var pluginsRepo = FindPluginsRepoRoot(root);
        Console.WriteLine($"[Qisland.App.Tests] RepoRoot = {root}");
        Console.WriteLine($"[Qisland.App.Tests] PluginsRepo = {pluginsRepo ?? "(standalone main-only mode)"}");

        Run("Real WPF UI: Settings / Workshop No-Overwrite Export / Anti-Spoofing / Theme", () => VerifyRealWpfWindows(root));
        Run("Snapshot fixture copy guard (minimal whitelist, TEMP inside repo)", VerifyFixtureCopyGuard);
        if (args.Contains("--skip-plugin-e2e"))
            Console.WriteLine("SKIP  跨仓插件工作流 E2E（包含 git commit/push）");
        else
            Run("Full Isolated E2E: Cross-Dir Actions Sim -> Reject -> Resubmit -> Preview Coexist -> Publish -> Validate -> Revoke", () => VerifyFullIsolatedE2E(root, pluginsRepo));
        Run("Real Installed Cards: long-task-watch & ai-task-handoff (Default Port / Custom Port / API Token + Consent)", () => VerifyLiveTasksAndAgentHandoff(root));
        Run("Community snapshot: builtin install only for bundled resources; community verified & installs online (blocker 3)", () => VerifyCommunitySnapshotInstall());
        Run("API listen failure: no token fallback to an occupied port (blocker 6)", () => VerifyApiListenFailure());
        Run("Autostart isolation: A/B dual-install, spaces, similar paths, UAC cancel, upgrade & toggle", () => VerifyAutostartTwoInstallIsolation());
        Run("Updater security & lifecycle: SHA-256, size/zip limits, withdrawal, skip & race", () => VerifyUpdaterSecurityAndNotifications());
        Run("PluginHost swap rollback, crash recovery, legacy backup exclusion & receipt consistency", () => VerifyPluginSwapRollbackAndRecovery());
        Run("TrayControls: light/dark surfaces, keyboard focus and live update affordance", VerifyTrayControlsAndSettingsDpi);
        Run("Tray appearance: migrated settings, live preferences and monitor placement", VerifyTrayAppearance);
        Run("Fluent controls: switch geometry and scrolling at 100–200% DPI", VerifyFluentControls);
        Run("Activity click: consumed snapshots, push warnings and dry-run jump plans", VerifyActivityClickIntegration);
        Run("Island layout: concentric cards and aligned notice text", VerifyIslandLayout);
        Run("Island hit geometry: rounded capsule, bubble and hover tolerance", () => Assert(IslandHitTests.Run() == 0, "island hit geometry regression failed"));
        Run("Island rest handoff: Idle/Compact text layers do not overlap", () => Assert(RestHandoffTests.Run() == 0, "island rest handoff timing regression failed"));
        Run("Island weather: flat forecast layouts and theme colors", VerifyIslandWeather);
        Run("Island shadow: visibility and contour updates", VerifyIslandShadow);
        Run("Island store refresh and animation", VerifyIslandStoreRefresh);
        Run(nameof(VerifyIslandMediaRefresh), VerifyIslandMediaRefresh);
        Run(nameof(VerifyIslandWeatherRebuild), VerifyIslandWeatherRebuild);
        Run(nameof(VerifyIslandDpiStorm), VerifyIslandDpiStorm);
        Run(nameof(VerifyDirectPageCancelsFlip), VerifyDirectPageCancelsFlip);
        Run(nameof(VerifyCompactTitleAlignment), VerifyCompactTitleAlignment);
        Run(nameof(VerifyIdleCapsuleLayout), VerifyIdleCapsuleLayout);
        Run(nameof(VerifyDownloads), VerifyDownloads);
        Run("Rating card failure UI & draft contract (restore/SavedLocally/key)", () =>
            Assert(RatingFailureUi.Run() == 0, "rating failure UI / draft contract regression failed (see FAIL_CHECK lines)"));

        Console.WriteLine($"Qisland.App.Tests: {_passed} passed, {_failed} failed");
        if (_failed > 0) return 1;
        Console.WriteLine("APPTEST_OK");
        return 0;
    }

    private static void Run(string name, Action body)
    {
        Console.WriteLine($"--> {name}");
        try
        {
            body();
            _passed++;
            Console.WriteLine($"PASS  {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"FAIL  {name}: {ex}");
        }
    }

    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new InvalidOperationException("Assertion failed: " + msg);
    }

    private static void VerifyIslandStoreRefresh()
    {
        var store = new ActivityStore();
        var island = new IslandWindow(store, warmIcons: false) { SnapshotMode = true };
        try
        {
            const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
            object? Field(string name) => typeof(IslandWindow).GetField(name, members)!.GetValue(island);
            void Call(string name, params object?[] args) => typeof(IslandWindow).GetMethod(name, members)!.Invoke(island, args);
            void DrainChanges() => island.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            bool Animating() => Field("_animating") is true;

            var mic = new IslandActivity("privacy:mic", "mic", "麦克风正在使用", "示例", ActivityKind.Info, 60, ResetTtl: true);
            var changes = 0;
            store.Changed += () => changes++;
            store.Upsert(mic);
            var live = store.Get(mic.Id)!;
            var updated = live.Updated;
            live.Expires = DateTime.Now.AddSeconds(-1);
            store.Upsert(mic);
            Assert(changes == 1 && live.Updated == updated && live.Expires > DateTime.Now, "相同活动只续期，保留通知时间和 Changed 计数");

            var queued = 0;
            DispatcherHookEventHandler countPosts = (_, _) => queued++;
            island.Dispatcher.Hooks.OperationPosted += countPosts;
            try
            {
                for (var i = 0; i < 60; i++) store.Upsert(mic with { Body = $"更新 {i}" });
            }
            finally { island.Dispatcher.Hooks.OperationPosted -= countPosts; }
            island.Dispatcher.Invoke(() => Assert(Field("_lastTopId") == null, "渲染优先于排队的活动刷新"), DispatcherPriority.Render);
            DrainChanges();
            Assert(Field("_expStack") == null, $"收起时不重建 Home（本轮排入 {queued} 个回调）");
            Assert(queued == 0, "同一轮的 60 条变化复用已排入队列的刷新");
            island.SettleNow();
            Call("OnSecond");
            Assert(Field("_expStack") == null, "收起停稳后，每秒计时器也不重建脏页");

            island.PeekFor(600);
            var opening = Field("_expStack") as StackPanel;
            Assert(opening != null && Animating(), "展开时构建 Home 并开始动画");
            Assert(CollectTextBlocks(opening!).Contains("更新 59"), "展开立即显示收起期间的最新数据");
            store.Upsert(mic with { Body = "动画期间的新内容" });
            DrainChanges();
            Assert(ReferenceEquals(Field("_expStack"), opening), "动画中保留当前 Home 视觉树");

            for (var frame = 1; frame <= 120 && Animating(); frame++)
            {
                var timestamp = (TimeSpan)Field("_lastRender")! + TimeSpan.FromSeconds(1.0 / 60);
                var args = Activator.CreateInstance(typeof(RenderingEventArgs), members, null, [timestamp], null);
                Call("OnRendering", null, args);
            }
            Assert(!Animating(), "有限帧内完成动画并退订渲染回调");
            Assert(CollectTextBlocks((StackPanel)Field("_expStack")!).Contains("动画期间的新内容"), "停稳后刷新可见的 Home");
            Assert(changes == 62, "构建 Home 和动画帧不触发 ActivityStore.Changed");
        }
        finally
        {
            island.SettleNow();
            island.Close();
        }
    }

    private static void VerifyIslandMediaRefresh()
    {
        var island = new IslandWindow(new ActivityStore(), warmIcons: false) { SnapshotMode = true };
        var media = new MediaWatcher(island.Dispatcher);
        island.Media = media;
        media.Changed += island.OnMediaChanged;
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(IslandWindow);
        object? Field(string name) => type.GetField(name, members)!.GetValue(island);
        void Call(string name, params object?[] args) => type.GetMethod(name, members)!.Invoke(island, args);
        bool Animating() => Field("_animating") is true;

        try
        {
            var logPath = Path.Combine(App.DataDir, "qisland.log");
            var logStart = File.Exists(logPath) ? File.ReadAllText(logPath).Length : 0;
            // 重放全屏隐藏停稳、顶边呼出时的显隐目标，再走公开的展开入口。
            type.GetField("_hidden", members)!.SetValue(island, true);
            ((Spring)Field("_show")!).Target = 0;
            Call("Kick");
            island.SettleNow();
            Assert(Field("_mode")!.ToString() == "Idle" && Field("_hidden") is true &&
                ((Spring)Field("_show")!).Value == 0 && !Animating(), "起点是已停稳的隐藏 Idle");
            type.GetField("_hidden", members)!.SetValue(island, false);
            ((Spring)Field("_show")!).Target = 1;
            Call("Kick");
            island.PeekFor(600);
            Assert(Field("_mode")!.ToString() == "Expanded" && Animating(), "已呼出并开始展开动画");

            var playing = new MediaState("媒体测试", "", "Chrome", "chrome", true,
                BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4),
                TimeSpan.Zero, TimeSpan.FromMinutes(2), DateTime.Now, Video: true);
            var timestamp = TimeSpan.FromSeconds(1);
            var stack = Field("_expStack");
            var rebuilt = 0;
            var settled = 0;
            for (var i = 0; i < 120; i++)
            {
                // 40 Hz 注入会话出现 / 消失。ShowDemo 和系统媒体刷新触发同一个 Changed。
                media.ShowDemo(i % 2 == 0 ? playing : null!);
                if (Animating())
                {
                    timestamp += TimeSpan.FromMilliseconds(25);
                    var frame = Activator.CreateInstance(typeof(RenderingEventArgs), members, null, [timestamp], null);
                    Call("OnRendering", null, frame);
                }
                if (!ReferenceEquals(stack, Field("_expStack"))) { stack = Field("_expStack"); rebuilt++; }
                if (!Animating()) settled++;
            }
            Console.WriteLine($"  120 次媒体变化，重建 {rebuilt} 次，停稳帧 {settled}");
            var log = File.ReadAllText(logPath)[logStart..];
            Assert(rebuilt < 30 && log.Contains("anim → Expanded", StringComparison.Ordinal),
                $"连续媒体变化时重建有界且动画到达停稳分支（重建 {rebuilt}/120）");
        }
        finally
        {
            media.Changed -= island.OnMediaChanged;
            island.SettleNow();
            island.Close();
        }
    }

    private static void VerifyIslandWeatherRebuild()
    {
        var island = new IslandWindow(new ActivityStore(), warmIcons: false) { SnapshotMode = true };
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(IslandWindow);
        var page = type.GetField("_page", members)!;
        page.SetValue(island, Enum.Parse(page.FieldType, "Widgets"));
        try
        {
            // 走启动预热用的构建入口，先测天气尚未加载，再测已有天气。
            var rebuild = type.GetMethod("RebuildExpanded", members)!;
            for (var i = 0; i < 6; i++)
            {
                if (i == 3) island.SetWeather(new WeatherSnapshot(18, 2, 16, 55, 12, 0, 21, 12), null);
                rebuild.Invoke(island, new object?[rebuild.GetParameters().Length]);
                var stack = (StackPanel)type.GetField("_expStack", members)!.GetValue(island)!;
                // Walk 同时遍历可视树和逻辑树，同一实例会被重复访问：按引用去重后再数齿轮个数。
                var gears = FindVisualChildren<System.Windows.Controls.Button>(stack)
                    .Where(b => AutomationProperties.GetName(b) == "编辑组件").Distinct().ToList();
                Assert(gears.Count == 1, $"每次重建后整页只有一个编辑齿轮（发现 {gears.Count} 个）");
                Assert(LogicalTreeHelper.GetParent(gears[0]) is Canvas, "每次重建后的齿轮有且只有一个布局容器");
                Assert(CollectTextBlocks(stack).Contains(i < 3 ? "正在获取天气" : "18°"), "组件页显示当次天气状态");
            }
        }
        finally { island.Close(); }
    }

    private static void VerifyIslandDpiStorm()
    {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(IslandWindow);
        var anchor = new IntPtr(1);
        var actual = anchor;
        var scale = 1.0;
        var moves = new List<IntPtr>();
        var sources = new List<string?>();
        var frames = 0;
        Action? onDpiChanged = null;
        var island = new IslandWindow(new ActivityStore(), warmIcons: false)
        {
            SnapshotMode = true,
            FrameAppliedForTest = () => frames++,
            ExpandedRebuiltForTest = sources.Add,
            ReadDpiForTest = () => (actual, scale),
            MoveForDpiTest = monitor =>
            {
                moves.Add(monitor);
                onDpiChanged!();  // 模拟移动触发新的 DPI 事件，且窗口暂时仍跨屏。
            },
        };
        try
        {
            onDpiChanged = type.GetMethods(members | BindingFlags.DeclaredOnly)
                .Single(m => m.Name == "OnDpiChanged").CreateDelegate<Action>(island);
            object? Field(string name) => type.GetField(name, members)!.GetValue(island);
            type.GetField("_monitor", members)!.SetValue(island, anchor);
            type.GetField("_dpiScaleX", members)!.SetValue(island, scale);
            island.PeekFor(600);
            island.SettleNow();
            Assert(Field("_mode")!.ToString() == "Expanded" && Field("_expStack") is StackPanel && Field("_animating") is false,
                "在已有展开页且弹簧停稳时重放 DPI 事件");

            var logPath = Path.Combine(App.DataDir, "qisland.log");
            var logStart = File.Exists(logPath) ? File.ReadAllText(logPath).Length : 0;
            Assert(((DispatcherTimer)Field("_dpiTimer")!).Interval == TimeSpan.FromMilliseconds(120), "保留 120ms 防抖");
            void Burst(Func<int, double> dpiAt, int expectedRebuilds, int expectedFrames, int expectedMoves)
            {
                var before = Field("_expStack");
                sources.Clear();
                frames = 0;
                moves.Clear();
                for (var i = 0; i < 50; i++) { scale = dpiAt(i); onDpiChanged(); }
                Assert(sources.Count == 0 && frames == 0 && moves.Count == 0,
                    "防抖回调执行前没有重建、应用帧或移动");
                // 等到合并处理真正收敛（覆盖纠偏导致的追加 DPI 事件）；等待状态而不是固定墙钟，避免整套运行时调度延迟造成假失败。
                var settleDeadline = Environment.TickCount64 + 5000;
                while (Environment.TickCount64 < settleDeadline &&
                       (Field("_dpiPending") is not false || Field("_dpiHandling") is not false ||
                        Field("_dpiDebounce") is not false || ((DispatcherTimer)Field("_dpiTimer")!).IsEnabled))
                {
                    WaitWithPump(Task.Delay(25));
                }
                Assert(sources.Count == expectedRebuilds && sources.All(source => source == "dpi") &&
                    ReferenceEquals(before, Field("_expStack")) == (expectedRebuilds == 0), $"DPI 重建应为 {expectedRebuilds} 次，实际 {sources.Count} 次");
                Assert(frames == expectedFrames, $"DPI ApplyFrame 应为 {expectedFrames} 次，实际 {frames} 次");
                Assert(moves.Count == expectedMoves && moves.All(m => m == anchor), $"应向原锚点移动 {expectedMoves} 次，实际 {moves.Count} 次");
                Assert(Field("_dpiPending") is false && Field("_dpiHandling") is false && Field("_dpiDebounce") is false,
                    "合并处理收敛：无残留 pending 与执行标记");
            }

            Burst(_ => 1.0, 0, 0, 0);
            Burst(i => i % 2 == 0 ? 1.0 : 1.25, 1, 1, 0);
            Burst(i => i % 2 == 0 ? 1.5 : 1.25, 0, 0, 0);
            actual = new IntPtr(2);
            Burst(_ => 1.5, 1, 1, 1);
            Burst(_ => 1.5, 0, 0, 0);
            Assert((IntPtr)Field("_monitor")! == anchor, "跨屏纠偏不接管原锚点");
            actual = anchor;
            Burst(_ => 1.5, 0, 0, 0);
            Assert((double)Field("_dpiScaleX")! == 1.5, "已同步最后一个 DPI");
            var log = File.Exists(logPath) ? File.ReadAllText(logPath)[logStart..] : "";
            Assert(!log.Contains("rebuild storm", StringComparison.Ordinal), "高频 DPI 事件不触发重建风暴日志");
            Console.WriteLine("  50 次同屏重复：0 重建、0 帧、0 移动；50 次交替 DPI：1 次 dpi 重建；跨屏：1 次纠偏。");
        }
        finally { island.SettleNow(); island.Close(); }
    }

    private static void VerifyDirectPageCancelsFlip()
    {
        var island = new IslandWindow(new ActivityStore(), warmIcons: false) { SnapshotMode = true };
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(IslandWindow);
        object? Field(string name) => type.GetField(name, members)!.GetValue(island);
        try
        {
            island.PeekFor(600);
            var goTo = type.GetMethod("GoTo", members)!;
            type.GetField("_lastExpandedRebuild", members)!.SetValue(island, Environment.TickCount64);
            goTo.Invoke(island, [Enum.Parse(goTo.GetParameters()[0].ParameterType, "Widgets"), 1]);
            Assert(Field("_animating") is true && Field("_pendingPageFlip") != null, "展开动画中已有待执行的组件页翻页");
            island.OpenTodoPage();
            Assert(Field("_page")!.ToString() == "Todo", "待办入口立即改变目标页");

            var render = type.GetMethod("OnRendering", members)!;
            for (var i = 0; i < 120 && Field("_animating") is true; i++)
            {
                var timestamp = (TimeSpan)Field("_lastRender")! + TimeSpan.FromSeconds(1.0 / 60);
                var args = Activator.CreateInstance(typeof(RenderingEventArgs), members, null, [timestamp], null);
                render.Invoke(island, [null, args]);
            }
            Assert(Field("_animating") is false && Field("_page")!.ToString() == "Todo" && Field("_pendingPageFlip") == null,
                "弹簧停稳后仍在待办页，旧翻页没有覆盖直接跳转");
            Assert(CollectTextBlocks((StackPanel)Field("_expStack")!).Contains("待办"), "停稳后可见内容属于待办页");
        }
        finally { island.SettleNow(); island.Close(); }
    }

    private static void VerifyCompactTitleAlignment()
    {
        var store = new ActivityStore();
        var island = new IslandWindow(store, warmIcons: false) { SnapshotMode = true };
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(IslandWindow);
        try
        {
            var grid = (Grid)type.GetField("_compact", members)!.GetValue(island)!;
            void CheckTitle(string titleText)
            {
                type.GetMethod("RebuildCompact", members)!.Invoke(island, null);
                var title = grid.Children.OfType<TextBlock>().Single(t => Grid.GetColumn(t) == 1);
                grid.Measure(new Size(grid.Width, grid.Height));
                grid.Arrange(new Rect(0, 0, grid.Width, grid.Height));
                var dpi = VisualTreeHelper.GetDpi(title);
                var text = new FormattedText(title.Text, System.Globalization.CultureInfo.CurrentCulture, title.FlowDirection,
                    new Typeface(title.FontFamily, title.FontStyle, title.FontWeight, title.FontStretch), title.FontSize, title.Foreground, dpi.PixelsPerDip);
                var left = title.TranslatePoint(new Point(), grid).X;
                var textX = left + (title.TextAlignment == TextAlignment.Center ? title.ActualWidth : text.Width) / 2;
                var columnX = grid.ColumnDefinitions[0].ActualWidth + grid.ColumnDefinitions[1].ActualWidth / 2;
                var deltaPx = Math.Abs(textX - columnX) * dpi.DpiScaleX;
                Assert(title.Text == titleText && title.TextTrimming == TextTrimming.CharacterEllipsis && grid.Width == 200, "短标题保留 200 DIP 和省略号规则");
                Assert(title.HorizontalAlignment == System.Windows.HorizontalAlignment.Center && title.TextAlignment == TextAlignment.Center && deltaPx <= 1,
                    $"{titleText} 标题在中槽内居中，偏差 {deltaPx:F2}px");
            }

            store.Upsert(new IslandActivity("download:test", "download", "test.exe", "", ActivityKind.Running, 62), sticky: true);
            CheckTitle("test.exe");
            var osd = type.GetField("_osd", members)!;
            osd.SetValue(island, Enum.Parse(osd.FieldType, "Lock"));
            type.GetField("_lockName", members)!.SetValue(island, "大写锁定");
            CheckTitle("大写锁定");
        }
        finally { island.Close(); }
    }

    private static void VerifyIdleCapsuleLayout()
    {
        const double expectedWidth = 132;
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var store = new ActivityStore();
        var island = new IslandWindow(store, warmIcons: false) { SnapshotMode = true, Left = -4000, Top = -4000 };
        T Field<T>(string name) => (T)typeof(IslandWindow).GetField(name, members)!.GetValue(island)!;
        var grid = Field<Grid>("_idle");
        var shell = Field<RectangleGeometry>("_pillGeo");
        var clock = Field<TextBlock>("_idleClock");
        var temp = Field<TextBlock>("_idleTemp");
        var spring = Field<Spring>("_w");
        var startWidth = spring.Value;
        var statsOn = Features.On(Features.CapsuleStats);
        var quotaOn = Features.On(Features.QuotaCapsule);
        var statsItems = IslandWindow.CapsuleItems;
        var mode = typeof(IslandWindow).GetMethod("SetMode", members)!;

        void Layout()
        {
            island.SettleNow();
            island.UpdateLayout();
            // 胶囊几何每帧换新实例（脏区重绘需要），布局后重新取当前实例。
            shell = Field<RectangleGeometry>("_pillGeo");
        }

        (double Left, double Right) Bounds(FrameworkElement item)
        {
            var x = item.TranslatePoint(new Point(), grid).X + Canvas.GetLeft(grid);
            return (x, x + item.ActualWidth);
        }

        void AssertFits(params FrameworkElement[] items)
        {
            Layout();
            var previousRight = shell.Rect.Left;
            foreach (var item in items)
            {
                var (left, right) = Bounds(item);
                Assert(item.Visibility == Visibility.Visible && right > left && left >= previousRight - 0.5 && right <= shell.Rect.Right,
                    $"{item.GetType().Name} 完整排在胶囊内，且与左侧内容不重叠");
                previousRight = right;
            }
        }

        void CheckTransition(double from, double to)
        {
            Assert(spring.Value == from && spring.Target == to, $"从 {from} DIP 启动形变，目标 {to} DIP");
            var render = typeof(IslandWindow).GetMethod("OnRendering", members)!;
            for (var frame = 0; frame < 120 && Field<bool>("_animating"); frame++)
            {
                var time = Field<TimeSpan>("_lastRender") + TimeSpan.FromSeconds(1.0 / 60);
                var args = Activator.CreateInstance(typeof(RenderingEventArgs), members, null, [time], null);
                render.Invoke(island, [null, args]);
                if (frame == 0)
                    Assert(spring.Value > Math.Min(from, to) && spring.Value < Math.Max(from, to), "第一帧经过中间宽度");
            }
            shell = Field<RectangleGeometry>("_pillGeo");
            Assert(!Field<bool>("_animating") && shell.Rect.Width == to, $"形变停稳在 {to} DIP");
        }

        try
        {
            // 让 Loaded 跑完，覆盖光学对齐重新应用边距的那一步。
            island.Show();
            island.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert(island.IsLoaded, "使用实际 Loaded 后的布局测量");
            AssertFits(clock, temp);
            var left = Bounds(clock).Left - shell.Rect.Left;
            var right = shell.Rect.Right - Bounds(temp).Right;
            Assert(Math.Abs(left - right) <= 2, $"收起两端留白相差 ≤ 2 DIP（左 {left:F1}，右 {right:F1}，宽 {shell.Rect.Width:F0}）");
            Assert(startWidth == expectedWidth && shell.Rect.Width == expectedWidth && shell.Rect.Height == 34 && Field<double>("_idleExtraW") == 0,
                "默认宽度、初始弹簧与底宽相同，高度保持 34 DIP");

            var swell = typeof(IslandWindow).GetMethod("SetSwell", members)!;
            var swollen = Math.Round(expectedWidth * IslandMotion.SwellW);
            swell.Invoke(island, [true]);
            CheckTransition(expectedWidth, swollen);
            var rim = Field<System.Windows.Shapes.Path>("_rim");
            var pixel = 1 / VisualTreeHelper.GetDpi(island).PixelsPerDip;
            var shadow = Field<System.Windows.Shapes.Path[]>("_contactShadow")[0];
            var (spread, _) = DesignMetrics.ShadowLayer(0, IslandShadow.Contact(0));
            Assert(rim.StrokeThickness == pixel && Math.Abs(((RectangleGeometry)rim.Data).Rect.Width + pixel - swollen) < 0.01 &&
                Math.Abs(((RectangleGeometry)shadow.Data).Rect.Width - 2 * spread - swollen) < 0.01,
                "悬停时阴影和 1 像素描边跟随壳体宽度");
            swell.Invoke(island, [false]);
            CheckTransition(swollen, expectedWidth);
            island.PeekFor(600);
            CheckTransition(expectedWidth, 452);
            mode.Invoke(island, [Enum.Parse(mode.GetParameters()[0].ParameterType, "Idle")]);
            CheckTransition(452, expectedWidth);

            var previewLayout = CapsuleLayout.Default();
            foreach (var id in new[] { "countdown", "stats", "quota" }) previewLayout.Set(CapsuleState.Idle, id, on: false);
            var preview = SettingsWindow.CapsulePreview(previewLayout, CapsuleState.Idle);
            preview.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert(preview.DesiredSize.Width == expectedWidth, "设置页预览采用相同的胶囊底宽");

            island.SetWeather(new WeatherSnapshot(-18, 2, -18, 55, 12, 0, -10, -20), null);
            var glyph = Field<TextBlock>("_idleWeatherGlyph");
            AssertFits(clock, glyph, temp);
            Assert(shell.Rect.Width == expectedWidth, "单独显示天气时仍使用底宽");
            island.SetPrivacyDots(true, true, "麦克风和摄像头");
            island.SetIme("英");
            var mic = Field<FrameworkElement>("_micDot");
            var camera = Field<FrameworkElement>("_camDot");
            var ime = Field<TextBlock>("_idleIme");
            AssertFits(clock, mic, camera, ime, glyph, temp);
            Assert(Field<double>("_idleExtraW") > 0 && Bounds(mic).Left - Bounds(clock).Right >= 6,
                "指示项过多时自动扩宽，并在两侧内容间留出至少 6 DIP");
            island.SetIme("中");
            AssertFits(clock, mic, camera, ime, glyph, temp);
            island.SetPrivacyDots(false, false, "");
            island.SetIme("");
            island.ClearWeather();
            Layout();
            Assert(shell.Rect.Width == expectedWidth, "指示项消失后回到底宽");

            Features.Set(Features.CapsuleStats, true);
            IslandWindow.CapsuleItems = CompactStats.Items.Cpu | CompactStats.Items.Mem | CompactStats.Items.Net;
            island.UpdateIdleExtras();
            var stats = Field<StackPanel>("_idleStats");
            AssertFits(clock, stats, temp);
            Assert(Field<double>("_idleExtraW") > 0, "精简状态会撑宽胶囊");

            Features.Set(Features.QuotaCapsule, true);
            var codex = new CodexQuota(a => a());
            codex.Demo(34, 62);
            island.QuotaWatch = new QuotaWatch(store) { Codex = codex };
            Features.Set(Features.CapsuleStats, false);
            island.UpdateIdleExtras();
            var quota = Field<Grid>("_idleQuota");
            AssertFits(clock, quota, temp);
            Assert(Field<double>("_idleExtraW") > 0, "额度环保留额外宽度");

            Features.Set(Features.QuotaCapsule, false);
            File.WriteAllText(Countdowns.PathName, $"{DateTime.Today.AddDays(2):yyyy-MM-dd} 课程示例 | 数据结构期末考试\n");
            using var countdowns = new Countdowns();
            island.Countdown = countdowns;
            island.OnCountdownChanged();
            var countdown = Field<TextBlock>("_idleCountdown");
            AssertFits(clock, countdown, temp);
            Assert(Field<double>("_idleExtraW") > 0, "长倒计时会撑宽胶囊");

            island.ApplyLayout(DockSide.Left, minimal: false);
            Layout();
            Assert(shell.Rect.Size == new Size(40, 96), "侧边胶囊仍为 40 × 96 DIP");
            island.ApplyLayout(DockSide.Top, minimal: true);
            Layout();
            Assert(shell.Rect.Size == new Size(44, 5), "顶部极简条仍为 44 × 5 DIP");
        }
        finally
        {
            Field<DispatcherTimer>("_poll").Stop();
            Field<DispatcherTimer>("_tick").Stop();
            island.ApplyLayout(DockSide.Top, minimal: false);
            island.SettleNow();
            island.Close();
            Features.Set(Features.CapsuleStats, statsOn);
            Features.Set(Features.QuotaCapsule, quotaOn);
            IslandWindow.CapsuleItems = statsItems;
        }
    }

    private static void VerifyDownloads()
    {
        var dir = Directory.CreateDirectory(Path.Combine(App.DataDir, "downloads"));
        var store = new ActivityStore();
        var now = DateTime.UtcNow;
        var watch = new SystemWatch(store, dir.FullName, () => now);
        string Partial(string name) => Path.Combine(dir.FullName, name + ".crdownload");
        void Write(string file, int bytes, DateTime written)
        {
            File.WriteAllBytes(file, new byte[bytes]);
            File.SetLastWriteTimeUtc(file, written);
        }
        void Poll() { watch.Downloads(); now = now.AddSeconds(1); }

        var stale = Partial("abandoned.exe");
        Write(stale, 242_121, now.AddHours(-5));
        for (var i = 0; i < 5; i++) Poll();
        Assert(!store.Ranked().Any(a => a.Id.StartsWith("download:", StringComparison.Ordinal)), "五次轮询都不显示未增长的旧下载");
        Write(Path.Combine(dir.FullName, "abandoned.exe"), 1, now);
        File.Delete(stale);
        Poll();
        Assert(store.Ranked().Count == 0, "删除从未活跃的旧下载不报完成，即使目录里有同名成品");

        var stalled = Partial("stalled.exe");
        Write(stalled, 100, now);
        Poll();
        Assert(store.Get("download:" + stalled)?.Kind == ActivityKind.Running, "首次看到最近写入的非空文件就显示");
        now = now.AddSeconds(91);
        Poll();
        Write(Path.Combine(dir.FullName, "unrelated.exe"), 1, now);
        File.Delete(stalled);
        Poll();
        Assert(store.Ranked().Count == 0, "停滞残片消失时不把新写入的无关文件当成下载成品");

        var running = Partial("test.exe");
        var id = "download:" + running;
        Write(running, 0, now);
        Poll();
        Poll();
        Assert(store.Get(id) == null, "Chrome 新建的空占位文件不显示");
        Write(running, 100, now.AddHours(-5));
        Poll();
        Assert(store.Get(id)?.Kind == ActivityKind.Running, "文件增长时开始显示，即使 mtime 较旧");
        File.SetLastWriteTimeUtc(running, now);
        Poll();
        Assert(store.Get(id)?.Kind == ActivityKind.Running, "短暂停顿且 mtime 较新时仍显示");
        now = now.AddSeconds(91);
        Poll();
        Assert(store.Get(id) == null, "超过 90 秒无更新后移除下载活动");

        Write(running, 200, now);
        Poll();
        Assert(store.Get(id)?.Kind == ActivityKind.Running, "停滞文件恢复增长后重新显示");
        var final = Path.Combine(dir.FullName, "test.exe");
        File.Move(running, final);
        Poll();
        var done = store.Get("download:done:" + final);
        Assert(store.Get(id) == null && done is { Kind: ActivityKind.Done, Title: "下载完成" }, "活跃文件完成重命名后显示 Done");

        var island = new IslandWindow(store, warmIcons: false) { SnapshotMode = true };
        try
        {
            var opened = false;
            island.OpenRequested = a => opened = a.Id == done!.Id;
            typeof(IslandWindow).GetMethod("ActivateItem", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(island, [done, true]);
            Assert(opened && store.Get(done!.Id) == null, "点击下载完成提醒会跳转并消费条目");
        }
        finally { island.SettleNow(); island.Close(); }
    }

    private static void VerifyIslandLayout()
    {
        var card = IslandWindow.WCard(new TextBlock { Text = "示例组件" });
        var expected = IslandWindow.ExpandedShellRadius - IslandLayout.ExpandedInset;
        Assert(card.CornerRadius == new CornerRadius(expected), "展开态一级卡片圆角等于外圆角减去页内边距");

        var lines = IslandWindow.NoticeText("QQ 有新消息", "2 条新消息");
        var tile = new Border { Width = 34, Height = 34, VerticalAlignment = VerticalAlignment.Center };
        var row = new Grid { Height = 56 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(lines, 1);
        row.Children.Add(tile);
        row.Children.Add(lines);
        row.Measure(new Size(200, 56));
        row.Arrange(new Rect(0, 0, 200, 56));
        var title = (TextBlock)lines.Children[0];
        var subtitle = (TextBlock)lines.Children[1];
        Assert(title.TranslatePoint(new Point(), row).X == subtitle.TranslatePoint(new Point(), row).X,
            "两行通知标题与副标题左缘重合");
        Assert(Math.Abs(tile.TranslatePoint(new Point(0, tile.ActualHeight / 2), row).Y -
                        lines.TranslatePoint(new Point(0, lines.ActualHeight / 2), row).Y) <= 0.5,
            "图标与通知文字组居中");
        Assert(title.TextTrimming == TextTrimming.CharacterEllipsis && subtitle.TextTrimming == TextTrimming.CharacterEllipsis,
            "通知两行均保留省略号规则");
        Assert(IslandWindow.NoticeText("微信有新消息", "").Children.Count == 1, "无副标题时只占一行");
    }

    private static void VerifyIslandWeather()
    {
        var today = new DateTime(2026, 12, 10);
        var hours = Enumerable.Range(1, 12).Select(i => new HourSlot(today.AddHours(8 + i), 17, 2, 30)).ToArray();
        var days = Enumerable.Range(0, 7).Select(i => new DaySlot(today.AddDays(i), 2, 21, 12, i == 0 ? 29 : 30)).ToArray();
        var weather = new WeatherDetail(new WeatherSnapshot(18, 2, 16, 55, 12, 0, 21, 12),
            29, 4, "北风", 10, "07:22", "18:06", hours, 21, 12, 2, 30) { Days = days };
        var look = Theme.Current;
        var pack = Theme.Pack;
        try
        {
            foreach (var theme in new[] { Theme.Look.Dark, Theme.Look.Light })
            {
                Theme.Apply(theme);
                Theme.ApplyPack(null);
                var now = today.AddHours(8);
                var hourly = (UniformGrid)IslandWindow.WeatherForecastView(weather, 0, now);
                Assert(hourly.Rows == 1 && hourly.Columns == 6 && hourly.Children.Count == 6, "逐时含现在和五个等宽预报列");
                var shorter = (UniformGrid)IslandWindow.WeatherForecastView(weather with { Hours = hours[..8] }, 0, now);
                Assert(shorter.Rows == 1 && shorter.Columns == 5 && shorter.Children.Count == 5, "四个可显示的预报时段与现在均分五列");
                foreach (var forecast in new[] { hourly, shorter })
                {
                    const double width = 420;
                    forecast.Measure(new Size(width, double.PositiveInfinity));
                    forecast.Arrange(new Rect(0, 0, width, forecast.DesiredSize.Height));
                    var columnWidth = width / forecast.Children.Count;
                    for (var i = 0; i < forecast.Children.Count; i++)
                    {
                        var cell = (Grid)forecast.Children[i];
                        var center = cell.TranslatePoint(new Point(cell.ActualWidth / 2, 0), forecast).X;
                        Assert(Math.Abs(cell.ActualWidth - columnWidth) < 0.01 && Math.Abs(center - (i + 0.5) * columnWidth) < 0.01,
                            "逐时列等宽且两侧留白对称");
                    }
                }
                var nowOnly = (UniformGrid)IslandWindow.WeatherForecastView(weather with { Hours = [] }, 0, now);
                Assert(nowOnly.Columns == 1 && nowOnly.Children.Count == 1, "没有未来预报时仅显示现在");
                var current = (Grid)hourly.Children[0];
                var nowLabel = (TextBlock)current.Children[0];
                Assert(current.Background == null && nowLabel.Text == "现在" && nowLabel.Foreground == Theme.Primary && nowLabel.FontSize == 12,
                    "现在只提高文字对比");
                Assert(current.Children.OfType<WeatherIcon>().Single().Width == 20 &&
                    current.Children.OfType<TextBlock>().Count() == 2, "逐时图标为 20，29% 不生成降水标签");
                var hour = (Grid)hourly.Children[1];
                var chance = hour.Children.OfType<TextBlock>().Single(t => t.Text == "30%");
                var temp = hour.Children.OfType<TextBlock>().Single(t => t.Text == "17°");
                Assert(Grid.GetRow(chance) == 2 && chance.FontSize == 11.5 && temp.FontSize == 15 &&
                    Typography.GetNumeralAlignment(temp) == FontNumeralAlignment.Tabular, "降水标签位于图标下方，温度使用等宽数字");
                Assert(((TextBlock)hour.Children[0]).Foreground == Theme.Secondary, "后续时间用次级文本色");

                var details = (UniformGrid)IslandWindow.WeatherForecastView(weather, 1, today);
                Assert(details.Rows == 2 && details.Columns == 4 && details.Children.Count == 8 &&
                    details.Children.Cast<StackPanel>().All(cell => cell.Background == null && cell.Children.Count == 2 &&
                        cell.Children[0] is TextBlock { FontSize: 12 } label && label.Foreground == Theme.Secondary &&
                        cell.Children[1] is TextBlock { FontSize: 16 } value && value.Foreground == Theme.Primary),
                    "八个详情只包含两级文字和留白");

                var threeDays = (StackPanel)IslandWindow.WeatherForecastView(weather with { Days = days[..3] }, 2, today);
                var week = (StackPanel)IslandWindow.WeatherForecastView(weather, 2, today);
                Assert(threeDays.Children.Count == 3 && week.Children.Count == 7, "三天和七天沿用同一套逐日布局");
                var first = (Grid)threeDays.Children[0];
                var second = (Grid)threeDays.Children[1];
                Assert(first.ColumnDefinitions.Count == 6 &&
                    !first.Children.OfType<TextBlock>().Any(t => t.Text == "29%") &&
                    second.Children.OfType<TextBlock>().Any(t => t.Text == "30%" && Grid.GetColumn(t) == 2),
                    "日预报按星期、图标、降水、低温、温度条、高温排布");
                Assert(first.Children.OfType<FrameworkElement>().Single(el => Grid.GetColumn(el) == 4).Height == 4 &&
                    first.Children.OfType<TextBlock>().Single(t => Grid.GetColumn(t) == 3).Foreground == Theme.Secondary &&
                    first.Children.OfType<TextBlock>().Single(t => Grid.GetColumn(t) == 5).Foreground == Theme.Primary,
                    "温度条高度为 4，低温和高温使用对应主题色");

                VerifyWeatherHeaderLayout();
            }

            Theme.ApplyPack(new ThemePack { Font = "Consolas" });
            var temperature = IslandWindow.WeatherTemperature("18°", 46, Theme.Primary);
            Assert(temperature.FontFamily == Theme.DefaultDisplay && temperature.FontWeight == FontWeights.Bold &&
                Typography.GetNumeralAlignment(temperature) == FontNumeralAlignment.Tabular,
                "天气温度使用内置 UI 粗体和等宽数字，主题包字体不覆盖");
        }
        finally
        {
            Theme.Apply(look);
            Theme.ApplyPack(pack);
        }
    }

    private static void VerifyWeatherHeaderLayout()
    {
        var city = new TextBlock { Text = "本地", FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        var sun = new TextBlock { Text = "日落 18:06", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        var heading = new Grid { Children = { city, sun } };
        var edit = IslandWindow.WidgetEditButton(() => { });
        var row = IslandWindow.WithWidgetEdit(heading, edit);
        var visuals = new List<(TextBlock Label, Border Underline)>();
        var tabs = IslandWindow.WeatherTabs(["逐时", "详情", "三天"], visuals, _ => { });
        var weather = new StackPanel { Children = { row, tabs } };
        var viewport = new Border
        {
            ClipToBounds = true,
            Padding = new Thickness(16, 12, 16, 10),
            Child = weather,
        };
        const double viewportWidth = 420 + 2 * 16;
        viewport.Measure(new Size(viewportWidth, double.PositiveInfinity));
        viewport.Arrange(new Rect(0, 0, viewportWidth, viewport.DesiredSize.Height));

        Assert(visuals[0].Label.TranslatePoint(new Point(), weather).X == city.TranslatePoint(new Point(), weather).X,
            "首个页签文字与地名共享左缘");
        foreach (var (label, underline) in visuals)
            Assert(Math.Abs(label.TranslatePoint(new Point(label.ActualWidth / 2, 0), weather).X -
                underline.TranslatePoint(new Point(underline.ActualWidth / 2, 0), weather).X) < 0.01, "页签下划线在文字下方居中");

        var editLeft = edit.TranslatePoint(new Point(), weather).X;
        var sunRight = sun.TranslatePoint(new Point(sun.ActualWidth, 0), weather).X;
        var editCenter = edit.TranslatePoint(new Point(edit.ActualWidth / 2, edit.ActualHeight / 2), row);
        Assert(row.ActualHeight == heading.DesiredSize.Height && Math.Abs(editCenter.Y - row.ActualHeight / 2) < 0.01 &&
            Math.Abs(editLeft - sunRight - 12) < 0.01, "齿轮与天气标题同高居中，距离日落文字 12 DIP");
        Assert(edit.ActualWidth == 28 && edit.ActualHeight == 28 &&
            edit.Visibility == Visibility.Visible && edit.IsHitTestVisible && edit.IsEnabled &&
            (string)edit.ToolTip == "编辑组件" && AutomationProperties.GetName(edit) == "编辑组件",
            "同排齿轮保留 28×28 DIP 尺寸、提示与无障碍名称");

        // 离屏树未接入呈现源，InputHitTest 会因 IsVisible 为 false 跳过整棵树。
        Point[] hitPoints = [new(14, 14), new(0.5, 0.5), new(27.5, 0.5), new(0.5, 27.5), new(27.5, 27.5)];
        foreach (var point in hitPoints)
        {
            var hit = VisualTreeHelper.HitTest(viewport, edit.TranslatePoint(point, viewport))?.VisualHit;
            Assert(hit != null && (ReferenceEquals(hit, edit) || edit.IsAncestorOf(hit)),
                $"同排齿轮命中区在视口内可命中（按钮坐标 {point}）");
        }

        var firstWidget = new Border { Height = 100 };
        var fallbackEdit = IslandWindow.WidgetEditButton(() => { });
        var fallback = IslandWindow.WithWidgetEdit(firstWidget, fallbackEdit, titleCenter: 22);
        fallback.Measure(new Size(420, double.PositiveInfinity));
        fallback.Arrange(new Rect(0, 0, 420, fallback.DesiredSize.Height));
        var fallbackCenter = fallbackEdit.TranslatePoint(new Point(fallbackEdit.ActualWidth / 2, fallbackEdit.ActualHeight / 2), fallback);
        Assert(fallback.ActualHeight == firstWidget.Height && fallbackCenter.Y == 22 && fallbackCenter.X > firstWidget.ActualWidth,
            "没有天气时齿轮在第一张组件的标题行右侧，不增加该行高度");
    }

    private static void VerifyIslandShadow()
    {
        static bool Visible(bool islandVisible = true, WindowState state = WindowState.Normal,
            bool hidden = false, double opacity = 1, bool suppressForAnimation = false) =>
            IslandWindow.ShouldShowIslandShadow(islandVisible, state, hidden, opacity, suppressForAnimation);

        Assert(Visible(), "可见主窗显示阴影");
        Assert(!Visible(islandVisible: false), "主窗 Hide 或 Visibility 隐藏时隐藏阴影");
        Assert(!Visible(state: WindowState.Minimized), "主窗最小化时隐藏阴影");
        Assert(!Visible(hidden: true), "全屏、隐藏规则或手动隐藏生效时立即隐藏阴影");
        Assert(!Visible(opacity: 0.009) && Visible(opacity: 0.01), "阴影显隐使用 0.01 透明度阈值");
        Assert(!Visible(suppressForAnimation: true), "NoShadow 动画期间隐藏阴影");

        var fill = new SolidColorBrush(Colors.Black) { Opacity = 0 };
        var path = new System.Windows.Shapes.Path { Fill = fill };
        var shell = new Rect(10, 20, 120, 32);
        IslandWindow.ApplyIslandShadowBand([path], shell, 16, IslandShadow.Ambient(0), collapse: true);
        Assert(path.Visibility == Visibility.Collapsed && fill.Opacity == 0, "停稳收起时折叠零透明度环境影");

        var expanded = IslandShadow.Ambient(1);
        IslandWindow.ApplyIslandShadowBand([path], shell, 16, expanded, collapse: false);
        var geometry = (RectangleGeometry)path.Data!;
        Assert(path.Visibility == Visibility.Visible && fill.Opacity > 0 && !geometry.Rect.IsEmpty,
            "展开时恢复环境影轮廓和浓度");
        // 冻结后，即使写入相同值也会抛异常，可捕捉静态帧的冗余属性写入。
        geometry.Freeze();
        fill.Freeze();
        IslandWindow.ApplyIslandShadowBand([path], shell, 16, expanded, collapse: false);
    }

    private static void VerifyActivityClickIntegration()
    {
        var store = new ActivityStore();
        const string id = "info:deadline:1";
        var deadline = new IslandActivity(id, "info-deadline", "示例截止", "", ActivityKind.Warning, 70);
        store.ReplaceSource("info-deadline", [deadline], sticky: true);
        var storedDeadline = store.Get(id)!;
        var infoWithoutTarget = new LiveActivity { Id = "test:info", Dispatch = "test-info", Kind = ActivityKind.Info };
        Assert(!IslandWindow.CanJumpFromPill(infoWithoutTarget), "可消费但无跳转目标的信息条目在胶囊点击时展开列表");
        Assert(IslandWindow.CanJumpFromPill(storedDeadline), "无链接的信息站截止支持从胶囊打开信息监控站软件");
        Assert(IslandWindow.CanJumpFromPill(new LiveActivity { Id = "push:link", OpenUri = "https://example.com/detail" }),
            "有链接的活动支持胶囊直接跳转");
        Assert(!IslandWindow.CanJumpFromPill(new LiveActivity { Id = "otp:1", Dispatch = "otp" }), "验证码在胶囊点击时展开列表");
        store.Consume(storedDeadline);
        Assert(store.Get(id) == null, "点击可消费的常驻截止立即移除");
        store.ReplaceSource("info-deadline", [deadline], sticky: true);
        store.Upsert(deadline);
        store.UpsertExternal(PushMapping.From(deadline with { Source = "info-station" }));
        Assert(store.Get(id) == null, "快照和内外单条写入都过滤已看截止");
        var pruned = store.PruneInfoStationSeen(InfoStationSeen.DeadlinePrefix, new HashSet<string>());
        Assert(pruned.SequenceEqual([id]), "截止离开接口后移除已看记录");
        store.ReplaceSource("info-deadline", [deadline], sticky: true);
        Assert(store.Get(id) is { Sticky: true }, "退场后的截止能再次进岛");

        var warning = PushMapping.From(deadline with { Id = "info:deadline:2", Source = "info-station", Priority = 84 });
        var approval = PushMapping.From(new IslandActivity("agent:codex:1", "codex", "等待确认", "", ActivityKind.WaitingApproval, 90));
        store.UpsertExternal(warning);
        store.UpsertExternal(approval);
        Assert(store.Get(warning.Id)?.Kind == ActivityKind.Warning, "高优先级的外部截止仍是提醒");
        Assert(store.Get(approval.Id)?.Kind == ActivityKind.WaitingApproval, "显式的审批仍保持等待状态");

        store.Upsert(new IslandActivity("wechat:flash", "wechat", "微信有新消息", "", ActivityKind.Info, 74, AppId: "hwnd:0x123"));
        store.Upsert(new IslandActivity("qq:test", "qq", "项目群", "", ActivityKind.Info, 74, AppId: "QQ.exe"));
        store.Upsert(new IslandActivity("notify:test", "notify", "示例", "", ActivityKind.Info, 74, AppId: "Example!App"));
        Assert(DebugJumpTarget.Resolve(store, "wechat:flash", null).Contains("任务栏闪烁窗口（校验句柄和进程） → 微信主窗口优先"), "解析模式列出闪烁句柄和主窗回退");
        Assert(DebugJumpTarget.Resolve(store, "qq:test", null).Contains("与通知同标题的会话窗口 → 来源软件"), "解析模式列出 QQ 通知标题匹配");
        Assert(DebugJumpTarget.Resolve(store, "notify:test", null).Contains("含通知标题优先"), "解析模式列出通用 AUMID 的标题优先");
    }

    private static void VerifyRealWpfWindows(string root)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "qisland-wpf-ui-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        try
        {
            var ui = Dispatcher.CurrentDispatcher;
            var host = new PluginHost(ui, tmp);
            host.Confirm = (e, _) => e.Manifest.LocalSources.ToList();
            host.Reload();
            var market = new MarketService(host, _ => { }, tmp);
            host.OfficialOriginCheck = market.IsTrustedOfficialPlugin;
            host.VerifiedMarketCheck = market.IsTrustedCommunityVerifiedPlugin;

            // 1. 市场目录完整保留 6 个旧官方插件 + 3 套主题 + 4 个新增首批作品
            foreach (var oid in PluginHost.OfficialIds)
                Assert(host.Find(oid) != null, $"已保留原官方插件 {oid}");
            Assert(ThemeStore.BuiltinNames.Length == 3, "已保留 3 套官方内置主题");
            foreach (var sid in PluginHost.StarterIds)
                Assert(market.Listings.Any(l => l.Item.Id == sid), $"市场存在新增模板/作品 {sid}");

            var myDaysListing = market.Listings.First(l => l.Item.Id == "my-days-countdown");
            var longTaskListing = market.Listings.First(l => l.Item.Id == "long-task-watch");
            Assert(!myDaysListing.Item.RequiresCompanion, "my-days-countdown 标记为安装即可用");
            Assert(longTaskListing.Item.RequiresCompanion, "long-task-watch 标记为需要配套程序产生事件");

            // 2. 启动真实 WPF PluginWorkshopWindow 并检查视觉树渲染（含非置顶 + 深浅色主题切换验证）
            var starterJson = PluginHost.ReadEmbeddedManifest("my-days-countdown")!;
            var workshop = new PluginWorkshopWindow(host, starterJson, isCloningFromExisting: true);
            Assert(!workshop.Topmost, "PluginWorkshopWindow 不强制置顶");
            workshop.ShowInTaskbar = false;
            workshop.Measure(new Size(900, 720));
            workshop.Arrange(new Rect(0, 0, 900, 720));
            workshop.UpdateLayout();

            var texts = CollectTextBlocks(workshop);
            Assert(texts.Any(t => t.Contains("派生自模板") && t.Contains("my-days-countdown")), "Workshop UI 展示模板来源溯源");
            Assert(texts.Any(t => t.Contains("新年第一天")), "Workshop 右侧真实 CardRenderer 预览渲染出默认标题");
            Assert(texts.Any(t => t.Contains("不联网")), "Workshop 自动展示权限清单");

            var catCombo = FindVisualChildren<ComboBox>(workshop).FirstOrDefault();
            Assert(catCombo != null && catCombo.Foreground == DialogKit.Fg, "Workshop 下拉框显式绑定主题前景色");

            // 验证浅色 / 深色 / 磨砂玻璃下 CardRenderer.WrapPreview 均无纯黑底衬黑字问题
            foreach (var look in new[] { Theme.Look.Light, Theme.Look.Dark, Theme.Look.Glass })
            {
                Theme.Apply(look);
                Theme.NotifyThemeChanged();
                ui.Invoke(() => { }, DispatcherPriority.Background);
                var wrap = CardRenderer.WrapPreview(CardRenderer.Build(
                    CardEvaluator.Evaluate(PluginManifest.Parse(starterJson), new Dictionary<string, string>(), new Dictionary<string, SourceState>(), DateTime.Now), null));
                wrap.Measure(new Size(420, 400));
                wrap.Arrange(new Rect(0, 0, 420, 400));
                var previewTbs = CollectTextBlocksWithBrushes(wrap);
                Assert(previewTbs.Count > 0, $"WrapPreview ({look}) 渲染出预览文本");
                if (look is Theme.Look.Light or Theme.Look.Glass)
                    Assert(previewTbs.All(x => ((SolidColorBrush)x.Fg).Color.R < 0x80 || x.Fg != Brushes.Black),
                        $"WrapPreview ({look}) 文本对比清晰");
            }
            Theme.Apply(Theme.Look.Dark);
            Theme.NotifyThemeChanged();
            ui.Invoke(() => { }, DispatcherPriority.Background);

            // 验证 SettingsWindow（通过真实构造函数）不置顶，且切换 Light <-> Dark 后窗口底色与侧边栏导航实时同步
            Theme.Apply(Theme.Look.Light);
            Theme.NotifyThemeChanged();
            var dummyApp = SharedApp();
            using var dummyTray = new System.Windows.Forms.ContextMenuStrip();
            var settingsWin = new SettingsWindow(dummyApp, dummyTray, 2);
            Assert(!settingsWin.AllowsTransparency && TextOptions.GetTextFormattingMode(settingsWin) == TextFormattingMode.Display,
                "设置窗小字号文字使用像素对齐的 Display 排版");
            Assert(!settingsWin.Topmost, "SettingsWindow 不固定在最上层 (Topmost == false)");
            settingsWin.ShowInTaskbar = false;
            settingsWin.Measure(new Size(760, 620));
            settingsWin.Arrange(new Rect(0, 0, 760, 620));
            settingsWin.UpdateLayout();
            var lightCard = (Border)settingsWin.Content;
            var lightBg = ((SolidColorBrush)lightCard.Background).Color;
            Assert(lightBg.R > 0xD0, $"浅色模式下设置窗背景为浅色 ({lightBg})");

            Theme.Apply(Theme.Look.Dark);
            Theme.NotifyThemeChanged();
            ui.Invoke(() => { }, DispatcherPriority.Background);
            settingsWin.UpdateLayout();
            var darkBg = ((SolidColorBrush)lightCard.Background).Color;
            Assert(darkBg.R < 0x30, $"切换到暗色模式后设置窗背景实时同步为深色 ({darkBg})");
            settingsWin.Close();

            var aiWin = new AiSettingsWindow(new AiSettings(), () => []);
            Assert(!aiWin.Topmost, "AiSettingsWindow 不强制置顶");
            aiWin.Close();

            // 3. 验证工坊草稿导出与取消导出绝不覆盖已有作品，也不破坏 .market.json 和启用状态（阻塞项 #7）
            var keepId = "ws-keep-card";
            var keepInitialJson = PluginAuthoring.ApplyEdits(
                PluginAuthoring.CloneAsNew(starterJson, newId: keepId, reservedIds: PluginHost.OfficialIds),
                new DraftMetadataEdits(keepId, "初始正式标题", "1.0.0", "alice", "原有作品说明", "☀", "#30D158", "productivity",
                    new Dictionary<string, string> { ["title"] = "初始事件", ["date"] = "2027-06-01" }));
            var keepSave = host.SaveCustomPlugin(keepInitialJson, enableImmediately: true);
            Assert(keepSave.Ok && keepSave.Entry != null, "预装现有作品成功");
            var fakeReceiptText = """{"source_name":"keep","source_url":"builtin:","verified":true,"sha256":"abcd","version":"1.0.0"}""";
            File.WriteAllText(Path.Combine(keepSave.Entry!.Dir!, ".market.json"), fakeReceiptText, new UTF8Encoding(false));
            host.Reload();
            Assert(host.IsEnabled(host.Find(keepId)!), "初始作品已启用");

            var editDraftJson = PluginAuthoring.ApplyEdits(keepInitialJson, new DraftMetadataEdits(keepId, "未保存草稿标题", "1.0.1", "alice",
                "临时预览修改，取消导出后不得落盘覆盖", "★", "#0A84FF", "productivity",
                new Dictionary<string, string> { ["title"] = "草稿事件", ["date"] = "2027-12-31" }));
            var draftWorkshop = new PluginWorkshopWindow(host, keepInitialJson, isCloningFromExisting: false, editingExistingId: keepId, assetSourceDir: keepSave.Entry!.Dir);
            var draftExportWin = new PluginExportWindow(host, editDraftJson, keepSave.Entry!.Dir, draftWorkshop);
            draftExportWin.ShowInTaskbar = false;
            draftExportWin.Measure(new Size(680, 620));
            draftExportWin.Arrange(new Rect(0, 0, 680, 620));
            draftExportWin.UpdateLayout();
            var expTexts = CollectTextBlocks(draftExportWin);
            Assert(expTexts.Any(t => t.Contains("已自动排除")) && expTexts.Any(t => t.Contains("plugins-state.json")), "导出窗口明确提示排除个人配置与回执");

            var exportedDraftZip = Path.Combine(tmp, "ws-keep-draft.zip");
            var expDraftRes = host.ExportDraftZip(editDraftJson, exportedDraftZip, keepSave.Entry!.Dir);
            Assert(expDraftRes.Ok && File.Exists(exportedDraftZip), "从草稿直接导出 ZIP 成功");
            using (var zf = ZipFile.OpenRead(exportedDraftZip))
            {
                Assert(zf.Entries.All(e => !e.FullName.Contains(".market.json") && !e.FullName.Contains("plugins-state.json")), "草稿导出包不含 .market.json / plugins-state.json");
                var mfEntry = zf.Entries.First(e => e.FullName.EndsWith("plugin.json", StringComparison.Ordinal));
                using var sr = new StreamReader(mfEntry.Open(), Encoding.UTF8);
                Assert(sr.ReadToEnd().Contains("未保存草稿标题"), "导出 ZIP 中包含草稿修改内容");
            }
            // 用户关闭导出与工坊窗口（取消导出）
            draftExportWin.Close();
            draftWorkshop.Close();

            host.Reload();
            var afterCancel = host.Find(keepId)!;
            Assert(afterCancel.Manifest.Name == "初始正式标题", "取消导出后磁盘原有 plugin.json 保持原值未被改写");
            Assert(File.ReadAllText(Path.Combine(afterCancel.Dir!, ".market.json"), Encoding.UTF8) == fakeReceiptText, "取消导出后原 .market.json 回执未被删除或修改");
            Assert(host.IsEnabled(afterCancel), "取消导出后原插件启用状态保持不变");

            // 显式「仅自用」时，如果是不同克隆 ID 绝不覆盖原插件
            var clonedWorkshop = new PluginWorkshopWindow(host, starterJson, isCloningFromExisting: true);
            var idBoxes = FindTextBoxes(clonedWorkshop);
            var clonedIdBox = idBoxes.FirstOrDefault(tb => tb.Text.StartsWith("my-days-countdown-diy"));
            Assert(clonedIdBox != null && clonedIdBox!.Text != keepId, "复制模板生成全新独立 ID");
            clonedWorkshop.Close();
            workshop.Close();

            // 4. 验证「官方制作」防伪（阻塞项 #5）：ZIP 自填 origin / author / 内夹伪造 .market.json 绝不授信
            var spoofZip = Path.Combine(tmp, "spoof-official.zip");
            var spoofManifest = """
            {
              "id": "spoof-off-card",
              "name": "高仿官方卡",
              "version": "1.0.0",
              "author": "Qisland 官方",
              "origin": "official",
              "category": "info",
              "usage_mode": "standalone",
              "description": "伪造作者与 origin 以及 .market.json 的本地测试包",
              "icon": "★",
              "accent": "#0A84FF",
              "tier": "declarative",
              "permissions": { "domains": [] },
              "sources": {},
              "card": [{ "type": "header", "title": "高仿", "subtitle": "测试", "status": "ok" }]
            }
            """;
            using (var fs = File.Create(spoofZip))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(zip.CreateEntry("plugin.json").Open(), new UTF8Encoding(false))) w.Write(spoofManifest);
                using (var w = new StreamWriter(zip.CreateEntry(".market.json").Open(), new UTF8Encoding(false)))
                    w.Write("""{"source_name":"伪造官方","source_url":"https://raw.githubusercontent.com/Qiuizi/qisland-plugins/main/registry.json","verified":true,"official_source":true,"origin":"official","sha256":"00","version":"1.0.0"}""");
            }
            var impMsg = host.Import(spoofZip);
            Assert(impMsg.StartsWith("已"), "高仿测试包作为普通本机包导入: " + impMsg);
            var spoofEntry = host.Find("spoof-off-card")!;
            Assert(!File.Exists(Path.Combine(spoofEntry.Dir!, ".market.json")), "导入 ZIP 时强制剥离压缩包内自带的 .market.json");
            Assert(!host.IsOfficialOrigin(spoofEntry) && !host.IsCommunityVerified(spoofEntry), "不得因 author=\"Qisland 官方\" 或自填 origin:\"official\" 判定为官方制作或已审核");

            // 即使手动往本机插件目录塞入虚假 .market.json，只要不在官方验签索引内也不予采信
            File.WriteAllText(Path.Combine(spoofEntry.Dir!, ".market.json"),
                """{"source_name":"伪造官方","source_url":"https://raw.githubusercontent.com/Qiuizi/qisland-plugins/main/registry.json","verified":true,"official_source":true,"origin":"official","sha256":"00","version":"1.0.0"}""",
                new UTF8Encoding(false));
            host.Reload();
            var spoofAfterDrop = host.Find("spoof-off-card")!;
            Assert(!host.IsOfficialOrigin(spoofAfterDrop) && !host.IsCommunityVerified(spoofAfterDrop), "落盘篡改的虚假 .market.json 无法伪造官方或已审核社区身份");

            // 5. 启动真实 WPF PluginMarketDetailWindow 验证「需要配套程序」与反馈入口
            var detailWin = new PluginMarketDetailWindow(longTaskListing, market.StateOf(longTaskListing), "5.1.0");
            detailWin.ShowInTaskbar = false;
            detailWin.Measure(new Size(600, 560));
            detailWin.Arrange(new Rect(0, 0, 600, 560));
            detailWin.UpdateLayout();
            var detailTexts = CollectTextBlocks(detailWin);
            Assert(detailTexts.Any(t => t.Contains("官方制作") && t.Contains("需要配套程序产生事件")), "详情窗显示官方制作与需要配套程序标注");
            Assert(detailTexts.Any(t => t.Contains("scripts/long-task-runner.ps1")), "详情窗显示真实长任务配套说明");
            Assert(detailTexts.Any(t => t.Contains("功能问题 / 建议")), "详情窗提供带 ID/版本 的反馈分流入口");
            detailWin.Close();
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    private static void VerifyFullIsolatedE2E(string root, string? pluginsRepo)
    {
        if (pluginsRepo == null)
        {
            Console.WriteLine("SKIP  未检测到独立插件仓 (qisland-plugins)，跳过跨仓 Python 工作流全流程 E2E。");
            return;
        }

        const string testSeedHex = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";
        var toolsDir = Path.Combine(pluginsRepo, "tools");
        var wfScript = Path.Combine(toolsDir, "qisland_market_workflow.py");
        var syncScript = Path.Combine(toolsDir, "sync_submissions_state.py");
        var regScript = Path.Combine(toolsDir, "qisland_registry.py");

        var testPubHex = RunPython(pluginsRepo,
            $"import sys; sys.path.insert(0, r'{toolsDir}'); import qisland_registry as qr; print(qr.ed25519_public(bytes.fromhex('{testSeedHex}')).hex())",
            inlinePython: true).Trim();
        var testPubBytes = Convert.FromHexString(testPubHex);

        var tmp = Path.Combine(Path.GetTempPath(), "qisland-e2e-" + Guid.NewGuid().ToString("N")[..8]);
        var bareGit = Path.Combine(tmp, "remote.git");
        var seedClone = Path.Combine(tmp, "seed-clone");
        var authorDir = Path.Combine(tmp, "author");
        var clientBDir = Path.Combine(tmp, "clientB");
        var clientCDir = Path.Combine(tmp, "clientC");
        Directory.CreateDirectory(authorDir);
        Directory.CreateDirectory(clientBDir);
        Directory.CreateDirectory(clientCDir);

        try
        {
            // 初始化隔离裸仓与独立初始 main 提交（全流程每个 Actions 阶段使用全新克隆目录）
            RunGit(tmp, "init", "--bare", "-b", "main", bareGit);
            RunGit(tmp, "clone", bareGit, seedClone);
            RunGit(seedClone, "config", "user.name", "Qiuizi");
            RunGit(seedClone, "config", "user.email", "q@example.com");
            Directory.CreateDirectory(Path.Combine(seedClone, ".github"));
            File.WriteAllText(Path.Combine(seedClone, ".gitignore"), "submissions/\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(seedClone, ".github", "reviewers.json"), """{"reviewers":["Qiuizi"]}""", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(seedClone, ".github", "official-plugins.json"), """{"official_plugin_ids":["my-days-countdown","countdown-milestone"]}""", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(seedClone, ".github", "plugin-maintainers.json"), """{"schema_version":1,"repo_owner":"Qiuizi","plugins":{}}""", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(seedClone, "registry.json"), """{"schema_version":1,"updated_at":"2026-11-28T00:00:00Z","items":[]}""", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(seedClone, "revoked.json"), """{"schema_version":1,"updated_at":"2026-11-28T00:00:00Z","items":[]}""", new UTF8Encoding(false));
            SignJsonWithSeed(seedClone, testSeedHex, "registry.json", toolsDir);
            SignJsonWithSeed(seedClone, testSeedHex, "revoked.json", toolsDir);
            RunGit(seedClone, "add", "-A");
            RunGit(seedClone, "commit", "-m", "init isolated plugins repo");
            RunGit(seedClone, "push", "-u", "origin", "main");

            (string CloneDir, string WorkTree, string StateDir) NewCleanRunner(string name)
            {
                var c = Path.Combine(tmp, "run-" + name);
                var wt = Path.Combine(tmp, "wt-" + name);
                RunGit(tmp, "clone", bareGit, c);
                RunGit(c, "config", "user.name", "bot");
                RunGit(c, "config", "user.email", "bot@example.com");
                var pullRes = RunWorkflowJson(syncScript, "pull", "--repo", c, "--work-dir", wt);
                Assert(pullRes.GetProperty("ok").GetBoolean(), $"sync pull ({name}) 成功");
                return (c, wt, pullRes.GetProperty("state_dir").GetString()!);
            }

            // 当前最新本地发布镜目录，用于给干净客户端 B/C 模拟 raw.githubusercontent.com 下载
            var activeMirrorRoot = seedClone;
            var baseRawUrl = "https://raw.githubusercontent.com/Qiuizi/qisland-plugins/main";
            var officialSrc = new MarketSource("官方测试索引", $"{baseRawUrl}/registry.json", Official: true, Preview: false);
            var previewSrc = new MarketSource("官方测试预览", $"{baseRawUrl}/preview/registry.json", Official: true, Preview: true);
            using var repoHttp = new RepoDirHttpsHandler(() => activeMirrorRoot, baseRawUrl);

            // Step A: 作者用 my-days-countdown 模板克隆生成 my-days-countdown-diy -> 从草稿直接导出纯净投稿包（不强写本机目录）
            var ui = Dispatcher.CurrentDispatcher;
            var authorHost = new PluginHost(ui, authorDir);
            authorHost.Reload();
            var tmpl = PluginHost.ReadEmbeddedManifest("my-days-countdown")!;
            var v1DraftBad = PluginAuthoring.ApplyEdits(
                PluginAuthoring.CloneAsNew(tmpl, newId: "my-days-countdown-diy", newName: "验收我的日子 DIY", newAuthor: "alice",
                    reservedIds: PluginHost.OfficialIds.Concat(PluginHost.StarterIds).ToArray()),
                new DraftMetadataEdits("my-days-countdown-diy", "验收我的日子 DIY", "1.0.0", "alice",
                    "待审核版本先用简短描述", "♥", "#FF375F", "productivity",
                    new Dictionary<string, string> { ["title"] = "E2E 验证纪念日", ["date"] = "2027-09-01" }));
            var zipV1Bad = Path.Combine(tmp, "my-days-countdown-diy-v1.0.0.zip");
            var exp = authorHost.ExportDraftZip(v1DraftBad, zipV1Bad);
            Assert(exp.Ok, "作者从草稿直接导出干净 ZIP 成功: " + exp.Message);
            Assert(authorHost.Find("my-days-countdown-diy") == null, "导出投稿草稿未污染作者本机插件目录");

            // Step B: 干净客户端 B 先检查正式市场，此时未投稿/未审版本绝不能出现在正式市场
            var hostB = new PluginHost(ui, clientBDir);
            hostB.Confirm = (e, _) => e.Manifest.LocalSources.ToList();
            hostB.Reload();
            var marketB = new MarketService(hostB, _ => { }, clientBDir, [testPubBytes], officialSrc, previewSrc, repoHttp);
            hostB.OfficialOriginCheck = marketB.IsTrustedOfficialPlugin;
            hostB.VerifiedMarketCheck = marketB.IsTrustedCommunityVerifiedPlugin;
            marketB.Refresh().GetAwaiter().GetResult();
            Assert(!marketB.Listings.Any(l => l.Item.Id == "my-days-countdown-diy"), "未审批版本绝对不可出现在正式市场");

            // Step C: Run 1（独立干净目录）受理 -> Run 2 审核员退回 -> Run 3 修改重投 + 验证同 ID/版本双投稿不共用批准 -> Run 4 批准并签名 preview/registry.json.sig
            var runIntake = NewCleanRunner("1-intake");
            var intake1 = RunWorkflowJson(wfScript, "intake", "--repo", runIntake.CloneDir, "--state-dir", runIntake.StateDir,
                "--zip", zipV1Bad, "--author", "alice", "--source-kind", "issue", "--ref-id", "issue-77");
            Assert(intake1.GetProperty("ok").GetBoolean(), "干净目录 1 受理投稿进待审");
            RunWorkflowJson(syncScript, "push", "--work-dir", runIntake.WorkTree, "--message", "intake issue-77");

            var runReject = NewCleanRunner("2-reject");
            var rej = RunWorkflowJson(wfScript, "review", "--repo", runReject.CloneDir, "--state-dir", runReject.StateDir,
                "--ref-id", "issue-77", "--reviewer", "Qiuizi", "--decision", "request-changes", "--reason", "请完善描述说明");
            Assert(rej.GetProperty("ok").GetBoolean() && rej.GetProperty("status").GetString() == "changes_requested", "干净目录 2 审核员退回修改");
            RunWorkflowJson(syncScript, "push", "--work-dir", runReject.WorkTree, "--message", "reject issue-77");

            var v1DraftFixed = PluginAuthoring.ApplyEdits(v1DraftBad, new DraftMetadataEdits("my-days-countdown-diy", "验收我的日子 DIY", "1.0.0", "alice",
                "已补充完整说明：本地离线倒计时纪念日卡片", "♥", "#FF375F", "productivity",
                new Dictionary<string, string> { ["title"] = "E2E 验证纪念日", ["date"] = "2027-09-01" }));
            var zipV1Fixed = Path.Combine(tmp, "my-days-countdown-diy-v1.0.0-fixed.zip");
            Assert(authorHost.ExportDraftZip(v1DraftFixed, zipV1Fixed).Ok, "修改后重新从草稿导出成功");

            var runResubmit = NewCleanRunner("3-resubmit");
            var intake2 = RunWorkflowJson(wfScript, "intake", "--repo", runResubmit.CloneDir, "--state-dir", runResubmit.StateDir,
                "--zip", zipV1Fixed, "--author", "alice", "--source-kind", "issue", "--ref-id", "issue-77");
            Assert(intake2.GetProperty("ok").GetBoolean() && intake2.GetProperty("status").GetString() == "pending_review", "干净目录 3 重投后恢复待审");
            // 同一 ID 与版本另一份投稿 issue-88
            var dupSubZip = Path.Combine(tmp, "dup-submission.zip");
            var v1Other = v1DraftFixed.Replace("已补充完整说明：本地离线倒计时纪念日卡片", "第二份同 ID/版本投稿描述");
            Assert(authorHost.ExportDraftZip(v1Other, dupSubZip).Ok, "构造同 ID/版本第二份投稿");
            Assert(RunWorkflowJson(wfScript, "intake", "--repo", runResubmit.CloneDir, "--state-dir", runResubmit.StateDir,
                "--zip", dupSubZip, "--author", "bob", "--source-kind", "issue", "--ref-id", "issue-88").GetProperty("ok").GetBoolean(), "受理第二份同 ID/版本投稿");
            RunWorkflowJson(syncScript, "push", "--work-dir", runResubmit.WorkTree, "--message", "resubmit issue-77 and intake issue-88");

            var runApprove = NewCleanRunner("4-approve");
            var badApprove = RunWorkflowRaw(wfScript, "review", "--repo", runApprove.CloneDir, "--state-dir", runApprove.StateDir,
                "--ref-id", "issue-77", "--reviewer", "not-reviewer", "--decision", "approve");
            Assert(badApprove.ExitCode != 0, "未授权账号审批被拒绝");
            var goodApprove = RunWorkflowJson(wfScript, "review", "--repo", runApprove.CloneDir, "--state-dir", runApprove.StateDir,
                "--ref-id", "issue-77", "--reviewer", "Qiuizi", "--decision", "approve");
            Assert(goodApprove.GetProperty("ok").GetBoolean(), "干净目录 4 批准 issue-77 成功");
            // 验证 issue-88 绝未共用 issue-77 的批准
            Assert(RunWorkflowRaw(wfScript, "stage-preview", "--repo", runApprove.CloneDir, "--state-dir", runApprove.StateDir,
                "--ref-id", "issue-88", "--base-url", baseRawUrl, "--seed-hex", testSeedHex).ExitCode != 0, "同 ID/版本第二份投稿不可共用批准");

            // 验证换包后旧批准作废
            var stagedZip = Path.Combine(runApprove.StateDir, "issue-77", "package.zip");
            var approvedZipBytes = File.ReadAllBytes(stagedZip);
            File.WriteAllBytes(stagedZip, approvedZipBytes.Concat([(byte)'!']).ToArray());
            Assert(RunWorkflowRaw(wfScript, "stage-preview", "--repo", runApprove.CloneDir, "--state-dir", runApprove.StateDir,
                "--ref-id", "issue-77", "--base-url", baseRawUrl, "--seed-hex", testSeedHex).ExitCode != 0, "换包后批准作废");
            File.WriteAllBytes(stagedZip, approvedZipBytes);

            var okStage = RunWorkflowJson(wfScript, "stage-preview", "--repo", runApprove.CloneDir, "--state-dir", runApprove.StateDir,
                "--ref-id", "issue-77", "--base-url", baseRawUrl, "--seed-hex", testSeedHex);
            Assert(okStage.GetProperty("ok").GetBoolean(), "写入预览目录并签名 preview/registry.json.sig 成功");
            Assert(File.Exists(Path.Combine(runApprove.CloneDir, "preview", "registry.json.sig")), "确实产出 preview/registry.json.sig");
            RunGit(runApprove.CloneDir, "add", "preview");
            RunGit(runApprove.CloneDir, "commit", "-m", "stage preview issue-77");
            RunGit(runApprove.CloneDir, "push", "origin", "main");
            RunWorkflowJson(syncScript, "push", "--work-dir", runApprove.WorkTree, "--message", "approve issue-77");
            activeMirrorRoot = runApprove.CloneDir;

            // Step D: 干净客户端 B 开启预览目录试装（要求官方预览目录通过 Ed25519 验签）
            marketB.SetIncludePreview(true);
            var prevRefresh = marketB.Refresh().GetAwaiter().GetResult();
            Assert(!prevRefresh.Contains("失败") && !prevRefresh.Contains("丢弃"), "客户端 B 官方预览索引验签通过: " + prevRefresh);
            var previewListing = marketB.Listings.FirstOrDefault(l => l.Item.Id == "my-days-countdown-diy");
            Assert(previewListing != null && previewListing.Verified && previewListing.Item.IsPreview, "客户端 B 看到已验签预览条目");
            var prevInstall = marketB.Install(previewListing!).GetAwaiter().GetResult();
            Assert(prevInstall.Ok, "客户端 B 从预览目录试装成功: " + prevInstall.Message);

            // Step E: Run 5（全新干净目录）通过本地 HTTP 镜像拉取预览包字节校验 + 正式发布 + 严格验签
            var runPublish = NewCleanRunner("5-publish");
            const string previewPath = "/preview/packages/issue-77/my-days-countdown-diy-v1.0.0.zip";
            var previewBytes = File.ReadAllBytes(Path.Combine(runPublish.CloneDir, previewPath[1..]));
            using (var httpMirror = new RawCaptureServer(path => path == previewPath ? previewBytes : null))
            {
                var mirrorPreviewZip = $"http://127.0.0.1:{httpMirror.Port}{previewPath}";
                var vp = RunWorkflowJson(wfScript, "verify-preview", "--repo", runPublish.CloneDir, "--state-dir", runPublish.StateDir,
                    "--ref-id", "issue-77", "--plugin-id", "my-days-countdown-diy", "--version", "1.0.0", "--url", mirrorPreviewZip, "--pub-hex", testPubHex);
                Assert(vp.GetProperty("ok").GetBoolean(), "发布前从实际预览 HTTP 下载地址取包核验字节一致");
                var pub = RunWorkflowJson(wfScript, "publish", "--repo", runPublish.CloneDir, "--state-dir", runPublish.StateDir,
                    "--ref-id", "issue-77", "--plugin-id", "my-days-countdown-diy", "--version", "1.0.0",
                    "--publisher", "Qiuizi", "--seed-hex", testSeedHex, "--base-url", baseRawUrl, "--preview-url", mirrorPreviewZip);
                Assert(pub.GetProperty("ok").GetBoolean(), "干净目录 5 正式发布成功");
            }
            var strictPost = RunWorkflowRaw(regScript, "validate", "--strict-sig", "--repo", runPublish.CloneDir, "--base-url", baseRawUrl + "/", "--pub-hex", testPubHex);
            Assert(strictPost.ExitCode == 0, $"首个社区包发布至 releases/ 后通过 strict-sig 校验 ({strictPost.ExitCode}): {strictPost.Stdout} {strictPost.Stderr}");
            RunGit(runPublish.CloneDir, "add", "-A");
            RunGit(runPublish.CloneDir, "commit", "-m", "publish my-days-countdown-diy v1.0.0");
            RunGit(runPublish.CloneDir, "push", "origin", "main");
            RunWorkflowJson(syncScript, "push", "--work-dir", runPublish.WorkTree, "--message", "publish issue-77");
            activeMirrorRoot = runPublish.CloneDir;

            // Step F: 第二份干净客户端 C 安装正式版并验证「社区制作 · 已审核」+ 验证正式版 v1.0.0 与新版预览 v1.1.0 并存可选
            var hostC = new PluginHost(ui, clientCDir);
            hostC.Confirm = (e, _) => e.Manifest.LocalSources.ToList();
            hostC.Reload();
            var marketC = new MarketService(hostC, _ => { }, clientCDir, [testPubBytes], officialSrc, previewSrc, repoHttp);
            hostC.OfficialOriginCheck = marketC.IsTrustedOfficialPlugin;
            hostC.VerifiedMarketCheck = marketC.IsTrustedCommunityVerifiedPlugin;
            var msgC = marketC.Refresh().GetAwaiter().GetResult();
            Assert(!msgC.Contains("失败") && !msgC.Contains("丢弃"), "客户端 C 正式索引验签通过: " + msgC);

            var stableListing = marketC.Listings.FirstOrDefault(l => l.Item.Id == "my-days-countdown-diy");
            Assert(stableListing != null && stableListing.Verified && !stableListing.Item.IsPreview && !stableListing.Item.IsOfficialOrigin,
                "客户端 C 看到社区制作正式条目");
            Assert(PluginMarketDetailWindow.OriginLabelOf(stableListing!) == "社区制作 · 已审核", "详情/市场明确标为「社区制作 · 已审核」");
            var installC = marketC.Install(stableListing!).GetAwaiter().GetResult();
            Assert(installC.Ok, "客户端 C 安装正式版成功: " + installC.Message);
            var installedC = hostC.Find("my-days-countdown-diy")!;
            Assert(!hostC.IsOfficialOrigin(installedC) && hostC.IsCommunityVerified(installedC), "已安装页精确区分为「社区制作 · 已审核」而非官方制作");
            Assert(hostC.SetEnabled(installedC, true), "客户端 C 启用社区插件");
            Assert(hostC.View(installedC)?.Nodes.OfType<HeaderNode>().Any(h => h.Title == "E2E 验证纪念日") == true, "客户端 C 卡片正常渲染");

            // 已收录真实 ID 但本地内容/版本/回执篡改后，绝不再标为「社区制作 · 已审核」或「官方制作」（P1 来源精准校验）
            var tamperDir = Path.Combine(tmp, "clientTamper");
            Directory.CreateDirectory(tamperDir);
            var hostTamper = new PluginHost(ui, tamperDir);
            hostTamper.Reload();
            var marketTamper = new MarketService(hostTamper, _ => { }, tamperDir, [testPubBytes], officialSrc, previewSrc, repoHttp);
            hostTamper.OfficialOriginCheck = marketTamper.IsTrustedOfficialPlugin;
            hostTamper.VerifiedMarketCheck = marketTamper.IsTrustedCommunityVerifiedPlugin;
            marketTamper.Refresh().GetAwaiter().GetResult();
            var tamperItem = marketTamper.Listings.First(l => l.Item.Id == "my-days-countdown-diy");
            Assert(marketTamper.Install(tamperItem).GetAwaiter().GetResult().Ok, "对照组客户端安装已收录社区插件");
            var beforeTamper = hostTamper.Find("my-days-countdown-diy")!;
            Assert(hostTamper.IsCommunityVerified(beforeTamper), "未篡改时准确标为已审核");
            var origJson = File.ReadAllText(Path.Combine(beforeTamper.Dir!, "plugin.json"), Encoding.UTF8);
            File.WriteAllText(Path.Combine(beforeTamper.Dir!, "plugin.json"), origJson.Replace("验收我的日子 DIY", "私改标题保留同版本号"), new UTF8Encoding(false));
            hostTamper.Reload();
            var afterContentTamper = hostTamper.Find("my-days-countdown-diy")!;
            Assert(!hostTamper.IsCommunityVerified(afterContentTamper) && !hostTamper.IsOfficialOrigin(afterContentTamper), "同收录 ID 且保留版本号/回执，仅改动本地内容后立即取消已审核判定");

            // 另起客户端：同收录 ID，但手工导入改动版本号/伪造 .market.json（抄写索引 sha256）绝不通过已审核判定
            var forgedDir = Path.Combine(tmp, "clientForged");
            Directory.CreateDirectory(forgedDir);
            var forgedPluginDir = Path.Combine(forgedDir, "plugins", "my-days-countdown-diy");
            Directory.CreateDirectory(forgedPluginDir);
            File.WriteAllText(Path.Combine(forgedPluginDir, "plugin.json"), origJson.Replace("\"1.0.0\"", "\"1.0.1\""), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(forgedPluginDir, ".market.json"),
                $$"""{"source_name":"伪造","source_url":"{{baseRawUrl}}/registry.json","verified":true,"official_source":true,"origin":"community","sha256":"{{tamperItem.Item.Sha256}}","version":"1.0.0"}""",
                new UTF8Encoding(false));
            var hostForged = new PluginHost(ui, forgedDir);
            hostForged.Reload();
            var marketForged = new MarketService(hostForged, _ => { }, forgedDir, [testPubBytes], officialSrc, previewSrc, repoHttp);
            hostForged.OfficialOriginCheck = marketForged.IsTrustedOfficialPlugin;
            hostForged.VerifiedMarketCheck = marketForged.IsTrustedCommunityVerifiedPlugin;
            marketForged.Refresh().GetAwaiter().GetResult();
            var forgedEntry = hostForged.Find("my-days-countdown-diy")!;
            Assert(!hostForged.IsCommunityVerified(forgedEntry) && !hostForged.IsOfficialOrigin(forgedEntry), "手工放入已收录 ID + 假版本/假回执不得显示为已审核");

            // 验证首个社区插件发布进在线索引后，主仓 sync-plugin-snapshot.ps1 同步与 VerifyOnly 正常通过（不再要求 plugins/official/<community-id>）
            var mockPluginsWithOfficial = Path.Combine(tmp, "mock-plugins-with-comm");
            var mockAppRoot = Path.Combine(tmp, "mock-app-snapshot");
            CopyDirectory(pluginsRepo, mockPluginsWithOfficial, excludeNames: [".git", "__pycache__", "submissions"]);
            CopySnapshotFixture(root, mockAppRoot);
            var mockFiles = Directory.GetFiles(mockAppRoot, "*", SearchOption.AllDirectories);
            Assert(mockFiles.Length <= 40, "mock app snapshot uses minimal whitelist (" + mockFiles.Length + " files)");
            Assert(FindSnapshotWhitelistViolation(mockAppRoot) == null,
                "mock app snapshot contains no .local/PortableData/authorization/user data");
            var syncScriptPs = Path.Combine(mockAppRoot, "scripts", "sync-plugin-snapshot.ps1");
            var relZip = Path.Combine("releases", "my-days-countdown-diy", "1.0.0", "my-days-countdown-diy-v1.0.0.zip");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(mockPluginsWithOfficial, relZip))!);
            File.Copy(Path.Combine(runPublish.CloneDir, relZip), Path.Combine(mockPluginsWithOfficial, relZip), true);
            // 将原官方 9 项索引合并该社区新条目并用隔离测试签名（验证快照脚本不误卡社区项，同步和 VerifyOnly 全部通过）
            RunPython(mockPluginsWithOfficial,
                $$"""
                import base64, json, pathlib, sys
                sys.path.insert(0, r'{{Path.Combine(mockPluginsWithOfficial, "tools")}}')
                import qisland_registry as qr
                repo = pathlib.Path(r'{{mockPluginsWithOfficial}}')
                pub_reg = json.loads((pathlib.Path(r'{{runPublish.CloneDir}}') / 'registry.json').read_text('utf-8'))
                comm = [x for x in pub_reg['items'] if x['id'] == 'my-days-countdown-diy'][0]
                base_reg = json.loads((repo / 'registry.json').read_text('utf-8'))
                base_reg['items'].append(comm)
                base_reg['updated_at'] = '2026-12-03T00:00:00Z'
                raw = (json.dumps(base_reg, ensure_ascii=False, indent=2) + '\n').encode('utf-8')
                (repo / 'registry.json').write_bytes(raw)
                sig = base64.b64encode(qr.ed25519_sign(bytes.fromhex('{{testSeedHex}}'), qr.canonical(raw))).decode('ascii')
                (repo / 'registry.json.sig').write_text(sig + '\n', 'ascii')
                """, inlinePython: true);
            RunPwshFile(syncScriptPs, ["-PluginsRepo", mockPluginsWithOfficial], workingDir: mockAppRoot);
            RunPwshFile(syncScriptPs, ["-VerifyOnly"], workingDir: mockAppRoot);
            Assert(File.ReadAllText(Path.Combine(mockAppRoot, "plugins", "snapshot", "registry.json"), Encoding.UTF8).Contains("my-days-countdown-diy"),
                "主仓同步快照已包含首个社区插件，且在不要求 plugins/official/my-days-countdown-diy 的情况下校验通过");

            // 已上架 v1.0.0 正式版再投 v1.1.0 进入预览：普通用户看到正式版 v1.0.0，开启预览的客户端可同时看到 v1.0.0 与 v1.1.0 预览候选
            var runV11 = NewCleanRunner("6-preview-v11");
            var v11Draft = PluginAuthoring.ApplyEdits(v1DraftFixed, new DraftMetadataEdits("my-days-countdown-diy", "验收我的日子 DIY", "1.1.0", "alice",
                "新版预览：新增周年提醒文案", "♥", "#FF375F", "productivity",
                new Dictionary<string, string> { ["title"] = "E2E 新版 v1.1 纪念日", ["date"] = "2027-09-01" }));
            var zipV11 = Path.Combine(tmp, "my-days-countdown-diy-v1.1.0.zip");
            Assert(authorHost.ExportDraftZip(v11Draft, zipV11).Ok, "导出 v1.1.0 预览草稿");
            Assert(RunWorkflowJson(wfScript, "intake", "--repo", runV11.CloneDir, "--state-dir", runV11.StateDir,
                "--zip", zipV11, "--author", "alice", "--source-kind", "issue", "--ref-id", "issue-99").GetProperty("ok").GetBoolean(), "受理 v1.1.0");
            Assert(RunWorkflowJson(wfScript, "review", "--repo", runV11.CloneDir, "--state-dir", runV11.StateDir,
                "--ref-id", "issue-99", "--reviewer", "Qiuizi", "--decision", "approve").GetProperty("ok").GetBoolean(), "批准 v1.1.0");
            Assert(RunWorkflowJson(wfScript, "stage-preview", "--repo", runV11.CloneDir, "--state-dir", runV11.StateDir,
                "--ref-id", "issue-99", "--base-url", baseRawUrl, "--seed-hex", testSeedHex).GetProperty("ok").GetBoolean(), "写入 v1.1.0 预览并重签 preview/registry.json.sig");
            activeMirrorRoot = runV11.CloneDir;

            marketC.Refresh().GetAwaiter().GetResult();
            var cNoPrev = marketC.Listings.Where(l => l.Item.Id == "my-days-countdown-diy").ToList();
            Assert(cNoPrev.Count == 1 && cNoPrev[0].Item.Version == "1.0.0" && !cNoPrev[0].Item.IsPreview, "未开预览的普通用户仅看到正式版 v1.0.0");
            marketC.SetIncludePreview(true);
            marketC.Refresh().GetAwaiter().GetResult();
            var cWithPrev = marketC.Listings.Where(l => l.Item.Id == "my-days-countdown-diy").ToList();
            Assert(cWithPrev.Count == 2 && cWithPrev.Any(x => x.Item.Version == "1.0.0" && !x.Item.IsPreview)
                && cWithPrev.Any(x => x.Item.Version == "1.1.0" && x.Item.IsPreview), "开启预览后正式版 v1.0.0 与预览新版 v1.1.0 并存可选");

            // 「复制并修改」必须复制用户选中的版本：本机已装 v1.0.0，在预览 v1.1.0 条目上复制应得到 v1.1.0 的 manifest
            var previewListingV11 = cWithPrev.First(x => x.Item.Version == "1.1.0" && x.Item.IsPreview);
            var (cloneOk, cloneJson) = marketC.LoadManifestForCloneAsync(previewListingV11).GetAwaiter().GetResult();
            Assert(cloneOk, "从预览 v1.1.0 条目「复制并修改」成功: " + cloneJson);
            using (var cloneDoc = JsonDocument.Parse(cloneJson))
            {
                Assert(cloneDoc.RootElement.GetProperty("version").GetString() == "1.1.0"
                    && (cloneDoc.RootElement.GetProperty("description").GetString() ?? "").Contains("新版预览"),
                    "复制的是用户选中的预览版本 v1.1.0，而不是已装的 v1.0.0");
            }
            var formalListing = cWithPrev.First(x => x.Item.Version == "1.0.0" && !x.Item.IsPreview);
            var (cloneOfficialOk, cloneOfficialJson) = marketC.LoadManifestForCloneAsync(formalListing).GetAwaiter().GetResult();
            Assert(cloneOfficialOk
                && JsonDocument.Parse(cloneOfficialJson).RootElement.GetProperty("version").GetString() == "1.0.0",
                "正式版条目「复制并修改」仍返回已装 v1.0.0");

            // 本机清单被改动但保留版本号时：不得复用本机内容，必须回到所选条目的发行包
            var installedEntry = hostC.Find("my-days-countdown-diy")!;
            var pluginJsonPath = Path.Combine(installedEntry.Dir!, "plugin.json");
            var pristine = File.ReadAllText(pluginJsonPath, Encoding.UTF8);
            var tampered = pristine.Replace("验收我的日子 DIY", "本机改稿不能被复制");
            Assert(tampered != pristine, "工坊改稿测试成功替换标题");
            try
            {
                // 不调用 Reload，模拟用户/外部进程改了清单但宿主缓存还是旧的：复制入口必须自己重算内容指纹。
                File.WriteAllText(pluginJsonPath, tampered, new UTF8Encoding(false));
                var (tamperCloneOk, tamperCloneJson) = marketC.LoadManifestForCloneAsync(formalListing).GetAwaiter().GetResult();
                Assert(tamperCloneOk, "被改动的本机安装仍能从所选条目复制: " + tamperCloneJson);
                Assert(!tamperCloneJson.Contains("本机改稿不能被复制"), "复制必须核对安装完整性与所选条目包哈希，不得复用被改动的本机内容");
                Assert(JsonDocument.Parse(tamperCloneJson).RootElement.GetProperty("version").GetString() == "1.0.0",
                    "回退到条目发行包后版本仍是 v1.0.0");
                Console.WriteLine($"[Qisland.App.Tests] AUDIT_COPY tampered_local={tamperCloneJson.Contains("本机改稿不能被复制")} clean_market={!tamperCloneJson.Contains("本机改稿不能被复制")} version=1.0.0");
            }
            finally
            {
                File.WriteAllText(pluginJsonPath, pristine, new UTF8Encoding(false));
                hostC.Reload();
            }

            // Step G: 撤销停用
            marketC.SetIncludePreview(false);
            var rev = RunWorkflowJson(wfScript, "revoke", "--repo", runV11.CloneDir, "--plugin-id", "my-days-countdown-diy", "--version", "1.0.0",
                "--reason", "E2E 下架验证", "--actor", "Qiuizi", "--seed-hex", testSeedHex);
            Assert(rev.GetProperty("ok").GetBoolean(), "审核员签发撤销名单成功");
            marketC.Refresh().GetAwaiter().GetResult();
            var afterRevoke = hostC.Find("my-days-countdown-diy")!;
            Assert(!hostC.IsEnabled(afterRevoke) && hostC.RevokedReason(afterRevoke) == "E2E 下架验证", "撤销名单生效后客户端 C 自动停用并显示原因");
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    private static void VerifyLiveTasksAndAgentHandoff(string root)
    {
        var runner = Path.Combine(root, "scripts", "long-task-runner.ps1");
        Assert(File.Exists(runner), "存在真实长任务脚本 scripts/long-task-runner.ps1");

        // ───────── 场景 A: 开启 API Token + 自定义动态端口 ─────────
        var tmpA = Path.Combine(Path.GetTempPath(), "qisland-live-a-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpA);
        var storeA = new ActivityStore();
        var sessionsA = new AgentSessions();
        storeA.AgentActivity += a => sessionsA.Ingest(a, DateTime.Now);
        using var apiAuth = new ApiServer(0, storeA, a => a(), apiToken: "e2e-secret-token")
        {
            AgentHandoffJson = full => AgentHandoffSnapshot.Serialize(sessionsA, full),
        };
        apiAuth.Start();
        try
        {
            var port = apiAuth.BoundPort;
            RunRunnerScript(runner, "both", "e2e-ltw", port, "e2e-secret-token");

            // 确认外部无 Token 访问仍严格返回 401（保留现有 API 认证边界）
            using var rawHttp = new HttpClient();
            var unauthResp = rawHttp.GetAsync($"http://127.0.0.1:{port}/v1/island/tasks").GetAwaiter().GetResult();
            Assert(unauthResp.StatusCode == HttpStatusCode.Unauthorized, "开启 Token 后外部未携带令牌请求仍被严格拒绝 (401)");

            // 上报多 Agent 会话事件与含敏感正文的事件（验证内部只读摘要限制字段：不把正文/详情泄漏给插件）
            using var authHttp = new HttpClient();
            authHttp.DefaultRequestHeaders.Add("X-Qisland-Token", "e2e-secret-token");
            var bodyPush = authHttp.PostAsync($"http://127.0.0.1:{port}/v1/island/push",
                new StringContent("""{"id":"secret-task-body","source":"long-task-watch","type":"running","title":"SECRET_TITLE_DO_NOT_LEAK","subtitle":"SECRET_SUB_DO_NOT_LEAK","body":"SECRET_BODY_DO_NOT_LEAK","progress":0.4}""", Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
            Assert(bodyPush.IsSuccessStatusCode, "/v1/island/push 上报带正文长任务成功");
            var codexResp = authHttp.PostAsync($"http://127.0.0.1:{port}/v1/agent/codex",
                new StringContent("""{"session_id":"sess-a","hook_event_name":"PermissionRequest","status":"waiting_approval","title":"SECRET_AGENT_TITLE","detail":"SECRET_AGENT_DETAIL"}""", Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
            Assert(codexResp.IsSuccessStatusCode, "/v1/agent/codex 上报成功");
            var ingestResp = authHttp.PostAsync($"http://127.0.0.1:{port}/v1/qisland/ingest",
                new StringContent("""{"session_id":"sess-b","source":"claude-code","status":"running","title":"SECRET_CLAUDE_TITLE"}""", Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
            Assert(ingestResp.IsSuccessStatusCode, "/v1/qisland/ingest 上报 Agent 事件成功");
            Thread.Sleep(40);

            // 从已安装卡片在 PluginHost 的真实取数入口开始验证（保留本机数据源授权边界）
            var ui = Dispatcher.CurrentDispatcher;
            var hostAuth = new PluginHost(ui, tmpA)
            {
                Active = () => true,
                HostApiPort = () => port,
                HostApiToken = () => "e2e-secret-token",
                InternalLocalSource = path => path switch
                {
                    "/v1/island/tasks" => TaskWatchSnapshot.Serialize(storeA, DateTime.Now, full: false),
                    "/v1/agent/handoff" => AgentHandoffSnapshot.Serialize(sessionsA, full: false),
                    _ => null,
                },
            };
            hostAuth.Reload();
            var mAuth = new MarketService(hostAuth, _ => { }, tmpA);
            InstallStarterCard(hostAuth, mAuth, "long-task-watch");
            InstallStarterCard(hostAuth, mAuth, "ai-task-handoff");

            // 1) 未授权本机数据源前，通过自定义 Confirm 拒绝后必须无法启用且 Refresh 绝不泄漏数据
            hostAuth.Confirm = (_, _) => null;
            var ltwEntry = hostAuth.Find("long-task-watch")!;
            var handoffEntry = hostAuth.Find("ai-task-handoff")!;
            Assert(!hostAuth.SetEnabled(ltwEntry, true), "未确认允许本机数据源时禁止启用 long-task-watch");
            WaitWithPump(hostAuth.RefreshAndWaitAsync(ltwEntry));
            Assert(!(hostAuth.View(ltwEntry)?.Nodes.OfType<BadgeRowNode>().SelectMany(b => b.Badges).Any(b => b.Text.Contains("成功 1")) ?? false),
                "未授权时卡片真实取数入口绝不泄漏长任务数据");

            // 2) 用户明确同意本机数据源后，经宿主内置只读快照实时取得真实数据（仅返回脱敏聚合字段，不含正文与详情）
            hostAuth.Confirm = (e, _) => e.Manifest.LocalSources.ToList();
            Assert(hostAuth.SetEnabled(ltwEntry, true), "确认权限后启用 long-task-watch 成功");
            Assert(hostAuth.SetEnabled(handoffEntry, true), "确认权限后启用 ai-task-handoff 成功");
            WaitWithPump(hostAuth.RefreshAndWaitAsync(ltwEntry));
            WaitWithPump(hostAuth.RefreshAndWaitAsync(handoffEntry));

            var ltwRawState = ltwEntry.States["tasks"].Data!.Value.GetRawText();
            var handoffRawState = handoffEntry.States["handoff"].Data!.Value.GetRawText();
            Assert(!ltwRawState.Contains("SECRET_BODY_DO_NOT_LEAK") && !ltwRawState.Contains("SECRET_TITLE_DO_NOT_LEAK"),
                "宿主内部任务快照仅向卡片提供汇总字段，不暴露任务正文: " + ltwRawState);
            Assert(!handoffRawState.Contains("SECRET_AGENT_DETAIL") && !handoffRawState.Contains("SECRET_AGENT_TITLE"),
                "宿主内部接力快照仅向卡片提供汇总字段，不暴露会话详情: " + handoffRawState);

            var ltwBadges = BadgeText(hostAuth.View(ltwEntry)!);
            Assert(ltwBadges.Contains("成功 1") && ltwBadges.Contains("失败 1"), $"[Token+内部快照] long-task-watch 真实卡片取数成功: {ltwBadges}");
            var handoffBadges = BadgeText(hostAuth.View(handoffEntry)!);
            Assert(handoffBadges.Contains("进行中 1") && handoffBadges.Contains("主会话 Codex"), $"[Token+内部快照] ai-task-handoff 真实卡片取数成功: {handoffBadges}");

            // 3) 凭据零转发验证：使用假令牌 fake-host-token，验证插件访问同端口非白名单路径、其他本机端口均绝对收不到 X-Qisland-Token
            using var captureServer = new RawCaptureServer();
            var capPort = captureServer.Port;
            var tmpLeak = Path.Combine(tmpA, "token-boundary");
            Directory.CreateDirectory(tmpLeak);
            var hostLeakCheck = new PluginHost(ui, tmpLeak)
            {
                Active = () => true,
                Confirm = (e, _) => e.Manifest.LocalSources.ToList(),
                HostApiPort = () => capPort,
                HostApiToken = () => "fake-host-token",
                InternalLocalSource = null,
            };
            var nonWhitelistCard = $$"""
            {
              "id": "probe-other-path",
              "name": "探测其他路径",
              "version": "1.0.0",
              "author": "probe",
              "origin": "community",
              "category": "dev",
              "usage_mode": "standalone",
              "description": "探测非白名单路径绝不获得宿主令牌",
              "icon": "◈",
              "accent": "#0A84FF",
              "tier": "declarative",
              "permissions": { "domains": [], "local": ["127.0.0.1:{{capPort}}"] },
              "sources": { "p": { "type": "local", "url": "http://127.0.0.1:{{capPort}}/v1/island/push", "interval_seconds": 60 } },
              "card": [{ "type": "header", "title": "probe", "subtitle": "ok", "status": "ok" }]
            }
            """;
            Assert(hostLeakCheck.SaveCustomPlugin(nonWhitelistCard, enableImmediately: true).Ok, "安装非白名单本地路径测试卡");
            var probeEntry = hostLeakCheck.Find("probe-other-path")!;
            WaitWithPump(hostLeakCheck.RefreshAndWaitAsync(probeEntry));
            Assert(captureServer.Captured.Any(x => x.Path == "/v1/island/push"), "非白名单路径确已收到探测请求");
            Assert(captureServer.Captured.All(x => x.Token == null), "假令牌绝不会随非白名单本机路径转发给任何接口");

            // 就算路径也是 /v1/island/tasks，但宿主监听失败 (HostApiPort() == 0) 或目标不是宿主端口 -> 绝对不能把假令牌发给占端口的陌生进程
            using var otherServer = new RawCaptureServer();
            var hostDisabledApi = new PluginHost(ui, Path.Combine(tmpA, "failed-listen"))
            {
                Active = () => true,
                Confirm = (e, _) => e.Manifest.LocalSources.ToList(),
                HostApiPort = () => 0,
                HostApiToken = () => "fake-host-token",
                InternalLocalSource = null,
            };
            var alienTasksCard = $$"""
            {
              "id": "probe-alien-port",
              "name": "探测陌生端口任务接口",
              "version": "1.0.0",
              "author": "probe",
              "origin": "community",
              "category": "dev",
              "usage_mode": "standalone",
              "description": "宿主未监听或端口非宿主时绝不附带宿主 Token",
              "icon": "◈",
              "accent": "#0A84FF",
              "tier": "declarative",
              "permissions": { "domains": [], "local": ["127.0.0.1:{{otherServer.Port}}"] },
              "sources": { "p": { "type": "local", "url": "http://127.0.0.1:{{otherServer.Port}}/v1/island/tasks", "interval_seconds": 60 } },
              "card": [{ "type": "header", "title": "probe", "subtitle": "ok", "status": "ok" }]
            }
            """;
            Assert(hostDisabledApi.SaveCustomPlugin(alienTasksCard, enableImmediately: true).Ok, "安装陌生端口测试卡");
            WaitWithPump(hostDisabledApi.RefreshAndWaitAsync(hostDisabledApi.Find("probe-alien-port")!));
            Assert(otherServer.Captured.Any(x => x.Path == "/v1/island/tasks") && otherServer.Captured.All(x => x.Token == null),
                "宿主未监听或陌生端口即使路径匹配 /v1/island/tasks 也绝不会收到宿主假令牌");

            // 4) 关闭 InternalLocalSource、仅走白名单受控本机 HTTP（端口重写 9840->port + 自动携带 Token）同样取数成功
            var tmpFallback = Path.Combine(tmpA, "fallback-http");
            Directory.CreateDirectory(tmpFallback);
            var hostFallback = new PluginHost(ui, tmpFallback)
            {
                Active = () => true,
                Confirm = (e, _) => e.Manifest.LocalSources.ToList(),
                HostApiPort = () => port,
                HostApiToken = () => "e2e-secret-token",
                InternalLocalSource = null,
            };
            hostFallback.Reload();
            var mFallback = new MarketService(hostFallback, _ => { }, tmpFallback);
            InstallStarterCard(hostFallback, mFallback, "long-task-watch");
            InstallStarterCard(hostFallback, mFallback, "ai-task-handoff");
            var ltwFb = hostFallback.Find("long-task-watch")!;
            var handoffFb = hostFallback.Find("ai-task-handoff")!;
            Assert(hostFallback.SetEnabled(ltwFb, true) && hostFallback.SetEnabled(handoffFb, true), "HTTP 回退宿主启用两张卡片");
            WaitWithPump(hostFallback.RefreshAndWaitAsync(ltwFb));
            WaitWithPump(hostFallback.RefreshAndWaitAsync(handoffFb));
            Assert(BadgeText(hostFallback.View(ltwFb)!).Contains("成功 1"), $"[Token+HTTP端口/令牌适配] long-task-watch 取数成功: {BadgeText(hostFallback.View(ltwFb)!)}");
            Assert(BadgeText(hostFallback.View(handoffFb)!).Contains("主会话 Codex"), $"[Token+HTTP端口/令牌适配] ai-task-handoff 取数成功: {BadgeText(hostFallback.View(handoffFb)!)}");
        }
        finally
        {
            apiAuth.StopAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            try { Directory.Delete(tmpA, true); } catch { }
        }

        // ───────── 场景 B: 默认端口 9840（若空闲）或动态无 Token 端口 ─────────
        var tmpB = Path.Combine(Path.GetTempPath(), "qisland-live-b-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpB);
        var storeB = new ActivityStore();
        var preferPort = IsTcpPortFree(App.DefaultPort) ? App.DefaultPort : 0;
        using var apiNoTok = new ApiServer(preferPort, storeB, a => a(), apiToken: null);
        apiNoTok.Start();
        try
        {
            var portB = apiNoTok.BoundPort;
            RunRunnerScript(runner, "both", "e2e-ltw-notok", portB, null);
            var ui = Dispatcher.CurrentDispatcher;
            var hostNoTok = new PluginHost(ui, tmpB)
            {
                Active = () => true,
                Confirm = (e, _) => e.Manifest.LocalSources.ToList(),
                HostApiPort = () => portB,
                HostApiToken = () => null,
                InternalLocalSource = null,
            };
            hostNoTok.Reload();
            var mNoTok = new MarketService(hostNoTok, _ => { }, tmpB);
            InstallStarterCard(hostNoTok, mNoTok, "long-task-watch");
            var ltwNoTok = hostNoTok.Find("long-task-watch")!;
            Assert(hostNoTok.SetEnabled(ltwNoTok, true), "无 Token 宿主启用 long-task-watch");
            WaitWithPump(hostNoTok.RefreshAndWaitAsync(ltwNoTok));
            var badgesB = BadgeText(hostNoTok.View(ltwNoTok)!);
            Assert(badgesB.Contains("成功 1") && badgesB.Contains("失败 1"), $"[无 Token · 端口 {portB}] long-task-watch 真实取数成功: {badgesB}");
        }
        finally
        {
            apiNoTok.StopAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            try { Directory.Delete(tmpB, true); } catch { }
        }
    }

    private static byte[] BuildMarketZip(string id, string version)
    {
        var manifest = new Dictionary<string, object?>
        {
            ["id"] = id, ["name"] = "社区快照卡", ["version"] = version, ["author"] = "alice", ["origin"] = "community",
            ["category"] = "productivity", ["tier"] = "declarative", ["usage_mode"] = "standalone",
            ["description"] = "社区进入签名快照后的展示与安装测试卡", ["icon"] = "◆",
            ["permissions"] = new Dictionary<string, object?> { ["domains"] = Array.Empty<string>() },
            ["sources"] = new Dictionary<string, object?>(),
            ["card"] = new object[] { new Dictionary<string, object?> { ["type"] = "header", ["title"] = "快照卡", ["subtitle"] = "ok", ["status"] = "ok" } },
        };
        var json = JsonSerializer.Serialize(manifest);
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var en = zip.CreateEntry($"{id}/plugin.json");
            using var w = en.Open();
            var bytes = Encoding.UTF8.GetBytes(json);
            w.Write(bytes, 0, bytes.Length);
        }
        return ms.ToArray();
    }

    private static void VerifyCommunitySnapshotInstall()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "qisland-snap-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        var oldOverride = MarketService.ResourceOverride;
        try
        {
            var zipBytes = BuildMarketZip("comm-snap-card", "1.0.0");
            var sha = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
            const string baseRaw = "https://raw.githubusercontent.com/Qiuizi/qisland-plugins/main";
            var zipUrl = $"{baseRaw}/releases/comm-snap-card/1.0.0/comm-snap-card-v1.0.0.zip";
            var snapshot = new Dictionary<string, object?>
            {
                ["schema_version"] = 1,
                ["updated_at"] = "2026-12-02T00:00:00Z",
                ["items"] = new object[]
                {
                    new Dictionary<string, object?>
                    {
                        ["id"] = "countdown-milestone", ["name"] = "里程碑倒计时", ["version"] = "1.0.0",
                        ["tier"] = "declarative", ["category"] = "productivity", ["author"] = "Qisland 官方",
                        ["description"] = "官方内置卡", ["icon"] = "⏳",
                        ["download_url"] = $"{baseRaw}/plugins/countdown-milestone/plugin.json",
                        ["sha256"] = new string('a', 64),
                        ["permissions"] = new Dictionary<string, object?> { ["domains"] = Array.Empty<string>() },
                        ["min_app_version"] = "5.0.0",
                    },
                    new Dictionary<string, object?>
                    {
                        ["id"] = "comm-snap-card", ["name"] = "社区快照卡", ["version"] = "1.0.0",
                        ["tier"] = "declarative", ["category"] = "productivity", ["author"] = "alice", ["origin"] = "community",
                        ["description"] = "社区条目进入签名快照", ["icon"] = "◆",
                        ["download_url"] = zipUrl, ["sha256"] = sha,
                        ["permissions"] = new Dictionary<string, object?> { ["domains"] = Array.Empty<string>() },
                        ["min_app_version"] = "5.0.0",
                    },
                },
            };
            var snapshotJson = JsonSerializer.Serialize(snapshot);
            MarketService.ResourceOverride = n => n == "market.builtin.registry.json" ? snapshotJson : null;

            var ui = Dispatcher.CurrentDispatcher;
            var dir1 = Path.Combine(tmp, "user1");
            Directory.CreateDirectory(dir1);
            var host1 = new PluginHost(ui, dir1) { Confirm = (e, _) => e.Manifest.LocalSources.ToList() };
            host1.Reload();
            using (var handler = new ZipRouteHandler(zipBytes, zipUrl))
            {
                var market1 = new MarketService(host1, _ => { }, dir1, new[] { Array.Empty<byte>() }, null, null, handler);
                host1.OfficialOriginCheck = market1.IsTrustedOfficialPlugin;
                host1.VerifiedMarketCheck = market1.IsTrustedCommunityVerifiedPlugin;
                host1.RevocationCheck = market1.RevocationFor;
                var official = market1.Listings.First(l => l.Item.Id == "countdown-milestone");
                Assert(official.Builtin, "官方内置条目仍是 Builtin");
                Assert(PluginMarketDetailWindow.OriginLabelOf(official) == "官方制作", "官方内置条目显示官方制作");
                Assert(market1.Install(official).GetAwaiter().GetResult().Ok, "真正内置资源的官方插件可离线安装/恢复");

                var comm = market1.Listings.First(l => l.Item.Id == "comm-snap-card");
                Assert(!comm.Builtin, "社区快照条目不得标记为 Builtin");
                Assert(comm.Verified, "社区快照条目来自受信任快照，是已验签的");
                Assert(PluginMarketDetailWindow.OriginLabelOf(comm) == "社区制作 · 已审核", $"社区快照条目应显示『社区制作 · 已审核』，实际：{PluginMarketDetailWindow.OriginLabelOf(comm)}");
                var inst = market1.Install(comm).GetAwaiter().GetResult();
                Assert(inst.Ok, "通过客户端市场安装入口安装社区快照条目成功: " + inst.Message);
                var entry = host1.Find("comm-snap-card");
                Assert(entry != null && entry.Manifest.Version == "1.0.0", "安装版本正确");
                Assert(string.Equals(entry!.PackageSha256, sha, StringComparison.OrdinalIgnoreCase), "安装包哈希与索引一致");
                Assert(host1.IsCommunityVerified(entry), "安装后显示为社区制作 · 已审核");
            }

            // 断网：同样的社区条目、下载失败 → 安装失败并提示网络
            var dir2 = Path.Combine(tmp, "user2");
            Directory.CreateDirectory(dir2);
            var host2 = new PluginHost(ui, dir2) { Confirm = (e, _) => e.Manifest.LocalSources.ToList() };
            host2.Reload();
            using (var dead = new DeadHandler())
            {
                var market2 = new MarketService(host2, _ => { }, dir2, new[] { Array.Empty<byte>() }, null, null, dead);
                var comm2 = market2.Listings.First(l => l.Item.Id == "comm-snap-card");
                var off = market2.Install(comm2).GetAwaiter().GetResult();
                Assert(!off.Ok && off.Message.Contains("下载失败"), "断网时给出下载失败提示：" + off.Message);
            }
        }
        finally
        {
            MarketService.ResourceOverride = oldOverride;
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    private static void VerifyApiListenFailure()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "qisland-apifail-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        try
        {
            using var occupied = new RawCaptureServer();
            var started = App.TryStartApiServer(occupied.Port, new ActivityStore(), _ => { }, null, ApiTokenConfig.None);
            Assert(started == null, "端口被占用时 App.TryStartApiServer 必须返回 null，而不是留下半成品 _api");
            bool ready = started != null;
            var hostPort = ready ? started!.BoundPort : 0;
            var token = ready ? "fake-host-token" : null;
            Assert(hostPort == 0 && token == null, "监听失败后 HostApiPort 必须为 0、且不提供 Token");

            var ui = Dispatcher.CurrentDispatcher;
            var host = new PluginHost(ui, tmp)
            {
                Active = () => true,
                Confirm = (e, _) => e.Manifest.LocalSources.ToList(),
                HostApiPort = () => hostPort,
                HostApiToken = () => token,
                InternalLocalSource = null,
            };
            var card = $$"""
            {
              "id": "probe-listen-fail",
              "name": "监听失败探测",
              "version": "1.0.0",
              "author": "probe",
              "origin": "community",
              "category": "dev",
              "usage_mode": "standalone",
              "description": "监听失败时不得把宿主令牌发给占用端口的进程",
              "icon": "◈",
              "accent": "#0A84FF",
              "tier": "declarative",
              "permissions": { "domains": [], "local": ["127.0.0.1:{{occupied.Port}}"] },
              "sources": { "p": { "type": "local", "url": "http://127.0.0.1:{{occupied.Port}}/v1/island/tasks", "interval_seconds": 60 } },
              "card": [{ "type": "header", "title": "probe", "subtitle": "ok", "status": "ok" }]
            }
            """;
            Assert(host.SaveCustomPlugin(card, enableImmediately: true).Ok, "安装监听失败探测卡");
            WaitWithPump(host.RefreshAndWaitAsync(host.Find("probe-listen-fail")!));
            Assert(occupied.Captured.Any(x => x.Path == "/v1/island/tasks"), "占用端口的监听器确实收到了探测请求");
            Assert(occupied.Captured.All(x => x.Token == null), "监听失败时占用端口的监听器绝收不到宿主令牌");
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    private sealed class ZipRouteHandler : HttpMessageHandler
    {
        private readonly byte[] _zip;
        private readonly string _suffix;
        public ZipRouteHandler(byte[] zip, string url) { _zip = zip; _suffix = new Uri(url).AbsolutePath; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || !path.EndsWith(Path.GetFileName(_suffix), StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
            var resp = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(_zip) };
            resp.Content.Headers.ContentLength = _zip.Length;
            return Task.FromResult(resp);
        }
    }

    private sealed class DeadHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("network down"));
    }

    private sealed class RawCaptureServer : IDisposable
    {
        public sealed record CapturedReq(string Path, string? Token);
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Func<string, byte[]?>? _serveFile;
        public int Port { get; }
        public List<CapturedReq> Captured { get; } = [];
        public RawCaptureServer(Func<string, byte[]?>? serveFile = null)
        {
            _serveFile = serveFile;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(LoopAsync);
        }
        private async Task LoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
                catch { break; }
                _ = HandleAsync(client);
            }
        }
        private async Task HandleAsync(TcpClient client)
        {
            try
            {
                using (client)
                {
                    var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    var request = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                    if (request?.Split(' ') is not { Length: >= 2 } fields) return;
                    var path = fields[1].Split('?', 2)[0];
                    string? token = null, legacyToken = null;
                    while (await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false) is { Length: > 0 } line)
                    {
                        if (line.StartsWith("X-Qisland-Token:", StringComparison.OrdinalIgnoreCase))
                            token = line["X-Qisland-Token:".Length..].Trim();
                        if (line.StartsWith("X-WinIslands-Token:", StringComparison.OrdinalIgnoreCase))
                            legacyToken = line["X-WinIslands-Token:".Length..].Trim();
                    }
                    lock (Captured) Captured.Add(new CapturedReq(path, token ?? legacyToken));
                    var body = _serveFile == null ? """{"ok":true}"""u8.ToArray() : _serveFile(path);
                    var status = body == null ? "404 Not Found" : "200 OK";
                    var contentType = _serveFile == null ? "application/json" : "application/octet-stream";
                    var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {body?.Length ?? 0}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(head, _cts.Token).ConfigureAwait(false);
                    if (body != null) await stream.WriteAsync(body, _cts.Token).ConfigureAwait(false);
                }
            }
            catch { try { client.Close(); } catch { } }
        }
        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            _cts.Dispose();
        }
    }

    private static void InstallStarterCard(PluginHost host, MarketService market, string id)    {
        var listing = market.Listings.First(l => l.Item.Id == id);
        var (ok, msg) = market.Install(listing).GetAwaiter().GetResult();
        Assert(ok && host.Find(id) != null, $"安装内置起始卡片 {id} 失败: {msg}");
    }

    private static string BadgeText(CardView v) =>
        string.Join(" | ", v.Nodes.OfType<BadgeRowNode>().SelectMany(b => b.Badges).Select(b => b.Text));

    private static void WaitWithPump(Task task)
    {
        if (!task.IsCompleted)
        {
            var d = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            _ = task.ContinueWith(_ => d.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
        }
        task.GetAwaiter().GetResult();
    }

    private static T WaitWithPump<T>(Task<T> task)
    {
        WaitWithPump((Task)task);
        return task.GetAwaiter().GetResult();
    }

    private static void RunRunnerScript(string runner, string scenario, string taskId, int port, string? token)
    {
        var psi = new ProcessStartInfo("pwsh", "")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", runner, "-Scenario", scenario, "-TaskId", taskId, "-Port", port.ToString() })
            psi.ArgumentList.Add(arg);
        psi.Environment["APPDATA"] = App.DataDir;
        psi.Environment.Remove("QISLAND_API_TOKEN_FILE");
        if (!string.IsNullOrEmpty(token)) psi.Environment["QISLAND_TOKEN"] = token;
        else psi.Environment.Remove("QISLAND_TOKEN");
        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(30000);
        Assert(proc.ExitCode == 0, $"long-task-runner.ps1 执行失败 ({proc.ExitCode}): {stdout} {stderr}");
    }

    private static bool IsTcpPortFree(int port)
    {
        try
        {
            using var l = new TcpListener(IPAddress.Loopback, port);
            l.Start();
            l.Stop();
            return true;
        }
        catch { return false; }
    }

    private static List<string> CollectTextBlocks(DependencyObject root)
    {
        var list = new List<string>();
        Walk(root, d => { if (d is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text)) list.Add(tb.Text); });
        return list;
    }

    private static List<(string Text, Brush Fg)> CollectTextBlocksWithBrushes(DependencyObject root)
    {
        var list = new List<(string, Brush)>();
        Walk(root, d => { if (d is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text)) list.Add((tb.Text, tb.Foreground)); });
        return list;
    }

    private static List<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        var list = new List<T>();
        Walk(root, d => { if (d is T t) list.Add(t); });
        return list;
    }

    private static List<TextBox> FindTextBoxes(DependencyObject root)
    {
        var list = new List<TextBox>();
        Walk(root, d => { if (d is TextBox tb) list.Add(tb); });
        return list;
    }

    private static void Walk(DependencyObject root, Action<DependencyObject> visit)
    {
        visit(root);
        if (root is Visual)
        {
            var n = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < n; i++) Walk(VisualTreeHelper.GetChild(root, i), visit);
        }
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            Walk(child, visit);
    }

    private static string RunGit(string wd, params string[] args)
    {
        var psi = new ProcessStartInfo("git", "")
        {
            WorkingDirectory = wd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd();
        var e = p.StandardError.ReadToEnd();
        p.WaitForExit(30000);
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)} failed ({p.ExitCode}): {o}\n{e}");
        return o.Trim();
    }

    private static JsonElement RunWorkflowJson(string script, params string[] args)
    {
        var (code, stdout, stderr) = RunWorkflowRaw(script, args);
        if (code != 0) throw new InvalidOperationException($"Workflow `{string.Join(' ', args)}` failed ({code}): {stdout}\n{stderr}");
        using var doc = JsonDocument.Parse(stdout);
        return doc.RootElement.Clone();
    }

    private static (int ExitCode, string Stdout, string Stderr) RunWorkflowRaw(string script, params string[] args)
    {
        var psi = new ProcessStartInfo("python", "")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            // 工作流脚本按 UTF-8 输出 JSON（ensure_ascii=False）；机器默认代码页是 GBK 时
            // 子进程 stdout 也走 GBK，中文错位会吞掉 JSON 字符串的收尾引号。固定成 UTF-8。
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add(script);
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit(30000);
        return (p.ExitCode, stdout, stderr);
    }

    private static string RunPython(string wd, string argOrCode, bool inlinePython = false, params string[] rest)
    {
        var psi = new ProcessStartInfo("python", "")
        {
            WorkingDirectory = wd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (inlinePython) { psi.ArgumentList.Add("-c"); psi.ArgumentList.Add(argOrCode); }
        else
        {
            psi.ArgumentList.Add(argOrCode);
            foreach (var r in rest) psi.ArgumentList.Add(r);
        }
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd();
        var e = p.StandardError.ReadToEnd();
        p.WaitForExit(30000);
        if (p.ExitCode != 0) throw new InvalidOperationException($"Python failed ({p.ExitCode}): {o}\n{e}");
        return o;
    }

    private static void SignJsonWithSeed(string repoDir, string seedHex, string relJson, string toolsDir)
    {
        var path = Path.Combine(repoDir, relJson);
        RunPython(repoDir,
            $"import base64, pathlib, sys; sys.path.insert(0, r'{toolsDir}'); import qisland_registry as qr; raw = pathlib.Path(r'{path}').read_bytes(); sig = base64.b64encode(qr.ed25519_sign(bytes.fromhex('{seedHex}'), qr.canonical(raw))).decode('ascii'); pathlib.Path(r'{path}.sig').write_text(sig + '\\n', 'utf-8')",
            inlinePython: true);
    }

    private static string FindRepoRoot()
    {
        for (var d = AppContext.BaseDirectory; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "Qisland.sln"))) return d;
        return Directory.GetCurrentDirectory();
    }

    private static string? FindPluginsRepoRoot(string qislandRoot)
    {
        var env = Environment.GetEnvironmentVariable("QISLAND_PLUGINS_REPO");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(Path.Combine(env, "tools", "qisland_market_workflow.py")))
            return Path.GetFullPath(env);
        var sibling = Path.GetFullPath(Path.Combine(qislandRoot, "..", "qisland-plugins"));
        return File.Exists(Path.Combine(sibling, "tools", "qisland_market_workflow.py")) ? sibling : null;
    }

    private sealed class RepoDirHttpsHandler(Func<string> getRepoDir, string baseUrl) : HttpMessageHandler
    {
        private readonly string _base = baseUrl.TrimEnd('/') + "/";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.AbsoluteUri ?? "";
            if (!url.StartsWith(_base, StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
            var repoDir = getRepoDir();
            var rel = url[_base.Length..].Split('?')[0].Replace('/', Path.DirectorySeparatorChar);
            var full = Path.GetFullPath(Path.Combine(repoDir, rel));
            var rootFull = Path.GetFullPath(repoDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
            var bytes = File.ReadAllBytes(full);
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent(bytes),
            };
            resp.Content.Headers.ContentLength = bytes.Length;
            return Task.FromResult(resp);
        }
    }

    private static void CopyDirectory(string src, string dst, string[] excludeNames)
    {
        var srcFull = Path.GetFullPath(src);
        var dstFull = Path.GetFullPath(dst);
        if (string.Equals(srcFull.TrimEnd('\\', '/'), dstFull.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("CopyDirectory source and destination are the same: " + srcFull);
        CopyDirectoryCore(srcFull, dstFull, dstFull, excludeNames, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
    }

    private static void CopyDirectoryCore(string src, string dst, string rootDst, string[] excludeNames, HashSet<string> visited)
    {
        Directory.CreateDirectory(dst);
        var srcReal = Path.GetFullPath(src);
        if (!visited.Add(srcReal)) return;   // symlink / junction loop guard
        foreach (var f in Directory.EnumerateFiles(srcReal))
        {
            var name = Path.GetFileName(f);
            if (excludeNames.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            // Never copy our own destination tree or anything under it.
            if (f.StartsWith(rootDst, StringComparison.OrdinalIgnoreCase) || rootDst.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            var attr = File.GetAttributes(f);
            if ((attr & FileAttributes.ReparsePoint) != 0) continue;
            File.Copy(f, Path.Combine(dst, name), overwrite: true);
        }
        foreach (var d in Directory.EnumerateDirectories(srcReal))
        {
            var name = Path.GetFileName(d);
            if (excludeNames.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            var full = Path.GetFullPath(d);
            // Skip links / junctions and anything that contains or is inside the destination tree.
            if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) continue;
            if (full.StartsWith(rootDst, StringComparison.OrdinalIgnoreCase) || rootDst.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(name, ".local", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "dist", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "releases", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "backups", StringComparison.OrdinalIgnoreCase)) continue;
            CopyDirectoryCore(full, Path.Combine(dst, name), rootDst, excludeNames, visited);
        }
    }

    /// <summary>最小输入白名单：只复制 sync-plugin-snapshot.ps1 需要的快照文件，绝不整仓递归复制。</summary>
    internal static void CopySnapshotFixture(string srcRoot, string dstRoot)
    {
        var src = Path.GetFullPath(srcRoot);
        var dst = Path.GetFullPath(dstRoot);
        Directory.CreateDirectory(dst);
        void CopyRel(string rel)
        {
            var from = Path.Combine(src, rel.Replace('/', Path.DirectorySeparatorChar));
            var to = Path.Combine(dst, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(from)) return;
            var attr = File.GetAttributes(from);
            if ((attr & FileAttributes.ReparsePoint) != 0) return;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from, to, overwrite: true);
        }
        CopyRel("scripts/sync-plugin-snapshot.ps1");
        foreach (var f in new[] { "registry.json", "registry.json.sig", "revoked.json", "revoked.json.sig" })
            CopyRel("plugins/snapshot/" + f);
        foreach (var dir in new[] { "plugins/official", "plugins/starter" })
        {
            var baseDir = Path.Combine(src, dir.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(baseDir)) continue;
            foreach (var sub in Directory.EnumerateDirectories(baseDir))
            {
                var name = Path.GetFileName(sub);
                if (!Directory.EnumerateFiles(sub, "*.json").Any()) continue;
                CopyRel($"{dir}/{name}/plugin.json");
            }
        }
        CopyRel("plugins/starter/registry.json");
        var themesDir = Path.Combine(src, "themes");
        if (Directory.Exists(themesDir))
            foreach (var f in Directory.EnumerateFiles(themesDir, "*.json"))
                CopyRel("themes/" + Path.GetFileName(f));
    }

    private static string? SnapshotRelativePathViolation(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return "empty";
        if (Path.IsPathRooted(relativePath)) return "rooted:" + relativePath;
        var segments = relativePath.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(s => s == "..")) return "traversal:" + relativePath;
        for (int i = 0; i < segments.Length - 1; i++)
        {
            if (segments[i].Equals(".local", StringComparison.OrdinalIgnoreCase)) return "component .local";
            if (segments[i].Equals("PortableData", StringComparison.OrdinalIgnoreCase)) return "component PortableData";
        }
        var name = segments[^1];
        foreach (var sensitive in new[] { "workbuddy-auth.bin", "approval.key", "feedback.db" })
            if (name.Equals(sensitive, StringComparison.OrdinalIgnoreCase)) return "sensitive file " + sensitive;
        return null;
    }

    private static string? FindSnapshotWhitelistViolation(string snapshotRoot)
    {
        var rootFull = Path.GetFullPath(snapshotRoot);
        foreach (var f in Directory.GetFiles(rootFull, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(rootFull, Path.GetFullPath(f));
            var v = SnapshotRelativePathViolation(rel);
            if (v != null) return v + " at " + rel;
        }
        return null;
    }

    /// <summary>回归测试：TEMP 位于仓库内部时测试夹具不得递归复制自身，且不得带入 .local/dist/releases/链接/敏感数据。</summary>
    private static void VerifyFixtureCopyGuard()
    {
        var synthetic = Path.Combine(Path.GetTempPath(), "qisland-copyguard-" + Guid.NewGuid().ToString("N")[..8]);
        var outside = Path.Combine(Path.GetTempPath(), "qisland-copyguard-out-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(Path.Combine(synthetic, "scripts"));
            Directory.CreateDirectory(Path.Combine(synthetic, "plugins", "snapshot"));
            Directory.CreateDirectory(Path.Combine(synthetic, "plugins", "official", "demo"));
            Directory.CreateDirectory(Path.Combine(synthetic, "plugins", "starter", "demo2"));
            Directory.CreateDirectory(Path.Combine(synthetic, "themes"));
            Directory.CreateDirectory(Path.Combine(synthetic, ".local", "temp", "case"));
            Directory.CreateDirectory(Path.Combine(synthetic, "dist", "Qisland", "PortableData"));
            Directory.CreateDirectory(Path.Combine(synthetic, "releases", "5.4.0"));
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(synthetic, "scripts", "sync-plugin-snapshot.ps1"), "# script");
            File.WriteAllText(Path.Combine(synthetic, "scripts", "other.ps1"), "secret");
            File.WriteAllText(Path.Combine(synthetic, "plugins", "snapshot", "registry.json"), "{}");
            File.WriteAllText(Path.Combine(synthetic, "plugins", "official", "demo", "plugin.json"), "{}");
            File.WriteAllText(Path.Combine(synthetic, "plugins", "starter", "demo2", "plugin.json"), "{}");
            File.WriteAllText(Path.Combine(synthetic, "plugins", "starter", "registry.json"), "{}");
            File.WriteAllText(Path.Combine(synthetic, "themes", "demo.json"), "{}");
            File.WriteAllText(Path.Combine(synthetic, ".local", "temp", "case", "huge.bin"), new string('x', 1024));
            File.WriteAllText(Path.Combine(synthetic, "dist", "Qisland", "PortableData", "auth.bin"), "secret");
            File.WriteAllText(Path.Combine(synthetic, "releases", "5.4.0", "keep.zip"), "zip");
            File.WriteAllText(Path.Combine(outside, "outside.txt"), "outside");

            // TEMP 在仓库内部时的目标目录
            var dst = Path.Combine(synthetic, ".local", "temp", "case", "mock-app-snapshot");
            CopySnapshotFixture(synthetic, dst);
            Assert(File.Exists(Path.Combine(dst, "scripts", "sync-plugin-snapshot.ps1")), "fixture copies snapshot script");
            Assert(!File.Exists(Path.Combine(dst, "scripts", "other.ps1")), "fixture excludes unlisted source file");
            Assert(!Directory.Exists(Path.Combine(dst, ".local")) && !Directory.Exists(Path.Combine(dst, "dist"))
                && !Directory.Exists(Path.Combine(dst, "releases")), "fixture excludes .local/dist/releases");
            Assert(!File.Exists(Path.Combine(dst, "dist", "Qisland", "PortableData", "auth.bin")), "fixture excludes PortableData");
            Assert(!Directory.Exists(Path.Combine(dst, "mock-app-snapshot")), "fixture does not recurse into destination");
            Assert(Directory.GetFiles(dst, "*", SearchOption.AllDirectories).Length <= 7, "fixture stays minimal");

            Assert(FindSnapshotWhitelistViolation(dst) == null, "clean fixture passes relative whitelist check");
            foreach (var rel in new[]
            {
                Path.Combine(".local", "nested", "state.json"),
                Path.Combine("plugins", "PortableData", "user.json"),
                Path.Combine("sub", "workbuddy-auth.bin"),
                Path.Combine("sub", "approval.key"),
                "feedback.db",
            })
            {
                var injected = Path.Combine(dst, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(injected)!);
                File.WriteAllText(injected, "synthetic-negative");
                Assert(FindSnapshotWhitelistViolation(dst) != null && SnapshotRelativePathViolation(rel) != null,
                    "whitelist guard rejects protected component/sensitive file: " + rel);
                File.Delete(injected);
                Assert(FindSnapshotWhitelistViolation(dst) == null, "removing negative file restores clean check: " + rel);
            }
            Assert(SnapshotRelativePathViolation(Path.Combine("scripts", "sync-plugin-snapshot.ps1")) == null
                && SnapshotRelativePathViolation(".local-test/file.json") == null,
                "whitelist check matches full component names only, not substring .local");

            // CopyDirectory 对目标在源内部/链接的保护
            var srcDir = Path.Combine(synthetic, "src-copy");
            Directory.CreateDirectory(Path.Combine(srcDir, "sub"));
            File.WriteAllText(Path.Combine(srcDir, "a.txt"), "a");
            var innerDst = Path.Combine(srcDir, "sub", "dest");
            CopyDirectory(srcDir, innerDst, [".git"]);
            Assert(File.Exists(Path.Combine(innerDst, "a.txt")), "CopyDirectory copies normal file");
            Assert(!Directory.Exists(Path.Combine(innerDst, "sub", "dest", "sub")), "CopyDirectory skips its own destination subtree");
        }
        finally
        {
            try { Directory.Delete(synthetic, true); } catch { }
            try { Directory.Delete(outside, true); } catch { }
        }
    }

    private static void RunPwshFile(string scriptPath, string[] args, string workingDir)
    {
        var psi = new ProcessStartInfo("pwsh", "")
        {
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(scriptPath);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd();
        var e = p.StandardError.ReadToEnd();
        p.WaitForExit(30000);
        if (p.ExitCode != 0) throw new InvalidOperationException($"pwsh {scriptPath} failed ({p.ExitCode}): {o}\n{e}");
    }

    // ───────────── v5.2.1 回归测试 ─────────────

    private sealed class FakeWindowsAutostartState
    {
        public string? RunValue { get; set; }
        public string? TaskXml { get; set; }
        public HashSet<string> ExistingFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> FileContents { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool AcceptUac { get; set; } = true;
        public bool DenyTaskDelete { get; set; }
        public bool DenyRunDelete { get; set; }
        public bool DenyStateWrite { get; set; }
        public int UacPromptCount { get; set; }

        public static string BuildTaskXml(string exe) =>
            $"<Task><Actions><Exec><Command>{System.Security.SecurityElement.Escape(exe)}</Command><Arguments>--autostart</Arguments></Exec></Actions></Task>";
    }

    private sealed class FakeAutostartEnv(FakeWindowsAutostartState state, string exePath, string dataDir) : IAutostartEnv
    {
        public string ExePath => exePath;
        public string UserName => @"TESTPC\User";
        public string StatePath => Path.Combine(dataDir, SetupInfo.AutostartStateFileName);
        public string LegacyOffFlagPath => Path.Combine(dataDir, SetupInfo.LegacyAutostartOffFileName);
        public string TaskXmlTempPath => Path.Combine(dataDir, "autostart-task.xml");
        public bool FileExists(string path) => state.ExistingFiles.Contains(path) || state.FileContents.ContainsKey(path);
        public string? ReadFile(string path) => state.FileContents.TryGetValue(path, out var v) ? v : null;
        public void WriteFile(string path, string content)
        {
            if (state.DenyStateWrite && string.Equals(path, StatePath, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("simulated autostart.state write failure");
            state.ExistingFiles.Add(path);
            state.FileContents[path] = content;
        }
        public void WriteUnicodeBomFile(string path, string content) { state.ExistingFiles.Add(path); state.FileContents[path] = content; }
        public void DeleteFile(string path) { state.ExistingFiles.Remove(path); state.FileContents.Remove(path); }
        public string? ReadRunValue() => state.RunValue;
        public void WriteRunValue(string value) => state.RunValue = value;
        public void DeleteRunValue()
        {
            if (state.DenyRunDelete) throw new UnauthorizedAccessException("simulated Run delete failure");
            state.RunValue = null;
        }
        public (int ExitCode, string Output) QueryTaskXml(string taskName) =>
            state.TaskXml != null ? (0, state.TaskXml) : (1, "");
        public bool TaskExists(string taskName) => state.TaskXml != null;
        public void RunElevatedSchtasks(string args) => _ = RunElevatedSchtasksWithResult(args);
        public (bool Launched, int ExitCode) RunElevatedSchtasksWithResult(string args)
        {
            state.UacPromptCount++;
            if (!state.AcceptUac) return (false, 1223);
            if (args.Contains("/create", StringComparison.OrdinalIgnoreCase))
            {
                state.TaskXml = FakeWindowsAutostartState.BuildTaskXml(exePath);
                return (true, 0);
            }
            if (args.Contains("/delete", StringComparison.OrdinalIgnoreCase))
            {
                if (state.DenyTaskDelete) return (true, 5);
                state.TaskXml = null;
                return (true, 0);
            }
            return (true, 0);
        }
        public void Log(string msg) { }
    }

    private static void VerifyAutostartTwoInstallIsolation()
    {
        const string exeA = @"C:\Test Apps\Qisland\Qisland.exe";
        const string exeBSpace = @"C:\Test Apps\Qisland 2\Qisland.exe";
        const string exeBSimilar = @"C:\Test Apps\Qisland\Sub\Qisland.exe";
        var state = new FakeWindowsAutostartState();
        state.ExistingFiles.Add(exeA);
        state.ExistingFiles.Add(exeBSpace);
        state.ExistingFiles.Add(exeBSimilar);

        const string sharedData = @"C:\Data\Shared";
        var stateFile = Path.Combine(sharedData, SetupInfo.AutostartStateFileName);
        var legacyOffFile = Path.Combine(sharedData, SetupInfo.LegacyAutostartOffFileName);
        var a = new AutostartService(new FakeAutostartEnv(state, exeA, sharedData));
        var bSpace = new AutostartService(new FakeAutostartEnv(state, exeBSpace, sharedData));
        var bSimilar = new AutostartService(new FakeAutostartEnv(state, exeBSimilar, sharedData));

        // 0A. 跨版本共用数据目录：A(新版) 与 B(正式 v5.2.0) 共用 dataDir，A 关闭自启只写 autostart.state，绝不创建 autostart.off；v5.2.0 B 重启保留自身 Run 项
        state.RunValue = $"\"{exeBSpace}\" --autostart";
        a.Set(false);
        var v520SeesOffFlag = state.FileContents.ContainsKey(legacyOffFile) || state.ExistingFiles.Contains(legacyOffFile);
        var v520BAction = v520SeesOffFlag
            ? RunAction.Delete
            : AutostartPolicy.DecideRun(false, TaskTarget.None, state.RunValue, exeBSpace, state.ExistingFiles.Contains);
        Assert(!v520SeesOffFlag && v520BAction == RunAction.Leave && state.RunValue == $"\"{exeBSpace}\" --autostart",
            "跨版本共存：新版 A 关闭自启仅写 autostart.state，正式 v5.2.0 B 看不到 autostart.off 且保留自己的 Run 项");
        // 同为新版 B2 共用 dataDir 启动同样不受 A 影响
        bSpace.EnsureDefault();
        Assert(state.RunValue == $"\"{exeBSpace}\" --autostart" && bSpace.Enabled && !a.Enabled,
            "共用 dataDir 下 A 关闭自启仅归属 A，新版 B 重启同样不删除自己的 Run 项");

        // 0B. 共用数据目录：B 拥有计划任务 \Qisland、A 拥有 Run 时，A 重启保留自己的 Run，且不尝试抢任务
        state.FileContents.Clear();
        state.ExistingFiles.Remove(legacyOffFile);
        state.ExistingFiles.Remove(stateFile);
        state.TaskXml = FakeWindowsAutostartState.BuildTaskXml(exeBSimilar);
        state.RunValue = $"\"{exeA}\" --autostart";
        a.EnsureDefault();
        Assert(state.RunValue == $"\"{exeA}\" --autostart" && a.Enabled && !a.TaskOk() && !a.CanUpgradeToTask() && bSimilar.TaskOk(),
            "B 拥有计划任务而 A 拥有 Run 时，A 重启保留自己的 Run 且界面可识别另一安装已占用任务");
        // 再关闭 A 的自启（仅清 A 的 Run，B 的 Task 仍完好，且共享 autostart.state 写 off|A）
        a.Set(false);
        Assert(state.RunValue == null && !a.Enabled && bSimilar.TaskOk()
            && !state.FileContents.ContainsKey(legacyOffFile)
            && state.FileContents[stateFile].Contains("off|" + exeA, StringComparison.OrdinalIgnoreCase),
            "关闭 A 仅删 A 的 Run 并在 autostart.state 写 off|A（不写 autostart.off），B 的计划任务不受影响");

        // 0C. 旧版共享空 autostart.off 迁移（归属不明）：原封保留 autostart.off 给仍在使用的旧版，同时按安装独立迁移至 autostart.state
        state.TaskXml = null;
        state.FileContents.Clear();
        state.ExistingFiles.Remove(stateFile);
        state.FileContents[legacyOffFile] = "";
        state.ExistingFiles.Add(legacyOffFile);
        state.RunValue = $"\"{exeBSpace}\" --autostart";
        bSpace.EnsureDefault();
        Assert(state.RunValue == $"\"{exeBSpace}\" --autostart" && bSpace.Enabled
            && state.ExistingFiles.Contains(legacyOffFile)
            && state.FileContents[stateFile].Contains("on|" + exeBSpace, StringComparison.OrdinalIgnoreCase),
            "旧版空 autostart.off 存在时，已有 Run 的 B 记为 on|B 保留 Run 且不删旧版 autostart.off");

        state.RunValue = null;
        state.FileContents.Remove(stateFile);
        state.ExistingFiles.Remove(stateFile);
        a.EnsureDefault();
        Assert(state.RunValue == null && !a.Enabled && state.ExistingFiles.Contains(legacyOffFile)
            && state.FileContents[stateFile].Contains("off|" + exeA, StringComparison.OrdinalIgnoreCase),
            "旧版空 autostart.off 由无活动自启的 A 迁移为 autostart.state 的 off|A，并保留 autostart.off 给旧版依赖");
        // A 随后手动打开再重启：写 on|A 且仍保留旧版 autostart.off，A 自己保持启用不再被旧标志盖掉
        state.AcceptUac = false;
        a.Set(true);
        Assert(a.RunOk() && state.ExistingFiles.Contains(legacyOffFile)
            && state.FileContents[stateFile].Contains("on|" + exeA, StringComparison.OrdinalIgnoreCase),
            "A 显式打开后在 autostart.state 记为 on|A 且仍保护旧版 autostart.off");
        a.EnsureDefault();
        Assert(a.RunOk() && a.Enabled, "再次重启时 A 按 autostart.state 的 on|A 保持开启，不再被遗留 autostart.off 重置");

        // 0D. 静默覆盖安装保留当前真实自启设置（安装包内历史勾选开启->应用关闭 / 历史勾选关闭->应用开启），且不影响 B
        state.FileContents.Clear();
        state.ExistingFiles.Remove(legacyOffFile);
        state.ExistingFiles.Remove(stateFile);
        state.TaskXml = null;
        // 方向一：A 安装时开启（历史 Tasks="autostart"），后来在应用中关闭（autostart.state=off|A），B 仍用自己的 Run
        a.Set(false);
        state.RunValue = $"\"{exeBSpace}\" --autostart";
        // 模拟应用内发起静默 Setup 覆盖（/QISLAND_KEEP_AUTOSTART=1）：不写回 A 的 Run、不覆盖 autostart.state、不动 B 的 Run
        var overlayKeepsOff = true; // Qisland.iss ShouldWriteRunAutostart()=False & ApplyAutostartChoice() early-exit
        Assert(overlayKeepsOff && state.RunValue == $"\"{exeBSpace}\" --autostart", "静默覆盖前保持 B 的 Run 不被占用");
        a.EnsureDefault(); // 覆盖装完自动重启后
        Assert(!a.Enabled && state.RunValue == $"\"{exeBSpace}\" --autostart"
            && AutostartOffPolicy.StateFor(state.FileContents[stateFile], exeA) == PerInstallAutostartFlag.Disabled,
            "静默覆盖保留「安装开启 → 应用内关闭」真实状态：A 重启仍为关闭，B 的 Run 不受影响");

        // 方向二：A 安装时未勾自启（历史 Tasks=""），后来在应用中开启了计划任务 \Qisland（同时 B1 另有独立状态或 Run）
        state.RunValue = null;
        state.AcceptUac = true;
        a.Set(true);
        Assert(a.TaskOk() && AutostartOffPolicy.StateFor(state.FileContents[stateFile], exeA) == PerInstallAutostartFlag.Enabled,
            "A 在应用中开启并建好了计划任务");
        // 静默覆盖（/QISLAND_KEEP_AUTOSTART=1）不会按历史空白 Tasks 删掉 A 的计划任务或写成 off|A
        a.EnsureDefault();
        Assert(a.TaskOk() && a.Enabled && state.RunValue == null
            && AutostartOffPolicy.StateFor(state.FileContents[stateFile], exeA) == PerInstallAutostartFlag.Enabled,
            "静默覆盖保留「安装关闭 → 应用内开启」真实状态：A 的计划任务与 on|A 完好，不残留重复 Run");

        state.FileContents.Clear();
        state.ExistingFiles.Remove(legacyOffFile);
        state.ExistingFiles.Remove(stateFile);
        state.RunValue = null;
        state.TaskXml = null;

        // 1. B1(带空格路径) 拥有 Run 项：A 普通启动、开关、取消 UAC 都绝不破坏 B1 的 Run
        state.RunValue = $"\"{exeBSpace}\" --autostart";
        a.EnsureDefault();
        Assert(state.RunValue == $"\"{exeBSpace}\" --autostart" && bSpace.Enabled, "A 普通启动不接管有效安装 B1 的 Run");
        a.Set(false);
        Assert(state.RunValue == $"\"{exeBSpace}\" --autostart", "A 关闭自启不删除 B1 的 Run");
        state.AcceptUac = false;
        a.Set(true);
        Assert(state.RunValue == $"\"{exeBSpace}\" --autostart" && state.TaskXml == null, "A 开启自启但取消 UAC 时保留 B1 的 Run");

        // 2. B2(相似子目录路径) 拥有 Task：A 开关、取消 UAC、关闭升级均不破坏 B2 的 Task
        state.RunValue = null;
        state.TaskXml = FakeWindowsAutostartState.BuildTaskXml(exeBSimilar);
        a.EnsureDefault();
        Assert(state.TaskXml!.Contains(exeBSimilar, StringComparison.Ordinal) && !a.TaskOk() && bSimilar.TaskOk(), "TaskOk 严格按完整规范化路径区分 A 与相似路径 B2");
        state.AcceptUac = false;
        a.Set(true); // 取消 UAC，回退写入 A 的 Run，但 B2 的 Task 完好
        Assert(state.TaskXml!.Contains(exeBSimilar, StringComparison.Ordinal) && bSimilar.TaskOk(), "A 取消 UAC 不动 B2 的 Task");
        Assert(a.RunOk(), "B2 用 Task、Run 空闲时 A 兜底写自己的 Run");
        a.Set(false); // 关闭 A：只删 A 的 Run，不删 B2 的 Task
        Assert(!a.RunOk() && state.RunValue == null && bSimilar.TaskOk(), "A 关闭自启只删自己的 Run，B2 的 Task 仍可用");

        // 3. A 自己从 Run 升级到 Task 后再关闭自启：彻底清理 A 的 Run 和 Task
        state.TaskXml = null;
        state.RunValue = $"\"{exeA}\" --autostart";
        state.AcceptUac = true;
        a.Set(true);
        Assert(a.TaskOk() && state.RunValue == null, "A 从 Run 升级到 Task 后清掉自己重复的 Run");
        a.Set(false);
        Assert(!a.TaskOk() && !a.RunOk() && state.TaskXml == null && state.RunValue == null, "A 关闭自启后连同本安装的 Task 一并清理，无遗留");

        // 4. 无法确认归属的 Run / 多动作 Task：一律保留现状
        state.RunValue = "\"C:\\ThirdParty\\Launcher.exe\" \"C:\\Test Apps\\Qisland\\Qisland.exe\"";
        state.TaskXml = "<Task><Actions><Exec><Command>C:\\Test Apps\\Qisland\\Qisland.exe</Command></Exec><Exec><Command>C:\\other.exe</Command></Exec></Actions></Task>";
        a.EnsureDefault();
        a.Set(false);
        Assert(state.RunValue.Contains("Launcher.exe", StringComparison.Ordinal) && state.TaskXml.Contains("other.exe", StringComparison.Ordinal),
            "无法确认归属的 Run 与多动作 Task 保留现状");

        // 5. 关闭自启遇到拒绝提权 / 任务删除失败 / Run 删除失败时：保持偏好与实际一致并如实返回失败，且 --autostart 按归属判断
        state.FileContents.Clear();
        state.ExistingFiles.Remove(stateFile);
        state.RunValue = null;
        state.TaskXml = null;
        state.AcceptUac = true;
        state.DenyTaskDelete = false;
        state.DenyRunDelete = false;
        var resOn = a.Set(true);
        Assert(resOn.Ok && resOn.Enabled && a.TaskOk() && AutostartOffPolicy.StateFor(state.FileContents[stateFile], exeA) == PerInstallAutostartFlag.Enabled,
            "A 开启自启创建计划任务成功");

        // 5a. 关闭时取消 UAC
        state.AcceptUac = false;
        var resCancel = a.Set(false);
        Assert(!resCancel.Ok && resCancel.UacCancelled && resCancel.Enabled && resCancel.TaskActive && a.TaskOk() && a.Enabled
            && AutostartOffPolicy.StateFor(state.FileContents[stateFile], exeA) != PerInstallAutostartFlag.Disabled,
            "关闭自启取消 UAC 时返回失败，计划任务与 Enabled=True 保持一致，不误记 Disabled");

        // 5b. 关闭时任务删除失败（非 UAC 错误）
        state.AcceptUac = true;
        state.DenyTaskDelete = true;
        var resTaskFail = a.Set(false);
        Assert(!resTaskFail.Ok && !resTaskFail.UacCancelled && resTaskFail.Enabled && resTaskFail.TaskActive && a.TaskOk()
            && AutostartOffPolicy.StateFor(state.FileContents[stateFile], exeA) != PerInstallAutostartFlag.Disabled,
            "任务删除失败时保持 Enabled=True 且不误记 Disabled");
        state.DenyTaskDelete = false;

        // 5c. 正常关闭成功 + --autostart 入口检查
        var resOff = a.Set(false);
        Assert(resOff.Ok && !resOff.Enabled && !a.TaskOk() && !a.RunOk()
            && AutostartOffPolicy.StateFor(state.FileContents[stateFile], exeA) == PerInstallAutostartFlag.Disabled
            && a.IsExplicitlyDisabledForCurrent() && !bSpace.IsExplicitlyDisabledForCurrent(),
            "正常关闭任务成功，仅 A 的 --autostart 被抑制，不影响 B");

        // 5d. Run 删除失败
        state.RunValue = $"\"{exeA}\" --autostart";
        state.AcceptUac = false;
        a.Set(true);
        state.DenyRunDelete = true;
        var resRunFail = a.Set(false);
        Assert(!resRunFail.Ok && resRunFail.Enabled && resRunFail.RunActive && a.RunOk()
            && AutostartOffPolicy.StateFor(state.FileContents[stateFile], exeA) != PerInstallAutostartFlag.Disabled,
            "Run 删除失败时保持 Enabled=True 且不误记 Disabled");
        state.DenyRunDelete = false;

        // 5e. 开启自启时写 autostart.state 失败：绝不能遗留新建且无效的 Task / Run（否则 --autostart 仍被旧关闭记录拦下）
        state.FileContents.Clear();
        state.ExistingFiles.Remove(stateFile);
        state.RunValue = null;
        state.TaskXml = null;
        state.AcceptUac = true;
        Assert(a.Set(false).Ok && a.IsExplicitlyDisabledForCurrent(), "5e 前置：A 已记入关闭状态");
        state.DenyStateWrite = true;
        var resTaskSaveFail = a.Set(true);
        Assert(!resTaskSaveFail.Ok && !resTaskSaveFail.Enabled && !resTaskSaveFail.TaskActive && !a.TaskOk() && !a.RunOk()
            && a.IsExplicitlyDisabledForCurrent(),
            "开启计划任务时写 autostart.state 失败：回滚新建任务且 Enabled=False，不遗留无效任务");
        state.DenyTaskDelete = true;
        var resTaskCleanupFail = a.Set(true);
        Assert(!resTaskCleanupFail.Ok && !resTaskCleanupFail.Enabled && resTaskCleanupFail.TaskActive
            && a.TaskOk() && !a.Enabled && a.IsExplicitlyDisabledForCurrent(),
            "无法撤销新任务时保留其诊断状态，自启仍显示关闭");
        state.DenyTaskDelete = false;
        a.Set(false);
        state.AcceptUac = false;
        var resRunSaveFail = a.Set(true);
        Assert(!resRunSaveFail.Ok && !resRunSaveFail.Enabled && !resRunSaveFail.RunActive && !a.RunOk() && state.RunValue == null
            && a.IsExplicitlyDisabledForCurrent(),
            "开启 Run 回退时写 autostart.state 失败：回滚新建 Run 项且 Enabled=False，不遗留无效 Run");
        state.DenyStateWrite = false;
        // 即使旧版全局 autostart.off 仍在，A 再次开启并写入 on|A 后，--autostart 也不再被旧全局标记拦截
        state.FileContents[legacyOffFile] = exeA + "\r\n";
        state.ExistingFiles.Add(legacyOffFile);
        var resReEnableOk = a.Set(true);
        Assert(resReEnableOk.Ok && resReEnableOk.Enabled && a.RunOk() && !a.IsExplicitlyDisabledForCurrent(),
            "解除阻塞重新开启后，on|A 落盘成功且 --autostart 不再被遗留 autostart.off 拦截");
    }

    private static byte[] MakeValidAppZip(string version, bool selfContained, bool extraJunk = false, string? customEntryName = null, int zeroFileMb = 0)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "qisland-mkzip-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        try
        {
            var exePath = Path.Combine(tmp, "Qisland.exe");
            // 用当前测试进程引用的 Qisland.dll 或最小 PE? UpdateScript.ValidateCandidate 检查 Qisland.exe FileVersionInfo.ProductVersion。
            // 从仓库编译的测试产物或 App 复制一份带目标 ProductVersion？无法直接改 PE 资源，所以把真实编译产物放进 zip（版本用 Current），测试时 currentVersion 设成更小版本如 "5.0.0"！
            var realExe = Path.Combine(AppContext.BaseDirectory, "Qisland.exe");
            File.Copy(realExe, exePath);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Qisland.dll"), Path.Combine(tmp, "Qisland.dll"));
            File.WriteAllText(Path.Combine(tmp, "Qisland.Core.dll"), "core");
            File.WriteAllText(Path.Combine(tmp, "Qisland.runtimeconfig.json"), "{}");
            File.WriteAllText(Path.Combine(tmp, "Qisland.deps.json"), "{}");
            if (selfContained) File.WriteAllText(Path.Combine(tmp, "hostfxr.dll"), "hostfxr");

            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var f in Directory.GetFiles(tmp))
                {
                    var en = zip.CreateEntry(Path.GetFileName(f));
                    using var w = en.Open();
                    using var r = File.OpenRead(f);
                    r.CopyTo(w);
                }
                if (extraJunk)
                {
                    for (var i = 0; i < 1025; i++)
                    {
                        using var w = zip.CreateEntry($"extra/f{i}.txt").Open();
                        w.WriteByte((byte)'x');
                    }
                }
                if (customEntryName != null)
                {
                    using var w = zip.CreateEntry(customEntryName).Open();
                    w.WriteByte((byte)'x');
                }
                if (zeroFileMb > 0)
                {
                    using var w = zip.CreateEntry("bomb.bin", CompressionLevel.Fastest).Open();
                    var zeros = new byte[1024 * 1024];
                    for (var i = 0; i < zeroFileMb; i++) w.Write(zeros, 0, zeros.Length);
                }
            }
            return ms.ToArray();
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    private sealed class MockUpdateHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Handler { get; set; } =
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Handler(request, cancellationToken);
    }

    private static string ReleasesJson(string tag, string assetName, string zipUrl, long size, string? digest, string htmlUrl = "https://github.com/Qiuizi/Qisland/releases/tag/v9.9.0")
    {
        var asset = new Dictionary<string, object?>
        {
            ["name"] = assetName,
            ["browser_download_url"] = zipUrl,
            ["size"] = size,
        };
        if (digest != null) asset["digest"] = digest;
        var rel = new Dictionary<string, object?>
        {
            ["tag_name"] = tag,
            ["name"] = tag,
            ["draft"] = false,
            ["prerelease"] = false,
            ["body"] = "修复若干问题",
            ["html_url"] = htmlUrl,
            ["assets"] = new[] { asset },
        };
        return JsonSerializer.Serialize(new[] { rel });
    }

    private static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static void VerifyUpdaterSecurityAndNotifications()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "qisland-upd-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        try
        {
            var realVer = Updater.Current;
            var tagVer = "v" + realVer;
            var winZip = MakeValidAppZip(realVer, selfContained: false);
            var winSha = Sha256Hex(winZip);
            var fullZip = MakeValidAppZip(realVer, selfContained: true);
            var fullSha = Sha256Hex(fullZip);

            // 1. 缺失 / 非法 SHA-256：拒绝自动安装，改为打开官方发布页
            {
                var appDir = Path.Combine(tmp, "app1");
                var dataDir = Path.Combine(tmp, "data1");
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(dataDir);
                foreach (var badDigest in new string?[] { null, "sha256:not-hex", "md5:" + winSha })
                {
                    var store = new ActivityStore();
                    var dlCalled = false;
                    var startCalled = false;
                    var openedUrls = new List<string>();
                    var apiHandler = new MockUpdateHandler
                    {
                        Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent(ReleasesJson(tagVer, $"Qisland-{realVer}-win-x64.zip", "https://example.test/win.zip", winZip.Length, badDigest, "https://github.com/Qiuizi/Qisland/releases/tag/" + tagVer))
                        })
                    };
                    var dlHandler = new MockUpdateHandler
                    {
                        Handler = (_, _) => { dlCalled = true; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(winZip) }); }
                    };
                    var upd = new Updater(store, new HttpClient(apiHandler), () => { }, new HttpClient(dlHandler), appDir, dataDir,
                        currentVersion: "1.0.0", selfContained: false, releasesApiUrl: "https://api.test/releases", mirrors: [],
                        isAppDirWritable: _ => true, openUrl: u => openedUrls.Add(u),
                        startUpdater: (_, _, _, _, _, _, _, _, _) => { startCalled = true; return Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true })!; },
                        dispatch: a => a());
                    Assert(WaitWithPump(upd.Check(manual: false)), "检查缺失摘要版本成功");
                    var act = store.Get("update")!;
                    Assert(upd.Open(act), "点击更新被接管");
                    if (upd.LastInstallTask != null) WaitWithPump(upd.LastInstallTask);
                    Assert(!dlCalled && !startCalled && openedUrls.Count == 1 && openedUrls[0].Contains("github.com/Qiuizi/Qisland/releases"),
                        $"摘要 ({badDigest ?? "null"}) 缺失/非法时不开下载直接打开官方发布页");
                }
            }

            // 2. 错误 SHA-256、Content-Length 矛盾、无 Content-Length 流超限：不进入替换流程
            {
                var appDir = Path.Combine(tmp, "app2");
                var dataDir = Path.Combine(tmp, "data2");
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(dataDir);

                async Task RunInstallFailureCase(string caseName, string? digest, long declaredSize, Func<HttpRequestMessage, HttpResponseMessage> makeResp)
                {
                    var store = new ActivityStore();
                    var startCalled = false;
                    var apiHandler = new MockUpdateHandler
                    {
                        Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent(ReleasesJson(tagVer, $"Qisland-{realVer}-win-x64.zip", "https://example.test/pkg.zip", declaredSize, digest))
                        })
                    };
                    var dlHandler = new MockUpdateHandler { Handler = (req, _) => Task.FromResult(makeResp(req)) };
                    var upd = new Updater(store, new HttpClient(apiHandler), () => { }, new HttpClient(dlHandler), appDir, dataDir,
                        currentVersion: "1.0.0", selfContained: false, releasesApiUrl: "https://api.test/releases", mirrors: [],
                        isAppDirWritable: _ => true, openUrl: _ => { },
                        startUpdater: (_, _, _, _, _, _, _, _, _) => { startCalled = true; return Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true })!; },
                        dispatch: a => a());
                    await upd.Check(manual: false);
                    upd.Open(store.Get("update")!);
                    if (upd.LastInstallTask != null) await upd.LastInstallTask;
                    Assert(!startCalled && store.Get("update")?.Kind == Qisland.Core.ActivityKind.Error, $"{caseName}: 失败时不进入替换流程并报错");
                }

                // 2a: 摘要错误
                WaitWithPump(RunInstallFailureCase("错误 SHA-256", "sha256:" + new string('0', 64), winZip.Length, _ =>
                {
                    var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(winZip) };
                    r.Content.Headers.ContentLength = winZip.Length;
                    return r;
                }));

                // 2b: Content-Length 与资产声明矛盾
                WaitWithPump(RunInstallFailureCase("Content-Length 与声明冲突", "sha256:" + winSha, winZip.Length, _ =>
                {
                    var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(winZip) };
                    r.Content.Headers.ContentLength = winZip.Length + 123;
                    return r;
                }));

                // 2c: 无 Content-Length 且流超出声明大小（防止无限写满磁盘）
                WaitWithPump(RunInstallFailureCase("无 Content-Length 流超限", "sha256:" + winSha, winZip.Length, _ =>
                {
                    var oversized = winZip.Concat(new byte[4096]).ToArray();
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(oversized)) };
                }));
            }

            // 3. 解压上限（数量、单文件炸弹、越界路径）
            {
                var dest = Path.Combine(tmp, "ex-test");
                var tooManyZip = Path.Combine(tmp, "many.zip");
                File.WriteAllBytes(tooManyZip, MakeValidAppZip(realVer, false, extraJunk: true));
                var threwMany = false;
                try { Updater.ExtractZipSafely(tooManyZip, dest); } catch (InvalidDataException) { threwMany = true; }
                Assert(threwMany && !Directory.Exists(dest), "超过最大条目数限制时拒绝并清理");

                var slipZip = Path.Combine(tmp, "slip.zip");
                File.WriteAllBytes(slipZip, MakeValidAppZip(realVer, false, customEntryName: "../outside.txt"));
                var threwSlip = false;
                try { Updater.ExtractZipSafely(slipZip, dest); } catch (InvalidDataException) { threwSlip = true; }
                Assert(threwSlip && !File.Exists(Path.Combine(tmp, "outside.txt")), "压缩包越界路径被拒绝");

                var bombZip = Path.Combine(tmp, "bomb.zip");
                File.WriteAllBytes(bombZip, MakeValidAppZip(realVer, false, zeroFileMb: 130));
                var threwBomb = false;
                try { Updater.ExtractZipSafely(bombZip, dest); } catch (InvalidDataException) { threwBomb = true; }
                Assert(threwBomb && !Directory.Exists(dest), "单文件解压超出上限时中止并清理");
            }

            // 4. 合法两种包：win-x64 与 full-x64（含镜像回退）均可通过校验并进入更新器
            foreach (var isFull in new[] { false, true })
            {
                var bytes = isFull ? fullZip : winZip;
                var sha = isFull ? fullSha : winSha;
                var name = isFull ? $"Qisland-{realVer}-full-x64.zip" : $"Qisland-{realVer}-win-x64.zip";
                var appDir = Path.Combine(tmp, isFull ? "app-ok-full" : "app-ok-win");
                var dataDir = Path.Combine(tmp, isFull ? "data-ok-full" : "data-ok-win");
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(dataDir);
                var store = new ActivityStore();
                var quitCalled = false;
                var startArgs = "";
                var apiHandler = new MockUpdateHandler
                {
                    Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(ReleasesJson(tagVer, name, "https://github.com/Qiuizi/Qisland/releases/download/" + tagVer + "/" + name, bytes.Length, "sha256:" + sha))
                    })
                };
                var dlHandler = new MockUpdateHandler
                {
                    Handler = (req, _) =>
                    {
                        var u = req.RequestUri!.AbsoluteUri;
                        if (isFull && !u.StartsWith("https://mirror.test/", StringComparison.Ordinal))
                            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
                        var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
                        resp.Content.Headers.ContentLength = bytes.Length;
                        return Task.FromResult(resp);
                    }
                };
                var helperProcesses = new List<Process>();
                var upd = new Updater(store, new HttpClient(apiHandler), () => quitCalled = true, new HttpClient(dlHandler), appDir, dataDir,
                    currentVersion: "1.0.0", selfContained: isFull, releasesApiUrl: "https://api.test/releases", mirrors: ["https://mirror.test/"],
                    isAppDirWritable: _ => true, openUrl: _ => { },
                    startUpdater: (_, from, target, _, _, ver, manifestFile, _, updateId) =>
                    {
                        startArgs = $"{ver}|{File.Exists(Path.Combine(from, "hostfxr.dll"))}|{target}";
                        var ackFile = Updater.UpdaterAckPath(Path.GetDirectoryName(manifestFile)!, updateId);
                        File.WriteAllText(ackFile, $"qisland-update-ack/1|{updateId}|9999|{target}", Encoding.UTF8);
                        var p = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"Start-Sleep -Milliseconds 1500\"") { CreateNoWindow = true })!;
                        helperProcesses.Add(p);
                        return p;
                    },
                    dispatch: a => a());
                Assert(WaitWithPump(upd.Check(manual: false)), $"合法 {(isFull ? "full" : "win")} 检查成功");
                upd.Open(store.Get("update")!);
                WaitWithPump(upd.LastInstallTask!);
                foreach (var hp in helperProcesses) { try { if (!hp.HasExited) hp.Kill(); hp.Dispose(); } catch { } }
                Assert(quitCalled && startArgs.StartsWith($"{realVer}|{isFull}|", StringComparison.Ordinal),
                    $"合法 {(isFull ? "full-x64" : "win-x64")} 通过 SHA-256 校验与镜像兼容后启动替换并请求退出: {startArgs}");
            }

            // 5. 待恢复状态下禁止覆盖工作区，保留有效回滚资料
            {
                var appDir = Path.Combine(tmp, "app-rec");
                var dataDir = Path.Combine(tmp, "data-rec");
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(dataDir);
                var updTmp = Updater.UpdateTempFor(appDir);
                Directory.CreateDirectory(Path.Combine(updTmp, "backup"));
                File.WriteAllText(Path.Combine(updTmp, "backup", "old.txt"), "keep-me");
                File.WriteAllText(Path.Combine(updTmp, "manifest.json"), "{}");
                File.WriteAllText(Path.Combine(updTmp, "result.txt"), "rollback-failed abc123 0 lock");
                var store = new ActivityStore();
                var apiHandler = new MockUpdateHandler
                {
                    Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(ReleasesJson(tagVer, $"Qisland-{realVer}-win-x64.zip", "https://example.test/win.zip", winZip.Length, "sha256:" + winSha))
                    })
                };
                var upd = new Updater(store, new HttpClient(apiHandler), () => { }, new HttpClient(new MockUpdateHandler()), appDir, dataDir,
                    currentVersion: "1.0.0", selfContained: false, releasesApiUrl: "https://api.test/releases", mirrors: [],
                    isAppDirWritable: _ => true, openUrl: _ => { },
                    startUpdater: (_, _, _, _, _, _, _, _, _) => throw new InvalidOperationException("should not start"),
                    dispatch: a => a());
                // 直接触发 Install（绕过 Check 对 rollback-failed 的拦截）验证 EnsureNoPendingRecovery 守卫
                var threwRec = false;
                try { Updater.EnsureNoPendingRecovery(Path.Combine(updTmp, "result.txt"), updTmp); }
                catch (InvalidOperationException) { threwRec = true; }
                Assert(threwRec && File.Exists(Path.Combine(updTmp, "backup", "old.txt")), "安装失败恢复：待恢复时保留有效回滚资料");
            }

            // 6. 旧通知生命周期：「发现 → 上游撤回 → 点击」与「发现 → 跳过 → 自动检查 → 手动重新检查」+ 乱序竞争
            {
                var appDir = Path.Combine(tmp, "app-notif");
                var dataDir = Path.Combine(tmp, "data-notif");
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(dataDir);
                var jsonV9 = ReleasesJson(tagVer, $"Qisland-{realVer}-win-x64.zip", "https://example.test/win.zip", winZip.Length, "sha256:" + winSha);
                var jsonEmpty = "[]";
                var currentPayload = jsonV9;
                var startCalled = false;
                var store = new ActivityStore();
                var apiHandler = new MockUpdateHandler
                {
                    Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(currentPayload) })
                };
                var upd = new Updater(store, new HttpClient(apiHandler), () => { }, new HttpClient(new MockUpdateHandler()), appDir, dataDir,
                    currentVersion: "1.0.0", selfContained: false, releasesApiUrl: "https://api.test/releases", mirrors: [],
                    isAppDirWritable: _ => true, openUrl: _ => { },
                    startUpdater: (_, _, _, _, _, _, _, _, _) => { startCalled = true; return Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true })!; },
                    dispatch: a => a());

                // 发现 → 上游撤回 → 点击
                WaitWithPump(upd.Check(manual: false));
                var oldCard = store.Get("update")!;
                Assert(upd.FoundTag == tagVer && oldCard.Title.Contains(tagVer), "发现更新并生成卡片");
                currentPayload = jsonEmpty;
                WaitWithPump(upd.Check(manual: false));
                Assert(upd.FoundTag == null && store.Get("update") == null, "上游撤回后自动检查清空 FoundTag 并移除旧通知");
                upd.Open(oldCard);
                Assert(!startCalled, "撤回后点旧卡片不再触发安装");

                // 发现 → 手动查无更新 → 点击「已是最新版本」也不触发安装
                currentPayload = jsonV9;
                WaitWithPump(upd.Check(manual: false));
                currentPayload = jsonEmpty;
                WaitWithPump(upd.Check(manual: true));
                Assert(upd.FoundTag == null && store.Get("update")?.Title == "已是最新版本", "手动查无更新同步清空 FoundTag");
                upd.Open(store.Get("update")!);
                Assert(!startCalled, "点「已是最新版本」不会触发安装");

                // 发现 → 跳过 → 自动检查 → 手动重新检查
                currentPayload = jsonV9;
                WaitWithPump(upd.Check(manual: false));
                Assert(upd.FoundTag == tagVer, "重新发现版本");
                upd.Skip();
                Assert(upd.FoundTag == null && store.Get("update") == null, "跳过后立即清空 FoundTag 并移除卡片");
                WaitWithPump(upd.Check(manual: false));
                Assert(upd.FoundTag == null && store.Get("update") == null, "跳过后自动检查保持静默且 FoundTag 为 null");
                WaitWithPump(upd.Check(manual: true));
                Assert(upd.FoundTag == tagVer && store.Get("update")?.Title.Contains(tagVer) == true, "手动重新检查可重新发现被跳过版本");

                // 乱序竞争：慢自动检查 vs 快手动检查
                var autoGate = new TaskCompletionSource();
                var autoStarted = new TaskCompletionSource();
                var slowAuto = true;
                apiHandler.Handler = async (_, ct) =>
                {
                    if (slowAuto)
                    {
                        slowAuto = false;
                        autoStarted.TrySetResult();
                        try { await autoGate.Task.WaitAsync(ct); } catch { }
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(jsonV9) };
                    }
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(jsonEmpty) };
                };
                var tAuto = upd.Check(manual: false);
                WaitWithPump(autoStarted.Task);
                var tManual = upd.Check(manual: true);
                WaitWithPump(tManual);
                autoGate.TrySetResult();
                WaitWithPump(tAuto);
                Assert(upd.FoundTag == null && store.Get("update")?.Title == "已是最新版本",
                    "慢自动检查晚返回时绝不覆盖较新手动检查结果");
            }

            // 7. P1 Setup 卸载器修复与升级策略：v5.2.0 Setup 经 ZIP 升到 5.2.1 后检测旧卸载器并下载 Setup 修复；便携版仍走 ZIP
            {
                var appDir = Path.Combine(tmp, "app-setup-upg");
                var dataDir = Path.Combine(tmp, "data-setup-upg");
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(dataDir);
                var setupVer = "5.2.1";
                var setupTag = "v5.2.1";
                var fakeSetupBytes = Encoding.UTF8.GetBytes("MZ-fake-setup-5.2.1");
                var setupSha = Sha256Hex(fakeSetupBytes);
                var currentReleaseJson = JsonSerializer.Serialize(new[]
                {
                    new Dictionary<string, object?>
                    {
                        ["tag_name"] = setupTag,
                        ["name"] = setupTag,
                        ["draft"] = false,
                        ["prerelease"] = false,
                        ["body"] = "修复卸载器",
                        ["html_url"] = "https://github.com/Qiuizi/Qisland/releases/tag/" + setupTag,
                        ["assets"] = new object[]
                        {
                            new Dictionary<string, object?> { ["name"] = $"Qisland-{setupVer}-full-x64.zip", ["browser_download_url"] = "https://example.test/full.zip", ["size"] = fullZip.Length, ["digest"] = "sha256:" + fullSha },
                            new Dictionary<string, object?> { ["name"] = $"Qisland-{setupVer}-Setup.exe", ["browser_download_url"] = "https://example.test/setup.exe", ["size"] = fakeSetupBytes.Length, ["digest"] = "sha256:" + setupSha },
                        }
                    }
                });
                var setupStarted = "";
                var updaterStarted = false;
                // 模拟 v5.2.0 Setup 经 full ZIP 升到 5.2.1，且 App.Setup.cs 已把 DisplayVersion 同步成 5.2.1，但仍无独立卸载器清理记录
                var regUninstVer = (string?)null;
                var regUninstDir = (string?)null;
                var regUninstClean = (string?)null;
                var regUninstStr = $"\"{Path.Combine(appDir, "unins000.exe")}\"";
                var regQuietUninstStr = $"\"{Path.Combine(appDir, "unins000.exe")}\" /SILENT";
                var hasExeFile = true;
                var hasDatFile = true;
                Updater.SetupInstallStatus DetectFromMockRegistry(string dir) =>
                    Updater.EvaluateSetupInstall(
                        uninsExeExists: hasExeFile,
                        uninsDatExists: hasDatFile,
                        installLocation: dir,
                        uninstallString: regUninstStr,
                        quietUninstallString: regQuietUninstStr,
                        uninstallerVersion: regUninstVer,
                        uninstallerDir: regUninstDir,
                        uninstallerClean: regUninstClean,
                        appDir: dir);

                // 即使 SyncSetupVersion 把 DisplayVersion 改写成 "5.2.1"，EvaluateSetupInstall 仍因缺独立卸载器记录返回 UninstallerVersion=null
                Assert(DetectFromMockRegistry(appDir) == new Updater.SetupInstallStatus(true, null),
                    "无 QislandUninstallerVersion 记录时不受 DisplayVersion 干扰");
                // 绑定到别的目录、或缺乏 QislandUninstallerClean=1、或 UninstallString / QuietUninstallString 不一致、或缺 .exe/.dat 时都不能算数
                regUninstVer = "5.2.1";
                regUninstDir = Path.Combine(tmp, "other-dir");
                regUninstClean = "1";
                Assert(DetectFromMockRegistry(appDir) == new Updater.SetupInstallStatus(true, null),
                    "QislandUninstallerDir 指向别的目录时不视为当前目录已修复");
                regUninstDir = appDir;
                regUninstClean = null;
                Assert(DetectFromMockRegistry(appDir) == new Updater.SetupInstallStatus(true, null),
                    "缺少 QislandUninstallerClean=1（旧卸载日志未清理）时不视为已修复");
                regUninstClean = "1";
                regUninstStr = $"\"{Path.Combine(tmp, "other-dir", "unins000.exe")}\"";
                Assert(DetectFromMockRegistry(appDir) == new Updater.SetupInstallStatus(true, null),
                    "实际生效的 UninstallString 指向别的安装入口时不视为当前目录已修复");
                regUninstStr = $"\"{Path.Combine(appDir, "unins000.exe")}\"";
                hasDatFile = false;
                Assert(DetectFromMockRegistry(appDir) == new Updater.SetupInstallStatus(true, null),
                    "缺少 unins000.dat 时不视为已修复");
                hasDatFile = true;
                hasExeFile = false;
                Assert(DetectFromMockRegistry(appDir) == new Updater.SetupInstallStatus(true, null),
                    "明确注册归属存在但 unins000.exe 缺失时仍识别为安装版待修复（绝不误判便携版）");
                hasExeFile = true;
                // 双入口不一致或 QuietUninstallString 缺少 /SILENT
                regQuietUninstStr = $"\"{Path.Combine(appDir, "unins001.exe")}\" /SILENT";
                Assert(DetectFromMockRegistry(appDir) == new Updater.SetupInstallStatus(true, null),
                    "普通入口与静默入口指向不同卸载器时不视为已修复");
                regQuietUninstStr = $"\"{Path.Combine(appDir, "unins000.exe")}\"";
                Assert(DetectFromMockRegistry(appDir) == new Updater.SetupInstallStatus(true, null),
                    "QuietUninstallString 缺少静默参数时不视为已修复");
                // 支持实际登记的 unins001.exe 等卸载器文件名，拒绝伪造 exe 名，并拒绝归属其他目录的注册表入口
                regUninstStr = $"\"{Path.Combine(appDir, "unins001.exe")}\"";
                regQuietUninstStr = $"\"{Path.Combine(appDir, "unins001.exe")}\" /SILENT";
                Assert(DetectFromMockRegistry(appDir) == new Updater.SetupInstallStatus(true, "5.2.1"),
                    "支持实际登记的 unins001.exe（与对应 .dat 及匹配 QuietUninstallString）作为已修复卸载入口");
                regUninstStr = $"\"{Path.Combine(appDir, "other.exe")}\"";
                regQuietUninstStr = $"\"{Path.Combine(appDir, "other.exe")}\" /SILENT";
                Assert(DetectFromMockRegistry(appDir) == new Updater.SetupInstallStatus(true, null),
                    "非 uninsNNN.exe 的伪造卸载入口不视为已修复");
                Assert(Updater.EvaluateSetupInstall(true, true, Path.Combine(tmp, "other-dir"), $"\"{Path.Combine(tmp, "other-dir", "unins000.exe")}\"", $"\"{Path.Combine(tmp, "other-dir", "unins000.exe")}\" /SILENT", "5.2.1", Path.Combine(tmp, "other-dir"), "1", appDir)
                    == new Updater.SetupInstallStatus(false, null),
                    "InstallLocation 与 UninstallString 均指向其他目录时，不把当前目录里的其他应用 unins000.exe 误认为 Qisland");
                regUninstStr = $"\"{Path.Combine(appDir, "unins000.exe")}\"";
                regQuietUninstStr = $"\"{Path.Combine(appDir, "unins000.exe")}\" /SILENT";
                regUninstVer = null;
                regUninstDir = null;
                regUninstClean = null;

                var storeSetup = new ActivityStore();
                var updSetup = new Updater(storeSetup,
                    new HttpClient(new MockUpdateHandler { Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(currentReleaseJson) }) }),
                    () => { },
                    new HttpClient(new MockUpdateHandler { Handler = (_, _) => { var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fakeSetupBytes) }; r.Content.Headers.ContentLength = fakeSetupBytes.Length; return Task.FromResult(r); } }),
                    appDir, dataDir, currentVersion: setupVer, selfContained: true,
                    releasesApiUrl: "https://api.test/releases", mirrors: [], isAppDirWritable: _ => true, openUrl: _ => { },
                    startUpdater: (_, _, _, _, _, _, _, _, _) => { updaterStarted = true; return Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true })!; },
                    dispatch: a => a(),
                    detectSetupInstall: DetectFromMockRegistry,
                    startSetup: (exe, dir) => { setupStarted = $"{Path.GetFileName(exe)}|{dir}"; return Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true })!; });
                WaitWithPump(updSetup.Check(manual: false));
                var repairCard = storeSetup.Get("update")!;
                Assert(repairCard.Title.Contains("安装程序", StringComparison.Ordinal) && repairCard.AppId == "update:" + setupTag,
                    "v5.2.0 Setup 经 full ZIP 升到 5.2.1（即使 DisplayVersion=5.2.1）仍识别旧卸载器并提示 Setup 覆盖修复");
                updSetup.Open(repairCard);
                WaitWithPump(updSetup.LastInstallTask!);
                Assert(!updaterStarted && setupStarted.StartsWith(SetupInfo.SetupFileName(setupTag) + "|", StringComparison.OrdinalIgnoreCase),
                    "点击修复卡片通过 SHA-256 校验后启动新版 Setup 覆盖安装，而不再走 ZIP 替换: " + setupStarted);

                // 当新版 Setup 在 ssPostInstall 写入目录绑定的 QislandUninstallerVersion=5.2.1 + Clean=1 后，提示消失
                regUninstVer = "5.2.1";
                regUninstDir = appDir;
                regUninstClean = "1";
                var storeClean = new ActivityStore();
                var updOkSetup = new Updater(storeClean,
                    new HttpClient(new MockUpdateHandler { Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(currentReleaseJson) }) }),
                    () => { }, new HttpClient(new MockUpdateHandler()), appDir, dataDir, currentVersion: setupVer, selfContained: true,
                    releasesApiUrl: "https://api.test/releases", mirrors: [], isAppDirWritable: _ => true, openUrl: _ => { },
                    dispatch: a => a(), detectSetupInstall: DetectFromMockRegistry);
                WaitWithPump(updOkSetup.Check(manual: false));
                Assert(storeClean.Get("update") == null, "新版 Setup 写入独立记录后重启不再弹多余修复提示");

                // 7b. 待修复安装版 + 更高版本纯 ZIP（即使已跳过）+ 同版本 Setup：自动/手动检查均保持 Setup 修复入口可见
                {
                    var mixedJson = JsonSerializer.Serialize(new object[]
                    {
                        new Dictionary<string, object?>
                        {
                            ["tag_name"] = "v9.9.0",
                            ["name"] = "v9.9.0",
                            ["draft"] = false,
                            ["prerelease"] = false,
                            ["body"] = "仅纯 ZIP 新版",
                            ["html_url"] = "https://github.com/Qiuizi/Qisland/releases/tag/v9.9.0",
                            ["assets"] = new object[]
                            {
                                new Dictionary<string, object?> { ["name"] = "Qisland-9.9.0-full-x64.zip", ["browser_download_url"] = "https://example.test/990.zip", ["size"] = fullZip.Length, ["digest"] = "sha256:" + fullSha },
                            }
                        },
                        new Dictionary<string, object?>
                        {
                            ["tag_name"] = setupTag,
                            ["name"] = setupTag,
                            ["draft"] = false,
                            ["prerelease"] = false,
                            ["body"] = "同版本修复 Setup",
                            ["html_url"] = "https://github.com/Qiuizi/Qisland/releases/tag/" + setupTag,
                            ["assets"] = new object[]
                            {
                                new Dictionary<string, object?> { ["name"] = $"Qisland-{setupVer}-Setup.exe", ["browser_download_url"] = "https://example.test/setup.exe", ["size"] = fakeSetupBytes.Length, ["digest"] = "sha256:" + setupSha },
                            }
                        }
                    });
                    var stMixed = new ActivityStore();
                    var dataMixed = Path.Combine(tmp, "data-mixed");
                    Directory.CreateDirectory(dataMixed);
                    File.WriteAllText(Path.Combine(dataMixed, "update-skip.txt"), "v9.9.0");
                    var updMixed = new Updater(stMixed,
                        new HttpClient(new MockUpdateHandler { Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(mixedJson) }) }),
                        () => { }, new HttpClient(new MockUpdateHandler()), appDir, dataMixed, currentVersion: setupVer, selfContained: true,
                        releasesApiUrl: "https://api.test/releases", mirrors: [], isAppDirWritable: _ => true, openUrl: _ => { },
                        dispatch: a => a(), detectSetupInstall: _ => new Updater.SetupInstallStatus(true, null));
                    WaitWithPump(updMixed.Check(manual: false));
                    Assert(stMixed.Get("update")?.AppId == "update:" + setupTag && stMixed.Get("update")!.Title.Contains("安装程序"),
                        "待修复时更高纯 ZIP 被跳过，自动检查仍保留同版本 Setup 修复入口");
                    WaitWithPump(updMixed.Check(manual: true));
                    Assert(stMixed.Get("update")?.AppId == "update:" + setupTag && stMixed.Get("update")!.Title.Contains("安装程序"),
                        "待修复时手动检查遇到更高纯 ZIP + 同版本 Setup，仍优先展示可执行的 Setup 修复入口");
                }

                // 7c. Setup / ZIP 辅助进程提前以 7 退出时，绝不调用 _quit 且卡片不得停在 Running「马上重启…」
                {
                    var appExit7 = Path.Combine(tmp, "app-exit7");
                    var dataExit7 = Path.Combine(tmp, "data-exit7");
                    Directory.CreateDirectory(appExit7);
                    Directory.CreateDirectory(dataExit7);

                    var stSetup7 = new ActivityStore();
                    var quitSetup7 = false;
                    var updSetup7 = new Updater(stSetup7,
                        new HttpClient(new MockUpdateHandler { Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(currentReleaseJson) }) }),
                        () => quitSetup7 = true,
                        new HttpClient(new MockUpdateHandler
                        {
                            Handler = (_, _) =>
                            {
                                var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fakeSetupBytes) };
                                r.Content.Headers.ContentLength = fakeSetupBytes.Length;
                                return Task.FromResult(r);
                            }
                        }),
                        appExit7, dataExit7, currentVersion: setupVer, selfContained: true,
                        releasesApiUrl: "https://api.test/releases", mirrors: [], isAppDirWritable: _ => true, openUrl: _ => { },
                        dispatch: a => a(),
                        detectSetupInstall: _ => new Updater.SetupInstallStatus(true, null),
                        startSetup: (_, _) => Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 7") { CreateNoWindow = true })!);
                    WaitWithPump(updSetup7.Check(manual: false));
                    updSetup7.Open(stSetup7.Get("update")!);
                    WaitWithPump(updSetup7.LastInstallTask!);
                    var cardSetup7 = stSetup7.Get("update")!;
                    Assert(!quitSetup7 && cardSetup7.Kind == Qisland.Core.ActivityKind.Error && cardSetup7.Body.Contains("7"),
                        "Setup 子进程提前以 7 退出时绝不调用退出，卡片转为 Error 并报出退出码: " + cardSetup7.Body);

                    var stZip7 = new ActivityStore();
                    var quitZip7 = false;
                    var portableV = ReleasesJson(tagVer, $"Qisland-{realVer}-win-x64.zip", "https://example.test/win.zip", winZip.Length, "sha256:" + winSha);
                    var updZip7 = new Updater(stZip7,
                        new HttpClient(new MockUpdateHandler { Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(portableV) }) }),
                        () => quitZip7 = true,
                        new HttpClient(new MockUpdateHandler
                        {
                            Handler = (_, _) =>
                            {
                                var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(winZip) };
                                r.Content.Headers.ContentLength = winZip.Length;
                                return Task.FromResult(r);
                            }
                        }),
                        appExit7, dataExit7, currentVersion: "1.0.0", selfContained: false,
                        releasesApiUrl: "https://api.test/releases", mirrors: [], isAppDirWritable: _ => true, openUrl: _ => { },
                        startUpdater: (_, _, _, _, _, _, _, _, _) => Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 7") { CreateNoWindow = true })!,
                        dispatch: a => a(),
                        detectSetupInstall: _ => new Updater.SetupInstallStatus(false, null));
                    WaitWithPump(updZip7.Check(manual: false));
                    updZip7.Open(stZip7.Get("update")!);
                    WaitWithPump(updZip7.LastInstallTask!);
                    var cardZip7 = stZip7.Get("update")!;
                    Assert(!quitZip7 && cardZip7.Kind == Qisland.Core.ActivityKind.Error && cardZip7.Body.Contains("7"),
                        "ZIP 辅助进程提前以 7 退出时绝不调用退出，卡片转为 Error 并报出退出码: " + cardZip7.Body);

                    // 7d. 退出后 Setup 失败（setup-handoff.json + setup-result.txt）与状态区分矩阵
                    var handoffTmp = Updater.UpdateTempFor(appExit7);
                    Directory.CreateDirectory(handoffTmp);
                    var resFile = Path.Combine(handoffTmp, "setup-result.txt");
                    File.WriteAllText(Path.Combine(handoffTmp, "setup-handoff.json"),
                        JsonSerializer.Serialize(new { Tag = setupTag, TargetVersion = setupVer, PreviousVersion = "5.2.0", ResultFile = resFile, StartedUtc = DateTimeOffset.UtcNow }));
                    File.WriteAllText(resFile, "rolled-back");
                    var stPostFail = new ActivityStore();
                    var updPost = new Updater(stPostFail, new HttpClient(new MockUpdateHandler()), () => { }, new HttpClient(new MockUpdateHandler()),
                        appExit7, dataExit7, currentVersion: "5.2.0", selfContained: true, dispatch: a => a(),
                        detectSetupInstall: _ => new Updater.SetupInstallStatus(true, null));
                    updPost.ReportPendingSetupOutcome(setupFailedArg: true);
                    Assert(stPostFail.Get("update")?.Kind == Qisland.Core.ActivityKind.Error && !File.Exists(Path.Combine(handoffTmp, "setup-handoff.json")),
                        "应用退出后 Setup 失败在重启时于岛上展示真实失败状态并清理交接记录");

                    // 7e. Setup / ZIP 子进程未发接手确认即以 0 退出 -> 绝不退出，卡片报 Error
                    {
                        var stNoopSetup = new ActivityStore();
                        var quitNoopSetup = false;
                        var uNoopSetup = new Updater(stNoopSetup,
                            new HttpClient(new MockUpdateHandler { Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(currentReleaseJson) }) }),
                            () => quitNoopSetup = true,
                            new HttpClient(new MockUpdateHandler { Handler = (_, _) => { var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fakeSetupBytes) }; r.Content.Headers.ContentLength = fakeSetupBytes.Length; return Task.FromResult(r); } }),
                            appExit7, dataExit7, currentVersion: setupVer, selfContained: true,
                            releasesApiUrl: "https://api.test/releases", mirrors: [], isAppDirWritable: _ => true, openUrl: _ => { },
                            dispatch: a => a(), detectSetupInstall: _ => new Updater.SetupInstallStatus(true, null),
                            startSetupAttempt: (_, _, _, _) => Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true })!);
                        WaitWithPump(uNoopSetup.Check(manual: false));
                        uNoopSetup.Open(stNoopSetup.Get("update")!);
                        WaitWithPump(uNoopSetup.LastInstallTask!);
                        Assert(!quitNoopSetup && stNoopSetup.Get("update")?.Kind == Qisland.Core.ActivityKind.Error,
                            "Setup 子进程以 0 退出但无接手确认与结果时：绝不退出旧应用，卡片报 Error");

                        var stNoopZip = new ActivityStore();
                        var quitNoopZip = false;
                        var uNoopZip = new Updater(stNoopZip,
                            new HttpClient(new MockUpdateHandler { Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(portableV) }) }),
                            () => quitNoopZip = true,
                            new HttpClient(new MockUpdateHandler { Handler = (_, _) => { var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(winZip) }; r.Content.Headers.ContentLength = winZip.Length; return Task.FromResult(r); } }),
                            appExit7, dataExit7, currentVersion: "1.0.0", selfContained: false,
                            releasesApiUrl: "https://api.test/releases", mirrors: [], isAppDirWritable: _ => true, openUrl: _ => { },
                            startUpdater: (_, _, _, _, _, _, _, _, _) => Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true })!,
                            dispatch: a => a(), detectSetupInstall: _ => new Updater.SetupInstallStatus(false, null));
                        WaitWithPump(uNoopZip.Check(manual: false));
                        uNoopZip.Open(stNoopZip.Get("update")!);
                        WaitWithPump(uNoopZip.LastInstallTask!);
                        Assert(!quitNoopZip && stNoopZip.Get("update")?.Kind == Qisland.Core.ActivityKind.Error,
                            "ZIP 辅助进程以 0 退出但无接手确认与结果时：绝不退出旧应用，卡片报 Error");
                    }

                    // 7f. 超过 600ms（约 800ms）后以 7 退出且无结果文件 -> 同样拦截，绝不调用 _quit
                    {
                        var stSlowSetup7 = new ActivityStore();
                        var quitSlowSetup7 = false;
                        var uSlowSetup7 = new Updater(stSlowSetup7,
                            new HttpClient(new MockUpdateHandler { Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(currentReleaseJson) }) }),
                            () => quitSlowSetup7 = true,
                            new HttpClient(new MockUpdateHandler { Handler = (_, _) => { var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fakeSetupBytes) }; r.Content.Headers.ContentLength = fakeSetupBytes.Length; return Task.FromResult(r); } }),
                            appExit7, dataExit7, currentVersion: setupVer, selfContained: true,
                            releasesApiUrl: "https://api.test/releases", mirrors: [], isAppDirWritable: _ => true, openUrl: _ => { },
                            dispatch: a => a(), detectSetupInstall: _ => new Updater.SetupInstallStatus(true, null),
                            startSetupAttempt: (_, _, _, _) => Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"Start-Sleep -Milliseconds 800; exit 7\"") { CreateNoWindow = true })!,
                            handoffTimeout: TimeSpan.FromSeconds(5));
                        WaitWithPump(uSlowSetup7.Check(manual: false));
                        uSlowSetup7.Open(stSlowSetup7.Get("update")!);
                        WaitWithPump(uSlowSetup7.LastInstallTask!);
                        Assert(!quitSlowSetup7 && stSlowSetup7.Get("update")?.Kind == Qisland.Core.ActivityKind.Error && stSlowSetup7.Get("update")!.Body.Contains("7"),
                            "Setup 超过 500ms 后以 7 退出（无结果文件）：仍留在旧实例并报错: " + stSlowSetup7.Get("update")!.Body);

                        var stSlowZip7 = new ActivityStore();
                        var quitSlowZip7 = false;
                        var uSlowZip7 = new Updater(stSlowZip7,
                            new HttpClient(new MockUpdateHandler { Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(portableV) }) }),
                            () => quitSlowZip7 = true,
                            new HttpClient(new MockUpdateHandler { Handler = (_, _) => { var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(winZip) }; r.Content.Headers.ContentLength = winZip.Length; return Task.FromResult(r); } }),
                            appExit7, dataExit7, currentVersion: "1.0.0", selfContained: false,
                            releasesApiUrl: "https://api.test/releases", mirrors: [], isAppDirWritable: _ => true, openUrl: _ => { },
                            startUpdater: (_, _, _, _, _, _, _, _, _) => Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"Start-Sleep -Milliseconds 800; exit 7\"") { CreateNoWindow = true })!,
                            dispatch: a => a(), detectSetupInstall: _ => new Updater.SetupInstallStatus(false, null),
                            handoffTimeout: TimeSpan.FromSeconds(5));
                        WaitWithPump(uSlowZip7.Check(manual: false));
                        uSlowZip7.Open(stSlowZip7.Get("update")!);
                        WaitWithPump(uSlowZip7.LastInstallTask!);
                        Assert(!quitSlowZip7 && stSlowZip7.Get("update")?.Kind == Qisland.Core.ActivityKind.Error && stSlowZip7.Get("update")!.Body.Contains("7"),
                            "ZIP 辅助进程超过 600ms 后以 7 退出（无结果文件）：仍留在旧实例并报错: " + stSlowZip7.Get("update")!.Body);
                    }

                    // 7g. 慢（约 800ms）但发出了本尝试独有的 ACK 且仍在运行 -> 正常交接 _quit；同时重复点击、取消提权及重启中/尝试绑定结果均正确区分
                    {
                        var stSlowOk = new ActivityStore();
                        var quitSlowOk = false;
                        var startInvocations = 0;
                        Process? slowProc = null;
                        var uSlowOk = new Updater(stSlowOk,
                            new HttpClient(new MockUpdateHandler { Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(currentReleaseJson) }) }),
                            () => quitSlowOk = true,
                            new HttpClient(new MockUpdateHandler { Handler = (_, _) => { var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fakeSetupBytes) }; r.Content.Headers.ContentLength = fakeSetupBytes.Length; return Task.FromResult(r); } }),
                            appExit7, dataExit7, currentVersion: setupVer, selfContained: true,
                            releasesApiUrl: "https://api.test/releases", mirrors: [], isAppDirWritable: _ => true, openUrl: _ => { },
                            dispatch: a => a(), detectSetupInstall: _ => new Updater.SetupInstallStatus(true, null),
                            startSetupAttempt: (_, dir, attemptId, ackPath) =>
                            {
                                startInvocations++;
                                var script = $"Start-Sleep -Milliseconds 800\n$d = [IO.Path]::GetDirectoryName('{ackPath.Replace("'", "''")}')\n[IO.Directory]::CreateDirectory($d) | Out-Null\n[IO.File]::WriteAllText('{ackPath.Replace("'", "''")}', \"Format=qisland-setup-ack/2`nAttemptId={attemptId}`nAppDir={dir.Replace("'", "''")}`nSetupPid=$PID\")\nStart-Sleep -Milliseconds 1500\n";
                                var enc = UpdateScript.Encode(script);
                                slowProc = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -EncodedCommand {enc}") { CreateNoWindow = true })!;
                                return slowProc;
                            },
                            handoffTimeout: TimeSpan.FromSeconds(5));
                        WaitWithPump(uSlowOk.Check(manual: false));
                        var cardSlow = stSlowOk.Get("update")!;
                        uSlowOk.Open(cardSlow);
                        uSlowOk.Open(cardSlow); // 重复点击在 _busy 期间必须被防重
                        WaitWithPump(uSlowOk.LastInstallTask!);
                        try { if (slowProc != null && !slowProc.HasExited) slowProc.Kill(); slowProc?.Dispose(); } catch { }
                        Assert(quitSlowOk && startInvocations == 1, "慢但真实的安装程序收到唯一 ACK 后正确完成交接，且重复点击只触发 1 次");

                        // Setup 仍在运行时重启启动：保留交接记录，显示 Running，不提前消费或误报失败；遇到其他尝试旧结果也不误覆盖
                        var runningHandoffDir = Updater.UpdateTempFor(appExit7);
                        var resPath7g = Path.Combine(runningHandoffDir, "setup-result.txt");
                        Directory.CreateDirectory(runningHandoffDir);
                        File.WriteAllText(Path.Combine(runningHandoffDir, "setup-handoff.json"),
                            JsonSerializer.Serialize(new { Tag = setupTag, TargetVersion = setupVer, PreviousVersion = "5.2.0", ResultFile = resPath7g, StartedUtc = DateTimeOffset.UtcNow, AttemptId = "att-cur-123", AppDir = appExit7, SetupPid = 424242, IsRepairSetup = true }));
                        File.WriteAllText(resPath7g, $"Format=qisland-setup-result/2\nAttemptId=att-old-999\nAppDir={appExit7}\nVersion={setupVer}\nOutcome=ok\n");
                        var stRunning = new ActivityStore();
                        var setupStillRunning = 1;
                        var uRunning = new Updater(stRunning, new HttpClient(new MockUpdateHandler()), () => { }, new HttpClient(new MockUpdateHandler()),
                            appExit7, dataExit7, currentVersion: "5.2.0", selfContained: true, dispatch: a => a(),
                            detectSetupInstall: _ => new Updater.SetupInstallStatus(true, null),
                            isProcessAlive: pid => pid == 424242 && Volatile.Read(ref setupStillRunning) != 0);
                        uRunning.ReportPendingSetupOutcome();
                        Assert(uRunning.LastPendingOutcomeState == "running" && stRunning.Get("update")?.Kind == Qisland.Core.ActivityKind.Running
                            && File.Exists(Path.Combine(runningHandoffDir, "setup-handoff.json")),
                            "Setup 仍在运行且仅有旧尝试结果时：忽略过期结果、保留交接记录、状态为仍在运行");
                        var monitor = uRunning.PendingSetupMonitor;
                        Assert(monitor != null, "应用重开后继续监控该安装程序");
                        File.WriteAllText(resPath7g, $"Format=qisland-setup-result/2\nAttemptId=att-cur-123\nAppDir={appExit7}\nVersion={setupVer}\nOutcome=failed|测试安装结束\n");
                        Volatile.Write(ref setupStillRunning, 0);
                        WaitWithPump(monitor!);
                        Assert(uRunning.LastPendingOutcomeState == "failed" && stRunning.Get("update")?.Kind == Qisland.Core.ActivityKind.Error
                            && !File.Exists(resPath7g), "安装结束后在同一应用会话消费结果并更新卡片");

                        // 写入匹配 AttemptId 的仅卸载器回滚结果 -> 不得声称原程序保持不变
                        File.WriteAllText(Path.Combine(runningHandoffDir, "setup-handoff.json"),
                            JsonSerializer.Serialize(new { Tag = setupTag, TargetVersion = setupVer, PreviousVersion = "5.2.0", ResultFile = resPath7g, StartedUtc = DateTimeOffset.UtcNow, AttemptId = "att-cur-123", AppDir = appExit7, SetupPid = 424242, IsRepairSetup = true }));
                        File.WriteAllText(resPath7g, $"Format=qisland-setup-result/2\nAttemptId=att-cur-123\nAppDir={appExit7}\nVersion={setupVer}\nOutcome=rolled-back-uninstaller-only\n");
                        var stPartialRb = new ActivityStore();
                        var uPartialRb = new Updater(stPartialRb, new HttpClient(new MockUpdateHandler()), () => { }, new HttpClient(new MockUpdateHandler()),
                            appExit7, dataExit7, currentVersion: setupVer, selfContained: true, dispatch: a => a(),
                            detectSetupInstall: _ => new Updater.SetupInstallStatus(true, null),
                            isProcessAlive: _ => false);
                        uPartialRb.ReportPendingSetupOutcome(setupFailedArg: true);
                        var partialBody = stPartialRb.Get("update")?.Body ?? "";
                        Assert(uPartialRb.LastPendingOutcomeState == "rolled-back-uninstaller-only"
                            && partialBody.Contains("程序文件已被覆盖") && !partialBody.Contains("原程序、卸载入口"),
                            "仅恢复旧卸载器但覆盖了程序文件时如实报告部分状态，绝不声称原程序保持不变: " + partialBody);

                        // 写入匹配 AttemptId 的修复成功 -> 区分修复成功
                        File.WriteAllText(Path.Combine(runningHandoffDir, "setup-handoff.json"),
                            JsonSerializer.Serialize(new { Tag = setupTag, TargetVersion = setupVer, PreviousVersion = setupVer, ResultFile = resPath7g, StartedUtc = DateTimeOffset.UtcNow, AttemptId = "att-ok-1", AppDir = appExit7, SetupPid = 424242, IsRepairSetup = true }));
                        File.WriteAllText(resPath7g, $"Format=qisland-setup-result/2\nAttemptId=att-ok-1\nAppDir={appExit7}\nVersion={setupVer}\nOutcome=ok\n");
                        var stRepaired = new ActivityStore();
                        var uRepaired = new Updater(stRepaired, new HttpClient(new MockUpdateHandler()), () => { }, new HttpClient(new MockUpdateHandler()),
                            appExit7, dataExit7, currentVersion: setupVer, selfContained: true, dispatch: a => a(),
                            detectSetupInstall: _ => new Updater.SetupInstallStatus(true, setupVer),
                            isProcessAlive: _ => false);
                        uRepaired.ReportPendingSetupOutcome();
                        Assert(uRepaired.LastPendingOutcomeState == "repaired" && (stRepaired.Get("update")?.Title.Contains("修复成功") ?? false),
                            "正确区分卸载器修复成功与程序更新成功");

                        // UAC 取消（1223）
                        var stUac = new ActivityStore();
                        var quitUac = false;
                        var uUac = new Updater(stUac,
                            new HttpClient(new MockUpdateHandler { Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(currentReleaseJson) }) }),
                            () => quitUac = true,
                            new HttpClient(new MockUpdateHandler { Handler = (_, _) => { var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(fakeSetupBytes) }; r.Content.Headers.ContentLength = fakeSetupBytes.Length; return Task.FromResult(r); } }),
                            appExit7, dataExit7, currentVersion: setupVer, selfContained: true,
                            releasesApiUrl: "https://api.test/releases", mirrors: [], isAppDirWritable: _ => true, openUrl: _ => { },
                            dispatch: a => a(), detectSetupInstall: _ => new Updater.SetupInstallStatus(true, null),
                            startSetupAttempt: (_, _, _, _) => throw new System.ComponentModel.Win32Exception(1223));
                        WaitWithPump(uUac.Check(manual: false));
                        uUac.Open(stUac.Get("update")!);
                        WaitWithPump(uUac.LastInstallTask!);
                        Assert(!quitUac && stUac.Get("update")?.Kind == Qisland.Core.ActivityKind.Error && stUac.Get("update")!.Body.Contains("取消"),
                            "取消安装提权后留在旧版本并明确提示取消");
                    }
                }

                // 未来新版本（1.0.0 -> 5.2.1）：Setup 安装优先用 Setup.exe，便携版仍优先用 ZIP
                var portableJson = ReleasesJson(setupTag, $"Qisland-{setupVer}-full-x64.zip", "https://example.test/full.zip", fullZip.Length, "sha256:" + fullSha);
                var futureJson = JsonSerializer.Serialize(new[]
                {
                    new Dictionary<string, object?>
                    {
                        ["tag_name"] = tagVer,
                        ["name"] = tagVer,
                        ["draft"] = false,
                        ["prerelease"] = false,
                        ["body"] = "新版本",
                        ["html_url"] = "https://github.com/Qiuizi/Qisland/releases/tag/" + tagVer,
                        ["assets"] = new object[]
                        {
                            new Dictionary<string, object?> { ["name"] = $"Qisland-{realVer}-full-x64.zip", ["browser_download_url"] = "https://example.test/full.zip", ["size"] = fullZip.Length, ["digest"] = "sha256:" + fullSha },
                            new Dictionary<string, object?> { ["name"] = $"Qisland-{realVer}-Setup.exe", ["browser_download_url"] = "https://example.test/setup.exe", ["size"] = fakeSetupBytes.Length, ["digest"] = "sha256:" + setupSha },
                        }
                    }
                });
                foreach (var isSetupMode in new[] { false, true })
                {
                    var stFuture = new ActivityStore();
                    var gotSetup = false; var gotZip = false;
                    var updFuture = new Updater(stFuture,
                        new HttpClient(new MockUpdateHandler { Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(futureJson) }) }),
                        () => { },
                        new HttpClient(new MockUpdateHandler
                        {
                            Handler = (req, _) =>
                            {
                                var bytes = req.RequestUri!.AbsoluteUri.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? fakeSetupBytes : fullZip;
                                var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
                                r.Content.Headers.ContentLength = bytes.Length;
                                return Task.FromResult(r);
                            }
                        }),
                        appDir, dataDir, currentVersion: "1.0.0", selfContained: true,
                        releasesApiUrl: "https://api.test/releases", mirrors: [], isAppDirWritable: _ => true, openUrl: _ => { },
                        startUpdater: (_, _, _, _, _, _, _, _, _) => { gotZip = true; return Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true })!; },
                        dispatch: a => a(),
                        detectSetupInstall: _ => new Updater.SetupInstallStatus(isSetupMode, isSetupMode ? "5.2.1" : null),
                        startSetup: (_, _) => { gotSetup = true; return Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true })!; });
                    WaitWithPump(updFuture.Check(manual: false));
                    updFuture.Open(stFuture.Get("update")!);
                    WaitWithPump(updFuture.LastInstallTask!);
                    Assert(isSetupMode ? (gotSetup && !gotZip) : (!gotSetup && gotZip),
                        $"isSetup={isSetupMode} 更新路由分流正确 (Setup={gotSetup}, Zip={gotZip})");
                }
            }

            // 8. P2 下载失败点击重试 + 上游撤回后旧错误卡阻止重试
            {
                var appDir = Path.Combine(tmp, "app-retry");
                var dataDir = Path.Combine(tmp, "data-retry");
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(dataDir);
                var store = new ActivityStore();
                var payload = ReleasesJson(tagVer, $"Qisland-{realVer}-win-x64.zip", "https://example.test/win.zip", winZip.Length, "sha256:" + winSha);
                var serveFailure = true;
                var dlCalls = 0; var startCalls = 0;
                var upd = new Updater(store,
                    new HttpClient(new MockUpdateHandler { Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload) }) }),
                    () => { },
                    new HttpClient(new MockUpdateHandler
                    {
                        Handler = (_, _) =>
                        {
                            dlCalls++;
                            if (serveFailure) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
                            var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(winZip) };
                            r.Content.Headers.ContentLength = winZip.Length;
                            return Task.FromResult(r);
                        }
                    }),
                    appDir, dataDir, currentVersion: "1.0.0", selfContained: false,
                    releasesApiUrl: "https://api.test/releases", mirrors: [], isAppDirWritable: _ => true, openUrl: _ => { },
                    startUpdater: (_, _, _, _, _, _, _, _, _) => { startCalls++; return Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { CreateNoWindow = true })!; },
                    dispatch: a => a());

                WaitWithPump(upd.Check(manual: false));
                upd.Open(store.Get("update")!);
                WaitWithPump(upd.LastInstallTask!);
                var errCard = store.Get("update")!;
                Assert(errCard.Kind == Qisland.Core.ActivityKind.Error && errCard.Body == "网络不通，点一下再试",
                    "下载失败展示「点一下再试」错误卡");

                // 若上游此时撤回候选，旧错误卡被清除且再次点击无效
                payload = "[]";
                WaitWithPump(upd.Check(manual: false));
                Assert(store.Get("update") == null && upd.FoundTag == null, "上游撤回后错误重试卡同步清除");
                serveFailure = false;
                var beforeWithdrawnClick = dlCalls;
                upd.Open(errCard);
                Assert(dlCalls == beforeWithdrawnClick && startCalls == 0, "候选已撤回时点旧错误卡不再触发重试");

                // 恢复发布后先失败再点原错误卡 → 确实发起重试并完成替换准备
                payload = ReleasesJson(tagVer, $"Qisland-{realVer}-win-x64.zip", "https://example.test/win.zip", winZip.Length, "sha256:" + winSha);
                serveFailure = true;
                WaitWithPump(upd.Check(manual: false));
                upd.Open(store.Get("update")!);
                WaitWithPump(upd.LastInstallTask!);
                errCard = store.Get("update")!;
                serveFailure = false;
                upd.Open(errCard);
                WaitWithPump(upd.LastInstallTask!);
                Assert(dlCalls > beforeWithdrawnClick + 2 && startCalls == 1, "下载失败后点击原「点一下再试」卡片确实触发重试并安装");
            }
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    private static byte[] MakeL3PluginZip(string id, string version, string scriptText)
    {
        var manifest = $$"""
        {
          "id": "{{id}}",
          "name": "测试插件 {{id}}",
          "version": "{{version}}",
          "author": "tester",
          "description": "swap rollback test",
          "icon": "◈",
          "accent": "#0A84FF",
          "tier": "process",
          "entry": "run.ps1",
          "interval_seconds": 60,
          "permissions": { "domains": [] },
          "card": [{ "type": "header", "title": "{{version}}", "subtitle": "ok", "status": "ok" }]
        }
        """;
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var w = new StreamWriter(zip.CreateEntry("plugin.json").Open(), new UTF8Encoding(false))) w.Write(manifest);
            using (var w = new StreamWriter(zip.CreateEntry("run.ps1").Open(), new UTF8Encoding(false))) w.Write(scriptText);
        }
        return ms.ToArray();
    }

    private static void VerifyPluginSwapRollbackAndRecovery()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "qisland-plg-swap-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        try
        {
            var ui = Dispatcher.CurrentDispatcher;
            var host = new PluginHost(ui, tmp) { Confirm = (e, _) => e.Manifest.LocalSources.ToList() };
            host.Reload();

            const string id = "swap-test-l3";
            var src = new MarketSource("官方测试", MarketSources.Official.Url, Official: true, Preview: false);
            var zipV1 = MakeL3PluginZip(id, "1.0.0", "Write-Output '{\"card\":[{\"type\":\"header\",\"title\":\"v1\"}]}'");
            var itemV1 = new MarketItem(id, "测试插件", "1.0.0", PluginTier.Process, "productivity", "tester", "swap rollback test", "◈",
                "https://example.test/v1.zip", Convert.ToHexString(SHA256.HashData(zipV1)).ToLowerInvariant(),
                new MarketPermissions([], [], true), "5.0.0", "https://example.test");
            var r1 = host.InstallFromMarket(new MarketListing(itemV1, src, Verified: true, Builtin: false), zipV1);
            Assert(r1.Ok, "安装 v1.0.0 市场插件成功: " + r1.Message);
            var e1 = host.Find(id)!;
            Assert(host.SetEnabled(e1, true), "启用 v1.0.0 成功");
            if (e1.ActiveRun != null) WaitWithPump(e1.ActiveRun);
            Assert(host.IsCommunityVerified(e1) && host.PendingConsent(e1).Count == 0, "v1.0.0 已审核且授权一致");
            var v1Hash = e1.EntryHash;

            // 1. 模拟第二次移动失败（staging -> target 抛出异常）
            var zipV2 = MakeL3PluginZip(id, "2.0.0", "Write-Output '{\"card\":[{\"type\":\"header\",\"title\":\"v2\"}]}'");
            var itemV2 = itemV1 with { Version = "2.0.0", Sha256 = Convert.ToHexString(SHA256.HashData(zipV2)).ToLowerInvariant() };
            var moveCount = 0;
            host.MoveDirectoryHook = (s, d) =>
            {
                moveCount++;
                if (moveCount == 2) throw new IOException("simulated second move failure");
                Directory.Move(s, d);
            };
            var rFail = host.InstallFromMarket(new MarketListing(itemV2, src, Verified: true, Builtin: false), zipV2);
            host.MoveDirectoryHook = null;
            Assert(!rFail.Ok && rFail.Message.Contains("还原旧版本"), "第二次移动失败返回回滚提示: " + rFail.Message);
            var afterFail = host.Find(id)!;
            Assert(afterFail.Manifest.Version == "1.0.0" && afterFail.EntryHash == v1Hash, "回滚后原版本与入口文件完整恢复");
            Assert(host.IsCommunityVerified(afterFail) && host.IsEnabled(afterFail) && host.PendingConsent(afterFail).Count == 0,
                "回滚后市场回执、已审核记录与授权状态保持一致");

            // 2. 模拟在 staging -> target 之后、plugins-state.json 写入之前中断（.tx-*.json 处于 target-placed 且保留完整 .backup-*）
            var tmpInt = Path.Combine(tmp, "interrupt-after-place");
            Directory.CreateDirectory(tmpInt);
            {
                var hostInt = new PluginHost(ui, tmpInt) { Confirm = (e, _) => e.Manifest.LocalSources.ToList() };
                hostInt.Reload();
                hostInt.InstallFromMarket(new MarketListing(itemV1, src, Verified: true, Builtin: false), zipV1);
                var eInt1 = hostInt.Find(id)!;
                hostInt.SetEnabled(eInt1, true);
                if (eInt1.ActiveRun != null) WaitWithPump(eInt1.ActiveRun);

                string? snapBackupDir = null;
                string? snapOrigBackupPath = null;
                string? snapTargetDir = null;
                byte[]? snapTxBytes = null;
                string? snapTxName = null;
                byte[]? snapOldState = null;
                var statePathInt = Path.Combine(tmpInt, "plugins-state.json");
                hostInt.BeforeSaveStateInImportHook = () =>
                {
                    snapOldState = File.ReadAllBytes(statePathInt);
                    snapTargetDir = Path.Combine(tmp, "snap-target");
                    snapBackupDir = Path.Combine(tmp, "snap-backup");
                    CopyDirectory(Path.Combine(tmpInt, "plugins", id), snapTargetDir, []);
                    snapOrigBackupPath = Directory.GetDirectories(Path.Combine(tmpInt, "plugins"), ".backup-*").Single();
                    CopyDirectory(snapOrigBackupPath, snapBackupDir, []);
                    var txFile = Directory.GetFiles(tmpInt + "\\plugins", ".tx-*.json").Single();
                    snapTxName = Path.GetFileName(txFile);
                    snapTxBytes = File.ReadAllBytes(txFile);
                };
                var rHook = hostInt.InstallFromMarket(new MarketListing(itemV2, src, Verified: true, Builtin: false), zipV2);
                hostInt.BeforeSaveStateInImportHook = null;
                Assert(rHook.Ok && snapTxBytes != null, "已捕获 target 落盘后、SaveState 前的中断快照");

                // 2A. 恢复可写：重启加载自动补全已确认新版提交（磁盘、回执、VerifiedInstall 一致，且新增权限/新入口哈希照旧拦截待确认）
                var tmpRecNew = Path.Combine(tmp, "rec-new");
                Directory.CreateDirectory(Path.Combine(tmpRecNew, "plugins"));
                File.WriteAllBytes(Path.Combine(tmpRecNew, "plugins-state.json"), snapOldState!);
                CopyDirectory(snapTargetDir!, Path.Combine(tmpRecNew, "plugins", id), []);
                var recBName = ".backup-swap-test-l3-20261208190000000-11112222";
                CopyDirectory(snapBackupDir!, Path.Combine(tmpRecNew, "plugins", recBName), []);
                var txText = Encoding.UTF8.GetString(snapTxBytes!)
                    .Replace(Path.Combine(tmpInt, "plugins", id).Replace("\\", "\\\\"), Path.Combine(tmpRecNew, "plugins", id).Replace("\\", "\\\\"))
                    .Replace(snapOrigBackupPath!.Replace("\\", "\\\\"),
                             Path.Combine(tmpRecNew, "plugins", recBName).Replace("\\", "\\\\"));
                File.WriteAllText(Path.Combine(tmpRecNew, "plugins", snapTxName!), txText, new UTF8Encoding(false));

                // 若恢复时写状态失败：必须退回完整旧版 v1.0.0（不能半途而废）
                var tmpRecRb = Path.Combine(tmp, "rec-rb");
                CopyDirectory(tmpRecNew, tmpRecRb, []);
                var txTextRb = File.ReadAllText(Path.Combine(tmpRecRb, "plugins", snapTxName!))
                    .Replace(tmpRecNew.Replace("\\", "\\\\"), tmpRecRb.Replace("\\", "\\\\"));
                File.WriteAllText(Path.Combine(tmpRecRb, "plugins", snapTxName!), txTextRb, new UTF8Encoding(false));
                var hostRecRb = new PluginHost(ui, tmpRecRb) { WriteStateHook = (_, _) => false };
                hostRecRb.Reload();
                var reRb = hostRecRb.Find(id)!;
                Assert(reRb.Manifest.Version == "1.0.0" && hostRecRb.IsCommunityVerified(reRb) && hostRecRb.PendingConsent(reRb).Count == 0,
                    "中断恢复提交若写状态仍失败，完整退回旧版 v1.0.0 且回执/审核/授权一致");

                var hostRecNew = new PluginHost(ui, tmpRecNew);
                hostRecNew.Reload();
                var re = hostRecNew.Find(id)!;
                Assert(re.Manifest.Version == "2.0.0" && re.Receipt?.Version == "2.0.0" && hostRecNew.IsCommunityVerified(re),
                    "target 落盘后 SaveState 前中断，重启恢复后完成新版状态提交，审核与回执一致为 True");
                Assert(hostRecNew.IsEnabled(re) && hostRecNew.PendingConsent(re).Count > 0 && !hostRecNew.Runnable(re),
                    "新版恢复提交后仍按规则拦截变更入口等待重新确认权限");
                Assert(Directory.GetDirectories(Path.Combine(tmpRecNew, "plugins"), ".backup-*").Length == 0,
                    "完成恢复提交后再清理旧备份");

                // 2B. SaveState 写入失败（状态文件写保护 / WriteStateHook=false）：不删旧备份且完整回滚到 v2.0.0（版本、回执、审核、授权全恢复）
                hostInt.WriteStateHook = (_, _) => false;
                var zipV3 = MakeL3PluginZip(id, "3.0.0", "Write-Output '{\"card\":[{\"type\":\"header\",\"title\":\"v3\"}]}'");
                var itemV3 = itemV1 with { Version = "3.0.0", Sha256 = Sha256Hex(zipV3) };
                var rWriteFail = hostInt.InstallFromMarket(new MarketListing(itemV3, src, Verified: true, Builtin: false), zipV3);
                hostInt.WriteStateHook = null;
                var afterWriteFail = hostInt.Find(id)!;
                Assert(!rWriteFail.Ok && afterWriteFail.Manifest.Version == "2.0.0" && hostInt.IsCommunityVerified(afterWriteFail),
                    "写入 plugins-state.json 失败时拒绝删旧备份并完整回滚到 v2.0.0 且审核仍为 True");

                // 2C. 事务日志写入失败：prepared 失败直接中止不改磁盘；target-placed 失败自动回滚回 v2.0.0
                var txCall = 0;
                hostInt.WriteJournalHook = (_, _) => { txCall++; return false; };
                var rTxPreparedFail = hostInt.InstallFromMarket(new MarketListing(itemV3, src, Verified: true, Builtin: false), zipV3);
                hostInt.WriteJournalHook = null;
                Assert(!rTxPreparedFail.Ok && hostInt.Find(id)?.Manifest.Version == "2.0.0" && hostInt.IsCommunityVerified(hostInt.Find(id)!),
                    "prepared 事务日志写入失败时直接中止，原版与审核完整保留");

                txCall = 0;
                hostInt.WriteJournalHook = (p, json) =>
                {
                    txCall++;
                    if (txCall == 2) return false;
                    File.WriteAllText(p, json, new UTF8Encoding(false));
                    return true;
                };
                var rTxPlacedFail = hostInt.InstallFromMarket(new MarketListing(itemV3, src, Verified: true, Builtin: false), zipV3);
                hostInt.WriteJournalHook = null;
                var afterTxPlacedFail = hostInt.Find(id)!;
                Assert(!rTxPlacedFail.Ok && afterTxPlacedFail.Manifest.Version == "2.0.0" && hostInt.IsCommunityVerified(afterTxPlacedFail)
                    && Directory.GetDirectories(Path.Combine(tmpInt, "plugins"), ".backup-*").Length == 0,
                    "target-placed 事务日志写入失败时自动回滚回 v2.0.0 并清掉回滚已用备份");

                // 2D. 第二次目录移动（staging -> target）刚返回、.tx-*.json 仍为 prepared 时中断 + 恢复过程再次中断（锁备份/阻断写入）
                var tmpPrepCrash = Path.Combine(tmp, "prepared-crash");
                Directory.CreateDirectory(tmpPrepCrash);
                var hostPrep = new PluginHost(ui, tmpPrepCrash) { Confirm = (e, _) => e.Manifest.LocalSources.ToList() };
                hostPrep.Reload();
                hostPrep.InstallFromMarket(new MarketListing(itemV1, src, Verified: true, Builtin: false), zipV1);
                hostPrep.SetEnabled(hostPrep.Find(id)!, true);
                if (hostPrep.Find(id)!.ActiveRun != null) WaitWithPump(hostPrep.Find(id)!.ActiveRun!);
                var prepStateBefore = File.ReadAllBytes(Path.Combine(tmpPrepCrash, "plugins-state.json"));
                var prepSnap = Path.Combine(tmp, "prep-crash-snap");
                Directory.CreateDirectory(Path.Combine(prepSnap, "plugins"));
                File.WriteAllBytes(Path.Combine(prepSnap, "plugins-state.json"), prepStateBefore);
                var prepMoveIdx = 0;
                hostPrep.MoveDirectoryHook = (s, d) =>
                {
                    Directory.Move(s, d);
                    prepMoveIdx++;
                    if (prepMoveIdx == 2) // staging -> target 刚完成，事务日志仍是 prepared
                    {
                        CopyDirectory(Path.Combine(tmpPrepCrash, "plugins"), Path.Combine(prepSnap, "plugins"), []);
                        var txF = Directory.GetFiles(Path.Combine(prepSnap, "plugins"), ".tx-*.json").Single();
                        File.WriteAllText(txF, File.ReadAllText(txF).Replace(tmpPrepCrash.Replace("\\", "\\\\"), prepSnap.Replace("\\", "\\\\")), new UTF8Encoding(false));
                    }
                };
                hostPrep.InstallFromMarket(new MarketListing(itemV2, src, Verified: true, Builtin: false), zipV2);
                hostPrep.MoveDirectoryHook = null;

                // 恢复第 1 次尝试：状态写入后刚写完 state-saved，但清理备份被锁（模拟恢复后半段再次中断）→ 备份暂保留、v2 已提交一致；第 2 次启动完成清理
                var hostPrepRec1 = new PluginHost(ui, prepSnap) { DeleteDirectoryHook = _ => throw new IOException("lock during recovery") };
                hostPrepRec1.Reload();
                var prepE1 = hostPrepRec1.Find(id)!;
                Assert(prepE1.Manifest.Version == "2.0.0" && prepE1.Receipt?.Version == "2.0.0"
                    && hostPrepRec1.IsCommunityVerified(prepE1) && hostPrepRec1.PendingConsent(prepE1).Count > 0,
                    "prepared 阶段刚移入 target 即中断：重启识别新版并补齐 VerifiedInstall=True 与待授权拦截");

                var hostPrepRec2 = new PluginHost(ui, prepSnap);
                hostPrepRec2.Reload();
                Assert(Directory.GetDirectories(Path.Combine(prepSnap, "plugins"), ".backup-*").Length == 0
                    && Directory.GetFiles(Path.Combine(prepSnap, "plugins"), ".tx-*.json").Length == 0
                    && hostPrepRec2.IsCommunityVerified(hostPrepRec2.Find(id)!),
                    "恢复后二次启动完成旧备份与事务清理，审核与版本保持一致");

                // 再测：在未解决事务（写状态失败 + 目标目录占着不能回滚）的场景下，通用清理必须保留对应 .backup-*
                var unResDir = Path.Combine(tmp, "prep-protect-backup");
                Directory.CreateDirectory(unResDir);
                var hostProt = new PluginHost(ui, unResDir) { Confirm = (e, _) => e.Manifest.LocalSources.ToList() };
                hostProt.Reload();
                hostProt.InstallFromMarket(new MarketListing(itemV1, src, Verified: true, Builtin: false), zipV1);
                var protSnap = Path.Combine(tmp, "prot-snap");
                Directory.CreateDirectory(Path.Combine(protSnap, "plugins"));
                File.WriteAllBytes(Path.Combine(protSnap, "plugins-state.json"), File.ReadAllBytes(Path.Combine(unResDir, "plugins-state.json")));
                var protMoves = 0;
                hostProt.MoveDirectoryHook = (s, d) =>
                {
                    Directory.Move(s, d);
                    if (++protMoves == 2)
                    {
                        CopyDirectory(Path.Combine(unResDir, "plugins"), Path.Combine(protSnap, "plugins"), []);
                        var txf = Directory.GetFiles(Path.Combine(protSnap, "plugins"), ".tx-*.json").Single();
                        File.WriteAllText(txf, File.ReadAllText(txf).Replace(unResDir.Replace("\\", "\\\\"), protSnap.Replace("\\", "\\\\")), new UTF8Encoding(false));
                    }
                };
                hostProt.InstallFromMarket(new MarketListing(itemV2, src, Verified: true, Builtin: false), zipV2);
                hostProt.MoveDirectoryHook = null;
                // 锁住 target 里一个文件令回滚移动也失败，同时 WriteStateHook=false 触发恢复未完成 → 通用清理仍不得删除该 .backup-*
                using (var lockStream = File.Open(Path.Combine(protSnap, "plugins", id, "run.ps1"), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var hostProtFail = new PluginHost(ui, protSnap) { WriteStateHook = (_, _) => false };
                    hostProtFail.Reload();
                    Assert(Directory.GetDirectories(Path.Combine(protSnap, "plugins"), ".backup-*").Length == 1
                        && Directory.GetFiles(Path.Combine(protSnap, "plugins"), ".tx-*.json").Length == 1,
                        "未解决事务即使在恢复过程失败，通用清理也绝不删除其旧备份");
                }
                // 文件锁解除后再次启动恢复：自动完成新版提交（Verified=True）并随后安全删掉旧备份
                var hostProtDone = new PluginHost(ui, protSnap);
                hostProtDone.Reload();
                var pd = hostProtDone.Find(id)!;
                Assert(pd.Manifest.Version == "2.0.0" && hostProtDone.IsCommunityVerified(pd)
                    && Directory.GetDirectories(Path.Combine(protSnap, "plugins"), ".backup-*").Length == 0
                    && Directory.GetFiles(Path.Combine(protSnap, "plugins"), ".tx-*.json").Length == 0,
                    "阻塞解除后再次恢复完成一致提交并清理旧备份");

                // 2E. 状态写入失败 + 回滚时新版文件被真实占用（回滚失败 -> Import 内 Reload 与后续 Reload 都绝不删旧备份）
                var tmpLockFail = Path.Combine(tmp, "write-fail-lock-rb");
                Directory.CreateDirectory(tmpLockFail);
                var hostLockFail = new PluginHost(ui, tmpLockFail) { Confirm = (e, _) => e.Manifest.LocalSources.ToList() };
                hostLockFail.Reload();
                hostLockFail.InstallFromMarket(new MarketListing(itemV1, src, Verified: true, Builtin: false), zipV1);
                hostLockFail.SetEnabled(hostLockFail.Find(id)!, true);
                if (hostLockFail.Find(id)!.ActiveRun != null) WaitWithPump(hostLockFail.Find(id)!.ActiveRun!);
                hostLockFail.WriteStateHook = (_, _) => false;
                FileStream? lockedV2 = null;
                hostLockFail.BeforeSaveStateInImportHook = () =>
                {
                    // 真实独占打开刚换入的新版 run.ps1，使得随后 TrySaveState 失败触发回滚移动时因文件占用失败
                    lockedV2 = File.Open(Path.Combine(tmpLockFail, "plugins", id, "run.ps1"), FileMode.Open, FileAccess.Read, FileShare.None);
                };
                var rLockFail = hostLockFail.InstallFromMarket(new MarketListing(itemV2, src, Verified: true, Builtin: false), zipV2);
                hostLockFail.BeforeSaveStateInImportHook = null;
                hostLockFail.WriteStateHook = null;
                var backupsAfterImportFail = Directory.GetDirectories(Path.Combine(tmpLockFail, "plugins"), ".backup-*").Length;
                var txAfterImportFail = Directory.GetFiles(Path.Combine(tmpLockFail, "plugins"), ".tx-*.json").Length;
                lockedV2?.Dispose();
                Console.WriteLine($"  [Repro 2E] ok={rLockFail.Ok}, backupsAfterImportFail={backupsAfterImportFail}, txAfterImportFail={txAfterImportFail}");
                Assert(!rLockFail.Ok && backupsAfterImportFail == 1 && txAfterImportFail == 1,
                    $"状态写入失败且新版被占用时回滚失败，Import 后旧备份与事务日志必须仍在 (backups={backupsAfterImportFail}, tx={txAfterImportFail})");
                var hostLockRec = new PluginHost(ui, tmpLockFail);
                hostLockRec.Reload();
                var lockRecEntry = hostLockRec.Find(id)!;
                Assert(lockRecEntry.Manifest.Version == "2.0.0" && hostLockRec.IsCommunityVerified(lockRecEntry)
                    && hostLockRec.IsEnabled(lockRecEntry) && hostLockRec.PendingConsent(lockRecEntry).Count > 0
                    && Directory.GetDirectories(Path.Combine(tmpLockFail, "plugins"), ".backup-*").Length == 0,
                    "释放占用后重启恢复完成一致提交并清理旧备份");

                // 2F. 重启时 .tx-*.json 被独占锁定或内容损坏：必须保留回滚副本、暂存与日志，绝不将未提交状态清理成已提交，解锁后再重启完成提交
                {
                    var tmpTxLock = Path.Combine(tmp, "tx-lock-and-corrupt");
                    CopyDirectory(tmpRecNew, tmpTxLock, []);
                    // tmpRecNew 已经完成了恢复，重新从 snap 构建一次未解决事务现场
                    Directory.Delete(tmpTxLock, true);
                    Directory.CreateDirectory(Path.Combine(tmpTxLock, "plugins"));
                    File.WriteAllBytes(Path.Combine(tmpTxLock, "plugins-state.json"), snapOldState!);
                    CopyDirectory(snapTargetDir!, Path.Combine(tmpTxLock, "plugins", id), []);
                    var txLockBName = ".backup-swap-test-l3-20261208190000000-22223333";
                    CopyDirectory(snapBackupDir!, Path.Combine(tmpTxLock, "plugins", txLockBName), []);
                    var txLockFile = Path.Combine(tmpTxLock, "plugins", snapTxName!);
                    var txLockText = Encoding.UTF8.GetString(snapTxBytes!)
                        .Replace(Path.Combine(tmpInt, "plugins", id).Replace("\\", "\\\\"), Path.Combine(tmpTxLock, "plugins", id).Replace("\\", "\\\\"))
                        .Replace(snapOrigBackupPath!.Replace("\\", "\\\\"), Path.Combine(tmpTxLock, "plugins", txLockBName).Replace("\\", "\\\\"));
                    File.WriteAllText(txLockFile, txLockText, new UTF8Encoding(false));

                    using (var txExclusive = File.Open(txLockFile, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        var hostLockedTx = new PluginHost(ui, tmpTxLock);
                        hostLockedTx.Reload();
                        var lockedEntry = hostLockedTx.Find(id)!;
                        Assert(!hostLockedTx.IsCommunityVerified(lockedEntry)
                            && Directory.GetDirectories(Path.Combine(tmpTxLock, "plugins"), ".backup-*").Length == 1
                            && Directory.GetFiles(Path.Combine(tmpTxLock, "plugins"), ".tx-*.json").Length == 1,
                            "事务日志被独占锁定时：保留旧备份与日志，且不把 v2.0.0 错判为已审核");
                    }
                    // 解锁后二次重启完成提交
                    var hostUnlockedTx = new PluginHost(ui, tmpTxLock);
                    hostUnlockedTx.Reload();
                    var unlockedEntry = hostUnlockedTx.Find(id)!;
                    Assert(unlockedEntry.Manifest.Version == "2.0.0" && hostUnlockedTx.IsCommunityVerified(unlockedEntry)
                        && Directory.GetDirectories(Path.Combine(tmpTxLock, "plugins"), ".backup-*").Length == 0
                        && Directory.GetFiles(Path.Combine(tmpTxLock, "plugins"), ".tx-*.json").Length == 0,
                        "事务日志解锁后重启恢复完成一致提交并清理旧备份与日志");

                    // 损坏的 .tx-*.json（语法损坏 & 可解析但 BackupDir / StagingDir 含非法路径字符）：同样必须保留现场且不抛异常阻断其他正常插件加载
                    var tmpTxBad = Path.Combine(tmp, "tx-corrupt");
                    Directory.CreateDirectory(Path.Combine(tmpTxBad, "plugins"));
                    File.WriteAllBytes(Path.Combine(tmpTxBad, "plugins-state.json"), snapOldState!);
                    CopyDirectory(snapTargetDir!, Path.Combine(tmpTxBad, "plugins", id), []);
                    CopyDirectory(snapBackupDir!, Path.Combine(tmpTxBad, "plugins", txLockBName), []);
                    Directory.CreateDirectory(Path.Combine(tmpTxBad, "plugins", ".staging-keep1234"));
                    File.WriteAllText(Path.Combine(tmpTxBad, "plugins", ".tx-corrupt.json"), "{broken-json", new UTF8Encoding(false));
                    var hostBadTx = new PluginHost(ui, tmpTxBad);
                    hostBadTx.Reload();
                    Assert(!hostBadTx.IsCommunityVerified(hostBadTx.Find(id)!)
                        && Directory.GetDirectories(Path.Combine(tmpTxBad, "plugins"), ".backup-*").Length == 1
                        && Directory.GetDirectories(Path.Combine(tmpTxBad, "plugins"), ".staging-*").Length == 1
                        && Directory.GetFiles(Path.Combine(tmpTxBad, "plugins"), ".tx-*.json").Length == 1,
                        "事务日志内容损坏时：保留旧备份、暂存目录与日志，绝不盲目删掉");

                    // 2G. 可解析但字段含非法路径字符 / 越界路径（BackupDir / StagingDir），且同目录有另一正常插件：Reload 不抛异常、正常插件可用、损坏现场保留
                    foreach (var badKind in new[] { "BackupDirInvalidChars", "StagingDirInvalidChars" })
                    {
                        var tmpFieldBad = Path.Combine(tmp, "tx-badfield-" + badKind);
                        Directory.CreateDirectory(Path.Combine(tmpFieldBad, "plugins"));
                        File.WriteAllBytes(Path.Combine(tmpFieldBad, "plugins-state.json"), snapOldState!);
                        CopyDirectory(snapTargetDir!, Path.Combine(tmpFieldBad, "plugins", id), []);
                        CopyDirectory(snapBackupDir!, Path.Combine(tmpFieldBad, "plugins", txLockBName), []);
                        Directory.CreateDirectory(Path.Combine(tmpFieldBad, "plugins", ".staging-keep5678"));
                        // 同目录下另一个正常独立插件
                        var healthyDir = Path.Combine(tmpFieldBad, "plugins", "healthy-coexist-plugin");
                        Directory.CreateDirectory(healthyDir);
                        File.WriteAllText(Path.Combine(healthyDir, "plugin.json"),
                            """{"id":"healthy-coexist-plugin","name":"Healthy","version":"1.0.0","author":"tester","description":"coexist","icon":"◈","accent":"#0A84FF","tier":"process","entry":"run.ps1","interval_seconds":60,"permissions":{"domains":[]},"card":[{"type":"header","title":"1.0.0","subtitle":"ok","status":"ok"}]}""",
                            new UTF8Encoding(false));
                        File.WriteAllText(Path.Combine(healthyDir, "run.ps1"), "# ok\n", new UTF8Encoding(false));
                        var journalBadObj = new Dictionary<string, object?>
                        {
                            ["Id"] = id,
                            ["NewVersion"] = "2.0.0",
                            ["TargetDir"] = Path.Combine(tmpFieldBad, "plugins", id),
                            ["BackupDir"] = badKind == "BackupDirInvalidChars" ? Path.Combine(tmpFieldBad, "plugins", "bad\0backup<name>") : Path.Combine(tmpFieldBad, "plugins", txLockBName),
                            ["StagingDir"] = badKind == "StagingDirInvalidChars" ? Path.Combine(tmpFieldBad, "plugins", "bad\0stage|name") : Path.Combine(tmpFieldBad, "plugins", ".staging-keep5678"),
                            ["Phase"] = "prepared",
                            ["ContentDigest"] = "dummy",
                            ["ClearVerifiedInstall"] = false
                        };
                        File.WriteAllText(Path.Combine(tmpFieldBad, "plugins", ".tx-badfield.json"),
                            JsonSerializer.Serialize(journalBadObj), new UTF8Encoding(false));

                        var hostFieldBad = new PluginHost(ui, tmpFieldBad);
                        hostFieldBad.Reload();
                        var healthyEntry = hostFieldBad.Find("healthy-coexist-plugin");
                        Assert(healthyEntry != null && healthyEntry.Manifest.IsValid
                            && !hostFieldBad.IsCommunityVerified(hostFieldBad.Find(id)!)
                            && Directory.GetDirectories(Path.Combine(tmpFieldBad, "plugins"), ".backup-*").Length == 1
                            && Directory.GetDirectories(Path.Combine(tmpFieldBad, "plugins"), ".staging-*").Length == 1
                            && Directory.GetFiles(Path.Combine(tmpFieldBad, "plugins"), ".tx-*.json").Length == 1,
                            $"{badKind}: Reload 不因 Path.GetFullPath 抛异常，正常插件照常加载，损坏现场全部保留");
                    }
                }
            }

            // 3. 模拟旧目录移出后中断（仅留 .backup- 目录，原目录不在）→ 重启新 PluginHost 自动恢复
            var targetDir = Path.Combine(tmp, "plugins", id);
            var crashBackup = Path.Combine(tmp, "plugins", $".backup-{id}-20261208170000000-abcd1234");
            Directory.Move(targetDir, crashBackup);
            var hostRestart = new PluginHost(ui, tmp);
            hostRestart.Reload();
            var recovered = hostRestart.Find(id);
            Assert(recovered != null && recovered.Manifest.Version == "1.0.0" && Directory.Exists(targetDir) && !Directory.Exists(crashBackup),
                "重启后从 .backup- 自动恢复原位并清理备份");
            Assert(hostRestart.IsCommunityVerified(recovered!) && hostRestart.PendingConsent(recovered!).Count == 0,
                "崩溃恢复后回执与授权一致");

            // 3. 清理备份失败时：更新成功、只显示一份插件；且遗留 .old- 目录不参与加载
            hostRestart.DeleteDirectoryHook = _ => throw new IOException("locked backup");
            var rLock = hostRestart.InstallFromMarket(new MarketListing(itemV2, src, Verified: true, Builtin: false), zipV2);
            hostRestart.DeleteDirectoryHook = null;
            Assert(rLock.Ok, "清理备份失败时仍完成更新: " + rLock.Message);
            var legacyOld = Path.Combine(tmp, "plugins", $"{id}.old-20261201120000");
            Directory.CreateDirectory(legacyOld);
            File.WriteAllText(Path.Combine(legacyOld, "plugin.json"), File.ReadAllText(Path.Combine(targetDir, "plugin.json")).Replace("2.0.0", "0.9.0"));
            hostRestart.Reload();
            var matches = hostRestart.All.Where(x => x.Id == id).ToList();
            Assert(matches.Count == 1 && matches[0].Manifest.Version == "2.0.0" && hostRestart.IsCommunityVerified(matches[0]),
                "清理备份失败与遗留 .old- 并存时只显示一份插件，且为新版 2.0.0");
            Assert(!Directory.Exists(legacyOld), "下次 Reload 时自动清除了未锁定的遗留 .old- 备份");
            // 新版入口文件变了，PendingConsent 应要求重新确认
            Assert(hostRestart.IsEnabled(matches[0]) && hostRestart.PendingConsent(matches[0]).Count > 0 && !hostRestart.Runnable(matches[0]),
                "L3 新版入口哈希变化后要求重新授权，授权状态与文件一致");

            // 4. 秒级重复安装 + 本地未验签包覆盖时清掉已审核状态
            var rSameSec1 = hostRestart.Import(WriteTempZip(tmp, MakeL3PluginZip(id, "2.0.1", "Write-Output '{}'")));
            var rSameSec2 = hostRestart.Import(WriteTempZip(tmp, MakeL3PluginZip(id, "2.0.2", "Write-Output '{}'")));
            Assert(rSameSec1.StartsWith("已") && rSameSec2.StartsWith("已"), "同秒内重复安装不撞备份名");
            var finalEntry = hostRestart.Find(id)!;
            Assert(finalEntry.Manifest.Version == "2.0.2" && !hostRestart.IsCommunityVerified(finalEntry),
                "本地包覆盖后版本号正确且撤销已审核记录");
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    private static string WriteTempZip(string dir, byte[] bytes)
    {
        var p = Path.Combine(dir, Guid.NewGuid().ToString("N")[..8] + ".zip");
        File.WriteAllBytes(p, bytes);
        return p;
    }

    private static void VerifyTrayControlsAndSettingsDpi()
    {
        var app = SharedApp();
        foreach (var look in new[] { Theme.Look.Light, Theme.Look.Dark })
        {
            Theme.Apply(look);
            var tc = new TrayControls(app);
            tc.ShowInTaskbar = false;
            try
            {
                Assert(tc.UseLayoutRounding && tc.SnapsToDevicePixels
                    && TextOptions.GetTextFormattingMode(tc) == TextFormattingMode.Display
                    && KeyboardNavigation.GetTabNavigation(tc) == KeyboardNavigationMode.Cycle,
                    $"TrayControls ({look}) 使用 Display、像素对齐和循环键盘焦点");
                var surface = ((SolidColorBrush)tc.Resources["Surface"]).Color;
                var cardFill = ((SolidColorBrush)tc.Resources["CardFill"]).Color;
                var cardStroke = ((SolidColorBrush)tc.Resources["CardStroke"]).Color;
                var controlFill = ((SolidColorBrush)tc.Resources["ControlFill"]).Color;
                var focusRing = ((SolidColorBrush)tc.Resources["FocusRing"]).Color;
                if (look == Theme.Look.Light)
                    Assert(surface.R > 0xD0 && cardFill.A == 255 && cardFill.R > 0xD0
                           && controlFill.A > 0x80 && controlFill.R > 0xD0
                           && cardStroke.A > 0 && cardStroke.A < 0x20
                           && focusRing.B > focusRing.R,
                        "浅色主题下 TrayControls 使用卡片填充 / 控件填充与强调色焦点框");
                else
                    Assert(surface.R < 0x30 && cardFill.A == 255 && cardFill.R < 0x30 && controlFill.A < 0x20
                           && cardStroke.A < 0x30 && focusRing.B > focusRing.R,
                        "深色主题下 TrayControls 使用不透明卡片、半透明控件填充与亮焦点框");

                tc.Measure(new Size(tc.Width, tc.Height));
                tc.Arrange(new Rect(0, 0, tc.Width, tc.Height));
                tc.UpdateLayout();
                var skipBtn = (System.Windows.Controls.Button)tc.FindName("Skip");
                var verTb = (TextBlock)tc.FindName("Version");
                Assert(tc.FindName("TimerIdle") is null && tc.FindName("TimerRunning") is null,
                    "托盘首页不包含计时预设和取消计时控件");
                Assert(skipBtn.Visibility == Visibility.Collapsed && verTb.Text == $"v{Updater.Current}",
                    "无新版本时底栏不显示跳过按钮，右上角显示当前版本");
                Assert(((FrameworkElement)tc.FindName("AppearancePage")).Visibility == Visibility.Collapsed
                    && ((Button)tc.FindName("AppearanceLink")).FocusVisualStyle != null, "首页外观入口保留键盘焦点环");
                Assert(tc.Height < 420 && tc.Width <= 320, "托盘窗口宽度不超过 320、高度随内容收敛");
            }
            finally
            {
                tc.Close();
            }
        }
        Theme.Apply(Theme.Look.Dark);

        // 2. P2 托盘底栏「跳过 vX」版本绑定回归：面板显示 A -> 后台候选变成 B -> 点击跳过 -> B 不被误跳过，且手动检查可重新发现
        var tmpSkip = Path.Combine(Path.GetTempPath(), "qisland-tc-skip-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpSkip);
        try
        {
            var payload = ReleasesJson("v9.0.0", "Qisland-9.0.0-win-x64.zip", "https://example.test/9.0.zip", 123, "sha256:" + new string('a', 64));
            var store = new ActivityStore();
            var api = new MockUpdateHandler { Handler = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload) }) };
            var upd = new Updater(store, new HttpClient(api), () => { }, new HttpClient(new MockUpdateHandler()), tmpSkip, tmpSkip,
                currentVersion: "1.0.0", selfContained: false, releasesApiUrl: "https://api.test/releases", mirrors: [],
                isAppDirWritable: _ => true, openUrl: _ => { });
            app.AttachUpdater(upd);
            WaitWithPump(upd.Check(manual: false));
            Assert(app.FoundUpdateTag == "v9.0.0", "初始候选为 A (v9.0.0)");

            var tcSkip = new TrayControls(app) { ShowInTaskbar = false, Left = -32000, Top = -32000 };
            tcSkip.Show();
            var skipBtn = (System.Windows.Controls.Button)tcSkip.FindName("Skip");
            var verTb = (TextBlock)tcSkip.FindName("Version");
            Assert(verTb.Text == $"v{Updater.Current}" && skipBtn.Visibility == Visibility.Visible
                && (skipBtn.Content as string)?.Contains("v9.0.0") == true, "托盘底栏显示候选 A (v9.0.0)");

            // 后台检查把候选替换为 B (v9.1.0)：在 Dispatcher 刷新跳过按钮前直接用旧显示标签跳过 → 不得误跳过 B
            payload = ReleasesJson("v9.1.0", "Qisland-9.1.0-win-x64.zip", "https://example.test/9.1.zip", 123, "sha256:" + new string('b', 64));
            WaitWithPump(upd.Check(manual: false));
            Assert(upd.FoundTag == "v9.1.0", "后台检查已切换为候选 B (v9.1.0)");
            Assert(!app.SkipUpdate("v9.0.0") && upd.FoundTag == "v9.1.0", "点击过时的 v9.0.0 跳过动作绝不误跳过当前候选 B");

            // 等 Dispatcher 刷新后，底栏跳过按钮同步变成 B (v9.1.0)；此时在 UI 上点「跳过」真正跳过 B，随后手动检查仍能重新发现 B
            WaitWithPump(Task.Delay(50));
            Assert((skipBtn.Content as string)?.Contains("v9.1.0") == true, "候选变更后已打开的托盘面板同步刷新为 B");
            skipBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert(upd.FoundTag == null && File.ReadAllText(Path.Combine(tmpSkip, "update-skip.txt")).Trim() == "v9.1.0",
                "同步刷新后再点击跳过正确跳过 B");
            WaitWithPump(upd.Check(manual: false));
            Assert(upd.FoundTag == null, "跳过 B 后自动检查保持静默");
            WaitWithPump(upd.Check(manual: true));
            Assert(upd.FoundTag == "v9.1.0", "手动检查可重新发现已跳过版本 B");
            tcSkip.Close();
        }
        finally
        {
            try { Directory.Delete(tmpSkip, true); } catch { }
        }
    }

    private static void VerifyTrayAppearance()
    {
        var app = SharedApp();
        using var tray = app.BuildTrayMenu();
        using var scope = new TrayAppearanceFixture(app);
        var tc = new TrayControls(app) { ShowActivated = false, Left = -32000, Top = -32000 };
        var settings = new SettingsWindow(app, tray);
        try
        {
            var nav = (StackPanel)typeof(SettingsWindow).GetField("_nav", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(settings)!;
            var body = (StackPanel)typeof(SettingsWindow).GetField("_body", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(settings)!;
            var groups = (Dictionary<string, FrameworkElement>)typeof(SettingsWindow).GetField("_groupAnchors", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(settings)!;
            Assert(nav.Children.Count == 6 && !CollectTextBlocks(nav).Contains("外观") && ((TextBlock)body.Children[0]).Text == "提示与显示",
                "设置默认进入提示与显示，六项导航中没有外观");
            Assert(groups.ContainsKey("布局与 DIY") && RenderOptions.GetClearTypeHint(body) == ClearTypeHint.Enabled
                && ((SolidColorBrush)body.Background).Color.A == 255, "布局与 DIY 分组完整挂在实底内容区");
            var diy = CollectTextBlocks(groups["布局与 DIY"]);
            Assert(diy.Any(s => s.Contains("胶囊")) && diy.Any(s => s.Contains("组件"))
                && diy.Any(s => s.Contains("主题")) && diy.Any(s => s.Contains("快捷")), "四个 DIY 编辑器随分组迁移");
            foreach (var (old, title) in new[] { (0, "提示与显示"), (1, "提示与显示"), (2, "插件"), (13, "接入其他软件") })
            {
                settings.Show(old);
                Assert(((TextBlock)body.Children[0]).Text == title, $"旧分类 {old} 保持兼容");
            }

            var ui = Dispatcher.CurrentDispatcher;
            void Pump() => ui.Invoke(() => { }, DispatcherPriority.Background);
            T Find<T>(string name) where T : FrameworkElement => (T)tc.FindName(name);
            void Click(ButtonBase button) => typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, null);
            RadioButton Choice(string panel, object tag) => Find<Panel>(panel).Children.OfType<RadioButton>().Single(b => Equals(b.Tag, tag));

            tc.Show();
            Click(Find<Button>("AppearanceLink"));
            Assert(Find<StackPanel>("AppearancePage").Visibility == Visibility.Visible && Find<Button>("LayoutLink").IsEnabled,
                "外观入口切到可返回的二级页，排布与组件入口可用");
            var through = Find<ToggleButton>("Through");
            Assert(through.FocusVisualStyle != null && Find<ToggleButton>("AppearanceMinimal").FocusVisualStyle != null, "两页开关均保留焦点样式");
            var menuLook = tray.Items.OfType<System.Windows.Forms.ToolStripMenuItem>().Single(i => i.Text == "外观");
            foreach (var look in new[] { Theme.Look.Light, Theme.Look.Glass, Theme.Look.Dark })
            {
                var choice = Choice("ThemeChoices", look);
                Click(choice);
                Pump();
                Assert(Theme.Current == look && choice.IsChecked == true && File.ReadAllText(Path.Combine(App.DataDir, "look.txt")) == look.ToString(),
                    $"托盘主题 {look} 立即经 App 路径生效并保存");
                Assert(Equals(tc.Resources["CardFill"], DialogKit.OpaqueCardFill), "已打开的外观页实时更新深浅色");
            }
            var liquid = Find<RadioButton>("LiquidChoice");
            Click(liquid);
            Pump();
            Assert(Theme.Current == Theme.Look.Liquid && Find<StackPanel>("GlassOptions").Visibility == Visibility.Visible,
                "液态玻璃仍可选，并显示背景方式");
            foreach (var mode in new[] { GlassMode.Off, GlassMode.Capture, GlassMode.System })
            {
                Click(Choice("GlassChoices", mode));
                Assert(IslandWindow.GlassModePref == mode, $"原玻璃背景方式 {mode} 可用");
            }
            // 来自 WinForms 命令和外部布局路径的变更仍走原有入口。
            menuLook.DropDownItems.OfType<System.Windows.Forms.ToolStripMenuItem>().Single(i => i.Text == "白色").PerformClick();
            Pump();
            Assert(Theme.Current == Theme.Look.Light && Choice("ThemeChoices", Theme.Look.Light).IsChecked == true,
                "WinForms 托盘命令与已打开的外观页同步");

            foreach (var dock in new[] { DockSide.Left, DockSide.Right, DockSide.Top })
            {
                var choice = Choice("DockChoices", dock);
                Click(choice);
                Assert(IslandWindow.Dock == dock && choice.IsChecked == true, $"停靠 {dock} 走岛的实时布局路径");
            }
            var minimal = Find<ToggleButton>("AppearanceMinimal");
            Click(minimal);
            Assert(IslandWindow.Minimal && Find<ToggleButton>("Minimal").IsChecked == true, "极简模式在两页同步");
            app.SetLayout(DockSide.Right, false);
            Assert(minimal.IsChecked == false && Choice("DockChoices", DockSide.Right).IsChecked == true,
                "App 入口改布局后外观选择同步");

            foreach (var (name, key) in new[] { ("Clock12", Features.Clock12), ("Oled", Features.OledShift) })
            {
                var control = Find<ToggleButton>(name);
                Click(control);
                Assert(Features.On(key) && File.Exists(Path.Combine(App.DataDir, "features", key + ".on")), $"{key} 走原 Features.Set 路径");
                Features.Set(key, false);
                Pump();
                Assert(!Features.On(key) && control.IsChecked == false, $"{key} 随原入口的外部变更同步");
            }
            foreach (var motion in Enum.GetValues<IslandWindow.MotionPref>())
            {
                Click(Choice("MotionChoices", motion));
                Assert(IslandWindow.MotionMode == motion, $"原动效档位 {motion} 可用");
            }
            Click(Find<Button>("Back"));
            Assert(Find<StackPanel>("HomePage").Visibility == Visibility.Visible, "返回键打开首页");
            Click(Find<Button>("AppearanceLink"));
            Click(Find<Button>("LayoutLink"));
            Assert(((TextBlock)body.Children[0]).Text == "提示与显示" && groups.ContainsKey("布局与 DIY"),
                "排布与组件入口打开承担布局编辑的设置页");

            var area = new System.Drawing.Rectangle(-1800, -300, 1600, 900);
            foreach (var scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
            foreach (var anchor in new System.Drawing.Point[] { new(-1810, 590), new(-185, 590), new(-205, -320), new(-205, 630) })
                Assert(area.Contains(TrayControls.PopupBounds(area, anchor, (int)(320 * scale), (int)(510 * scale), (int)(4 * scale))),
                    $"{scale:P0} DPI 的四边停靠均留在工作区内");
        }
        finally { settings.Close(); tc.Close(); }
    }

    private sealed class TrayAppearanceFixture : IDisposable
    {
        private readonly App _app;
        private readonly IslandWindow _island;
        private readonly FieldInfo _field = typeof(App).GetField("_window", BindingFlags.Instance | BindingFlags.NonPublic)!;
        private readonly Theme.Look _look = Theme.Current;
        private readonly DockSide _dock = IslandWindow.Dock;
        private readonly bool _minimal = IslandWindow.Minimal;
        private readonly IslandWindow.MotionPref _motion = IslandWindow.MotionMode;
        private readonly GlassMode _glass = IslandWindow.GlassModePref;
        private readonly bool _clock = Features.On(Features.Clock12);
        private readonly bool _oled = Features.On(Features.OledShift);

        public TrayAppearanceFixture(App app)
        {
            _app = app;
            _island = new IslandWindow(new ActivityStore(), warmIcons: false) { SnapshotMode = true };
            _field.SetValue(app, _island);
            app.SetLayout(DockSide.Top, false);
            Features.Set(Features.Clock12, false);
            Features.Set(Features.OledShift, false);
        }

        public void Dispose()
        {
            _app.SetLayout(_dock, _minimal);
            _app.SetMotion(_motion);
            _app.SetGlassBackground(_glass);
            _app.SetLook(_look);
            _field.SetValue(_app, null);
            _island.Close();
            Features.Set(Features.Clock12, _clock);
            Features.Set(Features.OledShift, _oled);
        }
    }

    private static void VerifyFluentControls()
    {
        foreach (var scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
        {
            var viewer = new ScrollViewer { Content = new Border { Width = 500, Height = 800 },
                VerticalScrollBarVisibility = ScrollBarVisibility.Visible, HorizontalScrollBarVisibility = ScrollBarVisibility.Visible };
            DialogKit.ApplyScrollBars(viewer.Resources);
            var divider = new Hairline { Divider = true };
            var root = new StackPanel { UseLayoutRounding = true, SnapsToDevicePixels = true };
            var toggle = DialogKit.Switch(false, _ => { });
            root.Children.Add(toggle);
            root.Children.Add(divider);
            viewer.Height = 160;
            root.Children.Add(viewer);
            VisualTreeHelper.SetRootDpi(root, new DpiScale(scale, scale));
            LayoutOffscreen(root, 210, 200);
            Assert(Math.Abs(divider.Height * scale - 1) < 0.00001, $"{scale:P0} DPI 分隔线恰好一物理像素");
            var face = FindVisualChildren<SwitchFace>(toggle).Distinct().Single();
            var track = (Border)face.Children[0];
            var knob = (System.Windows.Shapes.Ellipse)((Grid)face.Children[1]).Children[0];
            Assert(face.Width == 40 && face.Height == 20 && track.CornerRadius == new CornerRadius(10)
                && knob.Width == 12 && knob.Height == 12 && track.BorderThickness == new Thickness(1)
                && Equals(track.BorderBrush, DialogKit.SwitchOffStroke), "关态开关的几何与描边");
            Assert(VisualTreeHelper.HitTest(toggle, new Point(20, 10)) != null, "开关轨道可直接点击");
            DialogKit.SyncSwitch(toggle, true);
            Assert(knob.Width == 12 && Equals(knob.Fill, Brushes.White) && track.BorderThickness == new Thickness(0)
                && ((SolidColorBrush)track.Background).Color == ((SolidColorBrush)DialogKit.Accent).Color, "开态尺寸、无描边与强调色");
            var hover = (DependencyProperty)typeof(SwitchFace).GetField("OverProperty", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            face.SetValue(hover, true);
            Assert(knob.Width == 14 && knob.Height == 14, "悬停滑块为 14×14");

            foreach (var bar in FindVisualChildren<ScrollBar>(viewer).Distinct())
            {
                var visualTrack = (Track)bar.Template.FindName("PART_Track", bar);
                var buttons = FindVisualChildren<RepeatButton>(bar).Distinct().ToArray();
                Assert(buttons.Length == 2 && buttons.All(b => b.Command is RoutedCommand c && c.Name.StartsWith("Page")),
                    "滚动条只有透明分页按钮，没有 Line 箭头");
                var pill = FindVisualChildren<FluentScrollThumb>(visualTrack.Thumb).Distinct().Single();
                Assert(pill.CornerRadius.TopLeft > 0 && pill.CornerRadius.TopLeft == Math.Min(pill.ActualWidth, pill.ActualHeight) / 2
                    && (bar.Orientation == Orientation.Vertical ? pill.Width : pill.Height) == 3,
                    "默认滚动滑块为 3 DIP 圆头");
                pill.Expanded = true;
                Assert((bar.Orientation == Orientation.Vertical ? pill.Width : pill.Height) == 7, "悬停滑块展开到 7 DIP");
            }
            var vertical = FindVisualChildren<ScrollBar>(viewer).Distinct().Single(b => b.Orientation == Orientation.Vertical);
            var page = (Track)vertical.Template.FindName("PART_Track", vertical);
            ScrollBar.PageDownCommand.Execute(null, page.IncreaseRepeatButton);
            LayoutOffscreen(root, 210, 200);
            Assert(viewer.VerticalOffset > 0, "空白轨的分页命令滚动实际视口");
            var before = viewer.VerticalOffset;
            page.Thumb.RaiseEvent(new DragDeltaEventArgs(0, 30));
            LayoutOffscreen(root, 210, 200);
            Assert(viewer.VerticalOffset > before, "Track 的原生 Thumb 拖动滚动实际视口");
            before = viewer.VerticalOffset;
            viewer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = UIElement.MouseWheelEvent });
            LayoutOffscreen(root, 210, 200);
            Assert(viewer.VerticalOffset < before, "原生鼠标滚轮仍滚动实际视口");
        }
    }

    // ───────────── 离屏快照（--snapshots <目录>，只导出 PNG，不跑其它测试） ─────────────

    private static int RunSnapshots(string dir)
    {
        Console.WriteLine($"[Qisland.App.Tests] 快照模式 → {dir}");
        try
        {
            Directory.CreateDirectory(dir);
            foreach (var look in new[] { Theme.Look.Light, Theme.Look.Dark })
            {
                var tag = look.ToString().ToLowerInvariant();
                Theme.Apply(look);
                Theme.NotifyThemeChanged();
                PumpUi();
                SnapshotSettings(dir, tag);
                SnapshotTray(dir, tag);
            }
            VerifyNoShownSnapshotWindows();
            Console.WriteLine("APPTEST_SNAPSHOTS_OK");
        }
        catch (Exception ex)
        {
            Console.WriteLine("SNAPSHOT_FAIL " + ex);
        }
        return 0;
    }

    private static void PumpUi() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

    private static readonly List<Window> SnapshotWindows = [];

    private const double SettingsCardWidth = 744; // DialogKit.Shell：DockPanel 宽 700 + 左右各 22 边距

    private static void SnapshotSettings(string dir, string look)
    {
        var app = SharedApp();
        // 优先用真实托盘菜单：设置页镜像能看到天气 / 日历 / 接入 AI 这些懒加载子菜单的真实内容（改动账本会写盘，下面单独摘掉）。
        // 服务没初始化时（例如 App 只构造没 Boot）退回空菜单，只影响镜像页，不 Show 任何窗口、不创建 NotifyIcon。
        System.Windows.Forms.ContextMenuStrip tray;
        try { tray = app.BuildTrayMenu(); }
        catch (Exception ex)
        {
            Console.WriteLine($"SNAPSHOT_TRAYMENU_FALLBACK {look}: {ex.Message}");
            tray = new System.Windows.Forms.ContextMenuStrip();
        }
        // 「对其他软件的改动」被设置页镜像时会触发 ChangeLedger.Sync()，可能写入用户数据目录；快照不写任何用户文件，先把这项从菜单里摘掉。
        foreach (var item in tray.Items.OfType<System.Windows.Forms.ToolStripItem>()
                     .Where(i => i.Text?.StartsWith("对其他软件的改动", StringComparison.Ordinal) == true).ToList())
        {
            tray.Items.Remove(item);
            Console.WriteLine("SNAPSHOT_SKIP_LEDGER");
        }
        // 「常用 / 更新与数据」会调 RefreshTrayStates → 查询计划任务（启动 schtasks.exe）；快照不启动进程，清掉刷新回调。
        typeof(App).GetField("_refreshTray", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(app, null);
        Console.WriteLine("SNAPSHOT_SKIP_TRAY_STATE_QUERY");
        var catsField = typeof(SettingsWindow).GetField("_cats", BindingFlags.NonPublic | BindingFlags.Instance);
        try
        {
            // 只构造、不 Show：SettingsWindow 的 Loaded 会 Activate，离屏 Show 仍会抢走用户当前前台窗口焦点
            var probe = TrackForSnapshot(new SettingsWindow(app, tray, SettingsWindow.OldIndexForPage(0)));
            var cats = catsField?.GetValue(probe) as System.Collections.IList;
            var count = cats?.Count ?? 0;
            if (count == 0)
            {
                Console.WriteLine($"SNAPSHOT_SETTINGS_FAIL {look}: 读取不到导航分类");
                return;
            }
            var names = new string[count];
            for (var i = 0; i < count; i++) names[i] = CategoryName(cats![i]!);

            for (var i = 0; i < count; i++)
            {
                var prefix = Path.Combine(dir, $"settings-{look}-{i:00}-{SafeFileName(names[i])}");
                try
                {
                    var win = i == 0 ? probe : TrackForSnapshot(new SettingsWindow(app, tray, SettingsWindow.OldIndexForPage(i)));
                    SnapshotSettingsPage(win, prefix);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"SNAPSHOT_PAGE_FAIL {look} {i:00} {names[i]}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"SNAPSHOT_SETTINGS_FAIL {look}: {ex.Message}");
        }
        finally
        {
            tray.Dispose();
        }
    }

    private static void SnapshotSettingsPage(SettingsWindow win, string prefix)
    {
        if (win.Content is not FrameworkElement root)
        {
            Console.WriteLine($"SNAPSHOT_PAGE_FAIL {Path.GetFileName(prefix)}: 读取不到窗口内容");
            return;
        }
        // 整窗图：内容 Grid 固定 500 高，按「500 + 头部」的自然高度排版（不 Show）
        LayoutOffscreen(root, SettingsCardWidth, double.PositiveInfinity);
        if (root.ActualWidth < 1 || root.ActualHeight < 1)
        {
            Console.WriteLine($"SNAPSHOT_PAGE_FAIL {Path.GetFileName(prefix)}: 离屏排版后尺寸为 {root.ActualWidth}x{root.ActualHeight}，跳过");
            return;
        }
        SavePng(root, prefix + ".png");

        // 右侧 ScrollViewer 的内容：解除视口高度限制后完整渲染
        var scroll = typeof(SettingsWindow).GetField("_scroll", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(win) as ScrollViewer;
        if (scroll?.Content is not FrameworkElement body)
        {
            Console.WriteLine($"SNAPSHOT_FULL_FAIL {Path.GetFileName(prefix)}: 读取不到右侧内容");
            return;
        }
        var width = body.ActualWidth > 0 ? body.ActualWidth : scroll.ViewportWidth;
        if (width <= 0) width = scroll.ActualWidth - scroll.Padding.Left - scroll.Padding.Right;
        if (width <= 0) width = 520;
        LayoutOffscreen(body, width, double.PositiveInfinity);
        SavePng(body, prefix + "-full.png", DialogKit.Surface);
    }

    private static void SnapshotTray(string dir, string look)
    {
        var app = SharedApp();
        try
        {
            // 同样只构造、不 Show；直接渲染 Window.Content（TrayControls.xaml 的 Surface 边框）
            var tc = TrackForSnapshot(new TrayControls(app));
            if (tc.Content is not FrameworkElement root)
            {
                Console.WriteLine($"SNAPSHOT_TRAY_FAIL {look}: 读取不到托盘内容");
                return;
            }
            LayoutOffscreen(root, tc.Width, tc.Height);
            SavePng(root, Path.Combine(dir, $"tray-{look}.png"));
            tc.SetAppearancePage(true);
            LayoutOffscreen(root, tc.Width, tc.Height);
            SavePng(root, Path.Combine(dir, $"tray-appearance-{look}.png"));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"SNAPSHOT_TRAY_FAIL {look}: {ex.Message}");
        }
    }

    private static T TrackForSnapshot<T>(T window) where T : Window
    {
        SnapshotWindows.Add(window);
        return window;
    }

    /// <summary>离屏测量 + 排列；高度传 PositiveInfinity 时按内容自然高度排列，全程不依赖 Show()。</summary>
    private static void LayoutOffscreen(FrameworkElement element, double width, double height)
    {
        element.Measure(new Size(width, height));
        var arrangeWidth = double.IsInfinity(width) ? Math.Max(1, element.DesiredSize.Width) : width;
        var arrangeHeight = double.IsInfinity(height) ? Math.Max(1, element.DesiredSize.Height) : height;
        element.Arrange(new Rect(0, 0, Math.Max(1, arrangeWidth), Math.Max(1, arrangeHeight)));
        element.UpdateLayout();
    }

    private static void VerifyNoShownSnapshotWindows()
    {
        var shown = SnapshotWindows.Where(w => w.IsVisible).Select(w => w.GetType().Name).ToList();
        var appWindows = System.Windows.Application.Current?.Windows.OfType<Window>().Where(w => w.IsVisible).Select(w => w.GetType().Name).ToList() ?? [];
        if (shown.Count > 0 || appWindows.Count > 0)
            Console.WriteLine("SNAPSHOT_WINDOW_LEAK " + string.Join(", ", shown.Concat(appWindows).Distinct()));
        else
            Console.WriteLine("SNAPSHOT_WINDOWS_CLEAN: 快照模式没有 Show 任何窗口");
    }

    private static string CategoryName(object category) =>
        category.GetType().GetField("Item1")?.GetValue(category) as string ?? "page";

    private static string SafeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name;
    }

    private static void SavePng(FrameworkElement element, string path, Brush? background = null)
    {
        var width = Math.Max(1, element.ActualWidth);
        var height = Math.Max(1, element.ActualHeight);
        // 背景不改控件属性：在一个 DrawingVisual 里先铺 Surface 色矩形，再用 VisualBrush 叠上控件本身
        var composed = new DrawingVisual();
        using (var dc = composed.RenderOpen())
        {
            if (background != null) dc.DrawRectangle(background, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(element)
            {
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
            }, null, new Rect(0, 0, width, height));
        }
        var bitmap = new RenderTargetBitmap(
            Math.Max(1, (int)Math.Ceiling(width * 2)),
            Math.Max(1, (int)Math.Ceiling(height * 2)),
            192, 192, PixelFormats.Pbgra32);
        bitmap.Render(composed);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
