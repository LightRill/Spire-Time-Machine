param([string]$BundleDir, [switch]$WithSteamSpine)
$ErrorActionPreference = 'Stop'
$repo = (Get-Item -LiteralPath (Join-Path $PSScriptRoot '..')).FullName
$fixture = Join-Path $repo 'tests\SpireTimeMachine.GodotTests'
$work = Join-Path $repo '.tools\native-tests'
if ($WithSteamSpine) { $work = Join-Path $repo '.tools\native-tests-spine' }
$env:APPDATA = Join-Path $work 'appdata'
$env:LOCALAPPDATA = Join-Path $work 'localappdata'
$env:NUGET_PACKAGES = Join-Path $repo '.tools\nuget-cache'
$env:DOTNET_CLI_HOME = Join-Path $repo '.tools\dotnet-home'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
if (-not $BundleDir) { $BundleDir = Join-Path $repo 'dist\SpireTimeMachine' }
$bundle = Get-Item -LiteralPath $BundleDir
if (-not $bundle.PSIsContainer) { throw "BundleDir must be a directory: $BundleDir" }
$env:STM_TEST_BUNDLE = $bundle.FullName
foreach ($name in 'SpireTimeMachine.dll','SpireTimeMachine.pck','mod_manifest.json') {
    if (-not (Test-Path -LiteralPath (Join-Path $bundle.FullName $name) -PathType Leaf)) {
        throw "Missing $name in bundle $($bundle.FullName)"
    }
}
Write-Host "Native acceptance bundle: $($bundle.FullName)"
[void][IO.Directory]::CreateDirectory($env:APPDATA)
[void][IO.Directory]::CreateDirectory($env:LOCALAPPDATA)
$modProject = Join-Path $repo 'src\SpireTimeMachine\SpireTimeMachine.csproj'
$paths = & dotnet msbuild $modProject -nologo '-getProperty:Sts2GameDir,PortableGodotExe'
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$paths = ($paths -join [Environment]::NewLine | ConvertFrom-Json).Properties
$env:STM_TEST_GAME = $paths.Sts2GameDir
$env:STM_TEST_SPINE = if ($WithSteamSpine) { '1' } else { '0' }
$fixtureProject = Join-Path $fixture 'SpireTimeMachine.GodotTests.csproj'
& dotnet build $fixtureProject -c Debug -warnaserror --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$targetDir = & dotnet msbuild $fixtureProject -nologo '-p:Configuration=Debug' '-getProperty:TargetDir'
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$env:STM_TEST_SHADOW_DLL = Join-Path $targetDir.Trim() 'SpireTimeMachine.dll'

# Standalone Godot loads the newest CLR it finds. Restrict this test process to the game's .NET 9 major.
$dotnet = (Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source
$installation = Split-Path -Parent $dotnet
$runtime = Join-Path $work 'clr9'
[void][IO.Directory]::CreateDirectory($runtime)
Copy-Item -LiteralPath $dotnet -Destination (Join-Path $runtime 'dotnet.exe') -Force
foreach ($component in 'host\fxr','shared\Microsoft.NETCore.App') {
    $version = Get-ChildItem -Directory -LiteralPath (Join-Path $installation $component) |
        Where-Object { $_.Name -match '^9\.\d+\.\d+$' } | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (-not $version) { throw "No .NET 9 $component under $installation" }
    $target = Join-Path (Join-Path $runtime $component) $version.Name
    if (-not (Test-Path -LiteralPath (Join-Path $target '.copied'))) {
        [void][IO.Directory]::CreateDirectory($target)
        Get-ChildItem -LiteralPath $version.FullName | Copy-Item -Destination $target -Recurse -Force
        [IO.File]::WriteAllText((Join-Path $target '.copied'), $version.Name)
    }
}
$env:DOTNET_ROOT = $runtime
$env:DOTNET_ROOT_X64 = $runtime
$env:PATH = $runtime + ';' + $env:PATH
$log = Join-Path $work 'engine.log'
[IO.File]::WriteAllText($log, '')
& $paths.PortableGodotExe --headless --path $fixture --log-file $log --quit-after 3600
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if (!(Select-String -LiteralPath $log -Pattern '^STM_NATIVE_OK$' -Quiet)) { throw "Native tests did not finish: $log" }
if (Select-String -LiteralPath $log -Pattern '^ERROR:|^SCRIPT ERROR:' -Quiet) { throw "Godot reported an error: $log" }
