using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Qisland.Core;

public enum WorkBuddyCheckinPhase
{
    None,
    PendingVerify,
    ConfirmedSuccess,
    ConfirmedAlready,
    PausedLogin,
    PausedEnded,
    UnsupportedVersion,
    PendingRuleVerification,
    PausedDisabled,
    CorruptReadOnly,
}

public enum WorkBuddyProbeStatus
{
    UnverifiedClient,
    LoginRequired,
    ActivityEnded,
    Claimable,
    AlreadyClaimed,
    Ambiguous,
    TransientError,
}

public enum WorkBuddyClaimOutcome
{
    SuccessConfirmed,
    AlreadyClaimed,
    UncertainAfterInvoke,
    AbortedBeforeInvoke,
    UserDisabledBeforeInvoke,
    AccountChangedBeforeInvoke,
    NotSupportedOrBlocked,
    LoginRequired,
    TransientError,
}

public sealed record WorkBuddyObservation(
    WorkBuddyProbeStatus Status,
    string? ActivityDate = null,
    int? RewardPoints = null,
    string? AccountTag = null,
    string? Detail = null,
    bool IsRemote = false,
    string? RemoteStatusCode = null);

public sealed record WorkBuddyClaimResult(
    WorkBuddyClaimOutcome Outcome,
    bool Invoked,
    string? Detail = null);

public sealed record WorkBuddyEnvironment(
    DateTime UtcNow,
    bool Enabled,
    bool IsDemoOrSnapshot,
    bool SessionUnlocked,
    bool NetReady,
    bool IdleReady,
    bool FocusActive,
    bool Fullscreen,
    bool Manual = false,
    bool Silent = false);

public sealed record WorkBuddyRunOutcome(
    bool Executed,
    bool Submitted,
    WorkBuddyCheckinPhase Phase,
    string Summary,
    int ReadCalls,
    int ClaimCalls,
    int ReverifyCalls);

public interface IWorkBuddyClient
{
    bool IsEnabled();
    WorkBuddyObservation ReadToday(CancellationToken ct);
    WorkBuddyClaimResult ClaimOnce(string? expectedAccountTag, CancellationToken ct);
}

public sealed record WorkBuddyCheckinConfig(string TimeText = "09:00")
{
    public static readonly TimeSpan DefaultTime = new(9, 0, 0);

    public TimeSpan ScheduledTime => TryParseTime(TimeText, out var t) ? t : DefaultTime;

    public static bool TryParseTime(string? text, out TimeSpan time)
    {
        time = DefaultTime;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().Replace('：', ':');
        if (!TimeSpan.TryParseExact(s, ["h\\:mm", "hh\\:mm"], CultureInfo.InvariantCulture, out var parsed))
            return false;
        if (parsed < TimeSpan.Zero || parsed >= TimeSpan.FromDays(1)) return false;
        time = parsed;
        return true;
    }

    public static WorkBuddyCheckinConfig Parse(string? text) =>
        TryParseTime(text, out var t) ? new($"{t.Hours:00}:{t.Minutes:00}") : new("09:00");

    public string Serialize()
    {
        var t = ScheduledTime;
        return $"{t.Hours:00}:{t.Minutes:00}";
    }
}

public sealed class WorkBuddyCheckinState
{
    public int SchemaVersion { get; set; } = 1;
    public string ScheduledTime { get; set; } = "09:00";
    public string ActivityDate { get; set; } = "";
    public WorkBuddyCheckinPhase Phase { get; set; } = WorkBuddyCheckinPhase.None;
    public int PreSubmitFailures { get; set; }
    public DateTime? NextRetryAtUtc { get; set; }
    public DateTime? LastAttemptAtUtc { get; set; }
    public DateTime? LastConfirmedAtUtc { get; set; }
    public DateTime? LastClaimSubmittedAtUtc { get; set; }
    public string? LastClaimActivityDate { get; set; }
    public int? LastRewardPoints { get; set; }
    public string ReasonCode { get; set; } = "";
    public string Detail { get; set; } = "";
    public string LastSource { get; set; } = "";
    public DateTime? LastRemoteQueryAtUtc { get; set; }
    public string LastRemoteStatus { get; set; } = "";
    public int? LastRemoteRewardPoints { get; set; }
    public string? LastClaimChannel { get; set; }
    public bool AuthExpiredNotified { get; set; }

    [JsonIgnore]
    public string? CorruptError { get; set; }

    [JsonIgnore]
    public string? PendingAccountTag { get; set; }

    public WorkBuddyCheckinState Clone() => (WorkBuddyCheckinState)MemberwiseClone();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static WorkBuddyCheckinState Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new WorkBuddyCheckinState();
        try
        {
            var doc = JsonSerializer.Deserialize<WorkBuddyCheckinState>(json, JsonOpts);
            if (doc == null)
                return Corrupt("状态文件为空或反序列化失败");
            doc.ActivityDate ??= "";
            doc.ScheduledTime = WorkBuddyCheckinConfig.Parse(doc.ScheduledTime).Serialize();
            doc.ReasonCode ??= "";
            doc.Detail ??= "";
            doc.LastSource ??= "";
            doc.LastRemoteStatus ??= "";
            return doc;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
        {
            return Corrupt(ex.Message);
        }
    }

    public string Serialize() => JsonSerializer.Serialize(this, JsonOpts);

    private static WorkBuddyCheckinState Corrupt(string error) => new()
    {
        Phase = WorkBuddyCheckinPhase.CorruptReadOnly,
        ReasonCode = "corrupt_state",
        Detail = "状态文件损坏，已切换为只读核对模式",
        CorruptError = error,
    };
}

