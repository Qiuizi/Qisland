using System.IO;
using Qisland.Core;

namespace Qisland.App.Tests;

/// <summary>
/// 反馈提交与邀请状态机的单元测试：载荷校验、清洗、队列落盘/恢复，
/// 以及邀请触发条件（3 天 / 每版本一次 / 稍后冷静期 / 永久关闭 / 提交过不再打扰）。
/// 全部用临时目录，不联网，不触碰真实 DataDir。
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
            // ───── 载荷创建与校验 ─────
            var p = FeedbackSubmit.Create("rating", 4, new[] { "内存占用", "内存占用", "" }, "  好用\n第二行 ", "5.5.0", "app-invite", "key-1");
            Assert(p is { Stars: 4, Kind: "rating" }, "valid rating payload");
            Assert(p!.Tags.Length == 1 && p.Tags[0] == "内存占用", "tags deduped and cleaned");
            Assert(p.Note == "好用\n第二行", "note trimmed");
            Assert(p.IdempotencyKey == "key-1", "idempotency key preserved");

            Assert(FeedbackSubmit.Create("rating", 0, null, null, "5.5.0", "app") == null, "stars below 1 rejected");
            Assert(FeedbackSubmit.Create("rating", 6, null, null, "5.5.0", "app") == null, "stars above 5 rejected");
            Assert(FeedbackSubmit.Create("", null, null, null, "5.5.0", "app") == null, "empty kind rejected");
            Assert(FeedbackSubmit.Create("other", null, null, null, "5.5.0", "app") == null, "fully empty feedback rejected");

            var tagsOnly = FeedbackSubmit.Create("bug", null, new[] { "自动更新" }, null, "5.5.0", "app-manual");
            Assert(tagsOnly != null, "tags-only feedback allowed");
            var starsOnly = FeedbackSubmit.Create("rating", 3, null, null, "5.5.0", "app-manual");
            Assert(starsOnly != null, "stars-only feedback allowed");
            Assert(starsOnly!.Note == null, "stars-only has no note");

            // 控制字符与超长清洗
            var cleaned = FeedbackSubmit.Create("suggestion", null, null, "a\u0001b\u0002c" + new string('长', 1200), "5.5.0", "web");
            Assert(cleaned!.Note!.Length == 1000 && !cleaned.Note.Contains('\u0001'), "note stripped of control chars and clamped to 1000");

            // 自动生成幂等键
            var auto = FeedbackSubmit.Create("other", null, null, "hi", "5.5.0", "app-manual");
            Assert(auto!.IdempotencyKey.Length >= 16, "auto idempotency key generated");

            // ───── JSON 序列化 ─────
            var json = FeedbackSubmit.SerializeJson(p!);
            Assert(json.Contains("\"idempotency_key\":\"key-1\""), "json has idempotency key");
            Assert(json.Contains("\"stars\":4") && json.Contains("\"tags\":[\"内存占用\"]"), "json carries stars and tags");
            Assert(json.Contains("\\n"), "newline escaped");
            var quoted = FeedbackSubmit.SerializeJson(FeedbackSubmit.Create("other", null, null, "quote \" back \\ tick", "1", "web")!);
            Assert(quoted.Contains("\\\"") && quoted.Contains("\\\\"), "quotes and backslashes escaped");

            // ───── 本地队列：失败草稿落盘 + 读回 + 删除 ─────
            var path = FeedbackSubmit.SavePending(p!, dir);
            Assert(File.Exists(path) && path.Contains(Path.Combine("feedback", "pending")), "pending saved under feedback/pending");
            var loaded = FeedbackSubmit.LoadPending(path);
            Assert(loaded != null && loaded.IdempotencyKey == "key-1" && loaded.Stars == 4, "pending round-trips");
            Assert(FeedbackSubmit.PendingPaths(dir).Length == 1, "one pending file listed");
            FeedbackSubmit.DeletePending(path);
            Assert(FeedbackSubmit.PendingPaths(dir).Length == 0 && !File.Exists(path), "pending deleted");

            // 损坏的队列文件被读回时安全返回 null
            var badPath = Path.Combine(dir, "feedback", "pending", "broken.json");
            Directory.CreateDirectory(Path.GetDirectoryName(badPath)!);
            File.WriteAllText(badPath, "{not json");
            Assert(FeedbackSubmit.LoadPending(badPath) == null, "corrupt pending returns null");
            FeedbackSubmit.DeletePending(badPath);

            // 默认未配置端点，绝不发往占位域名；路径穿越幂等键被清洗
            Assert(FeedbackSubmit.DefaultEndpoint == "", "default endpoint is empty when unconfigured");
            var traversal = FeedbackSubmit.Create("other", null, null, "safe", "5.5.0", "app-manual", "..\\..\\evil/key");
            Assert(traversal != null && !traversal.IdempotencyKey.Contains('.') && !traversal.IdempotencyKey.Contains('/') && !traversal.IdempotencyKey.Contains('\\'),
                "idempotency key sanitized against path traversal");
            var savedTrav = FeedbackSubmit.SavePending(traversal!, dir);
            Assert(Path.GetDirectoryName(savedTrav) == Path.Combine(dir, "feedback", "pending"),
                "pending path stays inside feedback/pending");
            FeedbackSubmit.DeletePending(savedTrav);

            // 环境变量端点校验：拒绝非回环明文 http
            var oldEp = Environment.GetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT");
            try
            {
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
            }

            // ───── 邀请状态机 ─────
            var inviteDir = Path.Combine(dir, "invite");
            FeedbackInvites Make(Func<DateTime>? now = null) => new(inviteDir, "5.5.0", now);
            var day0 = new DateTime(2026, 12, 1);
            DateTime today = day0;
            var inv = Make(() => today);

            Assert(!inv.ShouldInviteNow(), "not invited on first day");
            today = day0.AddDays(1); inv = Make(() => today);
            Assert(!inv.ShouldInviteNow(), "not invited on second day");
            today = day0.AddDays(2); inv = Make(() => today);
            Assert(inv.ShouldInviteNow(), "invited on third distinct day");

            inv.MarkInvited();
            inv.MarkSnoozed(); // 稍后再说不重复计次
            Assert(inv.Snapshot.AsksInVersion == 1, "snooze does not double-count ask");
            Assert(!inv.ShouldInviteNow(), "cooldown right after invite");
            // 补丁版本 5.5.1 与 5.5.0 同桶，不立即重问
            var invPatch = new FeedbackInvites(inviteDir, "5.5.1", () => today);
            Assert(!invPatch.ShouldInviteNow(), "patch version shares bucket with minor version");
            // 同版本 7 天后可以再问一次（「稍后」冷静期过后）
            today = day0.AddDays(2 + 10);
            inv = Make(() => today);
            Assert(inv.ShouldInviteNow(), "second ask allowed after snooze");
            inv.MarkInvited();
            inv = Make(() => today);
            Assert(!inv.ShouldInviteNow(), "at most two asks per version");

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

            // 新大版本恢复邀请资格
            var dir5 = Path.Combine(dir, "invite2");
            DateTime t5 = new(2026, 12, 1);
            var inv5 = new FeedbackInvites(dir5, "5.5.0", () => t5);
            t5 = new DateTime(2026, 12, 2);
            inv5 = new FeedbackInvites(dir5, "5.5.0", () => t5);
            t5 = new DateTime(2026, 12, 3);
            inv5 = new FeedbackInvites(dir5, "5.5.0", () => t5);
            Assert(inv5.ShouldInviteNow(), "fresh version invites again");
            inv5.MarkInvited();
            var inv6 = new FeedbackInvites(dir5, "5.6.0", () => t5);
            Assert(inv6.ShouldInviteNow(), "new major version re-arms invitation");

            // 状态跨进程保留（重新构造读回）
            var inv7 = new FeedbackInvites(dir5, "5.6.0", () => t5);
            inv7.MarkInvited();
            var inv8 = new FeedbackInvites(dir5, "5.6.0", () => t5);
            Assert(!inv8.ShouldInviteNow(), "invited state persisted to disk");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        Console.WriteLine($"PASS feedback-submit: {_checks} checks, temp dir only, no network");
        return 0;
    }
}
