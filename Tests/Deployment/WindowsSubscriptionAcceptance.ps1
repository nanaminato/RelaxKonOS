#Requires -Version 7.6
#Requires -RunAsAdministrator
# Disposable loopback VM only. The optional native pass downloads fixed public test vectors.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^rki-[a-f0-9]{32}$')][string]$ExpectedInstallationId,
    [Parameter(Mandatory)][string]$Bundle,
    [ValidatePattern('^[a-fA-F0-9]{64}$')][string]$NativeFixtureSha256,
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
# Load test dependencies from the verified external bundle. Loading the installed
# copies would trip the uninstaller's process check before it can inspect the grant.
$tools = Join-Path $Bundle 'payload\windows\server'
$assemblies = 'SQLitePCLRaw.core','SQLitePCLRaw.provider.e_sqlite3','SQLitePCLRaw.batteries_v2','Microsoft.Data.Sqlite'
foreach ($name in ($assemblies + 'e_sqlite3')) {
    if ((Get-FileHash -LiteralPath "$tools\$name.dll").Hash -cne (Get-FileHash -LiteralPath "$server\$name.dll").Hash) {
        throw 'SQLite test dependency differs from installation.'
    }
}
foreach ($name in $assemblies) {
    [void][Reflection.Assembly]::LoadFrom("$tools\$name.dll")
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
$ids = 1..5 | ForEach-Object { [guid]::NewGuid().ToString('D').ToUpperInvariant() }
$ops = 1..5 | ForEach-Object { [guid]::NewGuid().ToString('D').ToUpperInvariant() }
$slot = [long]([Math]::Floor([DateTimeOffset]::UtcNow.ToUnixTimeSeconds() / 3600) * 3600)
function Claim([int]$i) {
    Sql "SELECT State FROM p4_task_claims WHERE TaskId='$($ids[$i])' AND OperationId='$($ops[$i])' AND SlotUtc=$slot"
}
function Wait-Closed([int]$i, [int]$seconds, [string]$state = 'Failed') {
    $until = [datetime]::UtcNow.AddSeconds($seconds)
    while ((Claim $i) -cne $state) {
        if ([datetime]::UtcNow -ge $until) { throw "Original slot $i not closed" }
        Start-Sleep -Seconds 2
    }
}
# Two inactive drafts simulate a crash after atomic replacement but before receipt.
# The non-decryptable placeholder proves recovery can avoid the source URL.
$profiles = "$data\Proxy\config\profiles"
foreach ($dir in "$data\Proxy","$data\Proxy\config",$profiles) {
    if ([IO.File]::GetAttributes($dir) -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link.' }
}
if ((Get-ChildItem -LiteralPath $profiles -Force) -or (Sql 'SELECT COUNT(*) FROM proxy_profiles')) {
    throw 'Existing profile data.'
}
$drafts = @{}
function Add-Draft([int]$i) {
    $profile = [guid]::NewGuid()
    $op = $ops[$i].ToLowerInvariant()
    $task = $ids[$i].ToLowerInvariant()
    $retrieved = [DateTimeOffset]::UtcNow.ToString('O')
    $path = Join-Path $profiles ($profile.ToString('N') + '.yaml')
    $marker = '# RelaxKonOS draft refresh ' + $op.Replace('-','')
    $body = [Text.Encoding]::UTF8.GetBytes($marker + [char]10 + 'mode: rule' + [char]10)
    $stream = [IO.File]::Open($path,'CreateNew','Write','None')
    try { $stream.Write($body,0,$body.Length); $stream.Flush($true) } finally { $stream.Dispose() }
    $digest = (Get-FileHash -LiteralPath $path).Hash
    $previous = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes('old draft')))
    $drafts[$i] = @{ Path = $path; Digest = $digest; Retrieved = $retrieved }
    Sql @"
BEGIN IMMEDIATE;
INSERT INTO proxy_profiles(profile_id,name,engine_id,is_active,revision,created_at,updated_at)
 VALUES ('$profile','offline-$i','mihomo',0,1,'$retrieved','$retrieved');
INSERT INTO proxy_subscriptions(subscription_id,name,profile_id,protected_url,created_at,updated_at,
 pending_draft_operation_id,pending_draft_identity,pending_draft_retrieved_at,pending_draft_previous_identity,pending_draft_executor,pending_draft_slot)
 VALUES ('$task','fixture-$i','$profile','unreadable-fixture','$retrieved','$retrieved','$op','$digest','$retrieved','$previous','mihomo.draft.core',$slot);
INSERT INTO p4_task_claims VALUES ('$($ids[$i])',$slot,'mihomo.draft.core','$($ops[$i])','Pending');
COMMIT;
"@
}
function Assert-Receipt([int]$i) {
    $fixture = $drafts[$i]
    $op = $ops[$i].ToLowerInvariant()
    $task = $ids[$i].ToLowerInvariant()
    $found = Sql "SELECT COUNT(*) FROM proxy_subscriptions WHERE subscription_id='$task' AND last_draft_refresh_operation_id='$op' AND pending_draft_operation_id IS NULL AND pending_draft_executor IS NULL AND pending_draft_slot IS NULL AND last_draft_executor='mihomo.draft.core' AND last_draft_slot=$slot AND last_updated_at='$($fixture.Retrieved)'"
    if ($found -ne 1 -or (Claim $i) -ne 'Completed' -or (Get-FileHash -LiteralPath $fixture.Path).Hash -cne $fixture.Digest) {
        throw 'Draft identity, original slot or receipt changed.'
    }
}
$grant = ConvertTo-Json -Compress -InputObject @($ids[0],$ids[3])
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
    if ($NativeFixtureSha256) {
        . (Join-Path $PSScriptRoot 'WindowsSubscriptionNative.ps1')
        return
    }
    # Simulate three interrupted fetches without a network address.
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
    Add-Draft 3
    Add-Draft 4
    $hash = (Get-FileHash -LiteralPath $module).Hash
    Start-Service $worker
    $workerId = ServiceId $worker
    Wait-Closed 0 95
    Wait-Closed 3 15 'Completed'
    Assert-Receipt 3
    if ((Claim 4) -ne 'Pending') { throw 'Worker processed ungranted draft.' }
    'PASS independent service recovered the granted writer with original receipt and unchanged draft'
    if ((Get-Service $core).Status -ne 'Stopped' -or (ServiceId $worker) -ne $workerId -or
        (Claim 1) -ne 'Pending' -or (Claim 2) -ne 'Pending' -or (Get-FileHash -LiteralPath $module).Hash -ne $hash) {
        throw 'Unexpected offline changes.'
    }
    'PASS independent worker closed only the granted interrupted Core fetch'
    $grant = ConvertTo-Json -Compress -InputObject @($ids[2],$ids[4])
    $policy.SetValue('SubscriptionRefresh', $grant, 'String')
    & $exe subscription-reconcile-fetch $ids[2] $ops[2]
    if ($LASTEXITCODE -ne 78 -or (Claim 2) -ne 'Pending') { throw 'Active grant did not block reconciliation.' }
    & $exe subscription-reconcile-draft $ids[4] $ops[4]
    if ($LASTEXITCODE -ne 78 -or (Claim 4) -ne 'Pending') { throw 'Active writer grant was ignored.' }
    $policy.DeleteValue('SubscriptionRefresh')
    & $exe subscription-reconcile-draft $ids[4] $ops[4]
    if ($LASTEXITCODE -ne 0) { throw 'Revoked draft receipt failed.' }
    Assert-Receipt 4
    'PASS elevated reconciliation verified the revoked draft without decrypting the source'
    & $exe subscription-reconcile-fetch $ids[2] $ops[2]
    if ($LASTEXITCODE -ne 0 -or (Claim 2) -ne 'Failed') { throw 'Revoked offline reconciliation failed.' }
    'PASS elevated reconciliation refused an active grant and closed the revoked operation'
    $grant = ConvertTo-Json -Compress -InputObject @($ids[0],$ids[1])
    $policy.SetValue('SubscriptionRefresh', $grant, 'String')
    Start-Service $core
    Wait-Closed 1 65
    Assert-Receipt 3
    Assert-Receipt 4
    if ((ServiceId $worker) -ne $workerId -or (Claim 0) -ne 'Failed' -or (Claim 2) -ne 'Failed' -or
        (Sql 'SELECT COUNT(*) FROM p4_task_claims') -ne 5 -or (Sql 'SELECT COUNT(*) FROM proxy_subscriptions') -ne 2) {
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
