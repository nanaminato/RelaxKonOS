#Requires -Version 7.2
#Requires -RunAsAdministrator
# Fresh disposable WindowsSystem VM only. Temporarily configure this Core
# service, restore its default and exercise the installed offline inspector.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^rki-[a-f0-9]{32}$')][string]$ExpectedInstallationId,
    [Parameter(Mandatory)][string]$Bundle,
    [switch]$ConfirmMachineChanges
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$data = Join-Path $env:ProgramData 'RelaxKonOS'
$dir = Join-Path $data 'server'
$record = Get-Content -Raw -LiteralPath "$data\install-state.json" | ConvertFrom-Json
$core = 'RelaxKonOSServer'
$key = "HKLM:\SYSTEM\CurrentControlSet\Services\$core"
$base = Join-Path $dir 'custom'
$root = Join-Path $base 'history'
if (!$ConfirmMachineChanges -or $record.installationId -cne $ExpectedInstallationId -or !$record.installed -or
    $record.mode -ne 'windowsSystem' -or $record.guardianEnabled -ne $false -or $record.dataRoot -ne $data -or
    $record.version -cnotmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$' -or
    $record.listenUrl -notmatch '^http://127\.0\.0\.1:\d+$' -or (Test-Path -LiteralPath $base) -or
    ((Get-Item -LiteralPath $key).GetValueNames() -contains 'Environment') -or
    (Test-Path 'HKLM:\SOFTWARE\Policies\RelaxKonOS')) { throw 'Expected a fresh isolated loopback installation.' }
