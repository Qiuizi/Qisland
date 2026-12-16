using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Qisland.Core;

public static class WorkBuddySilentConstants
{
    public const string CnAuthBase = "https://copilot.tencent.com";
    public const string CnBillingBase = "https://www.codebuddy.cn";
    public const string CnDefaultDomain = "codebuddy.cn";
    public const string ClientUserAgent = "CLI/2.63.2 CodeBuddy/2.63.2";

    public const string EpAuthState = "/v2/plugin/auth/state?platform=CLI";
    public const string EpAuthToken = "/v2/plugin/auth/token?state=";
    public const string EpLoginAccount = "/v2/plugin/login/account?state=";
    public const string EpTokenRefresh = "/v2/plugin/auth/token/refresh";
    public const string EpCheckinStatus = "/v2/billing/meter/checkin-activity-status";
    public const string EpCheckinStatusFallback = "/v2/billing/meter/checkin-status";
    public const string EpDailyCheckin = "/v2/billing/meter/daily-checkin";

    public static readonly TimeSpan TokenRefreshMargin = TimeSpan.FromDays(5);
    public static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan AuthPollInterval = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan AuthPollMaxWait = TimeSpan.FromMinutes(10);
}

public sealed class WorkBuddySilentCredential
{
    public int SchemaVersion { get; set; } = 1;
    public string CredentialId { get; set; } = LoginFile.NewId();
    public string AccessToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public long ExpiresAtUnix { get; set; }
    public string Domain { get; set; } = WorkBuddySilentConstants.CnDefaultDomain;
    public string Uid { get; set; } = "";
    public string EnterpriseId { get; set; } = "";
    public string Nickname { get; set; } = "";
    public bool SessionExpired { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public string AccountTag => AccountId.Of("workbuddy", Uid);

    [JsonIgnore]
    public string DisplayLabel =>
        !string.IsNullOrWhiteSpace(Nickname)
            ? Nickname.Trim()
            : MaskUid(Uid);

    public override string ToString() => "WorkBuddySilentCredential(redacted)";

    public WorkBuddySilentCredential Clone() => (WorkBuddySilentCredential)MemberwiseClone();

    public bool IsGlobal()
    {
        var d = (Domain ?? "").Trim().ToLowerInvariant();
        if (d == "workbuddy.ai" || d.EndsWith(".workbuddy.ai", StringComparison.Ordinal))
            return true;
        var iss = WorkBuddySilentProtocol.ReadJwtClaim(AccessToken, "iss")?.ToLowerInvariant() ?? "";
        return iss.Contains("workbuddy.ai", StringComparison.Ordinal);
    }

    public long EffectiveExpiresAtUnix()
    {
        if (ExpiresAtUnix > 0) return ExpiresAtUnix;
        return WorkBuddySilentProtocol.ReadJwtLongClaim(AccessToken, "exp");
    }

    public bool IsTokenExpiringSoon(DateTime utcNow, TimeSpan? margin = null)
    {
        var exp = EffectiveExpiresAtUnix();
        if (exp <= 0) return false;
        var nowUnix = new DateTimeOffset(AsUtc(utcNow)).ToUnixTimeSeconds();
        var marginSec = (long)(margin ?? WorkBuddySilentConstants.TokenRefreshMargin).TotalSeconds;
        return nowUnix + marginSec > exp;
    }

    public bool IsTokenExpiredNow(DateTime utcNow)
    {
        var exp = EffectiveExpiresAtUnix();
        if (exp <= 0) return false;
        var nowUnix = new DateTimeOffset(AsUtc(utcNow)).ToUnixTimeSeconds();
        return nowUnix >= exp;
    }

    private static DateTime AsUtc(DateTime dt) =>
        dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : DateTime.SpecifyKind(dt, DateTimeKind.Utc);

    private static string MaskUid(string? uid)
    {
        var s = (uid ?? "").Trim();
        if (s.Length == 0) return "已绑定国内账号";
        if (s.Length <= 4) return s[..1] + "***";
        return s[..2] + "***" + s[^2..];
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };

    public string Serialize() => JsonSerializer.Serialize(this, JsonOpts);

    public static WorkBuddySilentCredential? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            // Canonical Qisland format
            if ((root.TryGetProperty("AccessToken", out _) || root.TryGetProperty("accessToken", out _))
                && !root.TryGetProperty("auth", out _))
            {
                var c = JsonSerializer.Deserialize<WorkBuddySilentCredential>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (c != null && !string.IsNullOrWhiteSpace(c.AccessToken))
                {
                    if (string.IsNullOrWhiteSpace(c.CredentialId)) c.CredentialId = LoginFile.NewId();
                    if (string.IsNullOrWhiteSpace(c.Domain)) c.Domain = WorkBuddySilentConstants.CnDefaultDomain;
                    c.Uid ??= "";
                    c.EnterpriseId ??= "";
                    c.Nickname ??= "";
                    c.RefreshToken ??= "";
                    return c;
                }
            }

            // Upstream Maquer/workbuddy-checkin nested { auth, account, disabled } format
            if (root.TryGetProperty("auth", out var auth) && auth.ValueKind == JsonValueKind.Object)
            {
                var at = WorkBuddySilentProtocol.ReadStr(auth, "accessToken", "access_token") ?? "";
                if (string.IsNullOrWhiteSpace(at)) return null;
                var rt = WorkBuddySilentProtocol.ReadStr(auth, "refreshToken", "refresh_token") ?? "";
                var exp = WorkBuddySilentProtocol.ReadLong(auth, "expiresAt", "expires_at");
                var domain = WorkBuddySilentProtocol.ReadStr(auth, "domain") ?? WorkBuddySilentConstants.CnDefaultDomain;
                var uid = "";
                var ent = "";
                var nick = "";
                if (root.TryGetProperty("account", out var acct) && acct.ValueKind == JsonValueKind.Object)
                {
                    uid = WorkBuddySilentProtocol.ReadStr(acct, "uid", "UID") ?? "";
                    ent = WorkBuddySilentProtocol.ReadStr(acct, "enterpriseId", "enterprise_id", "EnterpriseID") ?? "";
                    nick = WorkBuddySilentProtocol.ReadStr(acct, "nickname", "Nickname") ?? "";
                }
                var disabled = WorkBuddySilentProtocol.TryReadStrictBool(root, ["disabled"], out var d) && d;
                return new WorkBuddySilentCredential
                {
                    CredentialId = LoginFile.NewId(),
                    AccessToken = at,
                    RefreshToken = rt,
                    ExpiresAtUnix = exp,
                    Domain = string.IsNullOrWhiteSpace(domain) ? WorkBuddySilentConstants.CnDefaultDomain : domain,
                    Uid = uid,
                    EnterpriseId = ent,
                    Nickname = nick,
                    SessionExpired = disabled,
                };
            }

            // Flat format fallback
            var flatAt = WorkBuddySilentProtocol.ReadStr(root, "accessToken", "access_token");
            if (!string.IsNullOrWhiteSpace(flatAt))
            {
                return new WorkBuddySilentCredential
                {
                    CredentialId = LoginFile.NewId(),
                    AccessToken = flatAt,
                    RefreshToken = WorkBuddySilentProtocol.ReadStr(root, "refreshToken", "refresh_token") ?? "",
                    ExpiresAtUnix = WorkBuddySilentProtocol.ReadLong(root, "expiresAt", "expires_at"),
                    Domain = WorkBuddySilentProtocol.ReadStr(root, "domain") ?? WorkBuddySilentConstants.CnDefaultDomain,
                    Uid = WorkBuddySilentProtocol.ReadStr(root, "uid", "UID") ?? "",
                    EnterpriseId = WorkBuddySilentProtocol.ReadStr(root, "enterpriseId", "enterprise_id") ?? "",
                    Nickname = WorkBuddySilentProtocol.ReadStr(root, "nickname", "Nickname") ?? "",
                    SessionExpired = WorkBuddySilentProtocol.TryReadStrictBool(root, ["disabled"], out var d) && d,
                };
            }
        }
        catch { }
        return null;
    }
}

