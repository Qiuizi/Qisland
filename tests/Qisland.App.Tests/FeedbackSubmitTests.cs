using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Qisland.App;
using Qisland.Core;

namespace Qisland.App.Tests;

/// <summary>
/// 反馈提交、回执校验、本地草稿/重试与邀请状态机的单元测试。
/// 全部用临时目录与本机回环假服务，不联网，不触碰真实 DataDir。
/// </summary>
internal static class FeedbackSubmitTests
{
    private static int _checks;
    private static void Assert(bool passes, string why)
    {
        if (!passes) throw new InvalidOperationException(why);
        _checks++;
    }

    internal static int Run()
    {
        var dir = Path.Combine(Path.GetTempPath(), "qisland-fbtest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            // ───── 载荷创建、校验、来源归一化 ─────
            var p = FeedbackSubmit.Create("rating", 4, new[] { "内存占用", "内存占用", "" }, "  好用\n第二行 ", "5.5.0", "app-invite", "key-1");
            Assert(p is { Stars: 4, Kind: "rating" }, "valid rating payload");
            Assert(p!.Tags.Length == 1 && p.Tags[0] == "内存占用", "tags deduped and cleaned");
            Assert(p.Note == "好用\n第二行", "note trimmed");
            Assert(p.IdempotencyKey == "key-1", "idempotency key preserved");
            Assert(FeedbackSubmit.Create("rating", 4, null, null, "5.5.0", "manual", "k-manual")!.Source == "app-manual", "manual source maps to app-manual");
            Assert(FeedbackSubmit.Create("rating", 4, null, null, "5.5.0", "invite", "k-invite")!.Source == "app-invite", "invite source maps to app-invite");
            Assert(FeedbackSubmit.Create("rating", 4, null, null, "5.5.0", "bogus", "k-bogus")!.Source == "app-manual", "unknown source defaults to app-manual not web");

            Assert(FeedbackSubmit.Create("rating", 0, null, null, "5.5.0", "app") == null, "stars below 1 rejected");
            Assert(FeedbackSubmit.Create("rating", 6, null, null, "5.5.0", "app") == null, "stars above 5 rejected");
            Assert(FeedbackSubmit.Create("", null, null, null, "5.5.0", "app") == null, "empty kind rejected");
            Assert(FeedbackSubmit.Create("other", null, null, null, "5.5.0", "app") == null, "fully empty feedback rejected");

            var tagsOnly = FeedbackSubmit.Create("bug", null, new[] { "自动更新" }, null, "5.5.0", "app-manual");
            Assert(tagsOnly != null, "tags-only feedback allowed");
            var starsOnly = FeedbackSubmit.Create("rating", 3, null, null, "5.5.0", "app-manual");
            Assert(starsOnly != null, "stars-only feedback allowed");
            Assert(starsOnly!.Note == null, "stars-only has no note");

            // 标签不再在第 8 个静默截断（问卷最多 21 个，上限 32）
            var many = Enumerable.Range(0, 15).Select(i => $"标签{i}").ToArray();
            var manyPayload = FeedbackSubmit.Create("rating", 4, many, null, "5.5.0", "web");
            Assert(manyPayload != null && manyPayload.Tags.Length == 15, "more than 8 tags preserved (no silent truncation)");

            // 控制字符与超长清洗
            var cleaned = FeedbackSubmit.Create("suggestion", null, null, "a\u0001b\u0002c" + new string('长', 1200), "5.5.0", "web");
            Assert(cleaned!.Note!.Length == 1000 && !cleaned.Note.Contains('\u0001'), "note stripped of control chars and clamped to 1000");

            // 自动生成幂等键
            var auto = FeedbackSubmit.Create("other", null, null, "hi", "5.5.0", "app-manual");
            Assert(auto!.IdempotencyKey.Length >= 16, "auto idempotency key generated");

            // ───── JSON 序列化与内容哈希 ─────
            var json = FeedbackSubmit.SerializeJson(p!);
            Assert(json.Contains("\"idempotency_key\":\"key-1\""), "json has idempotency key");
            Assert(json.Contains("\"stars\":4") && json.Contains("\"tags\":[\"内存占用\"]"), "json carries stars and tags");
            Assert(json.Contains("\\n"), "newline escaped");
            var quoted = FeedbackSubmit.SerializeJson(FeedbackSubmit.Create("other", null, null, "quote \" back \\ tick", "1", "web")!);
            Assert(quoted.Contains("\\\"") && quoted.Contains("\\\\"), "quotes and backslashes escaped");
            var hash1 = FeedbackSubmit.ContentHash(p!);
            var hash2 = FeedbackSubmit.ContentHash(p! with { IdempotencyKey = "key-2" });
            Assert(hash1.Length == 64 && hash1 != hash2, "content hash binds exact bytes (key change changes hash)");
            Assert(hash1 == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant(),
                "content hash equals sha256 of the exact serialized request bytes");

            // ───── 本地队列：失败草稿落盘 + 读回 + 区分损坏/缺失 + 安全删除 ─────
            var path = FeedbackSubmit.SavePending(p!, dir);
            Assert(File.Exists(path) && path.Contains(Path.Combine("feedback", "pending")), "pending saved under feedback/pending");
            Assert(FeedbackSubmit.TryLoadPending(path, out var loaded, out var loadErr) && loaded != null && loaded.IdempotencyKey == "key-1" && loaded.Stars == 4 && loadErr == "",
                "pending round-trips with TryLoadPending");
            Assert(FeedbackSubmit.PendingPaths(dir).Length == 1, "one pending file listed");
            Assert(FeedbackSubmit.TryDeletePending(path, dir) && !File.Exists(path), "TryDeletePending deletes in-queue file");
            Assert(FeedbackSubmit.PendingPaths(dir).Length == 0, "pending list empty after delete");

            // 损坏文件：TryLoadPending 报 corrupt，重试不删除原件
            var badPath = Path.Combine(dir, "feedback", "pending", "broken.json");
            Directory.CreateDirectory(Path.GetDirectoryName(badPath)!);
            File.WriteAllText(badPath, "{not json");
            Assert(!FeedbackSubmit.TryLoadPending(badPath, out var badPayload, out var badErr) && badPayload == null && badErr == "corrupt", "corrupt pending reports corrupt");
            Assert(!FeedbackSubmit.TryLoadPending(Path.Combine(dir, "feedback", "pending", "missing.json"), out _, out var missErr) && missErr == "missing", "missing pending reports missing");
            var corruptRetry = FeedbackSender.RetrySingleAsync(badPath, dir).GetAwaiter().GetResult();
            Assert(!corruptRetry.Ok && corruptRetry.Kept && File.Exists(badPath), "retry keeps corrupt pending file");
            FeedbackSubmit.DeletePending(badPath);

            // 路径越界删除被拒绝
            var outsideFile = Path.Combine(dir, "outside.txt");
            File.WriteAllText(outsideFile, "keep");
            Assert(!FeedbackSubmit.TryDeletePending(outsideFile, dir) && File.Exists(outsideFile), "TryDeletePending refuses path outside queue");

            // 编辑草稿：新幂等键、新文件、旧文件删除；内容更新
            var editPayload = FeedbackSubmit.Create("rating", 2, new[] { "内存占用" }, "旧内容", "5.5.0", "manual", "edit-old");
            var editOldPath = FeedbackSubmit.SavePending(editPayload!, dir);
            var edited = FeedbackSubmit.EditPending(editOldPath, dir, "rating", 2, new[] { "内存占用" }, "新内容", "5.5.0");
            Assert(edited != null && edited.IdempotencyKey != "edit-old" && edited.Note == "新内容", "EditPending generates new key and content");
            Assert(!File.Exists(editOldPath), "EditPending removes old pending file after new saved");
            var pathsAfterEdit = FeedbackSubmit.PendingPaths(dir);
            Assert(pathsAfterEdit.Length == 1 && FeedbackSubmit.LoadPending(pathsAfterEdit[0])!.Note == "新内容", "edited draft persisted");
            foreach (var f in pathsAfterEdit) FeedbackSubmit.DeletePending(f);

            // 正式端点与离线覆盖分开验证；路径穿越幂等键被清洗
            Assert(FeedbackSubmit.DefaultEndpoint == "https://47.109.68.15:80/v1/feedback", "production feedback endpoint");
            var traversal = FeedbackSubmit.Create("other", null, null, "safe", "5.5.0", "app-manual", "..\\..\\evil/key");
            Assert(traversal != null && !traversal.IdempotencyKey.Contains('.') && !traversal.IdempotencyKey.Contains('/') && !traversal.IdempotencyKey.Contains('\\'),
                "idempotency key sanitized against path traversal");
            var savedTrav = FeedbackSubmit.SavePending(traversal!, dir);
            Assert(Path.GetDirectoryName(savedTrav) == Path.Combine(dir, "feedback", "pending"),
                "pending path stays inside feedback/pending");
            FeedbackSubmit.DeletePending(savedTrav);

            // 环境变量端点校验：拒绝非回环明文 http
            var oldEp = Environment.GetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT");
            var oldTimeout = FeedbackSender.TimeoutForTest;
            try
            {
                Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", null);
                Assert(FeedbackSubmit.Endpoint == FeedbackSubmit.DefaultEndpoint, "default endpoint active without override");
                Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", "off");
                Assert(!FeedbackSubmit.IsConfigured, "explicit offline override");
                Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", "http://example.com/v1/feedback");
                Assert(!FeedbackSubmit.IsConfigured, "non-loopback plaintext http endpoint rejected");
                Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", "http://127.0.0.1:18766/v1/feedback");
                Assert(FeedbackSubmit.IsConfigured, "loopback http endpoint accepted for local testing");
                Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", "https://example.com/v1/feedback");
                Assert(FeedbackSubmit.IsConfigured, "https endpoint accepted");
            }
            finally
            {
                Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", oldEp);
                FeedbackSender.TimeoutForTest = oldTimeout;
            }

            RunSenderTests(dir);

            // ───── 邀请状态机 ─────
            RunInviteTests(dir);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        Console.WriteLine($"PASS feedback-submit: {_checks} checks, temp dir + loopback fake server only, no external network");
        return 0;
    }

    private sealed class FakeServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly System.Collections.Concurrent.ConcurrentQueue<Action<HttpListenerContext>> _queue = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly int _port;
        public string BaseUrl => $"http://127.0.0.1:{_port}";

        public FakeServer()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            _port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener.Prefixes.Add(BaseUrl + "/");
            _listener.Start();
            _ = Task.Run(Loop);
        }

