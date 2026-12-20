# Build the portable Windows x64 distribution from this source checkout.
param([string]$OutputRoot = '', [string]$PackageCache = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$root = (Resolve-Path -LiteralPath $root).Path
. (Join-Path $PSScriptRoot 'release-lib.ps1')
if (!$OutputRoot) { $OutputRoot = Join-Path $root ('.portable-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
$out = [IO.Path]::GetFullPath($OutputRoot)
$parent = Split-Path -Parent $out
if (!(Test-Path -LiteralPath $parent -PathType Container)) { throw "Create the output parent directory first: $parent" }
if (Test-Path -LiteralPath $out) { throw "OutputRoot must be a new directory: $out" }
if ($PackageCache -and !(Test-Path -LiteralPath $PackageCache -PathType Container)) { throw 'PackageCache must exist.' }
$overlay = Join-Path $PSScriptRoot 'portable'
$app = Join-Path $root 'src\Qisland.App'
$projectXml = [xml](Get-Content -LiteralPath (Join-Path $app 'Qisland.App.csproj') -Raw -Encoding UTF8)
$projectVersion = @($projectXml.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0].Trim()
if ($projectVersion -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z\.]+)?$') { throw "Invalid project Version in Qisland.App.csproj: $projectVersion" }
$expected = @{
    'App.cs' = 'FA4EB3139BDBA1A99AECF19892260B2426600BBE137278688414502B5CD3A6F3'
    'TrayControls.xaml' = '92a922bc3aa7237c92ef287078f0f6f6880204519e671cde27cb2f946031c5b5'
}
# Protect against applying stale overlays. A Git checkout may use CRLF.
foreach ($name in $expected.Keys) {
    $normalized = [IO.File]::ReadAllText((Join-Path $app $name)).Replace("`r`n","`n")
    $digest = [Security.Cryptography.SHA256]::Create()
    try { $hex = [BitConverter]::ToString($digest.ComputeHash([Text.Encoding]::UTF8.GetBytes($normalized))).Replace('-','') }
    finally { $digest.Dispose() }
    if ($hex -ne $expected[$name]) { throw "Portable overlay must be reconciled with changed $name." }
}
$copy = Join-Path $out 'Source'
$target = Join-Path $out "Qisland-$projectVersion"
[IO.Directory]::CreateDirectory($copy) | Out-Null
foreach ($name in @('src', 'integrations', 'plugins', 'themes')) {
    robocopy (Join-Path $root $name) (Join-Path $copy $name) /E /XJ /R:0 /W:0 /XD 'bin' 'obj' '.git' /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Failed to copy $name" }
}
Copy-Item -LiteralPath "$root\global.json" -Destination $copy
foreach ($name in $expected.Keys) { Copy-Item -LiteralPath "$overlay\$name" -Destination "$copy\src\Qisland.App\$name" -Force }

$settings = @{
    DOTNET_GENERATE_ASPNET_CERTIFICATE='false'; DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false'
    DOTNET_CLI_TELEMETRY_OPTOUT='1'; DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'
    DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true'; MSBUILDDISABLENODEREUSE='1'
}
foreach ($name in @('TMP','TEMP','DOTNET_CLI_HOME','NUGET_HTTP_CACHE_PATH','NUGET_SCRATCH','NUGET_PLUGINS_CACHE_PATH','DOTNET_BUNDLE_EXTRACT_BASE_DIR')) {
    $location = Join-Path $out "cache\$name"
    [IO.Directory]::CreateDirectory($location) | Out-Null
    $settings[$name] = $location
}
$settings.NUGET_PACKAGES = Join-Path $out 'cache\packages'
$extra = @()
if ($PackageCache) {
    $settings.NUGET_PACKAGES = (Resolve-Path -LiteralPath $PackageCache).Path
    $extra = @("-p:RestoreSources=$($settings.NUGET_PACKAGES)", '-p:NuGetAudit=false')
}
$before = @{}
try {
    foreach ($name in $settings.Keys) {
        $before[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,$settings[$name],'Process')
    }
    Push-Location $copy
    try {
        # 把暂存源码根映射到稳定虚拟根：CallerFilePath / 调试路径不携带本机项目目录或构建批次。
        $pathMap = "$copy=/_/qisland"
        dotnet publish 'src\Qisland.App\Qisland.App.csproj' -c Release -r win-x64 --self-contained false -m:1 -p:QislandPortable=true -p:UseSharedCompilation=false -p:DebugType=none -p:DebugSymbols=false "-p:PathMap=$pathMap" -o $target @extra
        if ($LASTEXITCODE) { throw 'Portable publish failed.' }
        foreach ($name in @('Qisland.exe','Qisland.dll','Qisland.runtimeconfig.json','QRCoder.dll','integrations\workbuddy-checkin\LICENSE')) {
            if (!(Test-Path -LiteralPath "$target\$name" -PathType Leaf)) { throw "Incomplete output: $name" }
        }
        Copy-ReleaseNotices -SourceRoot $root -Destination $target
        Assert-ReleasePayloadClean -PayloadPath $target -SourceRoot $root
        "Ready: $target\Qisland.exe"
    } finally { Pop-Location }
} finally {
    foreach ($name in $before.Keys) { [Environment]::SetEnvironmentVariable($name,$before[$name],'Process') }
}
