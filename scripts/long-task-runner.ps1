# 真实、可复现的长任务推送示例：复用 Qisland 现有 /v1/island/push（断连时自动回退 inbox/*.json）
# 示范运行中（running）、成功（success）、失败（error）三种状态，供「长任务进度监控」卡片与灵动岛实时展示。
param(
    [ValidateSet("success", "fail", "both", "custom")]
    [string]$Scenario = "both",
    [string]$TaskId = "long-task-demo",
    [string]$TaskName = "Qisland 本地验证任务",
    [string]$Command = "",
    [int]$Port = 0
)

$ErrorActionPreference = "Stop"
if ($Port -le 0) {
    $Port = if ($env:QISLAND_PORT) { [int]$env:QISLAND_PORT } else { 9840 }
}

function Get-QislandHeaders {
    $headers = @{ "Content-Type" = "application/json; charset=utf-8" }
    $token = $env:QISLAND_TOKEN
    if (-not $token) {
        $tokenFile = if ($env:QISLAND_API_TOKEN_FILE) { $env:QISLAND_API_TOKEN_FILE } else { Join-Path $env:APPDATA "Qisland\api-token.txt" }
        if (Test-Path -LiteralPath $tokenFile -PathType Leaf) {
            $token = ([IO.File]::ReadAllText($tokenFile, [Text.Encoding]::UTF8)).Trim()
        }
    }
    if ($token) {
        $headers["X-Qisland-Token"] = $token
        $headers["X-WinIslands-Token"] = $token
    }
    return $headers
}

function Send-TaskState {
    param(
        [string]$Id,
        [string]$Type,
        [string]$Title,
        [string]$Subtitle,
        [string]$Body,
        [double]$Progress,
        [int]$DurationSeconds,
        [string]$Priority = "normal"
    )
    $payload = @{
        "`$type" = "push"
        id = $Id
        source = "long-task-watch"
        type = $Type
        priority = $Priority
        title = $Title
        subtitle = $Subtitle
        body = $Body
        progress = [Math]::Round([Math]::Clamp($Progress, 0.0, 1.0), 3)
        duration_seconds = $DurationSeconds
    } | ConvertTo-Json -Compress
    $headers = Get-QislandHeaders
    $uri = "http://127.0.0.1:$Port/v1/island/push"
    try {
        Invoke-RestMethod -Uri $uri -Method Post -Headers $headers -Body ([Text.Encoding]::UTF8.GetBytes($payload)) -TimeoutSec 4 | Out-Null
    } catch {
        $dir = Join-Path $env:APPDATA "Qisland\inbox"
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
        $name = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds().ToString() + "-" + [guid]::NewGuid().ToString("N") + ".json"
        [IO.File]::WriteAllText((Join-Path $dir $name), $payload, (New-Object Text.UTF8Encoding $false))
    }
}

function Invoke-TrackedProcess {
    param(
        [string]$Id,
        [string]$Name,
        [string]$CmdLine
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Send-TaskState -Id $Id -Type "running" -Title $Name -Subtitle "运行中 · 准备环境" -Body $CmdLine -Progress 0.15 -DurationSeconds 300
    Start-Sleep -Milliseconds 350

    $psi = [Diagnostics.ProcessStartInfo]::new("cmd.exe", "/d /c $CmdLine")
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $proc = [Diagnostics.Process]::Start($psi)

    Send-TaskState -Id $Id -Type "running" -Title $Name -Subtitle "运行中 · 执行子进程 (PID $($proc.Id))" -Body "正在执行并等待命令返回…" -Progress 0.55 -DurationSeconds 300
    $stdout = $proc.StandardOutput.ReadToEnd()
    $stderr = $proc.StandardError.ReadToEnd()
    $proc.WaitForExit()
    $sw.Stop()

    $elapsed = "{0:0.00}s" -f $sw.Elapsed.TotalSeconds
    if ($proc.ExitCode -eq 0) {
        $tail = ($stdout -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -Last 1)
        if (-not $tail) { $tail = "所有步骤已完成" }
        Send-TaskState -Id $Id -Type "success" -Title "$Name 完成" -Subtitle "成功 · 耗时 $elapsed" -Body $tail -Progress 1.0 -DurationSeconds 30
        Write-Output "[$Id] SUCCESS ($elapsed): $tail"
        return 0
    } else {
        $errLine = ($stderr -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -Last 1)
        if (-not $errLine) { $errLine = ($stdout -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -Last 1) }
        if (-not $errLine) { $errLine = "进程返回非零退出码 $($proc.ExitCode)" }
        Send-TaskState -Id $Id -Type "error" -Priority "high" -Title "$Name 失败" -Subtitle "失败 · 退出码 $($proc.ExitCode) ($elapsed)" -Body $errLine -Progress 1.0 -DurationSeconds 45
        Write-Output "[$Id] ERROR exit=$($proc.ExitCode) ($elapsed): $errLine"
        return $proc.ExitCode
    }
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$okCmd = "dotnet --version && python --version && if exist `"$repoRoot\.git`" (git -C `"$repoRoot`" status -s) else (echo standalone-ok)"
$failCmd = "echo 校验失败：缺少必需的签名产物 >&2 && exit 2"

if ($Scenario -eq "custom") {
    if ([string]::IsNullOrWhiteSpace($Command)) { throw "Scenario=custom 时必须提供 -Command" }
    exit (Invoke-TrackedProcess -Id $TaskId -Name $TaskName -CmdLine $Command)
}
elseif ($Scenario -eq "success") {
    exit (Invoke-TrackedProcess -Id $TaskId -Name $TaskName -CmdLine $okCmd)
}
elseif ($Scenario -eq "fail") {
    exit (Invoke-TrackedProcess -Id $TaskId -Name $TaskName -CmdLine $failCmd)
}
else {
    $c1 = Invoke-TrackedProcess -Id "$TaskId-ok" -Name "$TaskName（成功示例）" -CmdLine $okCmd
    Start-Sleep -Milliseconds 300
    $c2 = Invoke-TrackedProcess -Id "$TaskId-fail" -Name "$TaskName（失败示例）" -CmdLine $failCmd
    Write-Output "Demo finished: okExit=$c1 failExit=$c2"
    exit 0
}
