# Synthetic directory regression test for scripts/Clean-Project.ps1 (8 rules).
# Runs exclusively inside temp directories; never touches the real repo, dist, or user data.
$ErrorActionPreference = "Stop"
$script = Join-Path $PSScriptRoot "Clean-Project.ps1"
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("qisland-clean-test-" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
$outside = Join-Path ([IO.Path]::GetTempPath()) ("qisland-clean-outside-" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
$passed = 0
$failed = 0
$err = $null

function Check([bool]$cond, [string]$name) {
    if ($cond) { $script:passed++; Write-Host "PASS  $name" -ForegroundColor Green }
    else { $script:failed++; Write-Host "FAIL  $name" -ForegroundColor Red }
}

function New-SynthProject([string]$name) {
    $dir = Join-Path $tmp $name
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    return $dir
}

try {
    New-Item -ItemType Directory -Path $tmp -Force | Out-Null
    New-Item -ItemType Directory -Path $outside -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $outside "keep-outside.txt") -Value "outside"

    # 1. 普通安全缓存可以清理（默认预览不删，-Execute 才删）
    $p1 = New-SynthProject "case1-safe-cache"
    $obj1 = Join-Path $p1 "src\App\obj"
    New-Item -ItemType Directory -Path $obj1 -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $obj1 "App.dll") -Value "cache"
    & $script -ProjectRoot $p1 | Out-Null
    Check (Test-Path -LiteralPath $obj1) "1a. preview mode does not delete safe cache"
    & $script -ProjectRoot $p1 -Execute | Out-Null
    Check (-not (Test-Path -LiteralPath $obj1)) "1b. execute mode deletes safe cache"

    # 2. dist 内存在 PortableData 时拒绝清理（且嵌套 PortableData 也不删）
    $p2 = New-SynthProject "case2-portabledata"
    $pd = Join-Path $p2 "dist\Qisland\PortableData"
    New-Item -ItemType Directory -Path $pd -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $pd "workbuddy-auth.bin") -Value "secret"
    $nestedObj = Join-Path $p2 "src\App\obj\sub\PortableData"
    New-Item -ItemType Directory -Path $nestedObj -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $nestedObj "user.json") -Value "{}"
    & $script -ProjectRoot $p2 -Execute | Out-Null
    Check (Test-Path -LiteralPath (Join-Path $pd "workbuddy-auth.bin")) "2a. dist/Qisland/PortableData protected"
    Check (Test-Path -LiteralPath (Join-Path $nestedObj "user.json")) "2b. nested PortableData inside obj protected"

    # 3. 存在 .no-clean 时拒绝清理
    $p3 = New-SynthProject "case3-noclean"
    $obj3 = Join-Path $p3 "src\App\obj"
    New-Item -ItemType Directory -Path $obj3 -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $obj3 ".no-clean") -Value ""
    Set-Content -LiteralPath (Join-Path $obj3 "App.dll") -Value "cache"
    & $script -ProjectRoot $p3 -Execute | Out-Null
    Check (Test-Path -LiteralPath $obj3) "3. .no-clean directory skipped"

    # 4. 存在未知用户文件时拒绝清理
    $p4 = New-SynthProject "case4-unknown-file"
    $obj4 = Join-Path $p4 "src\App\obj"
    New-Item -ItemType Directory -Path $obj4 -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $obj4 "my-notes.docx") -Value "user"
    & $script -ProjectRoot $p4 -Execute | Out-Null
    Check (Test-Path -LiteralPath (Join-Path $obj4 "my-notes.docx")) "4. unknown user file directory skipped"

    # 5. 存在链接/联接点跳出项目时拒绝清理
    $p5 = New-SynthProject "case5-junction"
    $obj5 = Join-Path $p5 "src\App\obj"
    New-Item -ItemType Directory -Path $obj5 -Force | Out-Null
    $junc = Join-Path $obj5 "escape"
    cmd /c "mklink /J `"$junc`" `"$outside`"" | Out-Null
    & $script -ProjectRoot $p5 -Execute | Out-Null
    Check (Test-Path -LiteralPath (Join-Path $outside "keep-outside.txt")) "5a. target outside junction preserved"
    Check (Test-Path -LiteralPath $obj5) "5b. directory containing junction skipped"
    if (Test-Path -LiteralPath $junc) { cmd /c "rmdir `"$junc`"" | Out-Null }

    # 6. 运行中的程序目录不会被删除（检查当前项目 dist/Qisland 不在清理计划内）
    $p6 = New-SynthProject "case6-running-prefix"
    $dist6 = Join-Path $p6 "dist\Qisland"
    New-Item -ItemType Directory -Path $dist6 -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $dist6 "Qisland.exe") -Value "exe"
    $sib = Join-Path $tmp "case6-running-prefix-other\src\App\obj"
    New-Item -ItemType Directory -Path $sib -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $sib "App.dll") -Value "other"
    & $script -ProjectRoot $p6 -Execute | Out-Null
    Check (Test-Path -LiteralPath (Join-Path $dist6 "Qisland.exe")) "6a. dist/Qisland binary preserved"
    Check (Test-Path -LiteralPath (Join-Path $sib "App.dll")) "6b. sibling prefix directory untouched"

    # 7. 未提交源码不会被删除
    $p7 = New-SynthProject "case7-source"
    $src7 = Join-Path $p7 "src\App"
    New-Item -ItemType Directory -Path $src7 -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $src7 "Program.cs") -Value "// uncommitted"
    New-Item -ItemType Directory -Path (Join-Path $src7 "obj") -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $src7 "obj\a.dll") -Value "cache"
    & $script -ProjectRoot $p7 -Execute | Out-Null
    Check (Test-Path -LiteralPath (Join-Path $src7 "Program.cs")) "7. source files preserved when cleaning obj"

    # 8. 清理脚本重复运行安全（幂等）
    $p8 = New-SynthProject "case8-idempotent"
    $obj8 = Join-Path $p8 "tests\T\obj"
    New-Item -ItemType Directory -Path $obj8 -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $obj8 "t.dll") -Value "cache"
    & $script -ProjectRoot $p8 -Execute | Out-Null
    & $script -ProjectRoot $p8 -Execute | Out-Null
    Check ($LASTEXITCODE -eq 0 -and -not (Test-Path -LiteralPath $obj8)) "8. repeat run is safe and idempotent"
}
catch {
    $err = $_
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
}
finally {
    if (Test-Path -LiteralPath $tmp) {
        Get-ChildItem -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue |
            Where-Object { $_.LinkType -or ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) } |
            ForEach-Object { cmd /c "rmdir `"$($_.FullName)`"" | Out-Null }
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $outside) {
        Remove-Item -LiteralPath $outside -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "`nClean-Project regression: $passed passed, $failed failed"
if ($err -or $failed -gt 0 -or $passed -lt 11) { exit 1 }
Write-Host "CLEAN_TEST_OK"
