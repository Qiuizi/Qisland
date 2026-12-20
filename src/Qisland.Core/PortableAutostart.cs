using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Qisland.Core;

public enum PortableAutostartStatus
{
    Off,
    Enabled,
    PathChanged,
    DisabledBySystem,
    UnknownOwner,
    NeedsVerification,
}

public readonly record struct PortableShortcutInfo(
    string ShortcutPath,
    string TargetPath,
    string Arguments,
    string WorkingDirectory,
    string Description);

public readonly record struct PortableAutostartSnapshot(
    PortableAutostartStatus Status,
    bool Enabled,
    bool CanRepairPath,
    string ShortcutPath,
    string? RecordedTarget,
    string Message);

public readonly record struct PortableAutostartResult(
    bool Ok,
    PortableAutostartSnapshot Snapshot,
    string Message);

public sealed record PortableAutostartConfig(
    string InstanceId,
    bool DesiredEnabled,
    string LastShortcutName = "");

/// <summary>便携版自启环境抽象，便于用假启动目录、权限错误、系统禁用和无关快捷方式隔离测试。</summary>
public interface IPortableStartupEnv
{
    string ExePath { get; }
    string DataDir { get; }
    string? StartupFolderPath { get; }
    bool FileExists(string path);
    bool DirectoryExists(string path);
    string? ReadFile(string path);
    void WriteFile(string path, string content);
    void DeleteFile(string path);
    /// <summary>读取指定快捷方式；若不存在返回 null；读取失败/拒绝访问应抛异常。</summary>
    PortableShortcutInfo? ReadShortcut(string shortcutPath);
    /// <summary>创建或更新快捷方式；拒绝写入时抛 UnauthorizedAccessException / IOException。</summary>
    void WriteShortcut(PortableShortcutInfo info);
    /// <summary>读取 StartupApproved\StartupFolder 中该快捷方式是否被系统禁用（true=被禁用, false=未禁用, null=无记录或不可读）。</summary>
    bool? IsSystemDisabled(string shortcutFileName);
    void Log(string msg);
}

public static class PortableAutostartPolicy
{
    public const string ConfigFileName = "portable-autostart.json";
    public const string InstanceIdFileName = "portable-instance.id";
    public const string MarkerPrefix = "QislandPortable:";
    public const string AutostartArg = "--autostart";
    public const string NoAutostartArg = "--no-autostart";

