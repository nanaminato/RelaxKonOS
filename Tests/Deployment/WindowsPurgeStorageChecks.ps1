# No installation, service or coordinator. Exercise the actual record writer and
# staging callback in a fresh directory. Only the VHD harness supplies a volume.
[CmdletBinding()]
param(
    [ValidateSet('windowsUser','windowsSystem')][string]$Mode = 'windowsUser',
    [string]$VolumeImage,
    [scriptblock]$Remount,
    [string]$BackingImage,
    [scriptblock]$BackingFailure
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$engine = Join-Path $root 'deployment\bootstrap\Uninstall-RelaxKonOS.ps1'
. (Join-Path $root 'deployment\windows\RelaxKonOSDatabaseRecovery.ps1')
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($engine,[ref]$tokens,[ref]$errors)
$functions = @($ast.FindAll({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and
    $n.Name -in @('Get-FileStamp','Remove-PlatformData') },$false))
if ($errors.Count -or $functions.Count -ne 2) { throw 'Unexpected uninstall engine.' }
foreach ($fn in $functions) { . ([scriptblock]::Create($fn.Extent.Text)) }
$gate = @{ reached = $false }
function Remove-PlatformChildren($Target,$Keep,$SnapshotRecord,$RegistrationHash) {
    if ($Target -ine $DataRoot -or $SnapshotRecord.purgeDatabaseSha256 -cne (Get-FileStamp $snapshot) -or
        $RegistrationHash -cne (Get-FileStamp $statePath)) { throw 'Missing removal binding.' }
    $gate.reached = $true
    throw 'Unexpected destructive step.'
}
$KeepGuardian = $false
$parent = [IO.Path]::GetTempPath()
if ($Mode -eq 'windowsSystem' -and !$VolumeImage) { throw 'System check requires the disposable volume.' }
if ($BackingImage -or $BackingFailure) {
    if (!$VolumeImage -or !$BackingImage -or !$BackingFailure -or
        [IO.Path]::GetDirectoryName($BackingImage) -ine $PSScriptRoot -or
        [IO.Path]::GetFileName($BackingImage) -cnotmatch '^rk-test-[a-f0-9]{32}\.vhdx$') { throw 'Expected backing harness.' }
    $outerDisk = Get-DiskImage -ImagePath $BackingImage | Get-Disk
    $outerVolume = $outerDisk | Get-Partition | Get-Volume
    if (@($outerDisk).Count -ne 1 -or $outerDisk.IsSystem -or $outerDisk.IsBoot -or $outerDisk.Size -ne 512MB -or
        $outerDisk.BusType -ne 'File Backed Virtual' -or @($outerVolume).Count -ne 1 -or
        $outerVolume.FileSystemLabel -cne 'RK-PURGE-TEST' -or $outerVolume.DriveLetter -notmatch '^[D-Z]$') {
        throw 'Unexpected backing volume.'
    }
}
if ($VolumeImage) {
    $imageDirectory = if ($BackingImage) { [string]$outerVolume.DriveLetter + ':\' } else { $PSScriptRoot }
    $expectedSize = if ($BackingImage) { 768MB } else { 160MB }
    if (!$Remount -or [IO.Path]::GetDirectoryName($VolumeImage) -ine $imageDirectory -or
        [IO.Path]::GetFileName($VolumeImage) -cnotmatch '^rk-test-[a-f0-9]{32}\.vhdx$') { throw 'Use the disposable volume harness.' }
    $disk = Get-DiskImage -ImagePath $VolumeImage | Get-Disk
    $volume = $disk | Get-Partition | Get-Volume | Where-Object FileSystemLabel -eq 'RK-PURGE-TEST'
    if (@($disk).Count -ne 1 -or $disk.IsSystem -or $disk.IsBoot -or $disk.Size -ne $expectedSize -or
        $disk.BusType -ne 'File Backed Virtual' -or @($volume).Count -ne 1 -or
        $volume.FileSystem -ne 'NTFS' -or $volume.DriveLetter -notmatch '^[D-Z]$' -or $volume.SizeRemaining -lt 80MB) {
        throw 'Expected a new test VHD.'
    }
    $parent = "$($volume.DriveLetter):\"
}
$DataRoot = Join-Path $parent ('rk-storage-' + [guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $DataRoot) { throw 'Existing fixture.' }
$deployment = Join-Path $DataRoot 'deployment'
$server = Join-Path $DataRoot 'server'
$statePath = Join-Path $DataRoot 'install-state.json'
$snapshot = Join-Path $deployment '.purge-sqlite'
$db = Join-Path $server 'relaxkonos.db'
$wal = "$db-wal"
$InstallRoot = Join-Path $parent 'fixture-program'
$identityPath = Join-Path $deployment 'appsettings.host.json'
$state = @{ installationId=('rki-' + [guid]::NewGuid().ToString('N')); version='1.0' }
$initial = [ordered]@{ mode=$Mode; installationId=$state.installationId; installed=$false
    installRoot=$InstallRoot; dataRoot=$DataRoot; schemaVersion=1; version=$state.version
    networkProfile='local'; listenUrl='http://127.0.0.1:5000'; certificateMode='none'; fileAccess='restricted'
    previousVersion=$null; guardianEnabled=$false; autoStart=$true
    retainedIdentitySha256=$null; purgeDatabaseSha256=$null }
function Assert-Unpublished {
    if ($BackingImage) {
        "INFO $Mode purge gate=$($gate.reached) deploymentEntries=$([IO.Directory]::GetFileSystemEntries($deployment).Length) dbOK=$((Get-FileStamp $db) -ceq $mainHash) walOK=$((Get-FileStamp $wal) -ceq $walHash) recordOK=$((Get-FileStamp $statePath) -ceq $previous)"
    }
    if ($gate.reached -or [IO.Directory]::GetFileSystemEntries($deployment).Length -ne 1 -or
        (Get-FileStamp $identityPath) -cne $initial.retainedIdentitySha256 -or
        (Get-FileStamp $statePath) -cne $previous -or (Get-FileStamp $db) -cne $mainHash -or
        (Get-FileStamp $wal) -cne $walHash) { throw 'Originals or record changed on failure.' }
    if ([IO.Directory]::GetFiles($DataRoot,'*.tmp').Length) { throw 'Unpublished installation record left behind.' }
}
function Assert-StorageError([scriptblock]$Action, [int]$Code) {
    try { & $Action } catch {
        $cause = $_.Exception.GetBaseException()
        if ($cause -is [ComponentModel.Win32Exception]) {
            if ($cause.NativeErrorCode -ne $Code) { throw }
        } elseif ($cause -isnot [IO.IOException] -or ($cause.HResult -band 65535) -ne $Code) { throw }
        return
    }
    throw "Expected storage error $Code."
}
function Invoke-LowSpace([scriptblock]$Action) {
    $drive = [IO.DriveInfo]::new($parent)
    $filler = Join-Path $DataRoot 'capacity.bin'
    if (!$VolumeImage -or $drive.TotalSize -gt 160MB -or $drive.VolumeLabel -cne 'RK-PURGE-TEST') {
        throw 'Only the disposable NTFS volume may be filled.'
    }
    $stream = [IO.File]::Open($filler,'CreateNew','Write','None')
    try {
        $stream.SetLength($drive.AvailableFreeSpace - 2MB)
        $stream.Flush($true)
        $free = $drive.AvailableFreeSpace
        if ($free -lt 1MB -or $free -gt 3MB) { throw 'Unable to constrain test capacity.' }
        Assert-StorageError $Action 112
    } finally {
        $stream.Dispose()
        [IO.File]::Delete($filler)
    }
}
try {
    [void][IO.Directory]::CreateDirectory($server)
    [void][IO.Directory]::CreateDirectory($deployment)
    [IO.File]::WriteAllText($db, 'main' * 65536)
    if ($BackingImage) {
        $chunk = [Text.Encoding]::ASCII.GetBytes('x' * 1MB)
        $output = [IO.File]::Open($wal,'CreateNew','Write','None')
        try {
            for ($i=0; $i -lt 96; $i++) { $output.Write($chunk,0,$chunk.Length) }
            $output.Flush($true)
        } finally { $output.Dispose() }
    } else { [IO.File]::WriteAllText($wal, 'journal' * 1048576) }
    [IO.File]::WriteAllText($identityPath, 'retained fixture')
    $initial.retainedIdentitySha256 = Get-FileStamp $identityPath
    Write-InstallationFile $statePath $initial $Mode
    $previous = Get-FileStamp $statePath
    $mainHash = Get-FileStamp $db
    $walHash = Get-FileStamp $wal
    $state.installationId = 'rki-' + [guid]::NewGuid().ToString('N')
    try { Remove-PlatformData; throw 'Foreign record accepted.' }
    catch { if ($_.Exception.Message -cne 'Invalid retained installation before purge.') { throw } }
    $state.installationId = $initial.installationId
    Assert-Unpublished
    [IO.File]::WriteAllText($identityPath, 'different')
    try { Remove-PlatformData; throw 'Foreign identity accepted.' }
    catch { if ($_.Exception.Message -notlike '*Changed installation file*') { throw } }
    [IO.File]::WriteAllText($identityPath, 'retained fixture')
    Assert-Unpublished
    "PASS $Mode changed installation and substituted retained identity refused before snapshot"
    $lock = [IO.File]::Open($statePath,'Open','Read','Read')
    try { Assert-StorageError { Remove-PlatformData } 32 } finally { $lock.Dispose() }
    Assert-Unpublished
    "PASS $Mode locked record stopped purge, originals intact, no staged files"
    if ($BackingImage) {
        & $BackingFailure 'stage' { Remove-PlatformData }
        & $Remount $volume.DriveLetter
        Assert-Unpublished
        "PASS $Mode remount after backing failure, originals and record intact, no pending snapshot or deletion"
    } elseif ($VolumeImage) {
        Invoke-LowSpace { Remove-PlatformData }
        Assert-Unpublished
        "PASS $Mode NTFS error 112 staging snapshot, original database and WAL retained"
        $oversized = @{ fixture = 'x' * 5MB }
        # The first replacement is already flushed when the second one exhausts the volume.
        Invoke-LowSpace {
            $identity = Write-InstallationFile $identityPath @{ fixture = 'prepared' } $Mode -Stage
            try {
                $unexpected = Write-InstallationFile $statePath $oversized $Mode -Stage -PriorDigest $previous
                $unexpected.Dispose()
            } finally { $identity.Dispose() }
        }
        Assert-Unpublished
        "PASS $Mode NTFS error 112 preparing second record, identity stage discarded and originals retained"
        Invoke-LowSpace { Write-InstallationFile $statePath $oversized $Mode }
        Assert-Unpublished
        "PASS $Mode NTFS error 112 writing record, no partial temp, previous record retained"
    }
    # Allow the real digest callback to complete. The test gate stops immediately
    # before the first removal, without ever loading the uninstall command body.
    try { Remove-PlatformData } catch {
        if (!$gate.reached -or $_.Exception.Message -cne 'Unexpected destructive step.') { throw }
    }
    $saved = Get-FileStamp $statePath
    $record = [IO.File]::ReadAllText($statePath) | ConvertFrom-Json
    if (!$gate.reached -or $record.purgeDatabaseSha256 -cne (Get-FileStamp $snapshot) -or
        [IO.Directory]::GetFiles($DataRoot,'*.tmp').Length) { throw 'Registration retry failed.' }
    "PASS $Mode retry reached purge gate only after matching published snapshot and record"
    if (!$VolumeImage) {
        # Resume at the real recursive cleanup boundary in this private fixture.
        foreach ($fn in $ast.FindAll({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and
                $n.Name -in @('Remove-PlatformChildren','Remove-PlatformEntry') },$false)) {
            . ([scriptblock]::Create($fn.Extent.Text))
        }
        $original = [IO.File]::ReadAllBytes($db)
        $changed = [byte[]]$original.Clone()
        $changed[0] = $changed[0] -bxor 1
        [IO.File]::WriteAllBytes($db, $changed)
        $rejected = $false
        try { Remove-PlatformChildren $DataRoot '' $record $saved }
        catch { $rejected = $_.Exception.GetBaseException() -is [IO.InvalidDataException] }
        if (!$rejected -or ![IO.File]::Exists($db) -or [IO.File]::ReadAllBytes($db)[0] -ne $changed[0] -or
            (Get-FileStamp $wal) -cne $walHash -or (Get-FileStamp $snapshot) -cne $record.purgeDatabaseSha256) {
            throw 'Late database write was not preserved at recursive removal.'
        }
        [IO.File]::WriteAllBytes($db, $original)
        $lock = [IO.File]::Open($wal,'Open','Read','ReadWrite')
        try { Assert-StorageError { Remove-PlatformChildren $DataRoot '' $record $saved } 32 }
        finally { $lock.Dispose() }
        if ((Get-FileStamp $db) -cne $mainHash -or (Get-FileStamp $wal) -cne $walHash) {
            throw 'Sharing failure partially removed originals.'
        }
        foreach ($target in @($identityPath,$statePath,$snapshot)) {
            $bytes = [IO.File]::ReadAllBytes($target)
            try {
                [IO.File]::WriteAllText($target,'replacement')
                try { Remove-PlatformChildren $DataRoot '' $record $saved; throw 'Changed binding accepted.' }
                catch { if ($_.Exception.GetBaseException().Message -cne 'Changed installation file.') { throw } }
            } finally { [IO.File]::WriteAllBytes($target,$bytes) }
        }
        Invoke-StoppedDatabaseRecovery $DataRoot $Mode $record -RemoveWithRegistration $saved
        if ([IO.File]::Exists($db) -or [IO.File]::Exists($wal)) { throw 'Originals not removed.' }
        "PASS $Mode held WAL blocked all removals, identity, record and copy rechecked before handle deletion"
        "PASS $Mode same-length late change rejected at recursive removal without deleting any member"
    }
    if ($BackingImage) {
        # Keep the original extents allocated so recovery must grow the disk image.
        [IO.Directory]::Move($server, (Join-Path $DataRoot 'detached-originals'))
        [void][IO.Directory]::CreateDirectory($server)
        & $BackingFailure 'restore' { Invoke-StoppedDatabaseRecovery $DataRoot $Mode $record }
        & $Remount $volume.DriveLetter
        $mainState = if (![IO.File]::Exists($db)) { 'absent' } elseif ((Get-FileStamp $db) -ceq $mainHash) { 'verified' } else { 'changed' }
        $scratchCount = [IO.Directory]::GetFileSystemEntries($server,'.restore-*').Length
        foreach ($temp in [IO.Directory]::GetFiles($server,'.restore-*')) {
            $digest = Get-FileStamp $temp
            "INFO $Mode remaining length=$([IO.FileInfo]::new($temp).Length) mainMatch=$($digest -ceq $mainHash) walMatch=$($digest -ceq $walHash)"
        }
        "INFO $Mode remount recordOK=$((Get-FileStamp $statePath) -ceq $saved) copyOK=$((Get-FileStamp $snapshot) -ceq $record.purgeDatabaseSha256) db=$mainState walExists=$([IO.File]::Exists($wal)) pending=$scratchCount"
        if ((Get-FileStamp $statePath) -cne $saved -or (Get-FileStamp $snapshot) -cne $record.purgeDatabaseSha256 -or
            [IO.Directory]::GetFileSystemEntries($server).Length -ne 1 -or $mainState -cne 'verified') { throw 'Invalid recovery after backing failure.' }
        "PASS $Mode remount after failed recovery, main hash verified, registered copy intact, no temporary or partial WAL"
    } else {
        [IO.File]::Delete($db)
        [IO.File]::Delete($wal)
    }
    if ($VolumeImage -and !$BackingImage) {
        Invoke-LowSpace { Invoke-StoppedDatabaseRecovery $DataRoot $Mode $record }
        if ((Get-FileStamp $statePath) -cne $saved -or (Get-FileStamp $snapshot) -cne $record.purgeDatabaseSha256 -or
            [IO.Directory]::GetFileSystemEntries($server,'.restore-*').Length -or [IO.File]::Exists($wal) -or
            (Get-FileStamp $db) -cne $mainHash) { throw 'Partial restore did not preserve recovery material.' }
        "PASS $Mode NTFS error 112 restoring WAL, recovered database intact, registered snapshot retained"
        & $Remount $volume.DriveLetter
        if ((Get-FileStamp $statePath) -cne $saved -or (Get-FileStamp $snapshot) -cne $record.purgeDatabaseSha256 -or
            (Get-FileStamp $db) -cne $mainHash -or [IO.Directory]::GetFileSystemEntries($server).Length -ne 1) {
            throw 'Recovered database or retry evidence changed on remount.'
        }
        "PASS $Mode remount preserved original database, record and snapshot hashes before retry"
    }
    Invoke-StoppedDatabaseRecovery $DataRoot $Mode $record
    if ($BackingImage) { & $Remount $volume.DriveLetter }
    if ((Get-FileStamp $db) -cne $mainHash -or (Get-FileStamp $wal) -cne $walHash -or
        (Get-FileStamp $statePath) -cne $saved -or [IO.File]::Exists($snapshot) -or
        [IO.Directory]::GetFileSystemEntries($server).Length -ne 2) { throw 'Restoration retry failed.' }
    "PASS $Mode recovery retry verified both original hashes and consumed snapshot"
} finally {
    if (!$VolumeImage) {
        foreach ($tmp in [IO.Directory]::GetFiles($DataRoot,'*.tmp')) {
            if ([IO.Path]::GetFileName($tmp) -cmatch '^[a-f0-9]{32}\.tmp$') { [IO.File]::Delete($tmp) }
        }
        foreach ($file in @($statePath,$identityPath,$snapshot,$db,$wal)) { if ([IO.File]::Exists($file)) { [IO.File]::Delete($file) } }
        foreach ($dir in @($server,$deployment,$DataRoot)) {
            if ([IO.Directory]::Exists($dir)) { [IO.Directory]::Delete($dir,$false) }
        }
    }
}
