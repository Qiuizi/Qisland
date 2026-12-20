using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Qisland.Core;

namespace Qisland.App;

/// <summary>
/// 真实 Windows 启动文件夹实现（仅用于便携版，绝不触碰 HKCU\...\Run、计划任务或 %APPDATA%\Qisland）。
/// </summary>
internal sealed class WindowsPortableStartupEnv(string exePath, string dataDir) : IPortableStartupEnv
{
    private const string StartupApprovedKey =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    public string ExePath { get; } = exePath;
    public string DataDir { get; } = dataDir;

    public string? StartupFolderPath
    {
        get
        {
            try
            {
                var p = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                return string.IsNullOrWhiteSpace(p) ? null : p;
            }
            catch { return null; }
        }
    }

    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);

    public string? ReadFile(string path)
    {
        if (!File.Exists(path))
        {
            // 区分「不存在」与「无权访问/路径异常」：只有确实不存在才返回 null，读取错误交给上层显示「状态待核实」。
            try { _ = File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }
        return File.ReadAllText(path, Encoding.UTF8);
    }

    public void WriteFile(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        if (!AtomicFile.TryWrite(path, Encoding.UTF8.GetBytes(content), out var error))
            throw new IOException(error ?? "atomic write failed");
    }

    public void DeleteFile(string path) => File.Delete(path);

    public PortableShortcutInfo? ReadShortcut(string shortcutPath)
    {
        if (!File.Exists(shortcutPath))
        {
            try { _ = File.GetAttributes(shortcutPath); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("WScript.Shell unavailable");
        object? shell = null;
        object? shortcut = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            dynamic s = shell!;
            shortcut = s.CreateShortcut(shortcutPath);
            dynamic lnk = shortcut;
            return new PortableShortcutInfo(
                ShortcutPath: shortcutPath,
                TargetPath: (string)(lnk.TargetPath ?? ""),
                Arguments: (string)(lnk.Arguments ?? ""),
                WorkingDirectory: (string)(lnk.WorkingDirectory ?? ""),
                Description: (string)(lnk.Description ?? ""));
        }
        finally
        {
            if (shortcut != null && Marshal.IsComObject(shortcut)) Marshal.ReleaseComObject(shortcut);
            if (shell != null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
        }
    }

    public void WriteShortcut(PortableShortcutInfo info)
    {
        var dir = Path.GetDirectoryName(info.ShortcutPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("WScript.Shell unavailable");
        object? shell = null;
        object? shortcut = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            dynamic s = shell!;
            shortcut = s.CreateShortcut(info.ShortcutPath);
            dynamic lnk = shortcut;
            lnk.TargetPath = info.TargetPath;
            lnk.Arguments = info.Arguments;
            lnk.WorkingDirectory = info.WorkingDirectory;
            lnk.Description = info.Description;
            lnk.Save();
        }
        finally
        {
            if (shortcut != null && Marshal.IsComObject(shortcut)) Marshal.ReleaseComObject(shortcut);
            if (shell != null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
        }
    }

    public bool? IsSystemDisabled(string shortcutFileName)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(StartupApprovedKey, writable: false);
        if (key == null) return null;
        var raw = key.GetValue(shortcutFileName);
        if (raw == null) return null;
        if (raw is byte[] bytes)
            return PortableAutostartPolicy.ParseStartupApproved(bytes);
        throw new InvalidDataException("StartupApproved value has unexpected format");
    }

    public void Log(string msg) => App.Log(msg);
}
