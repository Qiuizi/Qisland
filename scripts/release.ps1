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

候选产物位于 releases\<版本>\<本次构建>\，不进 git；每次构建保留在各自目录：
- Qisland-<版本>-win-x64.zip：依赖 .NET 8 桌面运行时，体积小；
- Qisland-<版本>-full-x64.zip：自带 .NET 8 运行时，解压即用。名字故意不含 win-x64，
  4.2.0 及更早的更新器只认 win-x64，不会误拿它；4.3.0 起自带运行时的安装只用这个包更新（见 Qisland.Core/ReleaseAsset.cs）。
- Qisland-<版本>-Setup.exe（5.0 起，可选）：本机装了 Inno Setup 6.5+ 时，基于上面自带运行时的发布目录打出来，
  脚本是 installer\Qisland.iss；默认装到 %LOCALAPPDATA%\Programs\Qisland、免管理员。装好的程序目录里有 hostfxr.dll，
  新版更新器会为安装版选择 Setup.exe。支持便携更新的旧版仍可通过 ZIP 升级应用。
  缺 ISCC 时停止，显式指定 -SkipInstaller 或 -NoFull 可跳过。SHA256SUMS-<版本>.txt 与本次产物放在同一个目录。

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
    [string]$Iscc = "",
    [string]$PackageCache = ""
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

$runId = "{0}-{1}" -f (Get-Date -Format 'yyyyMMddHHmmss'), ([Guid]::NewGuid().ToString('N').Substring(0, 8))
$stageDir = Join-Path "publish" "release-stage-$runId"
$buildDir = Join-Path "publish" "release-build-$runId"

