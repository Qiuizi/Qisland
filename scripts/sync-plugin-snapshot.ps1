<#
同步或校验 Qisland 主仓内置插件/主题/签名快照与独立插件仓 (qisland-plugins) 的一致性。
用法：
  .\scripts\sync-plugin-snapshot.ps1                 # 从同级 ..\qisland-plugins 同步并校验
  .\scripts\sync-plugin-snapshot.ps1 -PluginsRepo <插件仓路径>
  .\scripts\sync-plugin-snapshot.ps1 -VerifyOnly     # 仅校验主仓快照自身一致性；若指定或存在插件仓同时核对双仓一致
#>
param(
    [string]$PluginsRepo = "",
    [switch]$VerifyOnly
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

if (-not $PluginsRepo) {
    $candidate = Join-Path (Split-Path -Parent $root) "qisland-plugins"
    if (Test-Path -LiteralPath $candidate -PathType Container) {
        $PluginsRepo = $candidate
    }
}

function Get-CanonicalBytes([string]$path) {
    $raw = [IO.File]::ReadAllBytes($path)
    $start = if ($raw.Length -ge 3 -and $raw[0] -eq 0xEF -and $raw[1] -eq 0xBB -and $raw[2] -eq 0xBF) { 3 } else { 0 }
    $ms = [IO.MemoryStream]::new()
    for ($i = $start; $i -lt $raw.Length; $i++) {
        if ($raw[$i] -ne 0x0D) { $ms.WriteByte($raw[$i]) }
    }
    return $ms.ToArray()
}

function Get-CanonicalSha256([string]$path) {
    $bytes = Get-CanonicalBytes $path
    $hash = [Security.Cryptography.SHA256]::HashData($bytes)
    return ([BitConverter]::ToString($hash)).Replace("-", "").ToLowerInvariant()
}

$officialIds = @(
    "countdown-milestone",
    "exchange-rate-watch",
    "github-repo-radar",
    "hn-top-pulse",
    "npm-package-stats",
    "quick-dev-links"
)
$starterIds = @(
    "my-days-countdown",
    "software-release-watch",
    "long-task-watch",
    "ai-task-handoff"
)
$themeIds = @(
    "amber-gold",
    "mist-lime",
    "obsidian-night"
)

if (-not $VerifyOnly) {
    if (-not $PluginsRepo -or -not (Test-Path -LiteralPath $PluginsRepo -PathType Container)) {
        throw "未找到独立插件仓目录，请传入 -PluginsRepo <路径>"
    }
    $snapDir = Join-Path $root "plugins\snapshot"
    New-Item -ItemType Directory -Path $snapDir -Force | Out-Null
    foreach ($f in @("registry.json", "registry.json.sig", "revoked.json", "revoked.json.sig")) {
        $src = Join-Path $PluginsRepo $f
        if (-not (Test-Path -LiteralPath $src -PathType Leaf)) { throw "插件仓缺少 $f" }
        Copy-Item -LiteralPath $src -Destination (Join-Path $snapDir $f) -Force
    }
    foreach ($id in $officialIds) {
        $src = Join-Path $PluginsRepo "plugins\$id\plugin.json"
        $dst = Join-Path $root "plugins\official\$id\plugin.json"
        if (-not (Test-Path -LiteralPath $src -PathType Leaf)) { throw "插件仓缺少 plugins/$id/plugin.json" }
        New-Item -ItemType Directory -Path (Split-Path $dst -Parent) -Force | Out-Null
        Copy-Item -LiteralPath $src -Destination $dst -Force
    }
    foreach ($id in $starterIds) {
        $src = Join-Path $PluginsRepo "plugins\$id\plugin.json"
        $dst = Join-Path $root "plugins\starter\$id\plugin.json"
        if (-not (Test-Path -LiteralPath $src -PathType Leaf)) { throw "插件仓缺少 plugins/$id/plugin.json" }
        New-Item -ItemType Directory -Path (Split-Path $dst -Parent) -Force | Out-Null
        Copy-Item -LiteralPath $src -Destination $dst -Force
    }
    foreach ($id in $themeIds) {
        $src = Join-Path $PluginsRepo "themes\$id.json"
        $dst = Join-Path $root "themes\$id.json"
        if (-not (Test-Path -LiteralPath $src -PathType Leaf)) { throw "插件仓缺少 themes/$id.json" }
        Copy-Item -LiteralPath $src -Destination $dst -Force
    }
    Write-Host "已从 $PluginsRepo 同步官方插件、主题、起始作品与签名快照。" -ForegroundColor Cyan
}

# 1. 校验主程序仓离线快照内部一致性（区分随包官方内置条目与纯线上社区发行条目）
$regPath = Join-Path $root "plugins\snapshot\registry.json"
$revPath = Join-Path $root "plugins\snapshot\revoked.json"
foreach ($f in @($regPath, "$regPath.sig", $revPath, "$revPath.sig")) {
    if (-not (Test-Path -LiteralPath $f -PathType Leaf)) { throw "主程序快照缺少文件：$f" }
}
$reg = Get-Content -LiteralPath $regPath -Raw -Encoding UTF8 | ConvertFrom-Json
$rawPrefix = "https://raw.githubusercontent.com/Qiuizi/qisland-plugins/main/"

# 必须确保随客户端发行的 6 个官方插件 + 3 套官方主题仍在快照索引且内容一致
foreach ($oid in $officialIds) {
    $entry = $reg.items | Where-Object { $_.id -eq $oid } | Select-Object -First 1
    if (-not $entry) { throw "快照索引缺少随包官方插件：$oid" }
}
foreach ($tid in $themeIds) {
    $entry = $reg.items | Where-Object { $_.id -eq $tid -and $_.category -eq "theme" } | Select-Object -First 1
    if (-not $entry) { throw "快照索引缺少随包官方主题：$tid" }
}

foreach ($it in $reg.items) {
    if (-not $it.id -or -not $it.version -or -not $it.download_url -or $it.sha256 -notmatch '^[0-9a-f]{64}$') {
        throw "快照索引条目元数据不完整或格式错误：$($it.id)"
    }
    if ($it.category -eq "theme" -and $themeIds -contains $it.id) {
        $local = Join-Path $root "themes\$($it.id).json"
        if (-not (Test-Path -LiteralPath $local -PathType Leaf)) { throw "随包主题缺失：$local" }
        $got = Get-CanonicalSha256 $local
        if ($got -ne $it.sha256) { throw "$($it.id) SHA-256 不一致：快照 $($it.sha256) != 文件 $got" }
    } elseif ($officialIds -contains $it.id) {
        $local = Join-Path $root "plugins\official\$($it.id)\plugin.json"
        if (-not (Test-Path -LiteralPath $local -PathType Leaf)) { throw "随包官方插件缺失：$local" }
        $got = Get-CanonicalSha256 $local
        if ($got -ne $it.sha256) { throw "$($it.id) SHA-256 不一致：快照 $($it.sha256) != 文件 $got" }
    } elseif ($PluginsRepo -and (Test-Path -LiteralPath $PluginsRepo -PathType Container) -and $it.download_url.StartsWith($rawPrefix)) {
        # 纯线上社区/扩展条目：不要求主仓内置 plugins/official/<id>/plugin.json，在存在插件仓时核对远端目标包 SHA-256
        $relPath = $it.download_url.Substring($rawPrefix.Length) -replace '/', '\'
        $repoTarget = Join-Path $PluginsRepo $relPath
        if (-not (Test-Path -LiteralPath $repoTarget -PathType Leaf)) { throw "快照中社区条目目标文件在插件仓缺失：$relPath" }
        $got = if ($repoTarget.EndsWith(".zip", [StringComparison]::OrdinalIgnoreCase)) {
            $bytes = [IO.File]::ReadAllBytes($repoTarget)
            ([BitConverter]::ToString([Security.Cryptography.SHA256]::HashData($bytes))).Replace("-", "").ToLowerInvariant()
        } else {
            Get-CanonicalSha256 $repoTarget
        }
        if ($got -ne $it.sha256) { throw "社区条目 $($it.id) v$($it.version) SHA-256 不一致：快照 $($it.sha256) != $relPath ($got)" }
    }
}

$starterRegPath = Join-Path $root "plugins\starter\registry.json"
$starterReg = Get-Content -LiteralPath $starterRegPath -Raw -Encoding UTF8 | ConvertFrom-Json
foreach ($it in $starterReg.items) {
    $local = Join-Path $root "plugins\starter\$($it.id)\plugin.json"
    if (-not (Test-Path -LiteralPath $local -PathType Leaf)) { throw "起始作品缺失：$local" }
    $got = Get-CanonicalSha256 $local
    if ($got -ne $it.sha256) { throw "starter/$($it.id) SHA-256 不一致：索引 $($it.sha256) != 文件 $got" }
}

# 2. 若插件仓可用，校验双仓一致
if ($PluginsRepo -and (Test-Path -LiteralPath $PluginsRepo -PathType Container)) {
    foreach ($f in @("registry.json", "registry.json.sig", "revoked.json", "revoked.json.sig")) {
        $a = Get-CanonicalSha256 (Join-Path $root "plugins\snapshot\$f")
        $b = Get-CanonicalSha256 (Join-Path $PluginsRepo $f)
        if ($a -ne $b) { throw "主程序快照 plugins/snapshot/$f 与插件仓不一致" }
    }
    foreach ($id in $officialIds) {
        $a = Get-CanonicalSha256 (Join-Path $root "plugins\official\$id\plugin.json")
        $b = Get-CanonicalSha256 (Join-Path $PluginsRepo "plugins\$id\plugin.json")
        if ($a -ne $b) { throw "官方插件 $id 主仓快照与插件仓不一致" }
    }
    foreach ($id in $starterIds) {
        $a = Get-CanonicalSha256 (Join-Path $root "plugins\starter\$id\plugin.json")
        $b = Get-CanonicalSha256 (Join-Path $PluginsRepo "plugins\$id\plugin.json")
        if ($a -ne $b) { throw "起始作品 $id 主仓快照与插件仓不一致" }
    }
    foreach ($id in $themeIds) {
        $a = Get-CanonicalSha256 (Join-Path $root "themes\$id.json")
        $b = Get-CanonicalSha256 (Join-Path $PluginsRepo "themes\$id.json")
        if ($a -ne $b) { throw "官方主题 $id 主仓快照与插件仓不一致" }
    }
    Write-Host "SNAPSHOT_VERIFY_OK (dual-repo parity verified)" -ForegroundColor Green
} else {
    Write-Host "SNAPSHOT_VERIFY_OK (standalone snapshot verified)" -ForegroundColor Green
}
