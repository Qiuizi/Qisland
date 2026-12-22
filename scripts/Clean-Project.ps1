# 构建/中间产物安全清理脚本（默认预览，-Execute 才真正删除）
# 范围：仅本项目（仓库根目录）。绝不触碰 dist、PortableData、用户数据、备份、验收证据。
# 用法：
#   pwsh scripts/Clean-Project.ps1              # 预览可清理项
#   pwsh scripts/Clean-Project.ps1 -Execute     # 执行清理
#   pwsh scripts/Clean-Project.ps1 -Execute -KeepLogs   # 顺带清 logs（默认保留）
# 规则（与 AGENTS.md 对齐）：
#   - 不凭目录名或 .gitignore 状态判定可删；只处理下方白名单里明确可重建的目标；
#   - 命中 .no-clean / PortableData / 未识别文件的目录整体跳过；
#   - 跳过任何链接（reparse point / symlink），拒绝跨链接删除；
#   - 删除前检查文件占用（运行中的 Qisland.exe / dotnet 持有的目录跳过）；
#   - 输出清单与实际释放空间。
[CmdletBinding()]
param(
    [switch]$Execute,
    [switch]$KeepLogs,
    [switch]$IncludeBuildCache,   # 额外清理 obj/bin（会拖慢下次构建）
    [string]$ProjectRoot = ""     # 仅供合成目录回归测试使用；正常调用留空
)

