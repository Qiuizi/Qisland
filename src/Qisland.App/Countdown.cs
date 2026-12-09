using System.Globalization;
using Qisland.Core;
using System.IO;
using System.Windows.Threading;

namespace Qisland.App;

public sealed record CountdownItem(DateTime At, string Name, string Short)
{
    public int Days => (At.Date - DateTime.Today).Days;
    public string Left => Days switch { <= 0 => "今天", 1 => "明天", 2 => "后天", _ => $"{Days} 天" };
}

/// <summary>
/// 倒计时存在 %APPDATA%\Qisland\countdown.txt，一行一个：
///   2026-11-21 六级口语 | 口语
/// 日期后面可以带时间（2026-12-12 09:00），竖线后面是收起时显示的简称（可省略）。过期的自动不显示。
/// </summary>
public sealed class Countdowns : IDisposable
{
    public static string PathName => Path.Combine(App.DataDir, "countdown.txt");
    private readonly FileSystemWatcher _watcher;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(400) };
    public IReadOnlyList<CountdownItem> Items { get; private set; } = [];
    public event Action? Changed;

    public Countdowns()
    {
        if (!File.Exists(PathName))
            File.WriteAllText(PathName,
                "# 倒计时：一行一个「日期 [时间] 名称 | 简称」，# 开头是注释，过期的自动隐藏\n" +
                "2026-11-21 六级口语 | 口语\n" +
                "2026-12-12 09:00 六级笔试 | 六级\n");
        _watcher = new FileSystemWatcher(App.DataDir, "countdown.txt") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName, EnableRaisingEvents = true };
        _watcher.Changed += (_, _) => _debounce.Dispatcher.BeginInvoke(Kick);
        _watcher.Created += (_, _) => _debounce.Dispatcher.BeginInvoke(Kick);
        _debounce.Tick += (_, _) => { _debounce.Stop(); Load(); };
        Load();
    }

    private void Kick() { _debounce.Stop(); _debounce.Start(); }

    /// <summary>每天零点过后调用一次，让过期的条目消失。</summary>
    public void Refresh() => Load();

    private void Load()
    {
        try
        {
            var list = new List<CountdownItem>();
            foreach (var raw in File.ReadAllLines(PathName))
            {
                var l = raw.Trim();
                if (l.Length < 10 || l.StartsWith('#')) continue;
                var parts = l.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (!DateTime.TryParseExact(parts[0], ["yyyy-MM-dd", "yyyy-M-d", "yyyy/M/d"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
                var rest = l[parts[0].Length..].Trim();
                if (parts.Length > 1 && TimeSpan.TryParseExact(parts[1], ["h\\:mm", "hh\\:mm"], CultureInfo.InvariantCulture, out var t))
                {
                    at += t;
                    rest = rest[parts[1].Length..].Trim();
                }
                if (rest.Length == 0) continue;
                var bar = rest.IndexOf('|');
                var name = (bar >= 0 ? rest[..bar] : rest).Trim();
                var shortName = bar >= 0 ? rest[(bar + 1)..].Trim() : (name.Length > 4 ? name[^4..] : name);
                if (at.Date < DateTime.Today) continue;
                list.Add(new CountdownItem(at, name, shortName));
            }
            Items = list.OrderBy(i => i.At).ToList();
            Changed?.Invoke();
        }
        catch (IOException) { Kick(); }
        catch (Exception ex) { App.Log("倒计时: " + ex.Message); }
    }

    public void Dispose() => _watcher.Dispose();
}

internal readonly record struct AutostartChangeResult(
    bool Ok,
    bool Enabled,
    bool TaskActive,
    bool RunActive,
    bool UacCancelled,
    string Message);

internal interface IAutostartEnv
{
    string ExePath { get; }
    string UserName { get; }
    string StatePath { get; }
    string LegacyOffFlagPath { get; }
    string TaskXmlTempPath { get; }
    bool FileExists(string path);
    string? ReadFile(string path);
    void WriteFile(string path, string content);
    void WriteUnicodeBomFile(string path, string content);
    void DeleteFile(string path);
    string? ReadRunValue();
    void WriteRunValue(string value);
    void DeleteRunValue();
    (int ExitCode, string Output) QueryTaskXml(string taskName);
    bool TaskExists(string taskName);
    void RunElevatedSchtasks(string args);
    (bool Launched, int ExitCode) RunElevatedSchtasksWithResult(string args)
    {
        RunElevatedSchtasks(args);
        return (true, 0);
    }
    void Log(string msg);
}

internal sealed class WindowsAutostartEnv : IAutostartEnv
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "Qisland";

    public string ExePath => Environment.ProcessPath!;
    public string UserName => System.Security.Principal.WindowsIdentity.GetCurrent().Name;
    public string StatePath => Path.Combine(App.DataDir, AutostartOffPolicy.StateFileName);
    public string LegacyOffFlagPath => Path.Combine(App.DataDir, AutostartOffPolicy.LegacyOffFileName);
    public string TaskXmlTempPath => Path.Combine(App.DataDir, "autostart-task.xml");
    public bool FileExists(string path) => File.Exists(path);
    public string? ReadFile(string path) { try { return File.Exists(path) ? File.ReadAllText(path, System.Text.Encoding.UTF8) : null; } catch { return null; } }
    public void WriteFile(string path, string content) => File.WriteAllText(path, content, new System.Text.UTF8Encoding(false));
    public void WriteUnicodeBomFile(string path, string content) => File.WriteAllText(path, content, new System.Text.UnicodeEncoding(false, true));
    public void DeleteFile(string path) => File.Delete(path);

    public string? ReadRunValue()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(Name) as string;
        }
        catch { return null; }
    }

    public void WriteRunValue(string value)
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
        k.SetValue(Name, value);
    }

    public void DeleteRunValue()
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
        k.DeleteValue(Name, false);
    }

    public (int ExitCode, string Output) QueryTaskXml(string taskName)
    {
        var o = Schtasks($"/query /tn \\{taskName} /xml", out var code);
        return (code, o);
    }

    public bool TaskExists(string taskName)
    {
        Schtasks($"/query /tn \\{taskName}", out var c);
        return c == 0;
    }

    public void RunElevatedSchtasks(string args) => _ = RunElevatedSchtasksWithResult(args);

    public (bool Launched, int ExitCode) RunElevatedSchtasksWithResult(string args)
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("schtasks.exe", args)
            { UseShellExecute = true, Verb = "runas", WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden });
            if (p == null) return (false, -1);
            if (!p.WaitForExit(30000)) return (true, -1);
            return (true, p.ExitCode);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Log("自启 UAC: 用户取消了提权");
            return (false, 1223);
        }
        catch (Exception ex) { Log("自启 UAC: " + ex.Message); return (false, -1); }
    }

    public void Log(string msg) => App.Log(msg);

    private static string Schtasks(string args, out int code)
    {
        code = -1;
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("schtasks.exe", args)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
            if (p == null) return "";
            var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(5000); code = p.ExitCode; return o;
        }
        catch { return ""; }
    }
}