    public static string ShortTag(string instanceId)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(instanceId));
        return Convert.ToHexString(bytes.AsSpan(0, 4)).ToLowerInvariant();
    }

    public static string ShortcutFileName(string instanceId) => $"Qisland Portable ({ShortTag(instanceId)}).lnk";

    public static string MarkerFor(string instanceId) => MarkerPrefix + instanceId;

    public static bool HasValidMarker(string? description, string instanceId)
    {
        if (string.IsNullOrWhiteSpace(description) || string.IsNullOrWhiteSpace(instanceId)) return false;
        return string.Equals(description.Trim(), MarkerFor(instanceId), StringComparison.Ordinal);
    }

    public static bool HasAutostartArg(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments)) return false;
        var tokens = arguments.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim('"'))
            .ToArray();
        // 严格校验：必须恰好包含 --autostart，且绝不能包含 --no-autostart。
        return tokens.Length == 1 && string.Equals(tokens[0], AutostartArg, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>仅构造并校验位于指定启动文件夹内的可信固定文件名路径，绝不信任外部篡改的路径。</summary>
    public static string? ResolveTrustedShortcutPath(string startupDir, string instanceId)
    {
        if (string.IsNullOrWhiteSpace(startupDir) || string.IsNullOrWhiteSpace(instanceId)) return null;
        try
        {
            var name = ShortcutFileName(instanceId);
            if (name.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0 || name.Contains(".."))
                return null;
            var fullDir = Path.GetFullPath(startupDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullPath = Path.GetFullPath(Path.Combine(fullDir, name));
            var parent = Path.GetDirectoryName(fullPath)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(parent, fullDir, StringComparison.OrdinalIgnoreCase) ? fullPath : null;
        }
        catch { return null; }
    }

    public static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var trimmed = path.Trim().Trim('"');
            return Path.GetFullPath(trimmed).TrimEnd('\\', '/');
        }
        catch { return null; }
    }

    public static bool SamePath(string? a, string? b)
    {
        var na = NormalizePath(a);
        var nb = NormalizePath(b);
        return na != null && nb != null && string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
    }

    public static string QuoteArg(string value)
    {
        var trimmed = value.Trim().Trim('"');
        return $"\"{trimmed}\"";
    }

    /// <summary>解析 StartupApproved\StartupFolder 的字节数组（首字节偶数=启用，奇数=系统禁用）。</summary>
    public static bool? ParseStartupApproved(byte[]? data)
    {
        if (data == null || data.Length == 0) return null;
        return (data[0] & 1) == 1;
    }

    public static bool IsAutostartLaunch(string[] args)
    {
        if (args.Any(a => string.Equals(a, NoAutostartArg, StringComparison.OrdinalIgnoreCase))) return false;
        return args.Any(a => string.Equals(a, AutostartArg, StringComparison.OrdinalIgnoreCase));
    }

    public static bool HasConflictingFlags(string[] args) =>
        args.Any(a => string.Equals(a, NoAutostartArg, StringComparison.OrdinalIgnoreCase)) &&
        args.Any(a => string.Equals(a, AutostartArg, StringComparison.OrdinalIgnoreCase));

    public static string StatusText(PortableAutostartStatus status) => status switch
    {
        PortableAutostartStatus.Enabled => "已开启",
        PortableAutostartStatus.Off => "已关闭",
        PortableAutostartStatus.PathChanged => "路径已变",
        PortableAutostartStatus.DisabledBySystem => "被系统禁用",
        PortableAutostartStatus.UnknownOwner => "状态待核实",
        _ => "状态待核实",
    };

    public static PortableAutostartConfig? ParseConfig(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty(nameof(PortableAutostartConfig.InstanceId), out var idEl)
                || idEl.ValueKind != JsonValueKind.String) return null;
            var id = idEl.GetString()?.Trim();
            if (string.IsNullOrEmpty(id)) return null;
            if (!root.TryGetProperty(nameof(PortableAutostartConfig.DesiredEnabled), out var desiredEl)
                || desiredEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
            var last = "";
            if (root.TryGetProperty(nameof(PortableAutostartConfig.LastShortcutName), out var lastEl))
            {
                if (lastEl.ValueKind == JsonValueKind.String) last = lastEl.GetString() ?? "";
                else if (lastEl.ValueKind != JsonValueKind.Null) return null;
            }
            return new PortableAutostartConfig(id, desiredEl.GetBoolean(), last);
        }
        catch { return null; }
    }

    public static string SerializeConfig(PortableAutostartConfig cfg) =>
        JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true });
}

/// <summary>
/// 便携版自启管理器（设置页与托盘共用同一实例，绝不触碰安装版 Run / 计划任务 / %APPDATA%\Qisland）。
/// 开关仅执行开启或关闭；路径修复走独立的 RepairPath。
/// </summary>
public sealed class PortableAutostartManager
{
    private readonly IPortableStartupEnv _env;
    private readonly object _gate = new();
    public event Action<PortableAutostartSnapshot>? Changed;

    public PortableAutostartManager(IPortableStartupEnv env) => _env = env;

    private string ConfigPath => Path.Combine(_env.DataDir, PortableAutostartPolicy.ConfigFileName);
    private string InstanceIdPath => Path.Combine(_env.DataDir, PortableAutostartPolicy.InstanceIdFileName);

