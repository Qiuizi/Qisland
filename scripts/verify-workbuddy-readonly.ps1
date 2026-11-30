# 一键在真实交互桌面执行 WorkBuddy 只读验收对照测试（普通聊天页 → Buddy 加油站）：
# 1. 正常退出已有 Qisland 并启动最新 Release（可选 -Build 先重新编译 Release）。
# 2. 通过 Windows UI Automation 操作真实「Qisland 设置」界面并触发两次「检查状态」。
# 3. 严格只读：绝不点击「立即领取/去领取/确认」，绝不篡改 workbuddy-checkin.json，绝不保存或打印聊天原文。
# 4. 按时间关联每次截图尺寸、OCR 行数、锚点、区域、stage 和 read/claim，并输出验收报告。
[CmdletBinding()]
param(
    [switch]$Build,
    [switch]$SkipRestart,
    [switch]$SelfCheck,
    [string]$ReportPath = ""
)

$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path $PSScriptRoot -Parent
$ReleaseExe = Join-Path $RepoRoot "src\Qisland.App\bin\Release\net8.0-windows10.0.19041.0\Qisland.exe"
$DataDir = Join-Path $env:APPDATA "Qisland"
$LogPath = Join-Path $DataDir "qisland.log"
$StatePath = Join-Path $DataDir "workbuddy-checkin.json"
$FeatureOnPath = Join-Path $DataDir "features\workbuddy-checkin.on"
if (-not $SelfCheck -and (Test-Path -LiteralPath (Join-Path $DataDir "features\workbuddy-auto-claim.on"))) {
    throw "只读验收需要先在 WorkBuddy 设置中关闭「自动领取积分」。"
}

