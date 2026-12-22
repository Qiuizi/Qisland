# Synthetic regression test suite for scripts/Clean-Project.ps1 and scripts/build.ps1.
# Strictly isolated in a temp folder; never touches the real repo, dist, releases, or user data.
$ErrorActionPreference = "Stop"
$script = Join-Path $PSScriptRoot "Clean-Project.ps1"
$buildScript = Join-Path $PSScriptRoot "build.ps1"
$tmp = Join-Path (Split-Path $PSScriptRoot -Parent) (".local\qisland-clean-test-" + [Guid]::NewGuid().ToString("N"))
$outside = Join-Path $tmp "outside"
$passed = 0
$failed = 0
$err = $null

function Check([bool]$cond, [string]$name) {
    if ($cond) { $script:passed++; Write-Host "PASS  $name" -ForegroundColor Green }
    else { $script:failed++; Write-Host "FAIL  $name" -ForegroundColor Red }
}

function Sha256([string]$path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($path)
    try {
        $bytes = $sha.ComputeHash($stream)
        return ([BitConverter]::ToString($bytes)).Replace("-", "").ToLowerInvariant()
    } finally {
        $stream.Dispose()
        $sha.Dispose()
    }
}

function Write-Manifest([string]$manifestPath, [string]$root, [array]$entries) {
    $obj = [ordered]@{ schema = 1; root = $root; entries = $entries }
    $json = $obj | ConvertTo-Json -Depth 6
    [IO.File]::WriteAllText($manifestPath, $json, (New-Object Text.UTF8Encoding $false))
}

function Run-Clean([string[]]$cleanArgs) {
    $exe = (Get-Process -Id $PID).Path
    $fullArgs = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $script) + $cleanArgs
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        $output = & $exe @fullArgs 2>&1
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $prevEap
    }
    return @{ Code = $code; Output = ($output | Out-String) }
}

