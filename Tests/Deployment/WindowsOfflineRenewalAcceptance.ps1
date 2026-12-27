#Requires -Version 7.2
#Requires -RunAsAdministrator
# Use only on a fresh, isolated system installation. Stop Core before its
# first scheduled scan. A completed run starts Core again to check handback.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^rki-[a-f0-9]{32}$')][string]$ExpectedInstallationId,
    [switch]$ConfirmMachineChanges,
    [switch]$ExerciseHandoff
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
        if ($runs.Count -ne 1 -or $runs[0].ExecutorId -cne 'certificate.offline' -or $runs[0].RejectedCertificates.Count -or
            !$runs[0].Scheduled -or $runs[0].Operations.Count -ne 0 -or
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

if (!$ExerciseHandoff) { return }

# Model interruption only on this test's empty scan. Both executors must be
# stopped. Replace the name atomically without writing through an existing link.
function Reset-TestScanCompletion([string]$expectedHash) {
    if ((Get-Service RelaxKonOSServer,RelaxKonOSCertificateRenewal | Where-Object Status -ne 'Stopped') -or
        ((Get-Item -LiteralPath $schedule).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-FileHash -LiteralPath $schedule).Hash -cne $expectedHash) { throw 'Unexpected fixture change.' }
    $json = [IO.File]::ReadAllText($schedule)
    $pattern = '"CompletedAt":"[^"]+"'
    if ([regex]::Matches($json, $pattern).Count -ne 1) { throw 'Expected one completed scan.' }
    $temp = "$schedule.$([guid]::NewGuid()).tmp"
    $file = [IO.File]::Open($temp, 'CreateNew', 'Write', 'None')
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes(($json -creplace $pattern, '"CompletedAt":null'))
        $file.Write($bytes, 0, $bytes.Length)
    } finally { $file.Dispose() }
    [IO.File]::Replace($temp, $schedule, [NullString]::Value)
}

function Wait-TestScanTransfer([string]$service, [string]$other, [string]$owner) {
    Start-Service $service
    $pidBefore = (Get-CimInstance Win32_Service -Filter "Name='$service'").ProcessId
    $until = [DateTime]::UtcNow.AddMinutes(5)
    do {
        Start-Sleep -Seconds 3
        if (!$pidBefore -or (Get-CimInstance Win32_Service -Filter "Name='$service'").ProcessId -ne $pidBefore -or
            (Get-Service $other).Status -ne 'Stopped') { throw 'Unexpected executor restart or overlap.' }
        $current = @(Get-Content -Raw -LiteralPath $schedule | ConvertFrom-Json)
        if ($current.Count -ne 1 -or $current[0].Id -cne $runs[0].Id -or !$current[0].Scheduled -or
            $current[0].StartedAt -ne $runs[0].StartedAt -or $current[0].Operations.Count -ne 0 -or
            $current[0].Rejected -ne 0 -or $current[0].RejectedCertificates.Count) { throw 'Scan identity or results changed.' }
        if ([DateTime]::UtcNow -ge $until) { throw "No handoff to $owner." }
    } until ($current[0].CompletedAt)
    if ($current[0].ExecutorId -cne $owner) { throw 'Wrong scan owner.' }
    Write-Output "PASS simulated interrupted scan $($runs[0].Id) completed by $owner PID $pidBefore"
}

$core = 'RelaxKonOSServer'
$offline = 'RelaxKonOSCertificateRenewal'
Stop-Service $core,$offline
try {
    Reset-TestScanCompletion $receipt
    Wait-TestScanTransfer $core $offline 'certificate.core'
    $receipt = (Get-FileHash -LiteralPath $schedule).Hash
    Stop-Service $core
    Reset-TestScanCompletion $receipt
    Wait-TestScanTransfer $offline $core 'certificate.offline'
} finally {
    Start-Service $core,$offline
}
if ((Get-FileHash -LiteralPath $modules).Hash -cne $before) { throw 'Transfer changed module selection.' }
