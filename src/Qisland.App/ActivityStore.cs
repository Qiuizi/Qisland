using System.IO;
using System.Text.Json;
using Qisland.Core;

namespace Qisland.App;

public sealed record TaskWatchItem(string Id, string Source, string Status, int ProgressPct, string Title, string Subtitle, string Body, DateTime UpdatedAt, bool Active);

/// <summary>
/// 活动的唯一真相源。只在 UI 线程改动；外部线程通过 Dispatcher 投递。
/// 每次变化发一次 Changed，界面据此重排，不做增量动画簿记。
/// </summary>
public sealed class ActivityStore
{
    private readonly Dictionary<string, LiveActivity> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TaskWatchItem> _tasks = new(StringComparer.Ordinal);
    private readonly string? _infoStationSeenPath;
    private IReadOnlyList<string> _infoStationSeen = [];
    public event Action? Changed;
    public event Action<IslandActivity>? AgentActivity;

    public ActivityStore(string? infoStationSeenPath = null)
    {
        _infoStationSeenPath = infoStationSeenPath;
        if (infoStationSeenPath == null || !File.Exists(infoStationSeenPath)) return;
        try
        {
            _infoStationSeen = InfoStationSeen.Recent(JsonSerializer.Deserialize<string[]>(File.ReadAllText(infoStationSeenPath)) ?? []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            App.Log("信息站：读取已看记录失败");
        }
    }

    /// <summary>内部代码用 PushDraft 写一条（演示数据等）。外部入口必须走 <see cref="UpsertExternal(PushDraft, double?)"/>。</summary>
    public void Upsert(PushDraft d, double? progress = null)
    {
        if (ToActivity(d, progress, d.Dispatch) is { } a) Upsert(a, progress: progress);
    }

    /// <summary>
    /// 外部入口（本机 HTTP、收件箱）写一条：同 id 已有内部活动时拒绝（返回 false），不改内容、不改归属；
    /// 来源标签只做显示，内部动作分发键按 <see cref="ExternalActivity.DispatchFor"/> 决定。
    /// </summary>
    public bool UpsertExternal(PushDraft d, double? progress = null)
    {
        var a = ToActivity(d, progress, ExternalActivity.DispatchFor(d.Dispatch, string.IsNullOrEmpty(d.Source) ? "push" : d.Source));
        return a != null && UpsertExternal(a, progress);
    }

    /// <summary>外部 Agent 事件等已经成形的活动；归属规则同上。</summary>
    public bool UpsertExternal(IslandActivity a, double? progress = null)
    {
        if (_items.TryGetValue(a.Id, out var existing) && !existing.External) return false;
        var external = a with { Dispatch = ExternalActivity.DispatchFor(a.Dispatch, string.IsNullOrEmpty(a.Source) ? "push" : a.Source) };
        UpsertCore(external, sticky: false, progress, quiet: false, isExternal: true);
        return true;
    }

    /// <summary>外部入口删一条：只删外部写入的条目，内部活动原样保留。</summary>
    public bool RemoveExternal(string id, bool notify = true)
    {
        if (!(_items.TryGetValue(id, out var live) && live.External)) return false;
        _tasks.Remove(id);
        return Remove(id, notify);
    }

    /// <summary>
    /// 按存储里记录的外部归属撤回：候选 ID 依次试，删掉第一条确实由外部写入的，返回它的 ID；一条都没有返回 null。
    /// 普通推送存的是 ext: 前缀，Agent 事件存的是协议自己的 ID，所以调用方会同时给出原样和加前缀两种写法。
    /// notify=false 时只提交删除、不触发 Changed，调用方随后用 <see cref="RaiseChanged"/> 异步刷新界面。
    /// </summary>
    public string? RemoveExternalFirst(IEnumerable<string> candidates, bool notify = true)
    {
        foreach (var id in candidates)
            if (RemoveExternal(id, notify)) return id;
        return null;
    }

    /// <summary>配合 <c>notify: false</c> 的删除：把界面刷新补上（应在 UI 线程异步调用）。</summary>
    public void RaiseChanged() => Changed?.Invoke();

    private static IslandActivity? ToActivity(PushDraft d, double? progress, string? dispatch)
    {
        if (string.IsNullOrWhiteSpace(d.Id) || string.IsNullOrWhiteSpace(d.Title)) return null;
        var kind = d.Type switch
        {
            "error" => ActivityKind.Error,
            "warning" => ActivityKind.Warning,
            "success" or "done" => ActivityKind.Done,
            "approval" or "waiting" => ActivityKind.WaitingApproval,
            "progress" or "running" => ActivityKind.Running,
            _ => progress is null ? ActivityKind.Info : ActivityKind.Running,
        };
        if (d.Source is "claude-code" or "codex" or "deepseek-harness" or "doubao" or "trae" or "workbuddy" && kind == ActivityKind.Info)
            kind = ActivityKind.Running;
        var prio = d.Priority switch { "high" => 90, "low" => 20, _ => 50 };
        return new IslandActivity(d.Id, d.Source, d.Title, d.Body, kind, prio, d.Icon, d.Subtitle,
            d.DurationSeconds, d.ResetTtl, IslandActivity.SafeUri(d.OpenUri), d.AppId, ExactDuration: d.DurationExplicit,
            Dispatch: dispatch);
    }

    /// <summary>内部提供方写一条：内部永远有权威，同 id 若是外部写的就收回为内部活动。</summary>
    public void Upsert(IslandActivity a, bool sticky = false, double? progress = null, bool quiet = false) =>
        UpsertCore(a, sticky, progress, quiet, isExternal: false);

    private bool UpsertCore(IslandActivity a, bool sticky, double? progress, bool quiet, bool isExternal, bool snapshot = false)
    {
        if (!snapshot && !InfoStationSeen.Allows(_infoStationSeen, a.Dispatch ?? a.Source, a.Id)) return false;
        var isNew = !_items.TryGetValue(a.Id, out var live);
        live ??= new LiveActivity { Id = a.Id };
        var changed = ActivityMerge.Apply(live, a, isNew, sticky, progress, quiet, DateTime.Now, replace: snapshot);
        changed |= live.External != isExternal;
        live.External = isExternal;
        if (isNew) _items.Add(a.Id, live);
        if (isExternal && !a.Id.StartsWith("agent:", StringComparison.Ordinal) &&
            (_tasks.ContainsKey(a.Id)
             || progress != null
             || a.Kind == ActivityKind.Running
             || a.Source.Equals("long-task-watch", StringComparison.OrdinalIgnoreCase)
             || a.Source.Equals("task", StringComparison.OrdinalIgnoreCase)))
        {
            TrackTask(a, progress, live.Progress);
        }
        if (a.Id.StartsWith("agent:", StringComparison.Ordinal) && !a.Id.StartsWith("agent:quota:", StringComparison.Ordinal))
            AgentActivity?.Invoke(a);
        if (changed && !snapshot) Changed?.Invoke();
        return changed;
    }

    private void TrackTask(IslandActivity a, double? rawProgress, double? mergedProgress)
    {
        var now = DateTime.Now;
        var st = a.Kind switch
        {
            ActivityKind.Error => "error",
            ActivityKind.Done => "success",
            ActivityKind.Running => "running",
            _ => mergedProgress is { } p && p < 1.0 ? "running" : "idle",
        };
        if (st == "idle" && !_tasks.ContainsKey(a.Id)) return;
        var pVal = rawProgress ?? mergedProgress ?? (st is "success" or "error" ? 1.0 : 0.0);
        var pct = (int)Math.Round(Math.Clamp(pVal, 0.0, 1.0) * 100.0);
        _tasks[a.Id] = new TaskWatchItem(a.Id, a.Source, st, pct, a.Title, a.Subtitle, a.Body, now, true);
        PruneTasks(now);
    }

    private void PruneTasks(DateTime now)
    {
        foreach (var k in _tasks.Where(kv => kv.Value.Status != "running" && now - kv.Value.UpdatedAt > TimeSpan.FromMinutes(30)).Select(kv => kv.Key).ToList())
            _tasks.Remove(k);
        while (_tasks.Count > 12)
            _tasks.Remove(_tasks.Values.OrderBy(x => x.Status == "running").ThenBy(x => x.UpdatedAt).First().Id);
    }

    public IReadOnlyList<TaskWatchItem> TaskSnapshot(DateTime now)
    {
        PruneTasks(now);
        return _tasks.Values
            .Select(t => t with { Active = _items.ContainsKey(t.Id) })
            .OrderByDescending(t => t.Status == "running")
            .ThenByDescending(t => t.UpdatedAt)
            .ToList();
    }

    /// <summary>用一个来源的最新快照替换它之前的所有条目。</summary>
    public void ReplaceSource(string source, IEnumerable<IslandActivity> snapshot, bool sticky = true, bool quiet = false)
    {
        var keep = new HashSet<string>(StringComparer.Ordinal);
        var dirty = false;
        foreach (var a in snapshot)
        {
            if (!InfoStationSeen.Allows(_infoStationSeen, a.Dispatch ?? a.Source, a.Id)) continue;
            keep.Add(a.Id);
            // Compare the merged state (including priority, quiet and click target),
            // not a lossy string signature. Never detach subscribers to batch events.
            dirty |= UpsertCore(a, sticky, null, quiet, isExternal: false, snapshot: true);
        }
        // Do not evict an external card just because it uses our display source.
        List<string>? stale = null;
        foreach (var item in _items.Values)
            if (!item.External && item.Source == source && !keep.Contains(item.Id))
                (stale ??= []).Add(item.Id);
        if (stale != null)
            foreach (var id in stale) dirty |= _items.Remove(id);
        if (dirty) Changed?.Invoke();
    }

    public void Consume(LiveActivity activity)
    {
        var tracked = InfoStationSeen.Tracks(activity.Dispatch, activity.Id);
        if (tracked) _infoStationSeen = InfoStationSeen.Recent(_infoStationSeen.Prepend(activity.Id));
        Remove(activity.Id);
        if (tracked) SaveInfoStationSeen();
    }

    public IReadOnlyList<string> PruneInfoStationSeen(string prefix, IReadOnlySet<string> present)
    {
        var remaining = InfoStationSeen.Prune(_infoStationSeen, prefix, present);
        if (remaining.Count == _infoStationSeen.Count) return [];
        var retired = _infoStationSeen.Except(remaining, StringComparer.Ordinal).ToList();
        _infoStationSeen = remaining;
        SaveInfoStationSeen();
        return retired;
    }

    private void SaveInfoStationSeen()
    {
        if (_infoStationSeenPath != null && !AtomicFile.TryWrite(_infoStationSeenPath, JsonSerializer.SerializeToUtf8Bytes(_infoStationSeen), out _))
            App.Log("信息站：保存已看记录失败");
    }

    public bool Remove(string id, bool notify = true)
    {
        if (!_items.Remove(id)) return false;
        if (notify) Changed?.Invoke();
        return true;
    }

    public void Expire()
    {
        var now = DateTime.Now;
        List<string>? dead = null;
        foreach (var item in _items.Values)
            if (item.Expires is { } end && end <= now) (dead ??= []).Add(item.Id);
        if (dead == null) return;
        foreach (var id in dead) _items.Remove(id);
        Changed?.Invoke();
    }

    /// <summary>排序：等待确认 &gt; 出错 &gt; 优先级 &gt; 最近更新。环境信息（天气数据）不进主队列，天气提醒（weather-alert）照常进。</summary>
    public IReadOnlyList<LiveActivity> Ranked() =>
        _items.Count == 0 ? Array.Empty<LiveActivity>() : ActivityRanking.Rank(_items.Values);

    // Rest mode and bubble visibility only need a threshold, not a sorted list.
    // Avoid holding a second stale cache: focus changes independently of the store.
    public bool HasPill(int minimum = 1)
    {
        if (minimum <= 0) return true;
        if (_items.Count < minimum) return false;
        var focus = FocusMode.Active;
        foreach (var item in _items.Values)
            if (!item.Quiet && ActivityRanking.InMainQueue(item) && (!focus || FocusMode.Passes(item)) && --minimum == 0)
                return true;
        return false;
    }

    /// <summary>能上收起胶囊的活动（去掉安静的）：没有它们时，收起的岛显示时间。</summary>
    /// <summary>专注中（见 <see cref="FocusMode"/>）只放行关键的几类，其余也只进列表。</summary>
    public IReadOnlyList<LiveActivity> Pill()
    {
        if (_items.Count == 0) return Array.Empty<LiveActivity>();
        var focus = FocusMode.Active;
        return ActivityRanking.Rank(_items.Values.Where(x => !x.Quiet && (!focus || FocusMode.Passes(x))));
    }

    public LiveActivity? Get(string id) => _items.TryGetValue(id, out var x) ? x : null;
}

internal static class AgentHandoffSnapshot
{
    public const string EmptyJson = """{"total":0,"running":0,"waiting":0,"done":0,"error":0,"lead_agent":"无","sources":"复用多 Agent 会话","header_status":"idle","handoff_hint":"接入 Codex / Claude Code / DeepSeek 后自动接力","sessions":[]}""";