function Parse-WorkBuddyCheckLogWindow {
    param(
        [string[]]$AddedLines,
        [datetime]$AfterTime
    )

    $triggerTime = $null
    $winCount = $null
    $winSize = $null
    $ocrLines = $null
    $anchors = $null
    $panelLines = $null
    $stage = $null
    $readCalls = $null
    $claimCalls = $null
    $phase = $null
    $summary = $null
    $skippedReason = $null

    foreach ($line in $AddedLines) {
        if ($line -match '^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})\s+(.*)$') {
            $lineTs = $Matches[1]
            $msg = $Matches[2]
            $ts = [datetime]::MinValue
            if ([datetime]::TryParseExact($lineTs, 'yyyy-MM-dd HH:mm:ss', [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::None, [ref]$ts)) {
                if ($ts -lt $AfterTime.AddSeconds(-1)) { continue }
            }
            if ($msg -match '^WorkBuddy 检查触发\(手动\):') {
                $triggerTime = $lineTs
            } elseif ($msg -match '^WorkBuddy 检查跳过\(手动\):\s*(.+)$') {
                $skippedReason = $Matches[1]
            } elseif ($msg -match '^WorkBuddy 窗口读取:\s*窗口\s*(\d+)\s*个，截取\s*(\d+x\d+)，OCR\s*识别\s*(\d+)\s*行，锚点\s*(\d+)，区域\s*(\d+)\s*->\s*([a-z_]+)$') {
                $winCount = [int]$Matches[1]
                $winSize = $Matches[2]
                $ocrLines = [int]$Matches[3]
                $anchors = [int]$Matches[4]
                $panelLines = [int]$Matches[5]
                $stage = $Matches[6]
            } elseif ($msg -match '^WorkBuddy 窗口读取:\s*已截取\s*(\d+x\d+)\s*窗口，OCR\s*识别\s*(\d+)\s*行$') {
                $winCount = 1
                $winSize = $Matches[1]
                $ocrLines = [int]$Matches[2]
            } elseif ($msg -match '^WorkBuddy 检查\(手动\):\s*read=(\d+)\s+claim=(\d+)\s*->\s*([A-Za-z0-9_]+)\s*·\s*(.+)$') {
                $readCalls = [int]$Matches[1]
                $claimCalls = [int]$Matches[2]
                $phase = $Matches[3]
                $summary = $Matches[4]
            }
        }
    }

    [pscustomobject]@{
        TriggerTime   = $triggerTime
        WindowCount   = $winCount
        CaptureSize   = $winSize
        OcrLines      = $ocrLines
        AnchorCount   = $anchors
        PanelLines    = $panelLines
        Stage         = $stage
        ReadCalls     = $readCalls
        ClaimCalls    = $claimCalls
        Phase         = $phase
        Summary       = $summary
        SkippedReason = $skippedReason
    }
}

function Evaluate-ReadOnlyVerification {
    param(
        [pscustomobject]$Group1,
        [pscustomobject]$Group2,
        [string]$ExpectedPanelKind # "AlreadyClaimed" | "Claimable"
    )

    $g1Ok = ($null -ne $Group1.TriggerTime) `
        -and ($null -ne $Group1.CaptureSize) `
        -and ($Group1.OcrLines -gt 0) `
        -and ($Group1.ReadCalls -eq 1) `
        -and ($Group1.ClaimCalls -eq 0) `
        -and ($Group1.Phase -eq "PendingRuleVerification") `
        -and ($Group1.Summary -match '请打开.*Buddy 加油站')

    $g2Base = ($null -ne $Group2.TriggerTime) `
        -and ($null -ne $Group2.CaptureSize) `
        -and ($Group2.OcrLines -gt 0) `
        -and ($Group2.ReadCalls -eq 1) `
        -and ($Group2.ClaimCalls -eq 0)

    $g2Ok = $false
    if ($ExpectedPanelKind -eq "AlreadyClaimed") {
        $g2Ok = $g2Base -and ($Group2.Phase -eq "ConfirmedAlready")
    } elseif ($ExpectedPanelKind -eq "Claimable") {
        $g2Ok = $g2Base -and ($Group2.Phase -eq "PendingRuleVerification") -and ($Group2.Summary -match '待领状态')
    }

    $firstFailure = $null
    if (-not $g1Ok) {
        if ($null -eq $Group1.TriggerTime) { $firstFailure = "Group1 缺失「WorkBuddy 检查触发(手动)」" }
        elseif ($null -eq $Group1.CaptureSize -or $Group1.OcrLines -le 0) { $firstFailure = "Group1 缺失有效「WorkBuddy 窗口读取」或 OCR 行数为 0" }
        elseif ($Group1.ReadCalls -ne 1 -or $Group1.ClaimCalls -ne 0) { $firstFailure = "Group1 read/claim 不等于 1/0" }
        else { $firstFailure = "Group1 状态未提示打开「Buddy 加油站」: $($Group1.Phase) · $($Group1.Summary)" }
    } elseif (-not $g2Ok) {
        if ($null -eq $Group2.TriggerTime) { $firstFailure = "Group2 缺失「WorkBuddy 检查触发(手动)」" }
        elseif ($null -eq $Group2.CaptureSize -or $Group2.OcrLines -le 0) { $firstFailure = "Group2 缺失有效「WorkBuddy 窗口读取」或 OCR 行数为 0" }
        elseif ($Group2.ReadCalls -ne 1 -or $Group2.ClaimCalls -ne 0) { $firstFailure = "Group2 read/claim 不等于 1/0" }
        else { $firstFailure = "Group2 页面期望=$ExpectedPanelKind，但日志结果=$($Group2.Phase) stage=$($Group2.Stage) anchor=$($Group2.AnchorCount) panel=$($Group2.PanelLines) · $($Group2.Summary)" }
    }

    [pscustomobject]@{
        Group1Pass   = $g1Ok
        Group2Pass   = $g2Ok
        AllPassed    = ($g1Ok -and $g2Ok)
        FirstFailure = $firstFailure
    }
}

if ($SelfCheck) {
    $t0 = [datetime]::ParseExact("2026-11-29 23:20:00", "yyyy-MM-dd HH:mm:ss", [System.Globalization.CultureInfo]::InvariantCulture)
    $sample1 = @(
        "2026-11-29 23:20:01 WorkBuddy 检查触发(手动): 开始读取状态",
        "2026-11-29 23:20:01 WorkBuddy 窗口读取: 窗口 1 个，截取 3866x2186，OCR 识别 58 行，锚点 0，区域 0 -> no_anchor",
        "2026-11-29 23:20:01 WorkBuddy 检查(手动): read=1 claim=0 -> PendingRuleVerification · 请打开「Buddy 加油站」后重新检查"
    )
    $sample2 = @(
        "2026-11-29 23:20:10 WorkBuddy 检查触发(手动): 开始读取状态",
        "2026-11-29 23:20:10 WorkBuddy 窗口读取: 窗口 1 个，截取 3866x2186，OCR 识别 68 行，锚点 1，区域 9 -> already_claimed",
        "2026-11-29 23:20:10 WorkBuddy 检查(手动): read=1 claim=0 -> ConfirmedAlready · 今日已领取"
    )
    $p1 = Parse-WorkBuddyCheckLogWindow -AddedLines $sample1 -AfterTime $t0
    $p2 = Parse-WorkBuddyCheckLogWindow -AddedLines $sample2 -AfterTime $t0
    $evalOk = Evaluate-ReadOnlyVerification -Group1 $p1 -Group2 $p2 -ExpectedPanelKind "AlreadyClaimed"
    if (-not $evalOk.AllPassed) { throw "SelfCheck 阳性对照失败: $($evalOk.FirstFailure)" }

    $badSample2 = @(
        "2026-11-29 23:20:20 WorkBuddy 检查触发(手动): 开始读取状态",
        "2026-11-29 23:20:20 WorkBuddy 窗口读取: 窗口 1 个，截取 3866x2186，OCR 识别 60 行，锚点 0，区域 0 -> no_anchor",
        "2026-11-29 23:20:20 WorkBuddy 检查(手动): read=1 claim=0 -> PendingRuleVerification · 请打开「Buddy 加油站」后重新检查"
    )
    $pBad2 = Parse-WorkBuddyCheckLogWindow -AddedLines $badSample2 -AfterTime $t0
    $evalBad = Evaluate-ReadOnlyVerification -Group1 $p1 -Group2 $pBad2 -ExpectedPanelKind "AlreadyClaimed"
    if ($evalBad.AllPassed -or -not ($evalBad.FirstFailure -match 'Group2')) { throw "SelfCheck 阴性对照未拦截失败用例" }

    Write-Host "VERIFY_SCRIPT_SELFCHECK_OK"
}

# WinRT OCR 与 UIA 在 Windows PowerShell 5.1 下开箱可用；若用户在 pwsh 7 调用，自动切入 powershell.exe 执行（含 WinRT 自检）
if ($PSVersionTable.PSEdition -eq 'Core') {
    $argsList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath)
    if ($Build) { $argsList += '-Build' }
    if ($SkipRestart) { $argsList += '-SkipRestart' }
    if ($SelfCheck) { $argsList += '-SelfCheck' }
    if ($ReportPath) { $argsList += @('-ReportPath', $ReportPath) }
    & powershell.exe @argsList
    exit $LASTEXITCODE
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Runtime.WindowsRuntime
$asTaskGeneric = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and
    $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
})[0]

