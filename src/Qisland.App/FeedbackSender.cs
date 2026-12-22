using System.Net.Http;
using System.Text;
using System.Text.Json;
using Qisland.Core;

namespace Qisland.App;

internal sealed record SendOutcome(bool Ok, string Error, bool SavedLocally, string? PendingPath, bool Conflict = false);
internal sealed record RetryItemOutcome(string Path, bool Ok, string Error, bool Kept, bool SavedLocally);
internal sealed record RetryReport(int Sent, int Left, IReadOnlyList<RetryItemOutcome> Items, bool StoppedUnconfigured, bool Cancelled);

internal static class FeedbackSender
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    }) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 64 * 1024 };
    internal static TimeSpan TimeoutForTest = TimeSpan.FromSeconds(FeedbackSubmit.TimeoutSeconds);
    private static readonly SemaphoreSlim Sending = new(1, 1);
    internal static bool IsSending => Sending.CurrentCount == 0;

    internal static async Task<(bool Ok, string Error)> SendAsync(FeedbackSubmit.Payload payload, string dataDir, CancellationToken ct = default)
    {
        var result = await SendDetailedAsync(payload, dataDir, ct).ConfigureAwait(false);
        return (result.Ok, result.Error);
    }

    // Persist before transmission, including when a user closes the card while the request is in flight.
    // A failed save must never be reported as a saved draft.
    internal static async Task<SendOutcome> SendDetailedAsync(FeedbackSubmit.Payload payload, string dataDir, CancellationToken ct = default)
    {
        if (!Sending.Wait(0)) return new(false, "busy", false, null);
        try
        {
            string path;
            try { path = FeedbackSubmit.SavePending(payload, dataDir); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
            {
                App.Log("feedback draft save failed: " + ex.GetType().Name);
                return new(false, "save_failed", false, null);
            }
            return await SendSavedAsync(payload, path, dataDir, ct, removeUndeliverable: true).ConfigureAwait(false);
        }
        finally { Sending.Release(); }
    }

    // removeUndeliverable：卡片发送时内容仍在屏幕上，被服务端明确拒绝（冲突/413/422）的草稿
    // 直接移除并如实报告「未保存」；设置页重试时正文只存在于草稿文件里，一律保留，由用户编辑或删除。
    private static async Task<SendOutcome> SendSavedAsync(FeedbackSubmit.Payload payload, string path, string dataDir, CancellationToken ct, bool removeUndeliverable)
    {
        SendOutcome Fail(string error, bool conflict = false)
        {
            var kept = FeedbackSubmit.TryLoadPending(path, out var current, out _) && current != null
                && FeedbackSubmit.ContentHash(current) == FeedbackSubmit.ContentHash(payload);
            return new(false, error, kept, kept ? path : null, conflict);
        }
        if (!FeedbackSubmit.TryLoadPending(path, out var saved, out _) || saved == null
            || FeedbackSubmit.ContentHash(saved) != FeedbackSubmit.ContentHash(payload)) return Fail("draft_changed");
        var endpoint = FeedbackSubmit.Endpoint;
        if (ct.IsCancellationRequested) return Fail("cancelled");
        if (endpoint.Length == 0) return Fail("unconfigured");
        using var timeout = new CancellationTokenSource(TimeoutForTest);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            // Receipt is bound to the exact bytes transmitted, not a lossy text normalization.
            var bytes = Encoding.UTF8.GetBytes(FeedbackSubmit.SerializeJson(payload));
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new ByteArrayContent(bytes) };
            request.Content.Headers.ContentType = new("application/json") { CharSet = "utf-8" };
            request.Headers.Add("Idempotency-Key", payload.IdempotencyKey);
            using var response = await Http.SendAsync(request, linked.Token).ConfigureAwait(false);
            var code = (int)response.StatusCode;
            if (code is >= 200 and < 300 or 409)
            {
                if (response.Content.Headers.ContentType?.MediaType == "application/json")
                {
                    var body = await response.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(body);
                    var r = doc.RootElement;
                    if (r.ValueKind == JsonValueKind.Object)
                    {
                        // 成功回执必须回显我们的幂等键并匹配请求字节哈希；
                        // 409 幂等冲突无需回显即可识别（只可能导致「未保存」报告）。
                        if (Text(r, "idempotency_key") == payload.IdempotencyKey
                            && Flag(r, "ok", true) && Flag(r, "saved", true) && Flag(r, "duplicate", code == 409)
                            && Text(r, "content_hash") == hash)
                        {
                            bool removed = FeedbackSubmit.TryDeletePending(path, dataDir, payload);
                            return new(true, removed ? "" : "delete_failed", !removed, removed ? null : path);
                        }
                        if (code == 409 && Flag(r, "ok", false) && Flag(r, "saved", false)
                            && Text(r, "error") == "idempotency_conflict")
                        {
                            // 该内容以这个键永远无法入库：发送流程移除对应草稿，避免反复重发必败请求。
                            if (removeUndeliverable) FeedbackSubmit.TryDeletePending(path, dataDir, payload);
                            return Fail("conflict", true);
                        }
                    }
                }
                // 任何 2xx/409 只要回执对不上（错误页、空体、异常 JSON、明文、字段不符）都不得报成功。
                return Fail("unverified");
            }
            if (code is 413 or 422)
            {
                // 内容被服务端明确拒绝（超限/未通过校验）：发送流程移除草稿并如实报告「未保存」，
                // 避免 UI 声称已保存；重试流程保留草稿供用户编辑（换新幂等键）或删除。
                if (removeUndeliverable) FeedbackSubmit.TryDeletePending(path, dataDir, payload);
                return Fail(code == 413 ? "too_large" : "invalid");
            }
            return Fail(code switch
            {
                429 => "rate_limited",
                >= 500 and < 600 => "server_" + code,
                _ => "http_" + code,
            });
        }
        catch (OperationCanceledException) { return Fail(ct.IsCancellationRequested ? "cancelled" : "timeout"); }
        catch (JsonException) { return Fail("unverified"); }
        catch (HttpRequestException) { return Fail("offline"); }
        catch (Exception ex) when (ex is System.IO.IOException or InvalidOperationException or NotSupportedException)
        { return Fail("network"); }
    }

    private static string? Text(JsonElement r, string name) => r.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
    private static bool Flag(JsonElement r, string name, bool value) => r.TryGetProperty(name, out var e) && e.ValueKind == (value ? JsonValueKind.True : JsonValueKind.False);

    internal static async Task<RetryItemOutcome> RetrySingleAsync(string path, string dataDir, CancellationToken ct = default)
    {
        if (!Sending.Wait(0)) return new(path, false, "busy", true, false);
        try
        {
            if (!FeedbackSubmit.IsPendingFile(path, dataDir)) return new(path, false, "unreadable", true, false);
            if (!FeedbackSubmit.TryLoadPending(path, out var payload, out var error) || payload == null)
                return new(path, false, error == "missing" ? "missing" : "unreadable", error != "missing", false);
            var outcome = await SendSavedAsync(payload, path, dataDir, ct, removeUndeliverable: false).ConfigureAwait(false);
            return new(path, outcome.Ok, outcome.Error, System.IO.File.Exists(path), outcome.SavedLocally);
        }
        finally { Sending.Release(); }
    }

    internal static async Task<(int Sent, int Left)> RetryPendingAsync(string dataDir, CancellationToken ct = default)
    {
        var report = await RetryPendingDetailedAsync(dataDir, ct).ConfigureAwait(false);
        return (report.Sent, report.Left);
    }

    internal static async Task<RetryReport> RetryPendingDetailedAsync(string dataDir, CancellationToken ct = default)
    {
        var items = new List<RetryItemOutcome>();
        foreach (var path in FeedbackSubmit.PendingPaths(dataDir))
        {
            if (ct.IsCancellationRequested) break;
            var item = await RetrySingleAsync(path, dataDir, ct).ConfigureAwait(false);
            items.Add(item);
            if (item.Error is "unconfigured" or "cancelled" or "busy") break;
        }
        return new(items.Count(i => i.Ok), FeedbackSubmit.PendingPaths(dataDir).Length, items,
            items.Any(i => i.Error == "unconfigured"), ct.IsCancellationRequested || items.Any(i => i.Error == "cancelled"));
    }
}
