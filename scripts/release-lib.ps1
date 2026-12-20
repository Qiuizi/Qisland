<#
发版脚本的纯函数部分（release.ps1 会 dot-source 这个文件）。这里不改文件、不提交、不推送，只做判断和核对，
所以测试可以在临时假仓库里直接调用它们。
#>

# 所有 git 调用都走这里：退出码不是 0 就抛错，不让失败的 git 命令被悄悄吞掉
function Invoke-Git {
    $gitArgs = @($args)
    $output = & git @gitArgs
    if ($LASTEXITCODE -ne 0) { throw "git $($gitArgs -join ' ') 失败（退出码 $LASTEXITCODE）" }
    return $output
}

# 把 csproj 文本里的三处版本号换成目标版本，返回新文本（不写文件）
function Set-CsprojVersion([string]$Text, [string]$Version) {
    $core = ($Version -split '-')[0]
    $x = $Text
    $x = $x -replace '<Version>[^<]*</Version>', "<Version>$Version</Version>"
    $x = $x -replace '<FileVersion>[^<]*</FileVersion>', "<FileVersion>$core.0</FileVersion>"
    $x = $x -replace '<InformationalVersion>[^<]*</InformationalVersion>', "<InformationalVersion>$Version</InformationalVersion>"
    return $x
}

function Get-DeclaredVersion([string]$Text) {
    $m = [regex]::Match($Text, '<Version>([^<]*)</Version>')
    if (-not $m.Success) { return '' }
    return $m.Groups[1].Value.Trim()
}

# write：要把版本号写进 csproj 并单独提交；committed：HEAD 上的 csproj 已经是目标版本，直接从 HEAD 发布
function Get-VersionPlan([string]$Text, [string]$Version) {
    $updated = Set-CsprojVersion $Text $Version
    if ($updated -ne $Text) { return 'write' }
    $declared = Get-DeclaredVersion $Text
    if ($declared -ne $Version) { throw "csproj 里找不到可替换的版本号（声明的是「$declared」，要发 $Version）" }
    return 'committed'
}

# 「版本号已提交」分支的核对：工作区干净、HEAD 仍是确认过的提交、HEAD 里的 csproj 声明的就是要发的版本
function Assert-ReleaseFromHead([string]$CsprojGit, [string]$Version, [string]$Expected) {
    $dirty = Invoke-Git status --porcelain
    if ($dirty) { throw "工作区不干净，不能直接从 HEAD 发布：`n$($dirty -join "`n")" }
    $head = (Invoke-Git rev-parse HEAD | Select-Object -First 1).Trim()
    if ($head -ne $Expected) { throw "HEAD 是 $head，不是确认过的 $Expected，已停止发版" }
    $committed = (Invoke-Git show "HEAD:$CsprojGit") -join "`n"
    $declared = Get-DeclaredVersion $committed
    if ($declared -ne $Version) { throw "HEAD 里 $CsprojGit 声明的版本是「$declared」，不是要发的 $Version" }
}

# ───────────── 5.0：Inno Setup 安装包 ─────────────

# 找 ISCC.exe：-Iscc 参数 → 环境变量 ISCC → PATH → 常见安装位置（含 winget 的用户级安装）。找不到返回 $null
function Find-Iscc([string]$Explicit = "") {
    $candidates = @()
    if ($Explicit) { $candidates += $Explicit }
    if ($env:ISCC) { $candidates += $env:ISCC }
    $cmd = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd) { $candidates += $cmd.Source }
    $userPrograms = if ($env:LOCALAPPDATA) { Join-Path $env:LOCALAPPDATA "Programs" } else { $null }
    foreach ($base in @(${env:ProgramFiles(x86)}, $env:ProgramFiles, $userPrograms)) {
        if ($base) { $candidates += (Join-Path $base "Inno Setup 6\ISCC.exe") }
    }
    foreach ($c in $candidates) {
        if ($c -and (Test-Path -LiteralPath $c -PathType Leaf)) { return (Resolve-Path -LiteralPath $c).Path }
    }
    return $null
}