/// <summary>
/// WorkBuddy 每日签到的纯调度与状态机逻辑：不直接触碰 UIA、文件或 Win32，便于在 SelfTest 中用固定时钟和替身完整验证。
/// </summary>
public static class WorkBuddyCheckinEngine
{
    public static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);
    public static readonly TimeSpan[] PreSubmitBackoff =
    [
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(30),
        TimeSpan.FromMinutes(120),
    ];
    public static readonly TimeSpan PendingVerifyRequeryInterval = TimeSpan.FromMinutes(5);

    public static string ActivityDay(DateTime utcNow, TimeSpan? offset = null)
    {
        var utc = AsUtc(utcNow);
        return (utc + (offset ?? BeijingOffset)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static TimeSpan BeijingTimeOfDay(DateTime utcNow, TimeSpan? offset = null)
    {
        var utc = AsUtc(utcNow);
        return (utc + (offset ?? BeijingOffset)).TimeOfDay;
    }

    private static DateTime AsUtc(DateTime dt) =>
        dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : DateTime.SpecifyKind(dt, DateTimeKind.Utc);

    public static bool IsTerminalForDay(WorkBuddyCheckinPhase phase) => phase is
        WorkBuddyCheckinPhase.ConfirmedSuccess or
        WorkBuddyCheckinPhase.ConfirmedAlready or
        WorkBuddyCheckinPhase.PausedEnded or
        WorkBuddyCheckinPhase.UnsupportedVersion or
        WorkBuddyCheckinPhase.PendingRuleVerification;

    public static void RollDay(WorkBuddyCheckinState state, string today, string scheduledTime, bool preservePausedLogin = false)
    {
        state.ScheduledTime = scheduledTime;
        if (state.Phase == WorkBuddyCheckinPhase.CorruptReadOnly) return;
        if (string.Equals(state.ActivityDate, today, StringComparison.Ordinal)) return;

        state.ActivityDate = today;
        state.PreSubmitFailures = 0;
        state.NextRetryAtUtc = null;
        state.LastRewardPoints = null;
        state.LastRemoteQueryAtUtc = null;
        state.LastRemoteStatus = "";
        state.LastRemoteRewardPoints = null;
        if (preservePausedLogin && state.Phase == WorkBuddyCheckinPhase.PausedLogin)
            return;

        state.LastSource = "";
        if (state.Phase != WorkBuddyCheckinPhase.PendingRuleVerification)
        {
            state.Phase = WorkBuddyCheckinPhase.None;
            state.ReasonCode = "";
            state.Detail = "";
            state.AuthExpiredNotified = false;
        }
    }

    public static bool ShouldRun(WorkBuddyCheckinState state, WorkBuddyCheckinConfig config, WorkBuddyEnvironment env, out string waitReason)
    {
        waitReason = "";
        if (!env.Enabled) { waitReason = "未启用"; return false; }
        if (env.IsDemoOrSnapshot) { waitReason = "演示或截图模式禁止运行"; return false; }

        var today = ActivityDay(env.UtcNow);
        if (state.Phase == WorkBuddyCheckinPhase.CorruptReadOnly)
        {
            if (env.Manual) return true;
            waitReason = "状态文件损坏，等待手动只读核对";
            return false;
        }

        var rolled = state.Clone();
        RollDay(rolled, today, config.Serialize(), env.Silent);

        if (!string.IsNullOrEmpty(rolled.LastClaimActivityDate) && string.CompareOrdinal(today, rolled.LastClaimActivityDate) < 0)
        {
            waitReason = "系统时钟回拨到早于上次提交的日期，暂停自动提交";
            return env.Manual;
        }

        if (rolled.Phase is WorkBuddyCheckinPhase.ConfirmedSuccess or WorkBuddyCheckinPhase.ConfirmedAlready)
        {
            waitReason = "今日已确认";
            return false;
        }

        var envReady = env.Silent
            ? env.NetReady
            : env.SessionUnlocked && env.NetReady && env.IdleReady && !env.FocusActive && !env.Fullscreen;
        var envWaitText = env.Silent ? "等待网络连接" : "等待空闲、解锁、联网且非全屏/专注";

        if (rolled.Phase == WorkBuddyCheckinPhase.PendingVerify)
        {
            if (env.Manual) return true;
            if (rolled.ReasonCode is "account_unverified" or "login_required_pending_verify")
            {
                waitReason = rolled.Detail;
                return false;
            }
            if (!envReady) { waitReason = envWaitText; return false; }
            if (rolled.NextRetryAtUtc is { } next && env.UtcNow < next) { waitReason = "等待复查间隔"; return false; }
            return true;
        }

        if (!env.Manual)
        {
            if (rolled.Phase == WorkBuddyCheckinPhase.PausedLogin)
            {
                waitReason = env.Silent ? "腾讯账号未连接或授权已失效，请重新连接" : "未登录，等待客户端登录后手动恢复";
                return false;
            }
            if (IsTerminalForDay(rolled.Phase)) { waitReason = rolled.Detail; return false; }
            if (rolled.PreSubmitFailures >= PreSubmitBackoff.Length) { waitReason = "今日前置重试次数已用尽"; return false; }
            if (BeijingTimeOfDay(env.UtcNow) < config.ScheduledTime) { waitReason = "未到计划时间"; return false; }
            if (rolled.NextRetryAtUtc is { } next && env.UtcNow < next) { waitReason = "等待退避"; return false; }
            if (!envReady)
            {
                waitReason = envWaitText;
                return false;
            }
        }
        return true;
    }

    public static WorkBuddyRunOutcome ExecuteOnce(
        WorkBuddyCheckinConfig config,
        WorkBuddyEnvironment env,
        Func<WorkBuddyCheckinState> loadState,
        Func<WorkBuddyCheckinState, bool> saveState,
        Func<Func<WorkBuddyRunOutcome>, WorkBuddyRunOutcome> withLock,
        IWorkBuddyClient client,
        CancellationToken ct = default)
    {
        if (!env.Enabled)
            return new(false, false, WorkBuddyCheckinPhase.PausedDisabled, "未开启每日自动签到", 0, 0, 0);
        if (env.IsDemoOrSnapshot)
            return new(false, false, WorkBuddyCheckinPhase.None, "演示/截图模式禁止真实签到", 0, 0, 0);

        var initial = loadState();
        if (!ShouldRun(initial, config, env, out var preWait))
            return new(false, false, initial.Phase, preWait, 0, 0, 0);

        return withLock(() =>
        {
            var reads = 0;
            var claims = 0;
            var reverifies = 0;

            var state = loadState();
            var today = ActivityDay(env.UtcNow);

            if (state.Phase == WorkBuddyCheckinPhase.CorruptReadOnly)
            {
                var ro = client.ReadToday(ct);
                reads++;
                return new(true, false, WorkBuddyCheckinPhase.CorruptReadOnly,
                    $"状态文件损坏（{state.CorruptError ?? "格式错误"}），只读核对：{DescribeProbe(ro)}",
                    reads, claims, reverifies);
            }

            RollDay(state, today, config.Serialize(), env.Silent);

            if (!client.IsEnabled())
                return new(false, false, WorkBuddyCheckinPhase.PausedDisabled, "开关已关闭", reads, claims, reverifies);

            if (!string.IsNullOrEmpty(state.LastClaimActivityDate) && string.CompareOrdinal(today, state.LastClaimActivityDate) < 0)
            {
                state.ReasonCode = "clock_rollback";
                state.Detail = $"检测到系统日期({today})早于最近提交日期({state.LastClaimActivityDate})，已暂停自动提交";
                saveState(state);
                return new(false, false, state.Phase, state.Detail, reads, claims, reverifies);
            }

            if (state.Phase is WorkBuddyCheckinPhase.ConfirmedSuccess or WorkBuddyCheckinPhase.ConfirmedAlready)
                return new(false, false, state.Phase, state.Detail, reads, claims, reverifies);

            if (!env.Manual && BeijingTimeOfDay(env.UtcNow) < config.ScheduledTime && state.Phase != WorkBuddyCheckinPhase.PendingVerify)
                return new(false, false, state.Phase, "未到计划时间", reads, claims, reverifies);

            if (state.Phase == WorkBuddyCheckinPhase.PendingVerify)
            {
                var recheck = client.ReadToday(ct);
                reverifies++;
                RecordObservationOrigin(state, recheck, env.UtcNow, env.Silent);
                ApplyPostSubmitObservation(state, recheck, today, env.UtcNow);
                saveState(state);
                return new(true, false, state.Phase, state.Detail, reads, claims, reverifies);
            }

            var obs = client.ReadToday(ct);
            reads++;
            RecordObservationOrigin(state, obs, env.UtcNow, env.Silent);

            if (obs.Status == WorkBuddyProbeStatus.AlreadyClaimed)
            {
                if (!MatchesActivityDay(obs.ActivityDate, today))
                {
                    state.ReasonCode = "cross_day_receipt";
                    state.Detail = $"页面显示的是 {obs.ActivityDate} 的领取记录，未归入今日 {today}";
                    SchedulePreSubmitRetry(state, env.UtcNow, "cross_day_receipt", state.Detail);
                    saveState(state);
                    return new(true, false, state.Phase, state.Detail, reads, claims, reverifies);
                }
                state.Phase = WorkBuddyCheckinPhase.ConfirmedAlready;
                state.LastConfirmedAtUtc = env.UtcNow;
                state.LastRewardPoints = obs.RewardPoints;
                state.ReasonCode = "already_claimed";
                state.Detail = FormatClaimed(obs.IsRemote ? "远端已核对：今日已领取" : "今日已领取", obs.RewardPoints);
                state.NextRetryAtUtc = null;
                saveState(state);
                return new(true, false, state.Phase, state.Detail, reads, claims, reverifies);
            }

            if (obs.Status == WorkBuddyProbeStatus.LoginRequired)
            {
                state.Phase = WorkBuddyCheckinPhase.PausedLogin;
                state.ReasonCode = "login_required";
                state.Detail = obs.Detail ?? (env.Silent ? "腾讯账号未连接或授权已失效，请重新连接" : "WorkBuddy 未登录，请先登录后点「立即检查」恢复");
                state.NextRetryAtUtc = null;
                saveState(state);
                return new(true, false, state.Phase, state.Detail, reads, claims, reverifies);
            }

            if (obs.Status == WorkBuddyProbeStatus.ActivityEnded)
            {
                state.Phase = WorkBuddyCheckinPhase.PausedEnded;
                state.ReasonCode = "activity_ended";
                state.Detail = obs.Detail ?? "活动已结束，本期已停止自动领取";
                state.NextRetryAtUtc = null;
                saveState(state);
                return new(true, false, state.Phase, state.Detail, reads, claims, reverifies);
            }

            if (obs.Status == WorkBuddyProbeStatus.UnverifiedClient)
            {
                state.Phase = WorkBuddyCheckinPhase.PendingRuleVerification;
                state.ReasonCode = "unverified_client";
                state.Detail = obs.Detail ?? "自动签到待验证：尚未完成当期活动规则与控件取证，暂仅支持打开 WorkBuddy";
                state.NextRetryAtUtc = null;
                saveState(state);
                return new(true, false, state.Phase, state.Detail, reads, claims, reverifies);
            }

            if (obs.Status == WorkBuddyProbeStatus.Ambiguous)
            {
                state.Phase = WorkBuddyCheckinPhase.UnsupportedVersion;
                state.ReasonCode = "unsupported_version";
                state.Detail = obs.Detail ?? "当前版本暂不支持：未能唯一识别活动入口与领取按钮";
                state.NextRetryAtUtc = null;
                saveState(state);
                return new(true, false, state.Phase, state.Detail, reads, claims, reverifies);
            }

            if (obs.Status == WorkBuddyProbeStatus.TransientError)
            {
                SchedulePreSubmitRetry(state, env.UtcNow, "probe_failed", obs.Detail ?? "暂时无法读取活动页");
                saveState(state);
                return new(true, false, state.Phase, state.Detail, reads, claims, reverifies);
            }

            if (!client.IsEnabled())
                return new(true, false, WorkBuddyCheckinPhase.PausedDisabled, "提交前开关已关闭，已停止", reads, claims, reverifies);

            // Only explicit current-day eligibility can trigger a submission.
            // Unknown future statuses and stale replies are not consent to act.
            if (obs.Status != WorkBuddyProbeStatus.Claimable || !MatchesActivityDay(obs.ActivityDate, today))
            {
                SchedulePreSubmitRetry(state, env.UtcNow, "invalid_eligibility", "无法确认当天可领取，未提交");
                saveState(state);
                return new(true, false, state.Phase, state.Detail, reads, claims, reverifies);
            }

            // 先写盘“本日待核实”，写失败绝不触发提交动作
            var pending = state.Clone();
            pending.Phase = WorkBuddyCheckinPhase.PendingVerify;
            pending.LastAttemptAtUtc = env.UtcNow;
            pending.LastClaimSubmittedAtUtc = env.UtcNow;
            pending.LastClaimActivityDate = today;
            pending.LastClaimChannel = env.Silent ? "silent" : "desktop";
            pending.NextRetryAtUtc = env.UtcNow + PendingVerifyRequeryInterval;
            pending.ReasonCode = "pending_verify";
            pending.Detail = "已尝试，结果待核实";
            pending.PendingAccountTag = obs.AccountTag;

            if (!saveState(pending))
            {
                return new(true, false, state.Phase, "无法写入提交前待核实记录，已取消点击", reads, claims, reverifies);
            }

            if (!client.IsEnabled())
            {
                state.Phase = WorkBuddyCheckinPhase.PausedDisabled;
                state.ReasonCode = "disabled_before_invoke";
                state.Detail = "开关已关闭，未执行提交";
                state.NextRetryAtUtc = null;
                saveState(state);
                return new(true, false, state.Phase, state.Detail, reads, claims, reverifies);
            }

            var claim = client.ClaimOnce(obs.AccountTag, ct);
            if (claim.Invoked) claims++;

            if (!claim.Invoked)
            {
                // 明确尚未触发点击（关开关、切窗、切账号、授权失效、当前版本阻止自动点击）
                if (claim.Outcome == WorkBuddyClaimOutcome.UserDisabledBeforeInvoke)
                {
                    state.Phase = WorkBuddyCheckinPhase.PausedDisabled;
                    state.ReasonCode = "disabled_before_invoke";
                    state.Detail = claim.Detail ?? "运行中开关已关闭，未提交";
                    state.NextRetryAtUtc = null;
                }
                else if (claim.Outcome == WorkBuddyClaimOutcome.LoginRequired)
                {
                    state.Phase = WorkBuddyCheckinPhase.PausedLogin;
                    state.ReasonCode = "login_required";
                    state.Detail = claim.Detail ?? "腾讯账号授权已失效，请重新连接";
                    state.NextRetryAtUtc = null;
                }
                else if (claim.Outcome == WorkBuddyClaimOutcome.NotSupportedOrBlocked)
                {
                    state.Phase = WorkBuddyCheckinPhase.PendingRuleVerification;
                    state.ReasonCode = "auto_claim_blocked";
                    state.Detail = claim.Detail ?? "自动签到待验证，未执行自动提交";
                    state.NextRetryAtUtc = null;
                }
                else
                {
                    SchedulePreSubmitRetry(state, env.UtcNow, "aborted_before_invoke", claim.Detail ?? "提交前已中断，未点击");
                }
                saveState(state);
                return new(true, false, state.Phase, state.Detail, reads, claims, reverifies);
            }

            var verify = client.ReadToday(ct);
            reverifies++;
            RecordObservationOrigin(pending, verify, env.UtcNow, env.Silent);
            ApplyPostSubmitObservation(pending, verify, today, env.UtcNow);
            saveState(pending);
            return new(true, true, pending.Phase, pending.Detail, reads, claims, reverifies);
        });
    }

    public static void ApplyRemoteBindProbe(WorkBuddyCheckinState state, WorkBuddyObservation obs, string today, DateTime utcNow)
    {
        RollDay(state, today, state.ScheduledTime, preservePausedLogin: true);
        RecordObservationOrigin(state, obs, utcNow, silent: true);

        if (state.Phase == WorkBuddyCheckinPhase.PendingVerify)
        {
            ApplyPostSubmitObservation(state, obs, today, utcNow);
            return;
        }

        if (state.Phase is WorkBuddyCheckinPhase.ConfirmedSuccess or WorkBuddyCheckinPhase.ConfirmedAlready)
            return;

        state.LastAttemptAtUtc = utcNow;
        if (obs.Status == WorkBuddyProbeStatus.AlreadyClaimed && MatchesActivityDay(obs.ActivityDate, today))
        {
            state.Phase = WorkBuddyCheckinPhase.ConfirmedAlready;
            state.LastConfirmedAtUtc = utcNow;
            state.LastRewardPoints = obs.RewardPoints;
            state.ReasonCode = "already_claimed";
            state.Detail = FormatClaimed("远端已核对：今日已领取", obs.RewardPoints);
            state.NextRetryAtUtc = null;
            return;
        }

        if (obs.Status == WorkBuddyProbeStatus.LoginRequired)
        {
            state.Phase = WorkBuddyCheckinPhase.PausedLogin;
            state.ReasonCode = "login_required";
            state.Detail = obs.Detail ?? "腾讯账号未连接或授权已失效，请重新连接";
            state.NextRetryAtUtc = null;
            return;
        }

        if (obs.Status == WorkBuddyProbeStatus.ActivityEnded)
        {
            state.Phase = WorkBuddyCheckinPhase.PausedEnded;
            state.ReasonCode = "activity_ended";
            state.Detail = obs.Detail ?? "服务端返回签到活动未开启";
            state.NextRetryAtUtc = null;
            return;
        }

        if (obs.Status == WorkBuddyProbeStatus.Ambiguous)
        {
            state.Phase = WorkBuddyCheckinPhase.UnsupportedVersion;
            state.ReasonCode = "unsupported_version";
            state.Detail = obs.Detail ?? "服务端状态字段缺失，已视为未知状态（零提交）";
            state.NextRetryAtUtc = null;
            return;
        }

        if (obs.Status is WorkBuddyProbeStatus.Claimable or WorkBuddyProbeStatus.UnverifiedClient)
        {
            state.Phase = WorkBuddyCheckinPhase.None;
            state.ReasonCode = "bind_verified_claimable";
            state.Detail = obs.Status == WorkBuddyProbeStatus.UnverifiedClient
                ? "远端查询：今日待领取（未开启自动领取积分）"
                : "远端查询：今日待领取（已绑定，零提交）";
            state.NextRetryAtUtc = null;
            return;
        }

        state.ReasonCode = "probe_failed";
        state.Detail = obs.Detail ?? "绑定后远端状态查询失败";
    }

    private static void RecordObservationOrigin(WorkBuddyCheckinState state, WorkBuddyObservation obs, DateTime utcNow, bool silent)
    {
        if (obs.IsRemote)
        {
            state.LastSource = "remote_api";
            if (obs.Status != WorkBuddyProbeStatus.TransientError)
            {
                state.LastRemoteQueryAtUtc = utcNow;
                state.LastRemoteStatus = obs.RemoteStatusCode ?? obs.Status.ToString();
                state.LastRemoteRewardPoints = obs.RewardPoints;
            }
            return;
        }
        state.LastSource = silent ? "silent_local" : "desktop";
    }

    private static void ApplyPostSubmitObservation(WorkBuddyCheckinState state, WorkBuddyObservation obs, string today, DateTime utcNow)
    {
        state.LastAttemptAtUtc = utcNow;
        if (obs.Status == WorkBuddyProbeStatus.AlreadyClaimed && MatchesActivityDay(obs.ActivityDate, today))
        {
            if (string.IsNullOrWhiteSpace(state.PendingAccountTag) || string.IsNullOrWhiteSpace(obs.AccountTag))
            {
                state.Phase = WorkBuddyCheckinPhase.PendingVerify;
                state.NextRetryAtUtc = null;
                state.ReasonCode = "account_unverified";
                state.Detail = obs.IsRemote
                    ? FormatClaimed("远端已核对：今日已领取", obs.RewardPoints) + "（已保留原待核实记录，零提交）"
                    : "当前页面显示今日已领取，回执未提供可核对的账号标识";
                return;
            }
            if (!string.Equals(state.PendingAccountTag, obs.AccountTag, StringComparison.Ordinal))
            {
                state.Phase = WorkBuddyCheckinPhase.PendingVerify;
                state.NextRetryAtUtc = utcNow + PendingVerifyRequeryInterval;
                state.ReasonCode = "account_mismatch";
                state.Detail = "读到其他账号的今日已领记录，保留待核实";
                return;
            }
            state.Phase = WorkBuddyCheckinPhase.ConfirmedSuccess;
            state.LastConfirmedAtUtc = utcNow;
            state.LastRewardPoints = obs.RewardPoints;
            state.NextRetryAtUtc = null;
            state.ReasonCode = "claimed_success";
            state.Detail = FormatClaimed(obs.IsRemote ? "远端已核对：今日签到成功" : "今日签到成功", obs.RewardPoints);
            return;
        }

        if (obs.Status == WorkBuddyProbeStatus.LoginRequired)
        {
            state.Phase = WorkBuddyCheckinPhase.PendingVerify;
            state.NextRetryAtUtc = null;
            state.ReasonCode = "login_required_pending_verify";
            state.Detail = obs.Detail ?? "授权已失效，已保留今日待核实记录，请重新连接后核对结果";
            return;
        }

        state.Phase = WorkBuddyCheckinPhase.PendingVerify;
        state.NextRetryAtUtc = utcNow + PendingVerifyRequeryInterval;
        state.ReasonCode = obs.Status == WorkBuddyProbeStatus.AlreadyClaimed ? "cross_day_receipt" : "pending_verify";
        state.Detail = obs.Status == WorkBuddyProbeStatus.AlreadyClaimed
            ? $"读到非今日({obs.ActivityDate})回执，保留待核实，请打开 WorkBuddy 确认"
            : obs.Detail ?? "已尝试，结果待核实";
    }

    private static void SchedulePreSubmitRetry(WorkBuddyCheckinState state, DateTime utcNow, string code, string detail)
    {
        state.LastAttemptAtUtc = utcNow;
        state.PreSubmitFailures++;
        state.ReasonCode = code;
        if (state.PreSubmitFailures <= PreSubmitBackoff.Length)
        {
            var delay = PreSubmitBackoff[state.PreSubmitFailures - 1];
            state.NextRetryAtUtc = utcNow + delay;
            state.Detail = $"{detail}（{(int)delay.TotalMinutes} 分钟后重试）";
        }
        else
        {
            state.NextRetryAtUtc = null;
            state.Detail = $"{detail}（今日自动重试已停）";
        }
    }

    private static bool MatchesActivityDay(string? observedDate, string today) =>
        string.IsNullOrWhiteSpace(observedDate) || string.Equals(observedDate.Trim(), today, StringComparison.Ordinal);

    private static string FormatClaimed(string prefix, int? points) =>
        points is > 0 ? $"{prefix}（+{points} 积分）" : prefix;

    private static string DescribeProbe(WorkBuddyObservation obs) => obs.Status switch
    {
        WorkBuddyProbeStatus.AlreadyClaimed => FormatClaimed("今日已领取", obs.RewardPoints),
        WorkBuddyProbeStatus.Claimable => "检测到待领取入口",
        WorkBuddyProbeStatus.LoginRequired => "未登录",
        WorkBuddyProbeStatus.ActivityEnded => "活动已结束",
        WorkBuddyProbeStatus.UnverifiedClient => "自动签到待验证",
        WorkBuddyProbeStatus.Ambiguous => "控件无法唯一识别",
        _ => obs.Detail ?? "暂时无法读取",
    };

    /// <summary>从 Windows 注册表命令行（例如 <c>"D:\...\WorkBuddy.exe" "%1"</c>）提取真实 exe 路径。</summary>
    public static string? ExtractExeFromCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var s = command.Trim();
        string candidate;
        if (s.StartsWith('"'))
        {
            var end = s.IndexOf('"', 1);
            if (end <= 1) return null;
            candidate = s[1..end];
        }
        else
        {
            var idx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;
            candidate = s[..(idx + 4)];
        }
        candidate = Environment.ExpandEnvironmentVariables(candidate.Trim());
        return candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? candidate : null;
    }

    public static string FormatConfirmationTime(DateTime? utc)
    {
        if (utc is not { } dt) return "无本机确认记录";
        var bj = AsUtc(dt) + BeijingOffset;
        return $"本机上次确认 {bj:yyyy-MM-dd HH:mm}";
    }
}

