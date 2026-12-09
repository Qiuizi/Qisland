<#
一键发版：核对工作区和提交 → 改版本号 → 跑全部测试 → 发布并校验产物 → 打包 → 只提交版本号文件并打标签 → 推到 GitHub → 建 Release。
岛上的自动更新会在 6 小时内（或托盘「检查更新」时）发现它。

用法（在仓库根目录，工作区必须干净，-ExpectedCommit 填你确认过要发的那个提交）：
  .\scripts\release.ps1 1.0.1 "修好了天气卡片；组件页更顺滑" -ExpectedCommit 1a2b3c4
  .\scripts\release.ps1 1.1.0-preview.2 -Notes "试验功能" -ExpectedCommit 1a2b3c4   # 带 - 的版本会标成预发布
  .\scripts\release.ps1 1.0.1 -NotesFile notes.md -ExpectedCommit 1a2b3c4             # 长更新说明放文件里
  .\scripts\release.ps1 1.0.1 "..." -ExpectedCommit 1a2b3c4 -DryRun                    # 只打包，不提交不推送，结束后还原版本号
  .\scripts\release.ps1 1.0.1 "..." -ExpectedCommit 1a2b3c4 -NoFull                    # 只打依赖运行时的小包，不打自带运行时的包（也就没有 Setup.exe）
  .\scripts\release.ps1 1.0.1 "..." -ExpectedCommit 1a2b3c4 -SkipInstaller             # 不打 Setup.exe（即使装了 Inno Setup）

每次发两个包（都在 releases\ 里，不进 git）：
- Qisland-<版本>-win-x64.zip：依赖 .NET 8 桌面运行时，体积小；
- Qisland-<版本>-full-x64.zip：自带 .NET 8 运行时，解压即用。名字故意不含 win-x64，
  4.2.0 及更早的更新器只认 win-x64，不会误拿它；4.3.0 起自带运行时的安装只用这个包更新（见 Qisland.Core/ReleaseAsset.cs）。
- Qisland-<版本>-Setup.exe（5.0 起，可选）：本机装了 Inno Setup 6.5+ 时，基于上面自带运行时的发布目录打出来，
  脚本是 installer\Qisland.iss；默认装到 %LOCALAPPDATA%\Programs\Qisland、免管理员。装好的程序目录里有 hostfxr.dll，
  更新器把它当自带运行时的安装，之后只用 -full-x64.zip 覆盖；Setup.exe 不是 .zip，任何版本的更新器都不会去下载它。
  没装 Inno Setup 就跳过这一步（提示一句），不影响两个 zip。所有产物的 SHA-256 写进 releases\SHA256SUMS-<版本>.txt。

安全约定：
- 开始前工作区必须干净、HEAD 必须正好是 -ExpectedCommit，否则什么都不改；
- 先写版本号再跑测试（测的就是要发的版本）；测试 / 发布 / 校验任何一步失败都把 csproj 还原；
- 只显式暂存 csproj，提交后核对父提交和改动文件；每条 git 命令都检查退出码；
- HEAD 上的 csproj 已经是目标版本（版本号单独提交过）时，不写文件、不新建提交，核对后直接给这个 HEAD 打标签发布；
  -DryRun 也走同一个判断和核对，只是在提交 / 打标签之前停下。
#>
param(
    [Parameter(Mandatory = $true, Position = 0)][string]$Version,
    [Parameter(Position = 1)][string]$Notes = "",
    [string]$NotesFile = "",
    [string]$Remote = "github",
    [Parameter(Mandatory = $true)][string]$ExpectedCommit,
    [switch]$DryRun,
    [switch]$NoFull,
    [switch]$SkipInstaller,
    [string]$Iscc = ""
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

# Invoke-Git、Get-VersionPlan、Assert-ReleaseFromHead 等纯函数在 release-lib.ps1 里（有独立的行为测试）
. (Join-Path $PSScriptRoot 'release-lib.ps1')

$Version = $Version.TrimStart('v')
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z\.]+)?$') { throw "版本号要像 1.0.1 或 1.1.0-preview.2，收到的是 $Version" }
$tag = "v$Version"
$pre = $Version.Contains('-')
$csproj = "src\Qisland.App\Qisland.App.csproj"
$csprojGit = "src/Qisland.App/Qisland.App.csproj"

