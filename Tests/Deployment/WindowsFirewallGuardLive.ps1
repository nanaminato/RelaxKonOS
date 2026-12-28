# Isolated Windows system installation, with an initially disabled Public
# firewall. Keep the SSH session independent of all application rule changes.
param([Parameter(Mandatory)][string]$Installation, [Parameter(Mandatory)][string]$TestMachine,
      [Parameter(Mandatory)][string]$Source, [Parameter(Mandatory)][string]$Server,
      [Parameter(Mandatory)][int]$Management, [Parameter(Mandatory)][guid]$RuleId,
      [switch]$InterruptCore, [guid]$VerifyRemoval, [string]$TabletAddress)
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$state=Get-Content "$env:ProgramData\RelaxKonOS\install-state.json" -Raw | ConvertFrom-Json
$ssh=$env:SSH_CONNECTION.Split(' ')
if ($env:COMPUTERNAME -ine $TestMachine -or !$state.installed -or $state.mode -cne 'windowsSystem' -or
    $state.installationId -cne $Installation -or $state.listenUrl -cne "https://0.0.0.0:$Management" -or
    $Source -cne $ssh[0] -or $Server -cne $ssh[2] -or $ssh[3] -ne '22' -or
    [ipaddress]::Parse($Source).ToString() -cne $Source -or [ipaddress]::Parse($Server).ToString() -cne $Server -or
    !(Get-NetConnectionProfile) -or (Get-NetConnectionProfile | Where-Object NetworkCategory -ne Public) -or
    (Get-NetFirewallProfile -Name Public).Enabled -ne 'False' -or
    (Get-NetFirewallProfile -Name Public -PolicyStore ActiveStore).Enabled -ne 'False') { throw 'Fixture mismatch' }
if ($TabletAddress) {
    $tablet=[ipaddress]::Parse($TabletAddress)
    $octets=$tablet.GetAddressBytes()
    if ($InterruptCore -or $VerifyRemoval -or $tablet.AddressFamily -ne 'InterNetwork' -or
        $tablet.ToString() -cne $TabletAddress -or $TabletAddress -in $Server,$Source -or
        $octets[3] -in 0,255 -or ($octets[0..2] -join '.') -cne (($Server.Split('.'))[0..2] -join '.') -or
        !($octets[0] -eq 10 -or ($octets[0] -eq 172 -and $octets[1] -in (16..31)) -or
          ($octets[0] -eq 192 -and $octets[1] -eq 168))) { throw 'Unexpected tablet route' }
}
$exe=Join-Path $state.installRoot "versions\$($state.version)\privileged-helper\RelaxKonOS.PrivilegedHelper.exe"
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Missing Helper' }
$victim=$null
$interrupted=$false
if ($InterruptCore) {
    $service=Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'"
    if ($service.State -ne 'Running' -or !(Get-NetTCPConnection -LocalPort $Management -State Listen -OwningProcess $service.ProcessId)) { throw 'Unexpected Core listener' }
    $victim=Get-Process -Id $service.ProcessId
    if ($victim.Path -ine (Join-Path $state.installRoot "versions\$($state.version)\server\RelaxKonOS.Server.exe")) { throw 'Unexpected Core executable' }
    $null=$victim.Handle
}
function Start-FixtureCore {
    if ((Get-Service RelaxKonOSServer).Status -eq 'Stopped') { Start-Service RelaxKonOSServer }
    for($i=0;$i -lt 60;$i++) {
        $current=Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'"
        if ($current.State -eq 'Running' -and $current.ProcessId -ne $victim.Id -and
            (Get-NetTCPConnection -LocalPort $Management -State Listen -OwningProcess $current.ProcessId -ErrorAction SilentlyContinue)) {
            [Console]::WriteLine("RESTARTED $($current.ProcessId)")
            return
        }
        Start-Sleep -Milliseconds 500
    }
    throw 'No new listener'
}
$key=$RuleId.ToString('N')
$native="RelaxKonOS-Rule-$key"
$task="RKGuardTest-$key"
$ports=48581,48582,48585
$control=22,48581,$Management
$names=@($control | ForEach-Object {"$task-$_"})
if ((Get-NetTCPConnection -State Listen -LocalPort $ports -ErrorAction SilentlyContinue) -or
    (Get-NetFirewallRule -Name ($names + $native) -ErrorAction SilentlyContinue) -or
    (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue)) { throw 'Fixture already exists' }
