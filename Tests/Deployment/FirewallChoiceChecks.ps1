$ErrorActionPreference = 'Stop'
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../../deployment/launcher/RelaxKonOS-Deploy.ps1'))
$tokens = $null; $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseInput($source, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Launcher syntax error.' }
$function = $ast.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Apply-FirewallChoice' }, $true)
Invoke-Expression $function.Extent.Text
function Get-StateField($State, $Field) { $State[$Field] }
function Get-NetConnectionProfile { [pscustomobject]@{ NetworkCategory = 'Private' } }
function Get-NetFirewallProfile { [pscustomobject]@{ Name = 'Private'; Enabled = $script:enabled }; [pscustomobject]@{ Name = 'Public'; Enabled = $true } }
function Write-Note($Text) { $script:notice = $Text }
function Get-NetFirewallRule { if ($script:existing) { [pscustomobject]@{ Group = $script:group } } }
$installation = 'rki-' + ('a' * 32)
function Update-ServerFirewallReference([string]$Installation,[int]$Port,[string[]]$Profiles,[switch]$Release) {
    if ($Installation -cne $script:installation) { throw 'Unbound firewall operation.' }
    if (!$Release -and ($Profiles.Count -ne 1 -or $Profiles[0] -ne 'Private' -or $Port -ne 5100)) { throw 'Wrong rule scope.' }
    $script:mutations++
}
foreach ($enabled in @($true, $false)) {
    foreach ($requested in @($true, $false)) {
        $script:enabled = $enabled; $script:optionsAddFirewallRule = $requested
        $script:existing = $false; $script:mutations = 0; $script:notice = ''
        Apply-FirewallChoice @{ installationId=$installation; listenUrl = 'https://0.0.0.0:5100' }
        $expected = if (!$enabled) { 'disabled' } elseif ($requested) { 'ruleAdded' } else { 'notRequested' }
        if ($script:firewallStatus -ne $expected -or $script:mutations -ne [int]($enabled -and $requested)) { throw 'Choice was not respected.' }
        if (!$enabled -and !$script:notice) { throw 'Disabled firewall did not show a notice.' }
    }
}
$script:enabled = $true; $script:optionsAddFirewallRule = $true; $script:mutations = 0
$script:optionsRemoveFirewallRules = $true
Apply-FirewallChoice @{ installationId=$installation; listenUrl = 'https://127.0.0.1:5100' }
if ($script:mutations -ne 1 -or $script:firewallStatus -ne 'rulesRemoved') { throw 'Release did not use installation identity.' }
$script:optionsRemoveFirewallRules = $false
$script:mutations = 0
Apply-FirewallChoice @{ installationId=$installation; listenUrl = 'https://127.0.0.1:5100' }
if ($script:mutations -ne 0 -or $script:firewallStatus -ne 'notApplicable') { throw 'Loopback modified firewall.' }
$status = $ast.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Invoke-StatusAction' }, $true)
if ($status.Extent.Text.Contains('Apply-FirewallChoice')) { throw 'Status query mutates firewall.' }
Write-Output 'PASS: Windows firewall choice, disabled notice, active profile, loopback, installation-bound release and read-only status.'
$script:optionsMode = 'windowsUser'; $script:existing = $false
foreach ($enabled in @($false, $true)) {
    $script:enabled = $enabled; $script:mutations = 0
    Apply-FirewallChoice @{ installationId=$installation; listenUrl = 'http://0.0.0.0:5100' }
    if ($script:mutations -ne 0 -or $script:firewallStatus -ne $(if ($enabled) { 'ruleAdded' } else { 'disabled' })) {
        throw 'Personal firewall plan ignored active enabled profiles or crossed UAC itself.'
    }
}
$personalAst = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $PSScriptRoot '../../deployment/windows/Set-RelaxKonOSPersonalPrivileges.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Personal helper syntax error.' }
$personalFunction = $personalAst.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Set-ManagedPersonalFirewall' }, $true)
Invoke-Expression $personalFunction.Extent.Text
$sid = 'S-1-5-21-1-2-3-4'
function New-NetFirewallRule($Name, $Profile, $Protocol, $LocalPort) {
    if ($Name -ne ('RelaxKonOS-Personal-' + $sid) -or $Profile -ne 'Private' -or $Protocol -ne 'TCP' -or $LocalPort -ne 5100) { throw 'Wrong personal rule scope.' }
    $script:mutations++
}
foreach ($enabled in @($false, $true)) {
    $script:enabled = $enabled; $script:mutations = 0
    Set-ManagedPersonalFirewall 'http://0.0.0.0:5100'
    if ($script:mutations -ne [int]$enabled) { throw 'Disabled personal firewall was modified.' }
}
Write-Output 'PASS: Personal firewall uses only enabled active private profiles and its owner-specific rule.'
