# Run only in an isolated Windows VM. No input disk or drive letter is accepted.
# The only disk prepared here is a newly created, file-backed RAW test disk.
#Requires -RunAsAdministrator
[CmdletBinding()]
param([switch]$ConfirmDisposableVolume)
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
foreach ($mode in 'windowsUser','windowsSystem') {
    $name = 'rk-test-' + [guid]::NewGuid().ToString('N')
    $file = Join-Path $folder "$name.vhdx"
    $instruction = Join-Path $folder "$name.txt"
    if ((Test-Path -LiteralPath $file) -or (Test-Path -LiteralPath $instruction)) { throw 'Existing scratch file.' }
    $created = $false
    $writer = $null
    try {
        $writer = [IO.File]::Open($instruction,'CreateNew','Write','None')
        try {
            $line = [Text.Encoding]::ASCII.GetBytes(('create vdisk file="{0}" maximum=160 type=expandable' -f $file) + [Environment]::NewLine)
            $writer.Write($line,0,$line.Length)
        } finally { $writer.Dispose() }
        & "$env:SystemRoot\System32\diskpart.exe" /s $instruction | Out-Null
        if ($LASTEXITCODE -or ![IO.File]::Exists($file)) { throw 'Cannot create new test VHDX.' }
        $created = $true
        $image = Mount-DiskImage -ImagePath $file -StorageType VHDX -NoDriveLetter -PassThru
        $disk = $image | Get-Disk
        if (!$image.Attached -or $image.ImagePath -ine $file -or @($disk).Count -ne 1 -or
            $disk.IsBoot -or $disk.IsSystem -or $disk.BusType -ne 'File Backed Virtual' -or
            $disk.Size -ne 160MB -or $disk.PartitionStyle -ne 'RAW' -or $disk.NumberOfPartitions -ne 0) {
            throw 'Unexpected VHDX identity or initial state.'
        }
        $partition = $disk | Initialize-Disk -PartitionStyle MBR -PassThru | New-Partition -UseMaximumSize
        $current = Get-DiskImage -ImagePath $file | Get-Disk
        if (@($partition).Count -ne 1 -or $partition.DiskNumber -ne $disk.Number -or
            $current.Number -ne $disk.Number -or $current.IsBoot -or $current.IsSystem -or
            $partition.Size -gt 160MB -or $partition.Size -lt 150MB) { throw 'Unexpected test partition.' }
        $partition | Format-Volume -FileSystem NTFS -NewFileSystemLabel 'RK-PURGE-TEST' -Confirm:$false | Out-Null
        $partition | Add-PartitionAccessPath -AssignDriveLetter
        $diskId = $current.UniqueId
        if (!$diskId) { throw 'Missing disk identity.' }
        & $check -Mode $mode -VolumeImage $file -Remount {
            param([char]$Letter)
            Dismount-DiskImage -ImagePath $file | Out-Null
            if ((Get-DiskImage -ImagePath $file).Attached) { throw 'Detach failed.' }
            $mounted = Mount-DiskImage -ImagePath $file -StorageType VHDX -NoDriveLetter -PassThru | Get-Disk
            if (@($mounted).Count -ne 1 -or $mounted.IsSystem -or $mounted.IsBoot -or
                $mounted.UniqueId -cne $diskId -or $mounted.Size -ne 160MB -or $mounted.BusType -ne 'File Backed Virtual') {
                throw 'Unexpected disk on remount.'
            }
            $part = $mounted | Get-Partition
            if (@($part).Count -ne 1 -or ($part | Get-Volume).FileSystemLabel -cne 'RK-PURGE-TEST') {
                throw 'Unexpected partition on remount.'
            }
            if (!$part.DriveLetter -or [int]$part.DriveLetter -eq 0) {
                $part | Add-PartitionAccessPath -AccessPath "$Letter`:\"
            }
            if (($mounted | Get-Partition).DriveLetter -ne $Letter) { throw 'Drive letter changed.' }
        }
    } finally {
        if ($created) {
            if ((Get-DiskImage -ImagePath $file).Attached) { Dismount-DiskImage -ImagePath $file | Out-Null }
            if ((Get-DiskImage -ImagePath $file).Attached) { throw 'Still attached.' }
            [IO.File]::Delete($file)
        }
        if ($writer) { [IO.File]::Delete($instruction) }
    }
    if ((Test-Path -LiteralPath $file) -or (Test-Path -LiteralPath $instruction)) { throw 'Scratch files remain.' }
    "PASS $mode 160 MiB test VHDX detached and removed"
}
