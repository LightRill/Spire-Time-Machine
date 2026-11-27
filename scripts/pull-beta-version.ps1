param(
    [Parameter(Mandatory = $true)]
    [string]$ManifestId,
    [string]$Branch = "public-beta",
    [switch]$FullDownload
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$ddDir = Join-Path $repoRoot ".tools\depotdownloader"
$ddExe = Join-Path $ddDir "DepotDownloader.exe"
if (-not (Test-Path $ddExe)) {
    throw "DepotDownloader.exe not found at $ddExe"
}

$stagingDir = Join-Path $ddDir "staging"
if (Test-Path $stagingDir) {
    Remove-Item $stagingDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $stagingDir | Out-Null

$ddArgs = @(
    "-app", "2868840",
    "-depot", "2868841",
    "-manifest", $ManifestId,
    "-branch", $Branch,
    "-dir", $stagingDir,
    "-qr"
)

if (-not $FullDownload) {
    $fileListPath = Join-Path $ddDir "sts2_filelist.txt"
    @(
        "release_info.json"
        "SlayTheSpire2.pck"
        "regex:^data_sts2_windows_x86_64/.*\.dll$"
    ) | Set-Content -Path $fileListPath -Encoding ASCII
    $ddArgs += @("-filelist", $fileListPath)
    Write-Host "Using smart filelist (release_info.json + SlayTheSpire2.pck + data_sts2_windows_x86_64/*.dll; skipping ~900MB exe)..."
}

Write-Host "Launching DepotDownloader (scan QR code with Steam Mobile App to authorize)..."
& $ddExe @ddArgs
if ($LASTEXITCODE -ne 0) {
    throw "DepotDownloader exited with code $LASTEXITCODE"
}

Write-Host "Download finished! Running archive-depot.ps1 to decompile, unpack loc, and archive..."
$archiveScript = Join-Path $PSScriptRoot "archive-depot.ps1"
& $archiveScript -DepotDir $stagingDir -MovePck -CleanDepot