# 0. 发版前核对：工作区干净、HEAD 正是预期的提交、标签还没用过。任何一项不对都不动文件
$dirty = Invoke-Git status --porcelain
if ($dirty) { throw "工作区不干净，先提交或清理：`n$($dirty -join "`n")" }
$expected = (Invoke-Git rev-parse --verify "$ExpectedCommit^{commit}" | Select-Object -First 1).Trim()
$head = (Invoke-Git rev-parse HEAD | Select-Object -First 1).Trim()
if ($head -ne $expected) { throw "HEAD 是 $head，不是预期的 $expected，已停止发版" }
if (Invoke-Git tag -l $tag) { throw "标签 $tag 已经存在" }
if ($NotesFile) { $Notes = Get-Content $NotesFile -Raw -Encoding UTF8 }
if (-not $Notes) {
    $since = $null
    try { $since = (Invoke-Git describe --tags --abbrev=0 | Select-Object -First 1) } catch { $since = $null }   # 没有任何标签时 describe 会失败
    $range = if ($since) { "$since..HEAD" } else { "HEAD" }
    $Notes = (Invoke-Git log --pretty="- %s" $range) -join "`n"
}
if (-not $Notes) { $Notes = "Qisland $tag" }

$original = [IO.File]::ReadAllText((Resolve-Path $csproj))
function Restore-Csproj {
    if ($plan -ne 'write') { return }   # 版本号已提交的分支从没改过 csproj，不需要还原
    [IO.File]::WriteAllText((Resolve-Path $csproj), $original, (New-Object Text.UTF8Encoding $false))
    Write-Host "已还原 $csproj" -ForegroundColor Yellow
}

# 0.5 判断版本号是否已经提交在 HEAD 上
$plan = Get-VersionPlan $original $Version
if ($plan -eq 'committed') {
    Assert-ReleaseFromHead $csprojGit $Version $expected
    Write-Host "版本号已在 HEAD 提交（$expected 的 csproj 就是 $Version）：不改 csproj、不新建提交，直接从这个提交发布" -ForegroundColor Cyan
}

$runId = "{0}-{1}" -f (Get-Date -Format 'yyyyMMddHHmmss'), $PID
$stageDir = Join-Path "publish" "release-stage-$runId"
$backupDir = Join-Path "publish" "release-backup-$runId"

