using System.Buffers.Binary;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Qisland.App;
using Qisland.Core;

namespace Qisland.App.Tests;

internal static class Task531Tests
{
    private static void Assert(bool cond, string msg)
    {
        if (!cond) throw new InvalidOperationException("Task531 Assertion failed: " + msg);
    }

    private static void Pump(int ms = 2)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    public static int RunAll()
    {
        var tests = new (string Name, Action Body)[]
        {
            ("PerfGuard low-memory injection, staged recovery and JSON metrics", PerfGuardLowMemory),
            ("IslandWindow deferred memory cleanup while expanded", DeferredMemoryCleanup),
            ("IslandWindow close unregisters ImageTaskStatsProvider", CloseUnregistersStatsProvider),
            ("Clipboard bitmap precheck (DIB/PNG/non-seekable/unprecheckable)", ClipboardPrecheck),
            ("CopyBackImage discards stale result after ClearClips without decoding", CopyBackImageDiscardsStale),
            ("CopyBackImage discards stale result after newer copy action without decoding", CopyBackImageDiscardsAfterNewerCopy),
            ("WindowsPortableStartupEnv distinguishes missing file from read errors", RealStartupEnvReadErrors),
            ("MediaWatcher dispose releases timer/handlers and IslandWindow disposes media", MediaWatcherDispose),
            ("Strict hide clears stale OSD compact state", StrictHideClearsOsd),
            ("Notification wake stays visible for its window then re-hides", NotificationWakeWindow),
            ("Clipboard low-memory discard removes in-flight and pending entries and allows retry/copyback", ClipboardLowMemoryDiscardAndRetry),
            ("Clipboard clear invalidates pending debounce, keeps new events, dedupe and in-flight discard", ClipboardClearCancelsDebounceAndInFlight),
            ("Strict/edge/volume/manual/hide-list/hotkey wake invalidation and priorities", StrictWakeInvalidationAndPriorities),
            ("MediaWatcher cover bounded stream reader (8 MiB)", MediaCoverBoundedRead),
            ("IslandWindow auto-hide scenes, dwell reset and strict wake suppression", IslandAutoHideAndStrictMode),
            ("AutoHide consecutive updates persist without stale closure", ConsecutiveAutoHideUpdates),
        };

        var passed = 0;
        var failed = 0;
        foreach (var (name, body) in tests)
        {
            Console.WriteLine($"--> {name}");
            try { body(); passed++; Console.WriteLine($"PASS  {name}"); }
            catch (Exception ex) { failed++; Console.WriteLine($"FAIL  {name}: {ex}"); }
        }
        Console.WriteLine($"Task531Tests: {passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    private static void PerfGuardLowMemory()
    {
        var guard = new PerfGuard();
        int pressureEvents = 0;
        Action handler = () => pressureEvents++;
        PerfGuard.ResetMemoryPressureForTest();
        PerfGuard.MemoryPressure += handler;
        PerfGuard.ImageTaskStatsProvider = () => (1, 1, 2048);
        try
        {
            PerfGuard.MemoryStatusProviderForTest = () => new MemoryStatusSnapshot(4096, 16384, 40);
            PerfGuard.InjectedLowMemorySignal = true;
            var t1 = PerfGuard.EvaluateMemoryPressure();
            Assert(t1.ShouldReleaseCaches && PerfGuard.LowMemory && PerfGuard.PauseHeavyTasks && PerfGuard.MemoryStage == 2,
                "注入低内存信号立即进入高压并暂停重任务");
            Assert(pressureEvents == 1, $"应触发 1 次 MemoryPressure，实际 {pressureEvents}");

            var json = guard.Json();
            foreach (var key in new[] { "\"gc_committed_mb\"", "\"commit_avail_mb\"", "\"commit_limit_mb\"", "\"low_memory\":true", "\"pressure_stage\":2", "\"clip_encoding_count\":1", "\"clip_pending_count\":1", "\"clip_png_bytes\":2048" })
                Assert(json.Contains(key, StringComparison.Ordinal), $"PerfGuard JSON 缺少字段 {key}: {json}");

            // 解除注入后分阶段恢复：2 -> 1 -> 1 -> 0
            PerfGuard.InjectedLowMemorySignal = false;
            PerfGuard.EvaluateMemoryPressure();
            Assert(PerfGuard.MemoryStage == 1 && !PerfGuard.LowMemory && PerfGuard.PauseHeavyTasks, "解除信号后先进入 Stage 1");
            PerfGuard.EvaluateMemoryPressure();
            Assert(PerfGuard.MemoryStage == 1, "Stage 1 保持过渡");
            PerfGuard.EvaluateMemoryPressure();
            Assert(PerfGuard.MemoryStage == 0 && !PerfGuard.PauseHeavyTasks, "分阶段恢复至 Stage 0");
        }
        finally
        {
            PerfGuard.MemoryPressure -= handler;
            PerfGuard.ImageTaskStatsProvider = null;
            PerfGuard.ResetMemoryPressureForTest();
        }
    }

    private static void DeferredMemoryCleanup()
    {
        var store = new ActivityStore();
        var island = new IslandWindow(store, warmIcons: false) { SnapshotMode = true };
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(IslandWindow);
        try
        {
            var modeField = type.GetField("_mode", members)!;
            var deferredField = type.GetField("_deferredMemoryCleanup", members)!;
            var translatedField = type.GetField("_translated", members)!;
            var translated = translatedField.GetValue(island)!;
            var countProp = translated.GetType().GetProperty("Count")!;

            // 模拟展开状态：触发内存压力后应标记 _deferredMemoryCleanup = true
            modeField.SetValue(island, Enum.Parse(modeField.FieldType, "Expanded"));
            island.OnMemoryPressure();
            Assert(deferredField.GetValue(island) is true, "展开时收到内存压力应延后清理");

            // 模拟收起：OnCollapsed 补做清理并清除 _deferredMemoryCleanup
            type.GetMethod("OnCollapsed", members)!.Invoke(island, null);
            Assert(deferredField.GetValue(island) is false && (int)countProp.GetValue(translated)! == 0,
                "收起后补做清理并清除延后标记");
        }
        finally
        {
            island.SettleNow();
            island.Close();
        }
    }

    private static void CloseUnregistersStatsProvider()
    {
        var store = new ActivityStore();
        var island = new IslandWindow(store, warmIcons: false) { SnapshotMode = true };
        typeof(IslandWindow).GetMethod("SetupClipboard", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(island, null);
        Assert(PerfGuard.ImageTaskStatsProvider != null && ReferenceEquals(PerfGuard.ImageTaskStatsProvider.Target, island),
            "SetupClipboard 注册了当前岛实例");
        island.SettleNow();
        island.Close();
        Assert(PerfGuard.ImageTaskStatsProvider == null, "窗口关闭后注销 ImageTaskStatsProvider，不保留已关闭岛的引用");
    }

    private sealed class NonSeekableStream : MemoryStream
    {
        public NonSeekableStream(byte[] buffer) : base(buffer) { }
        public override bool CanSeek => false;
    }

    private static void ClipboardPrecheck()
    {
        // 无法安全预检（仅 Bitmap 无 DIB/PNG） -> 拒绝
        var rawOnly = new System.Windows.DataObject();
        rawOnly.SetData(System.Windows.DataFormats.Bitmap, new object(), false);
        Assert(!IslandWindow.PrecheckClipboardBitmap(rawOnly).Allowed, "无 DIB/PNG 头不可安全预检，应跳过历史");

        // 不可 seek 的流 -> 拒绝
        var nonSeek = new System.Windows.DataObject();
        nonSeek.SetData("PNG", new NonSeekableStream(new byte[24]), false);
        Assert(!IslandWindow.PrecheckClipboardBitmap(nonSeek).Allowed, "不可 seek 流预检应拒绝");

        // 合法 4K DIB（含完整像素长度） -> 允许
        var dibOkLen = 40 + 3840 * 2160 * 4;
        var dibOk = new byte[dibOkLen];
        BinaryPrimitives.WriteUInt32LittleEndian(dibOk.AsSpan(0, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(dibOk.AsSpan(4, 4), 3840);
        BinaryPrimitives.WriteInt32LittleEndian(dibOk.AsSpan(8, 4), 2160);
        BinaryPrimitives.WriteUInt16LittleEndian(dibOk.AsSpan(14, 2), 32);
        var okObj = new System.Windows.DataObject();
        okObj.SetData(System.Windows.DataFormats.Dib, new MemoryStream(dibOk), false);
        Assert(IslandWindow.PrecheckClipboardBitmap(okObj).Allowed, "合法完整 4K DIB 预检通过");

        // 截断 4K DIB（仅 40 字节） -> 拒绝
        var dibTrunc = new byte[40];
        Array.Copy(dibOk, dibTrunc, 40);
        var truncObj = new System.Windows.DataObject();
        truncObj.SetData(System.Windows.DataFormats.Dib, new MemoryStream(dibTrunc), false);
        Assert(!IslandWindow.PrecheckClipboardBitmap(truncObj).Allowed, "声明 4K 但仅 40 字节的截断 DIB 应拒绝");

        // 超 16M 像素 PNG -> 拒绝
        var pngBig = new byte[24];
        new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(pngBig, 0);
        pngBig[12] = (byte)'I'; pngBig[13] = (byte)'H'; pngBig[14] = (byte)'D'; pngBig[15] = (byte)'R';
        BinaryPrimitives.WriteUInt32BigEndian(pngBig.AsSpan(16, 4), 5000);
        BinaryPrimitives.WriteUInt32BigEndian(pngBig.AsSpan(20, 4), 4000);
        var bigObj = new System.Windows.DataObject();
        bigObj.SetData("PNG", new MemoryStream(pngBig), false);
        Assert(!IslandWindow.PrecheckClipboardBitmap(bigObj).Allowed, "超 16M 像素 PNG 预检应拒绝");
    }

    private static void CopyBackImageDiscardsStale()
    {
        var store = new ActivityStore();
        var island = new IslandWindow(store, warmIcons: false) { SnapshotMode = true };
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(IslandWindow);
        var logPath = Path.Combine(App.DataDir, "qisland.log");
        var logStart = File.Exists(logPath) ? File.ReadAllText(logPath).Length : 0;
        var writeCalled = false;
        island.SetClipboardImageForTest = _ => writeCalled = true;
        try
        {
            var clipItemType = type.GetNestedType("ClipItem", members)!;
            var tcs = new TaskCompletionSource<byte[]?>();
            var item = Activator.CreateInstance(clipItemType, ["测试图", null, DateTime.Now, null, false, tcs.Task, 123UL, 999L])!;
            var clips = (System.Collections.IList)type.GetField("_clips", members)!.GetValue(island)!;
            clips.Add(item);

            var copyTask = (Task)type.GetMethod("CopyBackImage", members)!.Invoke(island, [item])!;
            type.GetMethod("ClearClips", members)!.Invoke(island, null);
            Assert(clips.Count == 0, "ClearClips 已清空历史");

            // 注入 1 字节非法 PNG 数据：如果仍进入解码则会记录“写剪贴板失败”。
            tcs.SetResult([0xFF]);
            copyTask.GetAwaiter().GetResult();

            var logAfter = File.Exists(logPath) ? File.ReadAllText(logPath)[logStart..] : "";
            Assert(!logAfter.Contains("写剪贴板失败", StringComparison.Ordinal), "过期结果不得进入解码或记录写剪贴板失败");
            Assert(!writeCalled && clips.Count == 0, "过期结果不得写入剪贴板或插回已清空历史");
        }
        finally
        {
            island.SetClipboardImageForTest = null;
            island.SettleNow();
            island.Close();
        }
    }

    private static void CopyBackImageDiscardsAfterNewerCopy()
    {
        var store = new ActivityStore();
        var island = new IslandWindow(store, warmIcons: false) { SnapshotMode = true };
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(IslandWindow);
        var logPath = Path.Combine(App.DataDir, "qisland.log");
        var logStart = File.Exists(logPath) ? File.ReadAllText(logPath).Length : 0;
        var writeCalled = false;
        island.SetClipboardImageForTest = _ => writeCalled = true;
        try
        {
            var clipItemType = type.GetNestedType("ClipItem", members)!;
            var tcs = new TaskCompletionSource<byte[]?>();
            var item = Activator.CreateInstance(clipItemType, ["测试图2", null, DateTime.Now, null, false, tcs.Task, 456UL, 1000L])!;
            var clips = (System.Collections.IList)type.GetField("_clips", members)!.GetValue(island)!;
            clips.Add(item);

            var copyTask = (Task)type.GetMethod("CopyBackImage", members)!.Invoke(island, [item])!;
            type.GetMethod("InvalidatePendingCopyBack", members)!.Invoke(island, null);
            Assert(clips.Count == 1, "条目仍在历史列表中，但已有更新的复制操作");

            // 注入 1 字节非法 PNG：过期结果必须静默丢弃，不进入解码。
            tcs.SetResult([0xFF]);
            copyTask.GetAwaiter().GetResult();

            var logAfter = File.Exists(logPath) ? File.ReadAllText(logPath)[logStart..] : "";
            Assert(!logAfter.Contains("写剪贴板失败", StringComparison.Ordinal), "新版复制后旧图片结果不得进入解码或记录写剪贴板失败");
            Assert(!writeCalled && clips.Count == 1 && ReferenceEquals(clips[0], item), "新版复制后旧图片结果不得写入剪贴板或移动条目");
        }
        finally
        {
            island.SetClipboardImageForTest = null;
            island.SettleNow();
            island.Close();
        }
    }

    private static void RealStartupEnvReadErrors()
    {
        var dir = Directory.CreateTempSubdirectory("portable-env-").FullName;
        try
        {
            var exe = Path.Combine(dir, "Qisland.exe");
            var env = new WindowsPortableStartupEnv(exe, dir);
            var missing = Path.Combine(dir, "missing.json");
            Assert(env.ReadFile(missing) == null, "不存在的文件返回 null（无记录）");
            var cfg = Path.Combine(dir, "config.json");
            env.WriteFile(cfg, "{\"InstanceId\":\"x\"}");
            Assert(env.ReadFile(cfg) == "{\"InstanceId\":\"x\"}", "正常文件读取返回内容");
            env.DeleteFile(missing);   // 删除不存在文件不应抛出
            var sub = Path.Combine(dir, "as-dir");
            Directory.CreateDirectory(sub);
            var threw = false;
            try { env.ReadFile(sub); } catch (Exception) { threw = true; }
            Assert(threw, "读取异常（如把目录当文件读/权限错误）必须抛出，不能吞掉伪装成无记录");
            Assert(env.ReadShortcut(missing) == null, "不存在的快捷方式返回 null");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static void MediaWatcherDispose()
    {
        var store = new ActivityStore();
        var island = new IslandWindow(store, warmIcons: false) { SnapshotMode = true };
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var m1 = new MediaWatcher(System.Windows.Threading.Dispatcher.CurrentDispatcher);
            var m2 = new MediaWatcher(System.Windows.Threading.Dispatcher.CurrentDispatcher);
            var disposedField = typeof(MediaWatcher).GetField("_disposed", members)!;
            m1.Dispose();
            m1.Dispose();   // 幂等
            Assert((bool)disposedField.GetValue(m1)!, "Dispose 后可重复调用");

            island.Media = m1;
            Assert(ReferenceEquals(island.Media, m1), "Media 属性保存实例");
            island.Media = m2;
            Assert((bool)disposedField.GetValue(m1)! && !(bool)disposedField.GetValue(m2)!, "替换 Media 时释放旧实例");
            island.SettleNow();
            island.Close();
            Assert((bool)disposedField.GetValue(m2)!, "关闭窗口时释放 MediaWatcher（定时器/事件）");
            Assert(island.Media == null, "关闭后窗口不再持有 MediaWatcher");
        }
        finally { island.SettleNow(); island.Close(); }
    }

    private static void StrictHideClearsOsd()
    {
        var saved = IslandWindow.AutoHide;
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(IslandWindow);
        long fakeNow = 1000;
        var monA = new MonitorSample(1, @"\\.\DISPLAY1", new Box(0, 0, 1000, 1000), new Box(0, 0, 1000, 1000), true);
        var cap = new Box(400, 10, 600, 110);
        WindowSample? currentFg = null;
        var store = new ActivityStore();
        var island = new IslandWindow(store, warmIcons: false)
        {
            SnapshotMode = true,
            NowMsForTest = () => fakeNow,
            SceneSamplerForTest = () => (monA, cap, currentFg, [], false, 0, new Dictionary<long, MonitorSample> { [1] = monA }),
        };
        try
        {
            bool Hidden() => type.GetField("_hidden", members)!.GetValue(island) is true;
            string Osd() => type.GetField("_osd", members)!.GetValue(island)!.ToString()!;
            string Mode() => type.GetField("_mode", members)!.GetValue(island)!.ToString()!;
            void Eval() => type.GetMethod("UpdateVisibility", members)!.Invoke(island, null);

            IslandWindow.AutoHide = new AutoHideSettings().WithModePreset(AutoHideMode.Smart);
            currentFg = null;
            Eval();
            island.ShowVolume(0.5f, false);
            Assert(Osd() == "Volume" && Mode() == "Compact", "先显示音量浮窗进入 Compact/OSD");

            IslandWindow.AutoHide = new AutoHideSettings().WithModePreset(AutoHideMode.Strict) with { AllowVolumeOsdWhenHidden = true };
            currentFg = new WindowSample(50, 100, monA.MonitorRect, monA.MonitorRect, "Game", true, false, false, false, false, false, 1);
            Eval();
            Assert(Hidden() && Osd() == "None", "严格模式切入全屏时立即隐藏并清掉旧音量 OSD");
            Assert(Mode() != "Compact", "清掉 OSD 后不残留 Compact/OSD 布局状态");

            currentFg = null;
            Eval();
            Assert(!Hidden() && Osd() == "None", "退出全屏恢复显示且无旧 OSD");
        }
        finally
        {
            IslandWindow.AutoHide = saved;
            island.SettleNow();
            island.Close();
        }
    }

    private static void NotificationWakeWindow()
    {
        var saved = IslandWindow.AutoHide;
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(IslandWindow);
        long fakeNow = 1000;
        var monA = new MonitorSample(1, @"\\.\DISPLAY1", new Box(0, 0, 1000, 1000), new Box(0, 0, 1000, 1000), true);
        var cap = new Box(400, 10, 600, 110);
        WindowSample? currentFg = null;
        var store = new ActivityStore();
        var island = new IslandWindow(store, warmIcons: false)
        {
            SnapshotMode = true,
            NowMsForTest = () => fakeNow,
            SceneSamplerForTest = () => (monA, cap, currentFg, [], false, 0, new Dictionary<long, MonitorSample> { [1] = monA }),
        };
        try
        {
            bool Hidden() => type.GetField("_hidden", members)!.GetValue(island) is true;
            void Eval() => type.GetMethod("UpdateVisibility", members)!.Invoke(island, null);

            IslandWindow.AutoHide = new AutoHideSettings().WithModePreset(AutoHideMode.Smart) with { AllowNotificationWhenHidden = true };
            currentFg = new WindowSample(60, 100, monA.MonitorRect, monA.MonitorRect, "Game", true, false, false, false, false, false, 1);
            Eval();
            Assert(Hidden(), "全屏场景先隐藏");

            store.Upsert(new IslandActivity("nwake", "wechat", "新消息", "内容", ActivityKind.Warning, 90, DurationSeconds: 60));
            var live = store.Get("nwake")!;
            var attended = (bool)type.GetMethod("Attend", members)!.Invoke(island, [live])!;
            Assert(!Hidden(), "允许通知唤醒时，非严格隐藏状态可被新通知叫出");
            Eval();
            Assert(!Hidden(), "通知唤醒窗口期内（1 秒兜底）不得立刻重新隐藏");

            // 直接把唤醒截止时间拨到过去，模拟到期后应重新隐藏
            type.GetField("_noticeWakeUntil", members)!.SetValue(island, DateTime.Now.AddSeconds(-1));
            Eval();
            Assert(Hidden(), "通知唤醒到期后恢复场景隐藏");
            _ = attended;
        }
        finally
        {
            IslandWindow.AutoHide = saved;
            island.SettleNow();
            island.Close();
        }
    }

    private static void ClipboardLowMemoryDiscardAndRetry()
    {
        var store = new ActivityStore();
        var island = new IslandWindow(store, warmIcons: false) { SnapshotMode = true, Left = -5000, Top = -5000, ShowActivated = false, ShowInTaskbar = false };
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(IslandWindow);
        try
        {
            PerfGuard.ResetMemoryPressureForTest();
            PerfGuard.MemoryStatusProviderForTest = () => new MemoryStatusSnapshot(8192, 16000, 45);
            var list = (IList)type.GetField("_clips", members)!.GetValue(island)!;
            var clipType = type.GetNestedType("ClipItem", members)!;
            var create = type.GetMethod("CreateBitmapClipItem", members)!;
            var copyBack = type.GetMethod("CopyBackImage", members)!;
            var clear = type.GetMethod("ClearClips", members)!;

            var px1 = new byte[3840 * 2160 * 4]; Array.Fill(px1, (byte)31);
            var img1 = BitmapSource.Create(3840, 2160, 96, 96, PixelFormats.Bgr32, null, px1, 3840 * 4); img1.Freeze();
            var px2 = new byte[3840 * 2160 * 4]; Array.Fill(px2, (byte)77);
            var img2 = BitmapSource.Create(3840, 2160, 96, 96, PixelFormats.Bgr32, null, px2, 3840 * 4); img2.Freeze();

            // 在途 + 等待两项同时存在时注入低内存：两项结果都被丢弃且任务完成 null
            var e1 = create.Invoke(island, [img1]);
            Assert(e1 != null, "在途图片条目创建成功");
            list.Insert(0, e1!);
            var e2 = create.Invoke(island, [img2]);
            Assert(e2 != null, "等待图片条目创建成功");
            list.Insert(0, e2!);
            var t1 = (Task<byte[]?>)clipType.GetProperty("Full")!.GetValue(e1!)!;
            var t2 = (Task<byte[]?>)clipType.GetProperty("Full")!.GetValue(e2!)!;
            PerfGuard.InjectedLowMemorySignal = true;
            PerfGuard.EvaluateMemoryPressure();
            for (int i = 0; i < 400 && !(t1.IsCompleted && t2.IsCompleted); i++) Pump(10);
            Assert(t1.IsCompleted && t2.IsCompleted && t1.Result == null && t2.Result == null, "低内存丢弃后在途/等待任务均完成且无结果");

            PerfGuard.InjectedLowMemorySignal = false;
            for (int i = 0; i < 6; i++) PerfGuard.EvaluateMemoryPressure();
            Assert(!PerfGuard.PauseHeavyTasks, "解除低内存后恢复");
            Pump(200);
            Assert(list.Count == 0, "恢复后按编码 ID 移除所有不可用条目，实际 " + list.Count);
            var stats = island.ClipImageTaskStats();
            Assert(stats.Encoding == 0 && stats.Pending == 0 && stats.PngBytes == 0, "恢复后队列与缓存清零");

            // 恢复后同图可重新入库、编码并回写原图（经真实解码回调，非缩略图）
            var retry = create.Invoke(island, [img1]);
            Assert(retry != null, "恢复后相同图片可重新入库");
            list.Insert(0, retry!);
            var rt = (Task<byte[]?>)clipType.GetProperty("Full")!.GetValue(retry!)!;
            for (int i = 0; i < 500 && !rt.IsCompleted; i++) Pump(10);
            Assert(rt.IsCompleted && rt.Result is { Length: > 0 }, "恢复后重试编码成功");
            int writes = 0, w = 0, h = 0;
            island.SetClipboardImageForTest = b => { writes++; w = b.PixelWidth; h = b.PixelHeight; };
            ((Task)copyBack.Invoke(island, [retry!])!).GetAwaiter().GetResult();
            Assert(writes == 1 && w == 3840 && h == 2160, $"回写原图尺寸应为 3840x2160，实际 writes={writes} {w}x{h}");

            // 清空后在途旧结果迟到：不得复活旧项，也不得误删清空后新复制的图片
            clear.Invoke(island, null);
            var oldItem = create.Invoke(island, [img1]);
            Assert(oldItem != null, "清空后创建旧代在途项");
            list.Insert(0, oldItem!);
            clear.Invoke(island, null);
            var newItem = create.Invoke(island, [img1]);
            Assert(newItem != null, "清空后同图可再次入库");
            list.Insert(0, newItem!);
            var nt = (Task<byte[]?>)clipType.GetProperty("Full")!.GetValue(newItem!)!;
            for (int i = 0; i < 500 && !nt.IsCompleted; i++) Pump(10);
            Assert(nt.IsCompleted && nt.Result is { Length: > 0 }, "清空后新条目正常编码");
            Pump(200);
            Assert(list.Count == 1 && ReferenceEquals(list[0], newItem), "迟到旧结果按编码 ID 丢弃，不误删后来复制的图片");
            clear.Invoke(island, null);
        }
        finally
        {
            island.SetClipboardImageForTest = null;
            PerfGuard.ResetMemoryPressureForTest();
            island.SettleNow();
            island.Close();
        }
    }

    private static void ClipboardClearCancelsDebounceAndInFlight()
    {
        var store = new ActivityStore();
        var island = new IslandWindow(store, warmIcons: false) { SnapshotMode = true, Left = -5000, Top = -5000, ShowActivated = false, ShowInTaskbar = false };
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(IslandWindow);
        try
        {
            var list = (IList)type.GetField("_clips", members)!.GetValue(island)!;
            var update = type.GetMethod("OnClipboardUpdate", members)!;
            var clear = type.GetMethod("ClearClips", members)!;
            int seq = 0;
            island.ClipboardDataForTest = () =>
            {
                var data = new System.Windows.DataObject();
                data.SetData(System.Windows.DataFormats.UnicodeText, "r9-synthetic-" + (++seq));
                data.SetData("CanUploadToCloudClipboard", 0);
                return data;
            };

            // 延时前清空：OnClipboardUpdate 刚排队还来不及执行就清空
            update.Invoke(island, null);
            clear.Invoke(island, null);
            Pump(250);
            Assert(list.Count == 0, "延时前清空后不得出现旧条目，实际 " + list.Count);

            // 延时中清空：通知后 15ms 清空，80ms 延时读取必须失效
            update.Invoke(island, null);
            Pump(15);
            clear.Invoke(island, null);
            Assert(list.Count == 0, "延时中清空后列表立即为 0");
            Pump(250);
            Assert(list.Count == 0, "延时中清空后旧读取不得复活，实际 " + list.Count);

            // 清空后立即复制：旧延时失效，新通知照常入库
            update.Invoke(island, null);
            Pump(15);
            clear.Invoke(island, null);
            update.Invoke(island, null);
            Pump(250);
            Assert(list.Count == 1, "清空后立即复制应入库 1 条，实际 " + list.Count);

            // 文本去重保持：同一文本连续出现仍只保留 1 条
            clear.Invoke(island, null);
            Pump(20);
            island.ClipboardDataForTest = () =>
            {
                var data = new System.Windows.DataObject();
                data.SetData(System.Windows.DataFormats.UnicodeText, "r9-same-text");
                data.SetData("CanUploadToCloudClipboard", 0);
                return data;
            };
            update.Invoke(island, null); Pump(250);
            update.Invoke(island, null); Pump(250);
            Assert(list.Count == 1, "文本去重保持 1 条，实际 " + list.Count);

            // 编码完成前清空：用 _clipEncodeGate 作为确定同步点，清空时旧任务必定尚未完成。
            island.ClipboardDataForTest = null;
            var clipType = type.GetNestedType("ClipItem", members)!;
            var create = type.GetMethod("CreateBitmapClipItem", members)!;
            var copyBack = type.GetMethod("CopyBackImage", members)!;
            var encodeGate = type.GetField("_clipEncodeGate", members)!.GetValue(island)!;
            var px = new byte[3840 * 2160 * 4];
            new Random(12345).NextBytes(px);
            var img = BitmapSource.Create(3840, 2160, 96, 96, PixelFormats.Bgr32, null, px, 3840 * 4); img.Freeze();
            int writes = 0;
            island.SetClipboardImageForTest = _ => writes++;

            object? oldItem;
            Task<byte[]?> oldTask;
            bool completedBeforeClear;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Monitor.Enter(encodeGate);
            try
            {
                oldItem = create.Invoke(island, [img]);
                Assert(oldItem != null, "编码完成前清空：创建在途图片条目");
                list.Insert(0, oldItem!);
                oldTask = (Task<byte[]?>)clipType.GetProperty("Full")!.GetValue(oldItem!)!;
                completedBeforeClear = oldTask.IsCompleted;
                Assert(!completedBeforeClear, "同步点：清空时旧编码尚未完成");
                clear.Invoke(island, null);
            }
            finally { Monitor.Exit(encodeGate); }
            for (int i = 0; i < 1500 && (!oldTask!.IsCompleted || island.ClipImageTaskStats().Encoding != 0); i++) Pump(10);
            Pump(250);
            var stats = island.ClipImageTaskStats();
            Console.WriteLine($"clipboard pre-clear case: completedBeforeClear={completedBeforeClear} createMs={sw.ElapsedMilliseconds} oldResult={(oldTask!.Result?.Length ?? 0)} entries={list.Count} queue={stats}");
            Assert(oldTask.IsCompleted && oldTask.Result == null, "编码完成前清空：旧任务完成且无结果");
            Assert(list.Count == 0 && stats.Encoding == 0 && stats.Pending == 0 && stats.PngBytes == 0,
                $"编码完成前清空：无旧条目复活且队列清零，entries={list.Count}, queue={stats}");
            writes = 0;
            ((Task)copyBack.Invoke(island, [oldItem!])!).GetAwaiter().GetResult();
            Assert(writes == 0, "编码完成前清空：旧引用不得回写剪贴板，writes=" + writes);

            // 编码完成后再清空：明确等编码任务和队列完成后清空，旧引用只留在测试局部。
            var doneSw = System.Diagnostics.Stopwatch.StartNew();
            var doneItem = create.Invoke(island, [img]);
            Assert(doneItem != null, "编码完成后清空：创建图片条目");
            list.Insert(0, doneItem!);
            var doneTask = (Task<byte[]?>)clipType.GetProperty("Full")!.GetValue(doneItem!)!;
            for (int i = 0; i < 1500 && (!doneTask.IsCompleted || island.ClipImageTaskStats().Encoding != 0); i++) Pump(10);
            Pump(50);
            var completedDone = doneTask.IsCompleted;
            var doneBytes = doneTask.Result?.Length ?? 0;
            Assert(completedDone && doneBytes > 0, "编码完成后清空：同步点确认编码已产生 PNG");
            clear.Invoke(island, null);
            Pump(200);
            var doneStats = island.ClipImageTaskStats();
            Console.WriteLine($"clipboard post-clear case: completedBeforeClear={completedDone} waitMs={doneSw.ElapsedMilliseconds} oldResult={doneBytes} entries={list.Count} queue={doneStats}");
            Assert(list.Count == 0 && doneStats.Encoding == 0 && doneStats.Pending == 0 && doneStats.PngBytes == 0,
                $"编码完成后清空：历史与队列归零，entries={list.Count}, queue={doneStats}");
            writes = 0;
            ((Task)copyBack.Invoke(island, [doneItem!])!).GetAwaiter().GetResult();
            Assert(writes == 0, "编码完成后清空：旧引用不得回写剪贴板，writes=" + writes);

            // 清空后立即重新复制同一图片：可重新入库、正常编码并回写。
            var newItem = create.Invoke(island, [img]);
            Assert(newItem != null, "清空后立即重新复制同图应可入库");
            list.Insert(0, newItem!);
            var newTask = (Task<byte[]?>)clipType.GetProperty("Full")!.GetValue(newItem!)!;
            for (int i = 0; i < 1500 && !newTask.IsCompleted; i++) Pump(10);
            Assert(newTask.IsCompleted && newTask.Result is { Length: > 0 }, "清空后立即复制的新条目正常编码");
            Pump(200);
            Assert(list.Count == 1 && ReferenceEquals(list[0], newItem), "旧结果不得误删清空后立即复制的新条目");
            writes = 0;
            ((Task)copyBack.Invoke(island, [newItem!])!).GetAwaiter().GetResult();
            Assert(writes == 1, "清空后重新复制的新条目可正常回写，writes=" + writes);
            clear.Invoke(island, null);
        }
        finally
        {
            island.ClipboardDataForTest = null;
            island.SetClipboardImageForTest = null;
            island.SettleNow();
            island.Close();
        }
    }

    private static void StrictWakeInvalidationAndPriorities()
    {
        var saved = IslandWindow.AutoHide;
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(IslandWindow);
        long fakeNow = 1000;
        var monA = new MonitorSample(1, @"\\.\DISPLAY1", new Box(0, 0, 1000, 1000), new Box(0, 0, 1000, 1000), true);
        var cap = new Box(400, 10, 600, 110);
        WindowSample? currentFg = null;
        var store = new ActivityStore();
        WindowSample Full(long handle = 77) => new(handle, 100, monA.MonitorRect, monA.MonitorRect, "Game", true, false, false, false, false, false, 1);
        var island = new IslandWindow(store, warmIcons: false)
        {
            SnapshotMode = true,
            NowMsForTest = () => fakeNow,
            SceneSamplerForTest = () => (monA, cap, currentFg, [], false, 0, new Dictionary<long, MonitorSample> { [1] = monA }),
        };
        try
        {
            bool Hidden() => type.GetField("_hidden", members)!.GetValue(island) is true;
            string Osd() => type.GetField("_osd", members)!.GetValue(island)!.ToString()!;
            void Eval() => type.GetMethod("UpdateVisibility", members)!.Invoke(island, null);
            object Field(string n) => type.GetField(n, members)!.GetValue(island)!;
            void SetField(string n, object v) => type.GetField(n, members)!.SetValue(island, v);
            bool Attend(string id, string title)
            {
                store.Upsert(new IslandActivity(id, "timer", title, "", ActivityKind.Error, 90, DurationSeconds: 60));
                return (bool)type.GetMethod("Attend", members)!.Invoke(island, [store.Get(id)!])!;
            }

            // 1) 兼容模式合法通知唤醒时长保留；切严格模式立即结束旧唤醒并隐藏，随后不反弹
            IslandWindow.AutoHide = new AutoHideSettings(AllowNotificationWhenHidden: true);
            currentFg = Full();
            Eval();
            Assert(Hidden(), "全屏兼容模式先隐藏");
            Attend("w1", "n1");
            Assert(!Hidden(), "兼容模式通知唤醒显示");
            Eval();
            Assert(!Hidden(), "兼容模式通知唤醒窗口内 1 秒复查仍显示");
            IslandWindow.AutoHide = new AutoHideSettings(AllowNotificationWhenHidden: true).WithModePreset(AutoHideMode.Strict);
            Eval();
            Assert(Hidden(), "仍处全屏时切严格模式应首次复查即隐藏");
            Eval();
            Assert(Hidden(), "严格隐藏首次生效后不得反弹");

            // 2) 离开隐藏场景再返回（旧唤醒时间窗内）不得被旧通知唤醒放行
            IslandWindow.AutoHide = new AutoHideSettings(AllowNotificationWhenHidden: true);
            currentFg = Full();
            Eval();
            Attend("w2", "n2");
            Assert(!Hidden(), "再次兼容唤醒");
            currentFg = null;
            Eval();
            Assert(!Hidden(), "退出全屏显示");
            currentFg = Full();
            Eval();
            Assert(Hidden(), "离开场景后旧通知唤醒已结束，重新进入全屏必须隐藏");

            // 3) 顶边唤醒：兼容允许时可见，切严格模式立即取消边缘唤醒并隐藏
            IslandWindow.AutoHide = new AutoHideSettings().WithModePreset(AutoHideMode.Smart) with { AllowEdgeHoverWhenHidden = true };
            currentFg = Full();
            Eval();
            Assert(Hidden(), "智能全屏先隐藏");
            SetField("_edgeShow", true);
            var modeField = type.GetField("_mode", members)!;
            modeField.SetValue(island, Enum.Parse(modeField.FieldType, "Expanded"));
            Eval();
            Assert(!Hidden(), "允许顶边唤醒时边缘呼出保持可见");
            IslandWindow.AutoHide = new AutoHideSettings().WithModePreset(AutoHideMode.Strict) with { AllowEdgeHoverWhenHidden = true };
            Eval();
            Assert(Hidden() && !(bool)Field("_edgeShow"), "切严格模式立即取消顶边唤醒并隐藏");

            // 4) 音量 OSD：兼容允许时可见，切严格模式立即清掉 OSD 并隐藏
            IslandWindow.AutoHide = new AutoHideSettings().WithModePreset(AutoHideMode.Smart) with { AllowVolumeOsdWhenHidden = true };
            currentFg = Full();
            Eval();
            Assert(Hidden(), "智能全屏再隐藏");
            island.ShowVolume(0.5f, false);
            Assert(!Hidden() && Osd() == "Volume", "兼容模式音量 OSD 唤醒");
            Eval();
            Assert(!Hidden(), "音量 OSD 期间保持可见");
            IslandWindow.AutoHide = new AutoHideSettings().WithModePreset(AutoHideMode.Strict) with { AllowVolumeOsdWhenHidden = true };
            Eval();
            Assert(Hidden() && Osd() == "None", "严格模式立即取消音量 OSD 唤醒并隐藏");

            // 5) 手动隐藏优先级：阻止通知/音量唤醒并清掉过期通知窗口
            IslandWindow.AutoHide = new AutoHideSettings(AllowNotificationWhenHidden: true);
            currentFg = Full();
            Eval();
            SetField("_manualHide", true);
            Eval();
            Assert(Hidden(), "手动隐藏生效");
            var attendedManual = Attend("w3", "n3");
            Assert(!attendedManual && Hidden(), "手动隐藏时通知不得唤醒");
            island.ShowVolume(0.5f, false);
            Assert(Hidden(), "手动隐藏时音量不得唤醒");
            SetField("_noticeWakeUntil", DateTime.Now.AddSeconds(5));
            Eval();
            Assert(Hidden(), "手动隐藏清掉过期通知唤醒窗口");
            SetField("_manualHide", false);
            currentFg = null;
            Eval();
            Assert(!Hidden(), "解除手动隐藏后恢复显示");

            // 6) 程序隐藏名单优先于场景唤醒：通知/顶边/音量都不能绕过
            IslandWindow.AutoHide = new AutoHideSettings(AllowNotificationWhenHidden: true);
            SetField("_hidden", true);
            SetField("_lastHideReason", HideReason.HideList);
            bool CanWake(WakeSource s) => (bool)type.GetMethod("CanWakeFromHidden", members)!.Invoke(island, [s])!;
            Assert(!CanWake(WakeSource.Notification) && !CanWake(WakeSource.EdgeHover) && !CanWake(WakeSource.VolumeOsd),
                "隐藏名单阻止通知/顶边/音量唤醒");
            var attendedList = Attend("w4", "n4");
            Assert(!attendedList && Hidden(), "隐藏名单期间通知不得唤醒");

            // 7) 严格模式：显式热键临时呼出仍有效，目标窗口切换后结束
            IslandWindow.AutoHide = new AutoHideSettings().WithModePreset(AutoHideMode.Strict);
            currentFg = Full(77);
            Eval();
            Assert(Hidden(), "严格全屏隐藏");
            SetField("_override", new IntPtr(77));
            Eval();
            Assert(!Hidden(), "严格模式显式热键 override 可临时呼出");
            currentFg = Full(888);
            Eval();
            Assert(Hidden(), "目标窗口切换后临时呼出结束并恢复隐藏");
        }
        finally
        {
            IslandWindow.AutoHide = saved;
            island.SettleNow();
            island.Close();
        }
    }

    private static void MediaCoverBoundedRead()
    {
        var okData = new byte[4096];
        var okRes = MediaWatcher.ReadCoverStreamAsync(new MemoryStream(okData), okData.Length).GetAwaiter().GetResult();
        Assert(okRes != null && okRes.Length == okData.Length, "8 MiB 内封面读取成功");

        var overKnown = MediaWatcher.ReadCoverStreamAsync(new MemoryStream(okData), ClipImageBudget.MaxCoverBytes + 1).GetAwaiter().GetResult();
        Assert(overKnown == null, "已知超 8 MiB 封面返回 null 回退默认图标");
    }

    private static void IslandAutoHideAndStrictMode()
    {
        var saved = IslandWindow.AutoHide;
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(IslandWindow);
        long fakeNow = 1000;
        var monA = new MonitorSample(1, @"\\.\DISPLAY1", new Box(0, 0, 1000, 1000), new Box(0, 0, 1000, 1000), true);
        var cap = new Box(400, 10, 600, 110);
        WindowSample? currentFg = null;
        bool split = false;
        int notify = 0;

        var store = new ActivityStore();
        var island = new IslandWindow(store, warmIcons: false)
        {
            SnapshotMode = true,
            NowMsForTest = () => fakeNow,
            SceneSamplerForTest = () => (monA, cap, currentFg, [], split, notify, new Dictionary<long, MonitorSample> { [1] = monA }),
        };
        try
        {
            bool Hidden() => type.GetField("_hidden", members)!.GetValue(island) is true;
            void Eval() => type.GetMethod("UpdateVisibility", members)!.Invoke(island, null);

            // 兼容模式：普通最大化不隐藏
            IslandWindow.AutoHide = new AutoHideSettings().WithModePreset(AutoHideMode.Compat);
            currentFg = new WindowSample(10, 100, new Box(0, 0, 1000, 1000), new Box(0, 0, 1000, 1000), "Editor", true, false, false, Zoomed: true, Captioned: true, false, 1);
            Eval();
            Assert(!Hidden(), "兼容模式普通最大化不隐藏");

            // 智能模式：普通最大化隐藏
            IslandWindow.AutoHide = new AutoHideSettings().WithModePreset(AutoHideMode.Smart);
            Eval();
            Assert(Hidden(), "智能模式普通最大化隐藏");

            // 直接从最大化切换到新小窗（不经桌面）：必须重置 dwell 重新计时
            currentFg = new WindowSample(11, 100, new Box(400, 10, 502, 110), new Box(400, 10, 502, 110), "Float", true, false, false, false, true, false, 1);
            fakeNow = 2000;
            Eval();
            Assert(!Hidden(), "从最大化直接切换至新小窗时重置 dwell，0ms 不隐藏");
            fakeNow = 2250;
            Eval();
            Assert(Hidden(), "新小窗遮挡满 200ms 后隐藏");

            // F4: 先显示音量浮窗，再立刻切入严格全屏 -> 必须立即隐藏（旧音量浮窗不得阻止隐藏）
            currentFg = null;
            Eval();
            Assert(!Hidden(), "无遮挡时显示");
            island.ShowVolume(0.6f, false);
            Assert(!Hidden(), "显示音量浮窗");
            IslandWindow.AutoHide = new AutoHideSettings().WithModePreset(AutoHideMode.Strict) with
            {
                AllowVolumeOsdWhenHidden = true,
                AllowNotificationWhenHidden = true,
            };
            currentFg = new WindowSample(12, 100, monA.MonitorRect, monA.MonitorRect, "Game", true, false, false, false, false, false, 1);
            Eval();
            Assert(Hidden(), "F4 已有音量浮窗时切入严格全屏仍必须立即隐藏");

            // 严格模式：隐藏期间音量、锁键、通知均不可唤醒
            island.ShowVolume(0.5f, false);
            Assert(Hidden(), "严格模式禁止音量浮窗唤醒");
            island.ShowLock("大写锁定", true);
            Assert(Hidden(), "严格模式禁止锁键浮窗唤醒");
            store.Upsert(new IslandActivity("n1", "wechat", "新消息", "测试", Qisland.Core.ActivityKind.WaitingApproval, 90, DurationSeconds: 60));
            var liveNotice = store.Get("n1")!;
            var attended = (bool)type.GetMethod("Attend", members)!.Invoke(island, [liveNotice])!;
            Assert(!attended && Hidden(), "严格模式禁止通知唤醒");
        }
        finally
        {
            IslandWindow.AutoHide = saved;
            island.SettleNow();
            island.Close();
        }
    }

    private static void ConsecutiveAutoHideUpdates()
    {
        var saved = IslandWindow.AutoHide;
        try
        {
            IslandWindow.TrySetAutoHide(new AutoHideSettings().WithModePreset(AutoHideMode.Compat), out _);
            Assert(IslandWindow.TrySetAutoHide(IslandWindow.AutoHide with { HideOnMaximized = true }, out _), "第一次保存最大化开关成功");
            Assert(IslandWindow.TrySetAutoHide(IslandWindow.AutoHide with { HideOnNearFullscreen = true }, out _), "第二次保存近全屏开关成功");
            var loaded = AutoHideSettings.Load(App.DataDir);
            Assert(loaded.HideOnMaximized && loaded.HideOnNearFullscreen, "连续两次修改都应持久化保存，不互相覆盖");
        }
        finally
        {
            IslandWindow.AutoHide = saved;
        }
    }
}
