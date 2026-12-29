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
function Save-Set { $record.purgeDatabaseSha256 = Invoke-StoppedDatabaseRecovery $root windowsUser $record -Stage }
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
    $lock = [IO.File]::Open($main, 'Open', 'Read', 'ReadWrite')
    try { Save-Set } finally { $lock.Dispose() }
    $digest = $record.purgeDatabaseSha256
    if ((Get-FileHash -LiteralPath $snapshot).Hash -cne $digest) { throw 'Wrong digest.' }
    Assert-Blocked { Save-Set }
    [IO.File]::Delete($main)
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