    public static string Serialize(AgentSessions? sessions, bool full)
    {
        if (sessions == null) return EmptyJson;
        var list = sessions.List(DateTime.Now);
        var running = list.Count(s => s.Status == AgentStatus.Running);
        var waiting = list.Count(s => s.Status == AgentStatus.Waiting);
        var done = list.Count(s => s.Status == AgentStatus.Done);
        var error = list.Count(s => s.Status == AgentStatus.Error);
        var lead = list.FirstOrDefault();
        var sources = list.Select(s => AgentPolicy.Name(s.Source)).Distinct(StringComparer.Ordinal).Take(4).ToList();
        var headerStatus = waiting > 0 ? "warn" : error > 0 ? "error" : running > 0 ? "running" : done > 0 ? "ok" : "idle";
        var leadName = lead == null ? "无" : AgentPolicy.Name(lead.Source);
        var hint = lead == null
            ? "接入 Codex / Claude Code / DeepSeek 后自动接力"
            : full && !string.IsNullOrWhiteSpace(lead.Title)
                ? $"{leadName} · {lead.Title}"
                : $"{leadName}（{StatusLabel(lead.Status)}）· 共 {list.Count} 个会话";
        var items = list.Take(12).Select(s =>
        {
            var row = new Dictionary<string, object?>
            {
                ["key"] = s.Key,
                ["source"] = s.Source,
                ["name"] = AgentPolicy.Name(s.Source),
                ["session"] = s.Session,
                ["status"] = s.Status.ToString().ToLowerInvariant(),
                ["elapsed"] = AgentSessions.Elapsed(s, DateTime.Now),
                ["events"] = s.Events,
            };
            if (full) { row["title"] = s.Title; row["detail"] = s.Detail; }
            return row;
        }).ToList();
        return JsonSerializer.Serialize(new
        {
            total = list.Count,
            running,
            waiting,
            done,
            error,
            lead_agent = leadName,
            sources = sources.Count > 0 ? string.Join(" / ", sources) : "复用多 Agent 会话",
            header_status = headerStatus,
            handoff_hint = hint,
            sessions = items,
        });
    }