    private bool TryReadConfig(out PortableAutostartConfig? config, out string? error, out string? raw)
    {
        error = null;
        raw = null;
        try
        {
            raw = _env.ReadFile(ConfigPath);
            if (raw == null)
            {
                config = null;
                return true;
            }
            config = PortableAutostartPolicy.ParseConfig(raw);
            if (config == null)
            {
                error = "自启配置格式无效";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            config = null;
            raw = null;
            error = $"无法读取自启配置（{ex.GetType().Name}）";
            return false;
        }
    }

    private bool TryReadExistingInstanceId(PortableAutostartConfig? cfg, out string? instanceId, out string? error)
    {
        error = null;
        instanceId = null;
        var cfgId = cfg?.InstanceId?.Trim();
        if (string.IsNullOrEmpty(cfgId)) cfgId = null;
        string? fileId = null;
        try
        {
            var raw = _env.ReadFile(InstanceIdPath);
            if (raw != null)
            {
                var trimmed = raw.Trim();
                if (trimmed.Length == 0)
                {
                    error = "实例标识文件为空";
                    return false;
                }
                fileId = trimmed;
            }
        }
        catch (Exception ex)
        {
            error = $"无法读取实例标识（{ex.GetType().Name}）";
            return false;
        }
        // 配置与独立实例标识文件同时存在时必须完全一致，避免把另一副本的配置套到本副本入口上。
        if (cfgId != null && fileId != null && !string.Equals(cfgId, fileId, StringComparison.Ordinal))
        {
            error = "配置中的实例标识与实例标识文件不一致";
            return false;
        }
        instanceId = cfgId ?? fileId;
        return true;
    }

    private void SaveConfig(PortableAutostartConfig cfg) =>
        _env.WriteFile(ConfigPath, PortableAutostartPolicy.SerializeConfig(cfg));

    private void RestoreShortcutQuietly(string lnkPath, PortableShortcutInfo? previous)
    {
        try
        {
            if (previous is { } prev) _env.WriteShortcut(prev);
            else _env.DeleteFile(lnkPath);
        }
        catch (Exception ex) { _env.Log("便携自启回滚失败: " + ex.Message); }
    }

    private void RestoreConfigQuietly(string? previousRaw)
    {
        try
        {
            if (previousRaw == null) _env.DeleteFile(ConfigPath);
            else _env.WriteFile(ConfigPath, previousRaw);
        }
        catch (Exception ex) { _env.Log("便携自启配置回滚失败: " + ex.Message); }
    }

    public PortableAutostartSnapshot Inspect()
    {
        lock (_gate) return InspectCore();
    }

    private PortableAutostartSnapshot InspectCore()
    {
        var startupDir = _env.StartupFolderPath;
        if (!TryReadConfig(out var cfg, out var cfgErr, out _))
            return new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, "", null,
                $"{cfgErr}，状态待核实");
        if (!TryReadExistingInstanceId(cfg, out var instanceId, out var idErr))
            return new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, "", null,
                $"{idErr}，状态待核实");
        if (instanceId == null)
        {
            if (cfg?.DesiredEnabled == true)
                return new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, "", null,
                    "配置显示已开启但缺少实例标识，状态待核实");
            return new PortableAutostartSnapshot(PortableAutostartStatus.Off, false, false, "", null, "已关闭");
        }

        if (string.IsNullOrWhiteSpace(startupDir))
            return new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, "", null,
                "无法获取当前用户启动文件夹路径，状态待核实");

        // 仅使用可信固定文件名并限制在启动目录内，绝不信任被篡改的 LastShortcutName。
        var lnkPath = PortableAutostartPolicy.ResolveTrustedShortcutPath(startupDir, instanceId);
        if (lnkPath == null)
            return new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, "", null,
                "启动项路径无效，状态待核实");
        var lnkName = Path.GetFileName(lnkPath);

        PortableShortcutInfo? info;
        try
        {
            info = _env.ReadShortcut(lnkPath);
        }
        catch (Exception ex)
        {
            return new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, lnkPath, null,
                $"无法读取启动项（{ex.GetType().Name}），状态待核实");
        }

        if (info == null)
        {
            if (cfg?.DesiredEnabled == true)
                return new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, lnkPath, null,
                    "未找到启动文件夹入口，状态待核实（可重新开启以创建）");
            return new PortableAutostartSnapshot(PortableAutostartStatus.Off, false, false, lnkPath, null, "已关闭");
        }

        var sc = info.Value;
        if (!PortableAutostartPolicy.HasValidMarker(sc.Description, instanceId))
        {
            return new PortableAutostartSnapshot(PortableAutostartStatus.UnknownOwner, false, false, lnkPath, sc.TargetPath,
                "启动文件夹中存在同名但归属不明的快捷方式，未覆盖也未另建入口");
        }

        bool? sysDisabled;
        try { sysDisabled = _env.IsSystemDisabled(lnkName); }
        catch (Exception ex)
        {
            return new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, lnkPath, sc.TargetPath,
                $"无法核实系统启用状态（{ex.GetType().Name}），状态待核实");
        }

        var expectedDir = Path.GetDirectoryName(PortableAutostartPolicy.NormalizePath(_env.ExePath)) ?? "";
        bool targetMatches = PortableAutostartPolicy.SamePath(sc.TargetPath, _env.ExePath)
                             && _env.FileExists(_env.ExePath);
        bool targetExists = !string.IsNullOrWhiteSpace(sc.TargetPath) && _env.FileExists(sc.TargetPath);
        bool workDirMatches = PortableAutostartPolicy.SamePath(sc.WorkingDirectory, expectedDir);
        bool argMatches = PortableAutostartPolicy.HasAutostartArg(sc.Arguments);

        // 整目录复制到新路径且旧副本 EXE 仍存在：保护旧副本快捷方式，拒绝接管、覆盖或误删。
        if (!targetMatches && targetExists)
        {
            return new PortableAutostartSnapshot(PortableAutostartStatus.UnknownOwner, false, false, lnkPath, sc.TargetPath,
                $"此启动项属于另一份仍存在的便携副本（{sc.TargetPath}），未接管也未修改");
        }

        if (sysDisabled == true)
        {
            var extra = !targetMatches ? "（且目标路径已变）" : "";
            return new PortableAutostartSnapshot(PortableAutostartStatus.DisabledBySystem, false, false,
                lnkPath, sc.TargetPath, $"被系统禁用{extra}，请在任务管理器“启动应用”中重新启用");
        }

        if (!targetMatches || !targetExists || !workDirMatches || !argMatches)
        {
            var detail = !targetExists
                ? $"目标已失效（{sc.TargetPath}），请点击“修复路径”"
                : $"参数或工作目录已变（当前指向 {sc.TargetPath}），请点击“修复路径”";
            return new PortableAutostartSnapshot(PortableAutostartStatus.PathChanged, false, true,
                lnkPath, sc.TargetPath, detail);
        }

        return new PortableAutostartSnapshot(PortableAutostartStatus.Enabled, true, false,
            lnkPath, sc.TargetPath, "已开启（登录 Windows 后自动启动当前副本）");
    }

    public PortableAutostartResult SetEnabled(bool enable)
    {
        PortableAutostartResult result;
        lock (_gate)
        {
            result = enable ? EnableCore() : DisableCore();
        }
        Changed?.Invoke(result.Snapshot);
        return result;
    }

    private PortableAutostartResult EnableCore()
    {
        var startupDir = _env.StartupFolderPath;
        if (string.IsNullOrWhiteSpace(startupDir))
        {
            var s = InspectCore();
            return new PortableAutostartResult(false, s, "无法定位当前用户启动文件夹");
        }

        if (!TryReadConfig(out var cfg, out var cfgErr, out var previousConfigRaw))
        {
            var s = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, "", null,
                $"{cfgErr}，状态待核实");
            return new PortableAutostartResult(false, s, s.Message);
        }

        if (!TryReadExistingInstanceId(cfg, out var instanceId, out var idErr))
        {
            var s = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, "", null,
                $"{idErr}，状态待核实");
            return new PortableAutostartResult(false, s, s.Message);
        }
        if (instanceId == null)
        {
            instanceId = Guid.NewGuid().ToString("N");
            try { _env.WriteFile(InstanceIdPath, instanceId); }
            catch (Exception ex)
            {
                var s = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, "", null,
                    $"写入实例标识失败（{ex.GetType().Name}）");
                return new PortableAutostartResult(false, s, s.Message);
            }
        }

        var lnkPath = PortableAutostartPolicy.ResolveTrustedShortcutPath(startupDir, instanceId);
        if (lnkPath == null)
        {
            var s = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, "", null,
                "启动项路径无效");
            return new PortableAutostartResult(false, s, s.Message);
        }
        var lnkName = Path.GetFileName(lnkPath);

        // 先检查是否已存在同名快捷方式：绝不覆盖归属不明或属于另一存活副本的快捷方式。
        PortableShortcutInfo? existing;
        try { existing = _env.ReadShortcut(lnkPath); }
        catch (Exception ex)
        {
            var s = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, lnkPath, null,
                $"无法检查现有启动项：{ex.GetType().Name}");
            return new PortableAutostartResult(false, s, s.Message);
        }

        if (existing is { } exInfo)
        {
            if (!PortableAutostartPolicy.HasValidMarker(exInfo.Description, instanceId))
            {
                var s = new PortableAutostartSnapshot(PortableAutostartStatus.UnknownOwner, false, false, lnkPath, exInfo.TargetPath,
                    "启动文件夹中已有同名但归属不明的快捷方式，已放弃创建且不会另建入口");
                return new PortableAutostartResult(false, s, s.Message);
            }
            if (!PortableAutostartPolicy.SamePath(exInfo.TargetPath, _env.ExePath) && _env.FileExists(exInfo.TargetPath))
            {
                var s = new PortableAutostartSnapshot(PortableAutostartStatus.UnknownOwner, false, false, lnkPath, exInfo.TargetPath,
                    $"此启动项属于另一份仍存在的便携副本（{exInfo.TargetPath}），已放弃覆盖");
                return new PortableAutostartResult(false, s, s.Message);
            }
        }

        // 若无法读取系统禁用状态或已被系统禁用，不宣称开启成功。
        bool? sysDisabled;
        try { sysDisabled = _env.IsSystemDisabled(lnkName); }
        catch (Exception ex)
        {
            var s = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, lnkPath, existing?.TargetPath,
                $"无法核实系统启用状态（{ex.GetType().Name}），状态待核实");
            return new PortableAutostartResult(false, s, s.Message);
        }
        if (sysDisabled == true)
        {
            var s = InspectCore();
            if (s.Status != PortableAutostartStatus.DisabledBySystem)
                s = new PortableAutostartSnapshot(PortableAutostartStatus.DisabledBySystem, false, false, lnkPath, existing?.TargetPath,
                    "启动项被系统禁用，未创建或修改入口，请在任务管理器“启动应用”中重新启用");
            return new PortableAutostartResult(false, s, s.Message);
        }

        var desired = BuildShortcut(lnkPath, instanceId);
        // 开关只负责「开 / 关」，绝不静默接管或改写已存在但路径/参数不一致的入口；路径修复走独立 RepairPath。
        bool identical = existing is { } cur
            && PortableAutostartPolicy.HasValidMarker(cur.Description, instanceId)
            && PortableAutostartPolicy.SamePath(cur.TargetPath, _env.ExePath)
            && PortableAutostartPolicy.SamePath(cur.WorkingDirectory, desired.WorkingDirectory)
            && PortableAutostartPolicy.HasAutostartArg(cur.Arguments)
            && _env.FileExists(_env.ExePath);
        if (existing != null && !identical)
        {
            var current = InspectCore();
            if (current.Status == PortableAutostartStatus.Enabled)
                return new PortableAutostartResult(true, current, current.Message);
            return new PortableAutostartResult(false, current,
                current.Status == PortableAutostartStatus.PathChanged
                    ? "启动项路径或参数已失效，请点击“修复路径”"
                    : current.Message);
        }
        // 幂等：已有完全一致且有效的本实例快捷方式则直接返回成功。
        if (identical)
        {
            try { SaveConfig(new PortableAutostartConfig(instanceId, true, lnkName)); }
            catch (Exception ex)
            {
                var s = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, lnkPath, existing?.TargetPath,
                    $"保存自启配置失败（{ex.GetType().Name}）");
                return new PortableAutostartResult(false, s, s.Message);
            }
            var okSnap = InspectCore();
            if (okSnap.Status != PortableAutostartStatus.Enabled)
            {
                RestoreConfigQuietly(previousConfigRaw);
                var rolled = InspectCore();
                return new PortableAutostartResult(false, rolled, $"校验未通过：{okSnap.Message}");
            }
            return new PortableAutostartResult(true, okSnap, okSnap.Message);
        }

        bool wroteShortcut = false;
        try
        {
            _env.WriteShortcut(desired);
            wroteShortcut = true;
            SaveConfig(new PortableAutostartConfig(instanceId, true, lnkName));
        }
        catch (Exception ex)
        {
            if (wroteShortcut) RestoreShortcutQuietly(lnkPath, existing);
            else if (existing == null)
            {
                try { if (_env.ReadShortcut(lnkPath) != null) RestoreShortcutQuietly(lnkPath, null); } catch { }
            }
            RestoreConfigQuietly(previousConfigRaw);
            var s = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, lnkPath, existing?.TargetPath,
                $"创建启动项失败（{ex.GetType().Name}）：{ex.Message}");
            _env.Log("便携自启开启失败（已回滚）: " + ex.Message);
            return new PortableAutostartResult(false, s, s.Message);
        }

        var verified = InspectCore();
        var ok = verified.Status == PortableAutostartStatus.Enabled;
        if (!ok)
        {
            RestoreShortcutQuietly(lnkPath, existing);
            RestoreConfigQuietly(previousConfigRaw);
            var rolledBack = InspectCore();
            return new PortableAutostartResult(false, rolledBack, $"创建后校验未通过：{verified.Message}");
        }
        return new PortableAutostartResult(true, verified, verified.Message);
    }

    private PortableAutostartResult DisableCore()
    {
        if (!TryReadConfig(out var cfg, out var cfgErr, out var previousConfigRaw))
        {
            var s = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, "", null,
                $"{cfgErr}，未修改启动项");
            return new PortableAutostartResult(false, s, s.Message);
        }
        if (!TryReadExistingInstanceId(cfg, out var instanceId, out var idErr))
        {
            var s = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, "", null,
                $"{idErr}，未修改启动项");
            return new PortableAutostartResult(false, s, s.Message);
        }
        if (instanceId == null)
            return new PortableAutostartResult(true, InspectCore(), "已关闭");

        var startupDir = _env.StartupFolderPath;
        if (string.IsNullOrWhiteSpace(startupDir))
        {
            var s = InspectCore();
            return new PortableAutostartResult(false, s, "无法定位当前用户启动文件夹，未删除");
        }

        var lnkPath = PortableAutostartPolicy.ResolveTrustedShortcutPath(startupDir, instanceId);
        if (lnkPath == null)
        {
            var s = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, "", null,
                "启动项路径无效，未删除");
            return new PortableAutostartResult(false, s, s.Message);
        }
        var lnkName = Path.GetFileName(lnkPath);

        PortableShortcutInfo? existing;
        try { existing = _env.ReadShortcut(lnkPath); }
        catch (Exception ex)
        {
            var s = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, lnkPath, null,
                $"无法核实启动项归属（{ex.GetType().Name}），未删除");
            return new PortableAutostartResult(false, s, s.Message);
        }

        if (existing is { } info)
        {
            if (!PortableAutostartPolicy.HasValidMarker(info.Description, instanceId))
            {
                var s = new PortableAutostartSnapshot(PortableAutostartStatus.UnknownOwner, false, false, lnkPath, info.TargetPath,
                    "启动项归属不明，拒绝删除他人快捷方式");
                return new PortableAutostartResult(false, s, s.Message);
            }
            if (!PortableAutostartPolicy.SamePath(info.TargetPath, _env.ExePath) && _env.FileExists(info.TargetPath))
            {
                var s = new PortableAutostartSnapshot(PortableAutostartStatus.UnknownOwner, false, false, lnkPath, info.TargetPath,
                    $"此启动项属于另一份仍存在的便携副本（{info.TargetPath}），拒绝误删");
                return new PortableAutostartResult(false, s, s.Message);
            }
        }

        bool deletedShortcut = false;
        try
        {
            if (existing != null)
            {
                _env.DeleteFile(lnkPath);
                deletedShortcut = true;
            }
            SaveConfig(new PortableAutostartConfig(instanceId, false, lnkName));
        }
        catch (Exception ex)
        {
            if (deletedShortcut && existing is { } prev) RestoreShortcutQuietly(lnkPath, prev);
            RestoreConfigQuietly(previousConfigRaw);
            var s = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false, lnkPath, existing?.TargetPath,
                $"关闭自启失败（{ex.GetType().Name}）：{ex.Message}");
            _env.Log("便携自启关闭失败（已回滚）: " + ex.Message);
            return new PortableAutostartResult(false, s, s.Message);
        }

        var verified = InspectCore();
        var ok = verified.Status == PortableAutostartStatus.Off;
        if (!ok)
        {
            RestoreShortcutQuietly(lnkPath, existing);
            RestoreConfigQuietly(previousConfigRaw);
            var rolledBack = InspectCore();
            return new PortableAutostartResult(false, rolledBack, $"关闭后校验未通过：{verified.Message}");
        }
        return new PortableAutostartResult(true, verified, "已关闭");
    }

    /// <summary>独立“修复路径”动作：仅在归属本实例且旧目标已失效时重写快捷方式，失败可回滚。</summary>
    public PortableAutostartResult RepairPath()
    {
        PortableAutostartResult result;
        lock (_gate)
        {
            var before = InspectCore();
            if (before.Status == PortableAutostartStatus.UnknownOwner)
                result = new PortableAutostartResult(false, before, before.Message);
            else if (before.Status == PortableAutostartStatus.DisabledBySystem)
                result = new PortableAutostartResult(false, before, "启动项被系统禁用，请先在任务管理器启用后再修复");
            else if (before.Status == PortableAutostartStatus.NeedsVerification)
                result = new PortableAutostartResult(false, before, before.Message);
            else if (before.Status != PortableAutostartStatus.PathChanged)
                result = new PortableAutostartResult(before.Status == PortableAutostartStatus.Enabled, before,
                    before.Status == PortableAutostartStatus.Enabled ? "路径已正确，无需修复" : "当前未开启自启，无需修复");
            else
            {
                if (!TryReadConfig(out var cfg, out var cfgErr, out var previousConfigRaw))
                {
                    var failCfg = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false,
                        before.ShortcutPath, before.RecordedTarget, $"{cfgErr}，未修改启动项");
                    result = new PortableAutostartResult(false, failCfg, failCfg.Message);
                }
                else if (!TryReadExistingInstanceId(cfg, out var instanceId, out var idErr) || instanceId == null)
                {
                    var failId = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false,
                        before.ShortcutPath, before.RecordedTarget, $"{idErr ?? "缺少实例标识"}，未修改启动项");
                    result = new PortableAutostartResult(false, failId, failId.Message);
                }
                else
                {
                    var lnkPath = before.ShortcutPath;
                    var lnkName = Path.GetFileName(lnkPath);
                    PortableAutostartResult? stopped = null;
                    PortableShortcutInfo verifiedOld = default;
                    try
                    {
                        var fresh = _env.ReadShortcut(lnkPath);
                        if (fresh == null)
                        {
                            var actual = InspectCore();
                            stopped = new PortableAutostartResult(false, actual,
                                $"启动项在修复前已消失，未修改：{actual.Message}");
                        }
                        else verifiedOld = fresh.Value;
                    }
                    catch (Exception ex)
                    {
                        var unknown = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false,
                            lnkPath, before.RecordedTarget, $"无法重新核实启动项（{ex.GetType().Name}），未修改：{ex.Message}");
                        stopped = new PortableAutostartResult(false, unknown, unknown.Message);
                    }

                    if (stopped == null)
                    {
                        if (!PortableAutostartPolicy.HasValidMarker(verifiedOld.Description, instanceId!))
                        {
                            var actual = InspectCore();
                            stopped = new PortableAutostartResult(false, actual,
                                $"启动项归属在修复前已变化，未修改：{actual.Message}");
                        }
                        else
                        {
                            bool? sysDisabled = null;
                            bool sysReadFailed = false;
                            string? sysErr = null;
                            try { sysDisabled = _env.IsSystemDisabled(lnkName); }
                            catch (Exception ex) { sysReadFailed = true; sysErr = ex.GetType().Name; }
                            if (sysReadFailed)
                            {
                                var unknown = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, false,
                                    lnkPath, verifiedOld.TargetPath, $"无法核实启动项系统状态（{sysErr}），未修改");
                                stopped = new PortableAutostartResult(false, unknown, unknown.Message);
                            }
                            else if (sysDisabled == true)
                            {
                                var actual = InspectCore();
                                stopped = new PortableAutostartResult(false, actual,
                                    $"启动项在修复前已被系统禁用，未修改：{actual.Message}");
                            }
                        }
                    }

                    if (stopped == null)
                    {
                        var expectedDir = Path.GetDirectoryName(PortableAutostartPolicy.NormalizePath(_env.ExePath)) ?? "";
                        bool targetMatches = PortableAutostartPolicy.SamePath(verifiedOld.TargetPath, _env.ExePath)
                                             && _env.FileExists(_env.ExePath);
                        bool targetExists = !string.IsNullOrWhiteSpace(verifiedOld.TargetPath) && _env.FileExists(verifiedOld.TargetPath);
                        bool workDirMatches = PortableAutostartPolicy.SamePath(verifiedOld.WorkingDirectory, expectedDir);
                        bool argMatches = PortableAutostartPolicy.HasAutostartArg(verifiedOld.Arguments);
                        if (!targetMatches && targetExists)
                        {
                            var actual = InspectCore();
                            stopped = new PortableAutostartResult(false, actual,
                                $"启动项在修复前已指向另一份仍存在的副本，未修改：{actual.Message}");
                        }
                        else if (targetMatches && workDirMatches && argMatches)
                        {
                            var actual = InspectCore();
                            stopped = new PortableAutostartResult(false, actual,
                                $"启动项在修复前已恢复为已开启，未修改：{actual.Message}");
                        }
                    }

                    if (stopped != null)
                    {
                        result = stopped.Value;
                    }
                    else
                    {
                        // 写入和回滚只使用刚刚核实过的原入口快照，绝不把无法读取的状态当作空入口删除。
                        var previous = verifiedOld;
                        bool wrote = false;
                        try
                        {
                            wrote = true;
                            _env.WriteShortcut(BuildShortcut(lnkPath, instanceId!));
                            SaveConfig(new PortableAutostartConfig(instanceId!, true, lnkName));
                            var after = InspectCore();
                            if (after.Status != PortableAutostartStatus.Enabled)
                            {
                                if (wrote) RestoreShortcutQuietly(lnkPath, previous);
                                RestoreConfigQuietly(previousConfigRaw);
                                var rolledBack = InspectCore();
                                result = new PortableAutostartResult(false, rolledBack, $"修复后校验未通过：{after.Message}");
                            }
                            else
                            {
                                result = new PortableAutostartResult(true, after, "路径已修复，下次登录生效");
                            }
                        }
                        catch (Exception ex)
                        {
                            if (wrote) RestoreShortcutQuietly(lnkPath, previous);
                            RestoreConfigQuietly(previousConfigRaw);
                            var fail = new PortableAutostartSnapshot(PortableAutostartStatus.NeedsVerification, false, true,
                                lnkPath, before.RecordedTarget, $"修复路径失败（{ex.GetType().Name}）：{ex.Message}");
                            result = new PortableAutostartResult(false, fail, fail.Message);
                        }
                    }
                }
            }
        }
        Changed?.Invoke(result.Snapshot);
        return result;
    }

    /// <summary>本次以 --autostart 启动时，核实是否确实处于已开启状态；否则不应继续运行。</summary>
    public bool ShouldSuppressAutostartLaunch(string[] args)
    {
        if (!PortableAutostartPolicy.IsAutostartLaunch(args)) return false;
        var snap = Inspect();
        return snap.Status != PortableAutostartStatus.Enabled;
    }

    private PortableShortcutInfo BuildShortcut(string lnkPath, string instanceId)
    {
        var exe = PortableAutostartPolicy.NormalizePath(_env.ExePath) ?? _env.ExePath;
        var workDir = Path.GetDirectoryName(exe) ?? "";
        return new PortableShortcutInfo(
            ShortcutPath: lnkPath,
            TargetPath: exe,
            Arguments: PortableAutostartPolicy.AutostartArg,
            WorkingDirectory: workDir,
            Description: PortableAutostartPolicy.MarkerFor(instanceId));
    }
}
