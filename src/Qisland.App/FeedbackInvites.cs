using System.IO;

namespace Qisland.App;

/// <summary>主动邀请前的纯门禁判断（便于单测覆盖锁屏/专注/全屏/交互打断/未配置服务等场景）。</summary>
public static class FeedbackInviteGate
{
    public static bool CanInvite(
        bool serviceConfigured,
        bool stateAllows,
        bool sessionLocked,
        bool focusModeActive,
        bool foregroundFullscreen,
        bool foregroundPresent,
        bool islandHidden,
        bool clickLocked,
        bool snapshotMode,
        bool interacting)
    {
        if (!serviceConfigured) return false;      // 未上线/未配置端点时不主动邀请
        if (!stateAllows) return false;
        if (sessionLocked || focusModeActive || foregroundFullscreen) return false;
        if (!foregroundPresent) return false;
        if (islandHidden || clickLocked || snapshotMode) return false;
        if (interacting) return false;             // 正在展开工具/编辑/拖动/动画/有待确认操作
        return true;
    }
}

/// <summary>
/// 主动评价邀请的状态机。原则：
/// - 至少 3 个不同自然日，且累计有效使用时长达到 MinActiveSeconds，非首日；
/// - 同一版本桶（Major.Minor）默认最多主动邀请 1 次；
/// - 只有用户明确点「稍后再说」才在至少 7 天后允许再问一次（总计最多 2 次）；普通关闭不会重问；
/// - 「不再」→ 永久（跨版本）；提交过评价/手动评分/补发成功 → 不再问；手动入口永远可用。
/// 状态存 DataDir/feedback/invite.json，纯本地，不联网，不含任何身份信息。
/// </summary>
public sealed class FeedbackInvites
{
    internal const int MinActiveDays = 3;
    internal const int SnoozeDays = 7;
    internal const int MaxAsksPerVersion = 2;      // 默认 1 次 + 明确「稍后再说」后最多 1 次补问
    internal const int DefaultAsksPerVersion = 1;
    internal const int MinActiveSeconds = 10 * 60; // 累计有效使用 10 分钟门槛

    internal sealed record State(
        string FirstDay,        // 首次启动日期 yyyy-MM-dd
        int ActiveDays,         // 出现过的不同自然日数
        string LastDay,         // 上一次活跃日
        string? AskedVersion,   // 最近一次主动邀请的版本
        string? AskedDay,       // 最近一次主动邀请日期
        int AsksInVersion,      // 当前版本内已主动邀请次数
        bool NeverAgain,        // 用户选了「不再提醒」
        bool Rated,             // 用户提交过评价 / 手动评价 / 补发成功
        int ActiveSeconds,      // 累计有效使用秒数
        string? SnoozeDay,      // 「稍后再说」所在日期
        int SnoozeCount);       // 当前版本内已使用「稍后再说」次数（最多 1）

    private readonly string _path;
    private State _state;
    private readonly Func<DateTime> _now;
    private readonly string _version;

    public FeedbackInvites(string dataDir, string appVersion, Func<DateTime>? now = null)
    {
        _path = Path.Combine(dataDir, "feedback", "invite.json");
        _now = now ?? (() => DateTime.Today);
        _version = appVersion;
        _state = Load(_path);
        TouchDate(_now());
        Save();
    }

    internal State Snapshot => _state;

    private static DateTime DayOnly(DateTime d) => d.Date;

    private void TouchDate(DateTime when)
    {
        var today = DayOnly(when).ToString("yyyy-MM-dd");
        if (_state.LastDay == today) return;
        // 活跃日按「日历日」计：跨午夜后会记到新的一天；同一天重启不重复计。
        var days = string.IsNullOrEmpty(_state.LastDay) ? 1 : _state.ActiveDays + 1;
        _state = _state with { FirstDay = string.IsNullOrEmpty(_state.FirstDay) ? today : _state.FirstDay, LastDay = today, ActiveDays = days };
        Save();
    }

    /// <summary>累计有效使用时长（仅有效活跃时调用；单次上限 5 分钟防止休眠恢复误计）。</summary>
    public void RecordUsage(DateTime now, TimeSpan elapsed)
    {
        if (elapsed <= TimeSpan.Zero) return;
        var add = (int)Math.Min(Math.Min(elapsed.TotalSeconds, 300.0), int.MaxValue - _state.ActiveSeconds);
        if (add <= 0) return;
        _state = _state with { ActiveSeconds = _state.ActiveSeconds + add };
        TouchDate(now);
        Save();
    }

