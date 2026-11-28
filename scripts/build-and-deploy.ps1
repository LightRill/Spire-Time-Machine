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

. (Join-Path $PSScriptRoot 'publish-bundle.ps1')

# Keep the build outputs, verification input and publication sources private to this invocation.
# One lock also covers the release ZIP and optional install, so concurrent publishers finish one generation at a time.
$workRoot = [IO.Path]::GetFullPath((Join-Path $RepoRoot '.tools\bundle-builds'))
$overriddenGameDir = $PSBoundParameters.ContainsKey('Sts2GameDir')
Invoke-BundleLock {
    $staging = Join-Path $workRoot ([Guid]::NewGuid().ToString('N'))
    $compiled = Join-Path $staging 'compiled'
    $verifyDir = Join-Path $staging 'verify'
    [void][IO.Directory]::CreateDirectory($compiled)
    [void][IO.Directory]::CreateDirectory($verifyDir)
    try {
        $properties = @("-p:Configuration=$Configuration", "-p:OutDir=$compiled")
        if ($overriddenGameDir) {
            if ([string]::IsNullOrWhiteSpace($Sts2GameDir)) { throw 'Sts2GameDir cannot be empty' }
            $properties += "-p:Sts2GameDir=$Sts2GameDir"
        }
        $evaluated = & dotnet msbuild $ModCsproj @properties -nologo '-getProperty:Version,TargetPath,PortableGodotExe,Sts2ModsDir'
        if ($LASTEXITCODE -ne 0) { throw "MSBuild evaluation failed ($LASTEXITCODE)" }
        $evaluationText = $evaluated -join [Environment]::NewLine
        try { $build = ($evaluationText | ConvertFrom-Json).Properties }
        catch { throw "Invalid MSBuild property output: $evaluationText" }

        $destinations = @($DistDir)
        if (!$SkipDeploy) {
            $deployDir = Join-Path $build.Sts2ModsDir 'SpireTimeMachine'
            $destinations += $deployDir
        }
        foreach ($destination in $destinations) {
            if (Test-Path -LiteralPath (Join-Path $destination '.bundle-tx.json')) { Restore-BundleTransaction $destination }
        }
        $manifestCopy = Join-Path $staging 'mod_manifest.json'
        [IO.File]::Copy($manifestPath, $manifestCopy)
        $manifest = [IO.File]::ReadAllText($manifestCopy) | ConvertFrom-Json
        Assert-BundleVersion $build.Version
        if ($manifest.version -cne $build.Version) { throw "Manifest version $($manifest.version) differs from MSBuild $($build.Version)" }
        if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($build.TargetPath)) -ne $compiled) {
            throw "MSBuild did not select the private bundle output directory: $($build.TargetPath)"
        }
        Write-Host "[1/4] Building $($manifest.id) $($build.Version) ($Configuration)..."
        & dotnet restore $ModCsproj @properties --configfile (Join-Path $RepoRoot 'nuget.config') --nologo
        if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed ($LASTEXITCODE)" }
        & dotnet build $ModCsproj @properties -c $Configuration --no-restore --nologo
        if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
        if (![IO.File]::Exists($build.TargetPath)) { throw "Missing DLL: $($build.TargetPath)" }
        if (![IO.File]::Exists($build.PortableGodotExe)) { throw "Missing Godot: $($build.PortableGodotExe)" }

        $pack = Join-Path $staging 'SpireTimeMachine.pck'
        Write-Host '[2/4] Packing raw mod resources...'
        & $build.PortableGodotExe --headless --path $ModProjectDir --script (Join-Path $PSScriptRoot 'pack-pck.gd') -- $pack
        if ($LASTEXITCODE -ne 0) { throw "PCK packaging failed ($LASTEXITCODE)" }
        Write-Host '[3/4] Verifying staged PCK in an isolated project...'
        & $build.PortableGodotExe --headless --path $verifyDir --script (Join-Path $PSScriptRoot 'verify-pck.gd') -- $pack
        if ($LASTEXITCODE -ne 0) { throw "PCK verification failed ($LASTEXITCODE)" }

        $sources = [ordered]@{
            'SpireTimeMachine.dll' = $build.TargetPath
            'SpireTimeMachine.pck' = $pack
            'mod_manifest.json' = $manifestCopy
        }
        Publish-Bundle -Destination $DistDir -Sources $sources -Version $build.Version
        if ($Configuration -eq 'Release') {
            $archive = Publish-ReleaseArchive -Directory $DistDir -Sources $sources -Version $build.Version
            Write-Host "ZIP_VERIFY_OK $archive"
        }
        if ($SkipDeploy) {
            Write-Host "[4/4] Bundle verified at $DistDir. Deployment skipped."
        } else {
            Publish-Bundle -Destination $deployDir -Sources $sources -Version $build.Version
            Write-Host "[4/4] Deployed to $deployDir"
        }
    } finally {
        $owned = [IO.Path]::GetFullPath($staging)
        if ([IO.Path]::GetDirectoryName($owned) -ne $workRoot -or [IO.Path]::GetFileName($owned) -cnotmatch '\A[0-9a-f]{32}\z') {
            throw "Unexpected temporary build directory: $owned"
        }
        Assert-BundlePath $owned
        Remove-Item -LiteralPath $owned -Recurse -Force
    }
}
