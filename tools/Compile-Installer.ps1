# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 HARMOVUE contributors
#
# Compiles tools/installer.nsi for one exact payload directory. The generated
# preflight and uninstall lists name every payload file, so the uninstaller
# removes only files this installer wrote; Data and unknown files stay.
# Runs under Windows PowerShell 5.1 and PowerShell 7. Nothing is deleted.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PayloadDirectory,
    [Parameter(Mandatory = $true)][string]$EvidenceDirectory,
    [string]$MakeNsis = '',
    [switch]$TestOnly,
    [string]$InstallerOutput = '',
    [string]$TempDirectory = '',
    [switch]$AllowMissingNative
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib\Common.ps1')
$project = Split-Path $PSScriptRoot
$payload = Get-HvFullPath $PayloadDirectory
$evidence = Get-HvFullPath $EvidenceDirectory
if (!$TempDirectory) { $TempDirectory = Join-Path $project '.cache\temp' }
$TempDirectory = Get-HvFullPath $TempDirectory

if (!$MakeNsis) { $MakeNsis = $env:MAKENSIS }
if (!$MakeNsis) {
    $found = Get-Command makensis -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($found) { $MakeNsis = $found.Source }
}
if (!$MakeNsis -or !(Test-Path -LiteralPath $MakeNsis -PathType Leaf)) {
    throw 'makensis.exe not found. Pass -MakeNsis <path>, set MAKENSIS, or put NSIS on PATH. Official installers use NSIS 3.04.'
}
$MakeNsis = Get-HvFullPath $MakeNsis
if ($AllowMissingNative -and !$TestOnly) { throw '-AllowMissingNative is only for -TestOnly compile checks; an official installer must carry the verified runtime.' }

# --- Payload safety: these checks protect personal data and must stay. ---
if (Test-Path -LiteralPath $evidence) { throw 'Choose a new installer build evidence directory.' }
if (!(Test-Path -LiteralPath (Join-Path $payload 'LocalMedia.exe') -PathType Leaf)) { throw 'Published application missing.' }
if (Test-Path -LiteralPath (Join-Path $payload 'Data')) { throw 'Never package Data.' }
if (Get-HvRelativePath $payload $evidence) { throw 'The evidence directory must not be inside the payload.' }
if (Test-HvReparseChain $payload) { throw 'The payload path crosses a junction or symbolic link.' }
$entries = @(Get-ChildItem -LiteralPath $payload -Recurse -Force)
if (@($entries | Where-Object { ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 }).Count) { throw 'Payload contains reparse points.' }
$libraryFiles = @($entries | Where-Object { !$_.PSIsContainer -and $_.Name -match '^(library\.db(-wal|-shm)?|backup.*\.db|before-restore-.*\.db)$' })
if ($libraryFiles.Count) { throw ('The payload contains a library database (' + $libraryFiles[0].Name + '). Never package Data.') }
foreach ($native in @('libmpv-2.dll', 'e_sqlite3.dll')) {
    if (!(Test-Path -LiteralPath (Join-Path $payload $native) -PathType Leaf) -and !($AllowMissingNative -and $native -eq 'libmpv-2.dll')) {
        throw "Payload is missing $native."
    }
}
# File-type icons referenced by the LocalMedia.Audio / LocalMedia.Video ProgIDs.
foreach ($icon in @('icons\audio.ico', 'icons\video.ico')) {
    if (!(Test-Path -LiteralPath (Join-Path $payload $icon) -PathType Leaf)) {
        if ($TestOnly) { Write-Warning "Payload has no $icon; associated files would show a missing icon." }
        else { throw "Payload is missing $icon (file-type icon for the associations in installer.nsi)." }
    }
}
# Debug symbols are not shipped. Older installers did ship LocalMedia.pdb;
# installer.nsi removes that exact stale file and the uninstaller lists it.
$excluded = @($entries | Where-Object { !$_.PSIsContainer -and $_.Extension -ieq '.pdb' })
$files = @($entries | Where-Object { !$_.PSIsContainer -and $_.Extension -ine '.pdb' } | Sort-Object FullName)

# --- Version: taken from the payload executable, cross-checked with the csproj. ---
$info = (Get-Item -LiteralPath (Join-Path $payload 'LocalMedia.exe')).VersionInfo
$productVersion = ([string]$info.ProductVersion).Split('+')[0].Trim()
$sourceVersion = Get-HvProjectVersion $project
if ($productVersion -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.]+)?$') { throw "Payload LocalMedia.exe has no usable product version ('$($info.ProductVersion)')." }
if ($productVersion -ne $sourceVersion) {
    throw "Payload LocalMedia.exe is version $productVersion but src/LocalMedia.csproj says $sourceVersion. Rebuild the payload from this source."
}
$fileVersion = '{0}.{1}.{2}.{3}' -f $info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart
if ($fileVersion -eq '0.0.0.0') { throw 'Payload LocalMedia.exe has no numeric file version.' }

