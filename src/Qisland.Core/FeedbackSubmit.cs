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
    /// 正式匿名反馈端点，仅在用户确认提交或重试时发送。
    /// 环境变量 QISLAND_FEEDBACK_ENDPOINT 可覆盖地址，设为 off 禁用在线提交。
    /// </summary>
    public const string DefaultEndpoint = "https://47.109.68.15:80/v1/feedback";
    public const int MaxNoteChars = 1000;
    internal const int MaxTagChars = 40;
    public const int MaxTags = 32;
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

    /// <summary>反馈端点。仅接受 https 或本机回环 http 地址。</summary>
    public static string Endpoint
    {
        get
        {
            var raw = Environment.GetEnvironmentVariable("QISLAND_FEEDBACK_ENDPOINT");
            if (string.Equals(raw?.Trim(), "off", StringComparison.OrdinalIgnoreCase)) return "";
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

    /// <summary>来源归一化：卡片传 invite/manual，服务端只认 app-invite/app-manual/web/survey。</summary>
    public static string NormalizeSource(string? raw, string fallback = "app-manual")
    {
        var s = (raw ?? "").Trim().ToLowerInvariant();
        s = s switch
        {
            "invite" => "app-invite",
            "manual" => "app-manual",
            "app-invite" or "app-manual" or "web" or "survey" => s,
            _ => fallback,
        };
        return s;
    }

    /// <summary>SHA-256 of the exact UTF-8 JSON sent to the API, including its idempotency key.</summary>
    public static string ContentHash(Payload p) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(SerializeJson(p)))).ToLowerInvariant();

    /// <summary>校验并规范一个待提交的反馈；不合法的返回 null。</summary>
    public static Payload? Create(string kind, int? stars, IEnumerable<string>? tags, string? note, string appVersion, string source, string? idempotencyKey = null)
    {
        if (stars is < 1 or > 5) return null;
        if (string.IsNullOrWhiteSpace(kind)) return null;
        var noteClean = Clean(note, MaxNoteChars);
        var tagList = (tags ?? []).Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => Clean(t, MaxTagChars) ?? "").Where(t => t.Length > 0).Distinct().Take(MaxTags + 1).ToArray();
        if (tagList.Length > MaxTags) return null;
        // 星级或正文或标签至少有一项，避免空提交
        if (stars == null && noteClean == null && tagList.Length == 0) return null;
        return new Payload(
            SanitizeKey(idempotencyKey),
            Clean(appVersion, 32) ?? "unknown",
            Clean(kind, 24) ?? "other",
            stars, tagList, noteClean, NormalizeSource(source));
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

    // ───── 本地草稿队列：网络失败不丢内容，用户手动重试/编辑/删除 ─────
    internal static string QueueDirFor(string dataDir) => Path.Combine(dataDir, "feedback");
    internal static string PendingDirFor(string dataDir) => Path.Combine(QueueDirFor(dataDir), "pending");

    /// <summary>草稿文件名与幂等键一一对应：&lt;safeKey&gt;.json。</summary>
    public static string PendingPathFor(Payload p, string dataDir) =>
        Path.Combine(PendingDirFor(dataDir), SanitizeKey(p.IdempotencyKey) + ".json");

    private static readonly object QueueGate = new();

    /// <summary>Save without overwriting another draft or resurrecting an edited draft.</summary>
    public static string SavePending(Payload p, string dataDir)
    {
        lock (QueueGate)
        {
            var dir = PendingDirFor(dataDir);
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, SanitizeKey(p.IdempotencyKey) + ".json");
            if (!IsPendingFile(path, dataDir)) throw new IOException("Invalid feedback draft path.");
            foreach (var existing in PendingPaths(dataDir))
            {
                if (!IsPendingFile(existing, dataDir)) continue;
                if (TryLoadPending(existing, out var old, out _) && old?.IdempotencyKey == p.IdempotencyKey)
                {
                    if (ContentHash(old) == ContentHash(p)) return existing;
                    throw new IOException("A different draft already has this key.");
                }
            }
            WritePending(path, p, overwrite: false);
            return path;
        }
    }

    private static void WritePending(string path, Payload p, bool overwrite)
    {
        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var bytes = Encoding.UTF8.GetBytes(SerializeJson(p));
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public static string[] PendingPaths(string dataDir)
    {
        var dir = PendingDirFor(dataDir);
        if (!Directory.Exists(dir)) return [];
        return Directory.GetFiles(dir, "*.json").Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>仅允许删除队列目录内形如 &lt;safeKey&gt;.json 的文件，避免越界删除。</summary>
    public static bool IsPendingFile(string path, string dataDir)
    {
        try
        {
            var dir = Path.GetFullPath(PendingDirFor(dataDir));
            var full = Path.GetFullPath(path);
            if (!string.Equals(Path.GetDirectoryName(full), dir, StringComparison.OrdinalIgnoreCase)) return false;
            var name = Path.GetFileName(full);
            if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return false;
            var key = name[..^5];
            if (key.Length == 0 || key.Length > 64) return false;
            foreach (var candidate in new[] { QueueDirFor(dataDir), dir, full })
                if (Path.Exists(candidate) && (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0) return false;
            return key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
        }
        catch { return false; }
    }

    public static void DeletePending(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public static bool TryDeletePending(string path, string dataDir, Payload? expected = null)
    {
        lock (QueueGate)
        {
            if (!IsPendingFile(path, dataDir)) return false;
            try
            {
                if (!File.Exists(path)) return true;
                if (expected != null && (!TryLoadPending(path, out var current, out _) || current == null
                    || ContentHash(current) != ContentHash(expected))) return false;
                File.Delete(path);
                return !File.Exists(path);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>读取队列文件并区分「不存在 / 损坏或不可读」，读取异常绝不删除原件。</summary>
    public static bool TryLoadPending(string path, out Payload? payload, out string error)
    {
        payload = null;
        error = "";
        try
        {
            if (!File.Exists(path)) { error = "missing"; return false; }
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || new FileInfo(path).Length > 32768)
            { error = "corrupt"; return false; }
            var json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { error = "corrupt"; return false; }
            string? S(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            int? stars = root.TryGetProperty("stars", out var st) && st.ValueKind == JsonValueKind.Number && st.TryGetInt32(out var i) ? i : null;
            var tags = root.TryGetProperty("tags", out var tg) && tg.ValueKind == JsonValueKind.Array
                ? tg.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray() : [];
            var key = S("idempotency_key");
            var kind = S("kind");
            var version = S("app_version");
            var source = S("source");
            if (key == null || key != SanitizeKey(key) || kind == null || version == null || source == null
                || tg.ValueKind != JsonValueKind.Array || tags.Length != tg.GetArrayLength()
                || (st.ValueKind != JsonValueKind.Null && stars == null))
            { error = "corrupt"; return false; }
            var p = Create(kind, stars, tags, S("note"), version, source, key);
            if (p == null) { error = "corrupt"; return false; }
            payload = p;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = "io:" + ex.GetType().Name;
            return false;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            error = "corrupt";
            return false;
        }
    }

    /// <summary>从队列文件读回 Payload（用于重试和测试）；损坏或不可读返回 null。</summary>
    public static Payload? LoadPending(string path)
    {
        TryLoadPending(path, out var payload, out _);
        return payload;
    }

    /// <summary>
    /// 原地编辑一份草稿。内容变化时换用新幂等键并写到新文件，成功后删除旧文件，
    /// 保证「文件名 = 幂等键」不变量，也避免把用户已改过的旧内容再发一遍。
    /// 旧文件删除失败时保留两份，宁可多余也不丢内容。
    /// </summary>
    public static Payload? EditPending(string path, string dataDir, string kind, int? stars, IEnumerable<string>? tags, string? note, string? appVersion = null, Payload? expected = null)
    {
        lock (QueueGate)
        {
            if (!IsPendingFile(path, dataDir) || !TryLoadPending(path, out var old, out _) || old == null) return null;
            if (expected != null && ContentHash(old) != ContentHash(expected)) return null;
            var created = Create(kind, stars, tags, note, appVersion ?? old.AppVersion, old.Source, old.IdempotencyKey);
            if (created == null) return null;
            if (ContentHash(created) == ContentHash(old)) return old;
            created = created with { IdempotencyKey = Guid.NewGuid().ToString("N") };
            var newPath = PendingPathFor(created, dataDir);
            if (!IsPendingFile(newPath, dataDir)) return null;
            try
            {
                WritePending(newPath, created, overwrite: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
            DeletePending(path);
            return created;
        }
    }
}