function Await-WinRt {
    param($WinRtTask, $ResultType)
    $asTask = $asTaskGeneric.MakeGenericMethod($ResultType)
    $netTask = $asTask.Invoke($null, @($WinRtTask))
    $netTask.Wait(-1) | Out-Null
    return $netTask.Result
}

$null = [Windows.Storage.Streams.IRandomAccessStream, Windows.Storage.Streams, ContentType = WindowsRuntime]
$null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics, ContentType = WindowsRuntime]
$null = [Windows.Graphics.Imaging.SoftwareBitmap, Windows.Graphics, ContentType = WindowsRuntime]
$null = [Windows.Graphics.Imaging.BitmapPixelFormat, Windows.Graphics, ContentType = WindowsRuntime]
$null = [Windows.Graphics.Imaging.BitmapAlphaMode, Windows.Graphics, ContentType = WindowsRuntime]
$null = [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType = WindowsRuntime]
$null = [Windows.Globalization.Language, Windows.Globalization, ContentType = WindowsRuntime]

function Convert-BitmapToOcrLines {
    param(
        [System.Drawing.Bitmap]$Bitmap,
        [int]$Left = 0,
        [int]$Top = 0
    )
    $ms = New-Object System.IO.MemoryStream
    try {
        $Bitmap.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $ms.Position = 0
        $ras = [System.IO.WindowsRuntimeStreamExtensions]::AsRandomAccessStream($ms)
        try {
            $dec = Await-WinRt ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($ras)) ([Windows.Graphics.Imaging.BitmapDecoder])
            $sb = Await-WinRt ($dec.GetSoftwareBitmapAsync([Windows.Graphics.Imaging.BitmapPixelFormat]::Bgra8, [Windows.Graphics.Imaging.BitmapAlphaMode]::Premultiplied)) ([Windows.Graphics.Imaging.SoftwareBitmap])
            try {
                $eng = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage([Windows.Globalization.Language]::new("zh-Hans-CN"))
                if ($null -eq $eng) { $eng = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages() }
                if ($null -eq $eng) { throw "系统没有可用的简体中文 OCR 引擎" }
                $res = Await-WinRt ($eng.RecognizeAsync($sb)) ([Windows.Media.Ocr.OcrResult])
                $lines = @()
                foreach ($ln in $res.Lines) {
                    $norm = ($ln.Text -replace '\s+', '')
                    if ($norm.Length -gt 0) {
                        $minX = [double]::MaxValue; $minY = [double]::MaxValue; $maxX = 0.0; $maxY = 0.0
                        foreach ($w in $ln.Words) {
                            $r = $w.BoundingRect
                            if ($r.X -lt $minX) { $minX = $r.X }
                            if ($r.Y -lt $minY) { $minY = $r.Y }
                            if ($r.X + $r.Width -gt $maxX) { $maxX = $r.X + $r.Width }
                            if ($r.Y + $r.Height -gt $maxY) { $maxY = $r.Y + $r.Height }
                        }
                        if ($ln.Words.Count -eq 0) { $minX = 0; $minY = 0; $maxX = 0; $maxY = 0 }
                        $lines += [pscustomobject]@{
                            NormText = $norm
                            CenterX  = [int]($Left + ($minX + $maxX) / 2)
                            CenterY  = [int]($Top + ($minY + $maxY) / 2)
                        }
                    }
                }
                return ,$lines
            } finally {
                $sb.Dispose()
            }
        } finally {
            $ras.Dispose()
        }
    } finally {
        $ms.Dispose()
    }
}