$exe = "$env:ProgramFiles\RelaxKonOS\versions\$($record.version)\server\RelaxKonOS.Server.exe"
if ((Get-FileHash $exe).Hash -cne (Get-FileHash "$Bundle\payload\windows\server\RelaxKonOS.Server.exe").Hash) {
    throw 'Installation differs from test package.'
}
function Assert-PlainDirectory([string]$path) {
    $item = Get-Item -LiteralPath $path -Force
    if (!$item.PSIsContainer -or $item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe directory.' }
}
function Get-ServiceProcess([string]$name) {
    $service = Get-CimInstance Win32_Service -Filter "Name='$name'"
    if (!$service.ProcessId -or $service.State -ne 'Running') { throw "Service unavailable $name" }
    $service.ProcessId
}
function Restart-TestCore {
    $old = Get-ServiceProcess $core
    Restart-Service $core
    $until = [DateTime]::UtcNow.AddSeconds(60)
    do {
        try {
            if ((Invoke-RestMethod -NoProxy -Uri ($record.listenUrl + '/healthz') -TimeoutSec 4).status -eq 'healthy') { break }
        } catch { }
        if ([DateTime]::UtcNow -gt $until) { throw 'Core unavailable after restart.' }
        Start-Sleep -Seconds 1
    } while ($true)
    if ($old -eq (Get-ServiceProcess $core)) { throw 'Core process did not change.' }
}
function Assert-Review([bool]$allowed) {
    $result = @(& $exe check-data-purge $dir)
    if ($allowed) {
        if ($LASTEXITCODE -ne 0 -or $result.Count -ne 1 -or $result[0] -cne 'purge-check-ok') { throw 'Unexpected rejection.' }
    } elseif ($LASTEXITCODE -ne 66 -or $result.Count -ne 1 -or $result[0] -cne 'purge-blocked retained=application-deployments.state') {
        throw 'Expected one purge refusal with blocker IDs.'
    }
}

Assert-PlainDirectory $data
Assert-PlainDirectory $dir
Assert-Review $true
$helper = Get-ServiceProcess 'RelaxKonOSPrivilegedHelper'
$values = @('ApplicationDeployments__RootDirectory=data/custom/history','BackupRecovery__RootDirectory=data/custom/backups')
New-ItemProperty -LiteralPath $key -Name Environment -PropertyType MultiString -Value $values | Out-Null
try {
    Restart-TestCore
} finally {
    $current = @((Get-Item -LiteralPath $key).GetValue('Environment'))
    if ($current.Count -ne 2 -or $current[0] -cne $values[0] -or $current[1] -cne $values[1]) { throw 'Service settings changed.' }
    Remove-ItemProperty -LiteralPath $key -Name Environment
    Restart-TestCore
}
$running = Get-ServiceProcess $core
Assert-Review $true
foreach ($path in $base,$root) {
    if (!(Test-Path -LiteralPath $path)) { New-Item -ItemType Directory -Path $path | Out-Null }
    Assert-PlainDirectory $path
}
function Assert-RetainedFixture([string]$fixture) {
    $file = [IO.File]::Open($fixture, 'CreateNew', 'Write', 'None')
    try { $file.Write([Text.Encoding]::UTF8.GetBytes('fixture')) } finally { $file.Dispose() }
    $hash = (Get-FileHash $fixture).Hash
    Assert-Review $false
    try {
        & "$Bundle\deployment\bootstrap\Uninstall-RelaxKonOS.ps1" -Mode windowsSystem -NonInteractive -Language en-US -ExpectedInstallationId $ExpectedInstallationId -RemoveData -ConfirmRemoveData
        throw 'Purge accepted retained business data.'
    } catch {
        if ($_.Exception.Message -cne 'purge-blocked retained=application-deployments.state. Data was preserved.') { throw }
    }
    if ($running -ne (Get-ServiceProcess $core) -or $helper -ne (Get-ServiceProcess 'RelaxKonOSPrivilegedHelper') -or
        (Get-FileHash $fixture).Hash -cne $hash) { throw 'Unexpected change during refusal.' }
}
foreach ($backup in (Join-Path $dir 'backup-recovery'), (Join-Path $base 'backups')) {
    $created = !(Test-Path -LiteralPath $backup)
    if ($created) { New-Item -ItemType Directory -Path $backup | Out-Null }
    Assert-PlainDirectory $backup
    $manifest = Join-Path $backup 'manifests.json'
    Assert-RetainedFixture $manifest
    Remove-Item -LiteralPath $manifest
    if ($created) { [IO.Directory]::Delete($backup) }
    Assert-Review $true
}
"PASS default and previous backup roots independently blocked purge before shutdown, Core $running Helper $helper"
$catalog = Join-Path $root 'catalog.json'
Assert-RetainedFixture $catalog
$hash = (Get-FileHash $catalog).Hash
"PASS custom deployment root survived configuration reset, blocked purge before shutdown, Core $running Helper $helper"

# Leave the test installation running for the caller's final verified purge.
& "$Bundle\deployment\bootstrap\Uninstall-RelaxKonOS.ps1" -Mode windowsSystem -Language en-US -NonInteractive -InstallRoot "$env:ProgramFiles\RelaxKonOS" -DataRoot $data -ExpectedInstallationId $ExpectedInstallationId *>&1 | ForEach-Object {
    if ("$_".StartsWith('uninstall-execution ')) {
        $receipt = "$_".Substring('uninstall-execution '.Length) | ConvertFrom-Json
        if (!$receipt.succeeded -or $receipt.completed.Count -ne 4) { throw 'Invalid retention receipt.' }
        "PASS retained uninstall $($receipt.planId)"
    }
}
if (!$receipt.succeeded -or (Get-Service -Name 'RelaxKonOS*' -ErrorAction SilentlyContinue) -or
    (Test-Path "$env:ProgramFiles\RelaxKonOS") -or (Get-FileHash $catalog).Hash -cne $hash) {
    throw 'Expected programs removed and test file retained.'
}
& "$Bundle\deployment\bootstrap\Install-RelaxKonOS.ps1" -Mode windowsSystem -Language en-US -NonInteractive -BundlePath $Bundle -ServerPort ([uri]$record.listenUrl).Port -NetworkProfile local -CertificateMode none -GuardianEnabled false -AutoStart true *> $null
$restored = Get-Content -Raw -LiteralPath "$data\install-state.json" | ConvertFrom-Json
if (!$restored.installed -or $restored.installationId -cne $ExpectedInstallationId -or $restored.version -cne $record.version -or
    $restored.listenUrl -cne $record.listenUrl -or (Get-FileHash $catalog).Hash -cne $hash -or
    (Invoke-RestMethod -Uri ($record.listenUrl + '/healthz') -NoProxy -TimeoutSec 10).status -ne 'healthy') {
    throw 'Retained reinstall failed.'
}
Assert-Review $false
'PASS stable identity and preserved deployment root still blocked purge after reinstall'
Remove-Item -LiteralPath $catalog
[IO.Directory]::Delete($root)
[IO.Directory]::Delete($base)
Assert-Review $true
'PASS empty custom deployment storage cleared the blocker'
