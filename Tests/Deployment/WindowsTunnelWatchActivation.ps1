#Requires -RunAsAdministrator
#Requires -Version 7.5
# Empty Windows test VM only. No FRP binary, network peer, or real tunnel is required.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$PreviousBundle,
    [Parameter(Mandatory)][string]$Bundle, [switch]$ConfirmMachineChanges, [switch]$ExerciseFailedActivation, [switch]$ExerciseRecordLock,
    [switch]$ExerciseDockerWatch)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$program = Join-Path $env:ProgramFiles 'RelaxKonOS'
$data = Join-Path $env:ProgramData 'RelaxKonOS'
$components = Join-Path $env:ProgramData 'RelaxKonOS-Components'
if (!$ConfirmMachineChanges -or (Get-Service 'RelaxKonOS*' -ErrorAction SilentlyContinue) -or
    (Get-Process 'RelaxKonOS*' -ErrorAction SilentlyContinue)) { throw 'Requires an empty test machine.' }
foreach ($path in $program,$data,$components) {
    if (Test-Path -LiteralPath $path) { throw 'Existing installation found.' }
}
$old = (Get-Content -LiteralPath "$PreviousBundle/manifest.json" -Raw | ConvertFrom-Json).version
$new = (Get-Content -LiteralPath "$Bundle/manifest.json" -Raw | ConvertFrom-Json).version
if ($old -eq $new -or $old -cnotmatch '^[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}$' -or
    $new -cnotmatch '^[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}$') { throw 'Expected two different releases.' }