if ($SelfCheck) {
    $bmpTest = New-Object System.Drawing.Bitmap(640, 220)
    $gTest = [System.Drawing.Graphics]::FromImage($bmpTest)
    $fontTest = New-Object System.Drawing.Font("Microsoft YaHei", 20, [System.Drawing.FontStyle]::Bold)
    try {
        $gTest.Clear([System.Drawing.Color]::White)
        $gTest.DrawString("Buddy 加油站", $fontTest, [System.Drawing.Brushes]::Black, 40, 30)
        $gTest.DrawString("今日已领取", $fontTest, [System.Drawing.Brushes]::Black, 40, 110)
        $ocrTest = Convert-BitmapToOcrLines -Bitmap $bmpTest
        if ($ocrTest.Count -lt 2 -or -not ($ocrTest.NormText -contains "今日已领取")) {
            throw "SelfCheck WinRT OCR 验证失败，识别行数=$($ocrTest.Count)"
        }
    } finally {
        $fontTest.Dispose()
        $gTest.Dispose()
        $bmpTest.Dispose()
    }
    Write-Host "VERIFY_SCRIPT_WINRT_OCR_OK Lines=$($ocrTest.Count)"
    exit 0
}

Add-Type @"
using System;
using System.Runtime.InteropServices;

public static class WbVerifyNative {
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern IntPtr GetThreadDesktop(uint dwThreadId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetUserObjectInformation(IntPtr hObj, int nIndex, System.Text.StringBuilder pvInfo, int nLength, out int lpnLengthNeeded);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, int dwExtraInfo);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    public delegate bool EnumProc(IntPtr h, IntPtr l);

    public static string CurrentDesktopName() {
        var sb = new System.Text.StringBuilder(256);
        int needed;
        GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, sb, sb.Capacity * 2, out needed);
        return sb.ToString();
    }

    public static void LeftClick(int x, int y) {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(120);
        mouse_event(0x0002, 0, 0, 0, 0);
        System.Threading.Thread.Sleep(60);
        mouse_event(0x0004, 0, 0, 0, 0);
        System.Threading.Thread.Sleep(180);
    }

    public static void RightClick(int x, int y) {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(120);
        mouse_event(0x0008, 0, 0, 0, 0);
        System.Threading.Thread.Sleep(60);
        mouse_event(0x0010, 0, 0, 0, 0);
        System.Threading.Thread.Sleep(220);
    }
}
"@

$desktop = [WbVerifyNative]::CurrentDesktopName()
if ($desktop -match '^exebox-') {
    Write-Error "当前脚本运行在隔离桌面 ($desktop)，无法访问交互桌面窗口。请在您的真实 Windows 桌面直接运行本脚本。"
    exit 2
}

function Find-WorkBuddyVisibleWindows {
    $pids = [System.Collections.Generic.HashSet[uint32]]::new()
    Get-Process -Name "WorkBuddy" -ErrorAction SilentlyContinue | ForEach-Object { [void]$pids.Add([uint32]$_.Id) }
    $list = New-Object System.Collections.Generic.List[object]
    if ($pids.Count -eq 0) { return $list }
    [WbVerifyNative]::EnumWindows({
        param($h, $l)
        [uint32]$p = 0
        [void][WbVerifyNative]::GetWindowThreadProcessId($h, [ref]$p)
        if (-not $pids.Contains($p) -or -not [WbVerifyNative]::IsWindowVisible($h) -or [WbVerifyNative]::IsIconic($h)) { return $true }
        $r = New-Object WbVerifyNative+RECT
        if ([WbVerifyNative]::GetWindowRect($h, [ref]$r)) {
            $w = $r.Right - $r.Left
            $ht = $r.Bottom - $r.Top
            if ($w -ge 240 -and $ht -ge 200) {
                $list.Add([pscustomobject]@{ Hwnd = $h; Rect = $r; Width = $w; Height = $ht; Area = [int64]$w * $ht })
            }
        }
        return $true
    }, [IntPtr]::Zero) | Out-Null
    return $list
}

