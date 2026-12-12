using System.Globalization;
using System.Xml;
using System.Xml.Linq;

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

/// <summary>开机自启的去重规则：计划任务 \Qisland 和 HKCU\...\Run 里的 Qisland 项只留一个，且绝不误删/误改其他有效安装的启动项。</summary>
public enum TaskTarget { None, Current, OtherExisting, OtherMissing, Unknown }
public enum RunAction { Leave, Delete, SetCurrent }

/// <summary>
/// Startup-only side effects. An explicit --no-autostart does not change
/// the user's task/Run value and must not lose its semantics on a crash restart.
/// Manual tray commands and the normal product's services remain available.
/// </summary>
public readonly record struct StartupRegistrationPlan(
    bool ConflictingManualAndLogon,
    bool RegisterCrashRestart,
    bool EnsureLogonDefault,
    bool SyncInstalledVersion)
{
    public static StartupRegistrationPlan ForArgs(string[] args)
    {
        var manual = args.Contains("--no-autostart", StringComparer.Ordinal);
        var automatic = args.Contains("--autostart", StringComparer.Ordinal);
        var demo = args.Contains("--demo", StringComparer.Ordinal);
        return new(manual && automatic, !manual, !manual && !demo, !manual);
    }
}

public static class AutostartPolicy
{
    /// <summary>从 Run 项的值（<c>"C:\x\Qisland.exe" --autostart</c> 或不带引号的路径）里取出 exe 路径。</summary>
    public static string? ExePathOf(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var s = command.Trim();
        if (s[0] == '"')
        {
            var end = s.IndexOf('"', 1);
            if (end <= 1) return null;
            var quoted = s[1..end].Trim();
            return quoted.Length > 0 ? quoted : null;
        }
        var pos = 0;
        while (pos < s.Length)
        {
            var i = s.IndexOf(".exe", pos, StringComparison.OrdinalIgnoreCase);
            if (i <= 0) return null;
            var after = i + 4;
            if (after == s.Length || char.IsWhiteSpace(s[after]))
                return s[..after];
            pos = after;
        }
        return null;
    }

    /// <summary>计划任务 XML 里唯一 Exec 动作的 <c>&lt;Command&gt;</c> 程序路径（解 XML 转义、展开环境变量）。多个动作或非 Exec 动作返回 null。</summary>
    public static string? TaskCommand(string? taskXml)
    {
        if (string.IsNullOrWhiteSpace(taskXml)) return null;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit };
            using var sr = new StringReader(taskXml);
            using var xr = XmlReader.Create(sr, settings);
            var doc = XDocument.Load(xr);
            var root = doc.Root;
            if (root is null) return null;

            string? raw = null;
            if (root.Name.LocalName.Equals("Command", StringComparison.Ordinal))
            {
                raw = root.Value;
            }
            else
            {
                var actionsList = root.Descendants().Where(e => e.Name.LocalName.Equals("Actions", StringComparison.Ordinal)).ToList();
                if (actionsList.Count != 1) return null;
                var children = actionsList[0].Elements().ToList();
                if (children.Count != 1 || !children[0].Name.LocalName.Equals("Exec", StringComparison.Ordinal)) return null;
                var cmds = children[0].Elements().Where(e => e.Name.LocalName.Equals("Command", StringComparison.Ordinal)).ToList();
                if (cmds.Count != 1) return null;
                raw = cmds[0].Value;
            }