        public void Enqueue(int status, string? body, string contentType = "application/json; charset=utf-8", int delayMs = 0)
        {
            _queue.Enqueue(ctx =>
            {
                if (delayMs > 0) Thread.Sleep(delayMs);
                try
                {
                    ctx.Response.StatusCode = status;
                    ctx.Response.ContentType = contentType;
                    var bytes = Encoding.UTF8.GetBytes(body ?? "");
                    ctx.Response.ContentLength64 = bytes.Length;
                    if (bytes.Length > 0) ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                }
                catch { }
                finally { try { ctx.Response.Close(); } catch { } }
            });
        }

        private async Task Loop()
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync(); }
                catch { break; }
                if (_queue.TryDequeue(out var handler)) handler(ctx);
                else
                {
                    try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            try { _listener.Close(); } catch { }
            _cts.Dispose();
        }
    }

    private static string ReceiptJson(FeedbackSubmit.Payload payload, bool duplicate = false, bool saved = true, bool ok = true) =>
        $"{{\"ok\":{(ok ? "true" : "false")},\"saved\":{(saved ? "true" : "false")},\"duplicate\":{(duplicate ? "true" : "false")},\"idempotency_key\":\"{payload.IdempotencyKey}\",\"content_hash\":\"{FeedbackSubmit.ContentHash(payload)}\"}}";

    private static void RunSenderTests(string dir)
    {
        var oldEp = Environment.GetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT");
        var oldTimeout = FeedbackSender.TimeoutForTest;
        var data = Path.Combine(dir, "sender");
        Directory.CreateDirectory(data);
        try
        {
            FeedbackSender.TimeoutForTest = TimeSpan.FromSeconds(12);
            var payload = FeedbackSubmit.Create("rating", 4, new[] { "自动隐藏" }, "回执测试", "5.5.0", "manual", "recv-1")!;

            // 1) 未配置端点：不发网、保存本地草稿；随后直发成功应清除同键同内容草稿
            Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", "off");
            var oUnconf = FeedbackSender.SendDetailedAsync(payload, data).GetAwaiter().GetResult();
            Assert(!oUnconf.Ok && oUnconf.Error == "unconfigured" && oUnconf.SavedLocally && FeedbackSubmit.PendingPaths(data).Length == 1,
                "unconfigured saves pending without network");
            using (var okServer = new FakeServer())
            {
                Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", okServer.BaseUrl + "/v1/feedback");
                okServer.Enqueue(201, ReceiptJson(payload));
                var oDirect = FeedbackSender.SendDetailedAsync(payload, data).GetAwaiter().GetResult();
                Assert(oDirect.Ok && FeedbackSubmit.PendingPaths(data).Length == 0, "direct success removes matching pending draft");
                // 重复提交同键同内容（409 duplicate saved）也视为成功且不重复入库
                okServer.Enqueue(409, ReceiptJson(payload, duplicate: true));
                var oDup = FeedbackSender.SendDetailedAsync(payload, data).GetAwaiter().GetResult();
                Assert(oDup.Ok, "409 duplicate with matching receipt is success");
            }

            // 2) 虚假成功/错误页/空体/异常 JSON/不匹配回执/409 明文 都不得报成功
            using (var fake = new FakeServer())
            {
                Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", fake.BaseUrl + "/v1/feedback");
                fake.Enqueue(200, "not saved", "text/plain");
                var r1 = FeedbackSender.SendDetailedAsync(payload, data).GetAwaiter().GetResult();
                Assert(!r1.Ok && r1.Error == "unverified" && r1.SavedLocally, "HTTP 200 plain 'not saved' rejected");

                fake.Enqueue(200, ReceiptJson(payload with { IdempotencyKey = "other-key" }));
                var r2 = FeedbackSender.SendDetailedAsync(payload, data).GetAwaiter().GetResult();
                Assert(!r2.Ok && r2.Error == "unverified", "HTTP 200 receipt with wrong idempotency key rejected");

                fake.Enqueue(200, $"{{\"ok\":true,\"saved\":true,\"idempotency_key\":\"{payload.IdempotencyKey}\",\"content_hash\":\"deadbeef\"}}");
                var r3 = FeedbackSender.SendDetailedAsync(payload, data).GetAwaiter().GetResult();
                Assert(!r3.Ok && r3.Error == "unverified", "HTTP 200 receipt with wrong content hash rejected");

                fake.Enqueue(200, "");
                var r4 = FeedbackSender.SendDetailedAsync(payload, data).GetAwaiter().GetResult();
                Assert(!r4.Ok && r4.Error == "unverified", "HTTP 200 empty body rejected");

                fake.Enqueue(200, "{bad json", "application/json");
                var r5 = FeedbackSender.SendDetailedAsync(payload, data).GetAwaiter().GetResult();
                Assert(!r5.Ok && r5.Error == "unverified", "HTTP 200 invalid JSON rejected");

                fake.Enqueue(409, "not saved", "text/plain");
                var r6 = FeedbackSender.SendDetailedAsync(payload, data).GetAwaiter().GetResult();
                Assert(!r6.Ok && r6.Error == "unverified", "HTTP 409 plain 'not saved' rejected");

                fake.Enqueue(409, "{\"ok\":false,\"saved\":false,\"duplicate\":false,\"error\":\"idempotency_conflict\"}");
                var r7 = FeedbackSender.SendDetailedAsync(payload, data).GetAwaiter().GetResult();
                Assert(!r7.Ok && r7.Error == "conflict" && r7.Conflict && !r7.SavedLocally, "409 idempotency conflict rejected as not saved");

                fake.Enqueue(422, "{\"ok\":false,\"saved\":false,\"error\":\"empty_feedback\"}");
                var before422 = FeedbackSubmit.PendingPaths(data).Length;
                var r8 = FeedbackSender.SendDetailedAsync(payload, data).GetAwaiter().GetResult();
                Assert(!r8.Ok && r8.Error == "invalid" && !r8.SavedLocally && FeedbackSubmit.PendingPaths(data).Length == before422,
                    "422 rejected without adding pending file");

                fake.Enqueue(413, "{\"ok\":false,\"saved\":false,\"error\":\"too_large\"}");
                var r9 = FeedbackSender.SendDetailedAsync(payload, data).GetAwaiter().GetResult();
                Assert(!r9.Ok && r9.Error == "too_large" && !r9.SavedLocally, "413 rejected without saving pending");

                fake.Enqueue(429, "{\"ok\":false,\"saved\":false,\"error\":\"rate_limited\"}");
                var r10 = FeedbackSender.SendDetailedAsync(payload, data).GetAwaiter().GetResult();
                Assert(!r10.Ok && r10.Error == "rate_limited" && r10.SavedLocally && FeedbackSubmit.PendingPaths(data).Length >= 1,
                    "429 reports saved locally");

                fake.Enqueue(500, "boom", "text/plain");
                var r11 = FeedbackSender.SendDetailedAsync(payload, data).GetAwaiter().GetResult();
                Assert(!r11.Ok && r11.Error == "server_500" && r11.SavedLocally, "500 reports saved locally");

                // 取消（模拟关闭卡片）：保存草稿并标记 cancelled
                fake.Enqueue(200, ReceiptJson(payload), delayMs: 400);
                using (var cts = new CancellationTokenSource(80))
                {
                    var rCancel = FeedbackSender.SendDetailedAsync(payload, data, cts.Token).GetAwaiter().GetResult();
                    Assert(!rCancel.Ok && rCancel.Error == "cancelled" && rCancel.SavedLocally, "cancellation saves pending and reports cancelled");
                }
                // 超时：不触发调用方 token，用缩短的测试超时
                FeedbackSender.TimeoutForTest = TimeSpan.FromMilliseconds(150);
                fake.Enqueue(200, ReceiptJson(payload), delayMs: 500);
                var rTimeout = FeedbackSender.SendDetailedAsync(payload, data).GetAwaiter().GetResult();
                Assert(!rTimeout.Ok && rTimeout.Error == "timeout" && rTimeout.SavedLocally, "timeout reports timeout and saved locally");
                FeedbackSender.TimeoutForTest = TimeSpan.FromSeconds(12);
            }

            // 3) 写盘失败：dataDir 是文件（无法创建子目录），不得声称已保存
            var badDataFile = Path.Combine(dir, "not-a-dir.txt");
            File.WriteAllText(badDataFile, "x");
            Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", "off");
            var oSaveFail = FeedbackSender.SendDetailedAsync(payload, badDataFile).GetAwaiter().GetResult();
            Assert(!oSaveFail.Ok && oSaveFail.Error == "save_failed" && !oSaveFail.SavedLocally, "disk write failure reports not saved");

            // 4) 保留队列测试：422 时既有 pending 保留；重试成功只删对应项
            var retryData = Path.Combine(dir, "retry");
            Directory.CreateDirectory(retryData);
            var p1 = FeedbackSubmit.Create("rating", 5, null, "重试成功项", "5.5.0", "manual", "retry-a")!;
            var p2 = FeedbackSubmit.Create("suggestion", null, new[] { "剪贴板" }, "重试失败项", "5.5.0", "invite", "retry-b")!;
            var pa = FeedbackSubmit.SavePending(p1, retryData);
            var pb = FeedbackSubmit.SavePending(p2, retryData);
            using (var retryServer = new FakeServer())
            {
                Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", retryServer.BaseUrl + "/v1/feedback");
                // RetryPendingDetailed 按文件路径排序；先返回成功再返回 422
                retryServer.Enqueue(201, ReceiptJson(p1));
                retryServer.Enqueue(422, "{\"ok\":false,\"saved\":false,\"error\":\"empty_feedback\"}");
                var report = FeedbackSender.RetryPendingDetailedAsync(retryData).GetAwaiter().GetResult();
                Assert(report.Items.Count == 2 && report.Sent == 1 && report.Left == 1, $"partial retry report sent={report.Sent} left={report.Left}");
                var remaining = FeedbackSubmit.PendingPaths(retryData);
                Assert(remaining.Length == 1 && !File.Exists(pa), "successful retry deletes only matching pending item; failed kept");
                Assert(!report.Items.Any(i => i.Ok && i.Error != ""), "report consistent");
            }
            foreach (var f in FeedbackSubmit.PendingPaths(retryData)) FeedbackSubmit.DeletePending(f);

            // 4b) 设置页单项重试：409 冲突 / 413 / 422 / 500 一律保留草稿且内容不被改写
            foreach (var (code, body, err) in new[]
            {
                (409, "{\"ok\":false,\"saved\":false,\"error\":\"idempotency_conflict\"}", "conflict"),
                (413, "{\"error\":\"too_large\"}", "too_large"),
                (422, "{\"error\":\"empty_feedback\"}", "invalid"),
                (500, "boom", "server_500"),
            })
            {
                using var rs = new FakeServer();
                Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", rs.BaseUrl + "/v1/feedback");
                rs.Enqueue(code, body, code == 500 ? "text/plain" : "application/json; charset=utf-8");
                var pk = FeedbackSubmit.Create("suggestion", 3, new[] { "其他" }, "single-retry-" + code, "5.5.0", "manual", "single-key-" + code)!;
                var pPath = FeedbackSubmit.SavePending(pk, retryData);
                var one = FeedbackSender.RetrySingleAsync(pPath, retryData).GetAwaiter().GetResult();
                Assert(!one.Ok && one.Error == err && one.Kept && one.SavedLocally && File.Exists(pPath)
                    && FeedbackSubmit.TryLoadPending(pPath, out var still, out _) && still != null && still.IdempotencyKey == pk.IdempotencyKey,
                    $"RetrySingleAsync {code} keeps draft on disk with original key");
                Assert(FeedbackSubmit.TryDeletePending(pPath, retryData, pk), "cleanup single retry draft");
            }
            Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", "off");

            // 4c) SavedLocally/PendingPath 与磁盘一致 + 同键异内容拒绝 + 编辑换键只留一份
            using (var contractSrv = new FakeServer())
            {
                Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", contractSrv.BaseUrl + "/v1/feedback");
                var c1 = FeedbackSubmit.Create("rating", 4, new[] { "自动隐藏" }, "contract-draft", "5.5.0", "manual", "contract-key-1")!;
                contractSrv.Enqueue(500, "boom", "text/plain");
                var f1 = FeedbackSender.SendDetailedAsync(c1, retryData).GetAwaiter().GetResult();
                Assert(!f1.Ok && f1.SavedLocally && f1.PendingPath != null && File.Exists(f1.PendingPath)
                    && f1.PendingPath == FeedbackSubmit.PendingPathFor(c1, retryData), "500 SavedLocally and PendingPath match disk file");
                var sameKeyOther = c1 with { Note = "different content with same key" };
                bool conflictThrow = false;
                try { FeedbackSubmit.SavePending(sameKeyOther, retryData); } catch (IOException) { conflictThrow = true; }
                Assert(conflictThrow, "SavePending rejects different content reusing an existing key");
                contractSrv.Enqueue(201, ReceiptJson(c1));
                var f2 = FeedbackSender.SendDetailedAsync(c1, retryData).GetAwaiter().GetResult();
                Assert(f2.Ok && !f2.SavedLocally && f2.PendingPath == null && FeedbackSubmit.PendingPaths(retryData).Length == 0,
                    "unchanged retry with same key succeeds and removes draft");
                // 编辑后未改内容 EditPending 返回同键旧文件；改内容才换键
                var savedC = FeedbackSubmit.EditPending(
                    FeedbackSubmit.SavePending(c1, retryData), retryData, "rating", 4, c1.Tags, c1.Note, "5.5.0", c1);
                Assert(savedC != null && savedC.IdempotencyKey == c1.IdempotencyKey, "EditPending unchanged content keeps key");
                foreach (var f in FeedbackSubmit.PendingPaths(retryData)) FeedbackSubmit.DeletePending(f);
            }

            // 5) 取消重试保留剩余项
            var cancelData = Path.Combine(dir, "retry-cancel");
            Directory.CreateDirectory(cancelData);
            var pc = FeedbackSubmit.Create("other", null, null, "取消项", "5.5.0", "manual", "cancel-a")!;
            FeedbackSubmit.SavePending(pc, cancelData);
            using (var slow = new FakeServer())
            {
                Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", slow.BaseUrl + "/v1/feedback");
                slow.Enqueue(201, ReceiptJson(pc), delayMs: 400);
                using var cts = new CancellationTokenSource(80);
                var rep = FeedbackSender.RetryPendingDetailedAsync(cancelData, cts.Token).GetAwaiter().GetResult();
                Assert(rep.Cancelled && FeedbackSubmit.PendingPaths(cancelData).Length == 1, "cancelled retry keeps pending item");
            }
            foreach (var f in FeedbackSubmit.PendingPaths(cancelData)) FeedbackSubmit.DeletePending(f);
        }
        finally
        {
            awaitRetryFinish();
            Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", oldEp);
            FeedbackSender.TimeoutForTest = oldTimeout;
        }
    }

    // 让延迟响应的后台任务自然收尾，避免临时端口被过快关闭影响其他测试（旧版本已无外部连接）。
    private static void awaitRetryFinish() => Thread.Sleep(10);

    private static FeedbackInvites NewUsedInvite(string dir, string version, DateTime day, Func<DateTime>? now = null)
    {
        var inv = new FeedbackInvites(dir, version, now ?? (() => day));
        // 累计有效使用超过门槛（10 分钟）；单次调用上限 300 秒，调用 2 次。
        inv.RecordUsage(day, TimeSpan.FromSeconds(300));
        inv.RecordUsage(day, TimeSpan.FromSeconds(300));
        return inv;
    }

    private static void RunInviteTests(string dir)
    {
        var inviteDir = Path.Combine(dir, "invite");
        FeedbackInvites Make(Func<DateTime>? now = null) => new(inviteDir, "5.5.0", now);
        var day0 = new DateTime(2026, 12, 1);
        DateTime today = day0;
        var inv = Make(() => today);

        Assert(!inv.ShouldInviteNow(), "not invited on first day");
        today = day0.AddDays(1); inv = Make(() => today);
        Assert(!inv.ShouldInviteNow(), "not invited on second day");
        today = day0.AddDays(2);
        inv = Make(() => today);
        Assert(!inv.ShouldInviteNow(), "3 days but insufficient usage time not invited");
        inv.RecordUsage(day0.AddHours(10), TimeSpan.FromSeconds(300));
        inv.RecordUsage(day0.AddHours(10), TimeSpan.FromSeconds(300));
        Assert(inv.ShouldInviteNow(), "invited after 3 distinct days and >=10min effective usage");

        // 跨午夜活跃天数：23:50 -> 次日 00:10 计为不同自然日
        var midDir = Path.Combine(dir, "invite-midnight");
        var t = new DateTime(2026, 12, 1, 23, 50, 0);
        var mid = new FeedbackInvites(midDir, "5.5.0", () => t);
        mid.RecordUsage(t, TimeSpan.FromSeconds(300));
        Assert(mid.Snapshot.ActiveDays == 1 && mid.Snapshot.ActiveSeconds == 300, "midnight: day1 counted");
        t = new DateTime(2026, 12, 2, 0, 10, 0);
        mid.RecordUsage(t, TimeSpan.FromSeconds(300));
        mid.RecordUsage(t, TimeSpan.FromSeconds(300)); // total 900s >= 600s, days=2
        Assert(mid.Snapshot.ActiveDays == 2 && mid.ShouldInviteNow() == false, "midnight: second calendar day counted, still <3 days");
        t = new DateTime(2026, 12, 2, 0, 20, 0);
        mid.RecordUsage(t, TimeSpan.FromSeconds(60)); // same day no extra day
        Assert(mid.Snapshot.ActiveDays == 2, "same day extra usage does not add day");
        t = new DateTime(2026, 12, 3, 0, 5, 0);
        mid.RecordUsage(t, TimeSpan.FromSeconds(60));
        Assert(mid.Snapshot.ActiveDays == 3 && mid.ShouldInviteNow(), "midnight: third distinct day + usage allows invite");

        // 默认每版本只问一次；普通关闭（未点稍后）不会重问
        inv.MarkInvited();
        Assert(inv.Snapshot.AsksInVersion == 1, "first invite counted");
        Assert(!inv.ShouldInviteNow(), "cooldown right after invite");
        Assert(!Make(() => day0.AddDays(30)).ShouldInviteNow(), "normal close never re-asks in same version");
        // 补丁版本 5.5.1 与 5.5.0 同桶，不立即重问
        var invPatch = new FeedbackInvites(inviteDir, "5.5.1", () => today);
        Assert(!invPatch.ShouldInviteNow(), "patch version shares bucket with minor version");

        // 明确「稍后再说」：7 天内不问，满 7 天允许再问一次，之后不再问
        var snoozeDir = Path.Combine(dir, "invite-snooze");
        DateTime ts = day0;
        var s1 = new FeedbackInvites(snoozeDir, "5.5.0", () => ts);
        s1.RecordUsage(ts, TimeSpan.FromSeconds(300));
        s1.RecordUsage(ts, TimeSpan.FromSeconds(300));
        ts = day0.AddDays(1); var s2 = new FeedbackInvites(snoozeDir, "5.5.0", () => ts);
        s2.RecordUsage(ts, TimeSpan.FromSeconds(300)); s2.RecordUsage(ts, TimeSpan.FromSeconds(300));
        ts = day0.AddDays(2); var s3 = new FeedbackInvites(snoozeDir, "5.5.0", () => ts);
        s3.RecordUsage(ts, TimeSpan.FromSeconds(300)); s3.RecordUsage(ts, TimeSpan.FromSeconds(300));
        Assert(s3.ShouldInviteNow(), "snooze fixture eligible");
        s3.MarkInvited();
        s3.MarkSnoozed();
        Assert(s3.Snapshot.AsksInVersion == 1, "snooze does not double-count ask");
        ts = day0.AddDays(2 + 6);
        var s6 = new FeedbackInvites(snoozeDir, "5.5.0", () => ts);
        Assert(!s6.ShouldInviteNow(), "snooze cooldown blocks at 6 days");
        ts = day0.AddDays(2 + 7);
        var s7 = new FeedbackInvites(snoozeDir, "5.5.0", () => ts);
        Assert(s7.ShouldInviteNow(), "snooze allows one follow-up at 7 days");
        s7.MarkInvited();
        Assert(s7.Snapshot.AsksInVersion == 2 && !s7.ShouldInviteNow(), "at most 2 asks (initial + one snooze) per version");
        ts = day0.AddDays(2 + 30);
        Assert(!new FeedbackInvites(snoozeDir, "5.5.0", () => ts).ShouldInviteNow(), "no third ask after snooze follow-up");

        // 不点稍后、直接关闭：即使等待也不重问（已由 normal close 覆盖）
        // 「不再提醒」跨版本永久生效
        var inv2 = Make(() => today);
        inv2.MarkNeverAgain();
        today = day0.AddYears(1);
        var inv3 = Make(() => today);
        Assert(!inv3.ShouldInviteNow(), "never-again persists across versions");

        // 提交过评价后不再打扰
        var inv4 = Make(() => today);
        inv4.MarkRated();
        Assert(!inv4.ShouldInviteNow(), "rated users are not re-invited");

        // 新版本恢复邀请资格（仍需满足使用门槛）
        var dir5 = Path.Combine(dir, "invite2");
        DateTime t5 = new(2026, 12, 1);
        var inv5 = new FeedbackInvites(dir5, "5.5.0", () => t5);
        inv5.RecordUsage(t5, TimeSpan.FromSeconds(300)); inv5.RecordUsage(t5, TimeSpan.FromSeconds(300));
        t5 = new DateTime(2026, 12, 2);
        inv5 = new FeedbackInvites(dir5, "5.5.0", () => t5);
        inv5.RecordUsage(t5, TimeSpan.FromSeconds(300)); inv5.RecordUsage(t5, TimeSpan.FromSeconds(300));
        t5 = new DateTime(2026, 12, 3);
        inv5 = new FeedbackInvites(dir5, "5.5.0", () => t5);
        inv5.RecordUsage(t5, TimeSpan.FromSeconds(300)); inv5.RecordUsage(t5, TimeSpan.FromSeconds(300));
        Assert(inv5.ShouldInviteNow(), "fresh version invites again");
        inv5.MarkInvited();
        var inv6 = new FeedbackInvites(dir5, "5.6.0", () => t5);
        inv6.RecordUsage(t5, TimeSpan.FromSeconds(300)); inv6.RecordUsage(t5, TimeSpan.FromSeconds(300));
        Assert(inv6.ShouldInviteNow(), "new minor version re-arms invitation");

        // 状态跨进程保留（重新构造读回）
        inv6.MarkInvited();
        var inv8 = new FeedbackInvites(dir5, "5.6.0", () => t5);
        Assert(!inv8.ShouldInviteNow(), "invited state persisted to disk");

        // 门禁：未配置服务/锁屏/专注/全屏/无前台/隐藏/点击穿透/snapshot/交互打断
        Assert(FeedbackInviteGate.CanInvite(true, true, false, false, false, true, false, false, false, false), "gate allows unobstructed configured state");
        Assert(!FeedbackInviteGate.CanInvite(false, true, false, false, false, true, false, false, false, false), "gate blocks when service unconfigured");
        Assert(!FeedbackInviteGate.CanInvite(true, true, true, false, false, true, false, false, false, false), "gate blocks locked session");
        Assert(!FeedbackInviteGate.CanInvite(true, true, false, true, false, true, false, false, false, false), "gate blocks focus mode");
        Assert(!FeedbackInviteGate.CanInvite(true, true, false, false, true, true, false, false, false, false), "gate blocks fullscreen");
        Assert(!FeedbackInviteGate.CanInvite(true, true, false, false, false, false, false, false, false, false), "gate blocks missing foreground");
        Assert(!FeedbackInviteGate.CanInvite(true, true, false, false, false, true, true, false, false, false), "gate blocks hidden island");
        Assert(!FeedbackInviteGate.CanInvite(true, true, false, false, false, true, false, true, false, false), "gate blocks click-lock");
        Assert(!FeedbackInviteGate.CanInvite(true, true, false, false, false, true, false, false, true, false), "gate blocks snapshot mode");
        Assert(!FeedbackInviteGate.CanInvite(true, true, false, false, false, true, false, false, false, true), "gate blocks active interaction");
    }
}
