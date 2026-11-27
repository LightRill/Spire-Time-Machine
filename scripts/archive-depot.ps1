param(
    [string]$DepotDir = "D:\Steam\steamapps\content\app_2868840\depot_2868841",
    [string]$ArchiveRoot = "d:\Code\VC\STS\.tools\archive",
    [switch]$MovePck,
    [switch]$CleanDepot
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$toolsDir = Join-Path $repoRoot ".tools"
$env:APPDATA = Join-Path $toolsDir "appdata"
$env:LOCALAPPDATA = Join-Path $toolsDir "localappdata"
$env:NUGET_PACKAGES = Join-Path $toolsDir "nuget-cache"
$env:DOTNET_CLI_HOME = Join-Path $toolsDir "dotnet-home"

$releaseInfoPath = Join-Path $DepotDir "release_info.json"
if (-not (Test-Path $releaseInfoPath)) {
    throw "release_info.json not found in $DepotDir"
}

$info = Get-Content $releaseInfoPath -Raw | ConvertFrom-Json
$version = [string]$info.version
if ([string]::IsNullOrWhiteSpace($version)) {
    throw "Could not read version from $releaseInfoPath"
}

$destDir = Join-Path $ArchiveRoot $version
New-Item -ItemType Directory -Force -Path $destDir | Out-Null

$dataDir = Join-Path $DepotDir "data_sts2_windows_x86_64"
$dllSrc = Join-Path $dataDir "sts2.dll"
$pckSrc = Join-Path $DepotDir "SlayTheSpire2.pck"

if (-not (Test-Path $dllSrc)) { throw "Missing $dllSrc" }
if (-not (Test-Path $pckSrc)) { throw "Missing $pckSrc" }

Write-Host "[1/4] Archiving metadata and sts2.dll for $version -> $destDir ..."
Copy-Item $releaseInfoPath (Join-Path $destDir "release_info.json") -Force
Copy-Item $dllSrc (Join-Path $destDir "sts2.dll") -Force

$decompiledDir = Join-Path $destDir "decompiled"
if (Test-Path $decompiledDir) { Remove-Item $decompiledDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $decompiledDir | Out-Null

Write-Host "[2/4] Decompiling $version sts2.dll via portable ilspycmd..."
$ilspy = Join-Path $toolsDir "ilspycmd\ilspycmd.cmd"
& $ilspy -p -r $dataDir -o $decompiledDir (Join-Path $destDir "sts2.dll")
if ($LASTEXITCODE -ne 0) {
    throw "ilspycmd failed with exit code $LASTEXITCODE"
}

$pckDest = Join-Path $destDir "SlayTheSpire2.pck"
if ($MovePck) {
    Write-Host "[3/4] Moving SlayTheSpire2.pck -> $pckDest ..."
    if (Test-Path $pckDest) { Remove-Item $pckDest -Force }
    Move-Item $pckSrc $pckDest
} else {
    Write-Host "[3/4] Copying SlayTheSpire2.pck -> $pckDest ..."
    Copy-Item $pckSrc $pckDest -Force
}

Write-Host "[4/4] Extracting localization & patch_notes from SlayTheSpire2.pck..."
$extractPy = Join-Path $PSScriptRoot "extract-pck-loc.py"
python $extractPy $pckDest $destDir
if ($LASTEXITCODE -ne 0) {
    throw "extract-pck-loc.py failed with exit code $LASTEXITCODE"
}

if ($CleanDepot) {
    Write-Host "Cleaning temporary depot directory $DepotDir ..."
    Remove-Item $DepotDir -Recurse -Force
}

Write-Host "ARCHIVE_OK version=$version commit=$($info.commit) date=$($info.date) path=$destDir"