public enum WorkBuddyCredentialLoadStatus
{
    None,
    Ok,
    Unknown,
    Corrupt,
}

public sealed record WorkBuddyCredentialLoadResult(
    WorkBuddyCredentialLoadStatus Status,
    WorkBuddySilentCredential? Credential,
    string? Error = null);

public interface IWorkBuddyCredentialStore
{
    WorkBuddyCredentialLoadResult Load();
    bool TrySave(WorkBuddySilentCredential credential, out string? error);
    LogoutOutcome Clear(IEnumerable<string> knownCredentialIds);
}

public sealed record WorkBuddySilentBindingInfo(
    bool IsBound,
    bool IsExpired,
    bool IsGlobalUnsupported,
    string DisplayName,
    string Domain,
    DateTime? ExpiresAtUtc,
    bool IsBindingInProgress,
    string? StatusMessage = null);

public static class WorkBuddySilentProtocol
{
    private static readonly Regex JwtRegex = new(@"eyJ[A-Za-z0-9_-]{6,}\.[A-Za-z0-9_-]{6,}\.[A-Za-z0-9_-]*", RegexOptions.CultureInvariant);
    private static readonly Regex LongSecretRegex = new(@"(?:Bearer\s+)?[A-Za-z0-9_=-]{28,}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex StateParamRegex = new(@"(state|token|code)=[^&\s]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public sealed record AuthStateStartResult(bool Success, string? State, string? AuthUrl, string? Error);

    public sealed record AuthTokenPollResult(
        bool Success,
        bool Pending,
        bool Expired,
        string? AccessToken,
        string? RefreshToken,
        long ExpiresAtUnix,
        string? Domain,
        string? Error)
    {
        public override string ToString() => $"AuthTokenPollResult(Success={Success}, Pending={Pending}, Expired={Expired})";
    }

    public sealed record AccountInfoResult(string Uid, string EnterpriseId, string Nickname);

    public sealed record TokenRefreshResult(
        bool Success,
        bool IsSessionDead,
        bool IsAuthRejected,
        string? AccessToken,
        string? RefreshToken,
        long ExpiresAtUnix,
        string? Domain,
        string? Error)
    {
        public override string ToString() => $"TokenRefreshResult(Success={Success}, Dead={IsSessionDead}, AuthRejected={IsAuthRejected})";
    }

    public sealed record StatusParseResult(WorkBuddyObservation Observation, bool IsAuth401, bool IsSessionDead);

    public sealed record ClaimParseResult(WorkBuddyClaimResult Result, bool IsAuth401, bool IsSessionDead);

    public static bool IsSessionDead(int httpStatus, int? bizCode, string? msg, string? rawBody)
    {
        if (bizCode == 12153) return true;
        if (ContainsDeadMarker(msg)) return true;
        if (ContainsDeadMarker(rawBody)) return true;
        return false;
    }

    private static bool ContainsDeadMarker(string? s) =>
        !string.IsNullOrEmpty(s) &&
        (s.Contains("Offline user session not found", StringComparison.OrdinalIgnoreCase) ||
         s.Contains("12153", StringComparison.Ordinal));

    public static string SanitizeMessage(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.Replace('\r', ' ').Replace('\n', ' ').Trim();
        s = JwtRegex.Replace(s, "[redacted-jwt]");
        s = StateParamRegex.Replace(s, "$1=[redacted]");
        s = LongSecretRegex.Replace(s, "[redacted]");
        return s.Length > 120 ? s[..120] : s;
    }

    public static (bool OkJson, int? Code, string? Msg, JsonElement? Data) ParseEnvelope(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return (false, null, null, null);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (false, null, null, null);
            int? code = root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var ci) ? ci : null;
            var msg = root.TryGetProperty("msg", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
            JsonElement? data = root.TryGetProperty("data", out var d) ? d.Clone() : null;
            return (true, code, msg, data);
        }
        catch (JsonException)
        {
            return (false, null, null, null);
        }
    }

