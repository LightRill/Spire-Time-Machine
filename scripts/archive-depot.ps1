param(
    [string]$DepotDir = "D:\Steam\steamapps\content\app_2868840\depot_2868841",
    [string]$ArchiveRoot = (Join-Path $PSScriptRoot "..\.tools\archive"),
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

function Assert-NormalPath([string]$Path) {
    $part = [IO.Path]::GetFullPath($Path)
    while ($part) {
        if (Test-Path -LiteralPath $part) {
            if ((Get-Item -Force -LiteralPath $part).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Refusing to change a linked path: $part"
            }
        }
        $part = [IO.Path]::GetDirectoryName($part)
    }
}

function Remove-ChildTree([string]$Parent, [string]$Path) {
    Assert-NormalPath $Path
    $absolute = [IO.Path]::GetFullPath($Path)
    if ([IO.Path]::GetDirectoryName($absolute) -ine $Parent) { throw "Unexpected cleanup path: $Path" }
    if (Test-Path -LiteralPath $absolute) {
        # Windows PowerShell 5.1 can traverse junctions during recursive removal.
        $pending = [Collections.Generic.Stack[string]]::new()
        $pending.Push($absolute)
        while ($pending.Count -gt 0) {
            foreach ($child in (Get-ChildItem -LiteralPath $pending.Pop() -Force)) {
                if ($child.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                    throw "Refusing to remove linked content: $($child.FullName)"
                }
                if ($child.PSIsContainer) { $pending.Push($child.FullName) }
            }
        }
        Remove-Item -LiteralPath $absolute -Recurse -Force
    }
}

$DepotDir = (Get-Item -LiteralPath $DepotDir).FullName.TrimEnd('\')
$ArchiveRoot = [IO.Path]::GetFullPath($ArchiveRoot).TrimEnd('\')
$downloadRoot = [IO.Path]::GetFullPath((Join-Path $toolsDir "depotdownloader"))
if ($DepotDir -ieq $ArchiveRoot -or $DepotDir.StartsWith($ArchiveRoot + '\', [StringComparison]::OrdinalIgnoreCase) -or
    $ArchiveRoot.StartsWith($DepotDir + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw "Archive and depot directories must be separate"
}
if ($CleanDepot) {
    Assert-NormalPath $DepotDir
    $marker = Join-Path $DepotDir ".stm-temporary-depot"
    if ([IO.Path]::GetDirectoryName($DepotDir) -ine $downloadRoot -or
        [IO.Path]::GetFileName($DepotDir) -cnotmatch '^staging-[a-f0-9]{32}$' -or
        -not [IO.File]::Exists($marker) -or [IO.File]::ReadAllText($marker).Trim() -ine $DepotDir) {
        throw "CleanDepot requires a temporary directory created by pull-beta-version.ps1"
    }
}
$releaseInfoPath = Join-Path $DepotDir "release_info.json"
$dataDir = Join-Path $DepotDir "data_sts2_windows_x86_64"
$dllSrc = Join-Path $dataDir "sts2.dll"
$pckSrc = Join-Path $DepotDir "SlayTheSpire2.pck"
foreach ($source in @($releaseInfoPath,$dllSrc,$pckSrc)) {
    if (-not [IO.File]::Exists($source) -or (Get-Item -LiteralPath $source).Length -le 0) { throw "Missing or empty: $source" }
}
$info = [IO.File]::ReadAllText($releaseInfoPath) | ConvertFrom-Json
# Steam includes one lowercase v in release_info; validate the numeric component before composing paths.
$version = ([string]$info.version) -creplace '^v',''
if ($version -cnotmatch '\A[0-9]+\.[0-9]+\.[0-9]+\z') { throw "Invalid version in release_info.json" }
$version = "v$version"

Assert-NormalPath $ArchiveRoot
[IO.Directory]::CreateDirectory($ArchiveRoot) | Out-Null
$destination = Join-Path $ArchiveRoot $version
Assert-NormalPath $destination
$token = [Guid]::NewGuid().ToString("N")
$stage = Join-Path $ArchiveRoot ".stage-$token"
$previous = Join-Path $ArchiveRoot ".previous-$token"
[IO.Directory]::CreateDirectory($stage) | Out-Null
try {
    [IO.File]::Copy($releaseInfoPath, (Join-Path $stage "release_info.json"))
    [IO.File]::Copy($dllSrc, (Join-Path $stage "sts2.dll"))
    $decompiled = Join-Path $stage "decompiled"
    [IO.Directory]::CreateDirectory($decompiled) | Out-Null
    & (Join-Path $toolsDir "ilspycmd\ilspycmd.cmd") -p -r $dataDir -o $decompiled (Join-Path $stage "sts2.dll")
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $decompiled "sts2.csproj") -PathType Leaf)) {
        throw "Decompilation failed for $version"
    }
    $pack = Join-Path $stage "SlayTheSpire2.pck"
    [IO.File]::Copy($pckSrc, $pack)
    & python (Join-Path $PSScriptRoot "extract-pck-loc.py") $pack $stage
    if ($LASTEXITCODE -ne 0) { throw "Localization extraction failed for $version" }
    foreach ($lang in @("zhs","eng")) {
        $cards = Join-Path $stage "localization\$lang\cards.json"
        if (-not [IO.File]::Exists($cards)) { throw "Missing localization: $cards" }
        $null = [IO.File]::ReadAllText($cards) | ConvertFrom-Json
    }
    $mutex = [Threading.Mutex]::new($false, "Local\SpireTimeMachine-ArchivePublish")
    $locked = $false
    try {
        try { $locked = $mutex.WaitOne() }
        catch [Threading.AbandonedMutexException] { $locked = $true }
        if ([IO.Directory]::Exists($destination)) { [IO.Directory]::Move($destination,$previous) }
        try { [IO.Directory]::Move($stage,$destination) }
        catch {
            if ([IO.Directory]::Exists($previous)) { [IO.Directory]::Move($previous,$destination) }
            throw
        }
    } finally {
        if ($locked) { $mutex.ReleaseMutex() }
        $mutex.Dispose()
    }
    if ([IO.Directory]::Exists($previous)) { Remove-ChildTree $ArchiveRoot $previous }
} finally {
    if ([IO.Directory]::Exists($stage)) { Remove-ChildTree $ArchiveRoot $stage }
}
if ($CleanDepot) { Remove-ChildTree $downloadRoot $DepotDir }
elseif ($MovePck) { [IO.File]::Delete($pckSrc) }
Write-Host "ARCHIVE_OK version=$version commit=$($info.commit) date=$($info.date) path=$destination"