/// <summary>
/// 针对桌面活动页文本候选的纯判定辅助：严区分“连续已领 N 天 / 昨天已领”与“今日已领取”，且要求可点击领取按钮唯一。
/// </summary>
public static class WorkBuddyUiSignals
{
    private static readonly Regex TodayDoneRegex = new(@"(今日已[领領]取|今日已[领領]|今日已签到|今天已[领領]|今日签到成功)", RegexOptions.CultureInvariant);
    private static readonly Regex ClaimButtonRegex = new(@"^(立即[领領]取|马上[领領]取|今日[领領]取|签到[领領]积分)$", RegexOptions.CultureInvariant);
    private static readonly Regex LoginRegex = new(@"^(登录|立即登录|扫码登录|微信登录|手机号登录)$", RegexOptions.CultureInvariant);
    private static readonly Regex EndedRegex = new(@"(活动已结束|活动已下线|本期活动已结束|敬请期待)", RegexOptions.CultureInvariant);
    private static readonly Regex PointsRegex = new(@"(?:今日已[领領]取?|签到成功|[+＋])\s*(\d{1,5})\s*积分", RegexOptions.CultureInvariant);

    public static WorkBuddyObservation Classify(IEnumerable<string> containerTexts, IEnumerable<string> actionButtonLabels, string? activityDate = null)
    {
        var texts = containerTexts.Select(t => (t ?? "").Trim()).Where(t => t.Length > 0).ToList();
        var buttons = actionButtonLabels.Select(b => (b ?? "").Trim()).Where(b => b.Length > 0).ToList();

        if (texts.Any(EndedRegex.IsMatch))
            return new(WorkBuddyProbeStatus.ActivityEnded, activityDate);

        if (texts.Any(LoginRegex.IsMatch) || buttons.Any(LoginRegex.IsMatch))
            return new(WorkBuddyProbeStatus.LoginRequired, activityDate);

        int? points = null;
        foreach (var t in texts)
        {
            var m = PointsRegex.Match(t);
            if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p))
            {
                points = p;
                break;
            }
        }

        if (texts.Any(TodayDoneRegex.IsMatch))
            return new(WorkBuddyProbeStatus.AlreadyClaimed, activityDate, points);

        var claimButtons = buttons.Where(b => ClaimButtonRegex.IsMatch(b)).ToList();
        if (claimButtons.Count == 1)
            return new(WorkBuddyProbeStatus.Claimable, activityDate, points);
        if (claimButtons.Count > 1)
            return new(WorkBuddyProbeStatus.Ambiguous, activityDate, Detail: "检测到多个同名领取按钮，已拒绝自动点击");

        return new(WorkBuddyProbeStatus.Ambiguous, activityDate, Detail: "未在活动容器内找到明确的今日状态或唯一领取按钮");
    }
}

