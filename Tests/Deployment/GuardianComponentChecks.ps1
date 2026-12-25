$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$tokens = $null; $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $repository 'deployment/windows/Install-RelaxKonOSServices.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Service installer syntax invalid.' }
$selection = $ast.Find({ param($node)
    $node -is [Management.Automation.Language.IfStatementAst] -and
    $node.Extent.Text.Contains('Install-OrUpdateService $GuardianServiceName')
}, $false)
if (-not $selection) { throw 'Missing Guardian registration decision.' }
function Install-OrUpdateService { $script:actions += 'register' }
function Get-Service { @{ Status = 'Running' } }
function Stop-Service { $script:actions += 'stop' }
function sc.exe { $script:actions += 'delete'; $global:LASTEXITCODE = 0 }
$GuardianServiceName = 'RelaxKonOSGuardian'; $GuardianExecutable = 'fixture.exe'; $guardianConfig = 'fixture.json'
foreach ($enabled in @($false, $true)) {
    $GuardianEnabled = $enabled; $script:actions = @()
    . ([scriptblock]::Create($selection.Extent.Text))
    $expected = if ($enabled) { 'register' } else { 'stop,delete' }
    if (($script:actions -join ',') -ne $expected) { throw "Wrong Guardian lifecycle for enabled=$enabled" }
}

