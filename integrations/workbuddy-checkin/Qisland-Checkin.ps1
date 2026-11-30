param(
    [Parameter(Mandatory)][ValidateSet('Probe','Claim')][string]$Action,
    [Parameter(Mandatory)][string]$DataDirectory,
    [Parameter(Mandatory)][string]$ActivityDay,
    [Parameter(Mandatory)][int]$OwnerPid,
    [string]$ClientExe,
    [string]$ExpectedView
)
$ErrorActionPreference = 'Stop'
$lib = Join-Path $PSScriptRoot 'WorkBuddy-AutoCheckin.ps1'
if ($ClientExe) { . $lib -LibraryOnly -WorkBuddyExe $ClientExe } else { . $lib -LibraryOnly }
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class WbHitTest {
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(WbWin32Point p);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
}
[StructLayout(LayoutKind.Sequential)] public struct WbWin32Point { public int X, Y; }
'@

function Reply([string]$status, [string]$view = '') {
    [Console]::WriteLine("QISLAND|$status|$view")
    [Console]::Out.Flush()
}

function Can-Submit {
    $flags = Join-Path $DataDirectory 'features'
    return ((Get-Process -Id $OwnerPid -ErrorAction SilentlyContinue) -and
        [IO.File]::Exists((Join-Path $flags 'workbuddy-checkin.on')) -and
        [IO.File]::Exists((Join-Path $flags 'workbuddy-auto-claim.on')) -and
        [DateTime]::UtcNow.AddHours(8).ToString('yyyy-MM-dd') -eq $ActivityDay)
}

# Capture only the visible portion of the WorkBuddy window, in physical pixels.
function Read-Card {
    $r = New-Object WbWin32+RECT
    if (-not [WbWin32]::GetWindowRect($hwnd, [ref]$r)) { return }
    if ([WbWin32]::GetForegroundWindow() -ne $hwnd) { return }
    $bounds = [Drawing.Rectangle]::Intersect(
        [Drawing.Rectangle]::FromLTRB($r.Left,$r.Top,$r.Right,$r.Bottom),
        [Windows.Forms.SystemInformation]::VirtualScreen)
    if ($bounds.Width -le 0 -or $bounds.Height -le 0) { return }
    $file = Join-Path ([IO.Path]::GetTempPath()) ('wb-checkin-' + [Guid]::NewGuid() + '.png')
    $bmp = New-Object Drawing.Bitmap($bounds.Width,$bounds.Height)
    try {
        $g = [Drawing.Graphics]::FromImage($bmp)
        try { $g.CopyFromScreen($bounds.Location,[Drawing.Point]::Empty,$bmp.Size) } finally { $g.Dispose() }
        $bmp.Save($file,[Drawing.Imaging.ImageFormat]::Png)
        $lines = Get-OcrLines $file
    } finally {
        $bmp.Dispose()
        [IO.File]::Delete($file)
    }
    # The desktop client's activity carousel sits above the profile at the foot of the left sidebar.
    $headers = @($lines | Where-Object { $_.X -lt $bounds.Width / 3 -and $_.Y -gt $bounds.Height / 2 -and
        $_.Text -match '^(?:Buddy)?加油站[?？×]?$' })
    if ($headers.Count -ne 1) { return }
    $a = $headers[0]
    $unit = [Math]::Max($a.H,12)
    $panel = @($lines | Where-Object {
        $_.X -ge $a.X - $unit -and $_.X -le $a.X + $unit * 22 -and
        $_.Y -ge $a.Y - $unit -and $_.Y -le $a.Y + $unit * 9
    })
    $buttons = @($panel | Where-Object { $_.Text -match '^(立即[领領]取|马上[领領]取|去[领領]取|今日已[领領]取?|今天已[领領]取?)$' })
    if ($buttons.Count -ne 1) { return }
    $state = Get-CheckinState $buttons
    if ($state.Status -eq 'claim' -and -not ($panel | Where-Object { $_.Text -match '每日可[领領]|\d+积分' })) { return }
    # Window and optional footer text guard a view change between probe and click.
    # A display name is not a provider account ID and is never used to attribute a receipt.
    $footer = @($lines | Where-Object { $_.X -gt $unit -and $_.X -lt $unit*9 -and
        $_.Y -gt $bounds.Height - $unit*3.8 -and $_.Text -match '^[\p{L}\d_.-]{2,32}$' } |
        Sort-Object Y -Descending | Select-Object -First 1)
    $name = if ($footer.Count) { $footer[0].Text } else { '' }
    $hash = [Security.Cryptography.SHA256]::Create()
    try { $key = [BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes("$hwnd|$name"))).Replace('-','') }
    finally { $hash.Dispose() }
    $line = $buttons[0]
    $line.X += $bounds.Left
    $line.Y += $bounds.Top
    return @{ State=$state.Status; Button=$line; View=$key }
}

# Called by the upstream Click-Point immediately before its single mouse-down.
function Confirm-QislandClick([int]$X,[int]$Y) {
    $point = New-Object WbWin32Point
    $point.X = $X
    $point.Y = $Y
    $cursor = New-Object WbWin32+POINT
    if (-not (Can-Submit) -or [WbWin32]::GetForegroundWindow() -ne $hwnd -or
        -not [WbWin32]::GetCursorPos([ref]$cursor) -or $cursor.X -ne $X -or $cursor.Y -ne $Y -or
        [WbHitTest]::GetAncestor([WbHitTest]::WindowFromPoint($point),2) -ne $hwnd) {
        throw 'View changed before click'
    }
    Reply 'invoking'
}

try {
    if (-not (Can-Submit)) { Reply 'disabled'; exit 0 }
    $hwnd = Assert-WorkBuddyWindow
    $until = [DateTime]::UtcNow.AddSeconds(14)
    do {
        $card = Read-Card
        if ($card) { break }
        Start-Sleep -Milliseconds 350
    } while ([DateTime]::UtcNow -lt $until -and (Can-Submit))
    if (-not $card) { Reply 'unavailable'; exit 0 }
    if ($card.State -eq 'done') { Reply 'already' $card.View; exit 0 }
    if ($card.State -ne 'claim') { Reply 'unavailable'; exit 0 }
    if ($Action -eq 'Probe') { Reply 'claimable' $card.View; exit 0 }
    if (-not $ExpectedView -or $ExpectedView -ne $card.View) { Reply 'changed'; exit 0 }
    # Keep the carousel on this card, then locate the label again after hovering.
    $x = [int]($card.Button.X + $card.Button.W / 2)
    $y = [int]($card.Button.Y + $card.Button.H / 2)
    if (-not [WbWin32]::SetCursorPos($x,$y)) { Reply 'aborted'; exit 0 }
    $card = Read-Card
    if (-not $card -or $card.State -ne 'claim' -or $card.View -ne $ExpectedView) { Reply 'changed'; exit 0 }
    Click-OcrLine $card.Button
    Start-Sleep -Seconds 3
    Reply 'submitted'
} catch {
    Reply 'aborted'
    exit 1
}
