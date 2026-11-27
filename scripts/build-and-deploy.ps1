param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$Sts2GameDir = "D:\Steam\steamapps\common\Slay the Spire 2",
    [switch]$SkipDeploy
)

$ErrorActionPreference = "Stop"

$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$ModProjectDir = Join-Path $RepoRoot "src\SpireTimeMachine"
$ModCsproj = Join-Path $ModProjectDir "SpireTimeMachine.csproj"
$DistDir = Join-Path $RepoRoot "dist\SpireTimeMachine"
$GodotConsoleExe = Join-Path $RepoRoot ".tools\godot\Godot_v4.5.1-stable_mono_win64_console.exe"
$PackScript = Join-Path $RepoRoot "scripts\pack-pck.gd"
$DeployDir = Join-Path $Sts2GameDir "mods\SpireTimeMachine"

Write-Host "[1/4] Building SpireTimeMachine.dll ($Configuration)..." -ForegroundColor Cyan
$NugetConfig = Join-Path $RepoRoot "nuget.config"
$env:NUGET_PACKAGES = Join-Path $RepoRoot ".tools\nuget-cache"
$env:DOTNET_CLI_HOME = Join-Path $RepoRoot ".tools\dotnet-home"
$env:APPDATA = Join-Path $RepoRoot ".tools\appdata"
$env:LOCALAPPDATA = Join-Path $RepoRoot ".tools\localappdata"
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = "1"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"
New-Item -ItemType Directory -Force -Path $env:NUGET_PACKAGES, $env:DOTNET_CLI_HOME, $env:APPDATA, $env:LOCALAPPDATA | Out-Null

dotnet restore $ModCsproj --configfile $NugetConfig "-p:Sts2GameDir=$Sts2GameDir" --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed with exit code $LASTEXITCODE" }

dotnet build $ModCsproj -c $Configuration --no-restore "-p:Sts2GameDir=$Sts2GameDir" --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }

$BuiltDll = Join-Path $ModProjectDir "bin\$Configuration\net9.0\SpireTimeMachine.dll"
if (-not (Test-Path $BuiltDll)) { throw "Expected DLL not found: $BuiltDll" }

New-Item -ItemType Directory -Force -Path $DistDir | Out-Null

Write-Host "[2/4] Packaging SpireTimeMachine.pck via portable Godot 4.5.1..." -ForegroundColor Cyan
if (-not (Test-Path $GodotConsoleExe)) { throw "Portable Godot not found at: $GodotConsoleExe" }

$PckOutput = Join-Path $DistDir "SpireTimeMachine.pck"
$ExportTemplatesDir = Join-Path $RepoRoot ".tools\godot\editor_data\export_templates\4.5.1.stable.mono"
if (Test-Path $ExportTemplatesDir) {
    & $GodotConsoleExe --headless --path $ModProjectDir --export-pack "Windows Desktop" $PckOutput
} else {
    & $GodotConsoleExe --headless --path $ModProjectDir --script $PackScript -- $PckOutput
}
if ($LASTEXITCODE -ne 0) { throw "Godot PCK packaging failed with exit code $LASTEXITCODE" }
if (-not (Test-Path $PckOutput)) { throw "Expected PCK not created: $PckOutput" }

Write-Host "[3/4] Staging distribution bundle to $DistDir..." -ForegroundColor Cyan
Copy-Item $BuiltDll (Join-Path $DistDir "SpireTimeMachine.dll") -Force
Copy-Item (Join-Path $ModProjectDir "mod_manifest.json") (Join-Path $DistDir "mod_manifest.json") -Force

if (-not $SkipDeploy) {
    Write-Host "[4/4] Deploying to $DeployDir..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $DeployDir | Out-Null
    Copy-Item (Join-Path $DistDir "SpireTimeMachine.dll") (Join-Path $DeployDir "SpireTimeMachine.dll") -Force
    Copy-Item (Join-Path $DistDir "SpireTimeMachine.pck") (Join-Path $DeployDir "SpireTimeMachine.pck") -Force
    Copy-Item (Join-Path $DistDir "mod_manifest.json") (Join-Path $DeployDir "mod_manifest.json") -Force
    Write-Host "Deployed successfully to: $DeployDir" -ForegroundColor Green
} else {
    Write-Host "[4/4] Deploy skipped (-SkipDeploy). Bundle ready at: $DistDir" -ForegroundColor Yellow
}
