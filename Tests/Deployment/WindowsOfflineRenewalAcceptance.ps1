#Requires -Version 7.2
#Requires -RunAsAdministrator
# Use only on a fresh, isolated system installation. Stop Core before its
# first scheduled scan. A completed run starts Core again to check handback.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^rki-[a-f0-9]{32}$')][string]$ExpectedInstallationId,
    [switch]$ConfirmMachineChanges
)

$ErrorActionPreference = 'Stop'
$data = Join-Path $env:ProgramData 'RelaxKonOS'
$schedule = Join-Path $data 'server\certificate-renewal-runs.json'
$modules = Join-Path $data 'server\module-management\state.json'
$record = Get-Content -Raw -LiteralPath (Join-Path $data 'install-state.json') | ConvertFrom-Json
if (!$ConfirmMachineChanges -or $record.installationId -cne $ExpectedInstallationId -or
    !$record.installed -or $record.mode -ne 'windowsSystem' -or $record.guardianEnabled -ne $false -or
    $record.dataRoot -ne $data -or $record.listenUrl -notmatch '^http://127\.0\.0\.1:[0-9]+$' -or
    (Get-Service RelaxKonOSServer).Status -ne 'Stopped' -or
    (Get-Content -Raw -LiteralPath $modules | ConvertFrom-Json).enabledIds -notcontains 'relaxkonos.certificates' -or
    (Test-Path -LiteralPath $schedule)) {
    throw 'Expected a fresh stopped loopback system installation without Guardian or previous scans.'
}
$worker = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSCertificateRenewal'"
if ($worker.State -ne 'Running' -or !$worker.ProcessId -or $worker.StartName -ne 'NT AUTHORITY\LocalService') {
    throw 'Expected an active dedicated renewal service.'
}
$original = Get-Process -Id $worker.ProcessId
$before = (Get-FileHash -LiteralPath $modules).Hash
$deadline = [DateTime]::UtcNow.AddMinutes(17)
do {
    Start-Sleep -Seconds 4
    if ($original.HasExited -or (Get-Service RelaxKonOSServer).Status -ne 'Stopped') {
        throw 'Worker exited or Core started during the offline check.'
    }
    if (Test-Path -LiteralPath $schedule) {
        $runs = @(Get-Content -Raw -LiteralPath $schedule | ConvertFrom-Json)
        if ($runs.Count -ne 1 -or !$runs[0].Scheduled -or $runs[0].Operations.Count -ne 0 -or
            $runs[0].Rejected -ne 0 -or [guid]$runs[0].Id -eq [guid]::Empty) { throw 'Unexpected scheduled record.' }
        if ($runs[0].CompletedAt) { break }
    }
    if ([DateTime]::UtcNow -ge $deadline) { throw 'No completed offline scan within 17 minutes.' }
} while ($true)
if ((Get-FileHash -LiteralPath $modules).Hash -cne $before) { throw 'Offline scan changed module selection.' }
$receipt = (Get-FileHash -LiteralPath $schedule).Hash
Write-Output 'PASS one offline scheduled scan without Core, certificate requests or module changes'
Start-Service RelaxKonOSServer
$until = [DateTime]::UtcNow.AddSeconds(60)
do {
    try {
        if ((Invoke-RestMethod -NoProxy -Uri ($record.listenUrl + '/healthz') -TimeoutSec 5).status -eq 'healthy') { break }
    } catch { }
    if ([DateTime]::UtcNow -ge $until) { throw 'Core did not become healthy.' }
    Start-Sleep -Seconds 2
} while ($true)
# Core's first scheduled attempt is delayed by one minute.
Start-Sleep -Seconds 75
if ($original.HasExited -or (Get-FileHash -LiteralPath $schedule).Hash -cne $receipt -or
    (Invoke-RestMethod -NoProxy -Uri ($record.listenUrl + '/healthz') -TimeoutSec 5).status -ne 'healthy') {
    throw 'Unexpected replay, service exit or loss of health after handback.'
}
Write-Output 'PASS Core healthy after handback with unchanged scan receipt and renewal process'
