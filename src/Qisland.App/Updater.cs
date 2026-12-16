using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Qisland.Core;
using ActivityKind = Qisland.Core.ActivityKind;

namespace Qisland.App;

/// <summary>
/// 从 GitHub Releases 自动更新。原理很朴素：
/// 查 releases 列表 → 找比自己新的版本 → 岛上提示 → 点一下下载 zip → 解压到临时目录
/// → 写一个小脚本：等本进程退出、把新文件盖到程序目录、再启动 → 自己退出。
/// 不需要安装器，也不需要管理员权限（程序目录要可写）。
/// 未登录的 GitHub API 每小时 60 次，这里 6 小时查一次，足够。
/// </summary>
public sealed class Updater
{
    public const string Repo = "Qiuizi/Qisland";
    private const string Id = "update";
    internal const string MinSafeSetupVersion = "5.2.1";
    internal const long MaxDownloadBytes = 256L * 1024 * 1024;
    internal const int MaxExtractEntries = 1024;
    internal const long MaxExtractEntryBytes = 128L * 1024 * 1024;
    internal const long MaxExtractTotalBytes = 512L * 1024 * 1024;

    internal readonly record struct SetupInstallStatus(bool IsSetupInstall, string? UninstallerVersion);

    internal enum SetupHealthState
    {
        Portable,
        Healthy,
        MissingUninstallerExe,
        MissingUninstallerDat,
        EntrypointMismatch,
        LegacyUninstaller,
        UnverifiedRecord,
    }

    internal readonly record struct SetupInstallInspection(
        bool IsSetupInstall,
        string? UninstallerVersion,
        SetupHealthState State,
        string Detail);

    private sealed record SetupHandoffRecord(
        string Tag,
        string TargetVersion,
        string PreviousVersion,
        string ResultFile,
        DateTimeOffset StartedUtc,
        string AttemptId = "",
        string AppDir = "",
        int SetupPid = 0,
        bool IsRepairSetup = false);

    private readonly ActivityStore _store;
    private readonly HttpClient _http;
    private readonly HttpClient _dl;
    private readonly Action _quit;
    private readonly string _appDir;
    private readonly string _dataDir;
    private readonly string _currentVersion;
    private readonly bool _selfContained;
    private readonly string _releasesApiUrl;
    private readonly string[] _mirrors;
    private readonly Func<string, bool> _isAppDirWritable;
    private readonly Action<string> _openUrl;
    private readonly Func<int, string, string, string, string, string, string, string, string, Process> _startUpdater;
    private readonly Func<string, string, string, string, Process> _startSetupAttempt;
    private readonly Func<string, SetupInstallStatus> _detectSetupInstall;
    private readonly Action<Action> _dispatch;
    private readonly TimeSpan _handoffTimeout;
    private readonly Func<int, DateTimeOffset, bool> _isProcessAlive;
    private readonly object _checkLock = new();
    private CancellationTokenSource? _autoCheckCts;
    private long _checkEpoch;
    private int _manualChecking;
    private Release? _found;
    private Release? _retryCandidate;
    private bool _busy;

    public static string Current { get; } = ReadVersion();