function Invoke-InMemoryScreenOcr {
    param([int]$Left, [int]$Top, [int]$Width, [int]$Height)

    $bmp = New-Object System.Drawing.Bitmap($Width, $Height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.CopyFromScreen($Left, $Top, 0, 0, $bmp.Size)
        return ,(Convert-BitmapToOcrLines -Bitmap $bmp -Left $Left -Top $Top)
    } finally {
        $g.Dispose()
        $bmp.Dispose()
    }
}

function Inspect-WorkBuddyInMemory {
    # 仅返回布尔/枚举状态与坐标（绝不返回或落盘任意原始聊天文字）
    $wins = Find-WorkBuddyVisibleWindows
    if ($wins.Count -eq 0) {
        return [pscustomobject]@{ HasWindow = $false; PanelOpen = $false; ObservedKind = "NoWindow"; EntryPoint = $null }
    }
    $main = $wins | Sort-Object Area -Descending | Select-Object -First 1
    [void][WbVerifyNative]::SetForegroundWindow($main.Hwnd)
    Start-Sleep -Milliseconds 350

    foreach ($w in $wins) {
        $lines = Invoke-InMemoryScreenOcr -Left $w.Rect.Left -Top $w.Rect.Top -Width $w.Width -Height $w.Height
        $hasHeader = $false
        $hasCue = $false
        $hasAlready = $false
        $hasClaim = $false
        $entry = $null
        foreach ($ln in $lines) {
            $t = $ln.NormText
            $isProse = $t -match '[“”""''。！!：:]|为什么|怎么|报错'
            if (-not $isProse -and $t -match '^[^\p{L}\p{N}]{0,2}(?:Buddy)?加油站') { $hasHeader = $true }
            if ($t -notmatch '[？?。！!“”""''：:]|为什么|怎么|报错') {
                if ($t -match '已[领領]\d+天|明日再来|明天再来|活动规则|签到规则|每日签到|今日已[领領]|立即[领領]取|马上[领領]取|去[领領]取') { $hasCue = $true }
                if ($t -match '(?:今日|今天)已[领領]|(?:今日|今天)已签到') { $hasAlready = $true }
                if ($t -match '立即[领領]取|马上[领領]取|去[领領]取|待[领領]取') { $hasClaim = $true }
                if ($null -eq $entry -and $t -match '签到[领領]积分|去签到') { $entry = $ln }
            }
        }
        if ($hasHeader -and $hasCue) {
            $kind = if ($hasAlready) { "AlreadyClaimed" } elseif ($hasClaim) { "Claimable" } else { "UnknownPanel" }
            return [pscustomobject]@{ HasWindow = $true; PanelOpen = $true; ObservedKind = $kind; EntryPoint = $entry }
        }
        if ($null -ne $entry) {
            return [pscustomobject]@{ HasWindow = $true; PanelOpen = $false; ObservedKind = "ChatOrMenu"; EntryPoint = $entry }
        }
    }
    return [pscustomobject]@{ HasWindow = $true; PanelOpen = $false; ObservedKind = "ChatOrMenu"; EntryPoint = $null }
}

function Find-UiaByName {
    param(
        [System.Windows.Automation.AutomationElement]$Root,
        [System.Windows.Automation.ControlType]$Type,
        [string]$ExactName = "",
        [string]$WildcardName = ""
    )
    $all = $Root.FindAll([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $Type)))
    foreach ($el in $all) {
        $n = $el.Current.Name
        if ([string]::IsNullOrEmpty($n)) { continue }
        if ($ExactName -and $n -eq $ExactName) { return $el }
        if ($WildcardName -and $n -like $WildcardName) { return $el }
    }
    return $null
}

function Click-UiaElement {
    param([System.Windows.Automation.AutomationElement]$El, [switch]$Right)
    $rect = $El.Current.BoundingRectangle
    if ($rect.IsEmpty -or $rect.Width -le 0 -or $rect.Height -le 0) {
        throw "UIA 元素坐标无效: $($El.Current.Name)"
    }
    $cx = [int]($rect.Left + $rect.Width / 2)
    $cy = [int]($rect.Top + $rect.Height / 2)
    if ($Right) { [WbVerifyNative]::RightClick($cx, $cy) } else { [WbVerifyNative]::LeftClick($cx, $cy) }
}