internal sealed class AutostartService(IAutostartEnv env)
{
    private const string TaskName = "Qisland";

    public bool Enabled => (TaskOk() || RunOk()) && !IsExplicitlyDisabledForCurrent();

    internal TaskTarget ClassifyCurrentTask()
    {
        var (code, xml) = env.QueryTaskXml(TaskName);
        if (code == 0) return AutostartPolicy.ClassifyTask(xml, env.ExePath, env.FileExists);
        return env.TaskExists(TaskName) ? TaskTarget.Unknown : TaskTarget.None;
    }

    public bool TaskOk() => ClassifyCurrentTask() == TaskTarget.Current;

    public bool CanUpgradeToTask() => ClassifyCurrentTask() is TaskTarget.None or TaskTarget.OtherMissing;

    public bool RunOk()
    {
        var val = env.ReadRunValue();
        return AutostartPolicy.SamePath(AutostartPolicy.ExePathOf(val), env.ExePath);
    }

    internal bool IsExplicitlyDisabledForCurrent()
    {
        var stateContent = env.ReadFile(env.StatePath);
        var perInstall = AutostartOffPolicy.StateFor(stateContent, env.ExePath);
        if (perInstall == PerInstallAutostartFlag.Disabled)
            return true;
        if (perInstall == PerInstallAutostartFlag.Enabled)
            return false;
        if (env.FileExists(env.LegacyOffFlagPath))
        {
            var (_, legacyEntries) = AutostartOffPolicy.ParseLegacyOffFile(env.ReadFile(env.LegacyOffFlagPath));
            if (legacyEntries.Any(p => AutostartPolicy.SamePath(p, env.ExePath)))
                return true;
        }
        return false;
    }

