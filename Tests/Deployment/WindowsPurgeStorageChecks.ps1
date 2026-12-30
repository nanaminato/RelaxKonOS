# No installation, service or coordinator. Exercise the actual record writer and
# staging callback in a fresh directory. Only the VHD harness supplies a volume.
[CmdletBinding()]
param(
    [ValidateSet('windowsUser','windowsSystem')][string]$Mode = 'windowsUser',
    [string]$VolumeImage,
    [scriptblock]$Remount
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
function Remove-PlatformChildren { $gate.reached = $true; throw 'Unexpected destructive step.' }
$KeepGuardian = $false
$parent = [IO.Path]::GetTempPath()
if ($Mode -eq 'windowsSystem' -and !$VolumeImage) { throw 'System check requires the disposable volume.' }
if ($VolumeImage) {
    if (!$Remount -or [IO.Path]::GetDirectoryName($VolumeImage) -ine $PSScriptRoot -or
        [IO.Path]::GetFileName($VolumeImage) -cnotmatch '^rk-test-[a-f0-9]{32}\.vhdx$') { throw 'Use the disposable volume harness.' }
    $disk = Get-DiskImage -ImagePath $VolumeImage | Get-Disk
    $volume = $disk | Get-Partition | Get-Volume | Where-Object FileSystemLabel -eq 'RK-PURGE-TEST'
    if (@($disk).Count -ne 1 -or $disk.IsSystem -or $disk.IsBoot -or $disk.Size -ne 160MB -or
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
$initial = [ordered]@{ mode=$Mode; installationId='fixture'; installed=$false
    retainedIdentitySha256=('C'*64); purgeDatabaseSha256=$null }
function Assert-Unpublished {
    if ($gate.reached -or [IO.Directory]::GetFileSystemEntries($deployment).Length -or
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
    [IO.File]::WriteAllText($wal, 'journal' * 1048576)
    Write-InstallationFile $statePath $initial $Mode
    $previous = Get-FileStamp $statePath
    $mainHash = Get-FileStamp $db
    $walHash = Get-FileStamp $wal
    $lock = [IO.File]::Open($statePath,'Open','Read','Read')
    try { Assert-StorageError { Remove-PlatformData } 32 } finally { $lock.Dispose() }
    Assert-Unpublished
    "PASS $Mode locked record stopped purge, originals intact, no staged files"
    if ($VolumeImage) {
        Invoke-LowSpace { Remove-PlatformData }
        Assert-Unpublished
        "PASS $Mode NTFS error 112 staging snapshot, original database and WAL retained"
        $oversized = @{ fixture = 'x' * 5MB }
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
    [IO.File]::Delete($db)
    [IO.File]::Delete($wal)
    if ($VolumeImage) {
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
    if ((Get-FileStamp $db) -cne $mainHash -or (Get-FileStamp $wal) -cne $walHash -or
        (Get-FileStamp $statePath) -cne $saved -or [IO.File]::Exists($snapshot) -or
        [IO.Directory]::GetFileSystemEntries($server).Length -ne 2) { throw 'Restoration retry failed.' }
    "PASS $Mode recovery retry verified both original hashes and consumed snapshot"
} finally {
    if (!$VolumeImage) {
        foreach ($tmp in [IO.Directory]::GetFiles($DataRoot,'*.tmp')) {
            if ([IO.Path]::GetFileName($tmp) -cmatch '^[a-f0-9]{32}\.tmp$') { [IO.File]::Delete($tmp) }
        }
        foreach ($file in @($statePath,$snapshot,$db,$wal)) { [IO.File]::Delete($file) }
        foreach ($dir in @($server,$deployment,$DataRoot)) {
            if ([IO.Directory]::Exists($dir)) { [IO.Directory]::Delete($dir,$false) }
        }
    }
}