    /// <summary>自带 .NET 运行时的安装（程序目录里有 hostfxr.dll）：更新时只用自带运行时的包。</summary>
    public static bool SelfContained { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "hostfxr.dll"));

    public Updater(ActivityStore store, HttpClient http, Action quit)
        : this(store, http, quit, null, null, null, null, null, null, null, null, null, null, null, null, null) { }

    internal Updater(
        ActivityStore store,
        HttpClient http,
        Action quit,
        HttpClient? dlHttp = null,
        string? appDir = null,
        string? dataDir = null,
        string? currentVersion = null,
        bool? selfContained = null,
        string? releasesApiUrl = null,
        string[]? mirrors = null,
        Func<string, bool>? isAppDirWritable = null,
        Action<string>? openUrl = null,
        Func<int, string, string, string, string, string, string, string, string, Process>? startUpdater = null,
        Action<Action>? dispatch = null,
        Func<string, SetupInstallStatus>? detectSetupInstall = null,
        Func<string, string, Process>? startSetup = null,
        Func<string, string, string, string, Process>? startSetupAttempt = null,
        TimeSpan? handoffTimeout = null,
        Func<int, bool>? isProcessAlive = null)
    {
        _store = store;
        _http = http;
        _dl = dlHttp ?? Dl;
        _quit = quit;
        _appDir = (appDir ?? AppContext.BaseDirectory).TrimEnd('\\', '/');
        _dataDir = dataDir ?? App.DataDir;
        _currentVersion = currentVersion ?? Current;
        _selfContained = selfContained ?? SelfContained;
        _releasesApiUrl = releasesApiUrl ?? $"https://api.github.com/repos/{Repo}/releases?per_page=15";
        _mirrors = mirrors ?? Mirrors;
        _isAppDirWritable = isAppDirWritable ?? AppDirWritable;
        _openUrl = openUrl ?? (url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose());
        _startUpdater = startUpdater ?? ((pid, from, targetAppDir, backupDir, resultFile, targetVer, manifestFile, readyFile, updateId) =>
            UpdateScript.Start(pid, from, targetAppDir, backupDir, resultFile, targetVer,
                manifestFile: manifestFile, readyFile: readyFile, updateId: updateId));
        _startSetupAttempt = startSetupAttempt ?? ((exe, dir, attemptId, ackPath) =>
            startSetup != null ? startSetup(exe, dir) : StartSetupInstaller(exe, dir, attemptId, ackPath));
        _detectSetupInstall = detectSetupInstall ?? DetectSetupInstall;
        _dispatch = dispatch ?? DefaultDispatch;
        _handoffTimeout = handoffTimeout ?? TimeSpan.FromSeconds(15);
        _isProcessAlive = isProcessAlive is null ? DefaultIsProcessAlive : (pid, _) => isProcessAlive(pid);
    }

    internal event Action? StateChanged;
    internal string? LastPendingOutcomeState { get; private set; }
    internal Task? PendingSetupMonitor { get; private set; }

    private static bool DefaultIsProcessAlive(int pid, DateTimeOffset startedUtc)
    {
        if (pid <= 0) return false;
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited && p.StartTime.ToUniversalTime() >= startedUtc.UtcDateTime;
        }
        catch { return false; }
    }

    internal static string SetupAckPath(string tempDir, string attemptId) => Path.Combine(tempDir, $"setup-handoff-{attemptId}.ack");
    internal static string UpdaterAckPath(string tempDir, string updateId) => Path.Combine(tempDir, $"handoff-{updateId}.ack");

    private static Process StartSetupInstaller(string setupExePath, string targetAppDir, string attemptId, string ackPath)
    {
        var resultFile = Path.Combine(UpdateTempFor(targetAppDir), "setup-result.txt");
        return Process.Start(new ProcessStartInfo(setupExePath,
            $"/SP- /SILENT /NORESTART /CLOSEAPPLICATIONS /SUPPRESSMSGBOXES /DIR=\"{targetAppDir}\" /QISLAND_RELAUNCH=1 /QISLAND_KEEP_AUTOSTART=1 /QISLAND_ATTEMPT={attemptId} /QISLAND_HANDOFF_ACK=\"{ackPath}\" /QISLAND_SETUP_RESULT=\"{resultFile}\"")
        { UseShellExecute = true })!;
    }

    private static bool HasSilentUninstallArg(string? cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd)) return false;
        var exe = AutostartPolicy.ExePathOf(cmd);
        if (exe == null) return false;
        var s = cmd.Trim();
        string rest;
        if (s.StartsWith('"'))
        {
            var end = s.IndexOf('"', 1);
            if (end <= 1) return false;
            rest = s[(end + 1)..];
        }
        else
        {
            var idx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return false;
            rest = s[(idx + 4)..];
        }
        var tokens = rest.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        return tokens.Any(t =>
            t.Equals("/SILENT", StringComparison.OrdinalIgnoreCase)
            || t.Equals("/VERYSILENT", StringComparison.OrdinalIgnoreCase)
            || t.Equals("-SILENT", StringComparison.OrdinalIgnoreCase)
            || t.Equals("-VERYSILENT", StringComparison.OrdinalIgnoreCase));
    }

    internal static SetupInstallInspection InspectSetupInstallState(
        bool uninsExeExists,
        bool uninsDatExists,
        string? installLocation,
        string? uninstallString,
        string? quietUninstallString,
        string? uninstallerVersion,
        string? uninstallerDir,
        string? uninstallerClean,
        string appDir)
    {
        var uninsExeFromReg = AutostartPolicy.ExePathOf(uninstallString);
        var uninsDir = uninsExeFromReg is { } u ? Path.GetDirectoryName(u) : null;
        var uninsName = uninsExeFromReg is { } ux ? Path.GetFileName(ux) : null;
        var quietExeFromReg = AutostartPolicy.ExePathOf(quietUninstallString);
        var quietDir = quietExeFromReg is { } q ? Path.GetDirectoryName(q) : null;
        var quietName = quietExeFromReg is { } qx ? Path.GetFileName(qx) : null;

        var regPointsHere = SetupInfo.SameDir(installLocation, appDir)
            || SetupInfo.SameDir(uninsDir, appDir)
            || SetupInfo.SameDir(quietDir, appDir)
            || SetupInfo.SameDir(uninstallerDir, appDir);
        if (!regPointsHere)
            return new(false, null, SetupHealthState.Portable, "便携版或注册项属于其他安装目录");

        if (!string.IsNullOrWhiteSpace(installLocation) && !SetupInfo.SameDir(installLocation, appDir))
            return new(true, null, SetupHealthState.EntrypointMismatch, "InstallLocation 与当前目录不一致");

        var normalMatches = SetupInfo.SameDir(uninsDir, appDir) && SetupInfo.IsUninstallerFileName(uninsName);
        if (!normalMatches)
            return new(true, null, SetupHealthState.EntrypointMismatch, "普通卸载入口缺失或未指向当前目录有效卸载器");

        if (!uninsExeExists)
            return new(true, null, SetupHealthState.MissingUninstallerExe, "卸载程序文件缺失（" + uninsName + "）");
        if (!uninsDatExists)
            return new(true, null, SetupHealthState.MissingUninstallerDat, "卸载日志缺失（" + Path.ChangeExtension(uninsName, ".dat") + "）");

        var quietMatches = quietExeFromReg != null
            && SetupInfo.SameDir(quietDir, appDir)
            && SetupInfo.IsUninstallerFileName(quietName)
            && AutostartPolicy.SamePath(uninsExeFromReg, quietExeFromReg)
            && HasSilentUninstallArg(quietUninstallString);
        if (!quietMatches)
            return new(true, null, SetupHealthState.EntrypointMismatch, "静默卸载入口缺失、未指向同一卸载器或缺少静默参数");

        if (!string.Equals(uninstallerClean?.Trim(), "1", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(uninstallerVersion)
            || !SetupInfo.SameDir(uninstallerDir, appDir))
            return new(true, null, SetupHealthState.UnverifiedRecord, "尚未完成新版卸载器与日志核验");

        var ver = uninstallerVersion.Trim();
        if (SemVer.Compare(ver, MinSafeSetupVersion) < 0)
            return new(true, ver, SetupHealthState.LegacyUninstaller, $"当前仍是旧版卸载器 v{ver}");

        return new(true, ver, SetupHealthState.Healthy, $"卸载器正常（v{ver}）");
    }

    internal static SetupInstallStatus EvaluateSetupInstall(
        bool uninsExeExists,
        bool uninsDatExists,
        string? installLocation,
        string? uninstallString,
        string? quietUninstallString,
        string? uninstallerVersion,
        string? uninstallerDir,
        string? uninstallerClean,
        string appDir)
    {
        var d = InspectSetupInstallState(uninsExeExists, uninsDatExists, installLocation, uninstallString, quietUninstallString,
            uninstallerVersion, uninstallerDir, uninstallerClean, appDir);
        var verifiedVer = d.State is SetupHealthState.Healthy or SetupHealthState.LegacyUninstaller
            ? d.UninstallerVersion
            : null;
        return new(d.IsSetupInstall, verifiedVer);
    }

    internal static SetupInstallInspection InspectSetupInstall(string appDir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(appDir)) return new(false, null, SetupHealthState.Portable, "目录无效");
            foreach (var root in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            {
                using var k = root.OpenSubKey(SetupInfo.UninstallKey);
                if (k == null) continue;
                var installLoc = k.GetValue("InstallLocation") as string ?? k.GetValue("Inno Setup: App Path") as string;
                var uninsStr = k.GetValue("UninstallString") as string;
                var quietUninsStr = k.GetValue("QuietUninstallString") as string;
                var uninstallerVer = k.GetValue(SetupInfo.UninstallerVersionValue) as string;
                var uninstallerDir = k.GetValue(SetupInfo.UninstallerDirValue) as string;
                var uninstallerClean = k.GetValue(SetupInfo.UninstallerLogCleanValue) as string;

                var regExe = AutostartPolicy.ExePathOf(uninsStr);
                bool uninsExeExists = false;
                bool uninsDatExists = false;
                if (regExe != null
                    && SetupInfo.SameDir(Path.GetDirectoryName(regExe), appDir)
                    && SetupInfo.IsUninstallerFileName(Path.GetFileName(regExe)))
                {
                    uninsExeExists = File.Exists(regExe);
                    var datPath = SetupInfo.UninstallerDatPath(regExe);
                    uninsDatExists = datPath != null && File.Exists(datPath);
                }

                var st = InspectSetupInstallState(uninsExeExists, uninsDatExists, installLoc, uninsStr, quietUninsStr,
                    uninstallerVer, uninstallerDir, uninstallerClean, appDir);
                if (st.IsSetupInstall) return st;
            }
        }
        catch { }
        return new(false, null, SetupHealthState.Portable, "便携版（未登记 Setup 卸载记录）");
    }

    internal static SetupInstallStatus DetectSetupInstall(string appDir)
    {
        var d = InspectSetupInstall(appDir);
        var verifiedVer = d.State is SetupHealthState.Healthy or SetupHealthState.LegacyUninstaller
            ? d.UninstallerVersion
            : null;
        return new(d.IsSetupInstall, verifiedVer);
    }

    private string SetupHandoffFile => Path.Combine(InstanceUpdateTemp, "setup-handoff.json");
    private string SetupResultFile => Path.Combine(InstanceUpdateTemp, "setup-result.txt");

    private bool NeedsSetupUninstallerUpgrade()
    {
        var st = _detectSetupInstall(_appDir);
        if (!st.IsSetupInstall) return false;
        if (string.IsNullOrWhiteSpace(st.UninstallerVersion)) return true;
        return SemVer.Compare(st.UninstallerVersion, MinSafeSetupVersion) < 0;
    }

    private string RepairSubtitleForCurrentInstall(Release best)
    {
        if (!HasValidPackageAndDigest(best))
            return "缺少官方校验摘要或安装包，点一下前往发布页手动修复";
        if (_detectSetupInstall == DetectSetupInstall)
        {
            var detail = InspectSetupInstall(_appDir);
            if (!string.IsNullOrWhiteSpace(detail.Detail))
                return $"{detail.Detail}，点一下覆盖安装以修复卸载安全";
        }
        return "当前卸载器需要修复，点一下覆盖安装以修复卸载安全";
    }

    private static void DefaultDispatch(Action a)
    {
        var disp = App.Current?.Dispatcher;
        if (disp != null && !disp.CheckAccess()) _ = disp.BeginInvoke(a);
        else a();
    }

    private sealed record Release(
        string Tag, string Name, string Notes, string Url,
        string? PackageUrl, long PackageSize, bool Pre, string? Sha256,
        bool UseSetupInstaller, bool IsRepairSetup = false);

    /// <summary>下载专用：不设总超时（大文件），由每次尝试自己的握手/卡顿超时控制。</summary>
    private static readonly HttpClient Dl = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>国内直连 GitHub 的下载域名（release-assets）经常 SSL 握手被掐。依次尝试：直连两次 → 公共加速镜像。
    /// 镜像是第三方，所以只有 GitHub API 给出了合法 sha256 时才走镜像，下载完逐字节校验，对不上就丢弃。</summary>
    private static readonly string[] Mirrors = ["https://gh-proxy.com/", "https://ghfast.top/"];

    private static string ReadVersion()
    {
        var v = typeof(Updater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var plus = v.IndexOf('+');
        return plus >= 0 ? v[..plus] : v;
    }

    private string SkipFile => Path.Combine(_dataDir, "update-skip.txt");
    private static string UpdateActivityTag(string tag) => "update:" + tag;
    private static string RetryActivityTag(string tag) => "update-retry:" + tag;

    public async Task Loop()
    {
        await Task.Delay(NeedsSetupUninstallerUpgrade() ? TimeSpan.FromSeconds(6) : TimeSpan.FromSeconds(40));
        while (true)
        {
            var ok = await Check(manual: false);
            await App.Nap(ok ? TimeSpan.FromHours(6) : TimeSpan.FromMinutes(45)); // 开机时网还没通 / GitHub 限流：别等 6 小时
        }
    }

    /// <summary>manual：托盘里点的「检查更新」，没有新版本也要说一声。</summary>
    public async Task<bool> Check(bool manual)
    {
        if (_busy || LastPendingOutcomeState == "running") return true;
        // 上次回滚还没完成：禁止发起新更新，只在岛上提示，不再去查新版本
        if (UpdateScript.IsRollbackFailed(ReadResultText()))
        {
            Say("上次更新回滚未完成", "请重启 Qisland 完成恢复后再检查更新", ActivityKind.Warning);
            return false;
        }

        long myEpoch;
        CancellationTokenSource cts;
        lock (_checkLock)
        {
            if (!manual && _manualChecking > 0) return true;
            if (manual)
            {
                _manualChecking++;
                try { _autoCheckCts?.Cancel(); } catch { }
            }
            myEpoch = ++_checkEpoch;
            cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            if (!manual) _autoCheckCts = cts;
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, _releasesApiUrl);
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await _http.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                if (myEpoch != Volatile.Read(ref _checkEpoch)) return true;
                App.Log($"检查更新: HTTP {(int)resp.StatusCode}");
                if (manual) Say("检查更新失败", $"GitHub 返回 {(int)resp.StatusCode}", ActivityKind.Warning);
                return false;
            }
            var json = await resp.Content.ReadAsStringAsync(cts.Token);
            if (myEpoch != Volatile.Read(ref _checkEpoch)) return true;

            var needsRepair = NeedsSetupUninstallerUpgrade();
            var isSetupInstall = _detectSetupInstall(_appDir).IsSetupInstall;
            var best = Pick(json, _currentVersion, includePre: _currentVersion.Contains('-'), _selfContained, isSetupInstall, needsRepair, manual, IsSkipped);
            if (best == null)
            {
                App.Log($"检查更新: 已是最新 {_currentVersion}");
                _dispatch(() =>
                {
                    if (myEpoch != Volatile.Read(ref _checkEpoch)) return;
                    _found = null;
                    _retryCandidate = null;
                    if (manual) Say("已是最新版本", "v" + _currentVersion, ActivityKind.Done);
                    else ClearAvailableNotification();
                    StateChanged?.Invoke();
                });
                return true;
            }

            _dispatch(() =>
            {
                if (myEpoch != Volatile.Read(ref _checkEpoch)) return;
                _found = best;
                _retryCandidate = null;
                var validPkg = HasValidPackageAndDigest(best);
                App.Log(best.IsRepairSetup
                    ? $"检测到卸载器待修复，需要覆盖安装 {best.Tag} Setup（validPkg={validPkg}）"
                    : $"发现新版本 {best.Tag}（useSetup={best.UseSetupInstaller}, validPkg={validPkg}）");
                var body = FirstLine(best.Notes);
                string title;
                string subtitle;
                if (best.IsRepairSetup)
                {
                    title = validPkg ? $"升级 {best.Tag} 安装程序" : $"修复 {best.Tag} 安装程序（需手动）";
                    subtitle = RepairSubtitleForCurrentInstall(best);
                }
                else if (!validPkg)
                {
                    title = $"Qisland {best.Tag} 可用（需手动下载）";
                    subtitle = "缺少官方安装包或校验摘要，点一下前往官方发布页核对";
                }
                else if (isSetupInstall && !best.UseSetupInstaller)
                {
                    title = $"Qisland {best.Tag} 可以更新了";
                    subtitle = body.Length > 0 ? $"仅更新应用（不修复卸载器）· {body}" : "仅更新应用 · 点一下下载并重启";
                }
                else
                {
                    title = $"Qisland {best.Tag} 可以更新了";
                    subtitle = body.Length > 0 ? $"点一下更新 · {body}" : "点一下下载并重启";
                }
                _store.Upsert(new IslandActivity(Id, "update", title, subtitle,
                    ActivityKind.Info, 58, DurationSeconds: 0, AppId: UpdateActivityTag(best.Tag), Replace: true), sticky: true, quiet: true);
                StateChanged?.Invoke();
            });
            return true;
        }
        catch (OperationCanceledException) when (!manual && myEpoch != Volatile.Read(ref _checkEpoch))
        {
            return true;
        }
        catch (Exception ex)
        {
            if (myEpoch != Volatile.Read(ref _checkEpoch)) return true;
            App.Log("检查更新: " + ex.Message);
            if (manual) _dispatch(() =>
            {
                if (myEpoch != Volatile.Read(ref _checkEpoch)) return;
                Say("检查更新失败", "网络不通或 GitHub 暂时不可用", ActivityKind.Warning);
            });
            return false;
        }
        finally
        {
            lock (_checkLock)
            {
                if (manual) _manualChecking--;
                else if (ReferenceEquals(_autoCheckCts, cts)) _autoCheckCts = null;
            }
            cts.Dispose();
        }
    }

    private bool IsSkipped(string tag)
    {
        try { return File.Exists(SkipFile) && File.ReadAllText(SkipFile).Trim() == tag; }
        catch { return false; }
    }

    private void ClearAvailableNotification()
    {
        if (_store.Get(Id) is { AppId: { } appId }
            && (appId.StartsWith("update:", StringComparison.Ordinal) || appId.StartsWith("update-retry:", StringComparison.Ordinal)))
            _store.Remove(Id);
    }

    private void Say(string title, string body, ActivityKind kind) =>
        _store.Upsert(new IslandActivity(Id, "update", title, body, kind, 50, DurationSeconds: 4, ResetTtl: true, Replace: true));

    private static string FirstLine(string s)
    {
        foreach (var raw in s.Split('\n'))
        {
            var l = raw.Trim().TrimStart('#', '-', '*', ' ').Replace("**", "");
            if (l.Length > 1) return l.Length > 28 ? l[..28] + "…" : l;
        }
        return "";
    }

    internal static string? ParseSha256Digest(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest)) return null;
        var s = digest.Trim();
        if (!s.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return null;
        var hex = s[7..].Trim();
        if (hex.Length != 64 || !hex.All(Uri.IsHexDigit)) return null;
        return hex.ToLowerInvariant();
    }

    private static Release? Pick(
        string json, string current, bool includePre, bool selfContained,
        bool isSetupInstall, bool needsSetupRepair,
        bool manual = true, Func<string, bool>? isSkipped = null)
    {
        using var doc = JsonDocument.Parse(json);
        Release? bestNewerExecSetup = null;
        Release? bestAnyExecSetup = null;
        Release? repairSetupExecSameVer = null;
        Release? bestNewerZip = null;
        Release? bestNewerManual = null;
        Release? repairManualSameVer = null;

        static bool Better(Release? cur, string tag) => cur == null || SemVer.Compare(tag, cur.Tag) > 0;

        foreach (var r in doc.RootElement.EnumerateArray())
        {
            if (r.GetProperty("draft").GetBoolean()) continue;
            var pre = r.GetProperty("prerelease").GetBoolean();
            if (pre && !includePre) continue;
            var tag = r.GetProperty("tag_name").GetString() ?? "";
            if (!SemVer.IsValid(tag)) continue;
            var cmp = SemVer.Compare(tag, current);
            if (cmp < 0) continue;
            if (cmp == 0 && !needsSetupRepair) continue;

            // Never substitute a source archive, another version/architecture,
            // or an unrelated installer if a release lacks the expected file.
            var setupName = SetupInfo.SetupFileName(tag);
            var zipName = $"Qisland-{UpdateScript.NormalizeVersion(tag)}-{(selfContained ? "full" : "win")}-x64.zip";
            string? zip = null, zipSha = null; long zipSize = 0;
            string? setupUrl = null, setupSha = null; long setupSize = 0;
            foreach (var a in r.GetProperty("assets").EnumerateArray())
            {
                var n = a.GetProperty("name").GetString() ?? "";
                var shaVal = a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String
                    ? ParseSha256Digest(d.GetString())
                    : null;
                if (string.Equals(n, setupName, StringComparison.OrdinalIgnoreCase))
                {
                    setupUrl = a.GetProperty("browser_download_url").GetString();
                    setupSize = a.GetProperty("size").GetInt64();
                    setupSha = shaVal;
                }
                else if (string.Equals(n, zipName, StringComparison.OrdinalIgnoreCase))
                {
                    zip = a.GetProperty("browser_download_url").GetString();
                    zipSize = a.GetProperty("size").GetInt64();
                    zipSha = shaVal;
                }
            }

            var name = r.GetProperty("name").GetString() ?? tag;
            var notes = r.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            var htmlUrl = r.GetProperty("html_url").GetString() ?? "";
            var skipped = cmp > 0 && !manual && isSkipped != null && isSkipped(tag);

            if (cmp == 0)
            {
                var cand = new Release(tag, name, notes, htmlUrl, setupUrl, setupSize, pre, setupSha,
                    UseSetupInstaller: setupUrl != null, IsRepairSetup: true);
                if (HasValidPackageAndDigest(cand))
                {
                    if (Better(repairSetupExecSameVer, tag)) repairSetupExecSameVer = cand;
                }
                else if (Better(repairManualSameVer, tag))
                {
                    repairManualSameVer = cand;
                }
                continue;
            }

            var setupCand = isSetupInstall && setupUrl != null
                ? new Release(tag, name, notes, htmlUrl, setupUrl, setupSize, pre, setupSha, UseSetupInstaller: true, IsRepairSetup: false)
                : null;
            var zipCand = zip != null
                ? new Release(tag, name, notes, htmlUrl, zip, zipSize, pre, zipSha, UseSetupInstaller: false, IsRepairSetup: false)
                : null;

            if (setupCand != null && HasValidPackageAndDigest(setupCand))
            {
                if (Better(bestAnyExecSetup, tag)) bestAnyExecSetup = setupCand;
                if (!skipped && Better(bestNewerExecSetup, tag)) bestNewerExecSetup = setupCand;
            }
            if (!skipped && zipCand != null && HasValidPackageAndDigest(zipCand))
            {
                if (Better(bestNewerZip, tag)) bestNewerZip = zipCand;
            }
            if (!skipped)
            {
                var manualCand = setupCand ?? zipCand ?? new Release(tag, name, notes, htmlUrl, null, 0, pre, null, UseSetupInstaller: isSetupInstall, IsRepairSetup: false);
                if (!HasValidPackageAndDigest(manualCand) && Better(bestNewerManual, tag))
                    bestNewerManual = manualCand;
            }
        }

        if (needsSetupRepair)
        {
            return bestNewerExecSetup
                ?? repairSetupExecSameVer
                ?? (bestAnyExecSetup is { } anyExec ? anyExec with { IsRepairSetup = true } : null)
                ?? bestNewerZip
                ?? repairManualSameVer
                ?? bestNewerManual;
        }

        return bestNewerExecSetup ?? bestNewerZip ?? bestNewerManual;
    }

    private static bool HasValidPackageAndDigest(Release r) =>
        !string.IsNullOrWhiteSpace(r.PackageUrl) && ParseSha256Digest("sha256:" + r.Sha256) != null;

    /// <summary>岛上那条「可以更新」或「点一下再试」被点了。</summary>
    public bool Open(LiveActivity a)
    {
        if (a.Id != Id) return false;
        if (_busy || LastPendingOutcomeState == "running") return true;
        if (_found is not { } target) return true;

        var isInfoOffer = a.Kind == ActivityKind.Info && string.Equals(a.AppId, UpdateActivityTag(target.Tag), StringComparison.Ordinal);
        var isRetryOffer = a.Kind == ActivityKind.Error
            && _retryCandidate is { } retryTarget
            && string.Equals(retryTarget.Tag, target.Tag, StringComparison.Ordinal)
            && string.Equals(a.AppId, RetryActivityTag(target.Tag), StringComparison.Ordinal);
        if (!isInfoOffer && !isRetryOffer)
            return true;

        var active = isRetryOffer ? _retryCandidate! : target;
        if (!HasValidPackageAndDigest(active))
        {
            App.Log("更新: 缺少官方更新包或 SHA-256 摘要，改为打开官方发布页 " + active.Url);
            _found = null;
            _retryCandidate = null;
            Say("无法自动校验更新包", "已打开官方发布页，请核对后手动下载", ActivityKind.Info);
            OpenSafeReleaseUrl(active.Url);
            StateChanged?.Invoke();
            return true;
        }
        // 程序目录写不进去（比如被手动放进了 Program Files）：不硬覆盖，打开发布页让用户下载新的 Setup.exe
        if (!_isAppDirWritable(_appDir))
        {
            App.Log("更新: 程序目录不可写，改为打开发布页 " + _appDir);
            _found = null;
            _retryCandidate = null;
            Say("程序目录需要管理员权限", "已打开发布页，下载新版 Setup.exe 覆盖安装即可", ActivityKind.Info);
            OpenSafeReleaseUrl(active.Url);
            StateChanged?.Invoke();
            return true;
        }
        _ = Install(active);
        return true;
    }

    private void OpenSafeReleaseUrl(string? url)
    {
        if (IslandActivity.SafeUri(url) is { } safe && Uri.TryCreate(safe, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
            _openUrl(safe);
    }

    /// <summary>能不能在程序目录里建文件：Setup.exe 默认装在 %LOCALAPPDATA%\Programs\Qisland（可写），zip 解压到哪都行，只有放进受保护目录时才会是 false。</summary>
    internal static bool AppDirWritable(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, ".qisland-write-test-" + Environment.ProcessId);
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    /// <summary>发现了一个还没装的新版本时，它的标签（托盘 / 设置里据此显示「跳过」）；没有则为 null。</summary>
    public string? FoundTag => _found?.IsRepairSetup == true ? null : _found?.Tag;

    public bool Skip(string? expectedTag = null)
    {
        var cur = _found;
        if (expectedTag != null)
        {
            if (cur == null || cur.IsRepairSetup || !string.Equals(cur.Tag, expectedTag, StringComparison.Ordinal))
            {
                App.Log($"更新: 跳过目标 {expectedTag} 已过期（当前候选：{cur?.Tag ?? "无"}），忽略操作");
                StateChanged?.Invoke();
                return false;
            }
        }
        Interlocked.Increment(ref _checkEpoch);
        _found = null;
        _retryCandidate = null;
        if (cur != null && !cur.IsRepairSetup)
        {
            try
            {
                Directory.CreateDirectory(_dataDir);
                File.WriteAllText(SkipFile, cur.Tag);
            }
            catch { }
        }
        ClearAvailableNotification();
        StateChanged?.Invoke();
        return true;
    }

    /// <summary>一次下载尝试：15 秒内拿不到响应头、或连续 20 秒没收到数据，就判失败换下一条线路；按资产大小与产品上限严格限流。</summary>
    private static async Task Download(HttpClient dl, string url, string path, Release r, string label, Action<double, string> progress)
    {
        if (r.PackageSize < 0 || r.PackageSize > MaxDownloadBytes)
            throw new InvalidDataException($"发布资产声明大小异常（{r.PackageSize} 字节）");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var resp = await dl.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        resp.EnsureSuccessStatusCode();

        var contentLength = resp.Content.Headers.ContentLength;
        if (contentLength is < 0)
            throw new InvalidDataException("响应 Content-Length 无效");
        if (r.PackageSize > 0 && contentLength is long declaredCl && declaredCl != r.PackageSize)
            throw new InvalidDataException($"响应大小 {declaredCl} 与发布声明 {r.PackageSize} 不一致");
        if (contentLength is long cl && cl > MaxDownloadBytes)
            throw new InvalidDataException($"更新包超过大小上限（{cl} > {MaxDownloadBytes}）");

        var maxAllowed = r.PackageSize > 0
            ? Math.Min(r.PackageSize, MaxDownloadBytes)
            : (contentLength is > 0 ? Math.Min(contentLength.Value, MaxDownloadBytes) : MaxDownloadBytes);
        var displayTotal = r.PackageSize > 0 ? r.PackageSize : (contentLength ?? 0);

        await using var src = await resp.Content.ReadAsStreamAsync(cts.Token);
        await using var dst = File.Create(path);
        var buf = new byte[81920];
        long got = 0; var last = DateTime.MinValue;
        while (true)
        {
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            var n = await src.ReadAsync(buf, cts.Token);
            if (n == 0) break;
            if (got + n > maxAllowed)
                throw new InvalidDataException($"下载数据超出允许上限（>{maxAllowed} 字节）");
            await dst.WriteAsync(buf.AsMemory(0, n), cts.Token);
            got += n;
            if ((DateTime.Now - last).TotalMilliseconds > 150 && displayTotal > 0)
            {
                last = DateTime.Now;
                progress(0.9 * got / displayTotal, $"{got / 1048576.0:0.0} / {displayTotal / 1048576.0:0.0} MB · {label}");
            }
        }
        if (r.PackageSize > 0 && got != r.PackageSize)
            throw new IOException($"只下到 {got}/{r.PackageSize} 字节");
        if (contentLength is long expectedCl && got != expectedCl)
            throw new IOException($"只下到 {got}/{expectedCl} 字节");
    }

    internal static void ExtractZipSafely(string zipPath, string destDir)
    {
        if (Directory.Exists(destDir)) Directory.Delete(destDir, true);
        Directory.CreateDirectory(destDir);
        var prefix = Path.GetFullPath(destDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var count = 0;
            long totalWritten = 0;
            var buf = new byte[81920];
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.Contains('\0'))
                    throw new InvalidDataException("压缩包路径非法");
                var rel = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                if (Path.IsPathRooted(rel) || rel.Contains(':'))
                    throw new InvalidDataException("压缩包包含绝对路径或盘符，已拒绝");
                var dest = Path.GetFullPath(Path.Combine(prefix, rel));
                if (!dest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("压缩包包含越界路径，已拒绝");

                if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                {
                    Directory.CreateDirectory(dest);
                    continue;
                }
                if (dest.Length <= prefix.Length)
                    throw new InvalidDataException("压缩包条目路径无效");

                if (++count > MaxExtractEntries)
                    throw new InvalidDataException($"压缩包文件数超过上限（>{MaxExtractEntries}）");
                if (entry.Length < 0 || entry.Length > MaxExtractEntryBytes)
                    throw new InvalidDataException($"压缩包单文件声明超过上限（>{MaxExtractEntryBytes} 字节）");
                if (totalWritten + entry.Length > MaxExtractTotalBytes)
                    throw new InvalidDataException($"压缩包解压总量超过上限（>{MaxExtractTotalBytes} 字节）");

                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                long entryWritten = 0;
                using var es = entry.Open();
                using var fs = File.Create(dest);
                while (true)
                {
                    var n = es.Read(buf, 0, buf.Length);
                    if (n == 0) break;
                    if (entryWritten + n > MaxExtractEntryBytes)
                        throw new InvalidDataException($"压缩包单文件实际大小超过上限（>{MaxExtractEntryBytes} 字节）");
                    if (totalWritten + n > MaxExtractTotalBytes)
                        throw new InvalidDataException($"压缩包实际解压总量超过上限（>{MaxExtractTotalBytes} 字节）");
                    fs.Write(buf, 0, n);
                    entryWritten += n;
                    totalWritten += n;
                }
            }
        }
        catch
        {
            try { if (Directory.Exists(destDir)) Directory.Delete(destDir, true); } catch { }
            throw;
        }
    }

    /// <summary>
    /// 启动恢复入口：上次覆盖停在 applying（覆盖到一半被杀/断电）且变更清单还在时，拉起恢复脚本并返回它；
    /// 调用方应随即退出，让脚本在本进程退出后按清单逐文件还原，再以 --update-failed 启动旧版。
    /// 没有中断痕迹时返回 null，什么都不做。
    /// </summary>
    public static Process? StartRecoveryIfInterrupted(string resultFile, string manifestFile, string backupDir,
        string appDir, int pid, string exe = "Qisland.exe", bool waitForPid = true)
    {
        string? text;
        try { text = File.Exists(resultFile) ? File.ReadAllText(resultFile) : null; }
        catch { return null; }
        // 状态、清单、备份必须属于同一次更新、同一个安装目录；对不上就什么都不做，绝不把别处的备份写进来
        var status = UpdateScript.ParseStatus(text);
        if (status.State is "applying" or "pending")
        {
            if (!File.Exists(manifestFile)) return null;
            if (UpdateScript.ApplyingPid(text) is int scriptPid && IsAlivePowerShell(scriptPid)) return null;
            if (status.UpdateId is not { } updateId) return null;
            if (!UpdateScript.ManifestMatches(manifestFile, updateId, appDir, backupDir)) return null;
            return UpdateScript.StartRecover(pid, appDir, backupDir, resultFile, manifestFile, updateId, exe, waitForPid);
        }
        if (status.State == UpdateScript.RollbackFailedState)
        {
            // 上次回滚失败但占用已解除：重新校验备份后再试一次；最多自动重试 3 次，超过就只在岛上报错
            if (UpdateScript.RollbackRetryCount(text) >= UpdateScript.MaxRollbackRetries) return null;
            if (status.UpdateId is not { } updateId) return null;
            if (!File.Exists(manifestFile)) return null;
            if (!UpdateScript.ManifestMatches(manifestFile, updateId, appDir, backupDir)) return null;
            return UpdateScript.StartRecover(pid, appDir, backupDir, resultFile, manifestFile, updateId, exe, waitForPid);
        }
        return null;
    }

    private static bool IsAlivePowerShell(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited && p.ProcessName.StartsWith("powershell", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>每个安装目录一份独立的更新工作区（按目录路径的 SHA256 区分），两份安装互不共用状态、清单和备份。</summary>
    private string InstanceUpdateTemp => UpdateTempFor(_appDir);
    private string InstanceResultFile => Path.Combine(InstanceUpdateTemp, "result.txt");

    public static string UpdateTempFor(string appDir)
    {
        var key = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            UpdateScript.NormalizeDir(appDir).ToUpperInvariant())))[..16].ToLowerInvariant();
        return Path.Combine(Path.GetTempPath(), "Qisland-update", key);
    }

    /// <summary>
    /// 发起新更新前的守卫：只要还有没解决的更新中断 / 回滚失败，就拒绝发起新更新，并保留更新工作区
    /// （目录、清单、备份都不能删）。拦下来时抛出 InvalidOperationException，界面按「更新没成功」提示。
    /// </summary>
    internal static void EnsureNoPendingRecovery(string resultFile, string tempDir)
    {
        string? text;
        try
        {
            text = File.ReadAllText(resultFile);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            text = null;   // 状态文件确实不存在：没有待恢复的事务，允许清理
        }
        catch (Exception ex)
        {
            // 状态文件在、但读不出来（被锁 / 权限 / IO 错误）：状态未知，绝不能当成“没有事务”去清理
            App.Log("读更新状态失败，已暂停更新: " + ex.Message);
            throw new InvalidOperationException("更新状态暂时无法读取，已暂停更新", ex);
        }

        var state = UpdateScript.ParseStatus(text).State;
        if (state is "applying" or "pending")
            throw new InvalidOperationException("上次更新中断尚未恢复，请重启 Qisland 完成恢复");
        if (state == UpdateScript.RollbackFailedState)
            throw new InvalidOperationException("上次更新回滚未完成，请重启 Qisland 完成恢复");
        // 只有已明确结束、不会再需要恢复资料的状态才允许清理；其余未知状态一律暂停更新
        if (text != null && state is not ("ok" or "rolled-back" or "backup-failed" or "candidate-invalid"))
            throw new InvalidOperationException("更新状态暂时无法读取，已暂停更新");
        if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
    }

    /// <summary>App 启动时调用：发现中断的覆盖就拉起恢复脚本，返回 true 表示本进程应立即退出。</summary>
    public static bool RecoverInterruptedUpdate()
    {
        var tmp = UpdateTempFor(AppContext.BaseDirectory);
        try
        {
            using var p = StartRecoveryIfInterrupted(Path.Combine(tmp, "result.txt"), Path.Combine(tmp, "manifest.json"),
                Path.Combine(tmp, "backup"), AppContext.BaseDirectory.TrimEnd('\\'), Environment.ProcessId);
            if (p == null) return false;
            App.Log($"检测到上次更新覆盖中断，已启动恢复脚本（PID {p.Id}）");
            return true;
        }
        catch (Exception ex) { App.Log("启动更新恢复失败: " + ex.Message); return false; }
    }

    private string? ReadResultText()
    {
        try { return File.Exists(InstanceResultFile) ? File.ReadAllText(InstanceResultFile) : null; } catch { return null; }
    }

    /// <summary>以 --update-failed 启动（替换脚本回滚后拉起的旧版）：读脚本留下的结果，记日志并在岛上报错。</summary>
    public void ReportFailedUpdate()
    {
        string? text = null;
        try { if (File.Exists(InstanceResultFile)) text = File.ReadAllText(InstanceResultFile); } catch (Exception ex) { App.Log("读更新结果失败: " + ex.Message); }
        var res = UpdateScript.ParseResult(text);
        var msg = UpdateScript.Describe(res);
        App.Log($"更新失败（{res.State} {res.Detail}）: {msg}");
        _store.Upsert(new IslandActivity(Id, "update", $"更新没成功 · 仍是 v{_currentVersion}", msg, ActivityKind.Error, 60, DurationSeconds: 0, Replace: true), sticky: true);
    }

    private static bool TryReadSetupAck(string ackPath, string expectedAttemptId, string expectedAppDir)
    {
        try
        {
            if (!File.Exists(ackPath)) return false;
            var text = File.ReadAllText(ackPath, System.Text.Encoding.UTF8).Trim();
            if (string.IsNullOrWhiteSpace(text)) return false;
            string? fmt = null, attempt = null, dir = null;
            int setupPid = 0;
            foreach (var rawLine in text.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = rawLine.IndexOf('=');
                if (eq <= 0) continue;
                var k = rawLine[..eq].Trim();
                var v = rawLine[(eq + 1)..].Trim();
                if (k == "Format") fmt = v;
                else if (k == "AttemptId") attempt = v;
                else if (k == "AppDir") dir = v;
                else if (k == "SetupPid") int.TryParse(v, out setupPid);
            }
            return fmt == "qisland-setup-ack/2"
                && setupPid > 0
                && string.Equals(attempt, expectedAttemptId, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(dir)
                && AutostartPolicy.SamePath(dir, expectedAppDir);
        }
        catch { return false; }
    }

    private static bool TryReadUpdaterAck(string ackPath, string expectedUpdateId, string expectedAppDir)
    {
        try
        {
            if (!File.Exists(ackPath)) return false;
            var text = File.ReadAllText(ackPath, System.Text.Encoding.UTF8).Trim();
            var parts = text.Split('|', 4);
            if (parts.Length < 4 || parts[0] != "qisland-update-ack/1") return false;
            if (!string.Equals(parts[1], expectedUpdateId, StringComparison.Ordinal)) return false;
            if (!AutostartPolicy.SamePath(parts[3], expectedAppDir)) return false;
            return true;
        }
        catch { return false; }
    }

    private static bool TryParseSetupResultText(
        string? rawText,
        SetupHandoffRecord? handoff,
        string appDir,
        out string? outcome,
        out bool staleForeign)
    {
        outcome = null;
        staleForeign = false;
        if (string.IsNullOrWhiteSpace(rawText)) return false;
        var trimmed = rawText.Trim();
        if (trimmed.Contains("Format=qisland-setup-result/2", StringComparison.Ordinal))
        {
            string? attempt = null, dir = null, ver = null, outVal = null;
            foreach (var line in trimmed.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var k = line[..eq].Trim();
                var v = line[(eq + 1)..].Trim();
                if (k == "AttemptId") attempt = v;
                else if (k == "AppDir") dir = v;
                else if (k == "Version") ver = v;
                else if (k == "Outcome") outVal = v;
            }
            if (!string.IsNullOrWhiteSpace(dir) && !AutostartPolicy.SamePath(dir, appDir))
            {
                staleForeign = true;
                return false;
            }
            if (handoff != null && !string.IsNullOrWhiteSpace(handoff.AttemptId)
                && !string.Equals(attempt, handoff.AttemptId, StringComparison.Ordinal))
            {
                staleForeign = true;
                return false;
            }
            if (handoff != null && !string.IsNullOrWhiteSpace(ver) && !string.IsNullOrWhiteSpace(handoff.TargetVersion)
                && SemVer.Compare(ver, handoff.TargetVersion) != 0)
            {
                staleForeign = true;
                return false;
            }
            outcome = outVal;
            return !string.IsNullOrWhiteSpace(outcome);
        }
        if (handoff != null && !string.IsNullOrWhiteSpace(handoff.AttemptId))
        {
            staleForeign = true;
            return false;
        }
        outcome = trimmed;
        return true;
    }

    /// <summary>启动时检查上次 Setup 交接是否仍在运行、已完成或失败（包括退出后安装失败/被强杀）。</summary>
    public void ReportPendingSetupOutcome(bool setupFailedArg = false) =>
        ReportPendingSetupOutcome(setupFailedArg, finishedHandoff: null);

    private void ReportPendingSetupOutcome(bool setupFailedArg, SetupHandoffRecord? finishedHandoff)
    {
        var handoff = finishedHandoff;
        try
        {
            if (handoff == null && File.Exists(SetupHandoffFile))
            {
                var parsed = JsonSerializer.Deserialize<SetupHandoffRecord>(File.ReadAllText(SetupHandoffFile));
                if (parsed != null && (string.IsNullOrWhiteSpace(parsed.AppDir) || AutostartPolicy.SamePath(parsed.AppDir, _appDir)))
                    handoff = parsed;
            }
        }
        catch (Exception ex) { App.Log("读安装交接记录失败: " + ex.Message); }

        var resPath = handoff?.ResultFile ?? SetupResultFile;
        string? rawResultText = null;
        try
        {
            if (File.Exists(resPath))
                rawResultText = File.ReadAllText(resPath).Trim();
        }
        catch (Exception ex) { App.Log("读安装结果失败: " + ex.Message); }

        var hasMatchedResult = TryParseSetupResultText(rawResultText, handoff, _appDir, out var resultLine, out var staleForeign);
        if (!hasMatchedResult && staleForeign)
        {
            App.Log("忽略不属于本次尝试或当前目录的过期安装结果");
        }

        if (handoff == null && !setupFailedArg && !hasMatchedResult) return;

        // 安装器退出前保留交接记录，也避免重开应用后重复发起覆盖。
        if (finishedHandoff == null && handoff != null && _isProcessAlive(handoff.SetupPid, handoff.StartedUtc))
        {
            LastPendingOutcomeState = "running";
            App.Log($"安装程序仍在运行（PID {handoff.SetupPid}，目标 {handoff.Tag}），保留交接记录等待结果");
            _store.Upsert(new IslandActivity(Id, "update",
                handoff.IsRepairSetup ? $"正在修复 {handoff.Tag} 安装程序" : $"安装程序仍在运行 · {handoff.Tag}",
                "安装程序尚未结束，请完成安装或等待重启接管", ActivityKind.Running, 70, DurationSeconds: 0, Replace: true), sticky: true);
            PendingSetupMonitor ??= MonitorSetupExitAsync(handoff, setupFailedArg);
            return;
        }

        PendingSetupMonitor = null;
        try { if (File.Exists(SetupHandoffFile)) File.Delete(SetupHandoffFile); } catch { }
        if (hasMatchedResult || staleForeign)
        {
            try { if (File.Exists(resPath)) File.Delete(resPath); } catch { }
        }

        if (string.Equals(resultLine, "ok", StringComparison.OrdinalIgnoreCase))
        {
            if (handoff?.IsRepairSetup == true)
            {
                LastPendingOutcomeState = "repaired";
                App.Log($"卸载器修复成功（{handoff.Tag}）");
                _store.Upsert(new IslandActivity(Id, "update", $"卸载器修复成功 · v{_currentVersion}",
                    $"已完成 {handoff.Tag} 安装入口与卸载日志修复", ActivityKind.Info, 45, DurationSeconds: 15, Replace: true), sticky: false);
            }
            else
            {
                LastPendingOutcomeState = "updated";
                App.Log($"安装程序更新成功（{handoff?.Tag ?? _currentVersion}）");
                _store.Upsert(new IslandActivity(Id, "update", $"更新成功 · v{_currentVersion}",
                    $"已升级至 {handoff?.Tag ?? $"v{_currentVersion}"}", ActivityKind.Info, 45, DurationSeconds: 15, Replace: true), sticky: false);
            }
            return;
        }

        if (!hasMatchedResult
            && !setupFailedArg
            && handoff != null
            && SemVer.Compare(_currentVersion, handoff.TargetVersion) >= 0
            && !NeedsSetupUninstallerUpgrade())
        {
            LastPendingOutcomeState = handoff.IsRepairSetup ? "repaired" : "updated";
            var title = handoff.IsRepairSetup ? $"卸载器修复成功 · v{_currentVersion}" : $"更新成功 · v{_currentVersion}";
            var body = handoff.IsRepairSetup ? "已完成安装入口修复" : $"当前已运行 v{_currentVersion}";
            App.Log($"安装程序完成（{LastPendingOutcomeState}），当前已运行 v{_currentVersion}");
            _store.Upsert(new IslandActivity(Id, "update", title, body, ActivityKind.Info, 45, DurationSeconds: 15, Replace: true), sticky: false);
            return;
        }

        var detail = ParseSetupFailureMessage(resultLine, handoff);
        LastPendingOutcomeState = resultLine != null && resultLine.StartsWith("rolled-back", StringComparison.OrdinalIgnoreCase)
            ? resultLine.Split('|')[0]
            : "failed";
        App.Log($"安装程序更新/修复未完成: {detail}");
        _store.Upsert(new IslandActivity(Id, "update", $"安装没成功 · 仍是 v{_currentVersion}", detail,
            ActivityKind.Error, 60, DurationSeconds: 0, Replace: true), sticky: true);
    }

    private async Task MonitorSetupExitAsync(SetupHandoffRecord handoff, bool setupFailedArg)
    {
        do { await Task.Delay(250).ConfigureAwait(false); }
        while (_isProcessAlive(handoff.SetupPid, handoff.StartedUtc));
        _dispatch(() => ReportPendingSetupOutcome(setupFailedArg, handoff));
    }

    private string ParseSetupFailureMessage(string? resultLine, SetupHandoffRecord? handoff)
    {
        if (!string.IsNullOrWhiteSpace(resultLine))
        {
            if (string.Equals(resultLine, "rolled-back", StringComparison.OrdinalIgnoreCase))
                return "安装程序未完成并已安全回滚，原有程序、卸载入口与配置保持不变";
            if (string.Equals(resultLine, "rolled-back-uninstaller-only", StringComparison.OrdinalIgnoreCase))
                return "安装收尾未完成：已恢复旧卸载入口，但安装目录里的程序文件已被覆盖；当前程序仍可运行，请重新运行安装程序或下载新版修复";
            if (resultLine.StartsWith("rollback-incomplete|", StringComparison.OrdinalIgnoreCase))
            {
                var parts = resultLine.Split('|', 3);
                var where = parts.Length >= 3 ? $"（恢复材料：{parts[2]}）" : "";
                return $"安装程序未完成且回滚部分失败{where}，请核对后重新安装";
            }
            if (resultLine.StartsWith("failed|", StringComparison.OrdinalIgnoreCase))
            {
                var msg = resultLine[7..].Trim();
                return msg.Length > 0 ? $"安装程序未能完成（{msg}）" : "安装程序未能完成";
            }
        }
        return handoff != null
            ? $"安装程序未完成（目标 {handoff.Tag}，当前仍为 v{_currentVersion}）"
            : $"安装程序未能完成（当前仍为 v{_currentVersion}）";
    }

    internal Task? LastInstallTask { get; private set; }

    private Task Install(Release r)
    {
        if (_busy || LastPendingOutcomeState == "running") return LastInstallTask ?? Task.CompletedTask;
        var task = InstallCore(r);
        LastInstallTask = task;
        return task;
    }

    private async Task WaitForVerifiedHandoffAsync(
        Process proc,
        string kindLabel,
        Func<bool> hasValidAck,
        Func<string?> readFailureMessage,
        Func<bool> hasExplicitSuccessResult)
    {
        var deadline = DateTime.UtcNow + _handoffTimeout;
        while (true)
        {
            if (readFailureMessage() is { Length: > 0 } earlyErr)
                throw new InvalidOperationException(earlyErr);

            if (hasValidAck())
            {
                await Task.Delay(40);
                if (readFailureMessage() is { Length: > 0 } ackErr)
                    throw new InvalidOperationException(ackErr);
                if (!proc.HasExited)
                    return;
                if (proc.ExitCode == 0 && hasExplicitSuccessResult())
                    return;
                if (proc.ExitCode != 0)
                    throw new InvalidOperationException($"{kindLabel}提前退出（退出码 {proc.ExitCode}）");
                throw new InvalidOperationException($"{kindLabel}已确认后未继续执行即退出（退出码 0）");
            }

            if (proc.HasExited)
            {
                if (readFailureMessage() is { Length: > 0 } exitErr)
                    throw new InvalidOperationException(exitErr);
                if (proc.ExitCode != 0)
                    throw new InvalidOperationException($"{kindLabel}提前退出（退出码 {proc.ExitCode}）");
                throw new InvalidOperationException($"{kindLabel}未执行安装即退出（退出码 0）");
            }

            if (DateTime.UtcNow >= deadline)
                throw new InvalidOperationException($"等待{kindLabel}接手确认超时，仍保持当前版本");

            await Task.Delay(30);
        }
    }

    private async Task InstallCore(Release r)
    {
        _busy = true;
        var tmp = InstanceUpdateTemp;
        var phase = "init";
        try
        {
            var expectedSha = ParseSha256Digest("sha256:" + r.Sha256)
                ?? throw new InvalidDataException("更新包缺少合法的官方 SHA-256 摘要，已取消自动安装");
            if (string.IsNullOrWhiteSpace(r.PackageUrl))
                throw new InvalidDataException("更新包缺少下载地址");

            // 上次覆盖中断 / 上次回滚失败留下的清单和备份是恢复的唯一依据，恢复完成前不能清掉
            EnsureNoPendingRecovery(InstanceResultFile, tmp);
            Directory.CreateDirectory(tmp);
            var pkgFile = Path.Combine(tmp, r.UseSetupInstaller ? SetupInfo.SetupFileName(r.Tag) : "pkg.zip");
            void Progress(double p, string body) =>
                _dispatch(() => _store.Upsert(new IslandActivity(Id, "update", r.IsRepairSetup ? $"正在修复 {r.Tag} 安装程序" : $"正在更新到 {r.Tag}", body, ActivityKind.Running, 70, DurationSeconds: 0, Replace: true), sticky: true, progress: p));

            phase = "download";
            var routes = new List<(string url, string label)> { (r.PackageUrl, "GitHub"), (r.PackageUrl, "GitHub") };
            foreach (var m in _mirrors) routes.Add((m + r.PackageUrl, "加速镜像"));
            Exception? lastErr = null; var ok = false;
            for (var i = 0; i < routes.Count && !ok; i++)
            {
                var (url, label) = routes[i];
                try
                {
                    Progress(0, i == 0 ? "下载中…" : $"换线路重试（{label}）…");
                    await Download(_dl, url, pkgFile, r, label, Progress);
                    string h;
                    await using (var fs = File.OpenRead(pkgFile)) h = Convert.ToHexString(await SHA256.HashDataAsync(fs)).ToLowerInvariant();
                    if (!string.Equals(h, expectedSha, StringComparison.Ordinal))
                        throw new InvalidDataException($"校验不一致 {h[..12]}");
                    ok = true;
                    App.Log($"更新包下载完成（{label}）{url}");
                }
                catch (Exception ex)
                {
                    lastErr = ex;
                    try { if (File.Exists(pkgFile)) File.Delete(pkgFile); } catch { }
                    App.Log($"更新下载失败（{label}）: {ex.GetType().Name} {ex.Message}");
                    await Task.Delay(i + 1 < routes.Count ? 400 : 0);
                }
            }
            if (!ok) throw lastErr ?? new IOException("下载失败");

            if (r.UseSetupInstaller)
            {
                phase = "handoff";
                var attemptId = UpdateScript.NewUpdateId();
                var ackPath = SetupAckPath(tmp, attemptId);
                try { if (File.Exists(SetupResultFile)) File.Delete(SetupResultFile); } catch { }
                try { if (File.Exists(ackPath)) File.Delete(ackPath); } catch { }
                var handoff = new SetupHandoffRecord(
                    r.Tag,
                    UpdateScript.NormalizeVersion(r.Tag),
                    _currentVersion,
                    SetupResultFile,
                    DateTimeOffset.UtcNow,
                    AttemptId: attemptId,
                    AppDir: _appDir,
                    SetupPid: 0,
                    IsRepairSetup: r.IsRepairSetup);

                App.Log($"安装器升级 {_currentVersion} → {r.Tag}，目标 {_appDir}（attempt={attemptId}）");
                Process setup;
                try
                {
                    setup = _startSetupAttempt(pkgFile, _appDir, attemptId, ackPath) ?? throw new InvalidOperationException("无法启动安装程序");
                }
                catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
                {
                    throw new InvalidOperationException("已取消安装程序提权，未执行更新", ex);
                }
                catch (Exception ex) when (ex is not InvalidOperationException)
                {
                    throw new InvalidOperationException($"无法启动安装程序：{ex.Message}", ex);
                }

                using (setup)
                {
                    handoff = handoff with { SetupPid = setup.Id };
                    try { File.WriteAllText(SetupHandoffFile, JsonSerializer.Serialize(handoff)); }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException($"无法写入安装交接记录：{ex.Message}", ex);
                    }
                    App.Log($"Setup 安装程序已启动（PID {setup.Id}）");
                    Progress(0.98, "等待安装程序接手…");
                    try
                    {
                        await WaitForVerifiedHandoffAsync(
                            setup,
                            "安装程序",
                            hasValidAck: () => TryReadSetupAck(ackPath, attemptId, _appDir),
                            readFailureMessage: () =>
                            {
                                if (!File.Exists(SetupResultFile)) return null;
                                var raw = File.ReadAllText(SetupResultFile).Trim();
                                if (!TryParseSetupResultText(raw, handoff, _appDir, out var outcome, out _)) return null;
                                return string.Equals(outcome, "ok", StringComparison.OrdinalIgnoreCase)
                                    ? null
                                    : ParseSetupFailureMessage(outcome, handoff);
                            },
                            hasExplicitSuccessResult: () =>
                            {
                                if (!File.Exists(SetupResultFile)) return false;
                                var raw = File.ReadAllText(SetupResultFile).Trim();
                                return TryParseSetupResultText(raw, handoff, _appDir, out var outcome, out _)
                                    && string.Equals(outcome, "ok", StringComparison.OrdinalIgnoreCase);
                            });
                        if (!setup.HasExited)
                            File.WriteAllText(ackPath + ".go", attemptId);
                    }
                    catch
                    {
                        try { if (File.Exists(SetupHandoffFile)) File.Delete(SetupHandoffFile); } catch { }
                        try { if (File.Exists(ackPath)) File.Delete(ackPath); } catch { }
                        throw;
                    }
                    try { if (File.Exists(ackPath)) File.Delete(ackPath); } catch { }
                }
                Progress(1, r.IsRepairSetup ? "马上重启完成修复…" : "马上重启完成安装…");
                try { _dispatch(_quit); }
                catch (Exception ex)
                {
                    try { File.Delete(ackPath + ".go"); } catch { }
                    try { if (File.Exists(SetupHandoffFile)) File.Delete(SetupHandoffFile); } catch { }
                    throw new InvalidOperationException($"应用退出交接失败：{ex.Message}", ex);
                }
                return;
            }

            phase = "extract";
            Progress(0.93, "解压中…");
            var dir = Path.Combine(tmp, "pkg");
            await Task.Run(() => ExtractZipSafely(pkgFile, dir));
            // 压缩包里可能多包了一层目录：找到 Qisland.exe 所在的那一层
            var exe = Directory.GetFiles(dir, "Qisland.exe", SearchOption.AllDirectories).OrderBy(p => p.Length).FirstOrDefault()
                      ?? throw new InvalidOperationException("压缩包里没有 Qisland.exe");
            var from = Path.GetDirectoryName(exe)!;
            var targetVersion = UpdateScript.NormalizeVersion(r.Tag);
            UpdateScript.ValidateCandidate(from, targetVersion);
            if (_selfContained != File.Exists(Path.Combine(from, "hostfxr.dll")))
                throw new InvalidDataException("更新包的运行时类型与当前版本不一致，未覆盖应用");

            phase = "handoff";
            var pid = Environment.ProcessId;
            var updateId = UpdateScript.NewUpdateId();
            var updaterAckPath = UpdaterAckPath(tmp, updateId);
            try { if (File.Exists(updaterAckPath)) File.Delete(updaterAckPath); } catch { }
            try { if (File.Exists(InstanceResultFile)) File.Delete(InstanceResultFile); } catch { }
            App.Log($"更新 {_currentVersion} → {r.Tag}，覆盖 {_appDir}（attempt={updateId}）");
            Process updater;
            try
            {
                updater = _startUpdater(pid, from, _appDir, Path.Combine(tmp, "backup"), InstanceResultFile,
                    targetVersion, Path.Combine(tmp, "manifest.json"), Path.Combine(tmp, "ready.txt"), updateId)
                    ?? throw new InvalidOperationException("无法启动更新脚本");
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                throw new InvalidOperationException("已取消更新权限确认，未执行覆盖", ex);
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                throw new InvalidOperationException($"无法启动更新脚本：{ex.Message}", ex);
            }

            using (updater)
            {
                App.Log($"更新器已启动（PID {updater.Id}）");
                Progress(0.98, "等待更新器接手…");
                try
                {
                    await WaitForVerifiedHandoffAsync(
                        updater,
                        "更新脚本",
                        hasValidAck: () => TryReadUpdaterAck(updaterAckPath, updateId, _appDir),
                        readFailureMessage: () =>
                        {
                            var resText = ReadResultText();
                            if (string.IsNullOrWhiteSpace(resText)) return null;
                            var parsed = UpdateScript.ParseResult(resText);
                            return parsed.State is "candidate-invalid" or "backup-failed" or "rolled-back" or "rollback-failed"
                                ? UpdateScript.Describe(parsed)
                                : null;
                        },
                        hasExplicitSuccessResult: () => string.Equals(ReadResultText()?.Trim(), "ok", StringComparison.OrdinalIgnoreCase));
                }
                finally
                {
                    try { if (File.Exists(updaterAckPath)) File.Delete(updaterAckPath); } catch { }
                }
            }
            Progress(1, "马上重启…");
            try { _dispatch(_quit); }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"应用退出交接失败：{ex.Message}", ex);
            }
        }
        catch (Exception ex)
        {
            App.Log("更新失败: " + ex);
            _busy = false;
            var reason = ex is InvalidDataException or InvalidOperationException
                ? ex.Message
                : phase switch
                {
                    "download" => "网络不通，点一下再试",
                    "extract" => $"解压或校验更新包失败：{ex.Message}",
                    "handoff" => $"交接更新失败：{ex.Message}",
                    _ => $"更新未能启动：{ex.Message}",
                };
            _dispatch(() =>
            {
                if (_found is { } cur && string.Equals(cur.Tag, r.Tag, StringComparison.Ordinal))
                {
                    _retryCandidate = r;
                    _store.Upsert(new IslandActivity(Id, "update", "更新没成功", reason,
                        ActivityKind.Error, 60, DurationSeconds: 0, AppId: RetryActivityTag(r.Tag), Replace: true), sticky: true, quiet: true);
                }
                else
                {
                    _retryCandidate = null;
                    _store.Upsert(new IslandActivity(Id, "update", "更新没成功", reason,
                        ActivityKind.Error, 60, DurationSeconds: 0, Replace: true), sticky: true, quiet: true);
                }
            });
        }
    }
}