try {
    # 1. 版本号写进 csproj（先写再测：下面的测试和发布都针对这个版本）
    if ($plan -eq 'write') {
        $x = Set-CsprojVersion $original $Version
        [IO.File]::WriteAllText((Resolve-Path $csproj), $x, (New-Object Text.UTF8Encoding $false))
        Write-Host "版本号 → $Version" -ForegroundColor Cyan
    }

    # 2. 重建 Qisland 的两套测试及其项目依赖。WinIslands 旧工程只在开发者主动构建时产出。
    $buildArtifacts = Join-Path $buildDir "artifacts"
    Write-Host "重建 Qisland 与测试…" -ForegroundColor Cyan
    dotnet build tests\Qisland.SelfTest\Qisland.SelfTest.csproj -c Release -p:ContinuousIntegrationBuild=true --artifacts-path $buildArtifacts --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "编译 Qisland.SelfTest 失败，已停止发版" }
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

    # 3. 发布（依赖框架，体积小；用户需要 .NET 8 桌面运行时。自带运行时的包在 4.5 步）。PathMap + ContinuousIntegrationBuild：源码与调试路径记成稳定虚拟根，不带本机目录或构建批次
    $out = Join-Path $buildDir "Qisland"
    $buildDirAbs = [IO.Path]::GetFullPath((Join-Path $root $buildDir))
    $pathMap = "$buildDirAbs=/_/build%2C$root=/_/qisland"
    dotnet publish $csproj -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -p:ContinuousIntegrationBuild=true "-p:PathMap=$pathMap" --artifacts-path $buildArtifacts -o $out --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "发布失败" }

    # 产物必须来自 Qisland.App，且版本与 csproj 一致；旧 WinIslands 即使放错位置也会在这里被拦下
    $exe = Join-Path $out "Qisland.exe"
    if (-not (Test-Path -LiteralPath $exe)) { throw "发布产物缺少 Qisland.exe：$exe" }
    $legacy = Get-ChildItem -LiteralPath $out -Recurse -File -Filter "WinIslands.Legacy.*" -ErrorAction SilentlyContinue
    if ($legacy) { throw "发布产物包含旧版 WinIslands.Legacy.*：$($legacy[0].FullName)" }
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
    Copy-ReleaseNotices -SourceRoot $root -Destination $out
    Set-ReleaseTimestamps -Path $out
    Assert-ReleasePayloadClean -PayloadPath $out -SourceRoot $root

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
        $outFull = Join-Path $buildDir "Qisland-full"
        dotnet publish $csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -p:ContinuousIntegrationBuild=true "-p:PathMap=$pathMap" --artifacts-path $buildArtifacts -o $outFull --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "发布（自带运行时）失败" }
        $exeFull = Join-Path $outFull "Qisland.exe"
        if (-not (Test-Path -LiteralPath $exeFull)) { throw "自带运行时的产物缺少 Qisland.exe" }
        if (-not (Test-Path -LiteralPath (Join-Path $outFull "hostfxr.dll"))) { throw "自带运行时的产物里没有 hostfxr.dll，不是自包含发布" }
        if (Get-ChildItem -LiteralPath $outFull -Recurse -File -Filter "WinIslands.Legacy.*" -ErrorAction SilentlyContinue) { throw "自带运行时的产物包含旧版 WinIslands.Legacy.*" }
        $infoFull = [Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-Path $exeFull))
        if ($infoFull.ProductVersion -ne $declaredVersion -or $infoFull.CompanyName -ne "Qisland.App") { throw "自带运行时的产物版本 / 入口不对：$($infoFull.CompanyName) v$($infoFull.ProductVersion)" }
        Copy-ReleaseNotices -SourceRoot $root -Destination $outFull
        Set-ReleaseTimestamps -Path $outFull
        Assert-ReleasePayloadClean -PayloadPath $outFull -SourceRoot $root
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
            Assert-ReleasePayloadClean -PayloadPath $stageSetupExe -SourceRoot $root
            Write-Host ("暂存打包 → {0}（{1:0.0} MB，安装程序）" -f $stageSetupExe, ((Get-Item $stageSetupExe).Length / 1MB)) -ForegroundColor Cyan
        }
    }

    # 4.65 独立便携版：同一份 5.3.2 源码经 Build-Portable.ps1 应用便携覆盖文件后打包；不含在官方更新器匹配的两个 ZIP 名中
    $portableName = "Qisland-$Version-portable-x64.zip"
    $stagePortableZip = Join-Path $stageDirAbs $portableName
    $portableRoot = Join-Path $buildDir "portable"
    $portableArgs = @{ OutputRoot = $portableRoot }
    $nugetCache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path ([Environment]::GetFolderPath('UserProfile')) '.nuget\packages' }
    if ($PackageCache) { $portableArgs.PackageCache = $PackageCache } elseif (Test-Path -LiteralPath $nugetCache -PathType Container) { $portableArgs.PackageCache = $nugetCache }
    Write-Host "构建独立便携版…" -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot "Build-Portable.ps1") @portableArgs
    $portableOut = Join-Path $portableRoot "Qisland-$Version"
    $portableExe = Join-Path $portableOut "Qisland.exe"
    if (-not (Test-Path -LiteralPath $portableExe)) { throw "独立便携版构建缺少 Qisland.exe：$portableExe" }
    if (Get-ChildItem -LiteralPath $portableOut -Recurse -File -Filter "WinIslands.Legacy.*" -ErrorAction SilentlyContinue) { throw "独立便携版包含旧版 WinIslands.Legacy.*" }
    if (Test-Path -LiteralPath (Join-Path $portableOut "hostfxr.dll")) { throw "独立便携版不应包含 hostfxr.dll（应依赖 .NET 8 桌面运行时）" }
    $infoPortable = [Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-Path $portableExe))
    if ($infoPortable.ProductVersion -ne $declaredVersion -or $infoPortable.CompanyName -ne "Qisland.App") { throw "独立便携版版本 / 入口不对：$($infoPortable.CompanyName) v$($infoPortable.ProductVersion)" }
    Copy-ReleaseNotices -SourceRoot $root -Destination $portableOut
    Set-ReleaseTimestamps -Path $portableOut
    Assert-ReleasePayloadClean -PayloadPath $portableOut -SourceRoot $root
    Compress-Archive -Path "$portableOut\*" -DestinationPath $stagePortableZip
    Write-Host ("暂存打包 → {0}（{1:0.0} MB，独立便携版，需 .NET 8 桌面运行时）" -f $stagePortableZip, ((Get-Item $stagePortableZip).Length / 1MB)) -ForegroundColor Cyan

    # 4.7 在暂存目录核验完整产物集合与 SHA-256（缺件或零字节直接失败，不覆盖 releases\）
    $stagedArtifacts = @($stageZip)
    if (-not $NoFull) { $stagedArtifacts += $stageZipFull }
    if ((-not $NoFull) -and (-not $SkipInstaller)) { $stagedArtifacts += $stageSetupExe }
    $stagedArtifacts += $stagePortableZip

    $lines = foreach ($f in $stagedArtifacts) {
        if (-not $f -or -not (Test-Path -LiteralPath $f -PathType Leaf)) { throw "缺少预期发布产物：$f" }
        if ((Get-Item -LiteralPath $f).Length -le 0) { throw "发布产物为空文件：$f" }
        $h = (Get-FileHash -Algorithm SHA256 -LiteralPath $f).Hash.ToLowerInvariant()
        $leaf = Split-Path -Leaf $f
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

    # 4.8 整套已校验产物一次移动到新目录。目录移动失败或进程中断时，上一套候选仍在自己的目录中。
    $releaseDir = Join-Path (Join-Path $root 'releases') $Version
    [void][IO.Directory]::CreateDirectory($releaseDir)
    $candidateDir = Join-Path $releaseDir $runId
    [IO.Directory]::Move($stageDirAbs, $candidateDir)
    Write-Host "完整候选目录：$candidateDir"

    $zip = Join-Path $candidateDir $zipName
    $zipFull = if ($zipFullName) { Join-Path $candidateDir $zipFullName } else { $null }
    $setupExe = if ($setupName) { Join-Path $candidateDir $setupName } else { $null }
    $portableZip = if ($portableName) { Join-Path $candidateDir $portableName } else { $null }
    $sums = Join-Path $candidateDir $sumsName
}
catch {
    Restore-Csproj
    throw
}
finally {
    if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $buildDir) { Remove-Item -LiteralPath $buildDir -Recurse -Force -ErrorAction SilentlyContinue }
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
$assets = @($zip); if ($zipFull) { $assets += $zipFull }; if ($setupExe) { $assets += $setupExe }; if ($portableZip) { $assets += $portableZip }; $assets += $sums
$ghArgs = @("release", "create", $tag) + $assets + @("--title", "Qisland $tag", "--notes", $Notes, "--verify-tag")
if ($pre) { $ghArgs += "--prerelease" } else { $ghArgs += "--latest" }
gh @ghArgs
if ($LASTEXITCODE -ne 0) { throw "创建 Release 失败" }
Write-Host "完成：https://github.com/Qiuizi/Qisland/releases/tag/$tag" -ForegroundColor Green
