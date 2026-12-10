namespace Qisland.Core;

/// <summary>已看过的信息站 ID 按最近点击的顺序保留。</summary>
public static class InfoStationSeen
{
    public const int Limit = 200;
    public const string ItemPrefix = "info:item:";
    public const string BriefPrefix = "info:brief:";
    public const string DeadlinePrefix = "info:deadline:";

    private static bool IsId(string id) => id != null && (id.StartsWith(ItemPrefix, StringComparison.Ordinal) ||
        id.StartsWith(BriefPrefix, StringComparison.Ordinal) || id.StartsWith(DeadlinePrefix, StringComparison.Ordinal));

    public static bool Tracks(string dispatch, string id) =>
        (dispatch is "info-station" or "info-deadline") && IsId(id);

    public static IReadOnlyList<string> Recent(IEnumerable<string> ids) =>
        ids.Where(IsId).Distinct(StringComparer.Ordinal).Take(Limit).ToList();

    public static bool Allows(IEnumerable<string> seen, string dispatch, string id) =>
        !Tracks(dispatch, id) || !seen.Contains(id, StringComparer.Ordinal);

    /// <summary>只根据成功返回的同类快照修剪，保留其他接口维护的 ID。</summary>
    public static IReadOnlyList<string> Prune(IEnumerable<string> seen, string prefix, IReadOnlySet<string> present) =>
        Recent(seen.Where(id => !id.StartsWith(prefix, StringComparison.Ordinal) || present.Contains(id)));
}