public sealed record WorkBuddyOcrLine(string Text, int X = 0, int Y = 0, int Width = 0, int Height = 0);

public sealed record WorkBuddyOcrWindowCapture(IReadOnlyList<WorkBuddyOcrLine> Lines, int Width, int Height);

public sealed record WorkBuddyOcrDiagnostics(int TotalLines, int AnchorCount, int PanelLineCount, string Stage);

/// <summary>
/// 复用 dinosaurlab/workbuddy-checkin (v1.0.2, MIT) 的桌面 OCR 行归一化与文案特征：
/// 将识别严格收紧到「Buddy 加油站」面板内的当日状态区域；排除聊天引用、无日期「领取成功」与「已领 N 天」，且不回显原始文本行。
/// </summary>
public static class WorkBuddyOcrSignals
{
    public const string OpenPanelHint = "请打开「Buddy 加油站」后重新检查";

    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.CultureInvariant);
    private static readonly Regex ChatProseRegex = new(@"[？?。！!“”""'：:]|为什么|怎么|报错", RegexOptions.CultureInvariant);
    private static readonly Regex AnchorRejectRegex = new(@"[“”""'。！!：:]|为什么|怎么|报错", RegexOptions.CultureInvariant);
    private static readonly Regex PanelHeaderRegex = new(@"^[^\p{L}\p{N}]{0,2}(?:Buddy)?加油站(?:[×xX？?|·•>()（）]|活动规则|签到规则|每日签到|积分兑换){0,12}$", RegexOptions.CultureInvariant);
    private static readonly Regex PanelCueRegex = new(@"(?:已[领領]\d+天|连续(?:签到|已[领領]|\d+天)|第\d+天|[+＋]?\d{1,5}积分?|明日再来|明天再来|活动规则|签到规则|积分明细|奖励明细|每日签到|今日礼包|通用积分|今日已[领領]取?|今天已[领領]取?|今日已签到|今天已签到|立即[领領]取|马上[领領]取|去[领領]取|待[领領]取|[领領]取[\d,]+积分)", RegexOptions.CultureInvariant);
    private static readonly Regex EndedRegex = new(@"(?:活动已结束|活动已下线|本期活动已结束|敬请期待)", RegexOptions.CultureInvariant);
    private static readonly Regex LoginRegex = new(@"^(?:登录|立即登录|微信登录|扫码登录|手机号登录|手机验证码登录|其他登录方式|邮箱登录)$", RegexOptions.CultureInvariant);
    private static readonly Regex TodayDoneRegex = new(@"(?:^|[^\p{L}])(?:(?:第\d+天)?(?:今日已[领領]取?|今天已[领領]取?|今日已签到|今天已签到|今日签到成功))", RegexOptions.CultureInvariant);
    private static readonly Regex DatedReceiptRegex = new(@"^(?:(\d{4})[-/.年])?(\d{1,2})[-/.月](\d{1,2})日?(?:[领領]取成功|签到成功|已[领領]取?)$", RegexOptions.CultureInvariant);
    private static readonly Regex ClaimRegex = new(@"(?:立即[领領]取|马上[领領]取|去[领領]取|待[领領]取|[领領]取[\d,]+积分)", RegexOptions.CultureInvariant);
    private static readonly Regex PointsRegex = new(@"(?:今日已[领領]取?|今天已[领領]取?|[+＋])(\d{1,5})积分?", RegexOptions.CultureInvariant);

    public static string NormalizeLine(string? line) =>
        string.IsNullOrWhiteSpace(line) ? "" : WhitespaceRegex.Replace(line, "");

    public static WorkBuddyObservation Classify(IEnumerable<string> ocrLines, string? activityDate = null, bool readOnly = true) =>
        Classify(ocrLines.Select(t => new WorkBuddyOcrLine(t)), activityDate, readOnly);

    public static WorkBuddyObservation Classify(
        IEnumerable<WorkBuddyOcrLine> ocrLines,
        string? activityDate = null,
        bool readOnly = true,
        int windowWidth = 0,
        int windowHeight = 0) =>
        ClassifyWithDiagnostics(ocrLines, activityDate, readOnly, windowWidth, windowHeight).Observation;

    public static (WorkBuddyObservation Observation, WorkBuddyOcrDiagnostics Diagnostics) ClassifyWithDiagnostics(
        IEnumerable<WorkBuddyOcrLine> ocrLines,
        string? activityDate = null,
        bool readOnly = true,
        int windowWidth = 0,
        int windowHeight = 0)
    {
        var all = ocrLines
            .Select(l => l with { Text = NormalizeLine(l.Text) })
            .Where(l => l.Text.Length > 0)
            .ToList();
        if (all.Count == 0)
            return (new(WorkBuddyProbeStatus.UnverifiedClient, activityDate, Detail: OpenPanelHint), new(0, 0, 0, "empty"));

        // 先定位独立的「Buddy 加油站」面板标题，并结合空间范围筛出面板内部节点
        var anchors = all
            .Where(l => !AnchorRejectRegex.IsMatch(l.Text) && PanelHeaderRegex.IsMatch(l.Text))
            .OrderByDescending(l => l.Text.Contains("Buddy加油站", StringComparison.Ordinal))
            .ToList();

        if (anchors.Count == 0)
        {
            if (all.Any(l => !ChatProseRegex.IsMatch(l.Text) && LoginRegex.IsMatch(l.Text)))
                return (new(WorkBuddyProbeStatus.LoginRequired, activityDate, Detail: "WorkBuddy 未登录，请先登录后再检查"), new(all.Count, 0, 0, "login_global"));
            return (new(WorkBuddyProbeStatus.UnverifiedClient, activityDate, Detail: OpenPanelHint), new(all.Count, 0, 0, "no_anchor"));
        }

        List<WorkBuddyOcrLine>? panelLines = null;
        foreach (var anchor in anchors)
        {
            var region = ScopeToPanel(all, anchor, windowWidth, windowHeight)
                .Where(l => !ChatProseRegex.IsMatch(l.Text))
                .ToList();
            if (region.Any(l => !PanelHeaderRegex.IsMatch(l.Text) && PanelCueRegex.IsMatch(l.Text)))
            {
                panelLines = region;
                break;
            }
        }

        if (panelLines == null)
            return (new(WorkBuddyProbeStatus.UnverifiedClient, activityDate, Detail: OpenPanelHint), new(all.Count, anchors.Count, 0, "no_panel_cue"));

        if (panelLines.Any(l => EndedRegex.IsMatch(l.Text)))
            return (new(WorkBuddyProbeStatus.ActivityEnded, activityDate, Detail: "活动已结束"), new(all.Count, anchors.Count, panelLines.Count, "ended"));

        if (panelLines.Any(l => LoginRegex.IsMatch(l.Text)))
            return (new(WorkBuddyProbeStatus.LoginRequired, activityDate, Detail: "WorkBuddy 未登录，请先登录后再检查"), new(all.Count, anchors.Count, panelLines.Count, "login_panel"));

        int? points = null;
        foreach (var l in panelLines)
        {
            var m = PointsRegex.Match(l.Text);
            if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p))
            {
                points = p;
                break;
            }
        }

        // 仅认面板当日状态区域的明确今日标记，或明确匹配今日活动日期的回执；无日期「领取成功」与「已领 N 天」一律拒绝
        if (panelLines.Any(l => TodayDoneRegex.IsMatch(l.Text) || MatchesTodayDatedReceipt(l.Text, activityDate)))
            return (new(WorkBuddyProbeStatus.AlreadyClaimed, activityDate, points, Detail: "今日已领取"), new(all.Count, anchors.Count, panelLines.Count, "already_claimed"));

        if (panelLines.Any(l => ClaimRegex.IsMatch(l.Text)))
        {
            var obs = readOnly
                ? new WorkBuddyObservation(WorkBuddyProbeStatus.UnverifiedClient, activityDate, points, Detail: "识别到「Buddy 加油站」待领状态（只读模式不自动领取）")
                : new WorkBuddyObservation(WorkBuddyProbeStatus.Claimable, activityDate, points, Detail: "识别到「Buddy 加油站」待领状态");
            return (obs, new(all.Count, anchors.Count, panelLines.Count, "claimable"));
        }

        return (new(WorkBuddyProbeStatus.UnverifiedClient, activityDate, Detail: OpenPanelHint), new(all.Count, anchors.Count, panelLines.Count, "unmatched_panel"));
    }

    private static List<WorkBuddyOcrLine> ScopeToPanel(List<WorkBuddyOcrLine> all, WorkBuddyOcrLine anchor, int windowWidth, int windowHeight)
    {
        if (anchor.Width <= 0 || anchor.Height <= 0) return all;

        var ah = Math.Max(anchor.Height, 12);
        var aw = Math.Max(anchor.Width, 60);
        var minY = anchor.Y - ah * 2;
        var maxY = anchor.Y + Math.Max(windowHeight > 0 ? (int)(windowHeight * 0.72) : ah * 26, ah * 16);
        var leftPad = Math.Max(windowWidth > 0 ? (int)(windowWidth * 0.40) : ah * 14, aw * 2);
        var rightPad = Math.Max(windowWidth > 0 ? (int)(windowWidth * 0.55) : ah * 22, aw * 4);
        var minX = anchor.X - leftPad;
        var maxX = anchor.X + rightPad;

        return all.Where(l =>
        {
            if (l.Width <= 0 || l.Height <= 0) return true;
            var cx = l.X + l.Width / 2;
            var cy = l.Y + l.Height / 2;
            return cx >= minX && cx <= maxX && cy >= minY && cy <= maxY;
        }).ToList();
    }

    private static bool MatchesTodayDatedReceipt(string text, string? activityDate)
    {
        if (string.IsNullOrWhiteSpace(activityDate)
            || !DateOnly.TryParseExact(activityDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var today))
            return false;

        var m = DatedReceiptRegex.Match(text);
        if (!m.Success) return false;
        if (!int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var month)
            || !int.TryParse(m.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var day))
            return false;
        if (m.Groups[1].Success
            && (!int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var year) || year != today.Year))
            return false;
        return month == today.Month && day == today.Day;
    }
}

