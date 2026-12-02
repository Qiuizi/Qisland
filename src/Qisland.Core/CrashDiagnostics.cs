using System.Globalization;
using System.Text.RegularExpressions;

namespace Qisland.Core;

/// <summary>崩溃转储的保留策略：只留最近几份、总量封顶，坏的（0 字节）直接清掉。转储只存在本机，不会上传。</summary>
public static class DumpRetention
{
    /// <summary>按修改时间从新到旧保留，超过 <paramref name="maxFiles"/> 份或累计超过 <paramref name="maxTotalBytes"/> 的旧文件删掉；最新一份总是保留。返回删掉的个数。</summary>
    public static int Prune(string dir, string pattern, int maxFiles, long maxTotalBytes)
    {
        var deleted = 0;
        try
        {
            if (!Directory.Exists(dir)) return 0;
            long total = 0; var kept = 0;
            foreach (var f in new DirectoryInfo(dir).GetFiles(pattern).OrderByDescending(x => x.LastWriteTimeUtc).ThenByDescending(x => x.Name, StringComparer.Ordinal))
            {
                var bad = f.Length == 0;
                var over = kept >= 1 && (kept >= maxFiles || total + f.Length > maxTotalBytes);
                if (bad || over)
                {
                    try { f.Delete(); deleted++; } catch { }
                    continue;
                }
                kept++; total += f.Length;
            }
        }
        catch { }
        return deleted;
    }

    /// <summary>转储文件名里的原因只留字母数字和连字符，免得带进路径分隔符。</summary>
    public static string SafeReason(string? reason)
    {
        var s = new string((reason ?? "").Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').Take(24).ToArray());
        return s.Length == 0 ? "unknown" : s;
    }
}

/// <summary>
/// 运行标记：启动时写 running.marker，正常退出时删。下次启动发现它还在、而那个进程已经不在了，
/// 就说明上次没走完退出流程（被结束进程 / 断电 / 系统强杀 / 原生崩溃），在日志里留一句话，不用再靠猜。
/// </summary>
public static class RunMarker
{
    public static string Format(int pid, DateTime startedLocal, string version) =>
        $"pid={pid}\nstarted={startedLocal.ToString("O", CultureInfo.InvariantCulture)}\nversion={version}\n";

    public static (int Pid, DateTime? Started, string Version)? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        int? pid = null; DateTime? started = null; var version = "";
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var k = line[..eq]; var v = line[(eq + 1)..];
            if (k == "pid" && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p)) pid = p;
            else if (k == "started" && DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d)) started = d;
            else if (k == "version") version = v;
        }
        return pid is int id ? (id, started, version) : null;
    }

    /// <summary>
    /// 上次没正常退出时返回一句说明，否则 null（没有标记 / 标记损坏 / 那个进程其实还活着）。
    /// <paramref name="isAlive"/>：给定 pid 和启动时间，判断还是不是同一个进程；<paramref name="lastLogWrite"/>：日志最后一次写入时间，近似「走掉的时刻」。
    /// </summary>
    public static string? Leftover(string? markerText, Func<int, DateTime?, bool> isAlive, DateTime? lastLogWrite)
    {
        var m = Parse(markerText);
        if (m is null) return null;
        if (isAlive(m.Value.Pid, m.Value.Started)) return null;
        var started = m.Value.Started is DateTime s ? s.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "未知";
        var last = lastLogWrite is DateTime l ? l.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "未知";
        var ver = m.Value.Version.Length > 0 ? " v" + m.Value.Version : "";
        return $"上次运行（pid {m.Value.Pid}{ver}，启动于 {started}）没有走完正常退出流程，日志最后写入 {last}：多半是被结束进程 / 断电 / 系统强杀，或原生层崩溃（没有托管异常记录）";
    }
}

/// <summary>开机自启的去重规则：计划任务 \Qisland 和 HKCU\...\Run 里的 Qisland 项只留一个，且 Run 项不能指向别的 Qisland.exe。</summary>
public enum TaskTarget { None, Current, OtherExisting, OtherMissing }
public enum RunAction { Leave, Delete, SetCurrent }

public static class AutostartPolicy
{
    private static readonly Regex CommandRx = new(@"<Command>\s*(.*?)\s*</Command>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>从 Run 项的值（<c>"C:\x\Qisland.exe" --autostart</c> 或不带引号的路径）里取出 exe 路径。</summary>
    public static string? ExePathOf(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var s = command.Trim();
        if (s[0] == '"')
        {
            var end = s.IndexOf('"', 1);
            return end > 1 ? s[1..end] : null;
        }
        var i = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return i > 0 ? s[..(i + 4)] : null;
    }

    /// <summary>计划任务 XML 里 <c>&lt;Command&gt;</c> 的程序路径（解 XML 转义、展开环境变量）。</summary>
    public static string? TaskCommand(string? taskXml)
    {
        if (string.IsNullOrWhiteSpace(taskXml)) return null;
        var m = CommandRx.Match(taskXml);
        if (!m.Success) return null;
        var v = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim().Trim('"');
        return v.Length == 0 ? null : Environment.ExpandEnvironmentVariables(v);
    }

    public static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
        catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }

    public static TaskTarget ClassifyTask(string? taskXml, string currentExe, Func<string, bool> exists)
    {
        var cmd = TaskCommand(taskXml);
        if (cmd is null) return TaskTarget.None;
        if (SamePath(cmd, currentExe)) return TaskTarget.Current;
        return exists(cmd) ? TaskTarget.OtherExisting : TaskTarget.OtherMissing;
    }

    /// <summary>
    /// 启动时对 Run 项该做什么。只处理名字叫 Qisland、程序名也是 Qisland.exe 的那一项（别的软件写的不碰）。
    /// 自启关着：残留的 Run 项清掉。计划任务指向当前 exe 或另一个还在的安装：Run 项是重复的，清掉。
    /// 没有可用的计划任务：Run 项缺失或指向别的路径时，改成当前 exe。
    /// </summary>
    public static RunAction DecideRun(bool autostartOff, TaskTarget task, string? runValue, string currentExe)
    {
        var has = !string.IsNullOrWhiteSpace(runValue);
        if (has)
        {
            var exe = ExePathOf(runValue);
            if (exe is null || !string.Equals(Path.GetFileName(exe), "Qisland.exe", StringComparison.OrdinalIgnoreCase)) return RunAction.Leave;
        }
        if (autostartOff) return has ? RunAction.Delete : RunAction.Leave;
        if (task is TaskTarget.Current or TaskTarget.OtherExisting) return has ? RunAction.Delete : RunAction.Leave;
        if (!has) return RunAction.SetCurrent;
        return SamePath(ExePathOf(runValue), currentExe) ? RunAction.Leave : RunAction.SetCurrent;
    }
}