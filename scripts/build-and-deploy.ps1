param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$Sts2GameDir,
    [switch]$SkipDeploy
)

$ErrorActionPreference = "Stop"
$RepoRoot = (Get-Item -LiteralPath (Join-Path $PSScriptRoot "..")).FullName
$ModProjectDir = Join-Path $RepoRoot "src\SpireTimeMachine"
$ModCsproj = Join-Path $ModProjectDir "SpireTimeMachine.csproj"
$DistDir = Join-Path $RepoRoot "dist\SpireTimeMachine"
$manifestPath = Join-Path $ModProjectDir "mod_manifest.json"

$env:NUGET_PACKAGES = Join-Path $RepoRoot ".tools\nuget-cache"
$env:DOTNET_CLI_HOME = Join-Path $RepoRoot ".tools\dotnet-home"
$env:APPDATA = Join-Path $RepoRoot ".tools\appdata"
$env:LOCALAPPDATA = Join-Path $RepoRoot ".tools\localappdata"
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = "1"
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = "false"
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = "false"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"
New-Item -ItemType Directory -Force -Path $env:NUGET_PACKAGES, $env:DOTNET_CLI_HOME, $env:APPDATA, $env:LOCALAPPDATA | Out-Null

$properties = @("-p:Configuration=$Configuration")
if ($PSBoundParameters.ContainsKey("Sts2GameDir")) {
    if ([string]::IsNullOrWhiteSpace($Sts2GameDir)) { throw "Sts2GameDir cannot be empty" }
    $properties += "-p:Sts2GameDir=$Sts2GameDir"
}
$evaluated = & dotnet msbuild $ModCsproj @properties -nologo "-getProperty:Version,TargetPath,PortableGodotExe,Sts2ModsDir"
if ($LASTEXITCODE -ne 0) { throw "MSBuild evaluation failed ($LASTEXITCODE)" }
$evaluationText = $evaluated -join [Environment]::NewLine
try { $build = ($evaluationText | ConvertFrom-Json).Properties }
catch { throw "Invalid MSBuild property output: $evaluationText" }
$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($manifest.version -cne $build.Version) { throw "Manifest version $($manifest.version) differs from MSBuild $($build.Version)" }

Write-Host "[1/4] Building $($manifest.id) $($build.Version) ($Configuration)..."
& dotnet restore $ModCsproj @properties --configfile (Join-Path $RepoRoot "nuget.config") --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed ($LASTEXITCODE)" }
& dotnet build $ModCsproj @properties -c $Configuration --no-restore --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
if (-not (Test-Path -LiteralPath $build.TargetPath -PathType Leaf)) { throw "Missing DLL: $($build.TargetPath)" }
if (-not (Test-Path -LiteralPath $build.PortableGodotExe -PathType Leaf)) { throw "Missing Godot: $($build.PortableGodotExe)" }

# Stage files on the target volume. Never expose a partially copied DLL, manifest or PCK.
function Publish-Bundle([string]$Destination, [System.Collections.IDictionary]$Sources) {
    $mutex = [Threading.Mutex]::new($false, "Local\SpireTimeMachine-BundlePublish")
    $locked = $false
    try {
        try { $locked = $mutex.WaitOne() }
        catch [Threading.AbandonedMutexException] { $locked = $true }
        Write-Bundle $Destination $Sources
    } finally {
        if ($locked) { $mutex.ReleaseMutex() }
        $mutex.Dispose()
    }
}

function Write-Bundle([string]$Destination, [System.Collections.IDictionary]$Sources) {
    [IO.Directory]::CreateDirectory($Destination) | Out-Null
    $token = [Guid]::NewGuid().ToString("N")
    $installed = [Collections.Generic.List[string]]::new()
    $staged = @{}
    $backups = @{}
    $committed = $false
    try {
        foreach ($name in $Sources.Keys) {
            $temp = Join-Path $Destination ".$name.$token.tmp"
            $staged[$name] = $temp
            [IO.File]::Copy($Sources[$name], $temp)
        }
        foreach ($name in $Sources.Keys) {
            $target = Join-Path $Destination $name
            if ([IO.File]::Exists($target)) {
                $backup = Join-Path $Destination ".$name.$token.bak"
                [IO.File]::Replace($staged[$name], $target, $backup)
                $backups[$name] = $backup
            } else {
                [IO.File]::Move($staged[$name], $target)
            }
            $installed.Add($name)
        }
        $committed = $true
    } finally {
        if (-not $committed) {
            $installed.Reverse()
            foreach ($name in $installed) {
                $target = Join-Path $Destination $name
                if ($backups.ContainsKey($name)) {
                    [IO.File]::Replace($backups[$name], $target, $staged[$name])
                } else {
                    [IO.File]::Delete($target)
                }
            }
        }
        foreach ($temp in $staged.Values) { [IO.File]::Delete($temp) }
        if ($committed) {
            foreach ($backup in $backups.Values) { [IO.File]::Delete($backup) }
        }
    }
}

[IO.Directory]::CreateDirectory($DistDir) | Out-Null
$staging = Join-Path $DistDir (".pack-" + [Guid]::NewGuid().ToString("N"))
[IO.Directory]::CreateDirectory($staging) | Out-Null
$pack = Join-Path $staging "SpireTimeMachine.pck.tmp"
try {
    Write-Host "[2/4] Packing raw mod resources..."
    & $build.PortableGodotExe --headless --path $ModProjectDir --script (Join-Path $PSScriptRoot "pack-pck.gd") -- $pack
    if ($LASTEXITCODE -ne 0) { throw "PCK packaging failed ($LASTEXITCODE)" }
    Write-Host "[3/4] Verifying staged PCK in an isolated project..."
    & $build.PortableGodotExe --headless --path $staging --script (Join-Path $PSScriptRoot "verify-pck.gd") -- $pack
    if ($LASTEXITCODE -ne 0) { throw "PCK verification failed ($LASTEXITCODE)" }
    $sources = [ordered]@{
        "SpireTimeMachine.pck" = $pack
        "SpireTimeMachine.dll" = $build.TargetPath
        "mod_manifest.json" = $manifestPath
    }
    Publish-Bundle $DistDir $sources
    if ($SkipDeploy) {
        Write-Host "[4/4] Bundle verified at $DistDir. Deployment skipped."
    } else {
        $deployDir = Join-Path $build.Sts2ModsDir "SpireTimeMachine"
        Publish-Bundle $deployDir $sources
        Write-Host "[4/4] Deployed to $deployDir"
    }
} finally {
    [IO.File]::Delete($pack)
    [IO.Directory]::Delete($staging)
}