/// <summary>
/// 只读 OCR 客户端适配器：接入 <see cref="IWorkBuddyClient.ReadToday"/>，只识别页面状态而不触发任何自动领取。
/// </summary>
public sealed class WorkBuddyReadOnlyOcrClient : IWorkBuddyClient
{
    private readonly Func<bool> _isEnabled;
    private readonly Func<CancellationToken, (IReadOnlyList<WorkBuddyOcrWindowCapture>? Windows, string? Error)> _readWindows;
    private readonly Func<DateTime> _utcNow;
    private readonly Action<WorkBuddyOcrWindowCapture, WorkBuddyOcrDiagnostics, int>? _onDiagnose;

    public WorkBuddyReadOnlyOcrClient(
        Func<bool> isEnabled,
        Func<CancellationToken, (IReadOnlyList<string>? Lines, string? Error)> readLines,
        Func<DateTime>? utcNow = null)
        : this(
            isEnabled,
            ct =>
            {
                var (lines, err) = readLines(ct);
                return (lines?.Select(l => new WorkBuddyOcrLine(l)).ToList(), 0, 0, err);
            },
            utcNow)
    {
    }

    public WorkBuddyReadOnlyOcrClient(
        Func<bool> isEnabled,
        Func<CancellationToken, (IReadOnlyList<WorkBuddyOcrLine>? Lines, int Width, int Height, string? Error)> readLines,
        Func<DateTime>? utcNow = null)
        : this(
            isEnabled,
            ct =>
            {
                var (lines, width, height, err) = readLines(ct);
                return (lines != null ? [new WorkBuddyOcrWindowCapture(lines, width, height)] : null, err);
            },
            utcNow)
    {
    }

