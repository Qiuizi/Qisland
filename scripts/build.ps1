# 构建 Qisland。成功时打印 BUILD_OK。
# 构建成功后自动清理本轮可安全重建的测试中间产物（详见 Clean-Project.ps1 的保护规则）。
$ErrorActionPreference = "Stop"
Set-Location (Split-Path $PSScriptRoot -Parent)
dotnet build Qisland.sln -c Release -p:EnableWindowsTargeting=true
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
# 构建失败时上面已退出，保留 obj/bin 供诊断；成功后清理缓存（保留 bin，避免下次全量重建）
pwsh -NoProfile -File (Join-Path $PSScriptRoot "Clean-Project.ps1") -Execute -KeepLogs
Write-Host "BUILD_OK"
