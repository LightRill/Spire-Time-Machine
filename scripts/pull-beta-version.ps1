param(
    [Parameter(Mandatory = $true)]
    [string]$ManifestId,
    [string]$Branch = "public-beta",
    [string]$Username = "",
    [switch]$ForceQr,
    [switch]$FullDownload
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$toolsDir = Join-Path $repoRoot ".tools"
$ddDir = Join-Path $toolsDir "depotdownloader"
$ddExe = Join-Path $ddDir "DepotDownloader.exe"
if (-not (Test-Path $ddExe)) {
    throw "DepotDownloader.exe not found at $ddExe"
}

# Keep DepotDownloader's cached Steam refresh token strictly inside gitignored .tools/
$env:APPDATA = Join-Path $toolsDir "appdata"
$env:LOCALAPPDATA = Join-Path $toolsDir "localappdata"
$env:USERPROFILE_BACKUP = $env:USERPROFILE
New-Item -ItemType Directory -Force -Path $env:APPDATA, $env:LOCALAPPDATA | Out-Null

$savedUserFile = Join-Path $ddDir "saved_username.txt"
if ([string]::IsNullOrWhiteSpace($Username) -and (Test-Path $savedUserFile)) {
    $Username = (Get-Content -Path $savedUserFile -Raw).Trim()
}

$stagingDir = Join-Path $ddDir ("staging-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $stagingDir | Out-Null
[IO.File]::WriteAllText((Join-Path $stagingDir ".stm-temporary-depot"), [IO.Path]::GetFullPath($stagingDir))

$ddArgs = @(
    "-app", "2868840",
    "-depot", "2868841",
    "-manifest", $ManifestId,
    "-branch", $Branch,
    "-dir", $stagingDir,
    "-remember-password"
)

if ($ForceQr -or [string]::IsNullOrWhiteSpace($Username)) {
    $ddArgs += "-qr"
    Write-Host "Launching DepotDownloader with QR login + persistent session token (-qr -remember-password)..."
    Write-Host "Scan the QR code once with Steam Mobile App; future pulls can reuse the saved token automatically."
} else {
    Set-Content -Path $savedUserFile -Value $Username -Encoding UTF8 -NoNewline
    $ddArgs += @("-username", $Username)
    Write-Host "Launching DepotDownloader using cached Steam session token for '$Username' (no QR needed)..."
}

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

Push-Location $ddDir
try {
    & $ddExe @ddArgs
    if ($LASTEXITCODE -ne 0) {
        throw "DepotDownloader exited with code $LASTEXITCODE"
    }
} finally {
    Pop-Location
}

Write-Host "Download finished! Running archive-depot.ps1 to decompile, unpack loc, and archive..."
$archiveScript = Join-Path $PSScriptRoot "archive-depot.ps1"
& $archiveScript -DepotDir $stagingDir -MovePck -CleanDepot