    public WorkBuddyReadOnlyOcrClient(
        Func<bool> isEnabled,
        Func<CancellationToken, (IReadOnlyList<WorkBuddyOcrWindowCapture>? Windows, string? Error)> readWindows,
        Func<DateTime>? utcNow = null,
        Action<WorkBuddyOcrWindowCapture, WorkBuddyOcrDiagnostics, int>? onDiagnose = null)
    {
        _isEnabled = isEnabled;
        _readWindows = readWindows;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _onDiagnose = onDiagnose;
    }

    public bool IsEnabled() => _isEnabled();

    public WorkBuddyObservation ReadToday(CancellationToken ct)
    {
        var (windows, error) = _readWindows(ct);
        if (error != null)
            return new(WorkBuddyProbeStatus.UnverifiedClient, Detail: error);
        if (windows == null || windows.Count == 0)
            return new(WorkBuddyProbeStatus.UnverifiedClient, Detail: WorkBuddyOcrSignals.OpenPanelHint);

        var today = WorkBuddyCheckinEngine.ActivityDay(_utcNow());
        WorkBuddyObservation? bestObs = null;
        WorkBuddyOcrWindowCapture? bestWin = null;
        WorkBuddyOcrDiagnostics? bestDiag = null;
        var bestScore = -1;

        foreach (var win in windows)
        {
            var (obs, diag) = WorkBuddyOcrSignals.ClassifyWithDiagnostics(win.Lines, today, readOnly: true, win.Width, win.Height);
            var decisive = obs.Status is WorkBuddyProbeStatus.AlreadyClaimed
                or WorkBuddyProbeStatus.Claimable
                or WorkBuddyProbeStatus.LoginRequired
                or WorkBuddyProbeStatus.ActivityEnded
                || diag.Stage == "claimable";
            if (decisive)
            {
                _onDiagnose?.Invoke(win, diag, windows.Count);
                return obs;
            }

            var score = diag.PanelLineCount * 1000 + diag.AnchorCount * 100 + diag.TotalLines;
            if (score > bestScore)
            {
                bestScore = score;
                bestObs = obs;
                bestWin = win;
                bestDiag = diag;
            }
        }

        if (bestWin != null && bestDiag != null)
            _onDiagnose?.Invoke(bestWin, bestDiag, windows.Count);

        return bestObs ?? new(WorkBuddyProbeStatus.UnverifiedClient, today, Detail: WorkBuddyOcrSignals.OpenPanelHint);
    }

    public WorkBuddyClaimResult ClaimOnce(string? expectedAccountTag, CancellationToken ct) =>
        new(WorkBuddyClaimOutcome.NotSupportedOrBlocked, Invoked: false, Detail: "当前为只读接入，未确认规则与授权前禁止自动领取");
}
