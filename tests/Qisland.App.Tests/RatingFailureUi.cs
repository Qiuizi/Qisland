using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Qisland.App;
using Qisland.Core;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace Qisland.App.Tests;

/// <summary>
/// 评分卡片失败路径与草稿契约回归：真实 WPF 控件 + TextComposition 输入 + InvokePattern 点击。
/// 既可在 Qisland.App.Tests 内以 --rating-failure-ui 运行，也可编译为独立探针直接验证便携包 DLL。
/// </summary>
internal static class RatingFailureUi
{
    private static int _passed;
    private static int _failed;

    private static void Check(bool cond, string label)
    {
        if (cond) _passed++;
        else
        {
            _failed++;
            Console.WriteLine("FAIL_CHECK " + label);
            Console.Out.Flush();
        }
    }

    internal static int Run()
    {
        if (System.Threading.Thread.CurrentThread.GetApartmentState() != System.Threading.ApartmentState.STA)
            throw new InvalidOperationException("RatingFailureUi must run on STA thread.");
        var oldDataDir = App.DataDir;
        var oldEndpoint = Environment.GetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT");
        var oldTimeout = FeedbackSender.TimeoutForTest;
        var oldSync = SynchronizationContext.Current;
        var root = Path.Combine(Path.GetTempPath(), "qisland-rating-ui-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(root);
        Console.OutputEncoding = new UTF8Encoding(false);
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

        using var server = new FakeServer();
        var app = Application.Current as App ?? new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var island = new IslandWindow(new ActivityStore(), warmIcons: false);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var windowField = typeof(App).GetField("_window", flags)!;
        var prevWindow = windowField.GetValue(app);
        windowField.SetValue(app, island);
        typeof(IslandWindow).GetField("_hidden", flags)!.SetValue(island, false);
        island.RatingInvites = new FeedbackInvites(Path.Combine(root, "invites-main"), "5.5.0");

        try
        {
            foreach (var source in new[] { "manual", "invite" })
            {
                RunFailureCase(island, server, root, source, "unconfigured", CaseKind.Unconfigured);
                RunFailureCase(island, server, root, source, "offline", CaseKind.Offline);
                RunFailureCase(island, server, root, source, "timeout", CaseKind.Timeout);
                RunFailureCase(island, server, root, source, "rate429", CaseKind.RateLimited);
                RunFailureCase(island, server, root, source, "reject422", CaseKind.Reject422);
                RunFailureCase(island, server, root, source, "tooLarge413", CaseKind.TooLarge413);
                RunFailureCase(island, server, root, source, "conflict409", CaseKind.Conflict409);
                RunFailureCase(island, server, root, source, "unverified", CaseKind.Unverified);
                RunFailureCase(island, server, root, source, "server500", CaseKind.Server500);
                RunFailureCase(island, server, root, source, "saveFailed", CaseKind.SaveFailed);
                RunInFlightGuard(island, server, root, source);
                RunCloseDuringSend(island, server, root, source);
                RunCloseDuringSendFailure(island, server, root, source);
                RunDraftRetryFlow(island, server, root, source);
                RunInviteActionsAfterFailure(island, server, root, source);
            }
            RunCancelDraftFlow(island, server, root);
            RunSettingsRetryAndDedupe(server, root);
        }
        catch (Exception ex)
        {
            Check(false, "unhandled scenario exception: " + ex.GetType().Name + " " + ex.Message);
        }
        finally
        {
            try { Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", oldEndpoint); } catch { }
            FeedbackSender.TimeoutForTest = oldTimeout;
            App.DataDir = oldDataDir;
            SynchronizationContext.SetSynchronizationContext(oldSync);
            try { windowField.SetValue(app, prevWindow); } catch { }
            try { island.Close(); } catch { }
            try { Directory.Delete(root, recursive: true); } catch { }
        }

        Console.WriteLine($"RATING_FAILURE_UI_RESULT passed={_passed} failed={_failed}");
        Console.Out.Flush();
        return _failed == 0 ? 0 : 1;
    }

    private enum CaseKind
    {
        Unconfigured, Offline, Timeout, RateLimited, Reject422, TooLarge413, Conflict409, Unverified, Server500, SaveFailed,
    }

    private static string CaseDir(string root, string name)
    {
        var dir = Path.Combine(root, name);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void ForceClose(IslandWindow island)
    {
        try
        {
            var close = island.FindRatingButton("Close");
            if (close != null) InvokeButton(close);
        }
        catch { }
        if (island.RatingSheetOpen)
        {
            try
            {
                var m = typeof(IslandWindow).GetMethod("ReturnFromTools", BindingFlags.Instance | BindingFlags.NonPublic);
                m?.Invoke(island, null);
            }
            catch { }
        }
        Pump(60);
    }

    private static void RunFailureCase(IslandWindow island, FakeServer server, string root, string source, string tag, CaseKind kind)
    {
        var label = $"{source}/{tag}";
        var dir = CaseDir(root, "case-" + label.Replace('/', '-'));
        App.DataDir = dir;
        try
        {
            ForceClose(island);
            var invites = new FeedbackInvites(Path.Combine(root, "inv-" + label.Replace('/', '-')), "5.5.0");
            island.RatingInvites = invites;
            FeedbackSender.TimeoutForTest = TimeSpan.FromSeconds(8);

            string noteToken = "base-" + tag;
            switch (kind)
            {
                case CaseKind.Unconfigured:
                    Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", "off");
                    break;
                case CaseKind.Offline:
                    Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", "http://127.0.0.1:" + FreeClosedPort() + "/");
                    break;
                case CaseKind.SaveFailed:
                    Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", "off");
                    Directory.CreateDirectory(Path.Combine(dir, "feedback"));
                    File.WriteAllText(Path.Combine(dir, "feedback", "pending"), "not-a-directory");
                    break;
                case CaseKind.Timeout:
                    FeedbackSender.TimeoutForTest = TimeSpan.FromMilliseconds(450);
                    Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", server.BaseUrl + "/");
                    server.Enqueue(500, "slow", delayMs: 2200);
                    break;
                case CaseKind.RateLimited:
                    Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", server.BaseUrl + "/");
                    server.Enqueue(429, "{\"error\":\"rate\"}");
                    break;
                case CaseKind.Reject422:
                    Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", server.BaseUrl + "/");
                    server.Enqueue(422, "{\"error\":\"invalid\"}");
                    break;
                case CaseKind.TooLarge413:
                    Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", server.BaseUrl + "/");
                    server.Enqueue(413, "{\"error\":\"too_large\"}");
                    break;
                case CaseKind.Conflict409:
                    Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", server.BaseUrl + "/");
                    server.Enqueue(409, "{\"ok\":false,\"saved\":false,\"error\":\"idempotency_conflict\"}");
                    break;
                case CaseKind.Unverified:
                    Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", server.BaseUrl + "/");
                    server.Enqueue(200, "{\"ok\":true,\"saved\":true,\"duplicate\":false,\"idempotency_key\":\"wrong\",\"content_hash\":\"deadbeef\"}");
                    break;
                case CaseKind.Server500:
                    Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", server.BaseUrl + "/");
                    server.Enqueue(500, "{\"error\":\"boom\"}");
                    break;
            }

            Check(island.OpenRatingCard(source) == null, label + " card opens");
            var body = island.FindRatingNote();
            Check(body != null, label + " note box exists");
            if (body == null) return;
            var note = body;
            var submit = island.FindRatingButton("Submit")!;
            var later = island.FindRatingButton("Later")!;
            var never = island.FindRatingButton("Never");
            Check(later.IsEnabled && (source == "invite" ? never != null : never == null), label + " footer buttons initial state");

            // 提交前真实输入：TextComposition（非直接赋值 Text）与 InvokePattern 点击
            Check(TypeRealText(note, noteToken), label + " real text composition works before submit");
            Check(InvokeStar(island, 4), label + " star invoke works before submit");
            Check(InvokeChip(island, "性能"), label + " kind chip invoke works before submit");
            Check(InvokeChip(island, "内存占用"), label + " tag chip invoke works before submit");
            note.SelectAll();
            Check(TypeRealText(note, noteToken), label + " note content set through composition");

            Check(InvokeButton(submit), label + " submit invoke accepted");
            var finished = PumpUntil(() => !string.IsNullOrWhiteSpace(island.RatingStatusText()) && ButtonLabel(submit) == "提交", 8000);
            Check(finished, label + " send settled back to idle label, status=" + island.RatingStatusText());
            FeedbackSender.TimeoutForTest = TimeSpan.FromSeconds(8);
            var st = island.RatingStatusText();
            var drafts = FeedbackSubmit.PendingPaths(dir);

            bool expectDraft = kind is CaseKind.Unconfigured or CaseKind.Offline or CaseKind.Timeout
                or CaseKind.RateLimited or CaseKind.Unverified or CaseKind.Server500;
            Check(drafts.Length == (expectDraft ? 1 : 0), $"{label} disk draft count actual={drafts.Length} expected={(expectDraft ? 1 : 0)}");

            switch (kind)
            {
                case CaseKind.Unconfigured:
                    Check(st.Contains("已保存到本地草稿") && !st.Contains("未保存"), label + " unconfigured text truthful: " + st);
                    if (source == "manual") Check(st.Contains("邮件反馈"), label + " manual unconfigured mentions mail: " + st);
                    break;
                case CaseKind.Offline:
                case CaseKind.Timeout:
                    Check(st.Contains("已保存到本地草稿") && !st.Contains("未保存"), label + " network text truthful: " + st);
                    break;
                case CaseKind.RateLimited:
                    Check(st.Contains("已保存到本地草稿") && st.Contains("频繁"), label + " 429 text truthful: " + st);
                    break;
                case CaseKind.Unverified:
                    Check(st.Contains("未收到服务端确认") && st.Contains("已保存到本地草稿"), label + " unverified text separates server/local: " + st);
                    break;
                case CaseKind.Server500:
                    Check(st.Contains("已保存到本地草稿") && !st.Contains("未保存"), label + " 500 text matches saved draft: " + st);
                    Check(drafts.Length == 1 && FeedbackSubmit.LoadPending(drafts[0])?.Note == noteToken, label + " 500 draft content matches submitted note");
                    break;
                case CaseKind.Reject422:
                    Check(st.Contains("未保存") && !st.Contains("已保存"), label + " 422 text truthful: " + st);
                    break;
                case CaseKind.TooLarge413:
                    Check(st.Contains("未保存") && st.Contains("长度限制"), label + " 413 text truthful: " + st);
                    break;
                case CaseKind.Conflict409:
                    Check(st.Contains("冲突") && st.Contains("未保存"), label + " 409 conflict text truthful: " + st);
                    break;
                case CaseKind.SaveFailed:
                    Check(st.Contains("本地草稿也保存失败") && st.Contains("尚未保存") && !st.Contains("已保存到本地草稿"), label + " save_failed text truthful: " + st);
                    Check(note.Text == noteToken, label + " save_failed keeps user text on screen");
                    break;
            }

            // 失败留在卡片上必须恢复所有真实交互（IsEnabled / IsReadOnly + 实际编辑/点击）
            Check(submit.IsEnabled, label + " Submit IsEnabled after failure");
            Check(!note.IsReadOnly, label + " Note IsReadOnly false after failure");
            Check(later.IsEnabled, label + " Later IsEnabled after failure");
            if (source == "invite") Check(never != null && never.IsEnabled, label + " Never IsEnabled after failure");
            bool starsEnabled = Enumerable.Range(1, 5).All(v => island.FindRatingButton("Star" + v)?.IsEnabled == true);
            Check(starsEnabled, label + " all 5 star buttons enabled after failure");
            Check(ChipButton(island, "性能")?.IsEnabled == true, label + " kind button enabled after failure");
            Check(ChipButton(island, "CPU 占用")?.IsEnabled == true, label + " tag button enabled after failure");

            Check(TypeRealText(note, "typed-" + tag), label + " real text composition after failure accepted");
            Check(note.Text == "typed-" + tag, label + " real text composition after failure changed text, got=" + note.Text);
            Check(InvokeStar(island, 5), label + " star InvokePattern after failure clicked");
            Check(StarDescText(island).Contains("5 星"), label + " star 5 selection visually applied after failure");
            Check(InvokeChip(island, "功能建议"), label + " kind InvokePattern after failure clicked");
            Check(IsChipSelected(island, "功能建议"), label + " kind chip selected after failure");
            Check(InvokeChip(island, "CPU 占用"), label + " tag InvokePattern after failure clicked");
            Check(IsChipSelected(island, "CPU 占用"), label + " tag chip selected after failure");
        }
        catch (Exception ex)
        {
            Check(false, label + " threw " + ex.ToString());
        }
        finally
        {
            ForceClose(island);
        }
    }

    private static void RunInFlightGuard(IslandWindow island, FakeServer server, string root, string source)
    {
        var label = source + "/inflight-guard";
        var dir = CaseDir(root, label.Replace('/', '-'));
        App.DataDir = dir;
        Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", server.BaseUrl + "/");
        FeedbackSender.TimeoutForTest = TimeSpan.FromSeconds(8);
        server.Enqueue(500, "busy-test", delayMs: 1500);
        try
        {
            ForceClose(island);
            island.RatingInvites = new FeedbackInvites(Path.Combine(root, "inv-" + label.Replace('/', '-')), "5.5.0");
            Check(island.OpenRatingCard(source) == null, label + " card opens");
            var note = island.FindRatingNote()!;
            note.Text = "inflight-note";
            var submit = island.FindRatingButton("Submit")!;
            var beforeCount = server.RequestCount;
            Check(InvokeButton(submit), label + " first submit clicked");
            bool busySeen = PumpUntil(() => FeedbackSender.IsSending && ButtonLabel(submit) == "提交中…", 3000);
            Check(busySeen, label + " card entered sending state");
            Check(!submit.IsEnabled, label + " submit disabled while sending");
            Check(!island.FindRatingButton("Later")!.IsEnabled, label + " Later disabled while sending");
            Check(note.IsReadOnly, label + " note readonly while sending");
            Check(island.FindRatingButton("Star4")?.IsEnabled == false, label + " star disabled while sending");
            Check(ChipButton(island, "性能")?.IsEnabled == false, label + " kind chip disabled while sending");

            bool repeatAccepted = InvokeButton(submit) || island.ClickRatingSubmit();
            Check(!repeatAccepted, label + " repeat submit blocked while sending");
            InvokeButton(island.FindRatingButton("Later")!);
            if (island.FindRatingButton("Never") is { } n) InvokeButton(n);
            Check(island.RatingSheetOpen, label + " Later/Never clicks during send cannot close card");
            Check(!TypeRealText(note, "should-not-change"), label + " text input blocked while sending");
            Check(note.Text == "inflight-note", label + " note text unchanged during send");
            PumpUntil(() => !string.IsNullOrWhiteSpace(island.RatingStatusText()) && ButtonLabel(submit) == "提交", 6000);
            Pump(100);
            Check(server.RequestCount == beforeCount + 1, label + " exactly one HTTP request sent (no duplicate submit)");
            Check(!note.IsReadOnly && submit.IsEnabled, label + " controls restored after delayed 500");
        }
        catch (Exception ex)
        {
            Check(false, label + " threw " + ex.ToString());
        }
        finally
        {
            ForceClose(island);
        }
    }

    private static void RunCloseDuringSend(IslandWindow island, FakeServer server, string root, string source)
    {
        var label = source + "/close-during-send";
        var dir = CaseDir(root, label.Replace('/', '-'));
        App.DataDir = dir;
        Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", server.BaseUrl + "/");
        FeedbackSender.TimeoutForTest = TimeSpan.FromSeconds(8);
        // Controlled arrival + response-release gate: the request must be observed at the
        // loopback server and the client must still be sending before the original card is closed.
        var gate = server.EnqueueGatedDynamic(200);
        try
        {
            ForceClose(island);
            island.RatingInvites = new FeedbackInvites(Path.Combine(root, "inv-" + label.Replace('/', '-')), "5.5.0");
            Check(island.OpenRatingCard(source) == null, label + " first card opens");
            island.FindRatingNote()!.Text = "first-card-note";
            Check(InvokeButton(island.FindRatingButton("Submit")!), label + " submit clicked");

            // Phase: request arrived at the loopback server AND the client is still sending.
            bool arrivedAndSending = PumpUntil(() => gate.Arrived && FeedbackSender.IsSending, 3000);
            Check(arrivedAndSending, label + " stage=arrival-and-sending: request arrived=" + gate.Arrived + " isSending=" + FeedbackSender.IsSending);
            if (!arrivedAndSending)
            {
                Check(false, label + " stage=arrival-and-sending: abort close because request/sending state was not confirmed");
                return;
            }

            // Only now close the original card while the request is confirmed in flight.
            var close = island.FindRatingButton("Close");
            Check(close != null, label + " stage=close-button-present: close button exists while sending");
            if (close == null)
            {
                Check(false, label + " stage=close-button-present: abort close because Close button is missing");
                return;
            }
            Check(InvokeButton(close), label + " close clickable during send");
            Check(PumpUntil(() => !island.RatingSheetOpen, 2000), label + " card closed during send");

            Check(island.OpenRatingCard(source == "manual" ? "invite" : "manual") == null, label + " next card opens");
            var nextNote = island.FindRatingNote()!;
            nextNote.Text = "next-card-note";
            // Release the old response only after the new card is open and filled in.
            gate.Release();
            bool oldTaskDone = PumpUntil(() => !FeedbackSender.IsSending, 4000);
            Check(oldTaskDone, label + " stage=old-task-completed: closed-card send settled after response release");
            Check(island.RatingSheetOpen, label + " late completion of closed card does not close next card");
            Check(nextNote.Text == "next-card-note", label + " next card text not polluted by closed card");
            Check(!island.RatingStatusText().Contains("已收到") && !island.RatingStatusText().Contains("已保存"), label + " next card status not polluted: " + island.RatingStatusText());

            // Rebuild/cleanup after the closed-card send settles: closing the card cancels the
            // in-flight send, so its draft is retained for retry while the next card stays clean.
            var nextSubmit = island.FindRatingButton("Submit");
            Check(nextSubmit != null && nextSubmit.IsEnabled, label + " next card submit operable after closed-card send");
            Check(island.FindRatingButton("Later")!.IsEnabled, label + " next card later operable after closed-card send");
            Check(!nextNote.IsReadOnly, label + " next card note editable after closed-card send");
            var keptDrafts = FeedbackSubmit.PendingPaths(dir);
            Check(keptDrafts.Length == 1, label + " stage=draft-cleanup: closed-card send keeps exactly one draft (got " + keptDrafts.Length + ")");
            if (keptDrafts.Length == 1)
            {
                Check(FeedbackSubmit.LoadPending(keptDrafts[0])?.Note == "first-card-note", label + " stage=draft-cleanup: kept draft holds the closed-card note");
            }
        }
        catch (Exception ex)
        {
            Check(false, label + " threw " + ex.ToString());
        }
        finally
        {
            try { gate.Release(); } catch { }
            ForceClose(island);
        }
    }

    private static void RunCloseDuringSendFailure(IslandWindow island, FakeServer server, string root, string source)
    {
        var label = source + "/close-during-send-failure";
        var dir = CaseDir(root, label.Replace('/', '-'));
        App.DataDir = dir;
        Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", server.BaseUrl + "/");
        FeedbackSender.TimeoutForTest = TimeSpan.FromSeconds(8);
        // Late failure receipt (500) held behind a release gate so ordering is controlled.
        var gate = server.EnqueueGated(500, "{\"error\":\"boom\"}");
        try
        {
            ForceClose(island);
            island.RatingInvites = new FeedbackInvites(Path.Combine(root, "inv-" + label.Replace('/', '-')), "5.5.0");
            Check(island.OpenRatingCard(source) == null, label + " first card opens");
            island.FindRatingNote()!.Text = "first-card-note";
            Check(InvokeButton(island.FindRatingButton("Submit")!), label + " submit clicked");

            bool arrivedAndSending = PumpUntil(() => gate.Arrived && FeedbackSender.IsSending, 3000);
            Check(arrivedAndSending, label + " stage=arrival-and-sending: request arrived=" + gate.Arrived + " isSending=" + FeedbackSender.IsSending);
            if (!arrivedAndSending)
            {
                Check(false, label + " stage=arrival-and-sending: abort close because request/sending state was not confirmed");
                return;
            }

            var close = island.FindRatingButton("Close");
            Check(close != null, label + " stage=close-button-present: close button exists while sending");
            if (close == null)
            {
                Check(false, label + " stage=close-button-present: abort close because Close button is missing");
                return;
            }
            Check(InvokeButton(close), label + " close clickable during send");
            Check(PumpUntil(() => !island.RatingSheetOpen, 2000), label + " card closed during send");

            Check(island.OpenRatingCard(source == "manual" ? "invite" : "manual") == null, label + " next card opens");
            var nextNote = island.FindRatingNote()!;
            nextNote.Text = "next-card-note";
            gate.Release();
            bool oldTaskDone = PumpUntil(() => !FeedbackSender.IsSending, 4000);
            Check(oldTaskDone, label + " stage=old-task-completed: closed-card send settled after failure release");
            Check(island.RatingSheetOpen, label + " late failure of closed card does not close next card");
            Check(nextNote.Text == "next-card-note", label + " next card text not polluted by closed card failure");
            Check(!island.RatingStatusText().Contains("已收到") && !island.RatingStatusText().Contains("已保存"), label + " next card status not polluted: " + island.RatingStatusText());

            // A 500 while the card was closed persists a draft; the next card must not be blocked or polluted.
            var drafts = FeedbackSubmit.PendingPaths(dir);
            Check(drafts.Length == 1, label + " stage=draft-cleanup: one draft kept for closed-card failure (got " + drafts.Length + ")");
            if (drafts.Length == 1)
            {
                var kept = FeedbackSubmit.LoadPending(drafts[0]);
                Check(kept?.Note == "first-card-note", label + " stage=draft-cleanup: kept draft holds closed-card note");
            }
            var nextSubmit = island.FindRatingButton("Submit");
            Check(nextSubmit != null && nextSubmit.IsEnabled, label + " next card submit operable after closed-card failure");
            Check(island.FindRatingButton("Later")!.IsEnabled, label + " next card later operable after closed-card failure");
            Check(!nextNote.IsReadOnly, label + " next card note editable after closed-card failure");
        }
        catch (Exception ex)
        {
            Check(false, label + " threw " + ex.ToString());
        }
        finally
        {
            try { gate.Release(); } catch { }
            ForceClose(island);
        }
    }

    private static void RunDraftRetryFlow(IslandWindow island, FakeServer server, string root, string source)
    {
        var label = source + "/draft-retry";
        var dir = CaseDir(root, label.Replace('/', '-'));
        App.DataDir = dir;
        Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", server.BaseUrl + "/");
        FeedbackSender.TimeoutForTest = TimeSpan.FromSeconds(8);
        var myKeys = new List<string>();
        try
        {
            ForceClose(island);
            island.RatingInvites = new FeedbackInvites(Path.Combine(root, "inv-" + label.Replace('/', '-')), "5.5.0");

            // A) 500 -> 未改内容重试沿用同一幂等键并成功清除草稿
            server.Enqueue(500, "fail1");
            server.EnqueueDynamic(200);
            Check(island.OpenRatingCard(source) == null, label + " retry card opens");
            island.FindRatingNote()!.Text = "retry-note-" + source;
            InvokeButton(island.FindRatingButton("Submit")!);
            Check(PumpUntil(() => FeedbackSubmit.PendingPaths(dir).Length == 1 && island.RatingStatusText().Contains("已保存到本地草稿"), 4000), label + " 500 saved draft locally");
            var drafts1 = FeedbackSubmit.PendingPaths(dir);
            if (drafts1.Length != 1) throw new InvalidOperationException("expected one draft after 500");
            var firstDraft = FeedbackSubmit.LoadPending(drafts1[0])!;
            string key1 = firstDraft.IdempotencyKey;
            var keyFileName = Path.GetFileNameWithoutExtension(drafts1[0]);
            Check(keyFileName == key1, label + " draft filename matches key");

            InvokeButton(island.FindRatingButton("Submit")!);
            Check(PumpUntil(() => !island.RatingSheetOpen, 4000), label + " unchanged retry with 200 receipt closes card");
            var keys = server.KeysForBody("retry-note-" + source).TakeLast(2).ToArray();
            Check(keys.Length == 2 && keys[0] == key1 && keys[1] == key1, label + $" unchanged retry reused key ({string.Join(",", keys)} vs {key1})");
            Check(FeedbackSubmit.PendingPaths(dir).Length == 0, label + " success cleared draft from disk");

            // B) 500 -> 真实文本输入修改后只保留一份最新草稿且换键，重试发送新键
            server.Enqueue(500, "fail2");
            server.EnqueueDynamic(200);
            Check(island.OpenRatingCard(source) == null, label + " edit-retry card opens");
            var note = island.FindRatingNote()!;
            note.Text = "before-edit-" + source;
            InvokeButton(island.FindRatingButton("Submit")!);
            Check(PumpUntil(() => FeedbackSubmit.PendingPaths(dir).Length == 1 && island.RatingStatusText().Contains("已保存到本地草稿"), 4000), label + " second 500 draft saved");
            var beforeKey = FeedbackSubmit.LoadPending(FeedbackSubmit.PendingPaths(dir)[0])!.IdempotencyKey;
            Check(TypeRealText(note, "after-edit-" + source), label + " real text edit after 500");
            Check(PumpUntil(() => island.RatingStatusText().Contains("尚未发送"), 3000), label + " edit persisted to local draft: " + island.RatingStatusText());
            InvokeStar(island, 2);
            Pump(100);
            var drafts2 = FeedbackSubmit.PendingPaths(dir);
            Check(drafts2.Length == 1, label + " exactly one rotated draft after edit (got " + drafts2.Length + ")");
            if (drafts2.Length == 1)
            {
                var d2 = FeedbackSubmit.LoadPending(drafts2[0])!;
                Check(d2.Note == "after-edit-" + source && d2.IdempotencyKey != beforeKey, label + " edited draft has new note and rotated key");
                Check(d2.Stars == 2, label + " star click persisted to rotated draft");
            }
            InvokeButton(island.FindRatingButton("Submit")!);
            Check(PumpUntil(() => !island.RatingSheetOpen, 4000), label + " rotated draft retry succeeds and closes card");
            var sentAfterEdit = server.KeysForBody("after-edit-" + source).LastOrDefault();
            Check(sentAfterEdit != null && sentAfterEdit != beforeKey, label + " retry after edit sent rotated key");
            Check(FeedbackSubmit.PendingPaths(dir).Length == 0, label + " rotated draft removed on success");

            // C) 409 冲突明确拒绝后草稿移除、提示与磁盘一致，修改后提交换新键避免死循环冲突
            server.Enqueue(409, "{\"ok\":false,\"saved\":false,\"error\":\"idempotency_conflict\"}");
            server.EnqueueDynamic(200);
            Check(island.OpenRatingCard(source) == null, label + " conflict card opens");
            note = island.FindRatingNote()!;
            note.Text = "conflict-body-" + source;
            InvokeButton(island.FindRatingButton("Submit")!);
            Check(PumpUntil(() => island.RatingStatusText().Contains("冲突"), 4000), label + " conflict status shown");
            Check(FeedbackSubmit.PendingPaths(dir).Length == 0, label + " card conflict removed undeliverable draft");
            Check(note.IsReadOnly == false && island.FindRatingButton("Submit")!.IsEnabled, label + " conflict card editable");
            Check(TypeRealText(note, "conflict-fixed-" + source), label + " edit after conflict accepted");
            InvokeButton(island.FindRatingButton("Submit")!);
            Check(PumpUntil(() => !island.RatingSheetOpen, 4000), label + " retry after conflict succeeds");
            var cKeys = server.KeysForBodies("conflict-body-" + source, "conflict-fixed-" + source).ToArray();
            Check(cKeys.Length == 2 && cKeys[0] != cKeys[1], $"{label} new content after conflict uses fresh idempotency key count={cKeys.Length} keys={string.Join(",", cKeys)}");
            _ = myKeys;
        }
        catch (Exception ex)
        {
            Check(false, label + " threw " + ex.ToString());
        }
        finally
        {
            ForceClose(island);
        }
    }

    private static void RunInviteActionsAfterFailure(IslandWindow island, FakeServer server, string root, string source)
    {
        var label = source + "/footer-real-click";
        var dir = CaseDir(root, label.Replace('/', '-'));
        App.DataDir = dir;
        Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", server.BaseUrl + "/");
        FeedbackSender.TimeoutForTest = TimeSpan.FromSeconds(8);
        try
        {
            ForceClose(island);
            var invites = new FeedbackInvites(Path.Combine(root, "inv-" + label.Replace('/', '-')), "5.5.0");
            invites.MarkInvited();
            island.RatingInvites = invites;

            // 失败后点击「稍后再说」（邀请）或「邮件反馈」（手动）真实触发各自动作
            server.Enqueue(500, "fail");
            Check(island.OpenRatingCard(source) == null, label + " card opens");
            island.FindRatingNote()!.Text = "footer-click";
            InvokeButton(island.FindRatingButton("Submit")!);
            Check(PumpUntil(() => island.RatingStatusText().Contains("已保存到本地草稿"), 4000), label + " draft saved before footer click");
            var later = island.FindRatingButton("Later")!;
            var sheetBeforeLater = SheetRoot(island);
            Check(later.IsEnabled && InvokeButton(later), label + " Later Invoke after failure enabled");
            Check(PumpUntil(() => !ReferenceEquals(SheetRoot(island), sheetBeforeLater) && island.FindRatingButton("Submit") == null, 3000), label + " Later real click left the rating sheet");
            if (source == "invite")
            {
                Check(!island.RatingSheetOpen, label + " invite Later closed rating card");
                Check(invites.Snapshot.SnoozeDay != null, label + " invite Later recorded snooze via real click");
            }
            ForceClose(island);

            if (source == "invite")
            {
                server.Enqueue(422, "no");
                var inv2 = new FeedbackInvites(Path.Combine(root, "inv2-never"), "5.5.0");
                island.RatingInvites = inv2;
                Check(island.OpenRatingCard("invite") == null, label + " never card opens");
                island.FindRatingNote()!.Text = "never-click";
                InvokeButton(island.FindRatingButton("Submit")!);
                Check(PumpUntil(() => island.RatingStatusText().Contains("未保存"), 4000), label + " 422 failure shown");
                var never = island.FindRatingButton("Never")!;
                Check(never.IsEnabled && InvokeButton(never), label + " Never Invoke after failure enabled");
                Check(PumpUntil(() => !island.RatingSheetOpen, 2000), label + " Never click closes card");
                Check(inv2.Snapshot.NeverAgain, label + " Never click recorded never-again");
            }
        }
        catch (Exception ex)
        {
            Check(false, label + " threw " + ex.ToString());
        }
        finally
        {
            ForceClose(island);
        }
    }

    private static void RunCancelDraftFlow(IslandWindow island, FakeServer server, string root)
    {
        var label = "manual/cancel-star-draft";
        var dir = CaseDir(root, "case-cancel-star-draft");
        App.DataDir = dir;
        Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", server.BaseUrl + "/");
        FeedbackSender.TimeoutForTest = TimeSpan.FromSeconds(8);
        try
        {
            ForceClose(island);
            island.RatingInvites = new FeedbackInvites(Path.Combine(root, "inv-cancel-star-draft"), "5.5.0");
            server.Enqueue(500, "fail-cancel");
            Check(island.OpenRatingCard("manual") == null, label + " card opens");
            var sheet = SheetRoot(island) as DependencyObject;
            Check(sheet != null && Descendants(sheet).OfType<TextBlock>().Any(t => t.Text == "意见反馈"),
                label + " manual title is 意见反馈");
            var later = island.FindRatingButton("Later")!;
            Check(later.Content is TextBlock { FontSize: <= 12 } mailLink && mailLink.Text == "邮件反馈",
                label + " mail fallback is rendered as a low-priority text link");

            Check(TypeRealText(island.FindRatingNote()!, "cancel-draft-note"), label + " note typed");
            Check(InvokeChip(island, "性能"), label + " kind selected");
            Check(InvokeChip(island, "内存占用"), label + " tag selected");
            Check(InvokeStar(island, 4), label + " star4 selected");
            Check(StarDescText(island).Contains("4 星"), label + " star4 description shown");
            Check(InvokeStar(island, 4), label + " same star clicked again");
            Check(StarDescText(island).Length == 0, label + " cancel clears star description");
            Check(island.FindRatingNote()!.Text == "cancel-draft-note", label + " cancel keeps note");
            Check(IsChipSelected(island, "性能") && IsChipSelected(island, "内存占用"), label + " cancel keeps kind and tag");
            Check(island.FindRatingButton("Submit")!.IsEnabled, label + " note/kind/tag still submit after cancel");

            // 第一次提交失败 → 草稿为 stars=null、kind 保留、正文/标签保留
            InvokeButton(island.FindRatingButton("Submit")!);
            Check(PumpUntil(() => FeedbackSubmit.PendingPaths(dir).Length == 1 && island.RatingStatusText().Contains("已保存到本地草稿"), 4000),
                label + " failed submit saved draft");
            var p1 = FeedbackSubmit.PendingPaths(dir);
            var d0 = p1.Length == 1 ? FeedbackSubmit.LoadPending(p1[0]) : null;
            Check(d0 is { Stars: null, Kind: "performance", Note: "cancel-draft-note" } && d0.Tags.Contains("内存占用"),
                label + " draft stores stars=null and keeps kind/tag/note");
            string key1 = d0?.IdempotencyKey ?? "";

            // 重新选星 → 草稿换新幂等键，旧文件删除
            Check(InvokeStar(island, 5), label + " star5 re-selected");
            Check(PumpUntil(() =>
            {
                var paths = FeedbackSubmit.PendingPaths(dir);
                if (paths.Length != 1) return false;
                var d = FeedbackSubmit.LoadPending(paths[0]);
                return d != null && d.Stars == 5 && d.IdempotencyKey != key1 && d.Kind == "performance" && d.Note == "cancel-draft-note";
            }, 3000), label + " re-selected star rotates draft key and stores stars=5");
            var d1 = FeedbackSubmit.LoadPending(FeedbackSubmit.PendingPaths(dir)[0])!;
            string key2 = d1.IdempotencyKey;

            // 再次取消 → 再换新键，stars=null，正文/分类/标签不变
            Check(InvokeStar(island, 5), label + " star5 clicked again to cancel");
            Check(StarDescText(island).Length == 0, label + " second cancel clears star description");
            Check(PumpUntil(() =>
            {
                var paths = FeedbackSubmit.PendingPaths(dir);
                if (paths.Length != 1) return false;
                var d = FeedbackSubmit.LoadPending(paths[0]);
                return d != null && d.Stars == null && d.IdempotencyKey != key2 && d.Note == "cancel-draft-note" && d.Kind == "performance";
            }, 3000), label + " cancel rotates draft key again and stores stars=null");
            Check(island.RatingStatusText().Contains("尚未发送"), label + " draft edit status truthful: " + island.RatingStatusText());
            var d2 = FeedbackSubmit.LoadPending(FeedbackSubmit.PendingPaths(dir)[0])!;

            // 用旋转后的键重试成功：请求体 stars=null，草稿清空
            server.EnqueueDynamic(200);
            InvokeButton(island.FindRatingButton("Submit")!);
            Check(PumpUntil(() => !island.RatingSheetOpen, 4000), label + " retry with rotated draft succeeds");
            var bodies = server.BodiesForBody("cancel-draft-note").ToArray();
            Check(bodies.Length == 2 && bodies[^1].Contains("\"stars\":null") && bodies[^1].Contains("\"kind\":\"performance\""),
                label + $" retry payload stars=null keeps kind, bodies={bodies.Length}");
            Check(server.KeysForBody("cancel-draft-note").LastOrDefault() == d2.IdempotencyKey,
                label + " retry sent rotated idempotency key");
            Check(FeedbackSubmit.PendingPaths(dir).Length == 0, label + " success cleared rotated draft");

            // 纯建议（不选星）：正文即可提交，stars=null，kind=suggestion
            server.EnqueueDynamic(200);
            Check(island.OpenRatingCard("manual") == null, label + " pure-suggestion card opens");
            Check(!island.FindRatingButton("Submit")!.IsEnabled, label + " pure-suggestion starts disabled");
            island.FindRatingNote()!.Text = "pure-suggestion-no-star";
            Check(island.FindRatingButton("Submit")!.IsEnabled, label + " note alone enables submit without stars");
            InvokeButton(island.FindRatingButton("Submit")!);
            Check(PumpUntil(() => !island.RatingSheetOpen, 4000), label + " pure suggestion accepted and closes");
            var sent = server.BodiesForBody("pure-suggestion-no-star").LastOrDefault() ?? "";
            Check(sent.Contains("\"stars\":null") && sent.Contains("\"kind\":\"suggestion\""),
                label + " pure suggestion payload has stars=null kind=suggestion: " + sent);
        }
        catch (Exception ex)
        {
            Check(false, label + " threw " + ex.ToString());
        }
        finally
        {
            ForceClose(island);
        }
    }

    private static void RunSettingsRetryAndDedupe(FakeServer server, string root)
    {
        var label = "settings-retry";
        var dir = CaseDir(root, label);
        Environment.SetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT", server.BaseUrl + "/");
        FeedbackSender.TimeoutForTest = TimeSpan.FromSeconds(8);
        try
        {
            // 设置页重试遇到 409/413/422/500 一律保留草稿，与服务端回执状态一致
            foreach (var (code, body, err) in new[]
            {
                (409, "{\"ok\":false,\"saved\":false,\"error\":\"idempotency_conflict\"}", "conflict"),
                (413, "{\"error\":\"too_large\"}", "too_large"),
                (422, "{\"error\":\"invalid\"}", "invalid"),
                (500, "{\"error\":\"boom\"}", "server_500"),
            })
            {
                server.Enqueue(code, body);
                var p = FeedbackSubmit.Create("suggestion", 3, new[] { "其他" }, "retry-" + code, "5.5.0", "manual", "retry-key-" + code)!;
                var path = FeedbackSubmit.SavePending(p, dir);
                var r = FeedbackSender.RetrySingleAsync(path, dir).GetAwaiter().GetResult();
                Check(!r.Ok && r.Error == err && r.Kept && r.SavedLocally && File.Exists(path), $"settings retry {code} keeps draft on disk");
                FeedbackSubmit.TryDeletePending(path, dir);
            }

            // 服务端同键同内容重放只入库一次
            server.AcceptedRowCount = 0;
            server.EnqueueDynamic(200);
            server.EnqueueDynamic(200);
            var dedup = FeedbackSubmit.Create("rating", 5, new[] { "剪贴板" }, "dedupe-body", "5.5.0", "manual", "dedupe-key-1")!;
            var o1 = FeedbackSender.SendDetailedAsync(dedup, dir).GetAwaiter().GetResult();
            var o2 = FeedbackSender.SendDetailedAsync(dedup, dir).GetAwaiter().GetResult();
            Check(o1.Ok && o2.Ok && server.AcceptedRowCount == 1, $"duplicate submit inserts once server-side (rows={server.AcceptedRowCount})");
            Check(FeedbackSubmit.PendingPaths(dir).Length == 0, "dedupe leaves zero local drafts");
        }
        catch (Exception ex)
        {
            Check(false, label + " threw " + ex.ToString());
        }
    }

    // ───── UI 真实输入与查找辅助 ─────

    private static bool TypeRealText(TextBox note, string text)
    {
        try
        {
            note.SelectAll();
            bool ok = TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, note, text));
            Pump(30);
            return ok;
        }
        catch { return false; }
    }

    private static bool InvokeButton(Button btn)
    {
        try
        {
            if (!btn.IsEnabled) return false;
            var peer = new ButtonAutomationPeer(btn);
            if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider inv)
            {
                inv.Invoke();
                Pump(20);
                return true;
            }
            return false;
        }
        catch (ElementNotEnabledException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static bool InvokeStar(IslandWindow island, int value)
        => island.FindRatingButton("Star" + value) is { } b && InvokeButton(b);

    private static object? SheetRoot(IslandWindow island)
        => typeof(IslandWindow).GetField("_toolSheet", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(island);

    private static Button? ChipButton(IslandWindow island, string text)
    {
        if (SheetRoot(island) is not DependencyObject root) return null;
        var tb = Descendants(root).OfType<TextBlock>().FirstOrDefault(t => t.Text == text);
        return (tb?.Parent as Border)?.Parent as Button;
    }

    private static bool InvokeChip(IslandWindow island, string text)
        => ChipButton(island, text) is { } b && InvokeButton(b);

    private static bool IsChipSelected(IslandWindow island, string text)
    {
        if (SheetRoot(island) is not DependencyObject root) return false;
        var tb = Descendants(root).OfType<TextBlock>().FirstOrDefault(t => t.Text == text);
        return tb?.Foreground == System.Windows.Media.Brushes.White;
    }

    private static string StarDescText(IslandWindow island)
    {
        if (SheetRoot(island) is not DependencyObject root) return "";
        return Descendants(root).OfType<TextBlock>().FirstOrDefault(t => AutomationProperties.GetAutomationId(t) == "Qisland.Rating.StarDesc")?.Text ?? "";
    }

    private static string ButtonLabel(Button b)
    {
        if (b.Content is TextBlock direct) return direct.Text;
        if (b.Content is DependencyObject c) return Descendants(c).OfType<TextBlock>().FirstOrDefault()?.Text ?? "";
        return "";
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var sub in Descendants(child)) yield return sub;
        }
    }

    private static void Pump(int ms)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            if (sw.ElapsedMilliseconds < ms) System.Threading.Thread.Sleep(10);
        }
    }

    private static bool PumpUntil(Func<bool> cond, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!cond() && sw.ElapsedMilliseconds < timeoutMs)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            if (!cond()) System.Threading.Thread.Sleep(15);
        }
        Pump(20);
        return cond();
    }

    private static int FreeClosedPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private sealed class ResponseGate
    {
        private readonly TaskCompletionSource<bool> _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Arrived => _arrived.Task.IsCompleted;
        public Task ReleasedTask => _released.Task;
        public void SignalArrived() => _arrived.TrySetResult(true);
        public void Release() => _released.TrySetResult(true);
    }

    private sealed class FakeServer : IDisposable
    {
        private sealed record Req(string Key, string Body, string Hash);
        private sealed record RespSpec(int Status, string Body, int DelayMs, bool Dynamic, ResponseGate? Gate = null);

        private readonly HttpListener _listener = new();
        private readonly System.Collections.Concurrent.ConcurrentQueue<RespSpec> _responses = new();
        private readonly System.Collections.Concurrent.ConcurrentQueue<Req> _requests = new();
        private readonly HashSet<string> _accepted = new(StringComparer.Ordinal);
        private readonly CancellationTokenSource _cts = new();
        private readonly int _port;
        public string BaseUrl => $"http://127.0.0.1:{_port}/";
        public int RequestCount => _requests.Count;
        public int AcceptedRowCount { get; set; }

        public FakeServer()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            _port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener.Prefixes.Add(BaseUrl);
            _listener.Start();
            _ = Task.Run(Loop);
        }

        public void Enqueue(int status, string body, int delayMs = 0)
            => _responses.Enqueue(new RespSpec(status, body, delayMs, false));

        public void EnqueueDynamic(int status, int delayMs = 0)
        {
            if (status == 200) _responses.Enqueue(new RespSpec(200, "", delayMs, true));
            else Enqueue(status, "", delayMs);
        }

        // Gated response: the handler signals arrival once the request body is read and
        // then blocks until the test releases the gate, removing any reliance on a fixed delay.
        public ResponseGate EnqueueGatedDynamic(int status)
        {
            var gate = new ResponseGate();
            _responses.Enqueue(new RespSpec(status, "", 0, true, gate));
            return gate;
        }

        public ResponseGate EnqueueGated(int status, string body)
        {
            var gate = new ResponseGate();
            _responses.Enqueue(new RespSpec(status, body, 0, false, gate));
            return gate;
        }

        public IEnumerable<string> KeysForBody(string bodyPart)
            => _requests.Where(r => r.Body.Contains(bodyPart, StringComparison.Ordinal)).Select(r => r.Key);

        public IEnumerable<string> BodiesForBody(string bodyPart)
            => _requests.Where(r => r.Body.Contains(bodyPart, StringComparison.Ordinal)).Select(r => r.Body);

        public IEnumerable<string> KeysForBodies(string a, string b)
            => _requests.Where(r => r.Body.Contains(a, StringComparison.Ordinal) || r.Body.Contains(b, StringComparison.Ordinal)).Select(r => r.Key);

        private async Task Loop()
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync(); }
                catch { break; }
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using var ms = new MemoryStream();
                        await ctx.Request.InputStream.CopyToAsync(ms);
                        var bytes = ms.ToArray();
                        string bodyText = Encoding.UTF8.GetString(bytes);
                        string key = ctx.Request.Headers["Idempotency-Key"] ?? "";
                        string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                        var req = new Req(key, bodyText, hash);
                        _requests.Enqueue(req);
                        if (!_responses.TryDequeue(out var spec)) spec = new RespSpec(500, "{}", 0, false);
                        if (spec.Gate != null)
                        {
                            spec.Gate.SignalArrived();
                            await spec.Gate.ReleasedTask.ConfigureAwait(false);
                        }
                        if (spec.DelayMs > 0) await Task.Delay(spec.DelayMs);
                        int status = spec.Status;
                        string respBody = spec.Body;

                        if (spec.Dynamic)
                        {
                            // 模拟服务端幂等入库：同键同哈希重复只入库一次，返回 duplicate:true
                            bool isDup = false;
                            lock (_accepted)
                            {
                                var token = key + "|" + hash;
                                if (_accepted.Contains(token)) isDup = true;
                                else { _accepted.Add(token); AcceptedRowCount++; }
                            }
                            status = isDup ? 409 : 200;
                            respBody = "{\"ok\":true,\"saved\":true,\"duplicate\":" + (isDup ? "true" : "false")
                                + ",\"idempotency_key\":\"" + key + "\",\"content_hash\":\"" + hash + "\"}";
                        }

                        var outBytes = Encoding.UTF8.GetBytes(respBody);
                        ctx.Response.StatusCode = status;
                        ctx.Response.ContentType = "application/json; charset=utf-8";
                        ctx.Response.ContentLength64 = outBytes.Length;
                        if (outBytes.Length > 0) await ctx.Response.OutputStream.WriteAsync(outBytes);
                    }
                    catch { }
                    finally { try { ctx.Response.Close(); } catch { } }
                });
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
}
