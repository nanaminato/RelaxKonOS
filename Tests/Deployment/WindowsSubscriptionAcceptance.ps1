#Requires -Version 7.6
#Requires -RunAsAdministrator
# Disposable loopback VM only. No live subscriptions, downloads or keys.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^rki-[a-f0-9]{32}$')][string]$ExpectedInstallationId,
    [Parameter(Mandatory)][string]$Bundle,
    [switch]$ConfirmMachineChanges
)
$ErrorActionPreference = 'Stop'
$worker = 'RelaxKonOSSubscriptionRefresh'
$core = 'RelaxKonOSServer'
$data = Join-Path $env:ProgramData 'RelaxKonOS'
$record = Get-Content -Raw -LiteralPath "$data\install-state.json" | ConvertFrom-Json
$module = "$data\server\module-management\state.json"
$policyPath = 'HKLM:\SOFTWARE\Policies\RelaxKonOS'
$dbFile = "$data\server\relaxkonos.db"
if (!$ConfirmMachineChanges -or ![Environment]::Is64BitProcess -or $record.installationId -cne $ExpectedInstallationId -or
    !$record.installed -or $record.mode -ne 'windowsSystem' -or $record.guardianEnabled -ne $false -or
    $record.dataRoot -ne $data -or $record.listenUrl -notmatch '^http://127\.0\.0\.1:[0-9]+$' -or
    $record.version -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$' -or
    (Get-Content -Raw -LiteralPath $module | ConvertFrom-Json).enabledIds -notcontains 'relaxkonos.proxy' -or
    (Test-Path -LiteralPath $policyPath) -or ([IO.File]::GetAttributes($dbFile) -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Expected a fresh system installation with built-in Proxy and no machine policy or Guardian.'
}
$server = Join-Path $env:ProgramFiles "RelaxKonOS\versions\$($record.version)\server"
$exe = Join-Path $server 'RelaxKonOS.Server.exe'
$uninstall = Join-Path $Bundle 'deployment\bootstrap\Uninstall-RelaxKonOS.ps1'
if ((Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath "$Bundle\payload\windows\server\RelaxKonOS.Server.exe").Hash) {
    throw 'Wrong bundle.'
}
function ServiceId($name) {
    $service = Get-CimInstance Win32_Service -Filter "Name='$name'"
    if (!$service.ProcessId -or $service.StartName -ne 'NT AUTHORITY\LocalService' -or
        $service.PathName -cnotlike ('"' + $exe + '"*')) { throw "Unexpected service $name" }
    return $service.ProcessId
}
$originalCore = ServiceId $core
$originalWorker = ServiceId $worker
foreach ($name in 'SQLitePCLRaw.core','SQLitePCLRaw.provider.e_sqlite3','SQLitePCLRaw.batteries_v2','Microsoft.Data.Sqlite') {
    [void][Reflection.Assembly]::LoadFrom("$server\$name.dll")
}
[SQLitePCL.Batteries_V2]::Init()
function Sql([string]$sql) {
    $connection = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$dbFile;Mode=ReadWrite;Pooling=False")
    try {
        $connection.Open()
        $cmd = $connection.CreateCommand()
        $cmd.CommandText = $sql
        $cmd.ExecuteScalar()
    } finally { $connection.Dispose() }
}
if ((Sql 'SELECT COUNT(*) FROM proxy_subscriptions') -ne 0 -or
    ((Sql "SELECT COUNT(*) FROM sqlite_master WHERE name='p4_task_claims'") -and (Sql 'SELECT COUNT(*) FROM p4_task_claims'))) {
    throw 'Existing job data.'
}
$ids = 1..3 | ForEach-Object { [guid]::NewGuid().ToString('D').ToUpperInvariant() }
$ops = 1..3 | ForEach-Object { [guid]::NewGuid().ToString('D').ToUpperInvariant() }
$slot = [long]([Math]::Floor([DateTimeOffset]::UtcNow.ToUnixTimeSeconds() / 3600) * 3600)
function Claim([int]$i) {
    Sql "SELECT State FROM p4_task_claims WHERE TaskId='$($ids[$i])' AND OperationId='$($ops[$i])' AND SlotUtc=$slot"
}
function Wait-Closed([int]$i, [int]$seconds) {
    $until = [datetime]::UtcNow.AddSeconds($seconds)
    while ((Claim $i) -cne 'Failed') {
        if ([datetime]::UtcNow -ge $until) { throw "Original slot $i not closed" }
        Start-Sleep -Seconds 2
    }
}
$grant = ConvertTo-Json -Compress -InputObject @($ids[0])
$created = New-Item -Path $policyPath -ErrorAction Stop
$created.Dispose()
$policy = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SOFTWARE\Policies\RelaxKonOS',
    [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree,
    [System.Security.AccessControl.RegistryRights]::FullControl)
try {
    $acl = [System.Security.AccessControl.RegistrySecurity]::new()
    $acl.SetSecurityDescriptorSddlForm('O:BAD:P(A;;KA;;;BA)(A;;KA;;;SY)(A;;KR;;;LS)')
    $policy.SetAccessControl($acl)
    $policy.SetValue('SubscriptionRefresh', $grant, 'String')
    foreach ($purge in $false,$true) {
        try {
            & $uninstall -Mode windowsSystem -NonInteractive -Language en-US -ExpectedInstallationId $ExpectedInstallationId -RemoveData:$purge -ConfirmRemoveData:$purge
            throw 'Uninstall ignored grant.'
        } catch {
            if ($_.Exception.Message -notlike '*Remove the SubscriptionRefresh policy value*') { throw }
        }
        if ((ServiceId $core) -ne $originalCore -or (ServiceId $worker) -ne $originalWorker) { throw 'Unexpected restart.' }
    }
    'PASS retain and purge refused before stopping Core or worker'
    Stop-Service $core
    Stop-Service $worker
    # Simulate three interrupted fetches. No subscription records or network addresses.
    Sql @"
BEGIN IMMEDIATE;
CREATE TABLE IF NOT EXISTS p4_task_claims (
  TaskId TEXT NOT NULL, SlotUtc INTEGER NOT NULL, ExecutorId TEXT NOT NULL,
  OperationId TEXT NOT NULL UNIQUE, State TEXT NOT NULL CHECK(State IN ('Pending','Completed','Failed')),
  PRIMARY KEY(TaskId, SlotUtc));
INSERT INTO p4_task_claims VALUES
  ('$($ids[0])',$slot,'mihomo.fetch.core','$($ops[0])','Pending'),
  ('$($ids[1])',$slot,'mihomo.fetch.offline','$($ops[1])','Pending'),
  ('$($ids[2])',$slot,'mihomo.fetch.core','$($ops[2])','Pending');
COMMIT;
"@
    $hash = (Get-FileHash -LiteralPath $module).Hash
    Start-Service $worker
    $workerId = ServiceId $worker
    Wait-Closed 0 95
    if ((Get-Service $core).Status -ne 'Stopped' -or (ServiceId $worker) -ne $workerId -or
        (Claim 1) -ne 'Pending' -or (Claim 2) -ne 'Pending' -or (Get-FileHash -LiteralPath $module).Hash -ne $hash) {
        throw 'Unexpected offline changes.'
    }
    'PASS independent worker closed only the granted interrupted Core fetch'
    $grant = ConvertTo-Json -Compress -InputObject @($ids)
    $policy.SetValue('SubscriptionRefresh', $grant, 'String')
    & $exe subscription-reconcile-fetch $ids[2] $ops[2]
    if ($LASTEXITCODE -ne 78 -or (Claim 2) -ne 'Pending') { throw 'Active grant did not block reconciliation.' }
    $policy.DeleteValue('SubscriptionRefresh')
    & $exe subscription-reconcile-fetch $ids[2] $ops[2]
    if ($LASTEXITCODE -ne 0 -or (Claim 2) -ne 'Failed') { throw 'Revoked offline reconciliation failed.' }
    'PASS elevated reconciliation refused an active grant and closed the revoked operation'
    $grant = ConvertTo-Json -Compress -InputObject @($ids[0],$ids[1])
    $policy.SetValue('SubscriptionRefresh', $grant, 'String')
    Start-Service $core
    Wait-Closed 1 65
    if ((ServiceId $worker) -ne $workerId -or (Claim 0) -ne 'Failed' -or (Claim 2) -ne 'Failed' -or
        (Sql 'SELECT COUNT(*) FROM p4_task_claims') -ne 3 -or (Sql 'SELECT COUNT(*) FROM proxy_subscriptions') -ne 0) {
        throw 'Handback changed prior claims or started an unexpected job.'
    }
    $until = [datetime]::UtcNow.AddSeconds(60)
    do {
        try {
            if ((Invoke-RestMethod -NoProxy -Uri ($record.listenUrl + '/healthz') -TimeoutSec 5).status -eq 'healthy') { break }
        } catch { }
        if ([datetime]::UtcNow -ge $until) { throw 'Core did not become healthy.' }
        Start-Sleep -Seconds 2
    } while ($true)
    'PASS Core healthy after closing offline fetch without replay or duplicate claims'
} finally {
    $policy.Dispose()
    $current = Get-Item -LiteralPath $policyPath
    try {
        if ($current.SubKeyCount -or $current.ValueCount -gt 1 -or
            ($current.ValueCount -and $current.GetValue('SubscriptionRefresh') -cne $grant)) {
            throw 'Policy changed during acceptance. Refusing cleanup.'
        }
    } finally { $current.Dispose() }
    [Microsoft.Win32.Registry]::LocalMachine.DeleteSubKey('SOFTWARE\Policies\RelaxKonOS')
    Start-Service $worker
    Start-Service $core
}
