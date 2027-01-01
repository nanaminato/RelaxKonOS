# Dot-sourced only by WindowsSubscriptionAcceptance.ps1 inside its policy and service cleanup.
if (!$ConfirmMachineChanges -or !$NativeFixtureSha256 -or !$policy -or
    (Get-Service $core).Status -ne 'Stopped' -or (Get-Service $worker).Status -ne 'Stopped') {
    throw 'Requires a stopped, isolated subscription acceptance installation.'
}
$fixtureZip = Join-Path $PSScriptRoot 'stateless-feed.zip'
$archive = Join-Path $PSScriptRoot 'stateless-mihomo-windows-amd64-v1.19.30.zip'
if ((Get-FileHash -LiteralPath $fixtureZip).Hash -ne $NativeFixtureSha256 -or
    (Get-FileHash -LiteralPath $archive).Hash -ne '22c09fd67673895ef7cd6b1820563918275c3d316f2462b306208675118db3c0') {
    throw 'Unexpected fixture or Mihomo archive.'
}
$root = Join-Path $data 'Proxy'
$engine = Join-Path $root 'engines\mihomo'
$pointer = Join-Path $root 'state\mihomo-runtime.json'
$diagnostic = Join-Path $root 'logs\proxy-diagnostics.jsonl'
$active = Join-Path $root 'config\active.yaml'
$service = 'RelaxKonOSAcceptanceFeed'
foreach ($path in @($data, $root, "$root\engines", "$root\state", "$root\config", $profiles)) {
    $item = Get-Item -LiteralPath $path -Force
    if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unexpected proxy directory.' }
}
if ((Test-Path -LiteralPath $engine) -or (Test-Path -LiteralPath $pointer) -or (Test-Path -LiteralPath $active) -or
    (Get-Service $service -ErrorAction SilentlyContinue) -or (Get-Process mihomo -ErrorAction SilentlyContinue)) {
    throw 'Refusing existing runtime, profile or fixture.'
}
$dir = Join-Path $env:ProgramFiles ('RelaxKonOS-FeedFixture-' + [guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $dir) { throw 'Unsafe fixture path.' }
$sealed = @{}
try {
    [IO.Compression.ZipFile]::ExtractToDirectory($fixtureZip, $dir)
    $output = New-Item -ItemType Directory -Path "$dir\fixture"
    $binary = '"' + "$dir\RelaxKonOS.ModuleHost.Windows.Tests.exe" + '" --subscription-fixture-service'
    New-Service -Name $service -BinaryPathName $binary -StartupType Manual | Out-Null
    try {
        & sc.exe config $service obj= 'NT AUTHORITY\LocalService' | Out-Null
        if ($LASTEXITCODE) { throw 'Cannot set fixture identity.' }
        & sc.exe sidtype $service unrestricted | Out-Null
        if ($LASTEXITCODE) { throw 'Cannot set fixture SID.' }
        & icacls $output.FullName /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' ("NT SERVICE\" + $service + ':(OI)(CI)M') | Out-Null
        if ($LASTEXITCODE) { throw 'Cannot isolate fixture.' }
        Start-Service $service
        Stop-Service $service
        foreach ($kind in 'valid','invalid') {
            $value = [IO.File]::ReadAllText("$dir\fixture\$kind")
            if ($value -cnotmatch '^[A-Za-z0-9_-]{40,2048}$') { throw 'Expected protected source.' }
            $sealed[$kind] = $value
        }
    } finally {
        $currentFixture = Get-CimInstance Win32_Service -Filter "Name='$service'"
        if ($currentFixture.PathName -cne $binary) { throw 'Fixture service changed.' }
        if ($currentFixture.State -ne 'Stopped') { Stop-Service $service }
        & sc.exe delete $service | Out-Null
        if ($LASTEXITCODE) { throw 'Cannot retire fixture service.' }
    }
} finally {
    if (Test-Path -LiteralPath $dir) {
        if ((Resolve-Path -LiteralPath $dir).Path -cne $dir -or (Split-Path -Parent $dir) -ne $env:ProgramFiles -or
            (Split-Path -Leaf $dir) -cnotmatch '^RelaxKonOS-FeedFixture-[0-9a-f]{32}$' -or
            ((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-ChildItem -LiteralPath $dir -Force -Recurse -Attributes ReparsePoint)) { throw 'Unsafe fixture directory.' }
        Remove-Item -LiteralPath $dir -Force -Recurse
    }
}
'PASS LocalService fixture generated two protected test sources and exited'
$release = "$engine\versions\v1.19.30-win-x64"
$checker = "$release\mihomo.exe"
$runtimeData = "$engine\data"
New-Item -ItemType Directory -Path $release,$runtimeData | Out-Null
$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    $entry = $zip.GetEntry('mihomo-windows-amd64.exe')
    if ($zip.Entries.Count -ne 1 -or !$entry -or $entry.Length -gt 128MB) { throw 'Unexpected archive layout.' }
    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$checker,$false)
} finally { $zip.Dispose() }
$digest = (Get-FileHash -LiteralPath $checker).Hash
$ledger = @{ ActiveVersion='v1.19.30'; ActivatedAt=[DateTimeOffset]::UtcNow.ToString('O'); ExecutableSha256=$digest }
function Write-FixtureLedger {
    $script:expectedPointer = $ledger | ConvertTo-Json -Compress
    [IO.File]::WriteAllText($pointer, $script:expectedPointer, [Text.UTF8Encoding]::new($false))
}
function Add-Source([int]$index, [string]$kind) {
    $id = $ids[$index].ToLowerInvariant()
    $profile = [guid]::NewGuid()
    $path = Join-Path $profiles ($profile.ToString('N') + '.yaml')
    $old = '2024-01-01T00:00:00.0000000+00:00'
    $stream = [IO.File]::Open($path,'CreateNew','Write','None')
    try { $stream.Write([Text.Encoding]::UTF8.GetBytes('mode: direct')) } finally { $stream.Dispose() }
    $drafts[$index] = @{ Path = $path; Original = (Get-FileHash -LiteralPath $path).Hash }
    Sql @"
BEGIN IMMEDIATE;
INSERT INTO proxy_profiles(profile_id,name,engine_id,is_active,revision,created_at,updated_at)
 VALUES ('$profile','native-$index','mihomo',0,1,'$old','$old');
INSERT INTO proxy_subscriptions(subscription_id,name,profile_id,protected_url,download_route,last_updated_at,created_at,updated_at)
 VALUES ('$id','native-$index','$profile','$($sealed[$kind])',0,'$old','$old','$old');
COMMIT;
"@
}
function Wait-Native([int]$index, [string]$executor, [string]$state, [string]$previous = '') {
    $where = "TaskId='$($ids[$index])'"
    if ($previous) { $where += " AND OperationId<>'$([guid]::Parse($previous).ToString('D').ToUpperInvariant())'" }
    $until = [DateTime]::UtcNow.AddSeconds(145)
    do {
        $result = Sql "SELECT ExecutorId || ':' || State FROM p4_task_claims WHERE $where"
        if ($result -and $result -notlike '*:Pending') { break }
        if ([DateTime]::UtcNow -gt $until) { throw "No terminal native claim for $index." }
        Start-Sleep -Seconds 2
    } while ($true)
    if ($result -cne ($executor + ':' + $state)) { throw "Unexpected native claim for $index ($result)." }
    if ($state -eq 'Failed' -and (Test-Path -LiteralPath $diagnostic)) {
        $events = [IO.File]::ReadAllText($diagnostic)
        if ($events -match 'httpbingo|/base64/' -or $events.Contains($sealed.valid) -or $events.Contains($sealed.invalid)) {
            throw 'A scheduled diagnostic included a protected source.'
        }
    }
    $operation = Sql "SELECT OperationId FROM p4_task_claims WHERE $where"
    $id = $ids[$index].ToLowerInvariant()
    $path = $drafts[$index].Path
    $receipt = Sql "SELECT COALESCE(last_draft_refresh_operation_id,'') FROM proxy_subscriptions WHERE subscription_id='$id' AND pending_draft_operation_id IS NULL"
    if ($state -eq 'Completed') {
        $bound = Sql "SELECT COUNT(*) FROM proxy_subscriptions s JOIN p4_task_claims c ON c.TaskId=s.subscription_id COLLATE NOCASE WHERE s.subscription_id='$id' AND c.OperationId='$operation' AND s.last_draft_executor=c.ExecutorId AND s.last_draft_slot=c.SlotUtc AND s.pending_draft_executor IS NULL AND s.pending_draft_slot IS NULL"
        if ($bound -ne 1) { throw 'Scheduled draft receipt changed owner or slot.' }
        $text = [IO.File]::ReadAllText($path)
        if ($receipt -cne $operation.ToLowerInvariant() -or
            !$text.StartsWith('# RelaxKonOS draft refresh ' + ([guid]$operation).ToString('N')) -or
            !$text.Contains('MATCH,DIRECT') -or !$text.Contains('geo-auto-update: false')) { throw 'Native draft or receipt mismatch.' }
    } elseif ($receipt -cne '' -or (Get-FileHash -LiteralPath $path).Hash -cne $drafts[$index].Original) {
        throw 'Failed validation modified a draft or receipt.'
    }
}
function Set-TestPolicy([int[]]$indices) {
    $script:grant = ConvertTo-Json -Compress -InputObject @($ids[$indices])
    $policy.SetValue('SubscriptionRefresh', $script:grant, 'String')
}
try {
    Write-FixtureLedger
    Add-Source 0 valid
    Add-Source 1 invalid
    Add-Source 2 valid
    Add-Source 3 valid
    Sql 'CREATE TABLE IF NOT EXISTS p4_task_claims (TaskId TEXT NOT NULL,SlotUtc INTEGER NOT NULL,ExecutorId TEXT NOT NULL,OperationId TEXT NOT NULL UNIQUE,State TEXT NOT NULL CHECK(State IN (''Pending'',''Completed'',''Failed'')),PRIMARY KEY(TaskId, SlotUtc))'
    Set-TestPolicy @(0,1)
    Start-Service $worker
    Wait-Native 0 'mihomo.draft.offline' 'Completed'
    Wait-Native 1 'mihomo.fetch.offline' 'Failed'
    if ((Get-Service $core).Status -ne 'Stopped' -or !(Select-String -LiteralPath $diagnostic -Quiet -SimpleMatch 'Mihomo rejected the downloaded subscription configuration.')) {
        throw 'Missing native rejection evidence or Core running.'
    }
    $first = (Get-FileHash -LiteralPath $drafts[0].Path).Hash
    'PASS offline HTTPS, protected source, native success, native rejection and unchanged invalid draft'
    Stop-Service $worker
    $ledger.ExecutableSha256 = '0' * 64
    Write-FixtureLedger
    Set-TestPolicy @(2)
    Start-Service $worker
    Wait-Native 2 'mihomo.fetch.offline' 'Failed'
    if (!(Select-String -LiteralPath $diagnostic -Quiet -SimpleMatch 'Scheduled subscription draft failed (proxy.runtime_integrity_failed).')) {
        throw 'Failure did not identify the checker digest mismatch.'
    }
    'PASS mismatched checker digest prevented publication'
    Stop-Service $worker
    $ledger.ExecutableSha256 = $digest
    Write-FixtureLedger
    $firstSlot = Sql "SELECT SlotUtc FROM p4_task_claims WHERE TaskId='$($ids[0])'"
    # Regrant only while the original slot is still current and has time for startup.
    if ([DateTimeOffset]::UtcNow.ToUnixTimeSeconds() -lt ($firstSlot + 3420)) { Set-TestPolicy @(0,3) }
    else { Set-TestPolicy @(3) }
    Start-Service $worker
    Start-Service $core
    Wait-Native 3 'mihomo.draft.core' 'Completed'
    if ((Sql 'SELECT COUNT(*) FROM p4_task_claims') -ne 4 -or (Sql 'SELECT COUNT(*) FROM proxy_profiles WHERE is_active=1') -ne 0 -or
        (Get-FileHash -LiteralPath $drafts[0].Path).Hash -cne $first -or (Test-Path -LiteralPath $active) -or
        (Get-ChildItem -LiteralPath $profiles -Filter '.draft-*' -Force)) { throw 'Unexpected replay or activation.' }
    $until = [DateTime]::UtcNow.AddSeconds(45)
    do {
        try {
            if ((Invoke-RestMethod -NoProxy -Uri ($record.listenUrl + '/healthz') -TimeoutSec 5).status -eq 'healthy') { break }
        } catch { }
        if ([DateTime]::UtcNow -ge $until) { throw 'Core did not become healthy.' }
        Start-Sleep -Seconds 2
    } while ($true)
    'PASS Core healthy after importing a separate draft and preserving the original slot and inactive configuration'
    # Advance just the two disposable subscriptions by one interval, preserving the
    # real operation IDs, receipts and files. Do not change the machine clock.
    Stop-Service $core
    Stop-Service $worker
    $prior = @{}
    foreach ($i in 0,3) {
        $task = $ids[$i]
        $prior[$i] = Sql "SELECT OperationId FROM p4_task_claims WHERE TaskId='$task' AND State='Completed'"
        if (!$prior[$i]) { throw 'Missing original receipt.' }
        Sql @"
BEGIN IMMEDIATE;
UPDATE p4_task_claims SET SlotUtc=SlotUtc-3600 WHERE OperationId='$($prior[$i])';
UPDATE proxy_subscriptions SET last_draft_slot=last_draft_slot-3600,last_updated_at='2024-01-01T00:00:00.0000000+00:00' WHERE subscription_id=lower('$task');
COMMIT;
"@
    }
    Set-TestPolicy @(3)
    Start-Service $worker
    Wait-Native 3 'mihomo.draft.offline' 'Completed' $prior[3]
    Stop-Service $worker
    Set-TestPolicy @(0)
    Start-Service $core
    Wait-Native 0 'mihomo.draft.core' 'Completed' $prior[0]
    foreach ($i in 0,3) {
        $old = $prior[$i]
        $task = $ids[$i]
        if ((Sql "SELECT COUNT(*) FROM p4_task_claims a JOIN p4_task_claims b ON a.TaskId=b.TaskId WHERE a.TaskId='$task' AND a.OperationId='$old' AND a.State='Completed' AND b.State='Completed' AND b.SlotUtc>a.SlotUtc AND a.ExecutorId<>b.ExecutorId") -ne 1) {
            throw 'Expected one terminal handoff with an intact prior operation.'
        }
    }
    if ((Sql 'SELECT COUNT(*) FROM p4_task_claims') -ne 6 -or (Sql 'SELECT COUNT(*) FROM proxy_profiles WHERE is_active=1') -ne 0 -or
        (Test-Path -LiteralPath $active) -or (Get-ChildItem -LiteralPath $profiles -Filter '.draft-*' -Force)) {
        throw 'Handoff left extra slots, staged files or an active profile.'
    }
    'PASS offline-to-Core and Core-to-offline handoff, two verified drafts and intact prior claims'
} finally {
    Stop-Service $core
    Stop-Service $worker
    if ((Get-FileHash -LiteralPath $checker).Hash -cne $digest -or (Get-Process mihomo -ErrorAction SilentlyContinue) -or
        (Get-ChildItem -LiteralPath $engine -Force -Recurse -Attributes ReparsePoint) -or
        ((Get-Item -LiteralPath $engine).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        ([IO.File]::GetAttributes($pointer) -band [IO.FileAttributes]::ReparsePoint) -or
        [IO.File]::ReadAllText($pointer) -cne $script:expectedPointer) {
        throw 'Unexpected fixture state. Retaining runtime files.'
    }
    [IO.File]::Delete($pointer)
    [IO.File]::Delete($checker)
    foreach ($path in $release,"$engine\versions",$runtimeData,$engine) { [IO.Directory]::Delete($path,$false) }
}