try {
    # 1. 版本号写进 csproj（先写再测：下面的测试和发布都针对这个版本）
    if ($plan -eq 'write') {
        $x = Set-CsprojVersion $original $Version
        [IO.File]::WriteAllText((Resolve-Path $csproj), $x, (New-Object Text.UTF8Encoding $false))
        Write-Host "版本号 → $Version" -ForegroundColor Cyan
    }

    # 2. 显式重建并运行全量测试（SelfTest 与 App.Tests）；任一步失败都立即停止打包/发布并还原版本号
    $buildArtifacts = "publish\build"
    if (Test-Path $buildArtifacts) { Remove-Item $buildArtifacts -Recurse -Force }
    Write-Host "重建解决方案与测试…" -ForegroundColor Cyan
    dotnet build Qisland.sln -c Release -p:ContinuousIntegrationBuild=true --artifacts-path $buildArtifacts --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "编译 Qisland.sln 失败，已停止发版" }
    dotnet build tests\Qisland.App.Tests\Qisland.App.Tests.csproj -c Release -p:ContinuousIntegrationBuild=true --artifacts-path $buildArtifacts --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "编译 Qisland.App.Tests 失败，已停止发版" }

    $selfTestExe = Join-Path $buildArtifacts "bin\Qisland.SelfTest\release\Qisland.SelfTest.exe"
    $appTestsExe = Join-Path $buildArtifacts "bin\Qisland.App.Tests\release\Qisland.App.Tests.exe"
    if (-not (Test-Path -LiteralPath $selfTestExe)) { throw "找不到编译后的 SelfTest：$selfTestExe" }
    if (-not (Test-Path -LiteralPath $appTestsExe)) { throw "找不到编译后的 App.Tests：$appTestsExe" }

    Write-Host "运行 Qisland.SelfTest…" -ForegroundColor Cyan
    & $selfTestExe
    if ($LASTEXITCODE -ne 0) { throw "Qisland.SelfTest 失败（退出码 $LASTEXITCODE），已停止发版" }

    Write-Host "运行 Qisland.App.Tests…" -ForegroundColor Cyan
    & $appTestsExe
    if ($LASTEXITCODE -ne 0) { throw "Qisland.App.Tests 失败（退出码 $LASTEXITCODE），已停止发版" }

    # 3. 发布（依赖框架，体积小；用户需要 .NET 8 桌面运行时。自带运行时的包在 4.5 步）。ContinuousIntegrationBuild：dll / pdb 里的源码路径记成 /_/，不带本机目录
    $out = "publish\Qisland"
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    dotnet publish $csproj -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -p:ContinuousIntegrationBuild=true --artifacts-path $buildArtifacts -o $out --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "发布失败" }

    # 产物必须来自 Qisland.App，且版本与 csproj 一致；旧 WinIslands 即使放错位置也会在这里被拦下
    $exe = Join-Path $out "Qisland.exe"
    if (-not (Test-Path -LiteralPath $exe)) { throw "发布产物缺少 Qisland.exe：$exe" }
    $legacy = Get-ChildItem -LiteralPath $out -Recurse -File -Filter "WinIslands.Legacy.exe" -ErrorAction SilentlyContinue
    if ($legacy) { throw "发布产物包含旧版 WinIslands.Legacy.exe：$($legacy[0].FullName)" }
    $projectXml = [xml](Get-Content $csproj -Raw -Encoding UTF8)
    $declaredVersion = @($projectXml.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0].Trim()
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-Path $exe))
    if ($info.ProductVersion -ne $declaredVersion) {
        throw "产物版本 $($info.ProductVersion) 与 csproj 的 $declaredVersion 不一致"
    }
    if ($info.CompanyName -ne "Qisland.App") {
        throw "产物入口是 $($info.CompanyName)，不是 Qisland.App"
    }
    Write-Host "产物校验通过：Qisland.App v$($info.ProductVersion)" -ForegroundColor Green

    # 4. 在独立暂存目录打包并整套核验，通过后再交付到 releases\（publish\ 和 releases\ 都在 .gitignore 里）
    if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
    New-Item -ItemType Directory -Force $stageDir | Out-Null
    $stageDirAbs = (Resolve-Path -LiteralPath $stageDir).Path

    $zipName = "Qisland-$Version-win-x64.zip"
    $stageZip = Join-Path $stageDirAbs $zipName
    Compress-Archive -Path "$out\*" -DestinationPath $stageZip
    Write-Host ("暂存打包 → {0}（{1:0.0} MB）" -f $stageZip, ((Get-Item $stageZip).Length / 1MB)) -ForegroundColor Cyan

    # 4.5 自带 .NET 8 运行时的包：没装运行时的电脑解压就能用
    $zipFullName = $null
    $stageZipFull = $null
    if (-not $NoFull) {
        $outFull = "publish\Qisland-full"
        if (Test-Path $outFull) { Remove-Item $outFull -Recurse -Force }
        dotnet publish $csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -p:ContinuousIntegrationBuild=true --artifacts-path $buildArtifacts -o $outFull --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "发布（自带运行时）失败" }
        $exeFull = Join-Path $outFull "Qisland.exe"
        if (-not (Test-Path -LiteralPath $exeFull)) { throw "自带运行时的产物缺少 Qisland.exe" }
        if (-not (Test-Path -LiteralPath (Join-Path $outFull "hostfxr.dll"))) { throw "自带运行时的产物里没有 hostfxr.dll，不是自包含发布" }
        if (Get-ChildItem -LiteralPath $outFull -Recurse -File -Filter "WinIslands.Legacy.exe" -ErrorAction SilentlyContinue) { throw "自带运行时的产物包含旧版 WinIslands.Legacy.exe" }
        $infoFull = [Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-Path $exeFull))
        if ($infoFull.ProductVersion -ne $declaredVersion -or $infoFull.CompanyName -ne "Qisland.App") { throw "自带运行时的产物版本 / 入口不对：$($infoFull.CompanyName) v$($infoFull.ProductVersion)" }
        $zipFullName = "Qisland-$Version-full-x64.zip"
        if ($zipFullName -match 'win-x64') { throw "自带运行时的包名不能含 win-x64（旧版更新器会误拿）" }
        $stageZipFull = Join-Path $stageDirAbs $zipFullName
        Compress-Archive -Path "$outFull\*" -DestinationPath $stageZipFull
        Write-Host ("暂存打包 → {0}（{1:0.0} MB，自带运行时）" -f $stageZipFull, ((Get-Item $stageZipFull).Length / 1MB)) -ForegroundColor Cyan
    }

    # 4.6 Setup.exe：基于自带运行时的发布目录（和 full 包同一份文件）。缺 ISCC 时直接报错停止，除非显式传 -SkipInstaller 或 -NoFull
    $setupName = $null
    $stageSetupExe = $null
    if ($NoFull -and -not $SkipInstaller) { Write-Host "-NoFull：没有自带运行时的发布目录，跳过 Setup.exe" -ForegroundColor Yellow }
    elseif (-not $SkipInstaller) {
        $isccExe = Find-Iscc $Iscc
        if (-not $isccExe) {
            throw "缺少 Inno Setup 6（ISCC.exe），无法生成 Setup.exe。装上后重跑即可（winget install --id JRSoftware.InnoSetup -e），或显式传 -SkipInstaller 跳过安装包"
        } else {
            $setupName = Get-SetupFileName $Version
            $stageSetupExe = Join-Path $stageDirAbs $setupName
            $isccArgs = @(
                "/Q",
                "/DAppVersion=$Version",
                "/DAppVersionNumeric=$(Get-NumericVersion $Version)",
                "/DSourceDir=$((Resolve-Path $outFull).Path)",
                "/DOutputDir=$stageDirAbs",
                (Join-Path $root "installer\Qisland.iss")
            )
            Write-Host "打安装包（$isccExe）…" -ForegroundColor Cyan
            & $isccExe @isccArgs
            if ($LASTEXITCODE -ne 0) { throw "Inno Setup 编译失败（退出码 $LASTEXITCODE）" }
            if (-not (Test-Path -LiteralPath $stageSetupExe)) { throw "Inno Setup 没有产出 $stageSetupExe" }
            $setupInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-Path $stageSetupExe))
            # Inno Setup 会把版本字符串用空格补齐到固定长度，比较前先去掉首尾空白
            $setupVersion = ("$($setupInfo.ProductVersion)").Trim([char]0, ' ')
            if ($setupVersion -ne $Version) { throw "Setup.exe 的版本是「$setupVersion」，不是 $Version" }
            Write-Host ("暂存打包 → {0}（{1:0.0} MB，安装程序）" -f $stageSetupExe, ((Get-Item $stageSetupExe).Length / 1MB)) -ForegroundColor Cyan
        }
    }

    # 4.7 在暂存目录核验完整产物集合与 SHA-256（缺件或零字节直接失败，不覆盖 releases\）
    $stagedArtifacts = @($stageZip)
    if (-not $NoFull) { $stagedArtifacts += $stageZipFull }
    if ((-not $NoFull) -and (-not $SkipInstaller)) { $stagedArtifacts += $stageSetupExe }
    $expectedHashes = @{}
    $lines = foreach ($f in $stagedArtifacts) {
        if (-not $f -or -not (Test-Path -LiteralPath $f -PathType Leaf)) { throw "缺少预期发布产物：$f" }
        if ((Get-Item -LiteralPath $f).Length -le 0) { throw "发布产物为空文件：$f" }
        $h = (Get-FileHash -Algorithm SHA256 -LiteralPath $f).Hash.ToLowerInvariant()
        $leaf = Split-Path -Leaf $f
        $expectedHashes[$leaf] = $h
        Write-Host "SHA-256  $h  $leaf"
        "$h  $leaf"
    }
    $sumsName = "SHA256SUMS-$Version.txt"
    $stageSums = Join-Path $stageDirAbs $sumsName
    [IO.File]::WriteAllText($stageSums, (($lines -join "`n") + "`n"), (New-Object Text.UTF8Encoding $false))

    if ($plan -eq 'committed') {
        # 测试、发布、打包之后再核一遍：工作区仍干净（publish\ releases\ 在 .gitignore 里）、HEAD 没变
        Assert-ReleaseFromHead $csprojGit $Version $expected
    }

    # 4.8 全部产物与校验生成通过后，原子交付到 releases\（交付失败时完整回滚上一套；若回滚也失败则保留已校验备份路径）
    New-Item -ItemType Directory -Force releases | Out-Null
    $deliverNames = @($stagedArtifacts | ForEach-Object { Split-Path -Leaf $_ }) + @($sumsName)
    $backupDirAbs = [IO.Path]::GetFullPath($backupDir)
    if (Test-Path -LiteralPath $backupDir) { Remove-Item -LiteralPath $backupDir -Recurse -Force }
    New-Item -ItemType Directory -Force $backupDir | Out-Null
    $backedUp = @()
    $backupHashes = @{}
    $newlyCreated = @()
    foreach ($name in $deliverNames) {
        $dst = Join-Path "releases" $name
        if (Test-Path -LiteralPath $dst -PathType Leaf) {
            $bak = Join-Path $backupDir $name
            $origHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $dst).Hash.ToLowerInvariant()
            Copy-Item -LiteralPath $dst -Destination $bak -Force
            $bakHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $bak).Hash.ToLowerInvariant()
            if ($bakHash -ne $origHash) { throw "备份旧产物校验失败，已停止交付：$name" }
            $backedUp += $name
            $backupHashes[$name] = $origHash
        }
        else {
            $newlyCreated += $name
        }
    }
    $keepBackupDir = $false
    try {
        foreach ($name in $deliverNames) {
            $src = Join-Path $stageDirAbs $name
            $dst = Join-Path "releases" $name
            Copy-Item -LiteralPath $src -Destination $dst -Force
        }
        foreach ($leaf in $expectedHashes.Keys) {
            $dst = Join-Path "releases" $leaf
            $actualH = (Get-FileHash -Algorithm SHA256 -LiteralPath $dst).Hash.ToLowerInvariant()
            if ($actualH -ne $expectedHashes[$leaf]) { throw "交付后哈希校验不一致：$leaf" }
        }
        $sumsDst = Join-Path "releases" $sumsName
        $expectedSumsHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $stageSums).Hash.ToLowerInvariant()
        $actualSumsHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $sumsDst).Hash.ToLowerInvariant()
        if ($actualSumsHash -ne $expectedSumsHash) { throw "交付后校验清单不一致：$sumsName" }
    }
    catch {
        $deliverErr = $_.Exception.Message
        $rollbackErrors = @()
        foreach ($name in $newlyCreated) {
            $dst = Join-Path "releases" $name
            if (Test-Path -LiteralPath $dst -PathType Leaf) {
                try {
                    Remove-Item -LiteralPath $dst -Force
                    if (Test-Path -LiteralPath $dst -PathType Leaf) {
                        $rollbackErrors += "无法移除未完成新增文件 $name"
                    }
                }
                catch {
                    $rollbackErrors += "移除未完成新增文件 $name 失败：$($_.Exception.Message)"
                }
            }
        }
        foreach ($name in $backedUp) {
            $bak = Join-Path $backupDir $name
            $dst = Join-Path "releases" $name
            if (-not (Test-Path -LiteralPath $bak -PathType Leaf)) {
                $rollbackErrors += "缺少备份 $name"
                continue
            }
            try {
                Copy-Item -LiteralPath $bak -Destination $dst -Force
                $restoredH = (Get-FileHash -Algorithm SHA256 -LiteralPath $dst).Hash.ToLowerInvariant()
                if ($restoredH -ne $backupHashes[$name]) {
                    $rollbackErrors += "回写 $name 后 SHA-256 与旧备份不一致"
                }
            }
            catch {
                $rollbackErrors += "回写 $name 失败：$($_.Exception.Message)"
            }
        }
        if ($rollbackErrors.Count -gt 0) {
            $keepBackupDir = $true
            throw "交付失败（$deliverErr），且回滚旧产物失败（$($rollbackErrors -join '; ')）；上一套已校验备份完整保留在：$backupDirAbs"
        }
        throw "交付失败（$deliverErr），已完整回滚上一套产物"
    }

    $zip = "releases\$zipName"
    $zipFull = if ($zipFullName) { "releases\$zipFullName" } else { $null }
    $setupExe = if ($setupName) { "releases\$setupName" } else { $null }
    $sums = "releases\$sumsName"
}
catch {
    Restore-Csproj
    throw
}
finally {
    if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue }
    if ((-not $keepBackupDir) -and (Test-Path -LiteralPath $backupDir)) { Remove-Item -LiteralPath $backupDir -Recurse -Force -ErrorAction SilentlyContinue }
}
if ($DryRun) {
    Restore-Csproj
    Write-Host "DryRun：到此为止（分支：$plan；没有提交、没有打标签、没有推送，工作区保持干净）" -ForegroundColor Yellow
    return
}

