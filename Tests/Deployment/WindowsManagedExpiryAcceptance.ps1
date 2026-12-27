[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Bundle,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string] $FixtureSha256,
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
$dir = Join-Path $env:ProgramFiles ('RelaxKonOS-ExpiryFixture-' + [guid]::NewGuid().ToString('N'))
$fixture = Join-Path $dir 'fixture'
$exe = Join-Path $dir 'RelaxKonOS.ModuleHost.Windows.Tests.exe'
$archive = Join-Path $PSScriptRoot 'sing-box.zip'
$test = Join-Path $PSScriptRoot 'fixture.zip'
foreach ($path in @($program,$data,$components,$dir)) {
    if (Test-Path -LiteralPath $path) { throw "Expected an unused path $path" }
}
if ((Get-Service -Name 'RelaxKonOS*' -ErrorAction SilentlyContinue) -or
    (Get-FileHash -LiteralPath $test).Hash -ne $FixtureSha256 -or
    (Get-FileHash -LiteralPath $archive).Hash -ne 'd8b86ef58936dba9230ec6a57ffa4243933f3c14ef4809828b6c553440ed1518') {
    throw 'Expected empty service scope and verified fixture archives.'
}
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()
$options = @{ Mode='windowsSystem'; Language='en-US'; InstallRoot=$program; DataRoot=$data; NonInteractive=$true }
# Route the documentation address to the software loopback only for the
# duration of this probe. Keep the production private-destination policy.
function Invoke-ExpiryTraffic([string]$phase) {
    $address = '192.0.2.147'
    $loops = @([Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() |
        Where-Object NetworkInterfaceType -eq 'Loopback')
    if ($loops.Count -ne 1 -or
        (Get-NetIPAddress -AddressFamily IPv4 | Where-Object IPAddress -eq $address) -or
        (Get-NetRoute -AddressFamily IPv4 | Where-Object DestinationPrefix -eq "$address/32")) {
        throw 'Expected a free test origin and one loopback interface.'
    }
    $index = $loops[0].GetIPProperties().GetIPv4Properties().Index
    $null = New-NetIPAddress -IPAddress $address -InterfaceIndex $index -PrefixLength 32 -SkipAsSource $true -PolicyStore ActiveStore
    try {
        $item = Get-NetIPAddress -IPAddress $address -InterfaceIndex $index -PolicyStore ActiveStore
        if ($item.PrefixLength -ne 32 -or !$item.SkipAsSource) { throw 'Unexpected loopback address.' }
        Invoke-ExpiryPhase $phase
    } finally {
        $owned = Get-NetIPAddress -IPAddress $address -InterfaceIndex $index -PolicyStore ActiveStore
        if ($owned.PrefixLength -ne 32 -or !$owned.SkipAsSource) { throw 'Loopback address changed.' }
        Remove-NetIPAddress -IPAddress $address -InterfaceIndex $index -PolicyStore ActiveStore -Confirm:$false
        if (Get-NetIPAddress -AddressFamily IPv4 | Where-Object IPAddress -eq $address) {
            throw 'Loopback test address remains.'
        }
    }
}
function Invoke-ExpiryPhase([string]$phase) {
    & $exe --managed-expiry $phase $archive
    if ($LASTEXITCODE) { throw "Expiry check failed at $phase" }
}
function Get-ServicePid([string]$name) {
    return (Get-CimInstance Win32_Service -Filter "Name='$name'").ProcessId
}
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
function Remove-TestDirectory([string]$path) {
    if ($path -notin @($components,$dir) -or (Resolve-Path -LiteralPath $path).Path -ne $path -or
        (Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint -or
        (Get-ChildItem -LiteralPath $path -Force -Recurse -Attributes ReparsePoint)) { throw 'Unsafe fixture directory.' }
    Remove-Item -LiteralPath $path -Force -Recurse
}
& (Join-Path $Bundle 'deployment\bootstrap\Install-RelaxKonOS.ps1') @options -BundlePath $Bundle -ServerPort $port -NetworkProfile local -CertificateMode none -GuardianEnabled false
Assert-CoreHealth
$record = Get-Content -LiteralPath (Join-Path $data 'install-state.json') -Raw | ConvertFrom-Json
if (!$record.installed -or !$record.installationId -or $record.mode -ne 'windowsSystem' -or
    $record.listenUrl -ne "http://127.0.0.1:$port") { throw 'Unexpected system installation.' }
$worker = 'RelaxKonOSProxyExpiry'
$helper = Get-ServicePid 'RelaxKonOSPrivilegedHelper'
$server = 'RelaxKonOSServer'
if (!$helper -or !(Get-ServicePid $worker)) { throw 'Missing Helper or expiry service.' }
$state = Join-Path $data 'Proxy\state\inbound\proxy-server.protected'
$head = Join-Path $data 'Proxy\config\inbound\proxy-server.head'
$seeded = $false
$copied = $false
$fixtureRegistered = $false
function Assert-ExpiryClaim([int]$index) {
    if ((Get-ServicePid $worker) -or (Get-ServicePid $server)) { throw 'Expected stopped schedulers for sealed copy.' }
    [IO.File]::WriteAllBytes((Join-Path $fixture 'state\inbound\proxy-server.protected'),[IO.File]::ReadAllBytes($state))
    [IO.File]::WriteAllBytes((Join-Path $fixture 'config\inbound\proxy-server.head'),[IO.File]::ReadAllBytes($head))
    $service = Get-Service -Name $fixtureName
    try {
        $service.Start([string[]]@("check-$index"))
        $service.WaitForStatus([ServiceProcess.ServiceControllerStatus]::Running,[TimeSpan]::FromSeconds(20))
        $task = [IO.File]::ReadAllText((Join-Path $fixture "task-$index"))
        if ($task -notmatch '^[a-f0-9]{32}$') { throw 'Expected verified expiry identity.' }
        Write-Output "PASS sealed expiry claim $index task=$task, foreign identity denied read and scheduling"
    } finally {
        $service.Dispose()
        Stop-Service -Name $fixtureName
    }
}
try {
    Stop-Service -Name $server
    Stop-Service -Name $worker
    foreach ($file in @($state,$head,($state+'.expiry'),($state+'.staged'),$components)) {
        if (Test-Path -LiteralPath $file) { throw "Unexpected state $file" }
    }
    [IO.Compression.ZipFile]::ExtractToDirectory($test,$dir)
    $serverDir = Join-Path $program ('versions\' + $record.version + '\server')
    $core = Get-Content -Raw -LiteralPath (Join-Path $serverDir 'appsettings.host.json') | ConvertFrom-Json
    $workerSettings = Get-Content -Raw -LiteralPath (Join-Path $serverDir 'appsettings.proxy-expiry.json') | ConvertFrom-Json
    $instance = [guid]::ParseExact($core.Observability.InstanceId, 'D')
    if ($instance -eq [guid]::Empty -or $instance -ne [guid]$workerSettings.Observability.InstanceId) {
        throw 'Core and the expiry worker need a shared installation identity.'
    }
    [IO.File]::WriteAllText((Join-Path $dir 'instance-id'), $instance.ToString('D'))
    $fixtureName = 'RelaxKonOSAcceptanceExpiry'
    New-Service -Name $fixtureName -BinaryPathName ('"' + $exe + '" --managed-expiry-service') -StartupType Manual | Out-Null
    $fixtureRegistered = $true
    try {
        & sc.exe config $fixtureName obj= 'NT AUTHORITY\LocalService' | Out-Null
        if ($LASTEXITCODE) { throw 'Failed to select service identity.' }
        & sc.exe sidtype $fixtureName unrestricted | Out-Null
        if ($LASTEXITCODE) { throw 'Failed to set service SID.' }
        New-Item -ItemType Directory -Path $fixture | Out-Null
        & icacls.exe $fixture /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' ("NT SERVICE\" + $fixtureName + ':(OI)(CI)M') | Out-Null
        if ($LASTEXITCODE) { throw 'Failed to isolate the fixture.' }
        Start-Service -Name $fixtureName
    } finally {
        Stop-Service -Name $fixtureName
    }
    Invoke-ExpiryPhase seed
    $seeded = $true
    $copied = $true
    [IO.File]::Copy((Join-Path $fixture 'state\inbound\proxy-server.protected'),$state)
    [IO.File]::Copy((Join-Path $fixture 'config\inbound\proxy-server.head'),$head)
    Start-Service -Name $worker
    $workerPid = Get-ServicePid $worker
    Invoke-ExpiryTraffic start
    if ((Get-ServicePid $server) -or !$workerPid -or (Get-ServicePid $worker) -ne $workerPid) {
        throw 'Expected the independent worker without Core after the first publication.'
    }
    Stop-Service -Name $worker
    Assert-ExpiryClaim 1
    Start-Service -Name $server
    Assert-CoreHealth
    Invoke-ExpiryTraffic core
    if ((Get-ServicePid $worker) -or !(Get-ServicePid $server)) { throw 'Expected Core alone during the second expiry.' }
    Stop-Service -Name $server
    Assert-ExpiryClaim 2
    Start-Service -Name $worker
    Invoke-ExpiryTraffic verify
    if ((Get-ServicePid $server) -or !(Test-Path -LiteralPath ($state+'.expiry'))) {
        throw 'Expected offline publication and repaired expiry index.'
    }
    Stop-Service -Name $worker
    Assert-ExpiryClaim 3
    Start-Service -Name $worker
    $workerPid = Get-ServicePid $worker
    Start-Service -Name $server
    Assert-CoreHealth
    Start-Sleep -Seconds 4
    Invoke-ExpiryTraffic rejoin
    if (!$workerPid -or (Get-ServicePid $worker) -ne $workerPid -or (Get-ServicePid 'RelaxKonOSPrivilegedHelper') -ne $helper) {
        throw 'Unexpected service replacement.'
    }
    Write-Output 'PASS Windows managed expiry with Core offline and stable worker and Helper after Core rejoin'
} finally {
    Stop-Service -Name $server
    Stop-Service -Name $worker
    if ($fixtureRegistered) {
        Stop-Service -Name $fixtureName
        & sc.exe delete $fixtureName | Out-Null
        if ($LASTEXITCODE) { throw 'Failed to remove fixture service.' }
    }
    if ($seeded) {
        Invoke-ExpiryPhase cleanup
        if (Get-Service -Name 'RelaxKonOSComponent-*' -ErrorAction SilentlyContinue) { throw 'Unexpected component registration.' }
        Remove-TestDirectory $components
    }
    if ($copied) {
        foreach ($file in @($head,$state,($state+'.expiry'),($state+'.staged'))) {
            if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force }
        }
    }
    if (Test-Path -LiteralPath $dir) { Remove-TestDirectory $dir }
    & (Join-Path $Bundle 'deployment\bootstrap\Uninstall-RelaxKonOS.ps1') @options -ExpectedInstallationId $record.installationId -RemoveData -ConfirmRemoveData
    if ((Get-Service -Name 'RelaxKonOS*' -ErrorAction SilentlyContinue) -or (Test-Path -LiteralPath $data) -or
        (Test-Path -LiteralPath $program) -or (Test-Path -LiteralPath $components)) { throw 'Fixture cleanup incomplete.' }
    Write-Output 'PASS temporary Windows installation, service registration and component files removed'
}