$ErrorActionPreference = "Stop"
$root = if ($ProjectRoot) { (Resolve-Path -LiteralPath $ProjectRoot).Path } else { (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path }
$rootWithSep = if ($root.EndsWith([IO.Path]::DirectorySeparatorChar)) { $root } else { $root + [IO.Path]::DirectorySeparatorChar }
Push-Location -LiteralPath $root
try {

$protectedNames = @(".no-clean", "PortableData")
$freed = 0L
$plan = @()   # @{ Path; Size; Kind }
$skipped = @()

function Get-DirSize([string]$p) {
    $s = 0L
    Get-ChildItem -LiteralPath $p -Recurse -Force -File -ErrorAction SilentlyContinue | ForEach-Object { $s += $_.Length }
    return $s
}

function Test-HasProtected([string]$p) {
    foreach ($n in $protectedNames) {
        if (Test-Path -LiteralPath (Join-Path $p $n)) { return $n }
    }
    # 递归检查子目录内是否隐藏了受保护项（例如嵌套 PortableData / .no-clean）
    $nested = Get-ChildItem -LiteralPath $p -Recurse -Force -ErrorAction SilentlyContinue |
        Where-Object { $protectedNames -contains $_.Name } |
        Select-Object -First 1
    if ($nested) { return $nested.Name }
    return $null
}

function Test-IsLink([string]$p) {
    $item = Get-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue
    if (-not $item) { return $true }
    if ($item.LinkType -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { return $true }
    # 拒绝包含任何符号链接/联接点的目录树
    $childLink = Get-ChildItem -LiteralPath $p -Recurse -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.LinkType -or ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) } |
        Select-Object -First 1
    if ($childLink) { return $true }
    return $false
}

function Test-InUse([string]$p) {
    $pWithSep = if ($p.EndsWith([IO.Path]::DirectorySeparatorChar)) { $p } else { $p + [IO.Path]::DirectorySeparatorChar }
    $procs = Get-Process -Name "Qisland", "dotnet", "VBCSCompiler" -ErrorAction SilentlyContinue
    foreach ($proc in $procs) {
        try {
            $procPath = $proc.Path
            if (-not $procPath) { continue }
            $procDir = Split-Path -Parent $procPath
            if ($procPath.StartsWith($pWithSep, [System.StringComparison]::OrdinalIgnoreCase) -or
                $procDir.Equals($p, [System.StringComparison]::OrdinalIgnoreCase)) { return $proc.Id }
        } catch {}
    }
    return $null
}

# ---- 白名单：明确可安全重建的目标 ----
# Kind: cache=编译缓存, artifacts=构建输出, temp=临时目录
$targets = @()

# 1) NuGet/编译器缓存（项目内嵌的 cache 目录，历史 rN 测试用过；现在主要在 .local）
foreach ($p in @(".local/release-540/tmp", ".local/backups/tmp-build")) {
    if (Test-Path $p) { $targets += ,@($p, "temp") }
}

# 2) tests 的 obj（上次测试构建的中间产物；bin 只在 -IncludeBuildCache 时清）
foreach ($proj in (Get-ChildItem tests -Directory -ErrorAction SilentlyContinue)) {
    $obj = Join-Path $proj.FullName "obj"
    if (Test-Path $obj) { $targets += ,@($obj, "cache") }
    if ($IncludeBuildCache) {
        $bin = Join-Path $proj.FullName "bin"
        if (Test-Path $bin) { $targets += ,@($bin, "artifacts") }
    }
}
foreach ($proj in (Get-ChildItem src -Directory -ErrorAction SilentlyContinue)) {
    $obj = Join-Path $proj.FullName "obj"
    if (Test-Path $obj) { $targets += ,@($obj, "cache") }
    if ($IncludeBuildCache) {
        $bin = Join-Path $proj.FullName "bin"
        if (Test-Path $bin) { $targets += ,@($bin, "artifacts") }
    }
}

# 3) 一次性构建暂存：Qisland\.build-tmp（Build-Portable 的中间输出）
if (Test-Path ".build-tmp") { $targets += ,@(".build-tmp", "artifacts") }

# 4) publish（发布暂存目录，构建后可重建）
if (Test-Path "publish") {
    $items = Get-ChildItem publish -Force -ErrorAction SilentlyContinue
    if (-not $items) { $targets += ,@("publish", "temp") }   # 只清空目录本身；有内容时逐项判定
    else {
        foreach ($it in $items) {
            if ($it.PSIsContainer) {
                $targets += ,@($it.FullName, "artifacts")
            } else {
                $skipped += "未识别文件跳过: $($it.FullName)"
            }
        }
    }
}

# ---- 校验并生成计划 ----
foreach ($t in $targets) {
    $candidate = if ([IO.Path]::IsPathRooted($t[0])) { $t[0] } else { Join-Path $root $t[0] }
    $kind = $t[1]
    if (-not (Test-Path -LiteralPath $candidate)) { continue }
    $resolved = (Resolve-Path -LiteralPath $candidate).Path
    # 绝对路径守卫：必须仍在仓库根内（带分隔符避免前缀碰撞如 Qisland-other）
    if (-not $resolved.StartsWith($rootWithSep, [System.StringComparison]::OrdinalIgnoreCase)) {
        $skipped += "越界跳过: $resolved"; continue
    }
    if (Test-IsLink $resolved) { $skipped += "链接跳过: $resolved"; continue }
    $prot = Test-HasProtected $resolved
    if ($prot) { $skipped += "含保护项($prot)跳过: $resolved"; continue }
    # 未识别内容检查：除已知编译产物类型外出现其它文件类型则跳过
    $knownExt = @(".dll", ".pdb", ".exe", ".json", ".cache", ".bin", ".deps.json", ".assets.json", ".cs", ".pip", ".txt", ".log", ".targets", ".props", ".sourcelink.json", ".g.cs", ".assemblyinfo.cs", ".pak", ".dat", ".idlocate", ".seq", ".cache.items", ".binlog", ".resources", ".baml", ".xaml", ".lref", ".up2date", ".editorconfig", ".rsp", ".xml")
    $unknown = Get-ChildItem -LiteralPath $resolved -Recurse -Force -File -ErrorAction SilentlyContinue |
        Where-Object { $knownExt -notcontains $_.Extension.ToLowerInvariant() -and $_.Name -notmatch '\.(deps|runtimeconfig|assets|sourcelink|cache)$' } |
        Select-Object -First 1
    if ($unknown) { $skipped += "未识别内容($($unknown.Name))跳过: $resolved"; continue }
    if (Test-InUse $resolved) { $skipped += "进程占用跳过: $resolved"; continue }
    $size = Get-DirSize $resolved
    $plan += ,@($resolved, $size, $kind)
}

Write-Host "== 清理计划 ($((Get-Date).ToString('yyyy-MM-dd HH:mm'))) ==" -ForegroundColor Cyan
$total = 0L
foreach ($t in $plan) {
    Write-Host ("  [{0}] {1}  ({2:N1} MB)" -f $t[2], $t[0], ($t[1] / 1MB))
    $total += $t[1]
}
Write-Host ("预计释放: {0:N1} MB" -f ($total / 1MB))
if ($skipped) { Write-Host "跳过项:" -ForegroundColor Yellow; $skipped | ForEach-Object { Write-Host "  $_" -ForegroundColor Yellow } }

if (-not $Execute) {
    Write-Host "`n预览模式（未删除任何文件）。加 -Execute 执行。" -ForegroundColor Green
    exit 0
}

$freed = 0L
foreach ($t in $plan) {
    try {
        Remove-Item -LiteralPath $t[0] -Recurse -Force -ErrorAction Stop
        $freed += $t[1]
        Write-Host "已删除: $($t[0])  ($(('{0:N1}' -f ($t[1] / 1MB))) MB)" -ForegroundColor Green
    } catch {
        Write-Host "删除失败: $($t[0]) — $($_.Exception.Message)" -ForegroundColor Red
    }
}
Write-Host ("`n实际释放: {0:N1} MB" -f ($freed / 1MB))
if ($KeepLogs -eq $false) { Write-Host "日志目录未清理（默认保留诊断信息）。" }
} finally {
    Pop-Location
}