function Read-LogLinesSafe {
    param([string]$Path)
    if (-not (Test-Path $Path)) { return ,@() }
    $fs = New-Object System.IO.FileStream($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
    try {
        $sr = New-Object System.IO.StreamReader($fs, [System.Text.Encoding]::UTF8)
        try {
            $lines = New-Object System.Collections.Generic.List[string]
            while ($null -ne ($line = $sr.ReadLine())) { $lines.Add($line) }
            return ,($lines.ToArray())
        } finally {
            $sr.Dispose()
        }
    } finally {
        $fs.Dispose()
    }
}

function Find-QislandTrayIcon {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $taskbar = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ClassNameProperty, "Shell_TrayWnd")))
    if ($null -ne $taskbar) {
        $btn = Find-UiaByName -Root $taskbar -Type ([System.Windows.Automation.ControlType]::Button) -WildcardName "*Qisland*"
        if ($null -ne $btn) { return $btn }
        $chev = Find-UiaByName -Root $taskbar -Type ([System.Windows.Automation.ControlType]::Button) -WildcardName "*隐藏*"
        if ($null -eq $chev) { $chev = Find-UiaByName -Root $taskbar -Type ([System.Windows.Automation.ControlType]::Button) -WildcardName "*overflow*" }
        if ($null -ne $chev) {
            Click-UiaElement $chev
            Start-Sleep -Milliseconds 350
            $fly = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ClassNameProperty, "TopLevelOverflowWindow")))
            if ($null -eq $fly) { $fly = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ClassNameProperty, "NotifyIconOverflowWindow"))) }
            if ($null -ne $fly) {
                $btn = Find-UiaByName -Root $fly -Type ([System.Windows.Automation.ControlType]::Button) -WildcardName "*Qisland*"
                if ($null -ne $btn) { return $btn }
            }
        }
    }
    return $null
}

function Stop-QislandGracefully {
    $procs = @(Get-Process -Name "Qisland" -ErrorAction SilentlyContinue)
    if ($procs.Count -eq 0) { return }
    Write-Host "[1/5] 检测到正在运行的 Qisland ($($procs[0].Path))，尝试通过托盘正常退出..."
    $trayIcon = Find-QislandTrayIcon
    if ($null -ne $trayIcon) {
        Click-UiaElement $trayIcon -Right
        Start-Sleep -Milliseconds 300
        $quitItem = Find-UiaByName -Root ([System.Windows.Automation.AutomationElement]::RootElement) -Type ([System.Windows.Automation.ControlType]::MenuItem) -ExactName "退出 Qisland"
        if ($null -ne $quitItem) {
            Click-UiaElement $quitItem
        }
    }
    $deadline = (Get-Date).AddSeconds(10)
    while ((Get-Date) -lt $deadline) {
        if (-not (Get-Process -Name "Qisland" -ErrorAction SilentlyContinue)) {
            Write-Host "      Qisland 已正常退出。"
            return
        }
        Start-Sleep -Milliseconds 250
    }
    Write-Host "      UIA 未能自动点到「退出 Qisland」，请在系统托盘右键 Qisland →「退出 Qisland」，完成后按 Enter 继续..." -ForegroundColor Yellow
    [void](Read-Host)
    while (Get-Process -Name "Qisland" -ErrorAction SilentlyContinue) { Start-Sleep -Milliseconds 300 }
}

function Open-QislandSettingsWorkBuddy {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $win = Find-UiaByName -Root $root -Type ([System.Windows.Automation.ControlType]::Window) -ExactName "Qisland 设置"
    if ($null -eq $win) {
        $trayIcon = Find-QislandTrayIcon
        if ($null -ne $trayIcon) {
            Click-UiaElement $trayIcon -Right
            Start-Sleep -Milliseconds 300
            $openItem = Find-UiaByName -Root $root -Type ([System.Windows.Automation.ControlType]::MenuItem) -WildcardName "设置*"
            if ($null -ne $openItem) { Click-UiaElement $openItem }
        }
        for ($i = 0; $i -lt 20 -and $null -eq $win; $i++) {
            Start-Sleep -Milliseconds 250
            $win = Find-UiaByName -Root $root -Type ([System.Windows.Automation.ControlType]::Window) -ExactName "Qisland 设置"
        }
        if ($null -eq $win) {
            Write-Host "请在托盘右键 Qisland →「设置…」，打开设置窗口后按 Enter 继续..." -ForegroundColor Yellow
            [void](Read-Host)
            $win = Find-UiaByName -Root $root -Type ([System.Windows.Automation.ControlType]::Window) -ExactName "Qisland 设置"
        }
    }
    if ($null -eq $win) { throw "未找到「Qisland 设置」窗口" }
    $hwnd = [IntPtr]$win.Current.NativeWindowHandle
    [void][WbVerifyNative]::SetForegroundWindow($hwnd)
    Start-Sleep -Milliseconds 200
    $nav = Find-UiaByName -Root $win -Type ([System.Windows.Automation.ControlType]::Text) -ExactName "接入其他软件"
    if ($null -eq $nav) { throw "在「Qisland 设置」中未找到「接入其他软件」导航项" }
    Click-UiaElement $nav
    Start-Sleep -Milliseconds 250
    return $win
}