    public static AuthStateStartResult ParseAuthStateResponse(int httpStatus, string? body)
    {
        if (httpStatus != 200)
            return new(false, null, null, $"获取授权状态失败 (HTTP {httpStatus})");

        var (ok, code, msg, data) = ParseEnvelope(body);
        if (!ok || code != 0 || data is not { ValueKind: JsonValueKind.Object } d)
            return new(false, null, null, $"获取授权状态失败 (code={code?.ToString() ?? "?"} {SanitizeMessage(msg)})");

        var state = ReadStr(d, "state", "State");
        if (string.IsNullOrWhiteSpace(state))
            return new(false, null, null, "授权接口未返回 state");

        var authUrl = ReadStr(d, "authUrl", "auth_url", "AuthURL");
        if (string.IsNullOrWhiteSpace(authUrl))
            authUrl = $"{WorkBuddySilentConstants.CnAuthBase}/login?state={Uri.EscapeDataString(state)}&platform=CLI";

        if (!Uri.TryCreate(authUrl, UriKind.Absolute, out var uri) || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return new(false, null, null, "授权地址非有效 HTTPS 链接，已拒绝打开");

        return new(true, state.Trim(), authUrl.Trim(), null);
    }

    public static AuthTokenPollResult ParseAuthTokenPollResponse(int httpStatus, string? body, DateTime utcNow)
    {
        var (ok, code, msg, data) = ParseEnvelope(body);
        if (IsSessionDead(httpStatus, code, msg, body) || httpStatus == 404)
            return new(false, false, true, null, null, 0, null, "授权会话已失效或过期，请重新发起绑定");

        if (httpStatus >= 400)
            return new(false, true, false, null, null, 0, null, null);

        if (httpStatus != 200 || !ok)
            return new(false, true, false, null, null, 0, null, null);

        if (code == 0 && data is { ValueKind: JsonValueKind.Object } d)
        {
            var accessToken = ReadStr(d, "access_token", "accessToken");
            if (!string.IsNullOrWhiteSpace(accessToken))
            {
                var refreshToken = ReadStr(d, "refresh_token", "refreshToken") ?? "";
                var expiresIn = ReadLong(d, "expires_in", "expiresIn");
                var domain = ReadStr(d, "domain");
                var expiresAt = expiresIn > 0
                    ? new DateTimeOffset(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc)).ToUnixTimeSeconds() + expiresIn
                    : ReadJwtLongClaim(accessToken, "exp");
                return new(
                    Success: true,
                    Pending: false,
                    Expired: false,
                    AccessToken: accessToken,
                    RefreshToken: refreshToken,
                    ExpiresAtUnix: expiresAt,
                    Domain: string.IsNullOrWhiteSpace(domain) ? WorkBuddySilentConstants.CnDefaultDomain : domain.Trim(),
                    Error: null);
            }
        }

        if (code == 11217)
            return new(false, true, false, null, null, 0, null, null);

        return new(false, true, false, null, null, 0, null, code is not null ? $"code={code} {SanitizeMessage(msg)}" : null);
    }

    public static AccountInfoResult ParseAccountInfo(int httpStatus, string? body, string accessToken)
    {
        var uid = "";
        var enterpriseId = "";
        var nickname = "";

        if (httpStatus == 200)
        {
            var (ok, code, _, data) = ParseEnvelope(body);
            if (ok && code == 0 && data is { ValueKind: JsonValueKind.Object } d)
            {
                uid = ReadStr(d, "uid", "UID") ?? "";
                enterpriseId = ReadStr(d, "enterprise_id", "enterpriseId", "EnterpriseID") ?? "";
                nickname = ReadStr(d, "nickname", "Nickname") ?? "";
            }
        }

        if (string.IsNullOrWhiteSpace(uid))
            uid = ReadJwtClaim(accessToken, "uid") ?? ReadJwtClaim(accessToken, "sub") ?? ReadJwtClaim(accessToken, "user_id") ?? "";
        if (string.IsNullOrWhiteSpace(enterpriseId))
            enterpriseId = ReadJwtClaim(accessToken, "enterpriseId") ?? ReadJwtClaim(accessToken, "enterprise_id") ?? "";
        if (string.IsNullOrWhiteSpace(nickname))
            nickname = ReadJwtClaim(accessToken, "nickname") ?? ReadJwtClaim(accessToken, "name") ?? "";

        return new(uid.Trim(), enterpriseId.Trim(), nickname.Trim());
    }

    public static TokenRefreshResult ParseRefreshResponse(int httpStatus, string? body, DateTime utcNow)
    {
        var (ok, code, msg, data) = ParseEnvelope(body);
        var dead = IsSessionDead(httpStatus, code, msg, body);
        if (dead)
            return new(false, true, true, null, null, 0, null, "授权会话已失效 (12153)，请重新连接腾讯账号");

        if (httpStatus == 401)
            return new(false, false, true, null, null, 0, null, "令牌续期被拒绝 (HTTP 401)，请重新连接腾讯账号");

        if (httpStatus < 200 || httpStatus >= 300)
            return new(false, false, false, null, null, 0, null, $"续期请求失败 (HTTP {httpStatus})");

        if (!ok || code != 0)
            return new(false, false, false, null, null, 0, null, $"续期失败 (code={code?.ToString() ?? "?"} {SanitizeMessage(msg)})");

        if (data is not { ValueKind: JsonValueKind.Object } d)
            return new(false, false, false, null, null, 0, null, "续期响应缺少数据对象");

        var accessToken = ReadStr(d, "accessToken", "access_token");
        if (string.IsNullOrWhiteSpace(accessToken))
            return new(false, false, false, null, null, 0, null, "续期响应缺少新访问令牌");

        var refreshToken = ReadStr(d, "refreshToken", "refresh_token");
        var domain = ReadStr(d, "domain");
        var expiresIn = ReadLong(d, "expiresIn", "expires_in");
        var expiresAt = expiresIn > 0
            ? new DateTimeOffset(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc)).ToUnixTimeSeconds() + expiresIn
            : ReadJwtLongClaim(accessToken, "exp");

