# Run only on an isolated, uninstalled Windows VM with no active Domain connection.
param([Parameter(Mandatory)][string]$Launcher, [Parameter(Mandatory)][string]$TestMachine)
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$path = 'SOFTWARE\RelaxKonOS.Server.Firewall'
$machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine,[Microsoft.Win32.RegistryView]::Registry64)
if ($env:COMPUTERNAME -ine $TestMachine -or $machine.OpenSubKey($path) -or
    @(Get-Service RelaxKonOS* -ErrorAction SilentlyContinue).Count -or
    @(Get-NetConnectionProfile | Where-Object NetworkCategory -eq DomainAuthenticated).Count -or
    @(Get-NetFirewallRule -Group RelaxKonOS -ErrorAction SilentlyContinue).Count) { throw 'Requires an empty isolated VM.' }

$tokens = $null
$errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($Launcher,[ref]$tokens,[ref]$errors)
if ($errors.Count) { throw 'Invalid launcher.' }
foreach ($name in 'Apply-FirewallChoice','Update-ServerFirewallReference','Get-StateField') {
    $fn = $ast.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name },$true)
    . ([scriptblock]::Create($fn.Extent.Text))
}
function Write-Note($Text) { }
function Read-TestReceipt {
    $key = $machine.OpenSubKey($path)
    try {
        $value = $key.GetValue([string]$port)
        if ($null -ne $value) { $value | ConvertFrom-Json }
    } finally { $key.Dispose() }
}
function Assert-Refused([scriptblock]$Action) {
    try { & $Action } catch {
        if ($_.Exception.Message -notmatch 'definition changed|scope or pending|invalid firewall receipt|receipt changed|removal not confirmed') { throw }
        return
    }
    throw 'Unsafe operation accepted.'
}
$a = 'rki-' + [Guid]::NewGuid().ToString('N')
$b = 'rki-' + [Guid]::NewGuid().ToString('N')
$socket = [Net.Sockets.Socket]::new([Net.Sockets.AddressFamily]::InterNetworkV6,[Net.Sockets.SocketType]::Stream,[Net.Sockets.ProtocolType]::Tcp)
$external = $null
try {
    $socket.DualMode = $true
    $socket.ExclusiveAddressUse = $true
    $socket.Bind([Net.IPEndPoint]::new([Net.IPAddress]::IPv6Any,0))
    $port = $socket.LocalEndPoint.Port
    $script:optionsRemoveFirewallRules = $false
    $script:optionsMode = 'windowsSystem'
    $script:optionsAddFirewallRule = $true
    $state = [pscustomobject]@{installationId=$a;listenUrl="https://0.0.0.0:$port"}
    if (@(Get-NetConnectionProfile | Where-Object NetworkCategory -ne Public).Count -or
        (Get-NetFirewallProfile -PolicyStore ActiveStore -Name Public).Enabled -eq 'True') { throw 'Requires inactive Public firewall fixture.' }
    Apply-FirewallChoice $state
    if ($script:firewallStatus -ne 'disabled' -or $machine.OpenSubKey($path)) { throw 'Unexpected active profile mutation.' }
    Write-Output 'PASS disabled Public profile skipped without state'
    $external = New-NetFirewallRule -Name "RelaxKonOS-Server-TCP-$port" -DisplayName "RelaxKonOS Server TCP $port" -Group RelaxKonOS -Enabled False -Direction Inbound -Protocol TCP -LocalPort $port -Profile Domain -Action Block
    # Exercise the production local-store writer against an inactive network category.
    Update-ServerFirewallReference $a $port Domain
    $held = Read-TestReceipt
    if ($held.phase -ne 'held' -or $held.creator -ne $a -or $held.references.Count -ne 1) { throw 'Missing creation proof.' }
    $key = $machine.OpenSubKey($path,$true)
    $saved = $key.GetValue([string]$port)
    $other = if ($port -eq 65000) { 64999 } else { 65000 }
    if ($key.GetValueNames() -contains [string]$other) { throw 'Unexpected second port.' }
    try {
        foreach ($bad in @(
            $saved.Replace('"port":'+$port, '"port":"'+$port+'"')
            ('['+$saved+']')
            $saved.Insert(1,'"port":'+$port+',')
            $saved.Replace('"Domain"', '["Domain"]')
            $saved.Replace('"Domain"', '"Private,Domain"')
            $saved.Replace('["'+$a+'"]', '[null]')
            $saved.Replace('["'+$a+'"]', '["'+$a+'","'+$a+'"]')
        )) {
            if ($bad -ceq $saved) { throw 'Receipt fixture unchanged.' }
            $key.SetValue([string]$port,$bad)
            Assert-Refused { Update-ServerFirewallReference $a -Release }
            if ($key.GetValue([string]$port) -cne $bad) { throw 'Invalid receipt changed.' }
        }
        $key.SetValue([string]$port,$saved,[Microsoft.Win32.RegistryValueKind]::ExpandString)
        Assert-Refused { Update-ServerFirewallReference $a -Release }
        Write-Output 'PASS invalid JSON shape, types, duplicate keys, invalid references and expandable value refused'

        $wrongScope = $saved.Replace('"Domain"','"Private"')
        $key.SetValue([string]$port,$wrongScope,[Microsoft.Win32.RegistryValueKind]::String)
        Assert-Refused { Update-ServerFirewallReference $b $port Private }
        Assert-Refused { Update-ServerFirewallReference $a -Release }
        if ($key.GetValue([string]$port) -cne $wrongScope) { throw 'Scope mismatch adopted.' }
        $key.DeleteValue([string]$port)
        $moved = $saved | ConvertFrom-Json
        $moved.port = $other
        $wrongPort = $moved | ConvertTo-Json -Compress
        $key.SetValue([string]$other,$wrongPort)
        Assert-Refused { Update-ServerFirewallReference $b $other Domain }
        Assert-Refused { Update-ServerFirewallReference $a -Release }
        if ($key.GetValue([string]$other) -cne $wrongPort) { throw 'Port mismatch adopted.' }
        $key.SetValue([string]$port,$saved)
        $moved.references = @($b)
        $key.SetValue([string]$other,($moved | ConvertTo-Json -Compress))
        Assert-Refused { Update-ServerFirewallReference $a -Release }
        if ($key.GetValue([string]$port) -cne $saved) { throw 'Alias allowed release.' }
        Write-Output 'PASS wrong profile, moved receipt and duplicate rule identity refused with original native digest'
    } finally {
        $key.DeleteValue([string]$other,$false)
        $key.SetValue([string]$port,$saved,[Microsoft.Win32.RegistryValueKind]::String)
        $key.Dispose()
    }

    # Change the receipt just after reading the actual filter, before release can persist its decision.
    $script:changed = $saved.Replace('["'+$a+'"]','["'+$a+'","'+$b+'"]')
    $script:fixture = $machine.OpenSubKey($path,$true)
    function Get-NetFirewallPortFilter {
        [CmdletBinding()]
        param([Parameter(ValueFromPipeline)]$Rule)
        process {
            $Rule | NetSecurity\Get-NetFirewallPortFilter -ErrorAction Stop
            $script:fixture.SetValue([string]$script:port,$script:changed)
        }
    }
    try {
        Assert-Refused { Update-ServerFirewallReference $a -Release }
        if ($script:changed -ceq $saved -or $script:fixture.GetValue([string]$port) -cne $script:changed -or
            !(Get-NetFirewallRule -PolicyStore PersistentStore -Name $held.name)) { throw 'Concurrent update lost.' }
    } finally {
        Remove-Item -LiteralPath Function:\Get-NetFirewallPortFilter
        $script:fixture.SetValue([string]$port,$saved)
        $script:fixture.Dispose()
    }
    Write-Output 'PASS receipt changed during native lookup, newer reference and local rule preserved'
    Update-ServerFirewallReference $a $port Domain
    Update-ServerFirewallReference $b $port Domain
    Assert-Refused { Update-ServerFirewallReference $a $port Private }
    if ((Read-TestReceipt).references.Count -ne 2) { throw 'Reference count incorrect.' }
    $script:optionsRemoveFirewallRules = $true
    Apply-FirewallChoice $state
    if ((Read-TestReceipt).references.Count -ne 1 -or (Read-TestReceipt).references[0] -ne $b) { throw 'Shared rule lost.' }
    $state.installationId = $b
    Apply-FirewallChoice $state
    if ((Read-TestReceipt) -or (Get-NetFirewallRule -Name $held.name -ErrorAction SilentlyContinue)) { throw 'Last reference retained.' }
    $untouched = Get-NetFirewallRule -Name $external.Name
    if ($untouched.Enabled -ne 'False' -or $untouched.Action -ne 'Block') { throw 'Foreign rule changed.' }
    Write-Output 'PASS local rule proof, profile mismatch, shared repair and release, foreign rule preserved'

    Update-ServerFirewallReference $a $port Domain
    $held = Read-TestReceipt
    # Simulate loss of the launcher after native removal but before deleting its pending receipt.
    $key = $machine.OpenSubKey($path,$true)
    try {
        $held.phase = 'removing'
        $key.SetValue([string]$port, ($held | ConvertTo-Json -Compress))
    } finally { $key.Dispose() }
    Assert-Refused { Update-ServerFirewallReference $a -Release }
    if ((Read-TestReceipt).phase -ne 'removing') { throw 'Pending removal changed.' }
    Write-Output 'PASS interrupted removal with live target refused without replay'
    Remove-NetFirewallRule -Name $held.name -PolicyStore PersistentStore
    Update-ServerFirewallReference $a -Release
    if (Read-TestReceipt) { throw 'Interrupted removal unresolved.' }
    Write-Output 'PASS interrupted removal reconciled from local store'
    Update-ServerFirewallReference $a $port @('Private','Domain')
    $held = Read-TestReceipt
    if ($held.profiles -ne 'Domain,Private') { throw 'Multiple profiles not preserved.' }
    $key = $machine.OpenSubKey($path,$true)
    try {
        $saved = $key.GetValue([string]$port)
        $pending = $saved | ConvertFrom-Json
        $pending.phase = 'creating'
        $pending.revision = $null
        $key.SetValue([string]$port, ($pending | ConvertTo-Json -Compress))
        Assert-Refused { Update-ServerFirewallReference $a -Release }
        $key.DeleteValue([string]$port)
        Update-ServerFirewallReference $a -Release
        if (!(Get-NetFirewallRule -Name $held.name -PolicyStore PersistentStore)) { throw 'Rule adopted from name.' }
        $key.SetValue([string]$port, $saved)
    } finally { $key.Dispose() }
    Write-Output 'PASS multiple profiles, pending creation and lost ownership preserve local rule'
    Set-NetFirewallRule -PolicyStore PersistentStore -Name $held.name -RemoteAddress LocalSubnet
    Assert-Refused { Update-ServerFirewallReference $a -Release }
    Assert-Refused { Update-ServerFirewallReference $b $port @('Private','Domain') }
    if ((Read-TestReceipt).revision -ne $held.revision) { throw 'Drift adopted.' }
    Write-Output 'PASS address filter drift rejected on release and add'
} finally {
    if ($external) { $external | Remove-NetFirewallRule }
    $key = $machine.OpenSubKey($path,$true)
    if ($key) {
        try {
            foreach ($id in $key.GetValueNames()) {
                $record = $key.GetValue($id) | ConvertFrom-Json
                if ($id -ne [string]$port -or $record.creator -ne $a -or $record.name -cnotmatch '^RelaxKonOS-Server-[0-9a-f]{32}$') { throw 'Unrelated entry.' }
                $rule = Get-NetFirewallRule -PolicyStore PersistentStore -Name $record.name -ErrorAction SilentlyContinue
                if ($rule) {
                    if ($rule.Description -ne ('RelaxKonOS ' + $record.witness)) { throw 'Unexpected rule identity.' }
                    $rule | Remove-NetFirewallRule
                }
                $key.DeleteValue($id)
            }
        } finally { $key.Dispose() }
        $machine.DeleteSubKey($path)
    }
    $machine.Dispose()
    $socket.Dispose()
    if (@(Get-NetFirewallRule -Group RelaxKonOS -ErrorAction SilentlyContinue).Count) { throw 'Test rule retained.' }
    Write-Output 'PASS test rules and test registry key removed'
}
