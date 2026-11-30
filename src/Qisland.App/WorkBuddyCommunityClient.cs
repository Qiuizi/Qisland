using System.Diagnostics;
using System.IO;
using Qisland.Core;

namespace Qisland.App;

/// <summary>The bundled v1.0.2 desktop engine is used only after the separate automatic-claim opt-in.</summary>
internal sealed class WorkBuddyCommunityClient(IWorkBuddyClient readOnly) : IWorkBuddyClient
{
    private string? _view;
    private string? _day;
    public bool IsEnabled() => readOnly.IsEnabled();
    private bool AutoEnabled => IsEnabled() && Features.On(Features.WorkBuddyAutoClaim);

    public WorkBuddyObservation ReadToday(CancellationToken ct)
    {
        _view = null;
        if (!AutoEnabled) return readOnly.ReadToday(ct);
        _day = WorkBuddyCheckinEngine.ActivityDay(DateTime.UtcNow);
        var result = Run("Probe", _day, null, ct);
        _view = result.View;
        if (result.Status == "unavailable" && readOnly.ReadToday(ct) is { Status: WorkBuddyProbeStatus.AlreadyClaimed } observed)
            return observed;
        return result.Status switch
        {
            "already" => new(WorkBuddyProbeStatus.AlreadyClaimed, _day, Detail: "今日已领取"),
            "claimable" => new(WorkBuddyProbeStatus.Claimable, _day, Detail: "今日待领取"),
            _ => new(WorkBuddyProbeStatus.TransientError, _day, Detail: "未读到当前加油站卡片，等待下次检查"),
        };
    }

    public WorkBuddyClaimResult ClaimOnce(string? expectedAccountTag, CancellationToken ct)
    {
        if (!AutoEnabled) return new(WorkBuddyClaimOutcome.UserDisabledBeforeInvoke, false);
        if (_view == null || _day == null || _day != WorkBuddyCheckinEngine.ActivityDay(DateTime.UtcNow))
            return new(WorkBuddyClaimOutcome.AbortedBeforeInvoke, false);
        var result = Run("Claim", _day, _view, ct);
        if (result.PossiblyClicked) return new(WorkBuddyClaimOutcome.UncertainAfterInvoke, true);
        return new(WorkBuddyClaimOutcome.AbortedBeforeInvoke, false, "点击前活动卡或窗口已变化，等待重新检查");
    }

    private sealed record ScriptResult(string Status, string? View = null, bool PossiblyClicked = false);

    private static ScriptResult Run(string action, string day, string? view, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var script = Path.Combine(AppContext.BaseDirectory, "integrations", "workbuddy-checkin", "Qisland-Checkin.ps1");
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(powershell)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script,
            "-Action", action, "-ActivityDay", day, "-DataDirectory", App.DataDir, "-OwnerPid", Environment.ProcessId.ToString() })
            start.ArgumentList.Add(arg);
        if (view != null) { start.ArgumentList.Add("-ExpectedView"); start.ArgumentList.Add(view); }
        if (Launcher.ExePath(WorkBuddyCheckinService.Source) is { } exe && Path.GetExtension(exe).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add("-ClientExe");
            start.ArgumentList.Add(exe);
        }
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            App.Log("WorkBuddy 社区引擎启动失败：" + e.GetType().Name);
            return new("unavailable");
        }
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        try { process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            process.WaitForExit();
        }
        var lines = output.GetAwaiter().GetResult().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        _ = errors.GetAwaiter().GetResult();
        var tokens = lines.Where(l => l.StartsWith("QISLAND|", StringComparison.Ordinal)).Select(l => l.Split('|')).ToArray();
        var last = tokens.LastOrDefault();
        var status = last is { Length: 3 } ? last[1] : "unknown";
        // A crash or lost output after starting a submission cannot prove that no click happened.
        var possiblyClicked = action == "Claim" && (tokens.Any(t => t.Length > 1 && t[1] == "invoking") || status is "submitted" or "unknown");
        App.Log($"WorkBuddy 社区引擎 {action} -> {status}");
        return new(status, last is { Length: 3 } && last[2].Length == 64 ? last[2] : null, possiblyClicked);
    }
}