        return new(true, false, false, accessToken, refreshToken, expiresAt, domain, null);
    }

    public static StatusParseResult ParseCheckinStatusResponse(int httpStatus, string? body, string activityDate, string? accountTag)
    {
        var (ok, code, msg, data) = ParseEnvelope(body);
        var dead = IsSessionDead(httpStatus, code, msg, body);
        if (dead)
            return new(new(WorkBuddyProbeStatus.LoginRequired, activityDate, AccountTag: accountTag,
                Detail: "腾讯账号会话已失效 (12153)，请重新连接", IsRemote: true, RemoteStatusCode: "session_dead"), true, true);

        if (httpStatus == 401)
            return new(new(WorkBuddyProbeStatus.LoginRequired, activityDate, AccountTag: accountTag,
                Detail: "登录鉴权失败 (HTTP 401)，请重新连接", IsRemote: true, RemoteStatusCode: "unauthorized"), true, false);

        if (httpStatus < 200 || httpStatus >= 300)
            return new(new(WorkBuddyProbeStatus.TransientError, activityDate, AccountTag: accountTag,
                Detail: $"查询签到状态失败 (HTTP {httpStatus})", IsRemote: false, RemoteStatusCode: $"http_{httpStatus}"), false, false);

        if (!ok || (code ?? 0) != 0)
            return new(new(WorkBuddyProbeStatus.TransientError, activityDate, AccountTag: accountTag,
                Detail: $"查询签到状态返回异常 (code={code?.ToString() ?? "?"})", IsRemote: false, RemoteStatusCode: $"code_{code?.ToString() ?? "bad"}"), false, false);

        if (data is not { ValueKind: JsonValueKind.Object } d)
            return new(new(WorkBuddyProbeStatus.Ambiguous, activityDate, AccountTag: accountTag,
                Detail: "服务端状态响应缺少数据对象，视为未知状态（零提交）", IsRemote: true, RemoteStatusCode: "missing_data"), false, false);

        // 状态字段缺失必须视为未知（不能默认为 false 后直接去领）
        var hasToday = TryReadStrictBool(d, ["today_checked_in", "todayCheckedIn"], out var todayCheckedIn)
                       || TryReadStrictBool(d, ["today_checked", "todayChecked"], out todayCheckedIn);
        var hasActive = TryReadStrictBool(d, ["active", "Active"], out var active);

        var obsDate = ParseOptionalActivityDate(d) ?? activityDate;
        var todayCredit = ReadInt(d, "today_credit", "todayCredit");
        int? points = todayCredit > 0 ? todayCredit : null;

        if (hasToday && todayCheckedIn)
        {
            return new(new(WorkBuddyProbeStatus.AlreadyClaimed, obsDate, points, accountTag,
                "远端已核对：今日已领取", IsRemote: true, RemoteStatusCode: "already_claimed"), false, false);
        }

        if (!hasToday)
        {
            return new(new(WorkBuddyProbeStatus.Ambiguous, obsDate, AccountTag: accountTag,
                Detail: "服务端响应缺少今日签到状态字段，已视为未知状态（零提交）", IsRemote: true, RemoteStatusCode: "missing_status_field"), false, false);
        }

        if (!hasActive)
        {
            return new(new(WorkBuddyProbeStatus.Ambiguous, obsDate, AccountTag: accountTag,
                Detail: "服务端响应缺少活动开启字段，已视为未知状态（零提交）", IsRemote: true, RemoteStatusCode: "missing_active_field"), false, false);
        }

        if (!active)
        {
            return new(new(WorkBuddyProbeStatus.ActivityEnded, obsDate, AccountTag: accountTag,
                Detail: "服务端返回签到活动未开启", IsRemote: true, RemoteStatusCode: "inactive"), false, false);
        }

        return new(new(WorkBuddyProbeStatus.Claimable, obsDate, AccountTag: accountTag,
            Detail: "远端查询：今日待领取", IsRemote: true, RemoteStatusCode: "claimable"), false, false);
    }

    public static ClaimParseResult ParseDailyClaimResponse(int httpStatus, string? body)
    {
        var (ok, code, msg, _) = ParseEnvelope(body);
        var dead = IsSessionDead(httpStatus, code, msg, body);
        if (dead)
            return new(new(WorkBuddyClaimOutcome.LoginRequired, Invoked: false, "腾讯账号会话已失效 (12153)，请重新连接"), true, true);

        if (httpStatus == 401)
            return new(new(WorkBuddyClaimOutcome.LoginRequired, Invoked: false, "登录鉴权失败 (HTTP 401)"), true, false);

        if (httpStatus >= 200 && httpStatus < 300 && ok && (code ?? -1) == 0)
            return new(new(WorkBuddyClaimOutcome.SuccessConfirmed, Invoked: true), false, false);

        var safeMsg = SanitizeMessage(msg);
        if (code == 11216 || IsAlreadyClaimedMessage(safeMsg))
            return new(new(WorkBuddyClaimOutcome.AlreadyClaimed, Invoked: true, "服务端返回今日已签到"), false, false);

        // 请求已发往服务端但未得到明确成功回执（如 5xx、未知错误码或非 JSON）：视为待核实，后续只查结果不重提
        return new(new(WorkBuddyClaimOutcome.UncertainAfterInvoke, Invoked: true,
            $"提交返回未决状态 (HTTP {httpStatus}{(code is not null ? $" code={code}" : "")})，已转为只查结果"), false, false);
    }

    private static bool IsAlreadyClaimedMessage(string msg) =>
        msg.Contains("already", StringComparison.OrdinalIgnoreCase) ||
        msg.Contains("已签", StringComparison.Ordinal) ||
        msg.Contains("已领", StringComparison.Ordinal) ||
        msg.Contains("今日", StringComparison.Ordinal);

    private static string? ParseOptionalActivityDate(JsonElement d)
    {
        var raw = ReadStr(d, "activity_date", "activityDate", "date");
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
            ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;
    }

    internal static string? ReadStr(JsonElement obj, params string[] keys)
    {
        foreach (var k in keys)
        {
            if (obj.TryGetProperty(k, out var el) && el.ValueKind == JsonValueKind.String)
                return el.GetString();
        }
        return null;
    }

    internal static long ReadLong(JsonElement obj, params string[] keys)
    {
        foreach (var k in keys)
        {
            if (!obj.TryGetProperty(k, out var el)) continue;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var n)) return n;
            if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) return n;
        }
        return 0;
    }

    internal static int ReadInt(JsonElement obj, params string[] keys)
    {
        var v = ReadLong(obj, keys);
        return v > int.MaxValue ? int.MaxValue : v < int.MinValue ? int.MinValue : (int)v;
    }

    internal static bool TryReadStrictBool(JsonElement obj, string[] keys, out bool value)
    {
        value = false;
        foreach (var k in keys)
        {
            if (!obj.TryGetProperty(k, out var el)) continue;
            switch (el.ValueKind)
            {
                case JsonValueKind.True:
                    value = true;
                    return true;
                case JsonValueKind.False:
                    value = false;
                    return true;
                case JsonValueKind.Number when el.TryGetInt64(out var n) && (n == 0 || n == 1):
                    value = n == 1;
                    return true;
                case JsonValueKind.String:
                    var s = (el.GetString() ?? "").Trim().ToLowerInvariant();
                    if (s is "true" or "1") { value = true; return true; }
                    if (s is "false" or "0") { value = false; return true; }
                    return false;
                default:
                    return false;
            }
        }
        return false;
    }

    public static string? ReadJwtClaim(string? jwt, string claim)
    {
        if (string.IsNullOrWhiteSpace(jwt)) return null;
        var payload = DecodeJwtPayload(jwt);
        if (payload == null) return null;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!doc.RootElement.TryGetProperty(claim, out var el)) return null;
            return el.ValueKind switch
            {
                JsonValueKind.String => el.GetString(),
                JsonValueKind.Number => el.GetRawText(),
                _ => null,
            };
        }
        catch { return null; }
    }

    public static long ReadJwtLongClaim(string? jwt, string claim)
    {
        var raw = ReadJwtClaim(jwt, claim);
        return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    private static byte[]? DecodeJwtPayload(string jwt)
    {
        var parts = jwt.Split('.');
        if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[1])) return null;
        var p = parts[1].Replace('-', '+').Replace('_', '/');
        var mod = p.Length % 4;
        if (mod == 2) p += "==";
        else if (mod == 3) p += "=";
        else if (mod == 1) return null;
        try { return Convert.FromBase64String(p); }
        catch { return null; }
    }
}

