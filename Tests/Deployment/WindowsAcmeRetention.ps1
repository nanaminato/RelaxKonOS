#Requires -Version 7.6
#Requires -RunAsAdministrator
# Disposable loopback VM only. Run immediately after the dedicated ACME fixture.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^rki-[a-f0-9]{32}$')][string]$ExpectedInstallationId,
    [Parameter(Mandatory)][string]$Bundle,
    [Parameter(Mandatory)][guid]$CertificateId,
    [switch]$ConfirmMachineChanges
)
$ErrorActionPreference = 'Stop'
if ((Get-Process -Id $PID).Modules.ModuleName -contains 'e_sqlite3.dll') {
    throw 'Run retention in a fresh PowerShell process, separate from the ACME fixture.'
}
$worker = 'RelaxKonOSCertificateRenewal'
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
    (Get-Content -Raw -LiteralPath $module | ConvertFrom-Json).enabledIds -notcontains 'relaxkonos.certificates' -or
    (Test-Path -LiteralPath $policyPath) -or ([IO.File]::GetAttributes($dbFile) -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Expected a fresh system installation with bundled certificates and no machine policy or Guardian.'
}
$server = Join-Path $env:ProgramFiles "RelaxKonOS\versions\$($record.version)\server"
$exe = Join-Path $server 'RelaxKonOS.Server.exe'
if ((Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath "$Bundle\payload\windows\server\RelaxKonOS.Server.exe").Hash) {
    throw 'Wrong bundle.'
}
$storage = "$data\server\managed-certificates"
$dir = Join-Path $storage $CertificateId.ToString('D')
$scans = "$data\server\certificate-renewal-runs.json"
$ledger = "$data\server\certificate-operations.json"
$versions = @(Get-ChildItem "$dir\versions" -Directory -Force)
$current = Get-Content "$dir\current.json" -Raw | ConvertFrom-Json
$entries = @(Get-Content $ledger -Raw | ConvertFrom-Json)
$daily = @(Get-Content $scans -Raw | ConvertFrom-Json)
$policy = (Get-Content "$server\appsettings.renewal.json" -Raw | ConvertFrom-Json).Certificate
if ($entries.Count -ne 1 -or $entries[0].state -ne 'succeeded' -or $entries[0].certificateId -ne $CertificateId -or
    $entries[0].kind -ne 'renew' -or $daily.Count -ne 1 -or $daily[0].Operations.Count -ne 1 -or
    $daily[0].Operations[0] -ne $entries[0].operationId -or $current.id -ne $CertificateId -or
    $current.primaryDomain -ne 'renewal.mb05.test' -or $current.contactEmail -ne 'fixture@example.test' -or
    $versions.Count -ne 2 -or $current.version -notin $versions.Name -or
    $policy.DirectoryUrl -cne 'https://127.0.0.1:14000/dir' -or !$policy.DirectoryRootDer -or
    (Get-Process pebble* -ErrorAction SilentlyContinue)) { throw 'Expected a completed ACME fixture.' }
function Get-FixtureFiles {
    $files = @{}
    foreach ($item in @(Get-Item $storage,$scans,$ledger -Force) + @(Get-ChildItem -LiteralPath $storage -Force -Recurse)) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe certificate path.' }
        if (!$item.PSIsContainer) { $files[$item.FullName] = (Get-FileHash -LiteralPath $item.FullName).Hash }
    }
    return $files
}
$before = Get-FixtureFiles
function Assert-FixtureFiles {
    $after = Get-FixtureFiles
    if ($before.Count -ne $after.Count) { throw 'Certificate file inventory changed.' }
    foreach ($path in $before.Keys) {
        if ($before[$path] -cne $after[$path]) { throw 'Certificate material or receipt changed.' }
    }
}
function Assert-Guard {
    $result = & $exe check-data-purge "$data\server"
    if ($LASTEXITCODE -ne 66 -or $result) { throw 'Purge guard did not reject fixture.' }
}
Assert-Guard
$uninstall = Join-Path $Bundle 'deployment\bootstrap\Uninstall-RelaxKonOS.ps1'
$arguments = @{Mode='windowsSystem'; Language='en-US'; ExpectedInstallationId=$ExpectedInstallationId; NonInteractive=$true}
$live = @(Get-CimInstance Win32_Service -Filter "Name='$core' OR Name='$worker'")
if ($live.Count -ne 2 -or $live.State -contains 'Stopped') { throw 'Core and worker must be running.' }
try {
    & $uninstall @arguments -RemoveData -ConfirmRemoveData
    throw 'Purge unexpectedly accepted.'
} catch {
    if ($_.Exception.Message -notlike '*Pending operations or unreadable host database*') { throw }
}
foreach ($process in $live) {
    if (!$process.ProcessId -or $process.ProcessId -ne (Get-CimInstance Win32_Service -Filter "Name='$($process.Name)'").ProcessId) {
        throw 'Purge interrupted service.'
    }
}
Assert-FixtureFiles
'PASS purge refused before service interruption'
& $uninstall @arguments
if ((Get-Service $core,$worker -ErrorAction SilentlyContinue) -or (Test-Path $exe)) { throw 'Services or payload remain.' }
Assert-FixtureFiles
'PASS retained account, both versions and operation receipts'
& "$Bundle\deployment\bootstrap\Install-RelaxKonOS.ps1" -Mode windowsSystem -NetworkProfile local -ServerPort ([uri]$record.listenUrl).Port -Language en-US -GuardianEnabled false -BundlePath $Bundle -NonInteractive
$state = Get-Content -Raw "$data\install-state.json" | ConvertFrom-Json
if (!$state.installed -or $state.installationId -cne $ExpectedInstallationId -or $state.version -cne $record.version -or
    $state.listenUrl -ne $record.listenUrl -or (Get-Service $worker).Status -ne 'Running') { throw 'Wrong reinstallation.' }
foreach ($file in 'appsettings.host.json','appsettings.renewal.json') {
    $restored = (Get-Content "$server\$file" -Raw | ConvertFrom-Json).Certificate
    foreach ($key in 'DirectoryUrl','DirectoryRootDer','StorageRoot','ChallengeRoot') {
        if ($restored.$key -cne $policy.$key) { throw 'Retained CA policy changed.' }
    }
}
Start-Sleep -Seconds 75
if ((Invoke-RestMethod -NoProxy -Uri ($record.listenUrl + '/healthz') -TimeoutSec 5).status -ne 'healthy') { throw 'Unhealthy Core.' }
Assert-FixtureFiles
Assert-Guard
"PASS same installation, private CA policy and $($before.Count) unchanged files after reinstallation"