    private static string StatusLabel(AgentStatus s) => s switch
    {
        AgentStatus.Waiting => "待确认接力",
        AgentStatus.Running => "进行中",
        AgentStatus.Error => "出错",
        _ => "已完成",
    };
}

/// <summary>只读长任务卡片快照：与 /v1/island/tasks 共用同一份状态视图。</summary>
internal static class TaskWatchSnapshot
{
    public const string EmptyJson = """{"total":0,"running":0,"success":0,"error":0,"header_status":"idle","latest_status_text":"空闲","latest_progress_pct":0,"hint":"运行 scripts/long-task-runner.ps1 即可产生真实任务事件","items":[]}""";

    public static string Serialize(ActivityStore? store, DateTime now, bool full)
    {
        if (store == null) return EmptyJson;
        var list = store.TaskSnapshot(now);
        var running = list.Count(t => t.Status == "running");
        var success = list.Count(t => t.Status == "success");
        var error = list.Count(t => t.Status == "error");
        var latest = list.FirstOrDefault();
        var headerStatus = running > 0 ? "running" : error > 0 ? "error" : success > 0 ? "ok" : "idle";
        var latestText = latest?.Status switch { "running" => "运行中", "success" => "成功", "error" => "失败", _ => "空闲" };
        var hint = latest == null
            ? "运行 scripts/long-task-runner.ps1 即可产生真实任务事件"
            : full && !string.IsNullOrWhiteSpace(latest.Title)
                ? string.IsNullOrWhiteSpace(latest.Subtitle) ? latest.Title : $"{latest.Title} · {latest.Subtitle}"
                : $"运行中 {running} · 成功 {success} · 失败 {error}（最近：{latestText}）";
        var items = list.Select(t =>
        {
            var row = new Dictionary<string, object?>
            {
                ["id"] = t.Id,
                ["source"] = t.Source,
                ["status"] = t.Status,
                ["progress_pct"] = t.ProgressPct,
                ["active"] = t.Active,
                ["updated_at"] = t.UpdatedAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture),
            };
            if (full) { row["title"] = t.Title; row["subtitle"] = t.Subtitle; row["body"] = t.Body; }
            return row;
        }).ToList();
        return JsonSerializer.Serialize(new
        {
            total = list.Count,
            running,
            success,
            error,
            header_status = headerStatus,
            latest_status_text = latestText,
            latest_progress_pct = latest?.ProgressPct ?? 0,
            hint,
            items,
        });
    }
}