public sealed class WorkBuddySilentClient : IWorkBuddyClient, IDisposable
{
    private readonly Func<bool> _isEnabled;
    private readonly Func<bool> _isAutoClaimEnabled;
    private readonly IWorkBuddyCredentialStore _store;
    private readonly Func<DateTime> _utcNow;
    private readonly TimeSpan _requestTimeout;
    private readonly Action<string>? _log;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _credGate = new(1, 1);

    private string? _lastReadDay;
    private string? _lastReadAccountTag;
    private int _statusQueries;
    private int _claimRequests;
    private int _refreshRequests;
    private int _authRequests;

    public WorkBuddySilentClient(
        Func<bool> isEnabled,
        Func<bool> isAutoClaimEnabled,
        IWorkBuddyCredentialStore store,
        HttpMessageHandler? handler = null,
        Func<DateTime>? utcNow = null,
        TimeSpan? requestTimeout = null,
        Action<string>? log = null)
    {
        _isEnabled = isEnabled;
        _isAutoClaimEnabled = isAutoClaimEnabled;
        _store = store;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _requestTimeout = requestTimeout ?? WorkBuddySilentConstants.DefaultRequestTimeout;
        _log = log;
        _http = handler != null
            ? new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan }
            : new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }, disposeHandler: true)
            { Timeout = Timeout.InfiniteTimeSpan };
    }

    public int StatusQueries => Volatile.Read(ref _statusQueries);
    public int ClaimRequests => Volatile.Read(ref _claimRequests);
    public int RefreshRequests => Volatile.Read(ref _refreshRequests);
    public int AuthRequests => Volatile.Read(ref _authRequests);

    public bool IsEnabled() => _isEnabled();

    public WorkBuddySilentBindingInfo GetBindingInfo(bool isBindingInProgress = false)
    {
        var load = _store.Load();
        if (load.Status == WorkBuddyCredentialLoadStatus.Unknown)
            return new(false, false, false, "", "", null, isBindingInProgress, "凭据清理状态暂不可读，请稍后重试");
        if (load.Status == WorkBuddyCredentialLoadStatus.Corrupt)
            return new(false, false, false, "", "", null, isBindingInProgress, "本地加密凭据损坏或无法解密，请重新连接");
        if (load.Credential == null)
            return new(false, false, false, "", "", null, isBindingInProgress);

        var c = load.Credential;
        var exp = c.EffectiveExpiresAtUnix();
        DateTime? expUtc = exp > 0 && exp <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ? DateTimeOffset.FromUnixTimeSeconds(exp).UtcDateTime : null;
        return new(
            IsBound: true,
            IsExpired: c.SessionExpired,
            IsGlobalUnsupported: c.IsGlobal(),
            DisplayName: c.DisplayLabel,
            Domain: c.Domain,
            ExpiresAtUtc: expUtc,
            IsBindingInProgress: isBindingInProgress);
    }

    public WorkBuddyObservation ReadToday(CancellationToken ct) =>
        ReadTodayAsync(ct).GetAwaiter().GetResult();

    public WorkBuddyClaimResult ClaimOnce(string? expectedAccountTag, CancellationToken ct) =>
        ClaimOnceAsync(expectedAccountTag, ct).GetAwaiter().GetResult();

    public async Task<WorkBuddySilentProtocol.AuthStateStartResult> StartAuthAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _authRequests);
        var (status, body, err) = await SendJsonAsync(
            HttpMethod.Post,
            WorkBuddySilentConstants.CnAuthBase + WorkBuddySilentConstants.EpAuthState,
            bodyJson: "{}",
            headers: null,
            ct);
        if (err != null)
            return new(false, null, null, err);
        return WorkBuddySilentProtocol.ParseAuthStateResponse(status, body);
    }

    public async Task<WorkBuddySilentProtocol.AuthTokenPollResult> PollAuthOnceAsync(string state, CancellationToken ct)
    {
        Interlocked.Increment(ref _authRequests);
        var url = WorkBuddySilentConstants.CnAuthBase + WorkBuddySilentConstants.EpAuthToken + Uri.EscapeDataString(state);
        var (status, body, err) = await SendJsonAsync(HttpMethod.Get, url, bodyJson: null, headers: null, ct);
        if (err != null)
            return new(false, Pending: true, Expired: false, null, null, 0, null, err);
        return WorkBuddySilentProtocol.ParseAuthTokenPollResponse(status, body, _utcNow());
    }

    public async Task<(bool Ok, string Message, WorkBuddySilentCredential? Credential)> CompleteAuthAndSaveAsync(
        string state,
        WorkBuddySilentProtocol.AuthTokenPollResult tokenResult,
        CancellationToken ct)
    {
        if (!tokenResult.Success || string.IsNullOrWhiteSpace(tokenResult.AccessToken))
            return (false, tokenResult.Error ?? "未获取到有效令牌", null);

        Interlocked.Increment(ref _authRequests);
        var acctUrl = WorkBuddySilentConstants.CnAuthBase + WorkBuddySilentConstants.EpLoginAccount + Uri.EscapeDataString(state);
        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Authorization"] = "Bearer " + tokenResult.AccessToken,
        };
        var (status, body, _) = await SendJsonAsync(HttpMethod.Get, acctUrl, bodyJson: null, headers, ct);
        var acct = WorkBuddySilentProtocol.ParseAccountInfo(status, body, tokenResult.AccessToken);

        var cred = new WorkBuddySilentCredential
        {
            CredentialId = LoginFile.NewId(),
            AccessToken = tokenResult.AccessToken,
            RefreshToken = tokenResult.RefreshToken ?? "",
            ExpiresAtUnix = tokenResult.ExpiresAtUnix,
            Domain = string.IsNullOrWhiteSpace(tokenResult.Domain) ? WorkBuddySilentConstants.CnDefaultDomain : tokenResult.Domain,
            Uid = acct.Uid,
            EnterpriseId = acct.EnterpriseId,
            Nickname = acct.Nickname,
            SessionExpired = false,
            UpdatedAtUtc = _utcNow(),
        };

        if (cred.IsGlobal())
            return (false, "检测到国际版账号 (workbuddy.ai)，本功能仅支持 WorkBuddy 国内个人账号", null);

        if (string.IsNullOrWhiteSpace(cred.Uid))
            return (false, "未能识别账号 UID，请重新在腾讯页面完成授权", null);

        await _credGate.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (!_store.TrySave(cred, out var saveErr))
                return (false, "加密保存凭据失败：" + (saveErr ?? "未知错误"), null);
        }
        finally
        {
            _credGate.Release();
        }

        _log?.Invoke("WorkBuddy 静默授权: 绑定成功");
        return (true, $"已绑定国内账号 {cred.DisplayLabel}", cred);
    }

    public async Task<(bool Ok, string Message)> ForceRefreshAsync(CancellationToken ct)
    {
        await _credGate.WaitAsync(ct);
        try
        {
            var load = _store.Load();
            if (load.Status != WorkBuddyCredentialLoadStatus.Ok || load.Credential == null)
                return (false, "未绑定可用凭据");
            var (ok, _, _, _, msg) = await TryRefreshLockedAsync(load.Credential, ct);
            return (ok, msg);
        }
        finally
        {
            _credGate.Release();
        }
    }

    /// <summary>Read check-in status without blocking the calling thread or submitting a claim.</summary>
    public async Task<WorkBuddyObservation> ReadTodayAsync(CancellationToken ct)
    {
        var today = WorkBuddyCheckinEngine.ActivityDay(_utcNow());
        _lastReadDay = null;
        _lastReadAccountTag = null;

        await _credGate.WaitAsync(ct);
        try
        {
            var load = _store.Load();
            if (load.Status == WorkBuddyCredentialLoadStatus.Unknown)
                return new(WorkBuddyProbeStatus.TransientError, today, Detail: "本地凭据状态暂时不可读，稍后重试");
            if (load.Status == WorkBuddyCredentialLoadStatus.Corrupt)
                return new(WorkBuddyProbeStatus.LoginRequired, today, Detail: "本地加密凭据已损坏，请重新连接腾讯账号");
            if (load.Credential == null)
                return new(WorkBuddyProbeStatus.LoginRequired, today, Detail: "未绑定腾讯账号，请在设置中连接");

            var cred = load.Credential;
            if (cred.SessionExpired)
                return new(WorkBuddyProbeStatus.LoginRequired, today, AccountTag: cred.AccountTag, Detail: "腾讯账号授权已失效，请重新连接");

            if (cred.IsGlobal())
                return new(WorkBuddyProbeStatus.LoginRequired, today, AccountTag: cred.AccountTag, Detail: "仅支持国内个人账号（codebuddy.cn），请重新绑定国内账号");

            if (cred.IsTokenExpiringSoon(_utcNow()))
            {
                var (refOk, dead, authRej, refreshed, refErr) = await TryRefreshLockedAsync(cred, ct);
                if (refOk && refreshed != null)
                {
                    cred = refreshed;
                }
                else if (dead || authRej)
                {
                    return new(WorkBuddyProbeStatus.LoginRequired, today, AccountTag: cred.AccountTag, Detail: refErr);
                }
                else if (cred.IsTokenExpiredNow(_utcNow()))
                {
                    return new(WorkBuddyProbeStatus.TransientError, today, AccountTag: cred.AccountTag, Detail: refErr);
                }
            }

            var res = await QueryStatusOnceAsync(cred, today, ct);
            if (res.IsAuth401 && !res.IsSessionDead)
            {
                var (refOk, dead, authRej, refreshed, refErr) = await TryRefreshLockedAsync(cred, ct);
                if (refOk && refreshed != null)
                {
                    cred = refreshed;
                    res = await QueryStatusOnceAsync(cred, today, ct);
                }
                else if (dead || authRej)
                {
                    return new(WorkBuddyProbeStatus.LoginRequired, today, AccountTag: cred.AccountTag, Detail: refErr);
                }
                else
                {
                    return new(WorkBuddyProbeStatus.TransientError, today, AccountTag: cred.AccountTag, Detail: refErr);
                }
            }

            if (res.IsSessionDead || res.Observation.Status == WorkBuddyProbeStatus.LoginRequired)
            {
                MarkSessionExpiredLocked(cred);
                return res.Observation;
            }

            var obs = res.Observation;
            if (obs.Status == WorkBuddyProbeStatus.Claimable)
            {
                if ((!string.IsNullOrWhiteSpace(obs.ActivityDate) && obs.ActivityDate != today) ||
                    WorkBuddyCheckinEngine.ActivityDay(_utcNow()) != today)
                    return new(WorkBuddyProbeStatus.TransientError, today, AccountTag: cred.AccountTag,
                        Detail: "活动日期不一致，请重新查询", IsRemote: true, RemoteStatusCode: "stale_eligibility");
                _lastReadDay = today;
                _lastReadAccountTag = cred.AccountTag;
                if (!_isAutoClaimEnabled())
                {
                    return new(
                        WorkBuddyProbeStatus.UnverifiedClient,
                        obs.ActivityDate ?? today,
                        obs.RewardPoints,
                        cred.AccountTag,
                        "远端查询：今日待领取（未开启自动领取积分）",
                        IsRemote: true,
                        RemoteStatusCode: "claimable_readonly");
                }
            }

            return obs;
        }
        finally
        {
            _credGate.Release();
        }
    }

    private async Task<WorkBuddyClaimResult> ClaimOnceAsync(string? expectedAccountTag, CancellationToken ct)
    {
        if (!_isEnabled() || !_isAutoClaimEnabled())
            return new(WorkBuddyClaimOutcome.UserDisabledBeforeInvoke, Invoked: false, "开关已关闭，未执行静默领取");

        var today = WorkBuddyCheckinEngine.ActivityDay(_utcNow());
        if (!string.Equals(_lastReadDay, today, StringComparison.Ordinal))
            return new(WorkBuddyClaimOutcome.AbortedBeforeInvoke, Invoked: false, "活动日已变化，等待重新查询");

        await _credGate.WaitAsync(ct);
        try
        {
            var load = _store.Load();
            if (load.Status == WorkBuddyCredentialLoadStatus.Unknown)
                return new(WorkBuddyClaimOutcome.TransientError, Invoked: false, "本地凭据暂时不可读，未提交");
            if (load.Credential == null || load.Credential.SessionExpired)
                return new(WorkBuddyClaimOutcome.LoginRequired, Invoked: false, "腾讯账号授权已失效，请重新连接");
            if (load.Credential.IsGlobal())
                return new(WorkBuddyClaimOutcome.LoginRequired, Invoked: false, "仅支持国内个人账号");

            var cred = load.Credential;
            if (!string.IsNullOrWhiteSpace(expectedAccountTag) && !string.Equals(cred.AccountTag, expectedAccountTag, StringComparison.Ordinal))
                return new(WorkBuddyClaimOutcome.AccountChangedBeforeInvoke, Invoked: false, "绑定账号已变化，已中止提交");
            if (!string.IsNullOrWhiteSpace(_lastReadAccountTag) && !string.Equals(cred.AccountTag, _lastReadAccountTag, StringComparison.Ordinal))
                return new(WorkBuddyClaimOutcome.AccountChangedBeforeInvoke, Invoked: false, "绑定账号已变化，已中止提交");

            if (cred.IsTokenExpiringSoon(_utcNow()))
            {
                var (refOk, dead, authRej, refreshed, refErr) = await TryRefreshLockedAsync(cred, ct);
                if (refOk && refreshed != null) cred = refreshed;
                else if (dead || authRej) return new(WorkBuddyClaimOutcome.LoginRequired, Invoked: false, refErr);
                else if (cred.IsTokenExpiredNow(_utcNow())) return new(WorkBuddyClaimOutcome.TransientError, Invoked: false, refErr);
            }

            if (!_isEnabled() || !_isAutoClaimEnabled())
                return new(WorkBuddyClaimOutcome.UserDisabledBeforeInvoke, Invoked: false, "开关已关闭，未执行静默领取");

            var claimRes = await PostDailyCheckinOnceAsync(cred, ct);
            if (claimRes.IsAuth401 && !claimRes.IsSessionDead)
            {
                var (refOk, dead, authRej, refreshed, refErr) = await TryRefreshLockedAsync(cred, ct);
                if (refOk && refreshed != null)
                {
                    cred = refreshed;
                    claimRes = await PostDailyCheckinOnceAsync(cred, ct);
                }
                else if (dead || authRej)
                {
                    return new(WorkBuddyClaimOutcome.LoginRequired, Invoked: false, refErr);
                }
                else
                {
                    return new(WorkBuddyClaimOutcome.TransientError, Invoked: false, refErr);
                }
            }

            if (claimRes.IsSessionDead || claimRes.Result.Outcome == WorkBuddyClaimOutcome.LoginRequired)
                MarkSessionExpiredLocked(cred);

            return claimRes.Result;
        }
        finally
        {
            _credGate.Release();
        }
    }

    private async Task<WorkBuddySilentProtocol.StatusParseResult> QueryStatusOnceAsync(WorkBuddySilentCredential cred, string today, CancellationToken ct)
    {
        var headers = BuildBillingHeaders(cred);
        WorkBuddySilentProtocol.StatusParseResult? lastRes = null;

        foreach (var ep in new[] { WorkBuddySilentConstants.EpCheckinStatus, WorkBuddySilentConstants.EpCheckinStatusFallback })
        {
            Interlocked.Increment(ref _statusQueries);
            var (status, body, err) = await SendJsonAsync(
                HttpMethod.Post,
                WorkBuddySilentConstants.CnBillingBase + ep,
                bodyJson: "{}",
                headers,
                ct);

            if (err != null)
            {
                _log?.Invoke($"WorkBuddy 静默请求: POST {ep} -> {err}");
                lastRes = new(new(WorkBuddyProbeStatus.TransientError, today, AccountTag: cred.AccountTag, Detail: err), false, false);
                if (ct.IsCancellationRequested) break;
                continue;
            }

            var parsed = WorkBuddySilentProtocol.ParseCheckinStatusResponse(status, body, today, cred.AccountTag);
            _log?.Invoke($"WorkBuddy 静默请求: POST {ep} -> HTTP {status}, status={parsed.Observation.Status}, code={parsed.Observation.RemoteStatusCode ?? "-"}");

            if (parsed.IsAuth401 || parsed.IsSessionDead)
                return parsed;

            if (parsed.Observation.IsRemote)
                return parsed;

            lastRes = parsed;
        }

        return lastRes ?? new(new(WorkBuddyProbeStatus.TransientError, today, AccountTag: cred.AccountTag, Detail: "暂时无法查询服务端签到状态"), false, false);
    }

    private async Task<WorkBuddySilentProtocol.ClaimParseResult> PostDailyCheckinOnceAsync(WorkBuddySilentCredential cred, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return new(new(WorkBuddyClaimOutcome.AbortedBeforeInvoke, Invoked: false, "提交前已取消，未发送请求"), false, false);

        // Also checked immediately before a retry after a 401. A refresh
        // can outlive the user's opt-in or the current activity day.
        if (!_isEnabled() || !_isAutoClaimEnabled())
            return new(new(WorkBuddyClaimOutcome.UserDisabledBeforeInvoke, false, "开关已关闭，未发送请求"), false, false);
        if (_lastReadDay != WorkBuddyCheckinEngine.ActivityDay(_utcNow()))
            return new(new(WorkBuddyClaimOutcome.AbortedBeforeInvoke, false, "活动日已变化，请重新查询"), false, false);
        Interlocked.Increment(ref _claimRequests);
        var headers = BuildBillingHeaders(cred);
        var (status, body, err) = await SendJsonAsync(
            HttpMethod.Post,
            WorkBuddySilentConstants.CnBillingBase + WorkBuddySilentConstants.EpDailyCheckin,
            bodyJson: "{}",
            headers,
            ct,
            suppressCallerCancelThrow: true);

        if (err != null)
        {
            // 请求一旦发出后遇到超时/网络中断/取消，均可能已在服务端生效：必须标记 Invoked=true，后续只查结果不重提
            _log?.Invoke($"WorkBuddy 静默请求: POST {WorkBuddySilentConstants.EpDailyCheckin} -> 未决({err})");
            return new(new(WorkBuddyClaimOutcome.UncertainAfterInvoke, Invoked: true, $"{err}，已转为只查结果"), false, false);
        }

        var parsed = WorkBuddySilentProtocol.ParseDailyClaimResponse(status, body);
        _log?.Invoke($"WorkBuddy 静默请求: POST {WorkBuddySilentConstants.EpDailyCheckin} -> HTTP {status}, outcome={parsed.Result.Outcome}");
        return parsed;
    }

    private async Task<(bool Ok, bool IsSessionDead, bool IsAuthRejected, WorkBuddySilentCredential? Updated, string Message)> TryRefreshLockedAsync(
        WorkBuddySilentCredential cred,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cred.RefreshToken))
        {
            MarkSessionExpiredLocked(cred);
            return (false, true, true, null, "缺少续期令牌，请重新连接腾讯账号");
        }

        Interlocked.Increment(ref _refreshRequests);
        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["X-Refresh-Token"] = cred.RefreshToken,
            ["X-Auth-Refresh-Source"] = "workbuddy",
        };
        if (!string.IsNullOrWhiteSpace(cred.EnterpriseId))
            headers["X-Enterprise-Id"] = cred.EnterpriseId;

        var (status, body, err) = await SendJsonAsync(
            HttpMethod.Post,
            WorkBuddySilentConstants.CnAuthBase + WorkBuddySilentConstants.EpTokenRefresh,
            bodyJson: "{}",
            headers,
            ct);

        if (err != null)
        {
            _log?.Invoke($"WorkBuddy 静默请求: POST {WorkBuddySilentConstants.EpTokenRefresh} -> {err}");
            return (false, false, false, null, err);
        }

        var parsed = WorkBuddySilentProtocol.ParseRefreshResponse(status, body, _utcNow());
        _log?.Invoke($"WorkBuddy 静默请求: POST {WorkBuddySilentConstants.EpTokenRefresh} -> HTTP {status}, ok={parsed.Success}, dead={parsed.IsSessionDead}");

        if (parsed.IsSessionDead || parsed.IsAuthRejected)
        {
            MarkSessionExpiredLocked(cred);
            return (false, parsed.IsSessionDead, true, null, parsed.Error ?? "授权已失效，请重新连接腾讯账号");
        }

        if (!parsed.Success || string.IsNullOrWhiteSpace(parsed.AccessToken))
            return (false, false, false, null, parsed.Error ?? "续期失败");

        var next = cred.Clone();
        next.AccessToken = parsed.AccessToken;
        if (!string.IsNullOrWhiteSpace(parsed.RefreshToken))
            next.RefreshToken = parsed.RefreshToken;
        if (!string.IsNullOrWhiteSpace(parsed.Domain))
            next.Domain = parsed.Domain;
        if (parsed.ExpiresAtUnix > 0)
            next.ExpiresAtUnix = parsed.ExpiresAtUnix;
        next.SessionExpired = false;
        next.UpdatedAtUtc = _utcNow();

        if (!_store.TrySave(next, out var saveErr))
        {
            _log?.Invoke("WorkBuddy 静默续期: 写入加密凭据失败: " + (saveErr ?? "unknown"));
            return (false, false, false, null, "续期后保存加密凭据失败");
        }

        return (true, false, false, next, "令牌已续期");
    }

    private void MarkSessionExpiredLocked(WorkBuddySilentCredential cred)
    {
        if (cred.SessionExpired) return;
        var next = cred.Clone();
        next.SessionExpired = true;
        next.UpdatedAtUtc = _utcNow();
        _store.TrySave(next, out _);
    }

    private static Dictionary<string, string> BuildBillingHeaders(WorkBuddySilentCredential cred)
    {
        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Authorization"] = "Bearer " + cred.AccessToken,
        };
        if (!string.IsNullOrWhiteSpace(cred.Uid))
            headers["X-User-Id"] = cred.Uid;
        if (!string.IsNullOrWhiteSpace(cred.EnterpriseId))
        {
            headers["X-Enterprise-Id"] = cred.EnterpriseId;
            headers["X-Tenant-Id"] = cred.EnterpriseId;
        }
        var domain = string.IsNullOrWhiteSpace(cred.Domain) ? WorkBuddySilentConstants.CnDefaultDomain : cred.Domain;
        headers["X-Domain"] = domain;
        return headers;
    }

    private async Task<(int HttpStatus, string Body, string? Error)> SendJsonAsync(
        HttpMethod method,
        string url,
        string? bodyJson,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken ct,
        bool suppressCallerCancelThrow = false)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.TryAddWithoutValidation("User-Agent", WorkBuddySilentConstants.ClientUserAgent);
        if (headers != null)
        {
            foreach (var (k, v) in headers)
                req.Headers.TryAddWithoutValidation(k, v);
        }
        if (bodyJson != null)
            req.Content = new StringContent(bodyJson, Encoding.UTF8, "application/json");

        using var timeoutCts = new CancellationTokenSource(_requestTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        try
        {
            using var resp = await _http.SendAsync(req, linked.Token);
            var body = await resp.Content.ReadAsStringAsync(linked.Token);
            return ((int)resp.StatusCode, body, null);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return (0, "", $"请求超时 ({(int)Math.Ceiling(_requestTimeout.TotalSeconds)}s)");
        }
        catch (OperationCanceledException) when (suppressCallerCancelThrow)
        {
            return (0, "", "请求已中断");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            var code = ex is HttpRequestException h && h.StatusCode is { } sc ? sc.ToString() : "连接异常";
            return (0, "", $"网络请求失败 ({code})");
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _credGate.Dispose();
    }
}

