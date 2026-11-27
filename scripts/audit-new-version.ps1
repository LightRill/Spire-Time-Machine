<#
.SYNOPSIS
  One-command audit toolkit for onboarding a new official Slay the Spire 2 update
  or auditing an archived earlier version (< v0.107.1).

.EXAMPLE
  # Compare two already-archived versions:
  powershell -ExecutionPolicy Bypass -File scripts\audit-new-version.ps1 -OldVersion v0.107.1 -NewVersion v0.111.1

.EXAMPLE
  # Archive the live Steam install first, then diff against v0.114.0:
  powershell -ExecutionPolicy Bypass -File scripts\audit-new-version.ps1 -ArchiveLiveSteam -OldVersion v0.114.0
#>
param(
    [string]$OldVersion = "v0.114.0",
    [string]$NewVersion = "",
    [switch]$ArchiveLiveSteam,
    [string]$SteamGameDir = "D:\Steam\steamapps\common\Slay the Spire 2"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$archiveRoot = Join-Path $repoRoot ".tools\archive"

if ($ArchiveLiveSteam) {
    $releaseInfo = Join-Path $SteamGameDir "release_info.json"
    if (-not (Test-Path $releaseInfo)) {
        throw "release_info.json not found in $SteamGameDir"
    }
    $info = Get-Content $releaseInfo -Raw | ConvertFrom-Json
    $NewVersion = [string]$info.version
    Write-Host "[1/2] Archiving live Steam build ($NewVersion)..."
    & (Join-Path $PSScriptRoot "archive-depot.ps1") -DepotDir $SteamGameDir -ArchiveRoot $archiveRoot
    if ($LASTEXITCODE -ne 0) {
        throw "archive-depot.ps1 failed ($LASTEXITCODE)"
    }
}

if ([string]::IsNullOrWhiteSpace($NewVersion)) {
    throw "Specify -NewVersion (e.g. v0.114.0) or pass -ArchiveLiveSteam."
}

function Resolve-DecompiledDir([string]$ver) {
    $candidate = Join-Path $archiveRoot "$ver\decompiled"
    if (Test-Path $candidate) { return $candidate }
    if ($ver -eq "v0.114.0") {
        $liveDecomp = Join-Path $repoRoot ".decompiled\sts2"
        if (Test-Path $liveDecomp) { return $liveDecomp }
    }
    throw "Decompiled directory not found for $ver (checked $candidate)"
}

$oldDecomp = Resolve-DecompiledDir $OldVersion
$newDecomp = Resolve-DecompiledDir $NewVersion
$oldLoc = Join-Path $archiveRoot "$OldVersion\localization"
$newLoc = Join-Path $archiveRoot "$NewVersion\localization"

$reportBase = Join-Path $repoRoot ".tools\audit_${OldVersion}_to_${NewVersion}"
$mdOut = "$reportBase.md"
$jsonOut = "$reportBase.json"

$diffArgs = @(
    (Join-Path $PSScriptRoot "diff-versions.py"),
    $oldDecomp,
    $newDecomp,
    "--markdown-out", $mdOut,
    "--json-out", $jsonOut
)
if ((Test-Path $oldLoc) -and (Test-Path $newLoc)) {
    $diffArgs += @("--old-loc", $oldLoc, "--new-loc", $newLoc)
}

Write-Host "[2/2] Running full C# + Pool + Localization diff ($OldVersion -> $NewVersion)..."
& python @diffArgs
if ($LASTEXITCODE -ne 0) {
    throw "diff-versions.py failed ($LASTEXITCODE)"
}

Write-Host "AUDIT_REPORT_OK markdown=$mdOut json=$jsonOut"