function Invoke-ManualCheckAndParse {
    param(
        [System.Windows.Automation.AutomationElement]$SettingsWin,
        [string]$Label
    )
    if (-not (Test-Path $FeatureOnPath)) {
        throw "功能开关 features\workbuddy-checkin.on 未启用，请先在「Qisland 设置 → 接入其他软件」开启「每日自动签到」后再执行只读检查。"
    }
    $beforeLines = (Read-LogLinesSafe $LogPath).Count
    $startTime = Get-Date
    $hwnd = [IntPtr]$SettingsWin.Current.NativeWindowHandle
    [void][WbVerifyNative]::SetForegroundWindow($hwnd)
    Start-Sleep -Milliseconds 250

    $btnText = Find-UiaByName -Root $SettingsWin -Type ([System.Windows.Automation.ControlType]::Text) -ExactName "检查状态"
    if ($null -eq $btnText) { throw "$Label：在设置窗口中未找到「检查状态」按钮" }
    Click-UiaElement $btnText

    $deadline = (Get-Date).AddSeconds(15)
    $parsed = $null
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 350
        $all = Read-LogLinesSafe $LogPath
        if ($all.Count -le $beforeLines) { continue }
        $added = $all[$beforeLines..($all.Count - 1)]
        $parsed = Parse-WorkBuddyCheckLogWindow -AddedLines $added -AfterTime $startTime
        if ($null -ne $parsed.ReadCalls -or $null -ne $parsed.SkippedReason) { break }
    }
    if ($null -eq $parsed) { throw "$Label：15 秒内未在 qisland.log 中读取到对应日志" }
    return $parsed
}

# --- 主流程开始 ---
if (-not $SkipRestart) {
    Stop-QislandGracefully
    if ($Build) {
        Write-Host "[2/5] 编译最新 Release..."
        Set-Location $RepoRoot
        dotnet build Qisland.sln -c Release --no-restore
        if ($LASTEXITCODE -ne 0) { throw "Release 构建失败 (exit=$LASTEXITCODE)" }
    }
    if (-not (Test-Path $ReleaseExe)) { throw "找不到 Release 可执行文件: $ReleaseExe" }
    $exeInfo = Get-Item $ReleaseExe
    Write-Host "[2/5] 启动最新 Release Qisland ($($exeInfo.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss')))..."
    $bootLogCount = (Read-LogLinesSafe $LogPath).Count
    Start-Process -FilePath $ReleaseExe | Out-Null
    $bootDeadline = (Get-Date).AddSeconds(15)
    $booted = $false
    while ((Get-Date) -lt $bootDeadline) {
        Start-Sleep -Milliseconds 300
        $lines = Read-LogLinesSafe $LogPath
        if ($lines.Count -gt $bootLogCount) {
            if ($lines[$bootLogCount..($lines.Count - 1)] -match 'providers started') { $booted = $true; break }
        }
    }
    if (-not $booted) { throw "等待 Qisland 启动就绪（providers started）超时" }
}

Write-Host "[3/5] 检查前置条件与初始状态..."
if (-not (Get-Process -Name "WorkBuddy" -ErrorAction SilentlyContinue)) {
    throw "未检测到正在运行的 WorkBuddy 客户端，请先启动并保持登录"
}
$preStateJson = if (Test-Path $StatePath) { Get-Content $StatePath -Raw -Encoding UTF8 | ConvertFrom-Json } else { $null }
$preClaimInfo = if ($null -ne $preStateJson) { "$($preStateJson.LastClaimSubmittedAtUtc)/$($preStateJson.LastClaimActivityDate)" } else { "MISSING" }
$settingsWin = Open-QislandSettingsWorkBuddy

Write-Host "[4/5] 第 1 组：验证普通聊天页..."
$wbCheck1 = Inspect-WorkBuddyInMemory
if (-not $wbCheck1.HasWindow) { throw "未检测到可见的 WorkBuddy 主窗口" }
if ($wbCheck1.PanelOpen) {
    Write-Host "      检测到当前 WorkBuddy 正开着「Buddy 加油站」，请先切回普通聊天页后按 Enter 继续..." -ForegroundColor Yellow
    [void](Read-Host)
}
$g1 = Invoke-ManualCheckAndParse -SettingsWin $settingsWin -Label "第 1 组（普通聊天页）"

