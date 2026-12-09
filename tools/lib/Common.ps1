# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 HARMOVUE contributors
#
# Shared helpers for the build, test, installer and release scripts.
# Must run unchanged under Windows PowerShell 5.1 and PowerShell 7:
# no ?? / ?. operators, no ProcessStartInfo.ArgumentList, no
# [IO.Path]::GetRelativePath and no ConvertFrom-Json -AsHashtable.
# Keep this file ASCII so Windows PowerShell 5.1 reads it correctly.

function Get-HvFullPath([string]$Path) {
    return [IO.Path]::GetFullPath($Path).TrimEnd('\')
}

# Relative path of $Path below $Root, or $null when $Path is not inside $Root.
function Get-HvRelativePath([string]$Root, [string]$Path) {
    $rootFull = (Get-HvFullPath $Root) + '\'
    $full = [IO.Path]::GetFullPath($Path)
    if (!$full.StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase)) { return $null }
    return $full.Substring($rootFull.Length)
}

# True when the path or any existing ancestor is a junction or symbolic link.
function Test-HvReparseChain([string]$Path) {
    $current = Get-HvFullPath $Path
    while ($current) {
        if (Test-Path -LiteralPath $current) {
            $item = Get-Item -LiteralPath $current -Force
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { return $true }
        }
        $parent = [IO.Path]::GetDirectoryName($current)
        if (!$parent -or $parent -eq $current) { break }
        $current = $parent
    }
    return $false
}

function Test-HvDirectoryEmpty([string]$Path) {
    if (!(Test-Path -LiteralPath $Path)) { return $true }
    if (!(Test-Path -LiteralPath $Path -PathType Container)) { return $false }
    return (@(Get-ChildItem -LiteralPath $Path -Force).Count -eq 0)
}

# Quote one argument with the CommandLineToArgvW / MSVC CRT rules.
function ConvertTo-HvArgument([string]$Value) {
    if ($Value.Length -gt 0 -and $Value -notmatch '[\s"]') { return $Value }
    $builder = New-Object Text.StringBuilder
    [void]$builder.Append('"')
    $slashes = 0
    foreach ($ch in $Value.ToCharArray()) {
        if ($ch -eq [char]92) { $slashes++; continue }
        if ($ch -eq '"') {
            [void]$builder.Append([char]92,$slashes * 2 + 1)
            [void]$builder.Append('"')
        } else {
            if ($slashes) { [void]$builder.Append([char]92,$slashes) }
            [void]$builder.Append($ch)
        }
        $slashes = 0
    }
    if ($slashes) { [void]$builder.Append([char]92,$slashes * 2) }
    [void]$builder.Append('"')
    return $builder.ToString()
}

function Join-HvArguments([string[]]$Arguments) {
    return (@($Arguments | ForEach-Object { ConvertTo-HvArgument $_ }) -join ' ')
}

# Run a native program without the Windows PowerShell 5.1 stderr pitfalls.
# Output goes to $LogPath (stdout then stderr). Returns the exit code.
# $Environment entries override the inherited environment for this child only.
function Invoke-HvProcess {
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [string[]]$Arguments = @(),
        [string]$LogPath = '',
        [string]$WorkingDirectory = '',
        [hashtable]$Environment = @{},
        [int]$TimeoutSeconds = 0,
        [switch]$PassThruOutput
    )
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $FilePath
    $start.Arguments = Join-HvArguments $Arguments
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    if ($WorkingDirectory) { $start.WorkingDirectory = $WorkingDirectory }
    foreach ($name in $Environment.Keys) {
        if ($null -eq $Environment[$name]) { [void]$start.EnvironmentVariables.Remove($name) }
        else { $start.EnvironmentVariables[$name] = [string]$Environment[$name] }
    }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if ($TimeoutSeconds -gt 0) {
            if (!$process.WaitForExit($TimeoutSeconds * 1000)) {
                try { $process.Kill() } catch { }
                $process.WaitForExit()
                throw ('Timed out after ' + $TimeoutSeconds + ' s: ' + $FilePath)
            }
        }
        $process.WaitForExit()
        $text = $stdout.Result
        if ($stderr.Result) { $text += [Environment]::NewLine + $stderr.Result }
        if ($LogPath) { [IO.File]::WriteAllText($LogPath, $text, (New-Object Text.UTF8Encoding($false))) }
        if ($PassThruOutput) { return [pscustomobject]@{ ExitCode = $process.ExitCode; Output = $text } }
        return $process.ExitCode
    } finally { $process.Dispose() }
}

function Get-HvLogTail([string]$LogPath, [int]$Lines = 25) {
    if (!(Test-Path -LiteralPath $LogPath)) { return '' }
    return (@(Get-Content -LiteralPath $LogPath -Tail $Lines) -join [Environment]::NewLine)
}

# Process-scoped environment changes that are always undone by Restore-HvEnvironment.
function Set-HvEnvironment([hashtable]$Settings) {
    $previous = @{}
    foreach ($name in $Settings.Keys) {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, [string]$Settings[$name], 'Process')
    }
    return $previous
}

function Restore-HvEnvironment([hashtable]$Previous) {
    if (!$Previous) { return }
    foreach ($name in $Previous.Keys) {
        [Environment]::SetEnvironmentVariable($name, $Previous[$name], 'Process')
    }
}

function Write-HvUtf8File([string]$Path, [string]$Text) {
    [IO.File]::WriteAllText($Path, $Text, (New-Object Text.UTF8Encoding($false)))
}

function Write-HvJson([string]$Path, $Value, [int]$Depth = 6) {
    Write-HvUtf8File $Path ($Value | ConvertTo-Json -Depth $Depth)
}

function Get-HvSha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToUpperInvariant()
}

function Get-HvProjectVersion([string]$Repository) {
    [xml]$project = Get-Content -LiteralPath (Join-Path $Repository 'src\LocalMedia.csproj') -Raw
    $version = @($project.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
    if ($version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.]+)?$') { throw 'src/LocalMedia.csproj has no valid <Version>.' }
    return [string]$version
}

function Get-HvPinnedSdk([string]$Repository) {
    $json = Get-Content -LiteralPath (Join-Path $Repository 'global.json') -Raw | ConvertFrom-Json
    return [string]$json.sdk.version
}

# The R3 libmpv identity that THIRD_PARTY_NOTICES.md and the dependency
# source archive describe. DEPENDENCIES.json is authoritative.
function Get-HvPinnedNative([string]$Repository) {
    $path = Join-Path $Repository 'DEPENDENCIES.json'
    $text = [IO.File]::ReadAllText($path)
    # Only the small header is needed; avoid parsing the 400 KB member index.
    $match = [regex]::Match($text, '"binary"\s*:\s*\{(?<body>[^}]*)\}')
    if (!$match.Success) { throw 'DEPENDENCIES.json has no binary record.' }
    $body = $match.Groups['body'].Value
    $sha = [regex]::Match($body, '"sha256"\s*:\s*"(?<v>[0-9A-Fa-f]{64})"').Groups['v'].Value
    $bytes = [regex]::Match($body, '"bytes"\s*:\s*(?<v>\d+)').Groups['v'].Value
    if (!$sha) { throw 'DEPENDENCIES.json has no libmpv SHA256.' }
    return [pscustomobject]@{ Name = 'libmpv-2.dll'; SHA256 = $sha.ToUpperInvariant(); Bytes = [long]$bytes }
}
