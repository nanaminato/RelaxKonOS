#Requires -Version 7.6
#Requires -RunAsAdministrator
# Fresh disposable WindowsSystem VM only. Probe the uninstaller without authorizing a removal.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^rki-[a-f0-9]{32}$')][string]$ExpectedInstallationId,
    [Parameter(Mandatory)][string]$Bundle,
    [switch]$ConfirmMachineChanges
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$data = Join-Path $env:ProgramData 'RelaxKonOS'
$record = Get-Content -LiteralPath "$data\install-state.json" -Raw | ConvertFrom-Json
$dir = Join-Path $data 'server'
if (!$ConfirmMachineChanges -or $record.installationId -cne $ExpectedInstallationId -or !$record.installed -or
    $record.mode -ne 'windowsSystem' -or $record.guardianEnabled -ne $false -or $record.dataRoot -ne $data -or
    $record.version -cnotmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$' -or $record.listenUrl -notmatch '^https://127\.0\.0\.1:\d+$' -or
    (Test-Path 'HKLM:\SOFTWARE\Policies\RelaxKonOS') -or (Get-Service 'RelaxKonOSComponent-*' -ErrorAction SilentlyContinue)) {
    throw 'Expected a disposable loopback installation with no policy, Guardian or component services.'
}
foreach ($path in $data,$dir,"$dir\managed-certificates") {
    $item = Get-Item -LiteralPath $path -Force
    if (!$item.PSIsContainer -or $item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe data path.' }
}
$exe = "$env:ProgramFiles\RelaxKonOS\versions\$($record.version)\server\RelaxKonOS.Server.exe"
if ((Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath "$Bundle\payload\windows\server\RelaxKonOS.Server.exe").Hash -or
    (Get-ChildItem -LiteralPath "$dir\managed-certificates" -Force)) { throw 'Wrong bundle or certificate state.' }
$writers = 'RelaxKonOSServer','RelaxKonOSCertificateRenewal','RelaxKonOSSubscriptionRefresh', 'RelaxKonOSTunnelWatch'
function Assert-Quiescent {
    foreach ($service in $writers) {
        if ((Get-Service $service).Status -ne 'Stopped') { throw 'A ledger writer is active.' }
    }
}
function Assert-Review([bool]$allowed) {
    Assert-Quiescent
    $reply = @(& $exe check-data-purge $dir)
    if ($allowed) {
        if ($LASTEXITCODE -ne 0 -or $reply.Count -ne 1 -or $reply[0] -cne 'purge-check-ok') { throw 'Unexpected rejection.' }
    } elseif ($LASTEXITCODE -ne 66 -or $reply.Count -ne 1 -or $reply[0] -cnotmatch '^purge-blocked( (retained|unresolved)=[a-z.-]{1,64}){1,64}$') {
        throw 'Expected one purge refusal with blocker IDs.'
    }
}
$certFile = "$dir\certificate-operations.json"
$scanFile = "$dir\certificate-renewal-runs.json"
$webFile = "$dir\webserver-operations.json"
foreach ($file in $certFile,$scanFile,$webFile) {
    if (Test-Path -LiteralPath $file) { throw 'Ledger already exists.' }
}
Assert-Review $true
$helper = Get-Process -Id (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSPrivilegedHelper'").ProcessId
$before = (Get-FileHash -LiteralPath "$data\install-state.json").Hash
function Test-Receipt([string]$path, $recordToWrite, [bool]$allowed, [scriptblock]$next) {
    $bytes = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject @($recordToWrite) -Depth 6 -Compress))
    $stream = [IO.File]::Open($path, 'CreateNew', 'Write', 'None')
    try { $stream.Write($bytes); $stream.Flush($true) } finally { $stream.Dispose() }
    $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
    try {
        Assert-Review $allowed
        if ($next) { & $next }
    } finally {
        Assert-Quiescent
        if (((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-FileHash -LiteralPath $path).Hash -cne $digest) { throw 'Test evidence changed.' }
        Remove-Item -LiteralPath $path -Force
    }
}
$now = [DateTimeOffset]::UtcNow.ToString('O')
$id = [guid]::NewGuid().ToString('D')
$cert = @{operationId=$id;certificateId=[guid]::NewGuid().ToString('D');kind='renew';idempotencyKey='fixture-renew';
    state='succeeded';stage='succeeded';completedAt=$now;startedAt=$now;problemCode=''}
$scan = @{Id=[guid]::NewGuid().ToString('D');Scheduled=$true;StartedAt=$now;Operations=@($id);Rejected=0}
$web = @{operationId=[guid]::NewGuid().ToString('D');instanceId='nginx';kind='reload';idempotencyKey='fixture-reload';
    state='succeeded';stage='succeeded';completedAt=$now;startedAt=$now;problemCode=''}
Test-Receipt $certFile ($cert + @{nginxRenewal=@{version=[guid]::NewGuid().ToString('N')}}) $false {
    $blocked = $false
    try {
        # No -NonInteractive switch. A missed check must not imply consent to uninstall.
        & "$Bundle\deployment\bootstrap\Uninstall-RelaxKonOS.ps1" -Mode windowsSystem -Language en-US -ExpectedInstallationId $ExpectedInstallationId -RemoveData -ConfirmRemoveData
    } catch {
        if ($_.Exception.Message -cne 'purge-blocked unresolved=certificates.operations. Data was preserved.') { throw }
        $blocked = $true
    }
    if (!$blocked -or $helper.HasExited -or (Get-FileHash -LiteralPath "$data\install-state.json").Hash -ne $before) {
        throw 'Uninstall did not preserve the helper and installation.'
    }
}
'PASS pending deployment blocked CLI and uninstaller before service removal'
Test-Receipt $scanFile ($scan + @{CompletedAt=$now}) $false
Test-Receipt $certFile $cert $true {
    Test-Receipt $scanFile $scan $false
    Test-Receipt $scanFile ($scan + @{CompletedAt=$now}) $true {
        Test-Receipt $webFile ($web + @{nativeReceiptRetirementPending=$true}) $false
        Test-Receipt $webFile $web $true
    }
}
Assert-Review $true
'PASS missing renewal, open scan and pending retirement blocked. Terminal and empty ledgers allowed.'
