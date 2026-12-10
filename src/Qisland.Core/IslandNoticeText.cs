namespace Qisland.Core;

public static class IslandNoticeText
{
    public static string? RelativeTime(DateTime updated, DateTime now)
    {
        var age = now - updated;
        if (age.TotalMinutes < 1) return null;
        if (age.TotalHours < 1) return $"{(int)age.TotalMinutes} 分钟前";
        if (age.TotalDays < 1) return $"{(int)age.TotalHours} 小时前";
        return $"{(int)age.TotalDays} 天前";
    }

    public static string? SourceLabel(string source, string themeName, string title)
    {
        var name = themeName.Trim();
        // Theme 对未知来源返回「通知」。仅保留已知的中文名或产品显示名。
        if (name.Length == 0 || name == "通知" ||
            (string.Equals(name, source, StringComparison.Ordinal) && name.All(char.IsAscii) &&
             name.All(c => !char.IsAsciiLetterUpper(c)))) return null;
        var at = title.IndexOf(name, StringComparison.OrdinalIgnoreCase);
        var latin = char.IsAsciiLetterOrDigit(name[0]);
        while (at >= 0)
        {
            var end = at + name.Length;
            if (!latin || ((at == 0 || !char.IsAsciiLetterOrDigit(title[at - 1])) &&
                           (end == title.Length || !char.IsAsciiLetterOrDigit(title[end])))) return null;
            at = title.IndexOf(name, at + 1, StringComparison.OrdinalIgnoreCase);
        }
        return name;
    }

    public static string? MessageCount(int count) => count > 1 ? $"{count} 条新消息" : null;

    public static (int Count, string Body) MessengerDetails(string body)
    {
        var end = body.IndexOf(" 条]", StringComparison.Ordinal);
        if (body.StartsWith('[') && end > 1 &&
            int.TryParse(body.AsSpan(1, end - 1), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var count) && count > 1)
            return (count, body[(end + 3)..].TrimStart());
        return (0, body);
    }

    public static string Subtitle(string source, string themeName, string title, string body, int count)
    {
        var detail = body.Trim();
        var parts = detail.Split(" · ", 2, StringSplitOptions.None);
        if (parts[0].Equals(source, StringComparison.OrdinalIgnoreCase) ||
            parts[0].Equals(themeName, StringComparison.OrdinalIgnoreCase))
            detail = parts.Length == 2 ? parts[1] : "";
        return string.Join(" · ", new[] { SourceLabel(source, themeName, title), MessageCount(count), detail }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
    }
}
