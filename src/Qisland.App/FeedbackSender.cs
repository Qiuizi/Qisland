using System.IO;
using System.Net.Http;
using System.Text;
using Qisland.Core;

namespace Qisland.App;

/// <summary>
/// 反馈发送：一次 POST，12 秒超时，不自动重试。失败时把内容存进本地队列
/// （DataDir/feedback/pending/），由用户在卡片里手动点「提交」重试；
/// 手动重试也只逐条发一次。没有反馈行为时零网络请求。
/// </summary>
internal static class FeedbackSender
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    { Timeout = TimeSpan.FromSeconds(Core.FeedbackSubmit.TimeoutSeconds) };

    /// <summary>发送一条反馈。返回 (是否成功, 失败原因简码)。支持取消；未配置端点时不发网。</summary>
    internal static async Task<(bool Ok, string Error)> SendAsync(
        Core.FeedbackSubmit.Payload payload, string dataDir, CancellationToken ct = default)
    {
        var endpoint = Core.FeedbackSubmit.Endpoint;
        if (string.IsNullOrEmpty(endpoint))
        {
            SavePending(payload, dataDir);
            return (false, "unconfigured");
        }
        string json = Core.FeedbackSubmit.SerializeJson(payload);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("Idempotency-Key", payload.IdempotencyKey);
            using var resp = await Http.SendAsync(req, ct);
            var code = (int)resp.StatusCode;
            if (code is 200 or 201 or 409) return (true, "");   // 409 = 幂等命中：服务端已收过同一条
            if (code == 429) { SavePending(payload, dataDir); return (false, "发送太频繁"); }
            if (code == 413) return (false, "内容超限");
            if (code == 422) return (false, "内容未通过校验");
            if (code >= 500) SavePending(payload, dataDir);
            return (false, "服务端错误 " + code);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            SavePending(payload, dataDir);
            return (false, "cancelled");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
        {
            SavePending(payload, dataDir);
            return (false, ex is TaskCanceledException or TimeoutException ? "offline" : "network");
        }
    }

    private static void SavePending(Core.FeedbackSubmit.Payload payload, string dataDir)
    {
        try { Core.FeedbackSubmit.SavePending(payload, dataDir); }
        catch (Exception ex) { App.Log($"feedback 队列保存: {ex.Message}"); }
    }

    /// <summary>重试本地队列里的待发反馈（设置页「重试未发送的反馈」）。返回 (成功条数, 剩余条数)。</summary>
    internal static async Task<(int Sent, int Left)> RetryPendingAsync(string dataDir, CancellationToken ct = default)
    {
        var paths = Core.FeedbackSubmit.PendingPaths(dataDir);
        int sent = 0;
        foreach (var path in paths)
        {
            if (ct.IsCancellationRequested) break;
            var payload = Core.FeedbackSubmit.LoadPending(path);
            if (payload == null) { Core.FeedbackSubmit.DeletePending(path); continue; }
            var (ok, error) = await SendAsync(payload, dataDir, ct);
            if (ok) { Core.FeedbackSubmit.DeletePending(path); sent++; }
            else if (error == "unconfigured") break;
        }
        return (sent, Core.FeedbackSubmit.PendingPaths(dataDir).Length);
    }
}
