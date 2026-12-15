# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 HARMOVUE contributors
#
# Runs the headless regression switches of a built LocalMedia.exe.
# Each case gets its own fresh LOCALMEDIA_DATA, TEMP and bundle-extract folder
# below -WorkDirectory, so a personal library is never opened.
# - Always: --test-search, --test-online-music, --test-library-data (no playback kernel needed).
# - When libmpv-2.dll sits beside the application: also
#   --test-playback-transitions and --test-subtitle-service, which need a short
#   local video passed with -MediaSample (it is copied, never modified).
# Runs under Windows PowerShell 5.1 and PowerShell 7.
[CmdletBinding()]
param(
    [string]$Application = '',
    [string]$WorkDirectory = '',
    [string]$MediaSample = '',
    [switch]$SkipPlayback
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib\Common.ps1')
$repo = Split-Path $PSScriptRoot
if (!$Application) {
    $last = Join-Path $repo 'artifacts\last-build.txt'
    if (!(Test-Path -LiteralPath $last)) { throw 'Pass -Application <path to LocalMedia.exe> (no previous build.ps1 output was recorded).' }
    $Application = Join-Path ([IO.File]::ReadAllText($last).Trim()) 'LocalMedia.exe'
}
$Application = Get-HvFullPath $Application
if (!(Test-Path -LiteralPath $Application -PathType Leaf)) { throw "Application not found: $Application" }
if (!$WorkDirectory) { $WorkDirectory = Join-Path $repo ('artifacts\tests-' + [guid]::NewGuid().ToString('N')) }
$WorkDirectory = Get-HvFullPath $WorkDirectory
if (Test-Path -LiteralPath $WorkDirectory) { throw 'Choose a fresh test directory. Existing data is never overwritten.' }

$cases = @(
    @{ Name = 'search'; Arguments = @('--test-search'); Log = 'search-test.txt'; Timeout = 180 },
    @{ Name = 'online-music'; Arguments = @('--test-online-music'); Log = 'online-music-test.txt'; Timeout = 180 },
    @{ Name = 'library-data'; Arguments = @('--test-library-data'); Log = 'library-data-test.txt'; Timeout = 300 }
)
$kernel = Test-Path -LiteralPath (Join-Path (Split-Path $Application) 'libmpv-2.dll') -PathType Leaf
$playbackNote = 'Source-only payload: playback switches need libmpv-2.dll beside the application.'
if ($kernel -and !$SkipPlayback) {
    if (!$MediaSample) {
        throw ('libmpv-2.dll is present, so the playback and subtitle switches must run too. Pass -MediaSample <short local .mp4 with ' +
            'audio and video, about 2 s> or -SkipPlayback to run only the search and data checks.')
    }
    $MediaSample = Get-HvFullPath $MediaSample
    if (!(Test-Path -LiteralPath $MediaSample -PathType Leaf)) { throw "Media sample not found: $MediaSample" }
    $cases += @{ Name = 'playback-transitions'; Arguments = @('--test-playback-transitions', $MediaSample); Log = 'playback-transitions.txt'; Timeout = 400 }
    $cases += @{ Name = 'subtitle-service'; Arguments = @('--test-subtitle-service', $MediaSample); Log = 'subtitle-service-test.txt'; Timeout = 300 }
    $playbackNote = 'Playback and subtitle switches use libmpv with null output: no audible output, visible video or cold-start claim.'
} elseif ($kernel) {
    $playbackNote = 'Playback switches skipped by -SkipPlayback.'
}

[void][IO.Directory]::CreateDirectory($WorkDirectory)
$results = @()
$failures = @()
foreach ($case in $cases) {
    $caseRoot = Join-Path $WorkDirectory $case.Name
    $dataDir = Join-Path $caseRoot 'data'
    $temp = Join-Path $caseRoot 'temp'
    foreach ($path in @($dataDir, $temp)) { [void][IO.Directory]::CreateDirectory($path) }
    $environment = @{
        LOCALMEDIA_DATA = $dataDir
        TEMP = $temp
        TMP = $temp
        DOTNET_BUNDLE_EXTRACT_BASE_DIR = Join-Path $caseRoot 'extract'
    }
    Write-Output ('Running ' + $case.Name + '...')
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $exit = Invoke-HvProcess -FilePath $Application -Arguments $case.Arguments -WorkingDirectory (Split-Path $Application) `
        -Environment $environment -TimeoutSeconds $case.Timeout -LogPath (Join-Path $caseRoot 'console.log')
    $clock.Stop()
    $logPath = Join-Path $dataDir $case.Log
    $lines = @()
    if (Test-Path -LiteralPath $logPath) { $lines = @(Get-Content -LiteralPath $logPath -Encoding UTF8) }
    $passed = @($lines | Where-Object { $_ -like 'PASS *' }).Count
    $failed = @($lines | Where-Object { $_ -like 'FAIL *' })
    $ok = ($exit -eq 0 -and $failed.Count -eq 0 -and $passed -gt 0)
    if (!$ok) {
        $reason = 'exit ' + $exit + ', ' + $passed + ' PASS'
        if ($failed.Count) { $reason += ', first failure: ' + $failed[0] }
        $errorLog = Join-Path $dataDir 'error.log'
        if (Test-Path -LiteralPath $errorLog) { $reason += ' (see ' + $errorLog + ')' }
        $failures += ($case.Name + ': ' + $reason)
    }
    $results += [pscustomobject]@{
        Name = $case.Name
        Passed = $ok
        Assertions = $passed
        Failures = $failed.Count
        ExitCode = $exit
        Seconds = [math]::Round($clock.Elapsed.TotalSeconds, 1)
    }
}
Write-HvJson (Join-Path $WorkDirectory 'RESULTS.json') ([ordered]@{
    Application = $Application
    MediaSample = $(if ($kernel -and !$SkipPlayback) { [IO.Path]::GetFileName($MediaSample) } else { $null })
    Cases = $results
    Scope = $playbackNote
})
$results | Format-Table -AutoSize | Out-String | Write-Output
Write-Output $playbackNote
if ($failures.Count) { throw ('Regression checks failed: ' + ($failures -join '; ')) }