Write-Host "[5/5] 第 2 组：打开「Buddy 加油站」并核对页面当天实际状态..."
$wbCheck2 = Inspect-WorkBuddyInMemory
if (-not $wbCheck2.PanelOpen -and $null -ne $wbCheck2.EntryPoint) {
    [WbVerifyNative]::LeftClick($wbCheck2.EntryPoint.CenterX, $wbCheck2.EntryPoint.CenterY)
    Start-Sleep -Milliseconds 1800
    $wbCheck2 = Inspect-WorkBuddyInMemory
}
if (-not $wbCheck2.PanelOpen) {
    Write-Host "      请手动在 WorkBuddy 点开「Buddy 加油站」并确保当天状态可见，然后按 Enter 继续..." -ForegroundColor Yellow
    [void](Read-Host)
    $wbCheck2 = Inspect-WorkBuddyInMemory
}
if (-not $wbCheck2.PanelOpen) { throw "未能在 WorkBuddy 页面上核对到「Buddy 加油站」面板" }
Write-Host "      页面真实状态核对: ObservedKind=$($wbCheck2.ObservedKind)（脚本不点击领取按钮）"
$g2 = Invoke-ManualCheckAndParse -SettingsWin $settingsWin -Label "第 2 组（Buddy 加油站）"

$expectedKind = if ($wbCheck2.ObservedKind -in @("AlreadyClaimed", "Claimable")) { $wbCheck2.ObservedKind } else { "AlreadyClaimed" }
$eval = Evaluate-ReadOnlyVerification -Group1 $g1 -Group2 $g2 -ExpectedPanelKind $expectedKind
$postStateText = if (Test-Path $StatePath) { Get-Content $StatePath -Raw -Encoding UTF8 } else { "" }
$postStateJson = if ($postStateText.Length -gt 0) { $postStateText | ConvertFrom-Json } else { $null }
$postClaimInfo = if ($null -ne $postStateJson) { "$($postStateJson.LastClaimSubmittedAtUtc)/$($postStateJson.LastClaimActivityDate)" } else { "MISSING" }
$claimUntouched = ($preClaimInfo -eq $postClaimInfo) -and (($null -eq $postStateJson) -or ([string]::IsNullOrEmpty($postStateJson.LastClaimSubmittedAtUtc)))

if ([string]::IsNullOrWhiteSpace($ReportPath)) {
    $ReportPath = Join-Path $env:TEMP ("qisland-workbuddy-verify-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".md")
}

$reportLines = @(
    "# WorkBuddy 真实桌面只读自动化验收报告",
    "",
    "- 验收时间：$((Get-Date).ToString('yyyy-MM-dd HH:mm:ss'))",
    "- Release 可执行文件：``$ReleaseExe``",
    "- 加油站页面核对状态：$($wbCheck2.ObservedKind)（脚本只读，ClaimCalls 要求 0）",
    "- 最终验收结论：$(if ($eval.AllPassed) { 'PASS（满足真实桌面只读验收条件）' } else { 'FAIL：' + $eval.FirstFailure })",
    "",
    "| 组别 | 触发时间 | 窗口数 | 截图尺寸 | OCR 行数 | 锚点 | 区域 | stage | read/claim | Phase · 摘要 | 单组结论 |",
    "| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |",
    "| 普通聊天页 | $($g1.TriggerTime) | $($g1.WindowCount) | $($g1.CaptureSize) | $($g1.OcrLines) | $($g1.AnchorCount) | $($g1.PanelLines) | $($g1.Stage) | $($g1.ReadCalls)/$($g1.ClaimCalls) | $($g1.Phase) · $($g1.Summary) | $(if ($eval.Group1Pass) { 'PASS' } else { 'FAIL' }) |",
    "| Buddy 加油站 | $($g2.TriggerTime) | $($g2.WindowCount) | $($g2.CaptureSize) | $($g2.OcrLines) | $($g2.AnchorCount) | $($g2.PanelLines) | $($g2.Stage) | $($g2.ReadCalls)/$($g2.ClaimCalls) | $($g2.Phase) · $($g2.Summary) | $(if ($eval.Group2Pass) { 'PASS' } else { 'FAIL' }) |",
    "",
    "- 状态文件核对：$(if ($postStateText.Contains('为什么')) { '发现异常文本' } else { '无聊天原文泄露' })；提交字段（pre=$preClaimInfo, post=$postClaimInfo, untouched=$claimUntouched）"
)
Set-Content -Path $ReportPath -Value $reportLines -Encoding UTF8
$reportLines | ForEach-Object { Write-Host $_ }
Write-Host "`n报告已保存至: $ReportPath"

if (-not $eval.AllPassed) { exit 1 }
exit 0
