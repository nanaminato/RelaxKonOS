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
        if ($_.Exception.Message -notmatch 'definition changed|scope or pending|invalid firewall receipt') { throw }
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
