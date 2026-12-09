# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 HARMOVUE contributors
#
# Generates or verifies the checksum manifest of a maintenance folder that
# contains a clone of this repository. Git internals (<repo>/.git) and build
# output are not hashed file by file; the manifest records the repository HEAD
# commit and whether the working tree was clean instead, so a commit, fetch or
# gc does not invalidate the manifest. Verification reports every difference
# (missing, extra, changed, repository state) instead of stopping at the first.
# Read-only except for the manifest/report files it is asked to write.
# Runs under Windows PowerShell 5.1 and PowerShell 7. Keep this file ASCII.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidateSet('Generate', 'Verify')][string]$Mode,
    [Parameter(Mandatory = $true)][string]$Root,
    [string]$Manifest = '',
    [string]$RepositoryPath = '',
    [string[]]$Exclude = @(),
    [string]$Version = '',
    [string]$ReportPath = '',
    [switch]$Replace
)
$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot) 'lib\Common.ps1')
$Root = Get-HvFullPath $Root
if (!(Test-Path -LiteralPath $Root -PathType Container)) { throw "Maintenance root not found: $Root" }
# Defaults use the maintenance folder's Chinese names, spelled with code points
# so Windows PowerShell 5.1 reads this file correctly without a BOM.
$sourceName = [string]::new([char[]]@(0x6E90, 0x7801))                                  # source folder
$manifestName = [string]::new([char[]]@(0x6587, 0x4EF6, 0x6821, 0x9A8C, 0x6E05, 0x5355)) + '.json'
if (!$Manifest) { $Manifest = Join-Path $Root $manifestName }
if (!$RepositoryPath) { $RepositoryPath = $sourceName }
$Manifest = [IO.Path]::GetFullPath($Manifest)
$repoRelative = $RepositoryPath.Replace('\', '/').Trim('/')
$repoFull = Join-Path $Root $repoRelative
$excluded = @("$repoRelative/.git", "$repoRelative/src/bin", "$repoRelative/src/obj", "$repoRelative/artifacts", "$repoRelative/.cache") +
    @($Exclude | ForEach-Object { $_.Replace('\', '/').Trim('/') })
$manifestRelative = Get-HvRelativePath $Root $Manifest
if ($manifestRelative) { $manifestRelative = $manifestRelative.Replace('\', '/') }
$reportRelative = $null
if ($ReportPath) {
    $ReportPath = [IO.Path]::GetFullPath($ReportPath)
    $reportRelative = Get-HvRelativePath $Root $ReportPath
    if ($reportRelative) { $reportRelative = $reportRelative.Replace('\', '/') }
}

function Test-Excluded([string]$Relative) {
    foreach ($prefix in $excluded) {
        if ($Relative -ieq $prefix -or $Relative.StartsWith($prefix + '/', [StringComparison]::OrdinalIgnoreCase)) { return $true }
    }
    return $false
}

# Walks the tree without following links; links are reported, never entered.
function Get-Inventory {
    $files = New-Object 'Collections.Generic.List[object]'
    $links = New-Object 'Collections.Generic.List[string]'
    $stack = New-Object 'Collections.Generic.Stack[string]'
    $stack.Push($Root)
    while ($stack.Count) {
        $directory = $stack.Pop()
        foreach ($item in @(Get-ChildItem -LiteralPath $directory -Force)) {
            $relative = (Get-HvRelativePath $Root $item.FullName).Replace('\', '/')
            if (Test-Excluded $relative) { continue }
            if ($relative -ieq $manifestRelative -or ($reportRelative -and $relative -ieq $reportRelative)) { continue }
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { $links.Add($relative); continue }
            if ($item.PSIsContainer) { $stack.Push($item.FullName) }
            else { $files.Add($item) }
        }
    }
    return @{ Files = $files; Links = $links }
}

function Get-RepositoryState {
    $state = [ordered]@{ Path = $repoRelative; Head = $null; Branch = $null; Clean = $null }
    if (!(Test-Path -LiteralPath (Join-Path $repoFull '.git'))) { return $state }
    if (!(Get-Command git -CommandType Application -ErrorAction SilentlyContinue)) { return $state }
    $head = Invoke-HvProcess -FilePath 'git' -Arguments @('-C', $repoFull, 'rev-parse', 'HEAD') -PassThruOutput
    if (!$head.ExitCode) { $state.Head = $head.Output.Trim() }
    $branch = Invoke-HvProcess -FilePath 'git' -Arguments @('-C', $repoFull, 'rev-parse', '--abbrev-ref', 'HEAD') -PassThruOutput
    if (!$branch.ExitCode) { $state.Branch = $branch.Output.Trim() }
    $status = Invoke-HvProcess -FilePath 'git' -Arguments @('-C', $repoFull, 'status', '--porcelain') -PassThruOutput
    if (!$status.ExitCode) { $state.Clean = !$status.Output.Trim() }
    return $state
}

$inventory = Get-Inventory
$repository = Get-RepositoryState

if ($Mode -eq 'Generate') {
    if ((Test-Path -LiteralPath $Manifest) -and !$Replace) { throw "The manifest already exists: $Manifest. Pass -Replace to write a new one." }
    if ($inventory.Links.Count) { throw ('The maintenance folder contains links, which are never followed: ' + ($inventory.Links -join ', ')) }
    $records = New-Object 'Collections.Generic.List[object]'
    $total = 0L
    foreach ($file in ($inventory.Files | Sort-Object { (Get-HvRelativePath $Root $_.FullName) })) {
        $records.Add([ordered]@{ Path = (Get-HvRelativePath $Root $file.FullName).Replace('\', '/'); Bytes = $file.Length; SHA256 = (Get-HvSha256 $file.FullName) })
        $total += $file.Length
    }
    $document = [ordered]@{
        Version = $Version
        Date = (Get-Date -Format 'yyyy-MM-dd')
        Generator = 'tools/maintenance/MaintenanceManifest.ps1'
        SourceBranch = $repository.Branch
        SourceCommit = $repository.Head
        Repository = $repository
        ExcludedPrefixes = $excluded
        FileCount = $records.Count
        TotalBytes = $total
        Files = $records
    }
    Write-HvJson $Manifest $document 4
    if (!$repository.Clean) { Write-Warning 'The repository has uncommitted changes; only HEAD is recorded, not the working tree.' }
    [pscustomobject]@{ Manifest = $Manifest; FileCount = $records.Count; TotalBytes = $total; RepositoryHead = $repository.Head; RepositoryClean = $repository.Clean }
    return
}

# --- Verify ---
if (!(Test-Path -LiteralPath $Manifest -PathType Leaf)) { throw "Manifest not found: $Manifest" }
$catalog = [IO.File]::ReadAllText($Manifest, [Text.Encoding]::UTF8) | ConvertFrom-Json
$expected = New-Object 'Collections.Generic.Dictionary[string,object]' ([StringComparer]::OrdinalIgnoreCase)
$legacyGitEntries = 0
foreach ($record in $catalog.Files) {
    $path = [string]$record.Path
    if (Test-Excluded $path) { $legacyGitEntries++; continue }   # older manifests listed .git internals
    $expected[$path] = $record
}
$missing = New-Object 'Collections.Generic.List[string]'
$extra = New-Object 'Collections.Generic.List[string]'
$changed = New-Object 'Collections.Generic.List[object]'
$seen = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
$checked = 0; $bytes = 0L
foreach ($file in $inventory.Files) {
    $relative = (Get-HvRelativePath $Root $file.FullName).Replace('\', '/')
    [void]$seen.Add($relative)
    if (!$expected.ContainsKey($relative)) { $extra.Add($relative); continue }
    $record = $expected[$relative]
    $checked++; $bytes += $file.Length
    if ($file.Length -ne [long]$record.Bytes) {
        $changed.Add([ordered]@{ Path = $relative; Reason = 'size'; Expected = [long]$record.Bytes; Actual = $file.Length }); continue
    }
    $hash = Get-HvSha256 $file.FullName
    if ($hash -ne ([string]$record.SHA256).ToUpperInvariant()) {
        $changed.Add([ordered]@{ Path = $relative; Reason = 'sha256'; Expected = [string]$record.SHA256; Actual = $hash })
    }
}
foreach ($path in $expected.Keys) { if (!$seen.Contains($path)) { $missing.Add($path) } }
$repositoryProblems = New-Object 'Collections.Generic.List[string]'
$expectedHead = [string]$catalog.SourceCommit
if ($catalog.Repository -and $catalog.Repository.Head) { $expectedHead = [string]$catalog.Repository.Head }
if ($expectedHead -and $repository.Head -ne $expectedHead) { $repositoryProblems.Add("HEAD is $($repository.Head), manifest recorded $expectedHead") }
if ($repository.Clean -eq $false) { $repositoryProblems.Add('the repository working tree has uncommitted changes') }
$passed = (!$missing.Count -and !$extra.Count -and !$changed.Count -and !$repositoryProblems.Count -and !$inventory.Links.Count)
$report = [ordered]@{
    Passed = $passed
    Manifest = $Manifest
    ManifestVersion = $catalog.Version
    FilesChecked = $checked
    BytesChecked = $bytes
    Missing = $missing
    Extra = $extra
    Changed = $changed
    Links = $inventory.Links
    Repository = $repository
    RepositoryProblems = $repositoryProblems
    IgnoredLegacyGitEntries = $legacyGitEntries
}
if ($ReportPath) { Write-HvJson $ReportPath $report 5 }
Write-Output ('Checked ' + $checked + ' files. Missing: ' + $missing.Count + ', extra: ' + $extra.Count + ', changed: ' + $changed.Count +
    ', links: ' + $inventory.Links.Count + ', repository problems: ' + $repositoryProblems.Count + '.')
foreach ($item in $missing) { Write-Output ('  missing  ' + $item) }
foreach ($item in $extra) { Write-Output ('  extra    ' + $item) }
foreach ($item in $changed) { Write-Output ('  changed  ' + $item.Path + ' (' + $item.Reason + ')') }
foreach ($item in $inventory.Links) { Write-Output ('  link     ' + $item) }
foreach ($item in $repositoryProblems) { Write-Output ('  repo     ' + $item) }
if (!$passed) { exit 1 }
Write-Output 'Maintenance folder matches the manifest.'
