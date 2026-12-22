using System.IO;
using System.Text;
using System.Text.Json;

namespace Qisland.Core;

/// <summary>
/// 用户主动提交的匿名反馈。只携带用户明确填写/选择的内容和产品版本号；
/// 不包含任何设备标识、用户路径、授权或使用历史。幂等键由客户端生成（GUID），
/// 服务端据此去重；提交失败时草稿留在本地，由用户手动重试，绝不自动重传。
/// </summary>
public static class FeedbackSubmit
{
    /// <summary>
    /// 默认反馈端点。生产服务尚未部署/授权前保持为空，避免向无关或占位域名发送请求。
    /// 测试或正式部署时通过环境变量 QISLAND_FEEDBACK_ENDPOINT 或发布配置显式注入。
    /// </summary>
    public const string DefaultEndpoint = "";
    public const int MaxNoteChars = 1000;
    internal const int MaxTagChars = 40;
    public const int TimeoutSeconds = 12;

    public sealed record Payload(
        string IdempotencyKey,
        string AppVersion,
        string Kind,          // rating|suggestion|bug|performance|ui|plugin|other
        int? Stars,           // 1..5，可空（纯建议）
        string[] Tags,        // 问题标签，可空
        string? Note,         // 用户正文，可空
        string Source);       // app-invite|app-manual

    public static string SerializeJson(Payload p)
    {
        // 手写序列化：字段固定、值都过 Sanitize，避免引入序列器差异；字符串统一 UTF-8。
        var sb = new StringBuilder(256);
        sb.Append('{');
        AppendString(sb, "idempotency_key", p.IdempotencyKey); sb.Append(',');
        AppendString(sb, "app_version", p.AppVersion); sb.Append(',');
        AppendString(sb, "kind", p.Kind); sb.Append(',');
        sb.Append("\"stars\":").Append(p.Stars?.ToString() ?? "null"); sb.Append(',');
        sb.Append("\"tags\":[");
        for (int i = 0; i < p.Tags.Length; i++)
        {
            if (i > 0) sb.Append(',');
            AppendString(sb, null, p.Tags[i]);
        }
        sb.Append("],");
        if (p.Note is { } note) { AppendString(sb, "note", note); sb.Append(','); }
        AppendString(sb, "source", p.Source);
        sb.Append('}');
        return sb.ToString();
    }

    /// <summary>反馈端点。默认空（未上线不发网）；仅接受 https 或本机回环 http 地址。</summary>
    public static string Endpoint
    {
        get
        {
            var raw = Environment.GetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT");
            var candidate = !string.IsNullOrWhiteSpace(raw) ? raw.Trim() : DefaultEndpoint;
            if (string.IsNullOrWhiteSpace(candidate)) return "";
            if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)) return "";
            if (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) return uri.AbsoluteUri;
            if (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && uri.IsLoopback) return uri.AbsoluteUri;
            return "";
        }
    }

    public static bool IsConfigured => Endpoint.Length > 0;

    /// <summary>仅保留 [A-Za-z0-9_-] 并限长 64，防止本地队列文件名出现路径穿越。</summary>
    private static string SanitizeKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Guid.NewGuid().ToString("N");
        var sb = new StringBuilder(Math.Min(raw.Length, 64));
        foreach (var c in raw.Trim())
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            {
                sb.Append(c);
                if (sb.Length >= 64) break;
            }
        }
        return sb.Length > 0 ? sb.ToString() : Guid.NewGuid().ToString("N");
    }

    /// <summary>校验并规范一个待提交的反馈；不合法的返回 null。</summary>
    public static Payload? Create(string kind, int? stars, IEnumerable<string>? tags, string? note, string appVersion, string source, string? idempotencyKey = null)
    {
        if (stars is < 1 or > 5) return null;
        if (string.IsNullOrWhiteSpace(kind)) return null;
        var noteClean = Clean(note, MaxNoteChars);
        var tagList = (tags ?? []).Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => Clean(t, MaxTagChars) ?? "").Where(t => t.Length > 0).Distinct().Take(8).ToArray();
        // 星级或正文或标签至少有一项，避免空提交
        if (stars == null && noteClean == null && tagList.Length == 0) return null;
        return new Payload(
            SanitizeKey(idempotencyKey),
            Clean(appVersion, 32) ?? "unknown",
            Clean(kind, 24) ?? "other",
            stars, tagList, noteClean, Clean(source, 24) ?? "app-manual");
    }

    /// <summary>去掉控制字符（保留换行制表），裁剪到上限；全空返回 null。</summary>
    internal static string? Clean(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.Trim())
        {
            if (char.IsControl(c) && c is not ('\r' or '\n' or '\t')) continue;
            sb.Append(c);
            if (sb.Length >= max) break;
        }
        var text = sb.ToString().TrimEnd();
        return text.Length == 0 ? null : text;
    }

    private static void AppendString(StringBuilder sb, string? key, string value)
    {
        if (key != null) { sb.Append('"').Append(key).Append("\":"); }
        sb.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }

    // ───── 本地草稿队列：网络失败不丢内容，用户手动重试 ─────
    internal static string QueueDirFor(string dataDir) => Path.Combine(dataDir, "feedback");

    /// <summary>把未提交成功的反馈存进本地队列（DataDir/feedback/pending/&lt;key&gt;.json）。</summary>
    public static string SavePending(Payload p, string dataDir)
    {
        var dir = Path.Combine(QueueDirFor(dataDir), "pending");
        Directory.CreateDirectory(dir);
        var safeKey = SanitizeKey(p.IdempotencyKey);
        var path = Path.Combine(dir, safeKey + ".json");
        File.WriteAllText(path, SerializeJson(p with { IdempotencyKey = safeKey }), new UTF8Encoding(false));
        return path;
    }

    public static string[] PendingPaths(string dataDir)
    {
        var dir = Path.Combine(QueueDirFor(dataDir), "pending");
        if (!Directory.Exists(dir)) return [];
        return Directory.GetFiles(dir, "*.json").Order(StringComparer.Ordinal).ToArray();
    }

    public static void DeletePending(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>从队列文件读回 Payload（用于重试和测试）。</summary>
    public static Payload? LoadPending(string path)
    {
        try
        {
            var json = File.ReadAllText(path);
            // 只解析自己写过的固定字段
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string? S(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            int? stars = root.TryGetProperty("stars", out var st) && st.ValueKind == JsonValueKind.Number && st.TryGetInt32(out var i) ? i : null;
            var tags = root.TryGetProperty("tags", out var tg) && tg.ValueKind == JsonValueKind.Array
                ? tg.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray() : [];
            return Create(S("kind") ?? "other", stars, tags, S("note"), S("app_version") ?? "unknown", S("source") ?? "app-manual", S("idempotency_key"));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
}