            var v = (raw ?? "").Trim().Trim('"').Trim();
            return v.Length == 0 ? null : Environment.ExpandEnvironmentVariables(v);
        }
        catch { return null; }
    }

    public static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try
        {
            return string.Equals(
                Path.GetFullPath(a.Trim()).TrimEnd('\\', '/'),
                Path.GetFullPath(b.Trim()).TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static TaskTarget ClassifyTask(string? taskXml, string currentExe, Func<string, bool> exists)
    {
        if (string.IsNullOrWhiteSpace(taskXml)) return TaskTarget.None;
        var cmd = TaskCommand(taskXml);
        if (cmd is null) return TaskTarget.Unknown;
        if (SamePath(cmd, currentExe)) return TaskTarget.Current;
        return exists(cmd) ? TaskTarget.OtherExisting : TaskTarget.OtherMissing;
    }

    /// <summary>
    /// 启动时对 Run 项该做什么。只处理名字叫 Qisland、程序名也是 Qisland.exe 的那一项（别的软件或无法确认归属的不碰）。
    /// 另一个仍在磁盘上的安装 B 正在使用 Run 或占用计划任务 \Qisland 时，绝不删除或改写当前安装 A 的独立 Run 项。
    /// </summary>
    public static RunAction DecideRun(bool autostartOffForCurrent, TaskTarget task, string? runValue, string currentExe, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        var has = !string.IsNullOrWhiteSpace(runValue);
        var isOurs = false;
        if (has)
        {
            var exe = ExePathOf(runValue);
            if (exe is null || !string.Equals(Path.GetFileName(exe), "Qisland.exe", StringComparison.OrdinalIgnoreCase))
                return RunAction.Leave;
            isOurs = SamePath(exe, currentExe);
            if (!isOurs && exists(exe))
                return RunAction.Leave;
        }
        if (autostartOffForCurrent) return has ? RunAction.Delete : RunAction.Leave;
        if (task == TaskTarget.Current) return has ? RunAction.Delete : RunAction.Leave;
        if (task is TaskTarget.OtherExisting or TaskTarget.Unknown) return RunAction.Leave;
        if (!has) return RunAction.SetCurrent;
        return isOurs ? RunAction.Leave : RunAction.SetCurrent;
    }
}

/// <summary>
/// 跨版本隔离的逐安装自启状态（autostart.state）：放在旧版（v5.2.0）看不到的独立文件名里，
/// 每行记一条 on|路径 或 off|路径，绝不主动写入或删除旧版共享的 autostart.off。
/// · 若当前安装已在 autostart.state 里有明确记录（on/off），直接按该记录判断（不再受旧版 autostart.off 影响）；
/// · 若尚未记录而旧版 autostart.off 存在（归属不明）：已有有效 Run/Task 的安装记为 on；没有活动自启的迁移为 off，且原封保留 autostart.off 给仍在使用的旧版安装。
/// </summary>
public enum PerInstallAutostartFlag { Unset, Disabled, Enabled }

public static class AutostartOffPolicy
{
    public const string StateFileName = SetupInfo.AutostartStateFileName;
    public const string LegacyOffFileName = SetupInfo.LegacyAutostartOffFileName;

    public static string? NormalizeKey(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        try { return Path.GetFullPath(exePath.Trim()).TrimEnd('\\', '/'); }
        catch { return null; }
    }

    public static List<(bool Enabled, string ExePath)> ParseStateFile(string? content)
    {
        var entries = new List<(bool Enabled, string ExePath)>();
        if (content is null) return entries;
        foreach (var raw in content.Replace("\r\n", "\n").Split('\n'))
        {
            var t = raw.Trim();
            if (t.Length == 0) continue;
            bool on;
            string path;
            if (t.StartsWith("off|", StringComparison.OrdinalIgnoreCase))
            {
                on = false;
                path = t[4..].Trim();
            }
            else if (t.StartsWith("on|", StringComparison.OrdinalIgnoreCase))
            {
                on = true;
                path = t[3..].Trim();
            }
            else
            {
                on = false;
                path = t;
            }
            if (path.Length == 0) continue;
            var idx = entries.FindIndex(x => AutostartPolicy.SamePath(x.ExePath, path));
            if (idx >= 0) entries[idx] = (on, NormalizeKey(path) ?? path);
            else entries.Add((on, NormalizeKey(path) ?? path));
        }
        return entries;
    }

    public static (bool IsLegacyEmpty, List<string> Entries) ParseLegacyOffFile(string? content)
    {
        if (content is null) return (false, []);
        var entries = new List<string>();
        foreach (var raw in content.Replace("\r\n", "\n").Split('\n'))
        {
            var t = raw.Trim();
            if (t.Length == 0) continue;
            if (!entries.Any(e => AutostartPolicy.SamePath(e, t)))
                entries.Add(t);
        }
        return entries.Count == 0 ? (true, entries) : (false, entries);
    }

    public static PerInstallAutostartFlag StateFor(string? stateContent, string currentExe)
    {
        var entries = ParseStateFile(stateContent);
        var idx = entries.FindIndex(x => AutostartPolicy.SamePath(x.ExePath, currentExe));
        if (idx < 0) return PerInstallAutostartFlag.Unset;
        return entries[idx].Enabled ? PerInstallAutostartFlag.Enabled : PerInstallAutostartFlag.Disabled;
    }

    public static (bool Disabled, bool ShouldPersistState, string? NewStateContent) EvaluateForCurrent(
        string? stateContent,
        bool legacyOffExists,
        string? legacyOffContent,
        string currentExe,
        bool hasActiveCurrentAutostart)
    {
        var explicitFlag = StateFor(stateContent, currentExe);
        if (explicitFlag == PerInstallAutostartFlag.Disabled) return (true, false, null);
        if (explicitFlag == PerInstallAutostartFlag.Enabled) return (false, false, null);

        if (!legacyOffExists) return (false, false, null);

        var (isLegacyEmpty, legacyEntries) = ParseLegacyOffFile(legacyOffContent);
        if (!isLegacyEmpty)
        {
            // 若是 1009258 过渡期写入了明确路径列表的 autostart.off：只对命中的路径按禁用迁移，其他路径记为不禁用
            var listedOff = legacyEntries.Any(p => AutostartPolicy.SamePath(p, currentExe));
            return (listedOff, true, SetEntry(stateContent, currentExe, enabled: !listedOff));
        }

        // 旧版 v5.2.0 写入的空 autostart.off（归属不明）：已有活动自启的当前安装记为 on，无活动自启的迁移为 off；一律原封保留 autostart.off 给仍在使用的旧版安装
        var keepEnabled = hasActiveCurrentAutostart;
        return (!keepEnabled, true, SetEntry(stateContent, currentExe, enabled: keepEnabled));
    }

    public static string SetEntry(string? existingStateContent, string currentExe, bool enabled)
    {
        var entries = ParseStateFile(existingStateContent);
        var key = NormalizeKey(currentExe) ?? currentExe.Trim();
        var idx = entries.FindIndex(x => AutostartPolicy.SamePath(x.ExePath, key));
        if (idx >= 0) entries[idx] = (enabled, key);
        else entries.Add((enabled, key));
        return string.Join("\n", entries.Select(e => (e.Enabled ? "on|" : "off|") + e.ExePath)) + "\n";
    }

    public static (string? Content, bool DeleteFile) RemoveEntry(string? existingStateContent, string currentExe)
    {
        if (existingStateContent is null) return (null, false);
        var remaining = ParseStateFile(existingStateContent)
            .Where(e => !AutostartPolicy.SamePath(e.ExePath, currentExe))
            .ToList();
        return remaining.Count == 0
            ? (null, true)
            : (string.Join("\n", remaining.Select(e => (e.Enabled ? "on|" : "off|") + e.ExePath)) + "\n", false);
    }

    // 保留旧方法签名以便最小兼容：全部转接到 autostart.state / legacy 解析语义
    public static (bool IsLegacyEmpty, List<string> Entries) Parse(string? content) => ParseLegacyOffFile(content);
    public static bool IsDisabledFor(string? stateContent, string currentExe, bool hasActiveCurrentAutostart) =>
        StateFor(stateContent, currentExe) == PerInstallAutostartFlag.Disabled;
    public static string AddEntry(string? existingContent, string currentExe) => SetEntry(existingContent, currentExe, enabled: false);
}