    internal bool SetRun(bool on)
    {
        try
        {
            var cur = env.ReadRunValue();
            var curExe = AutostartPolicy.ExePathOf(cur);
            if (on)
            {
                if (!string.IsNullOrWhiteSpace(cur))
                {
                    if (curExe is null || !string.Equals(Path.GetFileName(curExe), "Qisland.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        env.Log("自启 Run 键: 已有非 Qisland 或无法识别的项，保留现状");
                        return false;
                    }
                    if (!AutostartPolicy.SamePath(curExe, env.ExePath) && env.FileExists(curExe))
                    {
                        env.Log($"自启 Run 键: 属于另一个有效安装 ({curExe})，保留现状");
                        return false;
                    }
                }
                env.WriteRunValue($"\"{env.ExePath}\" --autostart");
                return RunOk();
            }

            if (string.IsNullOrWhiteSpace(cur)) return true;
            if (!AutostartPolicy.SamePath(curExe, env.ExePath))
            {
                env.Log($"自启 Run 键: 指向其他位置 ({curExe ?? "无法解析"})，保留现状");
                return false;
            }
            env.DeleteRunValue();
            return !RunOk();
        }
        catch (Exception ex) { env.Log("自启 Run 键: " + ex.Message); return false; }
    }

    private bool TryMarkStateForCurrent(bool enabled)
    {
        try
        {
            var cur = env.ReadFile(env.StatePath);
            var next = AutostartOffPolicy.SetEntry(cur, env.ExePath, enabled);
            env.WriteFile(env.StatePath, next);
            return true;
        }
        catch (Exception ex)
        {
            env.Log("自启状态文件写入失败: " + ex.Message);
            return false;
        }
    }

    public AutostartChangeResult Set(bool on)
    {
        if (on)
        {
            var hadTaskBefore = TaskOk();
            var hadRunBefore = RunOk();
            var (taskCreated, uacCancelled) = CreateTaskWithStatus();
            if (taskCreated)
            {
                if (!TryMarkStateForCurrent(enabled: true) || IsExplicitlyDisabledForCurrent())
                {
                    if (!hadTaskBefore && TaskOk())
                        _ = env.RunElevatedSchtasksWithResult($"/delete /tn \\{TaskName} /f");
                    var taskNow = TaskOk();
                    var runNow = RunOk();
                    var activeNow = (taskNow || runNow) && !IsExplicitlyDisabledForCurrent();
                    var errMsg = taskNow
                        ? "无法保存开机自启状态，计划任务仍保留"
                        : "无法保存开机自启状态，已取消本次开启";
                    env.Log("自启开启失败: " + errMsg);
                    return new(false, Enabled: activeNow, TaskActive: taskNow, RunActive: runNow, UacCancelled: false, errMsg);
                }
                _ = SetRun(false);
                env.Log("自启：已改为登录计划任务");
                return new(true, Enabled: true, TaskActive: true, RunActive: RunOk(), UacCancelled: false, "已开启开机自启（登录计划任务）");
            }

            var runOk = SetRun(true);
            if (runOk)
            {
                if (!TryMarkStateForCurrent(enabled: true) || IsExplicitlyDisabledForCurrent())
                {
                    if (!hadRunBefore && RunOk())
                        _ = SetRun(false);
                    var taskNow = TaskOk();
                    var runNow = RunOk();
                    var activeNow = (taskNow || runNow) && !IsExplicitlyDisabledForCurrent();
                    var errMsg = runNow
                        ? "无法保存开机自启状态，Run 启动项仍保留"
                        : "无法保存开机自启状态，已取消本次开启";
                    env.Log("自启开启失败: " + errMsg);
                    return new(false, Enabled: activeNow, TaskActive: taskNow, RunActive: runNow, UacCancelled: uacCancelled, errMsg);
                }
                return new(true, Enabled: true, TaskActive: false, RunActive: true, UacCancelled: uacCancelled,
                    uacCancelled ? "已取消提权，已改为 Run 项开机自启" : "已开启开机自启（Run 项）");
            }

            var stillEnabled = Enabled;
            return new(false, Enabled: stillEnabled, TaskActive: TaskOk(), RunActive: RunOk(), UacCancelled: uacCancelled,
                uacCancelled ? "已取消提权且无法写入 Run 启动项" : "无法开启开机自启");
        }
        else
        {
            var hadTask = TaskOk();
            var uacCancelled = false;
            if (hadTask)
            {
                var (launched, exitCode) = env.RunElevatedSchtasksWithResult($"/delete /tn \\{TaskName} /f");
                uacCancelled = !launched && exitCode == 1223;
                if (TaskOk())
                {
                    var stillEnabled = Enabled;
                    var msg = uacCancelled
                        ? "已取消提权，登录计划任务仍保留"
                        : "无法删除登录计划任务";
                    env.Log("自启关闭失败: " + msg);
                    return new(false, Enabled: stillEnabled, TaskActive: true, RunActive: RunOk(), UacCancelled: uacCancelled, msg);
                }
            }

            if (RunOk())
            {
                if (!SetRun(false) || RunOk())
                {
                    const string msg = "无法移除 Run 自启项";
                    env.Log("自启关闭失败: " + msg);
                    return new(false, Enabled, TaskActive: TaskOk(), RunActive: true, UacCancelled: false, msg);
                }
            }

            var saved = TryMarkStateForCurrent(enabled: false);
            if (!saved)
                return new(false, Enabled: false, TaskActive: false, RunActive: false, UacCancelled: false, "已清理启动项，但无法保存关闭状态");

            env.Log("自启：已关闭");
            return new(true, Enabled: false, TaskActive: false, RunActive: false, UacCancelled: false, "已关闭开机自启");
        }
    }

    public void EnsureDefault()
    {
        try
        {
            var task = ClassifyCurrentTask();
            var run = env.ReadRunValue();
            var hasActive = task == TaskTarget.Current || AutostartPolicy.SamePath(AutostartPolicy.ExePathOf(run), env.ExePath);
            var stateContent = env.ReadFile(env.StatePath);
            var legacyExists = env.FileExists(env.LegacyOffFlagPath);
            var legacyContent = legacyExists ? env.ReadFile(env.LegacyOffFlagPath) : null;
            var (offForCurrent, shouldPersist, newState) = AutostartOffPolicy.EvaluateForCurrent(
                stateContent, legacyExists, legacyContent, env.ExePath, hasActive);
            if (shouldPersist && newState != null)
            {
                try
                {
                    env.WriteFile(env.StatePath, newState);
                    env.Log("自启：已把旧版全局标记按当前安装归属迁移到 autostart.state（保留旧版 autostart.off）");
                }
                catch { }
            }
            switch (AutostartPolicy.DecideRun(offForCurrent, task, run, env.ExePath, env.FileExists))
            {
                case RunAction.Delete:
                    env.DeleteRunValue();
                    env.Log($"自启：清掉了重复 / 过期的 Run 项（原来指向 {AutostartPolicy.ExePathOf(run)}；计划任务：{task}，当前自启{(offForCurrent ? "已关" : "开着")}）");
                    break;
                case RunAction.SetCurrent:
                    env.WriteRunValue($"\"{env.ExePath}\" --autostart");
                    env.Log($"自启：Run 项改为当前程序（原来：{(run is null ? "没有" : AutostartPolicy.ExePathOf(run))}；计划任务：{task}）");
                    break;
            }
            if (task == TaskTarget.OtherMissing) env.Log("自启：计划任务指向的程序已经不存在，登录时拉不起来；在托盘里重新打开一次「开机自启」可以改成当前位置");
        }
        catch (Exception ex) { env.Log("自启检查: " + ex.Message); }
    }

    internal bool CreateTask() => CreateTaskWithStatus().Created;

    private (bool Created, bool UacCancelled) CreateTaskWithStatus()
    {
        var currentTask = ClassifyCurrentTask();
        if (currentTask is TaskTarget.OtherExisting or TaskTarget.Unknown)
        {
            env.Log($"自启计划任务: 已有其他有效或未知归属任务 ({currentTask})，保留现状");
            return (false, false);
        }

        var user = env.UserName;
        var esc = System.Security.SecurityElement.Escape;
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Qisland 灵动岛：登录时启动</Description></RegistrationInfo>
              <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{esc(user)}</UserId></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{esc(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>4</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{esc(env.ExePath)}</Command><Arguments>--autostart</Arguments><WorkingDirectory>{esc(Path.GetDirectoryName(env.ExePath)!)}</WorkingDirectory></Exec></Actions>
            </Task>
            """;
        var file = env.TaskXmlTempPath;
        var uacCancelled = false;
        try
        {
            env.WriteUnicodeBomFile(file, xml);
            var (launched, exitCode) = env.RunElevatedSchtasksWithResult($"/create /tn \\{TaskName} /xml \"{file}\" /f");
            uacCancelled = !launched && exitCode == 1223;
        }
        catch (Exception ex) { env.Log("自启计划任务: " + ex.Message); }
        finally { try { env.DeleteFile(file); } catch { } }
        return (TaskOk(), uacCancelled);
    }
}

/// <summary>开机自启（HKCU\...\Run）+ 崩溃后自动拉起。</summary>
public static class Autostart
{
    private static readonly AutostartService Default = new(new WindowsAutostartEnv());
    internal static bool RunOk() => Default.RunOk();

    /// <summary>
    /// 两种方式：
    /// 1. 计划任务（登录触发，不排队）——Run 键里的程序是串行启动的，每个最多等 30 秒，
    ///    排在后面会晚好几分钟才出来；计划任务登录即并行启动。创建它要一次 UAC。
    /// 2. Run 键——不需要管理员，作为兜底（用户拒绝 UAC 时）。
    /// 两个都在也没关系，单实例互斥锁会让第二个直接退出。
    /// </summary>
    public static bool Enabled => Default.Enabled;

    public static bool TaskOk() => Default.TaskOk();

    public static bool CanUpgradeToTask() => Default.CanUpgradeToTask();

    internal static bool IsExplicitlyDisabledForCurrent() => Default.IsExplicitlyDisabledForCurrent();

    internal static AutostartChangeResult Set(bool on) => Default.Set(on);

    /// <summary>
    /// 默认打开；用户在托盘里关掉过就尊重他的选择。启动时从不弹 UAC，只在托盘里切换时弹。
    /// 计划任务 \Qisland 和 Run 键里的 Qisland 项只留一个：只处理属于当前安装或已失效的路径，绝不干扰其他有效安装。
    /// </summary>
    public static void EnsureDefault() => Default.EnsureDefault();

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int RegisterApplicationRestart(string args, int flags);

    private static int _restarting;

    /// <summary>
    /// 两层兜底：未处理异常时自己拉起一个新进程再退出；
    /// 真的卡死或被系统判定崩溃时，Windows 错误报告会按 RegisterApplicationRestart 重启（需运行满 60 秒）。
    /// </summary>
    public static void InstallCrashRestart()
    {
        try { RegisterApplicationRestart("--restarted", 0); } catch { }
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            App.Crashing = true;
            App.Log("崩溃，自动重启: " + e.ExceptionObject);
            CrashDumps.TryWrite("unhandled");   // 先留转储（只存本机），再拉起新进程
            RestartSelf();
        };
    }

    public static void RestartSelf()
    {
        if (Interlocked.Exchange(ref _restarting, 1) == 1) return;
        // 防止启动即崩溃的死循环：60 秒内已经重启过一次就不再拉起
        var stamp = Path.Combine(App.DataDir, "restart.stamp");
        try
        {
            if (File.Exists(stamp) && DateTime.Now - File.GetLastWriteTime(stamp) < TimeSpan.FromSeconds(60)) { App.Log("60 秒内重复崩溃，不再自动重启"); return; }
            File.WriteAllText(stamp, DateTime.Now.ToString("O"));
        }
        catch { }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--restarted") { UseShellExecute = false }); }
        catch { }
    }
}