[void][IO.Directory]::CreateDirectory($evidence)
[void][IO.Directory]::CreateDirectory($TempDirectory)
$lines = New-Object 'Collections.Generic.List[string]'
$uninstall = New-Object 'Collections.Generic.List[string]'
$uninstallPreflight = New-Object 'Collections.Generic.List[string]'
$paths = New-Object 'Collections.Generic.List[string]'
$payloadBytes = 0L
function Assert-SafeRelative([string]$Relative, [string]$What) {
    if (!$Relative -or $Relative.StartsWith('..') -or $Relative.Contains('"') -or $Relative.Contains("`n") -or $Relative.Contains("`r") -or
        $Relative.Contains('*') -or $Relative.Contains('?') -or $Relative.Contains(':')) {
        throw "Unsafe payload $What name: $Relative"
    }
}
foreach ($file in $files) {
    $relative = Get-HvRelativePath $payload $file.FullName
    Assert-SafeRelative $relative 'file'
    $paths.Add($relative)
    $relative = $relative.Replace('$', '$$')
    $payloadBytes += $file.Length
    $lines.Add((' Push "$INSTDIR\{0}"' -f $relative))
    $lines.Add(' Call LocalMediaProbeTarget')
    if ($relative -ne 'HARMOVUE.install') {
        $uninstall.Add((' Push "$INSTDIR\{0}"' -f $relative))
        $uninstall.Add(' Call un.LocalMediaDeleteOwnedFile')
        $uninstallPreflight.Add((' Push "$INSTDIR\{0}"' -f $relative))
        $uninstallPreflight.Add(' Call un.LocalMediaProbeOwnedFile')
    }
}
$directories = @($entries | Where-Object { $_.PSIsContainer } | Sort-Object { $_.FullName.Length } -Descending)
foreach ($directory in $directories) {
    $relative = Get-HvRelativePath $payload $directory.FullName
    Assert-SafeRelative $relative 'directory'
    $relative = $relative.Replace('$', '$$')
    $uninstall.Add((' Push "$INSTDIR\{0}"' -f $relative))
    $uninstall.Add(' Call un.LocalMediaRemoveEmptyOwnedDirectory')
}
$bom = New-Object Text.UTF8Encoding($true)
$include = Join-Path $evidence 'payload-preflight.nsh'
[IO.File]::WriteAllLines($include, $lines, $bom)
$uninstallInclude = Join-Path $evidence 'payload-uninstall.nsh'
[IO.File]::WriteAllLines($uninstallInclude, $uninstall, $bom)
$uninstallPreflightInclude = Join-Path $evidence 'payload-uninstall-preflight.nsh'
[IO.File]::WriteAllLines($uninstallPreflightInclude, $uninstallPreflight, $bom)
$legacyInclude = Join-Path $evidence 'legacy-loose-cleanup.nsh'
$legacyCommands = New-Object 'Collections.Generic.List[string]'
$ownedPaths = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
foreach ($owned in $paths) { [void]$ownedPaths.Add($owned) }
foreach ($line in @(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'LegacyLoosePayload-1.0.2.sha256')) + @(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'LegacyPayload-1.0.4.sha256'))) {
    if (!$line -or $line.StartsWith('#')) { continue }
    if ($line -notmatch '^(?<hash>[0-9A-F]{64})  (?<name>.+)$') { throw 'Invalid legacy payload manifest.' }
    $relative = $Matches.name; $expected = $Matches.hash
    if ([IO.Path]::IsPathRooted($relative) -or $relative -match '(^|\\)(\.{1,2}|Data)(\\|$)|["$:*?<>|]') {
        throw 'Unsafe legacy payload path.'
    }
    if (!$ownedPaths.Contains($relative)) {
        $legacyCommands.Add((' StrCpy $R0 "$INSTDIR\{0}"' -f $relative))
        $legacyCommands.Add((' StrCpy $R1 "{0}"' -f $expected))
        $legacyCommands.Add(' Call LocalMediaRetireMatchingFile')
    }
}
[IO.File]::WriteAllLines($legacyInclude, $legacyCommands, $bom)