    private static string VersionBucket(string v)
    {
        var parts = v.Split('.');
        return parts.Length >= 2 ? $"{parts[0]}.{parts[1]}" : v;
    }

    /// <summary>当前是否适合主动邀请。调用方还需通过 FeedbackInviteGate 检查锁屏/全屏/专注/交互等。</summary>
    public bool ShouldInviteNow()
    {
        if (_state.NeverAgain || _state.Rated) return false;
        if (_state.ActiveDays < MinActiveDays) return false;
        if (_state.ActiveSeconds < MinActiveSeconds) return false;
        if (_state.AskedVersion is null || VersionBucket(_state.AskedVersion) != VersionBucket(_version)) return true; // 新版本重新获得资格
        if (_state.AsksInVersion >= MaxAsksPerVersion) return false; // 已问满（默认 1 次 + 最多 1 次稍后补问）
        if (_state.AsksInVersion >= DefaultAsksPerVersion)
        {
            // 普通邀请/普通关闭不重问；只有明确「稍后再说」且满 7 天才允许再问一次。
            if (_state.SnoozeCount != 1 || _state.SnoozeDay is null) return false;
            if ((_now().Date - ParseDay(_state.SnoozeDay)).TotalDays < SnoozeDays) return false;
        }
        return true;
    }

    public void MarkInvited()
    {
        var sameVersion = _state.AskedVersion is not null && VersionBucket(_state.AskedVersion) == VersionBucket(_version);
        _state = sameVersion
            ? _state with
            {
                AskedVersion = _version,
                AskedDay = _now().ToString("yyyy-MM-dd"),
                AsksInVersion = _state.AsksInVersion + 1,
                SnoozeDay = null,
            }
            : _state with
            {
                AskedVersion = _version,
                AskedDay = _now().ToString("yyyy-MM-dd"),
                AsksInVersion = 1,
                SnoozeDay = null,
                SnoozeCount = 0,
            };
        Save();
    }

    /// <summary>用户明确点了「稍后再说」：记录冷静期起点，不重复计次；同一版本最多允许一次稍后补问。</summary>
    public void MarkSnoozed()
    {
        var sameVersion = _state.AskedVersion is not null && VersionBucket(_state.AskedVersion) == VersionBucket(_version);
        if (!sameVersion || _state.AsksInVersion < 1) return;
        if (_state.SnoozeCount >= 1) return;
        _state = _state with
        {
            AskedVersion = _version,
            AskedDay = _now().ToString("yyyy-MM-dd"),
            AsksInVersion = Math.Max(1, _state.AsksInVersion),
            SnoozeDay = _now().ToString("yyyy-MM-dd"),
            SnoozeCount = 1,
        };
        Save();
    }

    public void MarkNeverAgain()
    {
        _state = _state with { NeverAgain = true, AskedVersion = _version, AskedDay = _now().ToString("yyyy-MM-dd") };
        Save();
    }

    public void MarkRated()
    {
        if (_state.Rated) return;
        _state = _state with { Rated = true };
        Save();
    }

    private static DateTime ParseDay(string day) => DateTime.TryParse(day, out var d) ? d.Date : DateTime.MinValue;

    internal static State Load(string path)
    {
        var empty = new State("", 0, "", null, null, 0, false, false, 0, null, 0);
        try
        {
            if (!File.Exists(path)) return empty;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var r = doc.RootElement;
            if (r.ValueKind != System.Text.Json.JsonValueKind.Object) return empty;
            string? S(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
            bool B(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.True;
            int I(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;
            return new State(
                S("firstDay") ?? "", Math.Max(0, I("activeDays")), S("lastDay") ?? "",
                S("askedVersion"), S("askedDay"), Math.Max(0, I("asksInVersion")), B("neverAgain"), B("rated"),
                Math.Max(0, I("activeSeconds")), S("snoozeDay"), Math.Max(0, I("snoozeCount")));
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException or ArgumentException)
        {
            return empty;
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var json = System.Text.Json.JsonSerializer.Serialize(new
            {
                firstDay = _state.FirstDay,
                activeDays = _state.ActiveDays,
                lastDay = _state.LastDay,
                askedVersion = _state.AskedVersion,
                askedDay = _state.AskedDay,
                asksInVersion = _state.AsksInVersion,
                neverAgain = _state.NeverAgain,
                rated = _state.Rated,
                activeSeconds = _state.ActiveSeconds,
                snoozeDay = _state.SnoozeDay,
                snoozeCount = _state.SnoozeCount,
            });
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, json, new System.Text.UTF8Encoding(false));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex) { App.Log($"feedback-invite 保存: {ex.Message}"); }
    }
}