# Setup.exe 的文件名，和 Qisland.Core/SetupInfo.cs 的 SetupFileFormat、installer\Qisland.iss 的 OutputBaseFilename 一致
function Get-SetupFileName([string]$Version) { return "Qisland-$($Version.TrimStart('v'))-Setup.exe" }

# Windows 文件版本号只能是 4 段数字：5.0.0-preview.2 → 5.0.0.0
function Get-NumericVersion([string]$Version) {
    $core = (($Version.TrimStart('v')) -split '[-+]')[0]
    $parts = @($core -split '\.' | ForEach-Object { [int]$_ })
    while ($parts.Count -lt 4) { $parts += 0 }
    return ($parts[0..3] -join '.')
}

# ───────────── 5.3.2：随包许可文件与发布内容检查 ─────────────

# 所有发行包（win-x64 / full-x64 / portable-x64 / Setup 安装目录）必须包含的文件（相对仓库根目录与包根目录）。
function Get-ReleaseNoticeFiles {
    return @(
        'LICENSE',
        'THIRD_PARTY.md',
        'integrations\workbuddy-checkin\LICENSE',
        'licenses\README.md',
        'licenses\QRCoder-LICENSE.txt',
        'licenses\FluentIcons-LICENSE.txt',
        'licenses\CHINA-CITIES.md',
        'licenses\dotnet-LICENSE.txt',
        'licenses\dotnet-THIRD-PARTY-NOTICES.txt',
        'licenses\Windows-SDK-License.rtf'
    )
}

# 在压缩 ZIP / 编译安装器之前，把 LICENSE、THIRD_PARTY.md、依赖许可文本与数据归属说明放进发布目录。
function Copy-ReleaseNotices([string]$SourceRoot, [string]$Destination) {
    if (-not (Test-Path -LiteralPath $SourceRoot -PathType Container)) { throw "许可文件源目录不存在：$SourceRoot" }
    if (-not (Test-Path -LiteralPath $Destination -PathType Container)) { [IO.Directory]::CreateDirectory($Destination) | Out-Null }
    foreach ($rel in (Get-ReleaseNoticeFiles)) {
        $src = Join-Path $SourceRoot $rel
        if (-not (Test-Path -LiteralPath $src -PathType Leaf)) { throw "缺少许可/声明文件：$rel" }
        if ((Get-Item -LiteralPath $src).Length -le 0) { throw "许可/声明文件为空：$rel" }
        $dst = Join-Path $Destination $rel
        $parent = Split-Path -Parent $dst
        if (-not (Test-Path -LiteralPath $parent -PathType Container)) { [IO.Directory]::CreateDirectory($parent) | Out-Null }
        Copy-Item -LiteralPath $src -Destination $dst -Force
    }
}

# 固定发布目录内文件/目录时间戳，使 Compress-Archive 与安装器源保持稳定、重复构建产出相同字节。
function Set-ReleaseTimestamps([string]$Path, [string]$Timestamp = '2026-12-20T00:00:00Z') {
    if (-not (Test-Path -LiteralPath $Path)) { throw "待规范时间戳的路径不存在：$Path" }
    $utc = [datetime]::SpecifyKind([datetime]::ParseExact($Timestamp, 'yyyy-MM-ddTHH:mm:ssZ', [Globalization.CultureInfo]::InvariantCulture), [DateTimeKind]::Utc)
    $root = Get-Item -LiteralPath $Path
    $items = @()
    if ($root.PSIsContainer) { $items = @(Get-ChildItem -LiteralPath $root.FullName -Recurse -Force) + @($root) }
    else { $items = @($root) }
    foreach ($item in $items) {
        try { $item.LastWriteTimeUtc = $utc } catch { }
        try { $item.CreationTimeUtc = $utc } catch { }
    }
}