. "$Bundle/deployment/windows/RelaxKonOSDeploymentVerification.ps1"
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()
$options = @{ NonInteractive = $true; Mode = 'windowsSystem'; InstallRoot = $program; DataRoot = $data; Language = 'en-US' }
$keys = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$prior = @{}
$identity = $null
$target = $null
function Assert-ConfigurationAcl([string]$Path, [string]$Name) {
    $acl = Get-Acl -LiteralPath $Path
    $expected = @('S-1-5-18','S-1-5-32-544')
    if ($Name) {
        $reader = ([Security.Principal.NTAccount]::new('NT SERVICE',$Name)).Translate([Security.Principal.SecurityIdentifier]).Value
        $expected += $reader
    }
    $rules = @($acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]))
    if (!$acl.AreAccessRulesProtected -or $rules.Count -ne $expected.Count -or
        (Compare-Object $expected @($rules | ForEach-Object { $_.IdentityReference.Value }))) { throw "Wrong readers for $Name." }
    foreach ($rule in $rules) {
        if ($rule.IsInherited -or $rule.AccessControlType -ne 'Allow') { throw 'Inherited or denied rule found.' }
        if ($Name -and $rule.IdentityReference.Value -eq $reader -and
            $rule.FileSystemRights -ne [Security.AccessControl.FileSystemRights]'Read,Synchronize') { throw "Wrong rights for $Name." }
    }
}
function Test-ActiveRelease([string]$Stage,[string]$Version,[string]$Previous) {
    $record = Get-Content "$data/install-state.json" -Raw | ConvertFrom-Json
    $root = Join-Path $program "versions\$Version"
    $server = Join-Path $root 'server'
    $junction = Get-Item -LiteralPath "$program/current" -Force
    if (!$record.installed -or $record.mode -cne 'windowsSystem' -or $record.version -cne $Version -or
        $record.installationId -cnotmatch '^rki-[a-f0-9]{32}$' -or $record.installRoot -ine $program -or
        $record.dataRoot -ine $data -or [string]$record.previousVersion -cne $Previous -or
        $junction.LinkType -ne 'Junction' -or $junction.Target -ine $root) { throw 'Incorrect active record or junction.' }
    Assert-WindowsDeploymentPayload $root 'windowsSystem' $data $false $true $record.listenUrl
    if ((Invoke-RestMethod "http://127.0.0.1:$port/healthz" -TimeoutSec 8).status -ne 'healthy') { throw 'Core is not healthy.' }
    $roles = @{ host='RelaxKonOSServer'; 'tunnel-watch'='RelaxKonOSTunnelWatch'; 'proxy-expiry'='RelaxKonOSProxyExpiry'
        renewal='RelaxKonOSCertificateRenewal'; subscription='RelaxKonOSSubscriptionRefresh' }
    foreach ($item in $roles.GetEnumerator()) {
        Assert-ConfigurationAcl "$server/appsettings.$($item.Key).json" $item.Value
    }
    $helperFile = "$data/privileged-helper/helper.json"
    Assert-ConfigurationAcl $helperFile
    foreach ($name in 'RelaxKonOSServer','RelaxKonOSTunnelWatch','RelaxKonOSPrivilegedHelper') {
        $pidNow = (Get-CimInstance Win32_Service -Filter "Name='$name'").ProcessId
        $start = (Get-Process -Id $pidNow).StartTime.ToUniversalTime().Ticks
        if ($prior[$name] -eq "$pidNow-$start") { throw "Old $name process remained active." }
        $prior[$name] = "$pidNow-$start"
    }
    $core = Get-Content "$server/appsettings.host.json" -Raw | ConvertFrom-Json
    $watch = Get-Content "$server/appsettings.tunnel-watch.json" -Raw | ConvertFrom-Json
    $helper = Get-Content $helperFile -Raw | ConvertFrom-Json
    $current = @($record.installationId,$core.Observability.InstanceId,$core.Observability.AuditHmacKey,$core.Jwt.Secret)
    if (!$identity) { $script:identity = $current }
    foreach ($i in 0..3) { if (!$current[$i] -or $current[$i] -cne $identity[$i]) { throw 'Host identity changed.' } }
    if ($watch.GuardianHeartbeat -isnot [bool] -or $watch.GuardianHeartbeat -or $watch.GuardianAgent -or
        $watch.Observability.InstanceId -cne $identity[1] -or $watch.Jwt -or $watch.Observability.AuditHmacKey) {
        throw 'Worker configuration isolation failed.'
    }
    foreach ($config in $watch,$core) {
        if ($dockerOnly) {
            if ($config.EventAlerts.DockerServiceProbeEnabled -isnot [bool] -or
                !$config.EventAlerts.DockerServiceProbeEnabled -or $config.EventAlerts.DockerStoppedSamples -ne 4 -or
                $config.EventAlerts.DockerPingProbeEnabled -isnot [bool] -or
                !$config.EventAlerts.DockerPingProbeEnabled -or $config.EventAlerts.DockerSampleSeconds -ne 5) {
                throw 'Missing Docker watch policy.'
            }
        } elseif ($config.EventAlerts.DockerPingProbeEnabled -or $config.EventAlerts.DockerServiceProbeEnabled) { throw 'Stale Docker watch policy.' }
    }
    if ($target) {
        foreach ($config in $watch,$core) {
            if ($config.EventAlerts.TunnelDefinitionId -cne $target.TunnelDefinitionId -or
                $config.EventAlerts.TunnelServiceId -cne $target.TunnelServiceId -or
                $config.EventAlerts.TunnelSampleSeconds -ne $target.TunnelSampleSeconds) { throw 'Stale tunnel selection.' }
        }
        $key = $watch.PrivilegedHelper.SharedSecret
        if (!$key -or $helper.TunnelWatch.SharedSecret -cne $key -or !$keys.Add($key) -or
            $key -in @($helper.SharedSecret,$helper.ProxyExpiry.SharedSecret) -or
            $helper.TunnelWatch.ServiceId -cne $target.TunnelServiceId) { throw 'Watch channel did not rotate.' }
    } elseif ($helper.TunnelWatch -or $watch.PrivilegedHelper.SharedSecret -or $watch.EventAlerts.TunnelServiceId) {
        throw 'Idle monitor retained its channel.'
    }
    "PASS $Stage $Version active SCM payload, Core health, original identity, private ACLs, watch enabled=$([bool]$target)"
}
function Set-FixtureSelection([string] $Version, [int] $Seconds) {
    $path = Join-Path $program "versions\$Version\server\appsettings.host.json"
    $doc = Get-Content $path -Raw | ConvertFrom-Json
    $doc.PSObject.Properties.Remove('EventAlerts')
    $script:target = $null
    if ($dockerOnly) {
        $doc | Add-Member NoteProperty EventAlerts @{ DockerServiceProbeEnabled=$true; DockerStoppedSamples=4; DockerPingProbeEnabled=$true; DockerSampleSeconds=5 }
    } elseif ($Seconds) {
        $script:target = @{ TunnelDefinitionId=[guid]::NewGuid().ToString('D')
            TunnelServiceId=[guid]::NewGuid().ToString('D'); TunnelSampleSeconds=$Seconds }
        $doc | Add-Member NoteProperty EventAlerts $target
    }
    [IO.File]::WriteAllText($path, ($doc | ConvertTo-Json -Depth 32), [Text.UTF8Encoding]::new($false))
}

