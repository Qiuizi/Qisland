using System.IO;

namespace Qisland.App;

/// <summary>
/// 主动评价邀请的状态机。原则：
/// - 至少 3 个不同自然日、非首日、不在恢复期才可能邀请；
/// - 每个大版本最多主动邀请 2 次：第一次被「稍后」后，7 天冷静期内不再问，7 天后同一个版本最多再问一次；
/// - 「不再」→ 永久（跨版本）；提交过评价 → 不再问；手动入口永远可用，不受状态影响。
/// 状态存 DataDir/feedback/invite.json，纯本地，不联网，不含任何身份信息。
/// </summary>
public sealed class FeedbackInvites
{
    internal const int MinActiveDays = 3;
    internal const int SnoozeDays = 7;
    internal const int MaxAsksPerVersion = 2;

    internal sealed record State(
        string FirstDay,        // 首次启动日期 yyyy-MM-dd
        int ActiveDays,         // 出现过的不同自然日数
        string LastDay,         // 上一次活跃日
        string? AskedVersion,   // 最近一次主动邀请的版本
        string? AskedDay,       // 最近一次主动邀请日期
        int AsksInVersion,      // 当前版本内已主动邀请次数
        bool NeverAgain,        // 用户选了「不再提醒」
        bool Rated);            // 用户提交过评价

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
        Touch();
    }

    internal State Snapshot => _state;

    private void Touch()
    {
        var today = _now().ToString("yyyy-MM-dd");
        if (_state.LastDay == today) return;
        // 活跃日按「日历日」计：当天有任意一次启动就算。重启不重复计。
        var days = string.IsNullOrEmpty(_state.LastDay) ? 1 : (_state.FirstDay == today ? _state.ActiveDays : _state.ActiveDays + 1);
        _state = _state with { FirstDay = string.IsNullOrEmpty(_state.FirstDay) ? today : _state.FirstDay, LastDay = today, ActiveDays = days };
        Save();
    }

    private static string VersionBucket(string v)
    {
        var parts = v.Split('.');
        return parts.Length >= 2 ? $"{parts[0]}.{parts[1]}" : v;
    }

    /// <summary>当前是否适合主动邀请。调用方还需自行确认：非启动恢复期、岛可见、非全屏/专注、无进行中的交互。</summary>
    public bool ShouldInviteNow()
    {
        if (_state.NeverAgain || _state.Rated) return false;
        if (_state.ActiveDays < MinActiveDays) return false;
        if (_state.AskedVersion is null || VersionBucket(_state.AskedVersion) != VersionBucket(_version)) return true; // 新主/次版本重新获得资格
        if (_state.AsksInVersion >= MaxAsksPerVersion) return false; // 本版本已问满
        // 「稍后」冷静期：同版本上次邀请后 7 天内不再问
        if (_state.AskedDay is { } day && (_now() - ParseDay(day)).TotalDays < SnoozeDays) return false;
        return true;
    }

    public void MarkInvited()
    {
        var sameVersion = _state.AskedVersion is not null && VersionBucket(_state.AskedVersion) == VersionBucket(_version);
        _state = _state with
        {
            AskedVersion = _version,
            AskedDay = _now().ToString("yyyy-MM-dd"),
            AsksInVersion = sameVersion ? _state.AsksInVersion + 1 : 1,
        };
        Save();
    }

    /// <summary>用户点了「稍后再说」：刷新冷静期起点，不重复计次。</summary>
    public void MarkSnoozed()
    {
        _state = _state with
        {
            AskedVersion = _version,
            AskedDay = _now().ToString("yyyy-MM-dd"),
            AsksInVersion = Math.Max(1, _state.AsksInVersion),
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
        _state = _state with { Rated = true };
        Save();
    }

    private static DateTime ParseDay(string day) => DateTime.TryParse(day, out var d) ? d : DateTime.MinValue;

    internal static State Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new State(null!, 0, null!, null, null, 0, false, false);
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var r = doc.RootElement;
            string? S(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
            bool B(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.True;
            int I(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;
            return new State(S("firstDay") ?? "", I("activeDays"), S("lastDay") ?? "", S("askedVersion"), S("askedDay"), I("asksInVersion"), B("neverAgain"), B("rated"));
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return new State(null!, 0, null!, null, null, 0, false, false);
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
            });
            File.WriteAllText(_path, json, new System.Text.UTF8Encoding(false));
        }
        catch (Exception ex) { App.Log($"feedback-invite 保存: {ex.Message}"); }
    }
}