function Get-ReleaseForbiddenMarkers([string]$SourceRoot) {
    $markers = New-Object System.Collections.Generic.List[string]
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $add = {
        param([string]$p)
        if ([string]::IsNullOrWhiteSpace($p)) { return }
        $t = $p.TrimEnd('\', '/')
        if ($t.Length -lt 6) { return }
        foreach ($v in @($t, ($t -replace '\\', '/'), ($t -replace '/', '\'))) {
            if ($seen.Add($v)) { $markers.Add($v) }
        }
    }
    if ($SourceRoot) {
        $resolved = [IO.Path]::GetFullPath($SourceRoot).TrimEnd('\', '/')
        & $add $resolved
        $parent = Split-Path -Parent $resolved
        if ($parent -and $parent.Length -gt 6) { & $add $parent }
    }
    foreach ($envName in @('USERPROFILE', 'APPDATA', 'LOCALAPPDATA')) {
        $v = [Environment]::GetEnvironmentVariable($envName)
        if ($v) { & $add $v }
    }
    return $markers
}

# 检查发布目录（或单个文件）不含本机项目/用户路径、构建批次路径、凭据类运行文件，并核对必需许可文件及内容。
# 文字按 UTF-8、UTF-16LE（起始偏移 0 与 1）三种方式解码检查，覆盖代码嵌入字符串与二进制元数据。
function Assert-ReleasePayloadClean([string]$PayloadPath, [string]$SourceRoot = '') {
    if (-not (Test-Path -LiteralPath $PayloadPath)) { throw "待检查的发布内容不存在：$PayloadPath" }
    $rootItem = Get-Item -LiteralPath $PayloadPath
    $files = @()
    if ($rootItem.PSIsContainer) { $files = @(Get-ChildItem -LiteralPath $rootItem.FullName -Recurse -File -Force) }
    else { $files = @($rootItem) }
    if ($files.Count -eq 0) { throw "发布内容为空：$PayloadPath" }

    $required = @(Get-ReleaseNoticeFiles)
    if ($rootItem.PSIsContainer) {
        foreach ($rel in $required) {
            $target = Join-Path $rootItem.FullName $rel
            if (-not (Test-Path -LiteralPath $target -PathType Leaf)) { throw "发布包缺少许可/声明文件：$rel" }
            if ((Get-Item -LiteralPath $target).Length -le 0) { throw "发布包许可/声明文件为空：$rel" }
            if ($SourceRoot) {
                $src = Join-Path $SourceRoot $rel
                if (-not (Test-Path -LiteralPath $src -PathType Leaf)) { throw "仓库缺少许可/声明源文件：$rel" }
                $h1 = (Get-FileHash -Algorithm SHA256 -LiteralPath $src).Hash
                $h2 = (Get-FileHash -Algorithm SHA256 -LiteralPath $target).Hash
                if ($h1 -ne $h2) { throw "发布包许可/声明文件与源文件不一致：$rel" }
            }
        }
    }

    $forbiddenNames = @('qisland.log', 'running.marker', 'portable-autostart.json', 'portable-instance.id', 'api-token.txt', 'approval.key', 'clip-pins.dat')
    $markers = @(Get-ReleaseForbiddenMarkers $SourceRoot)
    foreach ($f in $files) {
        $relPath = if ($rootItem.PSIsContainer) { $f.FullName.Substring($rootItem.FullName.TrimEnd('\').Length + 1) } else { $f.Name }
        $norm = $relPath -replace '/', '\'
        if ($norm -match '(^|\\)(PortableData|\.git)(\\|$)' -or $f.Extension -in '.log', '.lnk', '.tmp' -or $f.Name -in $forbiddenNames) {
            throw "发布包包含用户数据/调试/凭据类文件：$relPath"
        }
        $bytes = [IO.File]::ReadAllBytes($f.FullName)
        if ($bytes.Length -eq 0) { continue }
        $texts = New-Object System.Collections.Generic.List[string]
        $texts.Add([Text.Encoding]::UTF8.GetString($bytes))
        foreach ($offset in 0, 1) {
            if ($bytes.Length -le $offset) { continue }
            $len = $bytes.Length - $offset
            if ($len % 2 -ne 0) { $len-- }
            if ($len -gt 0) { $texts.Add([Text.Encoding]::Unicode.GetString($bytes, $offset, $len)) }
        }
        foreach ($text in $texts) {
            foreach ($marker in $markers) {
                if ($text.IndexOf($marker, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                    throw "发布内容包含禁止的本机路径/构建批次标记「$marker」：$relPath（$PayloadPath）"
                }
            }
        }
    }
}
