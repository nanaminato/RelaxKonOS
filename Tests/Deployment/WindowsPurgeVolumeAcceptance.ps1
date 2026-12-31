# Run only in an isolated Windows VM. No input disk or drive letter is accepted.
# Every disk is a new, file-backed RAW test disk. No existing volumes are selected.
#Requires -RunAsAdministrator
[CmdletBinding()]
param([switch]$ConfirmDisposableVolume, [switch]$ExerciseBackingStore)
$ErrorActionPreference = 'Stop'
if (!$ConfirmDisposableVolume) { throw 'Requires -ConfirmDisposableVolume on an isolated VM.' }
$folder = [IO.Path]::GetFullPath($PSScriptRoot)
if ($folder -cnotmatch '^[A-Za-z]:\\[A-Za-z0-9_. \\-]+$' -or
    [IO.DriveInfo]::new($folder.Substring(0,3)).AvailableFreeSpace -lt 1GB) { throw 'Unsafe scratch path or insufficient space.' }
$cursor = [IO.DirectoryInfo]::new($folder)
while ($cursor) {
    if ($cursor.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked directory.' }
    $cursor = $cursor.Parent
}
$check = Join-Path $folder 'WindowsPurgeStorageChecks.ps1'
if (![IO.File]::Exists($check)) { throw 'Missing storage checks.' }
function Get-TestPartition($TestDisk) {
    $image = Get-DiskImage -ImagePath $TestDisk.File
    $disk = $image | Get-Disk
    if (!$image.Attached -or $image.ImagePath -ine $TestDisk.File -or @($disk).Count -ne 1 -or
        $disk.IsSystem -or $disk.IsBoot -or $disk.BusType -ne 'File Backed Virtual' -or
        $disk.Size -ne $TestDisk.Size -or !$TestDisk.Id -or $disk.UniqueId -cne $TestDisk.Id) {
        throw 'Unexpected disk identity.'
    }
    $partition = $disk | Get-Partition
    if (@($partition).Count -ne 1 -or $partition.DiskNumber -ne $disk.Number -or
        ($partition | Get-Volume).FileSystemLabel -cne 'RK-PURGE-TEST') { throw 'Unexpected partition.' }
    return $partition
}
function Mount-TestDiskAgain($TestDisk, [char]$Letter) {
    if ($Letter -ne $TestDisk.Letter) { throw 'Unexpected letter before remount.' }
    # An allocation failure can leave NTFS unavailable. Detach only our original
    # image by path, then check its disk ID, partition, label and letter on return.
    $image = Get-DiskImage -ImagePath $TestDisk.File
    if ($image.ImagePath -ine $TestDisk.File) { throw 'Unexpected image before remount.' }
    if ($image.Attached) { Dismount-DiskImage -ImagePath $TestDisk.File | Out-Null }
    if ((Get-DiskImage -ImagePath $TestDisk.File).Attached) { throw 'Detach failed.' }
    Mount-DiskImage -ImagePath $TestDisk.File -StorageType VHDX -NoDriveLetter | Out-Null
    $part = Get-TestPartition $TestDisk
    if (!$part.DriveLetter -or [int]$part.DriveLetter -eq 0) {
        $part | Add-PartitionAccessPath -AccessPath ([string]$Letter + ':\')
    }
    if ((Get-TestPartition $TestDisk).DriveLetter -ne $Letter) { throw 'Drive letter changed.' }
}
function Invoke-TestDisk([ValidateSet(160,512,768)][int]$MiB, [scriptblock]$Action, $ParentDisk) {
    $location = $folder
    if ($MiB -eq 768) {
        if (!$ParentDisk -or $ParentDisk.Size -ne 512MB -or (Get-TestPartition $ParentDisk).DriveLetter -ne $ParentDisk.Letter) {
            throw 'Expected dedicated backing volume.'
        }
        $location = [string]$ParentDisk.Letter + ':\'
    }
    $size = $MiB * 1MB
    $name = 'rk-test-' + [guid]::NewGuid().ToString('N')
    $file = Join-Path $location "$name.vhdx"
    $instruction = Join-Path $folder "$name.txt"
    if ((Test-Path -LiteralPath $file) -or (Test-Path -LiteralPath $instruction)) { throw 'Existing scratch file.' }
    $created = $false
    $writer = $null
    try {
        $writer = [IO.File]::Open($instruction,'CreateNew','Write','None')
        try {
            $line = [Text.Encoding]::ASCII.GetBytes(('create vdisk file="{0}" maximum={1} type=expandable' -f $file,$MiB) + [Environment]::NewLine)
            $writer.Write($line,0,$line.Length)
        } finally { $writer.Dispose() }
        & "$env:SystemRoot\System32\diskpart.exe" /s $instruction | Out-Null
        if ($LASTEXITCODE -or ![IO.File]::Exists($file)) { throw 'Cannot create new test VHDX.' }
        $created = $true
        $image = Mount-DiskImage -ImagePath $file -StorageType VHDX -NoDriveLetter -PassThru
        $disk = $image | Get-Disk
        if (!$image.Attached -or $image.ImagePath -ine $file -or @($disk).Count -ne 1 -or
            $disk.IsBoot -or $disk.IsSystem -or $disk.BusType -ne 'File Backed Virtual' -or
            $disk.Size -ne $size -or $disk.PartitionStyle -ne 'RAW' -or $disk.NumberOfPartitions -ne 0) {
            throw 'Unexpected VHDX identity or initial state.'
        }
        $partition = $disk | Initialize-Disk -PartitionStyle MBR -PassThru | New-Partition -UseMaximumSize
        $current = Get-DiskImage -ImagePath $file | Get-Disk
        if (@($partition).Count -ne 1 -or $partition.DiskNumber -ne $disk.Number -or
            $current.Number -ne $disk.Number -or $current.IsBoot -or $current.IsSystem -or
            $partition.Size -gt $size -or $partition.Size -lt ($size - 10MB)) { throw 'Unexpected test partition.' }
        $partition | Format-Volume -FileSystem NTFS -NewFileSystemLabel 'RK-PURGE-TEST' -Confirm:$false | Out-Null
        $partition | Add-PartitionAccessPath -AssignDriveLetter
        $diskId = $current.UniqueId
        if (!$diskId) { throw 'Missing disk identity.' }
        $testDisk = [pscustomobject]@{ File=$file; Size=$size; Id=$diskId; Letter=$null }
        $testDisk.Letter = (Get-TestPartition $testDisk).DriveLetter
        if ($testDisk.Letter -notmatch '^[D-Z]$') { throw 'Unexpected drive letter.' }
        & $Action $testDisk
    } finally {
        if ($created) {
            if ((Get-DiskImage -ImagePath $file).Attached) { Dismount-DiskImage -ImagePath $file | Out-Null }
            if ((Get-DiskImage -ImagePath $file).Attached) { throw 'Still attached.' }
            [IO.File]::Delete($file)
        }
        if ($writer) { [IO.File]::Delete($instruction) }
    }
    if ((Test-Path -LiteralPath $file) -or (Test-Path -LiteralPath $instruction)) { throw 'Scratch files remain.' }
    "PASS $mode $MiB MiB test VHDX detached and removed"
}

# Release the reservation independently if the disk stack waits for space.
# An expired reservation must never count as a successful fault injection.
if ($ExerciseBackingStore -and !('RelaxKonOS.TestSpaceLease' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Threading;
using System.Runtime.InteropServices;
using System.Text;
namespace RelaxKonOS {
    public sealed class TestSpaceLease : IDisposable {
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        private static extern uint QueryDosDevice(string name, StringBuilder path, int count);
        public static string DeviceName(uint disk) {
            var path = new StringBuilder(512);
            if (QueryDosDevice("PhysicalDrive" + disk, path, path.Capacity) == 0) throw new IOException();
            return path.ToString();
        }

        private readonly Timer timer;
        public volatile bool Expired;
        public TestSpaceLease(FileStream file) {
            timer = new Timer(_ => { Expired = true; file.Dispose(); }, null, 30000, Timeout.Infinite);
        }
        public void Dispose() { timer.Dispose(); }
    }
}
'@
}
# Allocate only on the new outer NTFS volume. The database volume must still
# have ample space when its dynamic VHDX needs to allocate another block.
function Invoke-BackingFailure($Backing, $Inner, [string]$Phase, [scriptblock]$Write) {
    $outerPart = Get-TestPartition $Backing
    $innerPart = Get-TestPartition $Inner
    $outerRoot = [string]$Backing.Letter + ':\'
    $outerDrive = [IO.DriveInfo]::new($outerRoot)
    $innerDrive = [IO.DriveInfo]::new([string]$Inner.Letter + ':\')
    if ($outerPart.DriveLetter -ne $Backing.Letter -or $innerPart.DriveLetter -ne $Inner.Letter -or
        $Backing.Letter -eq $Inner.Letter -or $Backing.Size -ne 512MB -or $Inner.Size -ne 768MB -or
        [IO.Path]::GetDirectoryName($Inner.File) -ine $outerRoot -or
        [IO.Path]::GetDirectoryName($Backing.File) -ine $folder -or
        $outerDrive.TotalSize -gt 512MB -or $outerDrive.VolumeLabel -cne 'RK-PURGE-TEST' -or
        $innerDrive.TotalSize -gt 768MB -or $innerDrive.VolumeLabel -cne 'RK-PURGE-TEST') {
        throw 'Unexpected backing disk.'
    }
    Write-VolumeCache -DriveLetter $Inner.Letter
    $device = [RelaxKonOS.TestSpaceLease]::DeviceName($innerPart.DiskNumber)
    $lastEvent = (Get-WinEvent -LogName System -MaxEvents 1).RecordId
    $started = Get-Date
    $available = $innerDrive.AvailableFreeSpace
    if ($available -lt 256MB -or $outerDrive.AvailableFreeSpace -lt 40MB) { throw 'Insufficient test capacity.' }
    $filler = Join-Path $outerRoot ('rk-reserve-' + [guid]::NewGuid().ToString('N'))
    $stream = [IO.FileStream]::new($filler, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write,
        [IO.FileShare]::None, 4096, [IO.FileOptions]::DeleteOnClose)
    try {
        $stream.SetLength($outerDrive.AvailableFreeSpace - 2MB)
        $stream.Flush($true)
        $free = $outerDrive.AvailableFreeSpace
        if ($free -lt 1MB -or $free -gt 3MB) { throw 'Backing capacity not constrained.' }
        "INFO $mode $Phase innerFree=$available backingFree=$free"
        $errorNumber = 0
        $lease = [RelaxKonOS.TestSpaceLease]::new($stream)
        try { & $Write }
        catch {
            $cause = $_.Exception.GetBaseException()
            if ($cause -is [ComponentModel.Win32Exception]) { $errorNumber = $cause.NativeErrorCode }
            elseif ($cause -is [IO.IOException]) { $errorNumber = $cause.HResult -band 65535 }
            else { throw }
            "INFO $mode $Phase $($cause.GetType().Name) win32=$errorNumber"
            if ($errorNumber -notin 112,1117,1167) { throw }
        }
        finally { $lease.Dispose() }
        if ($lease.Expired -or !$errorNumber) { throw "No confirmed error during $Phase." }
    } finally { $stream.Dispose() }
    $filter = @{LogName='System';ProviderName='disk';Id=15,51;StartTime=$started}
    for ($attempt=0; $attempt -lt 15; $attempt++) {
        $events = @(Get-WinEvent -FilterHashtable $filter -ErrorAction SilentlyContinue | Where-Object {
            $_.RecordId -gt $lastEvent -and $_.Properties[0].Value -ceq $device
        })
        if ($events.Count) { break }
        Start-Sleep -Milliseconds 200
    }
    if (!$events.Count) { throw 'No storage error event attributable to this test disk.' }
    $ids = ($events.Id | Sort-Object -Unique) -join ','
    "PASS $mode $Phase Windows error $errorNumber with inner free space, disk=$device matching disk events=$ids count=$($events.Count)"
    for ($attempt=0; $attempt -lt 50; $attempt++) {
        if (!(Test-Path -LiteralPath $filler) -and $outerDrive.AvailableFreeSpace -ge 32MB) { break }
        Start-Sleep -Milliseconds 100
    }
    "INFO $mode $Phase backingFreeAfter=$($outerDrive.AvailableFreeSpace) reservationExists=$(Test-Path -LiteralPath $filler)"
    if ($attempt -eq 50) { throw 'Capacity not restored.' }
}

foreach ($mode in 'windowsUser','windowsSystem') {
    if ($ExerciseBackingStore) {
        Invoke-TestDisk 512 {
            param($backing)
            Invoke-TestDisk 768 {
                param($inner)
                if ((Get-TestPartition $backing).DriveLetter -ne $backing.Letter -or $backing.Letter -eq $inner.Letter) {
                    throw 'Backing volume changed.'
                }
                & $check -Mode $mode -VolumeImage $inner.File -BackingImage $backing.File -Remount {
                    param([char]$Letter)
                    Mount-TestDiskAgain $inner $Letter
                } -BackingFailure {
                    param([string]$Phase, [scriptblock]$Write)
                    Invoke-BackingFailure $backing $inner $Phase $Write
                }
            } $backing
        }
    } else {
        Invoke-TestDisk 160 {
            param($inner)
            & $check -Mode $mode -VolumeImage $inner.File -Remount {
                param([char]$Letter)
                Mount-TestDiskAgain $inner $Letter
            }
        }
    }
}
