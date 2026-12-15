# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 HARMOVUE contributors
#
# One entry point for a HARMOVUE release candidate. Runs under Windows
# PowerShell 5.1 and PowerShell 7. In order it:
#   1. requires a clean working tree on a commit that carries, or can carry,
#      the tag v<version>;
#   2. checks the version in src/LocalMedia.csproj, the installer.nsi
#      fallback, README.md, the top of RELEASE_NOTES.md and docs/VALIDATION.md,
#      and that no TODO(release) placeholder is left in the release docs;
#   3. publishes the payload with tools/build.ps1 (pinned native kernel and
#      warmup helper) into a fresh folder;
#   4. runs tools/test.ps1 (all five offline regression groups, isolated LOCALMEDIA_DATA)
#      and confirms the tests did not change the payload;
#   5. compiles the official installer with tools/Compile-Installer.ps1;
#   6. writes the application source zip (git archive) and SHA256SUMS.txt.
# Nothing outside -OutputDirectory is written except the build caches, and
# nothing is deleted. Passing this script is necessary, not sufficient: the
# manual gates in docs/RELEASING.md still apply.
[CmdletBinding()]
param(
    [string]$OutputDirectory = '',
    [Parameter(Mandatory = $true)][string]$NativeLibrary,
    [Parameter(Mandatory = $true)][string]$WarmupHelper,
    [Parameter(Mandatory = $true)][string]$MediaSample,
    [string]$DotNet = 'dotnet',
    [string]$NuGetConfig = '',
    [string]$NuGetSource = '',
    [string]$PackageCache = '',
    [string]$CacheRoot = '',
    [string]$MakeNsis = ''
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib\Common.ps1')
$repo = Split-Path $PSScriptRoot
$clock = [Diagnostics.Stopwatch]::StartNew()
function Write-Step([string]$Text) { Write-Host ('[' + [math]::Round($clock.Elapsed.TotalSeconds) + 's] ' + $Text) }
function Invoke-Git([string[]]$Arguments) {
    $run = Invoke-HvProcess -FilePath 'git' -Arguments (@('-C', $repo) + $Arguments) -PassThruOutput
    if ($run.ExitCode) { throw ('git ' + ($Arguments -join ' ') + ' failed: ' + $run.Output.Trim()) }
    return $run.Output.Trim()
}
function Read-Utf8([string]$Relative) { return [IO.File]::ReadAllText((Join-Path $repo $Relative), [Text.Encoding]::UTF8) }

if (!(Get-Command git -CommandType Application -ErrorAction SilentlyContinue)) { throw 'git is required.' }
$version = Get-HvProjectVersion $repo
$tag = 'v' + $version

# --- 1. Clean tree and tag state ---
Write-Step "Checking the working tree for $tag"
$status = Invoke-Git @('status', '--porcelain', '--untracked-files=normal')
if ($status) { throw ("The working tree is not clean. Commit or stash these first:`n" + $status) }
$commit = Invoke-Git @('rev-parse', 'HEAD')
$tagState = 'taggable'
$pointing = @((Invoke-Git @('tag', '--points-at', 'HEAD')) -split "`r?`n" | Where-Object { $_ })
if ($pointing -contains $tag) {
    $tagState = 'tagged'
} else {
    $existing = Invoke-HvProcess -FilePath 'git' -Arguments @('-C', $repo, 'rev-parse', '-q', '--verify', ('refs/tags/' + $tag + '^{commit}')) -PassThruOutput
    if (!$existing.ExitCode) { throw ("Tag $tag already exists on " + $existing.Output.Trim() + ", not on HEAD $commit. Bump the version or check out the tagged commit.") }
}

# --- 2. Version consistency and release-doc placeholders ---
Write-Step "Checking version $version across the repository"
$problems = @()
$found = [ordered]@{ 'src/LocalMedia.csproj' = $version }
$m = [regex]::Match((Read-Utf8 'tools\installer.nsi'), '!define\s+APP_VERSION\s+"(?<v>[^"]+)"')
$found['tools/installer.nsi (fallback)'] = $m.Groups['v'].Value
# README: the line "<dang qian ban ben>: x.y.z" (Chinese "current version").
$currentVersionLabel = [string]::new([char[]]@(0x5F53, 0x524D, 0x7248, 0x672C))
$fullWidthColon = [string][char]0xFF1A
$m = [regex]::Match((Read-Utf8 'README.md'), ($currentVersionLabel + '\s*[:' + $fullWidthColon + ']\s*\**v?(?<v>\d+\.\d+\.\d+(?:-[0-9A-Za-z.]+)?)'))
$found['README.md (current version line)'] = $m.Groups['v'].Value
$m = [regex]::Match((Read-Utf8 'RELEASE_NOTES.md'), '(?m)^#\s+(?<v>\S+)')
$found['RELEASE_NOTES.md (first heading)'] = $m.Groups['v'].Value
$m = [regex]::Match((Read-Utf8 'docs\VALIDATION.md'), '(?m)^##\s+(?<v>\d+\.\d+\.\d+(?:-[0-9A-Za-z.]+)?)\s*$')
$found['docs/VALIDATION.md (first version section)'] = $m.Groups['v'].Value
foreach ($key in $found.Keys) {
    if ($found[$key] -ne $version) { $problems += ("$key has '" + $found[$key] + "', expected '$version'") }
}
foreach ($doc in @('docs\VALIDATION.md', 'docs\KNOWN_ISSUES.md', 'RELEASE_NOTES.md', 'README.md')) {
    if ((Read-Utf8 $doc).Contains('TODO(release)')) { $problems += "$doc still contains a TODO(release) placeholder" }
}
if ($problems.Count) { throw ("Release consistency check failed:`n - " + ($problems -join "`n - ")) }

# --- Output layout ---
if (!$OutputDirectory) { $OutputDirectory = Join-Path $repo ('artifacts\release-' + $version + '-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
$OutputDirectory = Get-HvFullPath $OutputDirectory
if (!(Test-HvDirectoryEmpty $OutputDirectory)) { throw "Choose a new, empty -OutputDirectory. Existing files are never overwritten: $OutputDirectory" }
if (Get-HvRelativePath $repo $OutputDirectory) {
    if (!(Get-HvRelativePath (Join-Path $repo 'artifacts') $OutputDirectory)) { throw 'Inside the repository, the output must be under artifacts\ (ignored by git).' }
}
$work = Join-Path $OutputDirectory 'work'
$payload = Join-Path $work 'payload'
$logs = Join-Path $work 'logs'
$tests = Join-Path $work 'tests'
$installerEvidence = Join-Path $work 'installer'
[void][IO.Directory]::CreateDirectory($logs)
if (!$CacheRoot) { $CacheRoot = Join-Path $repo '.cache' }
$temp = Join-Path (Get-HvFullPath $CacheRoot) 'temp'
$setupName = "HARMOVUE-$version-win-x64-Setup.exe"
$sourceName = "HARMOVUE-$version-application-source.zip"

# --- 3. Build ---
Write-Step 'Publishing the payload (pinned libmpv and warmup helper)'
if (!(Test-Path -LiteralPath $WarmupHelper -PathType Leaf)) { throw "Warmup helper not found: $WarmupHelper" }
$build = @{
    OutputDirectory = $payload; NativeLibrary = $NativeLibrary; WarmupHelper = $WarmupHelper; DotNet = $DotNet
    CacheRoot = $CacheRoot; LogDirectory = $logs; TempDirectory = $temp
}
if ($PackageCache) { $build.PackageCache = $PackageCache }
if ($NuGetConfig) { $build.NuGetConfig = $NuGetConfig }
if ($NuGetSource) { $build.NuGetSource = $NuGetSource }
& (Join-Path $PSScriptRoot 'build.ps1') @build | Out-Host
$provenance = Get-Content -LiteralPath (Join-Path $payload 'BUILD_PROVENANCE.json') -Raw | ConvertFrom-Json
if ($provenance.SourceCommit -ne $commit -or $provenance.UncommittedTrackedChanges) { throw 'The payload was not built from the clean HEAD.' }
if (!$provenance.NativeRuntime.MatchesPinnedR3) { throw 'The payload does not carry the pinned R3 libmpv-2.dll.' }
if (!$provenance.WarmupHelper) { throw 'The payload has no warmup helper.' }
function Get-PayloadHashes {
    $map = [ordered]@{}
    foreach ($file in @(Get-ChildItem -LiteralPath $payload -Recurse -Force -File | Sort-Object FullName)) {
        $map[(Get-HvRelativePath $payload $file.FullName)] = Get-HvSha256 $file.FullName
    }
    return $map
}
$before = Get-PayloadHashes

# --- 4. Tests ---
Write-Step 'Running the headless regression switches'
& (Join-Path $PSScriptRoot 'test.ps1') -Application (Join-Path $payload 'LocalMedia.exe') -WorkDirectory $tests -MediaSample $MediaSample | Out-Host
$testResults = Get-Content -LiteralPath (Join-Path $tests 'RESULTS.json') -Raw | ConvertFrom-Json
$requiredCases = @('search', 'online-music', 'library-data', 'playback-transitions', 'subtitle-service')
$passedCases = @($testResults.Cases | Where-Object { $_.Passed -eq $true } | ForEach-Object { $_.Name })
if (@($testResults.Cases).Count -ne $requiredCases.Count -or
    @($requiredCases | Where-Object { $_ -notin $passedCases }).Count -gt 0) {
    throw 'Expected all five offline regression groups to pass, including online-music.'
}
$after = Get-PayloadHashes
$changed = @()
foreach ($key in $(@($before.Keys) + @($after.Keys) | Sort-Object -Unique)) {
    if ($before[$key] -ne $after[$key]) { $changed += $key }
}
if ($changed.Count) { throw ('The tests changed the payload: ' + ($changed -join ', ')) }

# --- 5. Installer ---
Write-Step 'Compiling the official installer'
$compile = @{
    PayloadDirectory = $payload; EvidenceDirectory = $installerEvidence
    InstallerOutput = (Join-Path $OutputDirectory $setupName); TempDirectory = $temp
}
if ($MakeNsis) { $compile.MakeNsis = $MakeNsis }
& (Join-Path $PSScriptRoot 'Compile-Installer.ps1') @compile | Out-Host
$setupInfo = (Get-Item -LiteralPath (Join-Path $OutputDirectory $setupName)).VersionInfo
if (([string]$setupInfo.ProductVersion).Trim() -ne $version) { throw 'Setup.exe version resource does not match.' }

# --- 6. Source archive and checksums ---
Write-Step 'Writing the application source archive and SHA256SUMS.txt'
$sourceZip = Join-Path $OutputDirectory $sourceName
[void](Invoke-Git @('archive', '--format=zip', ('--prefix=HARMOVUE-' + $version + '/'), '-o', $sourceZip, $commit))
$sums = @()
foreach ($name in @($setupName, $sourceName)) {
    $sums += ((Get-HvSha256 (Join-Path $OutputDirectory $name)).ToLowerInvariant() + '  ' + $name)
}
Write-HvUtf8File (Join-Path $OutputDirectory 'SHA256SUMS.txt') (($sums -join "`n") + "`n")

$compileResult = Get-Content -LiteralPath (Join-Path $installerEvidence 'compile-result.json') -Raw | ConvertFrom-Json
Write-HvJson (Join-Path $work 'RELEASE_MANIFEST.json') ([ordered]@{
    Version = $version
    Commit = $commit
    Tag = $tag
    TagState = $tagState
    Sdk = $provenance.Sdk
    NativeRuntime = $provenance.NativeRuntime
    WarmupHelper = $provenance.WarmupHelper
    Tests = $testResults.Cases
    Installer = [ordered]@{ Name = $setupName; SHA256 = (Get-HvSha256 (Join-Path $OutputDirectory $setupName)); Bytes = (Get-Item -LiteralPath (Join-Path $OutputDirectory $setupName)).Length; Compiler = $compileResult.CompilerVersion; PayloadFiles = @($compileResult.PayloadFiles).Count }
    SourceArchive = [ordered]@{ Name = $sourceName; SHA256 = (Get-HvSha256 $sourceZip) }
    Payload = $before
    ManualGates = 'docs/RELEASING.md: 100%/150% scaling, official Setup.exe install/upgrade/uninstall/reinstall, release notes, public download check.'
    Seconds = [math]::Round($clock.Elapsed.TotalSeconds)
}) 5
Write-Step 'Done'
if ($tagState -eq 'taggable') { Write-Host "HEAD is not tagged yet. After the manual gates pass: git tag -a $tag $commit -m `"HARMOVUE $version`"" }
Get-ChildItem -LiteralPath $OutputDirectory | Format-Table Name, Length -AutoSize | Out-Host
