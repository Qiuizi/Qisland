# Manifest-only cleanup. Preview by default; execution requires explicit paths and hashes.
[CmdletBinding()]
param(
    [string]$Manifest = "",
    [switch]$Execute,
    [string]$ProjectRoot = "",   # For isolated synthetic regression tests only.
    [switch]$FailOnSkip
)

$ErrorActionPreference = "Stop"
$comparison = [StringComparison]::OrdinalIgnoreCase
$markers = @(".no-clean", "PortableData")
$protectedNames = @("dist", "releases", ".local", "backups", ".git") + $markers

function Is-Within([string]$path, [string]$parent) {
    return $path.Equals($parent, $comparison) -or $path.StartsWith($parent.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar, $comparison)
}

function Trim-DirSep([string]$p) {
    # Compatible replacement for Path.TrimEndingDirectorySeparator, which is missing on Windows PowerShell 5.1.
    if (-not $p) { return $p }
    $trimmed = $p.TrimEnd('\', '/')
    if ($trimmed.Length -eq 2 -and $trimmed[1] -eq ':') { return $p }
    if ($trimmed.Length -eq 0) { return $p.Substring(0, 1) }
    return $trimmed
}

function Get-FullPathUnder([string]$path, [string]$base) {
    # Compatible replacement for the 2-argument Path.GetFullPath, which is missing on Windows PowerShell 5.1.
    # Non-rooted paths resolve against $base; rooted paths are normalized as-is. Paths outside the
    # project root are rejected later by Is-Within, so resolution quirks cannot widen the allowed set.
    if ([IO.Path]::IsPathRooted($path)) { return [IO.Path]::GetFullPath($path) }
    return [IO.Path]::GetFullPath([IO.Path]::Combine($base, $path))
}

function Get-RelPath([string]$base, [string]$full) {
    # Compatible replacement for Path.GetRelativePath, which is missing on Windows PowerShell 5.1.
    $b = Trim-DirSep $base
    if ($full.Equals($b, $comparison)) { return "" }
    if ($full.StartsWith($b + '\', $comparison)) { return $full.Substring($b.Length + 1) }
    if ($full.StartsWith($b + '/', $comparison)) { return $full.Substring($b.Length + 1) }
    throw "path outside base"
}

function Get-ExclusiveSha256([string]$path) {
    # Exclusive read/write handle checks both readability and occupancy before hashing.
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace("-", "") } finally { $stream.Dispose() }
    } finally { $sha.Dispose() }
}

function Is-Link($item) {
    return [bool]($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or [bool]$item.LinkType
}

function Assert-PlainPath([string]$path) {
    # Inspect from the filesystem root first, before accessing any child of a link.
    $parts = [Collections.Generic.Stack[string]]::new()
    for ($p = $path; $p; $p = [IO.Path]::GetDirectoryName($p)) { $parts.Push($p) }
    while ($parts.Count) {
        $item = Get-Item -LiteralPath ($parts.Pop()) -Force -ErrorAction Stop
        if (Is-Link $item) { throw "link($($item.FullName))" }
    }
}

if (-not $Manifest) {
    if ($Execute) {
        Write-Host "Refusing to execute cleanup without an explicit -Manifest." -ForegroundColor Red
        exit 2
    }
    Write-Host "No -Manifest provided; nothing selected and nothing deleted."
    exit 0
}

try {
    $root = Trim-DirSep ([IO.Path]::GetFullPath($(if ($ProjectRoot) { $ProjectRoot } else { Split-Path -Parent $PSScriptRoot })))
    $manifestFull = [IO.Path]::GetFullPath($Manifest)
    Assert-PlainPath $root
    Assert-PlainPath $manifestFull
    $manifestObj = Get-Content -LiteralPath $manifestFull -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($manifestObj.schema -ne 1 -or $manifestObj.entries -isnot [array]) { throw "Invalid manifest schema (expected schema=1 and entries array)." }
    $manifestRoot = ""
    if ($manifestObj.root) { $manifestRoot = Trim-DirSep ([IO.Path]::GetFullPath([string]$manifestObj.root)) }
    if ($manifestRoot -and -not $manifestRoot.Equals($root, $comparison)) { throw "Manifest root mismatch." }
    $entries = @()
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($raw in $manifestObj.entries) {
        if ($raw.path -isnot [string] -or -not $raw.path.Trim()) { throw "Manifest entry missing path." }
        $full = Trim-DirSep (Get-FullPathUnder ([string]$raw.path) $root)
        if (-not $seen.Add($full)) { throw "Duplicate manifest entry: $full" }
        $entries += [pscustomobject]@{
            Full = $full
            Rebuildable = ($raw.rebuildable -is [bool] -and $raw.rebuildable)
            Sha256 = [string]$raw.sha256
            Kind = [string]$raw.kind
        }
    }
    $hasGitRepo = @(Get-ChildItem -LiteralPath $root -Force | Where-Object Name -eq '.git').Count -gt 0
} catch {
    Write-Host "Invalid manifest or project root: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}

function Inspect-Location($entry) {
    $full = $entry.Full
    if (-not $entry.Rebuildable) { throw "not-marked-rebuildable" }
    if ($full.Equals($root, $comparison) -or -not (Is-Within $full $root)) { throw "outside-project-root or project-root" }
    if (Is-Within $manifestFull $full) { throw "contains-manifest" }
    $parts = @((Get-RelPath $root $full) -split '[\\/]')
    if (@($parts | Where-Object { $protectedNames -contains $_ }).Count) { throw "protected-location" }
    Assert-PlainPath $root
    $cur = $root
    foreach ($part in $parts) {
        # Enumerating the parent distinguishes a missing entry from an unreadable one.
        $children = @(Get-ChildItem -LiteralPath $cur -Force -ErrorAction Stop)
        foreach ($child in $children) {
            if ($markers -contains $child.Name -or ($cur -ne $root -and $child.Name -eq '.git')) { throw "ancestor-marker($($child.FullName))" }
        }
        $match = @($children | Where-Object Name -eq $part)
        if ($match.Count -eq 0) { return $null }
        if ($match.Count -ne 1 -or (Is-Link $match[0])) { throw "link or ambiguous path($cur/$part)" }
        $item = $match[0]
        $cur = $item.FullName
    }
    return $item
}

function Assert-GitUntracked([string]$full) {
    if (-not $hasGitRepo) { return }
    $rel = (Get-RelPath $root $full).Replace('\', '/')
    $tracked = & git -C $root --literal-pathspecs ls-files -- $rel 2>&1
    if ($LASTEXITCODE -ne 0) { throw "git-check-failed(ls-files)" }
    if ($tracked) { throw "git-tracked" }
    $status = & git -C $root --literal-pathspecs status --porcelain -- $rel 2>&1
    if ($LASTEXITCODE -ne 0) { throw "git-check-failed(status)" }
    foreach ($line in $status) {
        if (-not ([string]$line).StartsWith('??')) { throw "git-modified($line)" }
    }
}

function Assert-NotInUse([string]$full) {
    foreach ($proc in (Get-Process -ErrorAction Stop)) {
        $procPath = $proc.Path
        if ($procPath -and (Is-Within $procPath $full)) { throw "process-in-use($($proc.Id))" }
    }
}

# Validate files first, then directories from deepest to shallowest. All entries
# in a candidate directory must belong to the manifest and pass validation.
$verified = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
function Validate-Entry($entry, [bool]$requireEmptyDir = $false) {
    $item = Inspect-Location $entry
    if ($null -eq $item) { return $null }
    Assert-GitUntracked $entry.Full
    Assert-NotInUse $entry.Full
    if ($item.PSIsContainer) {
        $children = @(Get-ChildItem -LiteralPath $entry.Full -Force -ErrorAction Stop)
        if ($requireEmptyDir -and $children.Count) { throw "dir-not-empty" }
        foreach ($child in $children) {
            if ((Is-Link $child) -or $protectedNames -contains $child.Name -or -not $verified.Contains($child.FullName)) {
                throw "unlisted-or-rejected-child($($child.FullName))"
            }
        }
        return [pscustomobject]@{ Entry = $entry; IsDir = $true; Size = 0L }
    }
    if ($entry.Sha256 -notmatch '\A[0-9a-fA-F]{64}\z') { throw "missing or invalid file sha256" }
    $hash = Get-ExclusiveSha256 $item.FullName
    if (-not $hash.Equals($entry.Sha256, $comparison)) { throw "sha256-mismatch" }
    return [pscustomobject]@{ Entry = $entry; IsDir = $false; Size = $item.Length }
}

$rejected = [Collections.Generic.List[string]]::new()
function Reject-Entry($entry, [string]$reason) {
    $rejected.Add($entry.Full)
    Write-Host "Skipped: $reason - $($entry.Full)" -ForegroundColor Yellow
}

function Has-RejectedTree([string]$full) {
    foreach ($bad in $rejected) {
        if ((Is-Within $full $bad) -or (Is-Within $bad $full)) { return $true }
    }
    return $false
}

$plan = @()
$absent = 0
foreach ($entry in ($entries | Sort-Object @{ Expression = { $_.Full.Length }; Descending = $true })) {
    try {
        $v = Validate-Entry $entry
        if ($null -eq $v) { $absent++; continue }
        $plan += $v
        [void]$verified.Add($entry.Full)
    } catch { Reject-Entry $entry $_.Exception.Message }
}
# A rejected parent or child invalidates the entire selected tree, including
# individually valid siblings below a rejected directory.
foreach ($p in $plan | Where-Object IsDir) {
    if (Has-RejectedTree $p.Entry.Full) { Reject-Entry $p.Entry "rejected-tree" }
}
$plan = @($plan | Where-Object { -not (Has-RejectedTree $_.Entry.Full) })
Write-Host "== Clean Plan ==" -ForegroundColor Cyan
foreach ($p in $plan) { Write-Host "  [$($p.Entry.Kind)] $($p.Entry.Full)" }
$total = ($plan | Measure-Object -Property Size -Sum).Sum
Write-Host ("Estimated: {0:N1} MB; already absent: {1}" -f ($total / 1MB), $absent)

if (-not $Execute) {
    Write-Host "Preview only (nothing deleted)."
    if ($FailOnSkip -and $rejected.Count) { exit 1 }
    exit 0
}

$freed = 0L
foreach ($p in $plan) {
    if (Has-RejectedTree $p.Entry.Full) { continue }
    try {
        # Recheck the entire selected tree before deleting any member. New
        # unknown children or changed/locked siblings must block the tree.
        $tree = $p.Entry.Full
        foreach ($dir in $plan | Where-Object IsDir) {
            if (Is-Within $tree $dir.Entry.Full) { $tree = $dir.Entry.Full }
        }
        foreach ($member in $plan) {
            if (Is-Within $member.Entry.Full $tree) {
                try {
                    $current = Validate-Entry $member.Entry
                    if ($current -and $current.IsDir -ne $member.IsDir) { throw "entry-type-changed" }
                } catch {
                    Reject-Entry $member.Entry $_.Exception.Message
                    throw "tree recheck failed ($tree)"
                }
            }
        }
        $current = Validate-Entry $p.Entry $p.IsDir
        if ($null -eq $current) { continue }
        if ($current.IsDir -ne $p.IsDir) { throw "entry-type-changed" }
        if ($p.IsDir) { [IO.Directory]::Delete($p.Entry.Full, $false) }
        else { [IO.File]::Delete($p.Entry.Full) }
        $freed += $p.Size
        Write-Host "Deleted: $($p.Entry.Full)" -ForegroundColor Green
    } catch {
        Reject-Entry $p.Entry $_.Exception.Message
        if (-not $tree.Equals($p.Entry.Full, $comparison)) { Reject-Entry @{ Full = $tree } "rejected-tree" }
    }
}
Write-Host ("Freed: {0:N1} MB" -f ($freed / 1MB))
if ($rejected.Count) { exit 1 }
exit 0