$listeners=@()
$created=@()
$armed=$false
$keep=$false
$guard=$null
$nativeStore=[Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules')
function Read-Target {
    $value=$nativeStore.GetValue($native)
    if ($null -eq $value) { return 'absent' }
    foreach($action in 'Allow','Block'){
        if ($value -ceq "v2.33|Action=$action|Active=TRUE|Dir=In|Protocol=6|LPort=48585|RA4=$Source|Name=RelaxKonOS TCP 48585|") {
            if ($action -eq 'Allow') { return 'allow' }
            return 'deny'
        }
    }
    throw 'Unexpected rule content'
}
function Stop-FixtureGuard {
    if ($script:guard) {
        if (!$script:guard.HasExited) { $script:guard.Kill() }
        if (!$script:guard.WaitForExit(5000)) { throw 'Guard did not exit' }
        $script:guard.Dispose()
        $script:guard=$null
    }
}
if ((Read-Target) -ne 'absent') { throw 'Rule exists' }
try {
    foreach($port in $ports) {
        $listener=[Net.Sockets.TcpListener]::new([ipaddress]::Parse($Server),$port)
        $listener.ExclusiveAddressUse=$true
        $listener.Start(256)
        $listeners+=$listener
    }
    # Restore the pre-test profile even if the driver loses SSH. The only
    # identifiers in the task are the random names owned by this fixture.
    $restore="Set-NetFirewallProfile -Name Public -Enabled False;Remove-NetFirewallRule -Name '$task-*' -ErrorAction SilentlyContinue"
    $action=New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument "-NoProfile -NonInteractive -Command $restore"
    $trigger=New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(12)
    Register-ScheduledTask -TaskName $task -Action $action -Trigger $trigger -User SYSTEM -RunLevel Highest | Out-Null
    $armed=$true
    foreach($port in $control) {
        $name="$task-$port"
        $peers=@($Source)
        if ($TabletAddress -and $port -eq $Management) { $peers+=$TabletAddress }
        New-NetFirewallRule -Name $name -DisplayName $name -Action Allow -Direction Inbound -Protocol TCP -Profile Public -LocalPort $port -RemoteAddress $peers | Out-Null
        $created+=$name
    }
    Set-NetFirewallProfile -Name Public -Enabled True
    if ((Get-NetFirewallProfile -Name Public -PolicyStore ActiveStore).Enabled -ne 'True') { throw 'Public inactive' }
    [Console]::WriteLine('PROFILE ready')
    while ($line=[Console]::ReadLine()) {
        foreach($listener in $listeners) { while ($listener.Pending()) { $listener.AcceptTcpClient().Dispose() } }
        if ($line -ceq 'retain-deny' -and !$guard -and (Read-Target) -ceq 'deny') { $keep=$true; break }
        if ($line -ceq 'cut' -and $InterruptCore -and !$interrupted -and $guard -and !$guard.HasExited -and
            (Read-Target) -ceq 'allow' -and !$victim.HasExited -and
            (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId -eq $victim.Id) {
            $victim.Kill()
            $interrupted=$true
            if (!$victim.WaitForExit(1500)) { throw 'Core did not exit' }
            [Console]::WriteLine("DISCONNECTED $($victim.Id)")
            continue
        }
        if ($line -ceq 'restart' -and $interrupted -and (Read-Target) -ceq 'absent') {
            Start-FixtureCore
            $interrupted=$false
            continue
        }
        if ($line -ceq 'done') { break }
        if ($line -ceq 'stop') { Stop-FixtureGuard; [Console]::WriteLine('STOPPED'); continue }
        if ($line -ceq 'observe') { [Console]::WriteLine("OBSERVED $(Read-Target)"); continue }
        if ($line -cmatch '^start (absent|allow|deny) (absent|allow|deny)$' -and !$guard) {
            $start=[Diagnostics.ProcessStartInfo]::new()
            $start.FileName=$exe
            $start.UseShellExecute=$false
            $start.RedirectStandardInput=$true
            $start.Arguments="--windows-firewall-guard $key $Source $Server 48581 48582 $Management 48585 $($Matches[1]) $($Matches[2])"
            if ($VerifyRemoval) {
                if ($line -cne 'start absent allow' -or $InterruptCore) { throw 'Unexpected removal check' }
                $start.Arguments+=" --verify-removal $($VerifyRemoval.ToString('D'))"
            }
            $guard=[Diagnostics.Process]::Start($start)
            Start-Sleep -Milliseconds 900
            if ($guard.HasExited) { throw 'Failed to start guard' }
            [Console]::WriteLine('GUARD ready')
            continue
        }
        if ($line.StartsWith('[') -and $guard -and $line.Length -lt 512) { $guard.StandardInput.WriteLine($line); continue }
        throw 'Unexpected fixture operation'
    }
} finally {
    Stop-FixtureGuard
    foreach ($listener in $listeners) { $listener.Stop() }
    if ($armed) {
        Set-NetFirewallProfile -Name Public -Enabled False
        if ((Get-NetFirewallProfile -Name Public -PolicyStore ActiveStore).Enabled -ne 'False') { throw 'Profile not restored' }
        foreach($name in $created){Remove-NetFirewallRule -Name $name -Confirm:$false}
        Unregister-ScheduledTask -TaskName $task -Confirm:$false
        if (!$keep -and (Read-Target) -ne 'absent') { Remove-NetFirewallRule -Name $native -Confirm:$false }
        $expected=if ($keep) { 'deny' } else { 'absent' }
        if ((Read-Target) -ne $expected -or (Get-NetFirewallRule -Name $names -ErrorAction SilentlyContinue)) {throw 'Cleanup failed'}
        if ($keep) { [Console]::WriteLine('PASS restored Public status, retained only selected deny') }
        else { [Console]::WriteLine('PASS restored Public status, removed fixture rules and task') }
    }
    $nativeStore.Dispose()
    if ($interrupted) { Start-FixtureCore }
    if ($victim) { $victim.Dispose() }
}
