# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 HARMOVUE contributors
#
# Publishes the self-contained Windows x64 application into a NEW output
# directory. Runs under Windows PowerShell 5.1 and PowerShell 7.
# It never deletes or overwrites anything in the output directory, and it
# restores every environment variable it changes before returning.
[CmdletBinding()]
param(
    [string]$OutputDirectory = '',
    [string]$NativeLibrary = '',
    [string]$ExpectedNativeSHA256 = '',
    [switch]$AllowUnpinnedNative,
    [string]$WarmupHelper = '',
    [string]$HelperCompiler = '',
    [string]$DotNet = 'dotnet',
    [string]$CacheRoot = '',
    [string]$PackageCache = '',
    [string]$NuGetConfig = '',
    [string]$NuGetSource = '',
    [string]$TempDirectory = '',
    [string]$LogDirectory = '',
    [switch]$SourceOnly
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib\Common.ps1')
$repo = Split-Path $PSScriptRoot
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
if (!$OutputDirectory) { $OutputDirectory = Join-Path $repo ('artifacts\app-' + $stamp) }
if (!$CacheRoot) { $CacheRoot = Join-Path $repo '.cache' }
if (!$PackageCache) { $PackageCache = Join-Path $CacheRoot 'packages' }
if (!$TempDirectory) { $TempDirectory = Join-Path $CacheRoot 'temp' }
if (!$LogDirectory) { $LogDirectory = Join-Path $CacheRoot ('logs\build-' + $stamp) }
$OutputDirectory = Get-HvFullPath $OutputDirectory
$CacheRoot = Get-HvFullPath $CacheRoot
$PackageCache = Get-HvFullPath $PackageCache
$TempDirectory = Get-HvFullPath $TempDirectory
$LogDirectory = Get-HvFullPath $LogDirectory

if (!(Test-HvDirectoryEmpty $OutputDirectory)) {
    $hint = ''
    if (Test-Path -LiteralPath (Join-Path $OutputDirectory 'Data')) { $hint = ' It contains a Data folder, which may be a personal library.' }
    throw ("The output directory is not empty: $OutputDirectory.$hint " +
        'Build scripts never delete or overwrite existing files. Pass a new folder with -OutputDirectory ' +
        '(the default is a new artifacts\app-<time> folder), or move the old build away yourself after checking it holds no Data.')
}
if (Get-HvRelativePath $OutputDirectory $repo) { throw 'The output directory must not contain the repository.' }
if ($NuGetConfig -and $NuGetSource) { throw 'Use either -NuGetConfig or -NuGetSource, not both.' }

# Native runtime: verified against the pinned R3 identity unless explicitly opted out.
$pinned = Get-HvPinnedNative $repo
$native = $null
if (!$SourceOnly) {
    if (!$NativeLibrary) { $NativeLibrary = Join-Path $repo 'native\libmpv-2.dll' }
    $NativeLibrary = Get-HvFullPath $NativeLibrary
    if (!(Test-Path -LiteralPath $NativeLibrary -PathType Leaf)) {
        throw 'Supply a Windows x64 libmpv-2.dll with -NativeLibrary, or use -SourceOnly. See docs/BUILD.md.'
    }
    $nativeHash = Get-HvSha256 $NativeLibrary
    $expected = $pinned.SHA256
    if ($ExpectedNativeSHA256) { $expected = $ExpectedNativeSHA256.ToUpperInvariant() }
    $check = 'verified'
    if ($nativeHash -ne $expected) {
        if (!$AllowUnpinnedNative) {
            throw ("libmpv-2.dll SHA256 $nativeHash does not match the expected $expected " +
                '(DEPENDENCIES.json / THIRD_PARTY_NOTICES.md). Use the pinned R3 runtime, or pass -AllowUnpinnedNative ' +
                'for a custom kernel; that build is then recorded as unpinned and its licence and source material are your responsibility.')
        }
        $check = 'skipped: -AllowUnpinnedNative'
        Write-Warning 'Building with an unpinned libmpv-2.dll. BUILD_PROVENANCE.json records this; do not publish it as the official runtime.'
    }
    $native = [ordered]@{
        SHA256 = $nativeHash
        Bytes = (Get-Item -LiteralPath $NativeLibrary).Length
        ExpectedSHA256 = $expected
        MatchesPinnedR3 = ($nativeHash -eq $pinned.SHA256)
        Check = $check
    }
}

$previous = $null
$sdk = $null
try {
    foreach ($path in @($OutputDirectory, $CacheRoot, $PackageCache, $TempDirectory, $LogDirectory)) {
        [void][IO.Directory]::CreateDirectory($path)
    }
    # Every value is process-scoped and restored in the finally block.
    # DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false stops the SDK first-run step from
    # appending <DOTNET_CLI_HOME>\.dotnet\tools to the user's persistent PATH.
    $previous = Set-HvEnvironment @{
        DOTNET_CLI_HOME = Join-Path $CacheRoot 'cli'
        DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
        DOTNET_NOLOGO = '1'
        DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
        DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
        DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
        DOTNET_MULTILEVEL_LOOKUP = '0'
        NUGET_PACKAGES = $PackageCache
        NUGET_HTTP_CACHE_PATH = Join-Path $CacheRoot 'nuget-http'
        NUGET_PLUGINS_CACHE_PATH = Join-Path $CacheRoot 'nuget-plugins'
        NUGET_SCRATCH = Join-Path $CacheRoot 'nuget-scratch'
        TEMP = $TempDirectory
        TMP = $TempDirectory
    }

    if (!$WarmupHelper) { $WarmupHelper = Join-Path $repo 'native\Harmovue.NativePrewarm.exe' }
    if ($HelperCompiler) {
        $helperOut = Join-Path $CacheRoot ('helper-' + $stamp)
        & (Join-Path $PSScriptRoot 'native-prewarm\Build.ps1') -Compiler $HelperCompiler -OutputDirectory $helperOut | Out-Null
        $WarmupHelper = Join-Path $helperOut 'Harmovue.NativePrewarm.exe'
    }
    $WarmupHelper = Get-HvFullPath $WarmupHelper
    $helperIncluded = (!$SourceOnly -and (Test-Path -LiteralPath $WarmupHelper -PathType Leaf))
    if (!$SourceOnly -and !$helperIncluded) {
        Write-Warning 'Optional warmup helper is absent. Playback falls back to the normal loader; historical timings do not apply.'
    }

    $versionRun = Invoke-HvProcess -FilePath $DotNet -Arguments @('--version') -WorkingDirectory $repo -PassThruOutput
    $sdk = $versionRun.Output.Trim()
    $wanted = Get-HvPinnedSdk $repo
    if ($versionRun.ExitCode -or $sdk -ne $wanted) {
        throw ("Install .NET SDK $wanted as pinned by global.json (found '$sdk'), or pass its dotnet.exe with -DotNet.")
    }

    $project = Join-Path $repo 'src\LocalMedia.csproj'
    $common = @('-p:PublishSingleFile=true', '-p:EnableCompressionInSingleFile=true', '-p:EnableSingleFileAnalyzer=false',
        '-p:UseSharedCompilation=false', '-nodeReuse:false')
    $restore = @('restore', $project, '-r', 'win-x64', '--locked-mode', '-p:SelfContained=true') + $common
    if ($NuGetSource) {
        $NuGetSource = Get-HvFullPath $NuGetSource
        if (!(Test-Path -LiteralPath $NuGetSource -PathType Container)) { throw "NuGet source folder not found: $NuGetSource" }
        $NuGetConfig = Join-Path $CacheRoot ('NuGet-' + $stamp + '.Config')
        $escaped = [Security.SecurityElement]::Escape($NuGetSource)
        Write-HvUtf8File $NuGetConfig ("<configuration><packageSources><clear /><add key='offline' value='$escaped' /></packageSources></configuration>")
    }
    if ($NuGetConfig) {
        $restore += @('--configfile', (Get-HvFullPath $NuGetConfig), '-p:NuGetAudit=false')
    }
    $publish = @('publish', $project, '--no-restore', '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-o', $OutputDirectory) + $common
    if ($SourceOnly) {
        $publish += ('-p:MpvLibraryPath=' + (Join-Path $CacheRoot 'source-only-no-mpv.dll'))
        $publish += ('-p:NativeWarmupPath=' + (Join-Path $CacheRoot 'source-only-no-helper.exe'))
    } else {
        $publish += ('-p:MpvLibraryPath=' + $NativeLibrary)
        if ($helperIncluded) { $publish += ('-p:NativeWarmupPath=' + $WarmupHelper) }
        else { $publish += ('-p:NativeWarmupPath=' + (Join-Path $CacheRoot 'no-helper.exe')) }
    }
    $lock = Join-Path $repo 'src\packages.lock.json'
    $lockHash = Get-HvSha256 $lock
    Write-Output 'Restoring locked packages...'
    $log = Join-Path $LogDirectory 'restore.log'
    if (Invoke-HvProcess -FilePath $DotNet -Arguments $restore -WorkingDirectory $repo -LogPath $log) {
        throw ("Restore failed; see $log`n" + (Get-HvLogTail $log))
    }
    Write-Output 'Publishing the Windows x64 application...'
    $log = Join-Path $LogDirectory 'publish.log'
    if (Invoke-HvProcess -FilePath $DotNet -Arguments $publish -WorkingDirectory $repo -LogPath $log) {
        throw ("Publish failed; see $log`n" + (Get-HvLogTail $log))
    }
    if ((Get-HvSha256 $lock) -ne $lockHash) { throw 'The locked package graph changed during the build.' }
    if (!$SourceOnly -and (Get-HvSha256 (Join-Path $OutputDirectory 'libmpv-2.dll')) -ne $native.SHA256) {
        throw 'The published libmpv-2.dll differs from the verified input.'
    }

    $commit = $null; $dirty = $null
    if (Get-Command git -CommandType Application -ErrorAction SilentlyContinue) {
        $head = Invoke-HvProcess -FilePath 'git' -Arguments @('-C', $repo, 'rev-parse', 'HEAD') -PassThruOutput
        if (!$head.ExitCode) { $commit = $head.Output.Trim() }
        $status = Invoke-HvProcess -FilePath 'git' -Arguments @('-C', $repo, 'status', '--porcelain', '--untracked-files=no') -PassThruOutput
        if (!$status.ExitCode) { $dirty = [bool]$status.Output.Trim() }
    }
    $helperRecord = $null
    if ($helperIncluded) { $helperRecord = [ordered]@{ SHA256 = (Get-HvSha256 $WarmupHelper) } }
    # No absolute paths: this file ships inside the installer payload.
    $provenance = [ordered]@{
        Schema = 2
        Version = (Get-HvProjectVersion $repo)
        SourceCommit = $commit
        UncommittedTrackedChanges = $dirty
        SourceOnly = [bool]$SourceOnly
        Sdk = $sdk
        PackagesLockSHA256 = $lockHash
        OfflineRestoreConfig = [bool]$NuGetConfig
        NativeRuntime = $native
        WarmupHelper = $helperRecord
        DistributionReview = 'A build alone is not a release approval. See docs/RELEASING.md and the versioned Release materials.'
    }
    Write-HvJson (Join-Path $OutputDirectory 'BUILD_PROVENANCE.json') $provenance
    $artifacts = Join-Path $repo 'artifacts'
    [void][IO.Directory]::CreateDirectory($artifacts)
    Write-HvUtf8File (Join-Path $artifacts 'last-build.txt') $OutputDirectory
} finally {
    Restore-HvEnvironment $previous
}
Write-Output ('Build output: ' + $OutputDirectory)
