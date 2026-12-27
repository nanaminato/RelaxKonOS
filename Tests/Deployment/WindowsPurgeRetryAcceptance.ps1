[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Bundle,
    [switch] $ConfirmMachineChanges
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (!$ConfirmMachineChanges -or !([Security.Principal.WindowsPrincipal]$identity).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Requires a disposable, empty Windows VM and explicit confirmation.' }
$program = Join-Path $env:ProgramFiles 'RelaxKonOS'
$data = Join-Path $env:ProgramData 'RelaxKonOS'
$components = Join-Path $env:ProgramData 'RelaxKonOS-Components'
foreach ($path in @($program,$data,$components)) {
    if (Test-Path -LiteralPath $path) { throw "Expected an unused path $path" }
}
if (Get-Service -Name 'RelaxKonOS*' -ErrorAction SilentlyContinue) { throw 'Unexpected service registration.' }
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()
$options = @{ Mode='windowsSystem'; Language='en-US'; InstallRoot=$program; DataRoot=$data; NonInteractive=$true }
function Assert-CoreHealth {
    $deadline = [DateTime]::UtcNow.AddSeconds(50)
    while ([DateTime]::UtcNow -lt $deadline) {
        try {
            if ((Invoke-RestMethod -Uri "http://127.0.0.1:$port/healthz" -TimeoutSec 3).status -eq 'healthy') { return }
        } catch { }
        Start-Sleep -Milliseconds 500
    }
    throw 'Core health failed.'
}

$install = Join-Path $Bundle 'deployment\bootstrap\Install-RelaxKonOS.ps1'
$uninstall = Join-Path $Bundle 'deployment\bootstrap\Uninstall-RelaxKonOS.ps1'
$stateFile = Join-Path $data 'install-state.json'
function Install-TestRelease {
    & $install @options -BundlePath $Bundle -ServerPort $port -NetworkProfile local -CertificateMode none -GuardianEnabled false | Out-Null
    Assert-CoreHealth
    $state = Get-Content -Raw -LiteralPath $stateFile | ConvertFrom-Json
    if (!$state.installed -or $state.installationId -cnotmatch '^rki-[0-9a-f]{32}$' -or $state.mode -ne 'windowsSystem' -or
        $state.listenUrl -ne "http://127.0.0.1:$port" -or $state.guardianEnabled -or
        $state.installRoot -ne $program -or $state.dataRoot -ne $data) { throw 'Unexpected installation.' }
    return $state
}
function Read-HostIdentity([string] $Path) {
    $config = Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json
    $id = [guid]::ParseExact($config.Observability.InstanceId, 'D')
    if ($id -eq [guid]::Empty -or !$config.Jwt.Secret -or !$config.Observability.AuditHmacKey) { throw 'Incomplete host identity.' }
    return $id, $config.Jwt.Secret, $config.Observability.AuditHmacKey
}
function Assert-SameIdentity([string] $Path) {
    $current = Read-HostIdentity $Path
    if ($current[0] -ne $identity[0] -or $current[1] -cne $identity[1] -or $current[2] -cne $identity[2]) {
        throw 'Installation identity changed.'
    }
}
function Assert-Detached {
    if ((Get-Service -Name 'RelaxKonOS*' -ErrorAction SilentlyContinue) -or (Test-Path -LiteralPath $program)) {
        throw 'Platform programs or registrations remain.'
    }
}
$first = Install-TestRelease
$settings = Join-Path $program ('versions\' + $first.version + '\server\appsettings.host.json')
$identity = Read-HostIdentity $settings
$deployment = Join-Path $data 'deployment'
[void][IO.Directory]::CreateDirectory($deployment)
if ((Get-Item -LiteralPath $deployment -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Invalid deployment directory.' }
$busy = Join-Path $deployment 'zz-purge-acceptance.lock'
$handle = [IO.File]::Open($busy, 'CreateNew', 'Write', 'Read')
$seen = [Collections.Generic.List[string]]::new()
try {
    & $uninstall @options -ExpectedInstallationId $first.installationId -RemoveData -ConfirmRemoveData | ForEach-Object {
        if ("$_".StartsWith('uninstall-execution ')) { $seen.Add("$_") }
    }
    throw 'Purge unexpectedly succeeded.'
} catch {
    # The coordinator rethrows a PowerShell error record after emitting its receipt.
    $cause = $_.Exception.GetBaseException()
    if ($cause -isnot [IO.IOException] -or ($cause.HResult -band 65535) -ne 32 -or
        !$cause.Message.Contains($busy)) { throw }
} finally { $handle.Dispose() }

if ($seen.Count -ne 1) { throw 'Missing failure receipt.' }
$failure = $seen[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
if ($failure.succeeded -ne $false -or $failure.completed[-1].targetId -ne 'platform.binaries' -or
    $failure.failed.Count -ne 1 -or $failure.failed[0].targetId -ne 'platform.data' -or
    $failure.notExecuted.Count -ne 0 -or !(Test-Path -LiteralPath $busy) -or
    (Test-Path -LiteralPath (Join-Path $data 'server'))) { throw 'Expected a partial purge with a failed final stage.' }
Assert-Detached
$retained = Get-Content -Raw -LiteralPath $stateFile | ConvertFrom-Json
if ($retained.installed -ne $false -or $retained.installationId -cne $first.installationId) { throw 'Retained record lost.' }
Assert-SameIdentity (Join-Path $deployment 'appsettings.host.json')
Write-Output "PASS partial purge $($failure.planId) failed at $($failure.failed[0].targetId) with sharing violation, retained identity intact"
$next = Install-TestRelease
if ($next.installationId -cne $first.installationId -or $next.version -cne $first.version) { throw 'Reinstall changed the installation.' }
Assert-SameIdentity $settings
Write-Output "PASS reinstalled $($first.installationId) with the same instance, JWT and audit identity, healthy"
$success = & $uninstall @options -ExpectedInstallationId $first.installationId -RemoveData -ConfirmRemoveData |
    Where-Object { "$_".StartsWith('uninstall-execution ') } |
    ForEach-Object { $_.Substring('uninstall-execution '.Length) | ConvertFrom-Json }
Assert-Detached
if ($success.succeeded -ne $true -or $success.planId -ceq $failure.planId -or
    $success.completed.Count -ne 5 -or $success.completed[-1].targetId -cne 'platform.data' -or
    (Test-Path -LiteralPath $data) -or (Test-Path -LiteralPath $components)) { throw 'Retry failed.' }
Write-Output "PASS fresh purge plan $($success.planId) completed all five steps, service registrations and roots absent"