$bootstrap = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $repository 'deployment/bootstrap/Install-RelaxKonOS.ps1'), [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Bootstrap syntax invalid.' }
$configure = $bootstrap.FindAll({ param($node)
    $node -is [Management.Automation.Language.TryStatementAst] -and
    $node.Extent.Text.Contains('Configured Server is unhealthy.')
}, $true) | Sort-Object { $_.Extent.Text.Length } | Select-Object -First 1
function Stop-RelaxKonOSServices { }
function Invoke-ServicesInstaller($Version, $Url) { $script:applied += "$Url/$GuardianSelected" }
function Get-StateValue($State, $Name) { $State[$Name] }
function Test-LoopbackHealth { $script:healthCalls++; $script:healthCalls -gt 1 }
$existingState = @{ guardianEnabled = $false; autoStart = $true; fileAccess = 'restricted'; listenUrl = 'http://127.0.0.1:5000' }
$GuardianSelected = $true; $AutoStartSelected = $true; $ServerPort = 5500; $targetVersion = '1.0.0'; $effectiveListenUrl = 'http://0.0.0.0:5500'
$script:applied = @(); $script:healthCalls = 0
$failed = $false
try { . ([scriptblock]::Create($configure.Extent.Text)) } catch {
    $failed = $_.Exception.Message.Contains('previous settings restored')
}
if (-not $failed -or ($script:applied -join ',') -ne 'http://0.0.0.0:5500/True,http://127.0.0.1:5000/False' -or $ServerPort -ne 5000) {
    throw 'Configuration failure did not restore the prior network and Guardian selection.'
}
# Regression: the command line carries "true"/"false" strings. A [string]-typed parameter coerces
# a boolean assignment back to "False"/"True", and a non-empty string is truthy. The resolved
# selection must therefore live in dedicated boolean variables.
$selectionAssignments = $bootstrap.FindAll({ param($node)
    $node -is [Management.Automation.Language.AssignmentStatementAst] -and
    $node.Left.Extent.Text -in @('$AutoStartSelected', '$GuardianSelected') -and
    $node.Right.Extent.Text.Contains('Resolve-Setting')
}, $true)
if ($selectionAssignments.Count -ne 2) {
    throw 'Bootstrap must resolve auto-start and Guardian selections in dedicated boolean variables.'
}
$selectionText = ($selectionAssignments | ForEach-Object { $_.Extent.Text }) -join "`n"
$resolution = [scriptblock]::Create(@"
param(
    [ValidateSet('true', 'false')][string] `$AutoStart,
    [ValidateSet('true', 'false')][string] `$GuardianEnabled,
    [string] `$Mode,
    [hashtable] `$existingState
)
`$InstallerBoundParameters = @{} + `$PSBoundParameters
function Resolve-Setting([string] `$Name, `$Explicit, `$Recorded, `$Default) {
    if (`$script:InstallerBoundParameters.ContainsKey(`$Name)) { return `$Explicit }
    if (`$null -ne `$Recorded -and -not [string]::IsNullOrWhiteSpace([string]`$Recorded)) { return `$Recorded }
    return `$Default
}
function Get-StateValue(`$State, [string] `$Name) { if (`$null -eq `$State) { return `$null }; return `$State[`$Name] }
$selectionText
[pscustomobject]@{ AutoStart = `$AutoStartSelected; Guardian = `$GuardianSelected }
"@)
foreach ($expected in @($false, $true)) {
    $literal = if ($expected) { 'true' } else { 'false' }
    $resolved = . $resolution -AutoStart $literal -GuardianEnabled $literal -Mode windowsUser -existingState @{}
    if ($resolved.AutoStart -isnot [bool] -or $resolved.AutoStart -ne $expected -or
        $resolved.Guardian -isnot [bool] -or $resolved.Guardian -ne $expected) {
        throw "Selection resolution must return real booleans for $literal."
    }
}
$inherited = . $resolution -AutoStart 'true' -Mode windowsUser -existingState @{ guardianEnabled = $true }
if ($inherited.Guardian -isnot [bool] -or -not $inherited.Guardian) {
    throw 'An installation record must still supply the Guardian selection when the request omits it.'
}
Write-Output 'PASS: Guardian registration/removal follows selection; selections resolve to real booleans; failed configuration restores prior network and component choice.'

# Exercise published monitor bindings with real file sharing but no service changes.
foreach ($name in @('Disable-GuardianServerMonitor','Enable-GuardianServerMonitor')) {
    $sourceAst = $ast
    if ($name -eq 'Disable-GuardianServerMonitor') {
        $sourceAst = [Management.Automation.Language.Parser]::ParseFile(
            (Join-Path $repository 'deployment/windows/RelaxKonOSDeploymentVerification.ps1'), [ref]$tokens, [ref]$errors)
    }
    $definition = $sourceAst.Find({ param($entry)
        $entry -is [Management.Automation.Language.FunctionDefinitionAst] -and $entry.Name -eq $name
    }, $true)
    if (-not $definition) { throw "Missing monitor binding function $name" }
    . ([scriptblock]::Create($definition.Extent.Text))
}
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('rk-guardian-binding-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture) | Out-Null
$binding = Join-Path $fixture 'server-monitor.enabled'
try {
    Disable-GuardianServerMonitor $fixture
    $rejected = $false
    try { Enable-GuardianServerMonitor $fixture 'test' 'https://example.invalid:5000/healthz' } catch { $rejected = $true }
    if (-not $rejected -or [IO.File]::Exists($binding)) { throw 'Unexpected monitor target accepted.' }
    Enable-GuardianServerMonitor $fixture 'test' 'http://127.0.0.1:5000/healthz'
    $expected = [Text.Encoding]::UTF8.GetBytes("test`nhttp://127.0.0.1:5000/healthz`n")
    if ([Convert]::ToBase64String([IO.File]::ReadAllBytes($binding)) -ne [Convert]::ToBase64String($expected)) {
        throw 'Unexpected binding bytes.'
    }
    $held = [IO.File]::Open($binding, 'Open', 'Read', 'Read')
    try {
        $blocked = $false
        try { Disable-GuardianServerMonitor $fixture 0 } catch { $blocked = $_.Exception.Message -like '*Cannot suspend*' }
        if (-not $blocked -or -not [IO.File]::Exists($binding)) { throw 'Active monitor was not protected.' }
    } finally { $held.Dispose() }
    Disable-GuardianServerMonitor $fixture
    if ([IO.Directory]::GetFileSystemEntries($fixture).Length) { throw 'Unrevoked binding or temporary file remains.' }
} finally {
    [IO.File]::Delete($binding)
    [IO.Directory]::Delete($fixture, $false)
}
Write-Output 'PASS Windows monitor binding exact bytes, target validation, in-flight block and revocation.'

# Exercise the production write/replace sequence without changing host ACLs. Owner
# checks are simulated here and are also required on the elevated acceptance host.
& {
    $source = $ast.Extent.Text
    $start = $source.LastIndexOf('if (-not $reattach)', $source.IndexOf('$agentStaging ='))
    $end = $source.IndexOf('# The Agent is privileged', $start)
    if ($start -lt 0 -or $end -lt 0) { throw 'Guardian configuration publisher missing.' }
    $reattach = $false
    $publish = [scriptblock]::Create($source.Substring($start, $end - $start))
    $guardianData = Join-Path ([IO.Path]::GetTempPath()) ('rk-guardian-publish-' + [guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($guardianData) | Out-Null
    $guardianConfig = Join-Path $guardianData 'guardian.json'
    $existing = [Security.AccessControl.FileSecurity]::new()
    $existing.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
    function Get-Acl { [CmdletBinding()] param($LiteralPath) $existing }
    function Set-Acl { [CmdletBinding()] param($LiteralPath, $AclObject) }
    try {
        foreach ($sequence in @(1, 2)) {
            $agentSettings = @{ generation = $sequence }
            & $publish
            $actual = [IO.File]::ReadAllText($guardianConfig) | ConvertFrom-Json
            if ($actual.generation -ne $sequence) { throw 'Configuration was not published.' }
        }
        $existing.SetAccessRuleProtection($true, $false)
        $invalid = $false
        try { & $publish } catch { $invalid = $_.Exception.Message -like '*explicit access rules*' }
        if (-not $invalid -or [IO.Directory]::GetFileSystemEntries($guardianData).Length -ne 1) {
            throw 'Unexpected configuration ACL accepted or temporary file retained.'
        }
    } finally {
        [IO.File]::Delete($guardianConfig)
        [IO.Directory]::Delete($guardianData, $false)
    }
}
Write-Output 'PASS Windows Guardian first publish, replace, unexpected ACL refusal and staging cleanup.'