try {
    New-Item -ItemType Directory -Path $tmp, $outside -Force | Out-Null
    Set-Content -Path (Join-Path $outside "keep.txt") -Value "external-target"

    # Case 0: build.ps1 must NOT auto-invoke Clean-Project.ps1
    $buildText = Get-Content -LiteralPath $buildScript -Raw -Encoding UTF8
    Check ($buildText -notmatch 'Clean-Project\.ps1.*-Execute') "0. build.ps1 does not auto-execute Clean-Project.ps1"

    # Case 1: no manifest -> preview exits 0 without deleting, -Execute refuses with exit 2
    $p1 = Join-Path $tmp "case1-nomani"
    New-Item -ItemType Directory -Path (Join-Path $p1 "publish\user") -Force | Out-Null
    $f1 = Join-Path $p1 "publish\user\HandWritten.cs"
    Set-Content -Path $f1 -Value "// handwritten"
    $r1a = Run-Clean @("-ProjectRoot", $p1)
    $r1b = Run-Clean @("-ProjectRoot", $p1, "-Execute")
    Check ($r1a.Code -eq 0 -and (Test-Path $f1)) "1a. no-manifest preview deletes nothing"
    Check ($r1b.Code -eq 2 -and (Test-Path $f1)) "1b. no-manifest execute refused with exit 2"

    # Case 2: Codex guard-preview.log exact reproductions (HandWritten.cs, notes.txt, ancestor .no-clean, .local/backups/tmp-build)
    $p2 = Join-Path $tmp "case2-codex-repro"
    $pubUser = Join-Path $p2 "publish\user"
    $objDir = Join-Path $p2 "src\Qisland.App\obj"
    $bakTmp = Join-Path $p2 ".local\backups\tmp-build"
    New-Item -ItemType Directory -Path $pubUser, $objDir, $bakTmp -Force | Out-Null
    $hw = Join-Path $pubUser "HandWritten.cs"
    $nt = Join-Path $pubUser "notes.txt"
    $custom = Join-Path $objDir "custom.json"
    $auth = Join-Path $bakTmp "workbuddy-auth.bin"
    Set-Content -Path $hw -Value "// user code"
    Set-Content -Path $nt -Value "user notes"
    Set-Content -Path (Join-Path $p2 "src\Qisland.App\.no-clean") -Value "guard"
    Set-Content -Path $custom -Value '{"user":true}'
    Set-Content -Path $auth -Value "secret"
    $m2 = Join-Path $tmp "m2.json"
    Write-Manifest $m2 $p2 @(
        @{ path = $pubUser; kind = "artifact"; rebuildable = $true },
        @{ path = $custom; kind = "cache"; rebuildable = $true; sha256 = (Sha256 $custom) },
        @{ path = $auth; kind = "temp"; rebuildable = $true; sha256 = (Sha256 $auth) }
    )
    $r2 = Run-Clean @("-ProjectRoot", $p2, "-Manifest", $m2, "-Execute", "-FailOnSkip")
    Check ($r2.Code -eq 1 -and (Test-Path $hw) -and (Test-Path $nt)) "2a. publish/user with unlisted notes.txt protected"
    Check ((Test-Path $custom)) "2b. ancestor .no-clean protects src/Qisland.App/obj/custom.json"
    Check ((Test-Path $auth)) "2c. .local/backups/tmp-build/workbuddy-auth.bin protected"

    # Case 3: valid manifested file + empty parent dir (preview, execute, idempotent repeat)
    $p3 = Join-Path $tmp "case3-valid"
    $genDir = Join-Path $p3 "build-tmp"
    New-Item -ItemType Directory -Path $genDir -Force | Out-Null
    $genFile = Join-Path $genDir "generated.dll"
    Set-Content -Path $genFile -Value "generated-binary"
    $m3 = Join-Path $tmp "m3.json"
    Write-Manifest $m3 $p3 @(
        @{ path = $genFile; kind = "cache"; rebuildable = $true; sha256 = (Sha256 $genFile) },
        @{ path = $genDir; kind = "cache"; rebuildable = $true }
    )
    $r3a = Run-Clean @("-ProjectRoot", $p3, "-Manifest", $m3)
    Check ($r3a.Code -eq 0 -and (Test-Path $genFile) -and (Test-Path $genDir)) "3a. preview mode keeps manifested file and dir"
    $r3b = Run-Clean @("-ProjectRoot", $p3, "-Manifest", $m3, "-Execute")
    Check ($r3b.Code -eq 0 -and -not (Test-Path $genFile) -and -not (Test-Path $genDir)) "3b. execute deletes verified file and now-empty dir"
    $r3c = Run-Clean @("-ProjectRoot", $p3, "-Manifest", $m3, "-Execute")
    Check ($r3c.Code -eq 0) "3c. idempotent repeat run exits 0"

    # Case 4: SHA-256 mismatch (file modified after manifest creation) + directory MUST survive
    $p4 = Join-Path $tmp "case4-hash"
    $d4 = Join-Path $p4 "cache"
    New-Item -ItemType Directory -Path $d4 -Force | Out-Null
    $f4 = Join-Path $d4 "out.dll"
    Set-Content -Path $f4 -Value "v1"
    $oldHash = Sha256 $f4
    Set-Content -Path $f4 -Value "v2-user-modified"
    $m4 = Join-Path $tmp "m4.json"
    Write-Manifest $m4 $p4 @(
        @{ path = $f4; kind = "cache"; rebuildable = $true; sha256 = $oldHash },
        @{ path = $d4; kind = "cache"; rebuildable = $true }
    )
    $r4 = Run-Clean @("-ProjectRoot", $p4, "-Manifest", $m4, "-Execute", "-FailOnSkip")
    Check ($r4.Code -eq 1 -and (Test-Path $f4) -and (Test-Path $d4)) "4. modified file hash mismatch preserves both file and dir"

    # Case 5: git tracked and modified files rejected
    $p5 = Join-Path $tmp "case5-git"
    New-Item -ItemType Directory -Path $p5 -Force | Out-Null
    & git -C $p5 init -q
    & git -C $p5 config user.email "test@example.com"
    & git -C $p5 config user.name "Test"
    $tracked = Join-Path $p5 "tracked.txt"
    Set-Content -Path $tracked -Value "committed"
    & git -C $p5 add tracked.txt
    & git -C $p5 commit -q -m "init"
    Set-Content -Path $tracked -Value "dirty-edit"
    $m5 = Join-Path $tmp "m5.json"
    Write-Manifest $m5 $p5 @(
        @{ path = $tracked; kind = "temp"; rebuildable = $true; sha256 = (Sha256 $tracked) }
    )
    $r5 = Run-Clean @("-ProjectRoot", $p5, "-Manifest", $m5, "-Execute", "-FailOnSkip")
    Check ($r5.Code -eq 1 -and (Test-Path $tracked)) "5. git-tracked/modified file skipped"

    # Case 6: junction / symlink escape blocked
    $p6 = Join-Path $tmp "case6-junction"
    $jParent = Join-Path $p6 "cache"
    New-Item -ItemType Directory -Path $jParent -Force | Out-Null
    $jLink = Join-Path $jParent "link"
    cmd /c "mklink /J `"$jLink`" `"$outside`"" | Out-Null
    $m6 = Join-Path $tmp "m6.json"
    Write-Manifest $m6 $p6 @(
        @{ path = $jParent; kind = "cache"; rebuildable = $true },
        @{ path = (Join-Path $jLink "keep.txt"); kind = "cache"; rebuildable = $true; sha256 = (Sha256 (Join-Path $outside "keep.txt")) }
    )
    $r6 = Run-Clean @("-ProjectRoot", $p6, "-Manifest", $m6, "-Execute", "-FailOnSkip")
    Check ($r6.Code -eq 1 -and (Test-Path (Join-Path $outside "keep.txt")) -and (Test-Path $jParent)) "6. junction escape skipped and external file preserved"

    # Case 7: locked file rejected
    $p7 = Join-Path $tmp "case7-lock"
    New-Item -ItemType Directory -Path $p7 -Force | Out-Null
    $locked = Join-Path $p7 "busy.dll"
    Set-Content -Path $locked -Value "in-use"
    $m7 = Join-Path $tmp "m7.json"
    Write-Manifest $m7 $p7 @(
        @{ path = $locked; kind = "cache"; rebuildable = $true; sha256 = (Sha256 $locked) }
    )
    $fs = [IO.File]::Open($locked, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    try {
        $r7 = Run-Clean @("-ProjectRoot", $p7, "-Manifest", $m7, "-Execute", "-FailOnSkip")
        Check ($r7.Code -eq 1 -and (Test-Path $locked)) "7. locked file skipped with non-zero exit"
    } finally {
        $fs.Dispose()
    }

    # Case 8: protected dist/PortableData/releases and descendant PortableData
    $p8 = Join-Path $tmp "case8-protected"
    $pd = Join-Path $p8 "dist\Qisland\PortableData"
    $nestedPd = Join-Path $p8 "cache\PortableData"
    New-Item -ItemType Directory -Path $pd, $nestedPd -Force | Out-Null
    $pf = Join-Path $pd "auth.bin"
    $nf = Join-Path $nestedPd "user.json"
    Set-Content -Path $pf -Value "secret"
    Set-Content -Path $nf -Value "nested"
    $m8 = Join-Path $tmp "m8.json"
    Write-Manifest $m8 $p8 @(
        @{ path = $pf; kind = "cache"; rebuildable = $true; sha256 = (Sha256 $pf) },
        @{ path = (Join-Path $p8 "cache"); kind = "cache"; rebuildable = $true }
    )
    $r8 = Run-Clean @("-ProjectRoot", $p8, "-Manifest", $m8, "-Execute", "-FailOnSkip")
    Check ($r8.Code -eq 1 -and (Test-Path $pf) -and (Test-Path $nf)) "8. dist/PortableData and nested PortableData protected"

    # Case 9: corrupt manifest exits 2
    $m9 = Join-Path $tmp "m9.json"
    Set-Content -Path $m9 -Value "{not-valid-json"
    $r9 = Run-Clean @("-ProjectRoot", $p1, "-Manifest", $m9, "-Execute")
    Check ($r9.Code -eq 2) "9. corrupt manifest returns exit 2"

    # Case 10: missing sha256 on file entry rejected (never delete by extension)
    $p10 = Join-Path $tmp "case10-nohash"
    New-Item -ItemType Directory -Path $p10 -Force | Out-Null
    $f10 = Join-Path $p10 "a.dll"
    Set-Content -Path $f10 -Value "dll"
    $m10 = Join-Path $tmp "m10.json"
    Write-Manifest $m10 $p10 @(
        @{ path = $f10; kind = "cache"; rebuildable = $true }
    )
    $r10 = Run-Clean @("-ProjectRoot", $p10, "-Manifest", $m10, "-Execute", "-FailOnSkip")
    Check ($r10.Code -eq 1 -and (Test-Path $f10)) "10. file without manifest sha256 refused"

    # Case 11: manifest root mismatch exits 2
    $r11 = Run-Clean @("-ProjectRoot", $p1, "-Manifest", $m3, "-Execute")
    Check ($r11.Code -eq 2) "11. manifest root mismatch returns exit 2"
} catch {
    $err = $_
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
} finally {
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
if ($err -or $failed -gt 0 -or $passed -lt 15) { exit 1 }
Write-Host "CLEAN_TEST_OK"