# Isolate Add-Type definitions from the earlier release.
& "$PSHOME/pwsh.exe" -NoProfile -NonInteractive -File "$PreviousBundle/deployment/bootstrap/Install-RelaxKonOS.ps1" -NonInteractive -Mode windowsSystem -InstallRoot $program -DataRoot $data -Language en-US -Action install -NetworkProfile local -ServerPort $port -GuardianEnabled false -CertificateMode none -FileAccess restricted -BundlePath $PreviousBundle | Out-Null
if ($LASTEXITCODE) { throw 'Previous release installation failed.' }
Test-ActiveRelease 'install' $old ''
$options.ExpectedInstallationId = $identity[0]
Set-FixtureSelection $old 6
& "$Bundle/deployment/bootstrap/Install-RelaxKonOS.ps1" @options -Action upgrade -BundlePath $Bundle | Out-Null
Test-ActiveRelease 'upgrade' $new $old
$installed = Join-Path $program 'deployment/bootstrap/Install-RelaxKonOS.ps1'
if ($ExerciseRecordLock) {
    $state = Join-Path $data 'install-state.json'
    $recordHash = (Get-FileHash -LiteralPath $state).Hash
    $candidate = Join-Path $program "versions\$old\server\appsettings.tunnel-watch.json"
    $before = (Get-FileHash -LiteralPath $candidate).Hash
    $refused = $false
    $held = [IO.File]::OpenRead($state)
    try {
        try { & $installed @options -Action rollback | Out-Null }
        catch {
            $expected = "Activation of $old failed. Version $new passed recovery checks. Installation record publication failed."
            if ($_.Exception.Message -cne $expected) { throw }
            $refused = $true
        }
    } finally { $held.Dispose() }
    if (!$refused -or (Get-FileHash -LiteralPath $state).Hash -cne $recordHash -or
        (Get-FileHash -LiteralPath $candidate).Hash -ceq $before -or
        (Get-ChildItem -LiteralPath $data -Filter '*.tmp' -Force)) { throw 'Unverified record publication failure.' }
    Test-ActiveRelease 'record-recovery' $new $old
    'PASS locked install record refused after candidate health, original record retained and no staged file'
}
if ($ExerciseFailedActivation) {
    $folder = Join-Path $program "versions\$old\server"
    $victim = Join-Path $folder 'appsettings.tunnel-watch.json'
    $expiry = Join-Path $folder 'appsettings.proxy-expiry.json'
    $state = Join-Path $data 'install-state.json'
    $recordHash = (Get-FileHash -LiteralPath $state).Hash
    $watchHash = (Get-FileHash -LiteralPath $victim).Hash
    $expiryHash = (Get-FileHash -LiteralPath $expiry).Hash
    $refused = $false
    $held = [IO.File]::OpenRead($victim)
    try {
        try { & $installed @options -Action rollback | Out-Null }
        catch {
            $expected = "Activation of $old failed. Version $new passed recovery checks."
            if (!$_.Exception.Message.StartsWith($expected,[StringComparison]::Ordinal) -or
                !$_.Exception.Message.Contains('PublishRecord')) { throw }
            $refused = $true
        }
    } finally { $held.Dispose() }
    # Expiry is published before the monitor. Distinguish failed activation from a preflight refusal.
    if (!$refused -or (Get-FileHash -LiteralPath $state).Hash -cne $recordHash -or
        (Get-FileHash -LiteralPath $victim).Hash -cne $watchHash -or
        (Get-FileHash -LiteralPath $expiry).Hash -ceq $expiryHash -or
        (Get-ChildItem -LiteralPath $folder -Filter '*.tmp' -Force)) { throw 'Unverified failure boundary.' }
    Test-ActiveRelease 'recovered' $new $old
    'PASS locked monitor refused after expiry publication, unchanged record and monitor, no temporary file'
    & $installed @options -Action rollback | Out-Null
    Test-ActiveRelease 'retry' $old $new
} else {
    Set-FixtureSelection $new 9
    & $installed @options -Action configure | Out-Null
    Test-ActiveRelease 'reconfigure' $new $old
    & $installed @options -Action rollback | Out-Null
    Test-ActiveRelease 'rollback' $old $new
    & $installed @options -Action rollback | Out-Null
    Test-ActiveRelease 'return' $new $old
    $expectedKeys = if ($ExerciseRecordLock) { 5 } else { 4 }
    if ($keys.Count -ne $expectedKeys) { throw 'Unexpected number of independent watch keys.' }
    "PASS $expectedKeys different watch keys and current selection on both active versions"
    if ($ExerciseDockerWatch) {
        $script:dockerOnly = $true
        Set-FixtureSelection $new 0
        & $installed @options -Action configure | Out-Null
        Test-ActiveRelease 'docker-only' $new $old
        $script:dockerOnly = $false
    }
    Set-FixtureSelection $new 0
    & $installed @options -Action configure | Out-Null
    Test-ActiveRelease 'disable' $new $old
}
& "$Bundle/deployment/bootstrap/Uninstall-RelaxKonOS.ps1" @options -RemoveData -ConfirmRemoveData -Confirm:$false | Out-Null
if ((Get-Service 'RelaxKonOS*' -ErrorAction SilentlyContinue) -or (Get-Process 'RelaxKonOS*' -ErrorAction SilentlyContinue)) {
    throw 'Test services or processes remain.'
}
foreach ($path in $program,$data,$components) {
    if (Test-Path -LiteralPath $path) { throw 'Test files remain.' }
}
'PASS WindowsSystem purge removed both versions, settings, services and data'