$mpvSource = Join-Path $payload 'libmpv-2.dll'
$nativePlaceholder = $false
if (!(Test-Path -LiteralPath $mpvSource -PathType Leaf)) {
    # -TestOnly -AllowMissingNative (CI on a source-only build): a marked
    # placeholder keeps the script compilable; it is never a release artefact.
    $mpvSource = Join-Path $evidence 'placeholder-libmpv-2.dll'
    Write-HvUtf8File $mpvSource 'HARMOVUE compile-check placeholder. Not a playback runtime.'
    $nativePlaceholder = $true
}
$mpvHash = Get-HvSha256 $mpvSource
$sqliteHash = Get-HvSha256 (Join-Path $payload 'e_sqlite3.dll')
$compilerArguments = @('/V3',"/DPAYLOAD_DIR=$payload", "/DPREFLIGHT_INCLUDE=$include", "/DUNINSTALL_INCLUDE=$uninstallInclude",
    "/DUNINSTALL_PREFLIGHT_INCLUDE=$uninstallPreflightInclude", "/DLEGACY_LOOSE_INCLUDE=$legacyInclude", "/DMPV_SOURCE=$mpvSource",
    "/DMPV_SHA256=$mpvHash", "/DSQLITE_SHA256=$sqliteHash", "/DAPP_VERSION=$productVersion", "/DAPP_FILE_VERSION=$fileVersion",
    ('/DPAYLOAD_KB=' + [math]::Ceiling($payloadBytes / 1024)))
$outFile = $null
if ($TestOnly) {
    $outFile = Join-Path $evidence 'HARMOVUE-test-Setup.exe'
    $compilerArguments += @('/DLOCALMEDIA_TEST_INSTALLER', ('/DINSTALLER_OUTFILE=' + $outFile))
}
if ($InstallerOutput) {
    if ($TestOnly) { throw 'Use the generated path for a test-only installer.' }
    $InstallerOutput = [IO.Path]::GetFullPath($InstallerOutput)
    if ([IO.Path]::GetExtension($InstallerOutput) -ne '.exe' -or (Test-Path -LiteralPath $InstallerOutput)) {
        throw 'Choose a new installer .exe output path.'
    }
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($InstallerOutput))
    $outFile = $InstallerOutput
    $compilerArguments += ("/DINSTALLER_OUTFILE=$InstallerOutput")
}
if (!$outFile) {
    $outFile = Join-Path $project ('artifacts\installer\HARMOVUE-' + $productVersion + '-win-x64-Setup.exe')
    if (Test-Path -LiteralPath $outFile) { throw "$outFile already exists. Pass a new -InstallerOutput path; existing files are never overwritten." }
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($outFile))
    $compilerArguments += ("/DINSTALLER_OUTFILE=$outFile")
}
$compilerArguments += (Join-Path $PSScriptRoot 'installer.nsi')
$versionRun = Invoke-HvProcess -FilePath $MakeNsis -Arguments @('/VERSION') -PassThruOutput
$log = Join-Path $evidence 'makensis.log'
$exit = Invoke-HvProcess -FilePath $MakeNsis -Arguments $compilerArguments -LogPath $log -WorkingDirectory $PSScriptRoot `
    -Environment @{ TEMP = $TempDirectory; TMP = $TempDirectory }
$result = [ordered]@{
    Version = $productVersion
    FileVersion = $fileVersion
    PayloadFiles = $paths
    PayloadBytes = $payloadBytes
    ExcludedFromPayload = @($excluded | ForEach-Object { Get-HvRelativePath $payload $_.FullName })
    LibmpvSHA256 = $mpvHash
    LibmpvPlaceholder = $nativePlaceholder
    PreflightSHA256 = (Get-HvSha256 $include)
    UninstallSHA256 = (Get-HvSha256 $uninstallInclude)
    UninstallPreflightSHA256 = (Get-HvSha256 $uninstallPreflightInclude)
    LegacyCleanupFileCount = ($legacyCommands.Count / 3)
    TestOnly = [bool]$TestOnly
    CompilerVersion = $versionRun.Output.Trim()
    Installer = [IO.Path]::GetFileName($outFile)
    InstallerSHA256 = $(if (!$exit -and (Test-Path -LiteralPath $outFile)) { Get-HvSha256 $outFile } else { $null })
    ExitCode = $exit
}
Write-HvJson (Join-Path $evidence 'compile-result.json') $result 4
if ($exit) { throw ("Installer build failed; see $log`n" + (Get-HvLogTail $log)) }
[pscustomobject]@{ Version = $productVersion; PayloadFiles = $files.Count; Installer = $outFile; Evidence = $evidence; ExitCode = 0 }
