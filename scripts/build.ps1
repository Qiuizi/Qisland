# 构建 Qisland。成功时打印 BUILD_OK。
# 注意：不再自动调用清理脚本，避免任何误删风险；如需清理仅对显式构建清单执行 scripts/Clean-Project.ps1。
$ErrorActionPreference = "Stop"
Set-Location (Split-Path $PSScriptRoot -Parent)
dotnet build Qisland.sln -c Release -p:EnableWindowsTargeting=true
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "BUILD_OK"