if ($plan -eq 'write') {
    # 5. 只暂存 csproj，提交后核对：父提交是发版前的 HEAD，改动的只有 csproj，工作区干净
    Invoke-Git add -- $csproj
    $staged = @(Invoke-Git diff --cached --name-only)
    if ($staged.Count -ne 1 -or $staged[0].Trim() -ne $csprojGit) { throw "暂存区不是只有 $csprojGit：$($staged -join ', ')" }
    Invoke-Git commit -q -m "发布 $tag"
    $parent = (Invoke-Git rev-parse "HEAD^" | Select-Object -First 1).Trim()
    if ($parent -ne $expected) { throw "发版提交的父提交是 $parent，不是 $expected" }
    $changed = @(Invoke-Git diff --name-only "HEAD^" HEAD)
    if ($changed.Count -ne 1 -or $changed[0].Trim() -ne $csprojGit) { throw "发版提交改动了意料之外的文件：$($changed -join ', ')" }
    $left = Invoke-Git status --porcelain
    if ($left) { throw "提交后工作区仍有改动：`n$($left -join "`n")" }
}

# 6. 打标签、推送
Invoke-Git tag -a $tag -m "Qisland $tag"
Invoke-Git -c http.postBuffer=524288000 -c http.version=HTTP/1.1 -c credential.helper= -c "credential.helper=!gh auth git-credential" push $Remote HEAD:main --follow-tags

# 7. 建 Release，附上压缩包
$assets = @($zip); if ($zipFull) { $assets += $zipFull }; if ($setupExe) { $assets += $setupExe }; $assets += $sums
$ghArgs = @("release", "create", $tag) + $assets + @("--title", "Qisland $tag", "--notes", $Notes, "--verify-tag")
if ($pre) { $ghArgs += "--prerelease" } else { $ghArgs += "--latest" }
gh @ghArgs
if ($LASTEXITCODE -ne 0) { throw "创建 Release 失败" }
Write-Host "完成：https://github.com/Qiuizi/Qisland/releases/tag/$tag" -ForegroundColor Green
