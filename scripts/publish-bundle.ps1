# Windows PowerShell 5.1. File.Replace commits one file; the journal and receipt describe the bundle.
$BundleFileNames = @('SpireTimeMachine.dll', 'SpireTimeMachine.pck', 'mod_manifest.json')

function Invoke-BundleLock([scriptblock]$Action) {
    $mutex = [Threading.Mutex]::new($false, 'Local\SpireTimeMachine-BundlePublish')
    $locked = $false
    try {
        try { $locked = $mutex.WaitOne() }
        catch [Threading.AbandonedMutexException] { $locked = $true }
        & $Action
    } finally {
        if ($locked) { $mutex.ReleaseMutex() }
        $mutex.Dispose()
    }
}

function Assert-BundlePath([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
    if ($null -ne $item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Refusing a linked bundle path: $Path"
    }
}

function Get-BundleHash([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-', '') }
    finally { $stream.Dispose(); $algorithm.Dispose() }
}

function Assert-BundleVersion([string]$Version) {
    if ($Version -cnotmatch '\A[0-9]+(?:\.[0-9]+){1,3}(?:-[A-Za-z0-9][A-Za-z0-9.-]*)?(?:\+[A-Za-z0-9][A-Za-z0-9.-]*)?\z') {
        throw "Invalid release version: $Version"
    }
}

function Assert-BundleKeys($Object, [string[]]$Expected) {
    if ($Object -is [Collections.IDictionary]) { $keys = @($Object.Keys) }
    else { $keys = @($Object.PSObject.Properties.Name) }
    if ($keys.Count -ne $Expected.Count -or @($keys | Where-Object { $Expected -cnotcontains $_ }).Count -gt 0) {
        throw "Unexpected bundle fields; expected $($Expected -join ', ')"
    }
}

function Read-BundleRecord([string]$Path, [string]$State) {
    Assert-BundlePath $Path
    $record = [IO.File]::ReadAllText($Path) | ConvertFrom-Json -ErrorAction Stop
    Assert-BundleKeys $record @('schema','generation','version','state','sha256')
    Assert-BundleKeys $record.sha256 $BundleFileNames
    if ($record.schema -ne 1 -or $record.state -cne $State -or $record.generation -cnotmatch '\A[0-9a-f]{32}\z') {
        throw "Invalid $State bundle record: $Path"
    }
    Assert-BundleVersion $record.version
    foreach ($name in $BundleFileNames) {
        if ($record.sha256.$name -notmatch '\A[0-9a-fA-F]{64}\z') { throw "Invalid bundle digest for $name" }
    }
    return $record
}

function Set-AtomicBundleFile([string]$Prepared, [string]$Target) {
    Assert-BundlePath $Target
    if ([IO.File]::Exists($Target)) {
        [IO.File]::Replace($Prepared, $Target, [Management.Automation.Language.NullString]::Value)
    } else { [IO.File]::Move($Prepared, $Target) }
}

function Write-AtomicBundleRecord([string]$Temporary, [string]$Target, $Record) {
    Assert-BundlePath $Temporary
    $json = $Record | ConvertTo-Json -Depth 4
    [IO.File]::WriteAllText($Temporary, $json, [Text.UTF8Encoding]::new($false))
    Set-AtomicBundleFile $Temporary $Target
}

function Test-BundleFiles([string]$Directory, $Hashes) {
    foreach ($name in $BundleFileNames) {
        $path = Join-Path $Directory $name
        Assert-BundlePath $path
        if (![IO.File]::Exists($path) -or (Get-BundleHash $path) -ne $Hashes.$name) { return $false }
    }
    return $true
}

function Remove-BundleSnapshot([string]$Snapshot) {
    Assert-BundlePath $Snapshot
    if (![IO.Directory]::Exists($Snapshot)) { return }
    foreach ($name in $BundleFileNames + @('install.tmp','record.tmp','.stm-owner')) {
        $file = Join-Path $Snapshot $name
        Assert-BundlePath $file
        [IO.File]::Delete($file)
    }
    # Never remove any unrelated files a user has put in the destination.
    if ([IO.Directory]::GetFileSystemEntries($Snapshot).Length -eq 0) { [IO.Directory]::Delete($Snapshot) }
}

function Clear-AbandonedBundleSnapshots([string]$Destination) {
    # Called under the mutex, after replaying any published journal. Before the journal exists,
    # these directories contain only preparation work and no active files have been replaced.
    foreach ($dir in [IO.Directory]::GetDirectories($Destination, '.stm-bundle-*')) {
        $leaf = [IO.Path]::GetFileName($dir)
        if ($leaf -cnotmatch '\A\.stm-bundle-([a-f0-9]{32})\z' -or
            ([IO.File]::GetAttributes($dir) -band [IO.FileAttributes]::ReparsePoint)) { continue }
        $owner = "SpireTimeMachine/bundle-v1/$($Matches[1])"
        $children = [IO.Directory]::GetFileSystemEntries($dir)
        if ($children.Length -eq 0) {
            # A process may stop between CreateDirectory and creating the ownership marker.
            [IO.Directory]::Delete($dir)
            continue
        }
        $marker = Join-Path $dir '.stm-owner'
        if (![IO.File]::Exists($marker) -or ([IO.File]::GetAttributes($marker) -band [IO.FileAttributes]::ReparsePoint)) { continue }
        $value = [IO.File]::ReadAllText($marker)
        if ($value -ceq $owner -or ($children.Length -eq 1 -and $owner.StartsWith($value, [StringComparison]::Ordinal))) {
            Remove-BundleSnapshot $dir
        }
    }
}

function Complete-BundleTransaction([string]$Destination) {
    $journal = Join-Path $Destination '.bundle-tx.json'
    $receipt = Join-Path $Destination 'bundle_receipt.json'
    $pending = Read-BundleRecord $journal 'pending'
    $snapshot = Join-Path $Destination ('.stm-bundle-' + $pending.generation)
    Assert-BundlePath $snapshot
    Assert-BundlePath $receipt
    $committed = $false
    if ([IO.File]::Exists($receipt)) {
        $last = Read-BundleRecord $receipt 'committed'
        $committed = $last.generation -ceq $pending.generation -and $last.version -ceq $pending.version -and
            @($BundleFileNames | Where-Object { $last.sha256.$_ -ne $pending.sha256.$_ }).Count -eq 0 -and
            (Test-BundleFiles $Destination $pending.sha256)
    }
    if (!$committed) {
        # Validate all three recoverable source files before changing any live file.
        if (!(Test-BundleFiles $snapshot $pending.sha256)) { throw "Incomplete or changed bundle recovery snapshot: $snapshot" }
        $temporary = Join-Path $snapshot 'install.tmp'
        Assert-BundlePath $temporary
        foreach ($name in $BundleFileNames) {
            $target = Join-Path $Destination $name
            Assert-BundlePath $target
            if ([IO.File]::Exists($target) -and (Get-BundleHash $target) -eq $pending.sha256.$name) { continue }
            [IO.File]::Copy((Join-Path $snapshot $name), $temporary, $true)
            Set-AtomicBundleFile $temporary $target
        }
        if (!(Test-BundleFiles $Destination $pending.sha256)) { throw "Published bundle failed hash verification: $Destination" }
        $pending.state = 'committed'
        Write-AtomicBundleRecord (Join-Path $snapshot 'record.tmp') $receipt $pending
    }
    # If the process stops during cleanup, the receipt and live hashes let a later run finish it.
    Remove-BundleSnapshot $snapshot
    [IO.File]::Delete($journal)
}

function Restore-BundleTransaction([string]$Destination) {
    Invoke-BundleLock {
        Assert-BundlePath $Destination
        $journal = Join-Path $Destination '.bundle-tx.json'
        $receipt = Join-Path $Destination 'bundle_receipt.json'
        Assert-BundlePath $journal
        Assert-BundlePath $receipt
        if ([IO.File]::Exists($journal)) { Complete-BundleTransaction $Destination }
        elseif ([IO.File]::Exists($receipt)) {
            $last = Read-BundleRecord $receipt 'committed'
            if (!(Test-BundleFiles $Destination $last.sha256)) { throw "Live files differ from the committed bundle receipt: $Destination" }
        }
        if ([IO.Directory]::Exists($Destination)) { Clear-AbandonedBundleSnapshots $Destination }
    }
}

function Publish-Bundle([string]$Destination, [Collections.IDictionary]$Sources, [string]$Version) {
    Assert-BundleVersion $Version
    Assert-BundleKeys $Sources $BundleFileNames
    Invoke-BundleLock {
        Assert-BundlePath $Destination
        [void][IO.Directory]::CreateDirectory($Destination)
        $journal = Join-Path $Destination '.bundle-tx.json'
        $receipt = Join-Path $Destination 'bundle_receipt.json'
        Assert-BundlePath $journal
        Assert-BundlePath $receipt
        if ([IO.File]::Exists($journal)) { Complete-BundleTransaction $Destination }
        Clear-AbandonedBundleSnapshots $Destination
        $hashes = [ordered]@{}
        foreach ($name in $BundleFileNames) { $hashes[$name] = Get-BundleHash $Sources[$name] }
        $manifest = [IO.File]::ReadAllText($Sources['mod_manifest.json']) | ConvertFrom-Json -ErrorAction Stop
        if ($manifest.version -cne $Version) { throw "Bundle manifest version differs from $Version" }
        if ([IO.File]::Exists($receipt)) {
            $last = Read-BundleRecord $receipt 'committed'
            if ($last.version -ceq $Version -and @($BundleFileNames | Where-Object { $last.sha256.$_ -ne $hashes[$_] }).Count -eq 0 -and
                (Test-BundleFiles $Destination $hashes)) { return }
        }
        $generation = [Guid]::NewGuid().ToString('N')
        $snapshot = Join-Path $Destination ('.stm-bundle-' + $generation)
        if (Test-Path -LiteralPath $snapshot) { throw "Transaction directory already exists: $snapshot" }
        [void][IO.Directory]::CreateDirectory($snapshot)
        try {
            [IO.File]::WriteAllText((Join-Path $snapshot '.stm-owner'), "SpireTimeMachine/bundle-v1/$generation")
            foreach ($name in $BundleFileNames) { [IO.File]::Copy($Sources[$name], (Join-Path $snapshot $name)) }
            if (!(Test-BundleFiles $snapshot $hashes)) { throw 'Source bundle changed while copying' }
            $record = [ordered]@{ schema = 1; generation = $generation; version = $Version; state = 'pending'; sha256 = $hashes }
            Write-AtomicBundleRecord (Join-Path $snapshot 'record.tmp') $journal $record
        } catch {
            if (![IO.File]::Exists($journal)) { Remove-BundleSnapshot $snapshot }
            throw
        }
        Complete-BundleTransaction $Destination
    }
}

function Assert-ReleaseArchive([string]$Path, [Collections.IDictionary]$Hashes) {
    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        if ($zip.Entries.Count -ne $BundleFileNames.Count) { throw "Unexpected number of ZIP entries: $Path" }
        $algorithm = [Security.Cryptography.SHA256]::Create()
        try {
            foreach ($name in $BundleFileNames) {
                $entry = $zip.GetEntry("SpireTimeMachine/$name")
                if ($null -eq $entry) { throw "Missing ZIP entry: $name" }
                $stream = $entry.Open()
                try { $actual = [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-', '') }
                finally { $stream.Dispose() }
                if ($actual -ne $Hashes[$name]) { throw "ZIP hash mismatch: $name" }
            }
        } finally { $algorithm.Dispose() }
    } finally { $zip.Dispose() }
}

function Publish-ReleaseArchive([string]$Directory, [Collections.IDictionary]$Sources, [string]$Version) {
    Assert-BundleVersion $Version
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $hashes = [ordered]@{}
    foreach ($name in $BundleFileNames) { $hashes[$name] = Get-BundleHash $Sources[$name] }
    if (!(Test-BundleFiles $Directory $hashes)) { throw "Distribution differs from the verified release snapshot" }
    $parent = [IO.Path]::GetDirectoryName($Directory)
    $target = Join-Path $parent "SpireTimeMachine-v$Version.zip"
    Assert-BundlePath $target
    if ([IO.File]::Exists($target)) {
        try { Assert-ReleaseArchive $target $hashes; return $target }
        catch { Write-Verbose "Replacing an archive that differs from the verified release snapshot: $target" }
    }
    $temp = Join-Path $parent ('.stm-release-' + [Guid]::NewGuid().ToString('N') + '.tmp')
    try {
        $zip = [IO.Compression.ZipFile]::Open($temp, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($name in $BundleFileNames) {
                $entry = $zip.CreateEntry("SpireTimeMachine/$name", [IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
                $inputFile = [IO.File]::OpenRead($Sources[$name])
                try {
                    $output = $entry.Open()
                    try { $inputFile.CopyTo($output) } finally { $output.Dispose() }
                } finally { $inputFile.Dispose() }
            }
        } finally { $zip.Dispose() }
        Assert-ReleaseArchive $temp $hashes
        Set-AtomicBundleFile $temp $target
        Assert-ReleaseArchive $target $hashes
        return $target
    } finally { [IO.File]::Delete($temp) }
}
