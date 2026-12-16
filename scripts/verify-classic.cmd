@echo off
setlocal EnableExtensions DisableDelayedExpansion
pushd "%~dp0.." || exit /b 1
if /I not "%CD:~0,2%"=="D:" (
  echo Extract the complete source on D: before running this check.
  goto :failed
)
where dotnet.exe >nul 2>&1 || goto :failed
set "CACHE=%CD%\.classic-check"
set "TEMP=%CACHE%\tmp"
set "TMP=%TEMP%"
set "DOTNET_CLI_HOME=%CACHE%\cli"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1"
set "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true"
set "DOTNET_GENERATE_ASPNET_CERTIFICATE=false"
set "DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false"
set "MSBUILDDISABLENODEREUSE=1"
set "NUGET_PACKAGES=%CACHE%\packages"
set "NUGET_HTTP_CACHE_PATH=%CACHE%\http"
set "NUGET_SCRATCH=%CACHE%\nuget-temp"
set "NUGET_PLUGINS_CACHE_PATH=%CACHE%\plugins"
set "APPDATA=%CACHE%\profile"
set "LOCALAPPDATA=%CACHE%\local"
set "PSModuleAnalysisCachePath=%CACHE%\ps-cache"
for %%F in ("%TEMP%" "%DOTNET_CLI_HOME%" "%NUGET_PACKAGES%" "%NUGET_HTTP_CACHE_PATH%" "%NUGET_SCRATCH%" "%NUGET_PLUGINS_CACHE_PATH%" "%APPDATA%" "%LOCALAPPDATA%") do (
  if not exist "%%~F\" mkdir "%%~F" || goto :failed
)
for %%P in (Qisland.SelfTest Qisland.StoreContracts Qisland.ToolsContracts Qisland.App.Tests) do (
  dotnet build "tests\%%P\%%P.csproj" -c Release -m:1 -p:UseSharedCompilation=false || goto :failed
)
for %%P in (Qisland.SelfTest Qisland.StoreContracts Qisland.ToolsContracts) do (
  dotnet "tests\%%P\bin\Release\net8.0\%%P.dll" || goto :failed
)
for %%S in (classic-530 feedback-530 edge-530 split-530 island-refresh island-weather) do (
  dotnet "tests\Qisland.App.Tests\bin\Release\net8.0-windows10.0.19041.0\Qisland.App.Tests.dll" --%%S || goto :failed
)
echo Classic source checks passed. Native UI and hardware acceptance remain manual.
popd
exit /b 0

:failed
echo Classic verification failed. Read the error above.
popd
exit /b 1
