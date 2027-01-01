#Requires -Version 7.2
#Requires -RunAsAdministrator
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Baseline,
    [Parameter(Mandatory)][string] $Candidate,
    [switch] $ConfirmMachineChanges
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$program = Join-Path $env:ProgramFiles 'RelaxKonOS'
$data = Join-Path $env:ProgramData 'RelaxKonOS'
$state = Join-Path $data 'install-state.json'
$pfx = Join-Path $data 'server\certificates\bootstrap.pfx'
if (!$ConfirmMachineChanges -or (Test-Path -LiteralPath $program) -or (Test-Path -LiteralPath $data) -or
    (Get-Service -Name 'RelaxKonOS*' -ErrorAction SilentlyContinue) -or
    (Get-Process -Name 'RelaxKonOS*' -ErrorAction SilentlyContinue)) {
    throw 'Use a clean isolated VM and confirm machine changes.'
}
function Read-Version([string] $Root) {
    $manifest = Get-Content -LiteralPath (Join-Path $Root 'manifest.json') -Raw | ConvertFrom-Json
    if ($manifest.packageKind -ne 'server' -or $manifest.runtime -ne 'win-x64' -or
        $manifest.version -cnotmatch '^[A-Za-z0-9][A-Za-z0-9.+-]+$') { throw 'Expected a Windows x64 server release.' }
    return $manifest.version
}
$previous = Read-Version $Baseline
$next = Read-Version $Candidate
if ($next -eq $previous) { throw 'Two distinct releases are required.' }
$bootstrap = Join-Path $Candidate 'deployment\bootstrap\Install-RelaxKonOS.ps1'
$uninstall = Join-Path $Candidate 'deployment\bootstrap\Uninstall-RelaxKonOS.ps1'
$options = @{Mode='windowsSystem'; Language='en-US'; NonInteractive=$true; InstallRoot=$program; DataRoot=$data}
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()
$address = "https://127.0.0.1:$port"

function Read-Installation {
    Get-Content -LiteralPath $state -Raw | ConvertFrom-Json
}
function Read-HostSettings([string] $Version) {
    Get-Content -LiteralPath (Join-Path $program "versions\$Version\server\appsettings.host.json") -Raw | ConvertFrom-Json
}
function Assert-Activation([string] $Version) {
    $record = Read-Installation
    $settings = Read-HostSettings $Version
    if (!$record.installed -or $record.version -cne $Version -or $record.listenUrl -cne $address -or
        $record.installationId -cne $id -or !$record.guardianEnabled -or !$record.autoStart -or
        $record.fileAccess -ne 'restricted' -or (Get-FileHash -LiteralPath $pfx).Hash -cne $digest -or
        $settings.Jwt.Secret -cne $initial.Jwt.Secret -or
        $settings.Observability.AuditHmacKey -cne $initial.Observability.AuditHmacKey) {
        throw "Installation identity, configuration or TLS material changed on $Version."
    }
    . (Join-Path $program 'deployment\windows\RelaxKonOSDeploymentVerification.ps1')
    Assert-WindowsDeploymentPayload (Join-Path $program "versions\$Version") windowsSystem $data $true $true $record.listenUrl
    $health = Invoke-RestMethod -Uri "$address/healthz" -NoProxy -SkipCertificateCheck -TimeoutSec 10
    if ($health.status -ne 'healthy') { throw "No healthy response on $Version." }
}

& (Join-Path $Baseline 'deployment\bootstrap\Install-RelaxKonOS.ps1') @options -BundlePath $Baseline -ServerPort $port -CertificateMode self-signed -SelfSignedIdentities 'localhost,127.0.0.1'
$id = (Read-Installation).installationId
$initial = Read-HostSettings $previous
if ($id -cnotmatch '^rki-[0-9a-f]{32}$' -or $initial.Jwt.Secret.Length -lt 32 -or
    $initial.Observability.AuditHmacKey.Length -lt 32) { throw 'Missing installation identity.' }
$digest = (Get-FileHash -LiteralPath $pfx).Hash
Assert-Activation $previous
Write-Output "PASS baseline TLS and service registrations $previous"
$options.ExpectedInstallationId = $id
& $bootstrap @options -Action upgrade -BundlePath $Candidate
Assert-Activation $next
Write-Output "PASS upgrade to $next with original identity and certificate"

# Fail activation after the candidate starts switching services. A failed
# rollback must re-activate the current version on its own original port.
$blocker = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
$blocker.ExclusiveAddressUse = $true
$blocker.Start()
try {
    try {
        & $bootstrap @options -Action rollback -ServerPort $blocker.LocalEndpoint.Port
        throw 'Rollback unexpectedly used the reserved port.'
    } catch {
        if (!$_.Exception.Message.StartsWith("Activation of $previous failed. Version $next passed recovery checks.")) {
            throw
        }
    }
    Assert-Activation $next
    Write-Output 'PASS failed rollback recovered the original listener and service payload'
} finally { $blocker.Stop() }

& $bootstrap @options -Action rollback
Assert-Activation $previous
Write-Output "PASS rollback to $previous with original identity and certificate"
& $uninstall @options -RemoveData -ConfirmRemoveData
if ((Test-Path -LiteralPath $program) -or (Test-Path -LiteralPath $data) -or
    (Get-Service -Name 'RelaxKonOS*' -ErrorAction SilentlyContinue)) { throw 'Test installation survived removal.' }
Write-Output 'PASS test installation removed'
