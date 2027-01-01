$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../../deployment/windows/RelaxKonOSDatabaseRecovery.ps1')
$parent = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../artifacts'))
[void][IO.Directory]::CreateDirectory($parent)
$root = Join-Path $parent ('database-check-' + [guid]::NewGuid().ToString('N'))
if ((Test-Path -LiteralPath $root) -or ([IO.File]::GetAttributes($parent) -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Unsafe test directory.'
}
$server = Join-Path $root 'server'
$deployment = Join-Path $root 'deployment'
$snapshot = Join-Path $deployment '.purge-sqlite'
$record = [pscustomobject]@{installationId='sample'; retainedIdentitySha256=('B'*64); purgeDatabaseSha256=$null}
function Save-Set {
    Invoke-StoppedDatabaseRecovery $root windowsUser $record -CommitSnapshot {
        param($Digest)
        $record.purgeDatabaseSha256 = $Digest
        return $true
    }
}
function Restore-Set { Invoke-StoppedDatabaseRecovery $root windowsUser $record }
function Assert-Blocked([scriptblock]$Attempt) {
    try { & $Attempt } catch { return }
    throw "Expected refusal of $Attempt."
}
$files = @('relaxkonos.db','relaxkonos.db-wal','security-audit.db','security-audit.db-journal','event-alerts.db')
$main = Join-Path $server $files[0]
$last = Join-Path $server $files[-1]
try {
    [void][IO.Directory]::CreateDirectory($server)
    [void][IO.Directory]::CreateDirectory($deployment)
    foreach ($name in $files) { [IO.File]::WriteAllText((Join-Path $server $name), $name * 20000) }
    foreach ($reject in @($true,$false)) {
        $probe = @{ called = $false }
        Assert-Blocked {
            Invoke-StoppedDatabaseRecovery $root windowsUser $record -CommitSnapshot {
                param($Digest)
                $probe.called = $Digest -cmatch '^[0-9A-F]{64}$'
                if ($reject) { throw 'Record write failed.' }
                return $false
            }
        }
        if (!$probe.called -or [IO.Directory]::GetFileSystemEntries($deployment).Length -or
            [IO.File]::ReadAllText($main) -cne ($files[0] * 20000)) { throw 'Record failure left an unsafe snapshot.' }
    }
    Write-Output 'PASS Windows record write exception and rejected readback both retained originals without a snapshot'
    # A successful record publication is not permission to discard a newer database set.
    foreach ($member in @('relaxkonos.db','security-audit.db-journal','event-alerts.db-wal')) {
        $target = Join-Path $server $member
        $existed = [IO.File]::Exists($target)
        $prior = if ($existed) { [IO.File]::ReadAllText($target) } else { '' }
        $replacement = if ($existed) { 'X' + $prior.Substring(1) } else { 'new transaction' }
        $record.purgeDatabaseSha256 = $null
        Assert-Blocked {
            Invoke-StoppedDatabaseRecovery $root windowsUser $record -CommitSnapshot {
                param($Digest)
                $record.purgeDatabaseSha256 = $Digest
                [IO.File]::WriteAllText($target, $replacement)
                return $true
            }
        }
        if ((Get-FileHash -LiteralPath $snapshot).Hash -cne $record.purgeDatabaseSha256 -or
            [IO.File]::ReadAllText($target) -cne $replacement) { throw 'Lost committed snapshot or late change.' }
        Assert-Blocked { Restore-Set }
        if ([IO.File]::ReadAllText($target) -cne $replacement) { throw 'Restore overwrote newer database member.' }
        if ($existed) { [IO.File]::WriteAllText($target,$prior) } else { [IO.File]::Delete($target) }
        Restore-Set
        if ([IO.File]::Exists($snapshot)) { throw 'Unexpected recovered snapshot.' }
        $record.purgeDatabaseSha256 = $null
    }
    Write-Output 'PASS Windows snapshot registration refused same-length main and journal drift and new WAL, preserved both versions until reconciliation'
    $lock = [IO.File]::Open($main, 'Open', 'Read', 'ReadWrite')
    try { Save-Set } finally { $lock.Dispose() }
    $digest = $record.purgeDatabaseSha256
    if ((Get-FileHash -LiteralPath $snapshot).Hash -cne $digest) { throw 'Wrong digest.' }
    Assert-Blocked { Save-Set }
    [IO.File]::Delete($main)
    # The recovery file must be removable before publishing any missing
    # member. An ordinary reader can allow validation but deny deletion.
    $reader = [IO.File]::Open($snapshot, 'Open', 'Read', 'Read')
    try { Assert-Blocked { Restore-Set } } finally { $reader.Dispose() }
    if ([IO.File]::Exists($main) -or (Get-FileHash -LiteralPath $snapshot).Hash -cne $digest) {
        throw 'Recovery published a missing member before securing the snapshot.'
    }
    Write-Output 'PASS Windows snapshot deletion denied before any missing database was published'
    [IO.File]::WriteAllText($last,'keep')
    Assert-Blocked { Restore-Set }
    if ([IO.File]::Exists($main) -or [IO.File]::ReadAllText($last) -cne 'keep') { throw 'Partial overwrite.' }
    Write-Output 'PASS Windows read lock, exclusive creation and conflict detected before first write'
    foreach ($name in $files) { [IO.File]::Delete((Join-Path $server $name)) }
    [IO.Directory]::Delete($server)
    $record.installationId = 'different'
    Assert-Blocked { Restore-Set }
    $record.installationId = 'sample'
    $bytes = [IO.File]::ReadAllBytes($snapshot)
    [IO.File]::WriteAllText($snapshot,'truncated')
    Assert-Blocked { Restore-Set }
    [IO.File]::WriteAllBytes($snapshot,$bytes)
    $alias = Join-Path $deployment 'alias'
    New-Item -ItemType HardLink -Path $alias -Target $snapshot | Out-Null
    try { Assert-Blocked { Restore-Set } } finally { [IO.File]::Delete($alias) }
    & icacls.exe $snapshot /grant '*S-1-1-0:R' | Out-Null
    if ($LASTEXITCODE) { throw 'Cannot prepare excess permissions.' }
    try { Assert-Blocked { Restore-Set } } finally {
        & icacls.exe $snapshot /remove:g '*S-1-1-0' | Out-Null
        if ($LASTEXITCODE) { throw 'Cannot remove excess permissions.' }
    }
    if ([IO.File]::Exists($main)) { throw 'Unexpected restoration.' }
    Write-Output 'PASS Windows changed installation, truncation, snapshot hard link and excess ACL refused'
    Restore-Set
    foreach ($name in $files) {
        if ([IO.File]::ReadAllText((Join-Path $server $name)) -cne ($name * 20000)) { throw 'Database contents changed.' }
    }
    if ([IO.File]::Exists($snapshot)) { throw 'Database copy retained.' }
    Restore-Set
    # Probe the actual NTFS sharing rules just before the verified snapshot
    # handle closes. Include both surviving and newly published members.
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using Microsoft.Win32.SafeHandles;

public sealed class SnapshotCloseProbe : FileStream {
    private readonly string[] members;
    public int Blocked { get; private set; }
    public SnapshotCloseProbe(SafeFileHandle handle, string[] paths)
        : base(handle, FileAccess.Read) { members = paths; }
    protected override void Dispose(bool disposing) {
        try {
            if (!disposing || Blocked != 0) return;
            foreach (string path in members) {
                try {
                    using (File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                        throw new InvalidOperationException("Writable member at snapshot close.");
                } catch (IOException e) {
                    if ((e.HResult & 65535) != 32) throw;
                    Blocked++;
                }
            }
        } finally { base.Dispose(disposing); }
    }
}
'@
    Save-Set
    [IO.File]::Delete($main)
    [IO.File]::Delete((Join-Path $server 'security-audit.db-journal'))
    $source = [RelaxKonOS.StoppedDatabases]::OpenRecoveryCopy($snapshot)
    try {
        $paths = [string[]]@($files | ForEach-Object { Join-Path $server $_ })
        $probe = [SnapshotCloseProbe]::new($source.SafeFileHandle, $paths)
        try {
            $binding = "windowsUser/$($record.installationId)/$($record.retainedIdentitySha256)"
            [RelaxKonOS.StoppedDatabases]::Restore($server, $probe, $binding, $record.purgeDatabaseSha256)
            if ($probe.Blocked -ne $files.Count -or [IO.File]::Exists($snapshot)) { throw 'Incomplete sharing check.' }
        } finally { $probe.Dispose() }
    } finally { $source.Dispose() }
    Restore-Set
    Write-Output 'PASS Windows restored main and journal plus surviving WAL, audit and event files refused writes at snapshot close'
    [IO.File]::Delete($last)
    Assert-Blocked { Restore-Set }
    New-Item -ItemType HardLink -Path $last -Target $main | Out-Null
    Assert-Blocked { Save-Set }
    if ([IO.File]::Exists($snapshot)) { throw 'Failed staging left a copy.' }
    Write-Output 'PASS Windows three databases, WAL, journal, complete retry, missing member and linked source'
} finally {
    if ([IO.Path]::GetDirectoryName($root) -eq $parent -and [IO.Directory]::Exists($root) -and
        !([IO.File]::GetAttributes($root) -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