/// <summary>
/// 静默模式与桌面模式严格互斥路由器：
/// 静默模式下绝不调用桌面 OCR / 脚本引擎；且提交前校验期间模式未发生切换。
/// </summary>
public sealed class WorkBuddyDispatchClient(
    Func<bool> isSilentMode,
    IWorkBuddyClient silentClient,
    IWorkBuddyClient desktopClient) : IWorkBuddyClient
{
    private bool? _lastReadSilent;

    public bool IsEnabled() => isSilentMode() ? silentClient.IsEnabled() : desktopClient.IsEnabled();

    public WorkBuddyObservation ReadToday(CancellationToken ct)
    {
        var silent = isSilentMode();
        _lastReadSilent = silent;
        return silent ? silentClient.ReadToday(ct) : desktopClient.ReadToday(ct);
    }

    public WorkBuddyClaimResult ClaimOnce(string? expectedAccountTag, CancellationToken ct)
    {
        if (_lastReadSilent is not { } wasSilent || isSilentMode() != wasSilent)
            return new(WorkBuddyClaimOutcome.AbortedBeforeInvoke, Invoked: false, "签到模式已切换，已中止本次提交");
        return wasSilent
            ? silentClient.ClaimOnce(expectedAccountTag, ct)
            : desktopClient.ClaimOnce(expectedAccountTag, ct);
    }
}
