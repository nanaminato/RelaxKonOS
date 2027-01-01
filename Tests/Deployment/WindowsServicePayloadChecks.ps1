$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$verification = Join-Path $repository 'deployment/windows/RelaxKonOSDeploymentVerification.ps1'
. $verification
$script:checks = 0
function Check([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw $Message }
    $script:checks++
}
function Reject([scriptblock] $CheckAction, [string] $Message) {
    $rejected = $false
    try { & $CheckAction } catch { $rejected = $true }
    Check $rejected $Message
}

# Guardian handoff runs only the verifier pinned by the installed uninstall engine.
$verifierText = [IO.File]::ReadAllText($verification).Replace([string][char]13 + [char]10, [string][char]10)
$sha = [Security.Cryptography.SHA256]::Create()
try { $pinned = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($verifierText))).Replace('-','') }
finally { $sha.Dispose() }
$uninstallText = [IO.File]::ReadAllText((Join-Path $repository 'deployment/bootstrap/Uninstall-RelaxKonOS.ps1'))
Check ($uninstallText.Contains("if (`$hash -cne '$pinned')")) 'Guardian handoff verifier digest needs updating.'

# Exercise both production policy checks against a private registry root.
& {
    foreach ($item in @{
        'Assert-OfflinePoliciesDetached' = 'deployment/bootstrap/Uninstall-RelaxKonOS.ps1'
        'Test-OfflinePolicy' = 'Client/RelaxKonOS.Client/Services/ServerCenter/UninstallPreview/WindowsUninstallFacts.ps1'
    }.GetEnumerator()) {
        $errors = $null
        $ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $repository $item.Value), [ref]$null, [ref]$errors)
        Check (!$errors.Count) 'Offline policy script must parse.'
        $node = $ast.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $item.Key }, $true)
        . ([scriptblock]::Create($node.Extent.Text))
    }
    $rootName = 'Software\RelaxKonOS.Tests.' + [guid]::NewGuid().ToString('N')
    $user = [Microsoft.Win32.RegistryKey]::OpenBaseKey('CurrentUser', 'Registry64')
    $fixture = $user.CreateSubKey($rootName)
    try {
        Assert-OfflinePoliciesDetached $fixture
        Check (!(Test-OfflinePolicy $fixture)) 'Absent policies blocked preview.'
        $recovery = $fixture.CreateSubKey('SOFTWARE\RelaxKonOS')
        $grant = $fixture.CreateSubKey('SOFTWARE\Policies\RelaxKonOS')
        try {
            $recovery.SetValue('inboundrecovery', 0)
            Check (Test-OfflinePolicy $fixture) 'Preview ignored malformed recovery policy.'
            Reject { Assert-OfflinePoliciesDetached $fixture } 'Uninstall ignored recovery policy.'
            $grant.SetValue('SubscriptionRefresh', '[]')
            $recovery.DeleteValue('InboundRecovery')
            Check (Test-OfflinePolicy $fixture) 'Preview ignored subscription authorization.'
            Reject { Assert-OfflinePoliciesDetached $fixture } 'Uninstall ignored subscription authorization.'
            $grant.DeleteValue('SubscriptionRefresh')
            $recovery.SetValue('Unrelated', 1)
            Check (!(Test-OfflinePolicy $fixture)) 'Unrelated value blocked preview.'
            Assert-OfflinePoliciesDetached $fixture
        } finally {
            $recovery.Dispose()
            $grant.Dispose()
        }
    } finally {
        $fixture.Dispose()
        $user.DeleteSubKeyTree($rootName)
        $user.Dispose()
    }
    Write-Output 'PASS Windows SSH preview and uninstall engine agreed on absent, malformed inbound, subscription and unrelated registry values.'
}

# Read only the production functions. All SCM and installation state calls are local fixtures.
& {
    $tokens = $errors = $null
    $launcher = Join-Path $repository 'deployment/launcher/RelaxKonOS-Deploy.ps1'
    $ast = [Management.Automation.Language.Parser]::ParseFile($launcher, [ref]$tokens, [ref]$errors)
    Check ($errors.Count -eq 0) 'Windows launcher syntax.'
    foreach ($functionName in @('Get-ModeServiceNames', 'Get-StateFlag')) {
        $node = $ast.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and
            $n.Name -eq $functionName }, $true)
        . ([scriptblock]::Create($node.Extent.Text))
    }
    $fixture = [pscustomobject]@{ installed = $true; guardianEnabled = $true }
    function Get-ModeInstallState { 'fixture' }
    function Read-InstallState { $fixture }
    function Get-Service {
        [CmdletBinding()] param([string]$Name)
        if ($Name -ne $missing) { [IO.MemoryStream]::new() }
    }
    $missing = ''
    $expected = @('RelaxKonOSServer', 'RelaxKonOSProxyExpiry', 'RelaxKonOSCertificateRenewal', 'RelaxKonOSSubscriptionRefresh', 'RelaxKonOSTunnelWatch',
        'RelaxKonOSPrivilegedHelper', 'RelaxKonOSGuardian')
    Check ((@(Get-ModeServiceNames 'windowsSystem') -join ',') -ceq ($expected -join ',')) 'Windows service inventory mismatch.'
    $missing = 'RelaxKonOSCertificateRenewal'
    $fixture.guardianEnabled = $false
    Check ((@(Get-ModeServiceNames 'windowsSystem') -join ',') -ceq ($expected[0,1,3,4,5] -join ',')) 'Missing or disabled services reported.'
    $fixture.installed = $false
    Check (@(Get-ModeServiceNames 'windowsSystem').Count -eq 0) 'Uninstalled service names reported.'
    $fixture.installed = $true
    Check (@(Get-ModeServiceNames 'windowsUser').Count -eq 0) 'Personal mode reported system services.'
}

# Exercise the production checks without modifying real services, processes or the registry.
$tokens = $errors = $null
$installerPath = Join-Path $repository 'deployment/windows/Install-RelaxKonOSServices.ps1'
$installer = [Management.Automation.Language.Parser]::ParseFile($installerPath, [ref]$tokens, [ref]$errors)
Check ($errors.Count -eq 0) 'Service installer syntax.'
$recovery = [Management.Automation.Language.Parser]::ParseFile((Join-Path $repository 'deployment/windows/RelaxKonOSDatabaseRecovery.ps1'), [ref]$tokens, [ref]$errors)
$function = $recovery.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Get-TunnelWatchPolicy' }, $true)
. ([scriptblock]::Create($function.Extent.Text))
& {
    Check ($null -eq (Get-TunnelWatchPolicy $null)) 'Fresh installation must not select a tunnel.'
    $alerts = [pscustomobject]@{ TunnelServiceId = [guid]::NewGuid().ToString('N'); TunnelDefinitionId = [guid]::NewGuid().ToString('D'); TunnelSampleSeconds = 5 }
    $inputSettings = [pscustomobject]@{ EventAlerts = $alerts }
    $selected = Get-TunnelWatchPolicy $inputSettings
    Check ($selected.Enabled -and $selected.TunnelServiceId -ceq ([guid]$alerts.TunnelServiceId).ToString('D') -and
        $selected.TunnelDefinitionId -ceq $alerts.TunnelDefinitionId -and $selected.TunnelSampleSeconds -eq 5) 'Watch target lost.'
    $dockerOnly = [pscustomobject]@{ EventAlerts = [pscustomobject]@{
        DockerServiceProbeEnabled = $true; DockerStoppedSamples = 4
        DockerSampleSeconds = 5; DockerApiProbeEnabled = $true; DockerInventoryProbeEnabled = $false
        DockerContainerLogsId = ('a' * 64); DockerImageInspectId = ('sha256:' + 'c' * 64)
        DockerVolumeInspectName = 'test_vol'; DockerHost = 'not-allowed'
    } }
    $activation = $installer.Find({ param($n)
        $n -is [Management.Automation.Language.AssignmentStatementAst] -and $n.Left.Extent.Text -eq '$dockerWatchActive'
    }, $true)
    $selectWorker = [scriptblock]::Create($activation.Extent.Text)
    foreach ($kind in 'Container','Image','Network','Volume') {
        $key = "Docker${kind}ListProbeEnabled"
        $selection = [pscustomobject]@{ EventAlerts = [pscustomobject]@{ $key = $true } }
        $watchPolicy = Get-TunnelWatchPolicy $selection
        . $selectWorker
        Check ($dockerWatchActive -and $watchPolicy[$key] -and !$watchPolicy.TunnelServiceId) "Lost $key activation."
        $selection.EventAlerts.$key = 'true'
        Reject { Get-TunnelWatchPolicy $selection } "Non-boolean $key accepted."
    }
    $watchPolicy = Get-TunnelWatchPolicy ([pscustomobject]@{ EventAlerts = [pscustomobject]@{
        DockerSampleSeconds = 5; DockerStoppedSamples = 4; DockerServiceProbeEnabled = $false
    } })
    . $selectWorker
    Check (!$dockerWatchActive) 'Timing options alone activated the Docker standby worker.'
    $watchPolicy.DockerServiceProbeEnabled = $true
    . $selectWorker
    Check ($dockerWatchActive) 'SCM-only policy did not activate the Docker standby worker.'
    $watchPolicy.Enabled = $false
    . $selectWorker
    Check (!$dockerWatchActive) 'Disabled event alerts activated the Docker standby worker.'
    $policy = Get-TunnelWatchPolicy $dockerOnly
    Check ($policy.Count -eq 9 -and $policy.DockerServiceProbeEnabled -and $policy.DockerStoppedSamples -eq 4 -and
        $policy.DockerApiProbeEnabled -and !$policy.DockerInventoryProbeEnabled -and
        $policy.DockerContainerLogsId -ceq ('a' * 64) -and !$policy.ContainsKey('DockerHost') -and
        !$policy.ContainsKey('TunnelServiceId')) 'Docker standby settings lost or expanded.'
    foreach ($bad in @{'DockerStoppedSamples'=11; 'DockerServiceProbeEnabled'=1; 'DockerSampleSeconds'=4; 'DockerApiProbeEnabled'='true'; 'DockerContainerLogsId'=('A' * 64);
        'DockerVolumeInspectName'='../unsafe'; 'DockerImageInspectId'=('a' * 64)}.GetEnumerator()) {
        $key = $bad.Key
        $saved = $dockerOnly.EventAlerts.$key
        $dockerOnly.EventAlerts.$key = $bad.Value
        Reject { Get-TunnelWatchPolicy $dockerOnly } 'Invalid Docker policy accepted.'
        $dockerOnly.EventAlerts.$key = $saved
    }
    $alerts.TunnelSampleSeconds = 1
    Reject { Get-TunnelWatchPolicy $inputSettings } 'Invalid interval accepted.'
    $alerts.TunnelSampleSeconds = 60
    $alerts.TunnelDefinitionId = $null
    Reject { Get-TunnelWatchPolicy $inputSettings } 'Partial target accepted.'
}
Check ($installer.Extent.Text.Contains('$subscriptionSid + '':(RA,S)''')) 'Pinned subscription reads need synchronous root handles.'
Check ($installer.Extent.Text -notmatch "'engines\\mihomo(?:\\|')") 'Installer must not manufacture retained runtime evidence.'
& {
    $restart = $installer.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and
        $n.Name -eq 'Restart-InstalledServer' }, $true)
    . ([scriptblock]::Create($restart.Extent.Text))
    $fixture = @{ Starts = 0; Delayed = $true; Polls = 0; Failure = $true; SecondFailure = $false; Event = 'server'; Process = $null }
    $serviceRow = [pscustomobject]@{ Name = 'server'; State = 'Stopped'; ProcessId = 0; PathName = 'expected'
        StartName = 'NT AUTHORITY\LocalService' }
    function Restart-Service { [CmdletBinding()] param([string]$Name,[switch]$Force)
        if ($fixture.Failure) { throw 'simulated start failure' }
    }
    function Start-Service { [CmdletBinding()] param([string]$Name)
        $fixture.Starts++
        if ($fixture.SecondFailure) { throw 'simulated retry failure' }
    }
    function Start-Sleep { param($Milliseconds) $fixture.Polls++ }
    function Get-WinEvent { [CmdletBinding()] param($FilterHashtable)
        if ($fixture.Delayed -and $fixture.Polls -lt 2) { return }
        if ($FilterHashtable.Id -eq 7009 -and $FilterHashtable.ProviderName -eq 'Service Control Manager') {
            [pscustomobject]@{ TimeCreated=Get-Date; Properties=@(@{},@{Value=$fixture.Event}) }
        }
    }
    function Get-CimInstance { [CmdletBinding()] param($ClassName,$Filter)
        if ($ClassName -eq 'Win32_Service') { $serviceRow }
        elseif ($fixture.Delayed -and $fixture.Polls -eq 2) { @{CommandLine='expected'} }
        elseif ($fixture.Process) { $fixture.Process }
    }
    Restart-InstalledServer server expected -WarningAction SilentlyContinue
    Check ($fixture.Starts -eq 1 -and $fixture.Polls -eq 3) 'Expected delayed event and process exit before a single retry.'
    $fixture.Delayed = $false
    $fixture.Event = 'another'
    Reject { Restart-InstalledServer server expected } 'An unrelated event authorized a retry.'
    $fixture.Event = 'server'
    Reject { Restart-InstalledServer server replacement } 'Changed path allowed retry.'
    $serviceRow.State = 'Start Pending'
    Reject { Restart-InstalledServer server expected } 'Pending service allowed retry.'
    $serviceRow.State = 'Stopped'
    $fixture.Process = @{CommandLine='expected'}
    Reject { Restart-InstalledServer server expected } 'Duplicate process allowed retry.'
    $fixture.Process = $null
    Check ($fixture.Starts -eq 1) 'Unexpected restart attempted.'
    $fixture.SecondFailure = $true
    Reject { Restart-InstalledServer server expected -WarningAction SilentlyContinue } 'Failed retry not propagated.'
    Check ($fixture.Starts -eq 2) 'Unbounded service retry.'
    Write-Output 'PASS verified SCM cold start retry and ambiguous service rejection'
}
$compose = $installer.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'New-ComposeDirectoryAcl' }, $true)
. ([scriptblock]::Create($compose.Extent.Text))
$testSid = 'S-1-5-80-100-200-300-400-500'
$acl = New-ComposeDirectoryAcl $testSid
$rules = $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])
Check ($acl.AreAccessRulesProtected -and $rules.Count -eq 3 -and
    @($rules | Where-Object { $_.IdentityReference.Value -in @('S-1-5-18','S-1-5-32-544') -and
        $_.FileSystemRights -eq 'FullControl' }).Count -eq 2) 'Unexpected Compose administrators.'
$writer = $rules | Where-Object { $_.IdentityReference.Value -eq $testSid }
Check ($writer.AccessControlType -eq 'Allow' -and $writer.InheritanceFlags -eq 'ContainerInherit, ObjectInherit' -and
    $writer.FileSystemRights -eq 'Modify, Synchronize') 'Unexpected Compose service rights.'
Reject { New-ComposeDirectoryAcl 'S-1-5-19' } 'Shared LocalService granted Compose access.'
# Isolate the copy decision after PFX validation. No certificate store or files are touched.
& {
    $pfx = $installer.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and
        $n.Name -eq 'Install-BootstrapCertificate' }, $true)
    $decision = $pfx.FindAll({ param($n) $n -is [Management.Automation.Language.IfStatementAst] -and
        $n.Extent.Text.Contains('Copy-Item -LiteralPath $CertificatePath') }, $true) |
        Sort-Object { $_.Extent.Text.Length } | Select-Object -First 1
    $copy = [scriptblock]::Create($decision.Extent.Text)
    $destination = 'C:\Data\server\certificates\bootstrap.pfx'
    $calls = [Collections.Generic.List[string]]::new()
    function Copy-Item([string]$LiteralPath,[string]$Destination,[switch]$Force) { $calls.Add($LiteralPath) }
    foreach ($CertificatePath in @($destination, 'c:\data\server\certificates\.\bootstrap.pfx')) {
        . $copy
        Check ($calls.Count -eq 0) 'Ordinary maintenance attempted to overwrite the installed PFX with itself.'
    }
    $CertificatePath = 'C:\other.pfx'
    . $copy
    Check ($calls.Count -eq 1 -and $calls[0] -eq $CertificatePath) 'A replacement PFX must still be copied.'
}
$project = $installer.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'New-OfflineWorkerSettings' }, $true)
. ([scriptblock]::Create($project.Extent.Text))
$previous = '{"Jwt":{"Secret":"private"},"ModuleManagement":{"Authority":"managed","Mode":"recovery","Secret":"private"},"Modules":{"Certificates":{"Enabled":false,"Secret":"private"}}}' | ConvertFrom-Json
$settings = New-OfflineWorkerSettings 'C:\Data\server' $previous
Check ($settings.ModuleManagement.Mode -eq 'recovery' -and $settings.ModuleManagement.Authority -eq 'managed' -and
    $settings.Modules.Certificates.Enabled -eq $false -and ($settings | ConvertTo-Json -Depth 8) -notmatch 'private') 'Worker configuration only carries module selection.'
Check ($settings.Storage.DatabasePath -eq 'C:\Data\server\relaxkonos.db' -and
    $settings.Certificate.StorageRoot -eq 'C:\Data\server\managed-certificates') 'Wrong worker storage.'
$policy = '{"Certificate":{"DirectoryUrl":"https://ca.example.test:4433/dir","ChallengeRoot":"C:\\Data\\challenge","RenewalFallbackDays":7,"RenewalRetryMaxAttempts":2,"RenewalRetryBaseDelayMinutes":15,"VersionRetentionCount":4,"Password":"private","StorageRoot":"private"}}' | ConvertFrom-Json
$copied = (New-OfflineWorkerSettings 'C:\Data\server' $policy).Certificate
Check ($copied.Count -eq 7 -and $copied.DirectoryUrl -ceq $policy.Certificate.DirectoryUrl -and
    $copied.ChallengeRoot -eq 'C:\Data\challenge' -and $copied.RenewalFallbackDays -eq 7 -and
    $copied.RenewalRetryMaxAttempts -eq 2 -and $copied.RenewalRetryBaseDelayMinutes -eq 15 -and
    $copied.VersionRetentionCount -eq 4 -and ($copied | ConvertTo-Json) -notmatch 'private') 'Certificate policy changed.'
foreach ($bad in @($null, '', 'http://ca.test/', 'https://user@ca.test/', 'https://ca.test/dir?k=v','https://ca.test/#fragment',42)) {
    $policy.Certificate.DirectoryUrl = $bad
    Reject { New-OfflineWorkerSettings 'C:\Data\server' $policy } 'Unsafe CA accepted.'
}
$policy.Certificate.DirectoryUrl = $copied.DirectoryUrl
$removeAst = [Management.Automation.Language.Parser]::ParseInput($uninstallText, [ref]$tokens, [ref]$errors)
Check ($errors.Count -eq 0) 'Uninstaller syntax.'
$detached = $removeAst.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and
    $n.Name -eq 'Assert-UninstallerModulesDetached' }, $true)
. ([scriptblock]::Create($detached.Extent.Text))
$running = [Diagnostics.Process]::GetCurrentProcess()
try { $mappedRoot = [IO.Path]::GetDirectoryName($running.MainModule.FileName) } finally { $running.Dispose() }
$unrelated = Join-Path $mappedRoot ('not-loaded-' + [guid]::NewGuid().ToString('N'))
Assert-UninstallerModulesDetached @($unrelated, $mappedRoot.Substring(0, $mappedRoot.Length - 1))
Reject { Assert-UninstallerModulesDetached @($mappedRoot.ToLowerInvariant() + '\') } 'Mapped program directory accepted.'
Reject { Assert-UninstallerModulesDetached @($unrelated,$mappedRoot) } 'Mapped data directory accepted.'
$preflight = $uninstallText.IndexOf('Assert-UninstallerModulesDetached $removalRoots')
Check ($preflight -gt 0 -and $preflight -lt $uninstallText.IndexOf('Write-Host $Text.elevation') -and
    $preflight -lt $uninstallText.IndexOf('Stop-Service')) 'Caller libraries must be checked before elevation and service stops.'
$retain = $removeAst.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and
    $n.Name -eq 'New-RetainedHostIdentity' }, $true)
. ([scriptblock]::Create($retain.Extent.Text))
$policy | Add-Member NoteProperty EventAlerts ([pscustomobject]@{
    Enabled = $true; TunnelDefinitionId = [guid]::NewGuid().ToString(); TunnelServiceId = [guid]::NewGuid().ToString()
    TunnelSampleSeconds = 17; SharedSecret = 'private'
    DockerServiceProbeEnabled = $true; DockerStoppedSamples = 6
    DockerContainerStatsId = ('b' * 64); DockerVersionProbeEnabled = $true; DockerSampleSeconds = 9
})
$retained = New-RetainedHostIdentity $policy 'windowsSystem'
$restored = Get-TunnelWatchPolicy ($retained | ConvertTo-Json -Depth 5 | ConvertFrom-Json)
Check ($restored.Enabled -and $restored.TunnelDefinitionId -ceq $policy.EventAlerts.TunnelDefinitionId -and
    $restored.TunnelServiceId -ceq $policy.EventAlerts.TunnelServiceId -and $restored.TunnelSampleSeconds -eq 17 -and
    !$retained.EventAlerts.SharedSecret) 'Reinstalled tunnel watch target drifted or retained a key.'
Check ($restored.DockerContainerStatsId -ceq ('b' * 64) -and $restored.DockerVersionProbeEnabled -and
    $restored.DockerServiceProbeEnabled -and $restored.DockerStoppedSamples -eq 6 -and $restored.DockerSampleSeconds -eq 9) 'Reinstalled Docker targets changed.'
Check (!(New-RetainedHostIdentity $policy 'windowsUser').EventAlerts) 'Personal install inherited system watch policy.'
$reinstalled = New-OfflineWorkerSettings 'C:\Data\server' ($retained | ConvertTo-Json -Depth 4 | ConvertFrom-Json)
Check ($retained.Certificate.Count -eq 6 -and ($retained | ConvertTo-Json -Depth 4) -notmatch 'private|StorageRoot' -and
    $reinstalled.Certificate.DirectoryUrl -ceq $policy.Certificate.DirectoryUrl -and
    $reinstalled.Certificate.VersionRetentionCount -eq 4) 'Retained CA policy changed.'
Check (!(New-RetainedHostIdentity $policy 'windowsUser').Certificate) 'Personal install inherited system renewal policy.'
$policy.Certificate | Add-Member NoteProperty DirectoryRootDer 'not-a-certificate'
Reject { New-OfflineWorkerSettings 'C:\Data\server' $policy } 'Invalid CA certificate accepted.'
Check ((New-RetainedHostIdentity $policy 'windowsSystem').Certificate.DirectoryRootDer -eq 'not-a-certificate') 'CA missing on reactivation.'
$policy.Certificate.DirectoryRootDer = @{ Secret = 'private' }
Reject { New-RetainedHostIdentity $policy 'windowsSystem' } 'Nested CA policy retained.'
$policy.Certificate.PSObject.Properties.Remove('DirectoryRootDer')
$policy.Certificate.RenewalFallbackDays = $false
Reject { New-OfflineWorkerSettings 'C:\Data\server' $policy } 'Invalid renewal schedule accepted.'
$policy.Certificate.RenewalFallbackDays = 10
$policy.Certificate.ChallengeRoot = '..\challenge'
Reject { New-OfflineWorkerSettings 'C:\Data\server' $policy } 'Relative challenge root accepted.'
$previous.Modules.Certificates.Enabled = 'false'
Reject { New-OfflineWorkerSettings 'C:\Data\server' $previous } 'Ambiguous module selection accepted.'
$fresh = New-OfflineWorkerSettings 'C:\Data\server' $null
Check ($fresh.Server.Mode -eq 'system' -and $fresh.PrivilegedHelper.UserExecutionBackend -eq 'disabled' -and
    -not $fresh.PrivilegedHelper.SharedSecret) 'Fresh worker received authority.'
$root = 'C:\Program Files\RelaxKonOS\versions\0.1.5'
# Read only this test runner. Do not log the account, SID, or command line.
$self = Get-CimInstance Win32_Process -Filter "ProcessId=$PID" -ErrorAction Stop
$selfOwner = Invoke-CimMethod -InputObject $self -MethodName GetOwnerSid -ErrorAction Stop
$selfSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
Check ($selfOwner.ReturnValue -eq 0 -and $selfOwner.Sid -eq $selfSid) 'Native process owner query failed.'
if ($selfSid -notin 'S-1-5-18','S-1-5-19') {
    $foreignService = [pscustomobject]@{ State='Running'; ProcessId=$PID; PathName=$self.CommandLine
        StartName='NT AUTHORITY\LocalService' }
    $refused = $false
    try { Assert-WindowsServiceBinding $foreignService $self.ExecutablePath LocalService $self.CommandLine }
    catch { $refused = $_.Exception.Message -eq 'Running service identity mismatch.' }
    Check $refused 'An ordinary user process passed as LocalService.'
    Write-Output 'PASS native CIM owner matches caller and rejects impersonated service registration.'
}
$script:services = @{}
$script:processes = @{}
$script:reads = 0
$script:changeDuringRead = $false
function Get-CimInstance {
    [CmdletBinding()] param([string] $ClassName, [string] $Filter)
    if ($ClassName -eq 'Win32_Service') {
        $name = [regex]::Match($Filter, "Name='([^']+)'").Groups[1].Value
        $script:reads++
        if ($script:changeDuringRead -and $script:reads -eq 2) {
            return [pscustomobject]@{ State = 'Running'; ProcessId = 888; PathName = $script:services[$name].PathName }
        }
        return $script:services[$name]
    }
    if ($ClassName -eq 'Win32_Process') { return $script:processes[[int]($Filter -replace 'ProcessId=', '')] }
    throw "Unexpected CIM class $ClassName"
}
function Invoke-CimMethod {
    [CmdletBinding()]param($InputObject, $MethodName)
    if ($MethodName -ne 'GetOwnerSid') { throw 'Unexpected method.' }
    [pscustomobject]@{ ReturnValue = $InputObject.OwnerResult; Sid = $InputObject.OwnerSid }
}
function Set-Fixture([string] $Name, [string] $Executable, [int] $Number) {
    $system = $Name -in 'RelaxKonOSPrivilegedHelper','RelaxKonOSGuardian' -or $Name -like 'RelaxKonOSPersonalHelper-*'
    $account = if ($system) { 'LocalSystem' } else { 'NT AUTHORITY\LocalService' }
    $sid = if ($system) { 'S-1-5-18' } else { 'S-1-5-19' }
    $script:services[$Name] = [pscustomobject]@{ State = 'Running'; StartMode = 'Auto'; StartName = $account; ProcessId = $Number; PathName = ('"' + $Executable + '" --config "C:\Data\config.json"') }
    if ($Name -eq 'RelaxKonOSServer') { $script:services[$Name].PathName = '"' + $Executable + '" --urls "http://localhost:5000"' }
    if ($Name -eq 'RelaxKonOSGuardian') { $script:services[$Name].PathName = '"' + $Executable + '" --config "C:\Data\guardian\guardian.json"' }
    if ($Name -eq 'RelaxKonOSPrivilegedHelper') { $script:services[$Name].PathName = '"' + $Executable + '" --windows-service --config "C:\Data\privileged-helper\helper.json"' }
    $script:processes[$Number] = [pscustomobject]@{ ExecutablePath = $Executable
        CommandLine = $script:services[$Name].PathName; OwnerSid = $sid; OwnerResult = 0 }
    $script:reads = 0
}
$server = Join-Path $root 'server\RelaxKonOS.Server.exe'
$helper = Join-Path $root 'privileged-helper\RelaxKonOS.PrivilegedHelper.exe'
$guardian = 'C:\Program Files\RelaxKonOS\guardian-service\0.1.5\RelaxKonOS.Guardian.Agent.exe'
$fixturePolicies = Get-WindowsServicePolicies $root 'C:\Data' 'http://localhost:5000'
$probe = Join-Path $repository 'Client/RelaxKonOS.Client/Services/ServerCenter/UninstallPreview/WindowsUninstallFacts.ps1'
$tree = [Management.Automation.Language.Parser]::ParseFile($probe,[ref]$null,[ref]$null)
$definition = $tree.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Test-IntegrationRegistration'},$true)
. ([scriptblock]::Create($definition.Extent.Text))
foreach ($item in $fixturePolicies.Keys) {
    $kind = $item.Replace('RelaxKonOS','').Replace('PrivilegedHelper','Helper').Replace('CertificateRenewal','CertificateRenewalService').Replace('SubscriptionRefresh','SubscriptionRefreshService')
    $itemPolicy = $fixturePolicies[$item]
    $owner = if ($itemPolicy.Account -eq 'LocalSystem') { 'LocalSystem' } else { 'NT AUTHORITY\LocalService' }
    $url = 'http://localhost:5000/'
    Check (Test-IntegrationRegistration $kind $itemPolicy.Executable $itemPolicy.Command $owner 'C:\Data' $url) "SSH rejected $item."
    Check (!(Test-IntegrationRegistration $kind $itemPolicy.Executable $itemPolicy.Command 'NetworkService' 'C:\Data' $url)) "SSH accepted foreign owner for $item."
    Check (!(Test-IntegrationRegistration $kind $itemPolicy.Executable ($itemPolicy.Command + ' --foreign') $owner 'C:\Data' $url)) "SSH accepted foreign role for $item."
    Check (!(Test-IntegrationRegistration $kind $itemPolicy.Executable ($itemPolicy.Command.Replace('0.1.5','0.1.4')) $owner 'C:\Data' $url)) "SSH accepted wrong version for $item."
}
Write-Output 'PASS seven SSH service registrations matched deployment policy and rejected wrong role, version and account.'

Set-Fixture RelaxKonOSServer $server 101
Set-Fixture RelaxKonOSCertificateRenewal $server 105
$renewal = $script:services.RelaxKonOSCertificateRenewal
$renewal.PathName = '"' + $server + '" certificate-renewal-worker'
$renewal.StartName = 'LocalSystem'
Reject { Assert-WindowsServicePayload RelaxKonOSCertificateRenewal $server $true LocalService $fixturePolicies.RelaxKonOSCertificateRenewal.Command } 'Wrong worker identity accepted.'
$renewal.StartName = 'NT AUTHORITY\LocalService'
$renewal.PathName += ' --urls http://localhost'
Reject { Assert-WindowsServicePayload RelaxKonOSCertificateRenewal $server $true LocalService $fixturePolicies.RelaxKonOSCertificateRenewal.Command } 'Unexpected worker arguments accepted.'
$renewal.PathName = '"' + $server + '" certificate-renewal-worker'
Set-Fixture RelaxKonOSSubscriptionRefresh $server 106
$subscription = $script:services.RelaxKonOSSubscriptionRefresh
$subscription.PathName = '"' + $server + '" subscription-refresh-worker'
$subscription.StartName = 'LocalSystem'
Reject { Assert-WindowsServicePayload RelaxKonOSSubscriptionRefresh $server $true LocalService $fixturePolicies.RelaxKonOSSubscriptionRefresh.Command } 'Wrong worker identity accepted.'
$subscription.StartName = 'NT AUTHORITY\LocalService'
$subscription.PathName += ' --urls http://localhost'
Reject { Assert-WindowsServicePayload RelaxKonOSSubscriptionRefresh $server $true LocalService $fixturePolicies.RelaxKonOSSubscriptionRefresh.Command } 'Unexpected worker arguments accepted.'
$subscription.PathName = '"' + $server + '" subscription-refresh-worker'
Set-Fixture RelaxKonOSTunnelWatch $server 107
$tunnelWatch = $script:services.RelaxKonOSTunnelWatch
$tunnelWatch.PathName = '"' + $server + '" tunnel-watch-worker'
$tunnelWatch.StartName = 'LocalSystem'
Reject { Assert-WindowsServicePayload RelaxKonOSTunnelWatch $server $true LocalService $fixturePolicies.RelaxKonOSTunnelWatch.Command } 'Wrong worker identity accepted.'
$tunnelWatch.StartName = 'NT AUTHORITY\LocalService'
$tunnelWatch.PathName += ' --urls http://localhost'
Reject { Assert-WindowsServicePayload RelaxKonOSTunnelWatch $server $true LocalService $fixturePolicies.RelaxKonOSTunnelWatch.Command } 'Unexpected worker arguments accepted.'
$tunnelWatch.PathName = '"' + $server + '" tunnel-watch-worker'
Set-Fixture RelaxKonOSProxyExpiry $server 104
$script:services.RelaxKonOSProxyExpiry.PathName = '"' + $server + '" proxy-expiry-worker'
Set-Fixture RelaxKonOSPrivilegedHelper $helper 102
Set-Fixture RelaxKonOSGuardian $guardian 103
foreach ($item in $script:services.Values) { $script:processes[$item.ProcessId].CommandLine = $item.PathName }
Assert-WindowsDeploymentPayload $root windowsSystem 'C:\Data' $true $true 'http://localhost:5000'
Check $true 'Current system services pass.'
foreach ($component in @('RelaxKonOSServer', 'RelaxKonOSProxyExpiry', 'RelaxKonOSCertificateRenewal', 'RelaxKonOSSubscriptionRefresh', 'RelaxKonOSTunnelWatch', 'RelaxKonOSPrivilegedHelper', 'RelaxKonOSGuardian')) {
    $service = $script:services[$component]
    $original = $service.PathName
    $service.PathName = $original.Replace('0.1.5', 'gitfix')
    Reject { Assert-WindowsDeploymentPayload $root windowsSystem 'C:\Data' $true $true 'http://localhost:5000' } "Old $component service configuration must fail."
    $service.PathName = $original
    $process = $script:processes[[int]$service.ProcessId]
    $original = $process.ExecutablePath
    $process.ExecutablePath = $original.Replace('0.1.5', 'gitfix')
    Reject { Assert-WindowsDeploymentPayload $root windowsSystem 'C:\Data' $true $true 'http://localhost:5000' } "Old $component running process must fail."
    $process.ExecutablePath = $original
}
foreach ($item in $script:services.Keys) {
    $svc = $script:services[$item]
    $process = $script:processes[$svc.ProcessId]
    $svc.StartMode = 'Manual'
    Reject { Assert-WindowsDeploymentPayload $root windowsSystem 'C:\Data' $true $true 'http://localhost:5000' } "Unexpected manual mode accepted for $item."
    $svc.StartMode = 'Auto'
    $saved = $svc.StartName
    $svc.StartName = 'NetworkService'
    Reject { Assert-WindowsDeploymentPayload $root windowsSystem 'C:\Data' $true $true 'http://localhost:5000' } "Unexpected service account accepted for $item."
    $svc.StartName = $saved
    $process.CommandLine += ' --unexpected'
    Reject { Assert-WindowsDeploymentPayload $root windowsSystem 'C:\Data' $true $true 'http://localhost:5000' } "Wrong process arguments accepted for $item."
    $process.CommandLine = $svc.PathName
    $saved = $process.OwnerSid
    $process.OwnerSid = 'S-1-5-20'
    Reject { Assert-WindowsDeploymentPayload $root windowsSystem 'C:\Data' $true $true 'http://localhost:5000' } "Wrong running account accepted for $item."
    $process.OwnerSid = $saved
    $process.OwnerResult = 2
    Reject { Assert-WindowsDeploymentPayload $root windowsSystem 'C:\Data' $true $true 'http://localhost:5000' } "Failed SID query accepted for $item."
    $process.OwnerResult = 0
}
foreach ($item in $script:services.Keys) {
    if ($item -ne 'RelaxKonOSPrivilegedHelper') { $script:services[$item].StartMode = 'Manual' }
}
Assert-WindowsDeploymentPayload $root windowsSystem 'C:\Data' $true $false 'http://localhost:5000'
Check $true 'Manual mode still requires running services and automatic Helper.'
$script:services.RelaxKonOSPrivilegedHelper.StartMode = 'Manual'
Reject { Assert-WindowsDeploymentPayload $root windowsSystem 'C:\Data' $true $false 'http://localhost:5000' } 'Manual Helper accepted.'
foreach ($svc in $script:services.Values) { $svc.StartMode = 'Auto' }
$script:services.RelaxKonOSProxyExpiry.PathName = '"' + $server + '" PROXY-EXPIRY-WORKER'
$script:processes[104].CommandLine = $script:services.RelaxKonOSProxyExpiry.PathName
Reject { Assert-WindowsDeploymentPayload $root windowsSystem 'C:\Data' $true $true 'http://localhost:5000' } 'Wrong case in expiry command accepted.'
$script:services.RelaxKonOSProxyExpiry.PathName = '"' + $server + '" proxy-expiry-worker'
$script:processes[104].CommandLine = $script:services.RelaxKonOSProxyExpiry.PathName
foreach ($item in $script:services.Keys) {
    $svc = $script:services[$item]
    $process = $script:processes[$svc.ProcessId]
    $saved = $svc.PathName
    $svc.PathName += ' --foreign'
    $process.CommandLine = $svc.PathName
    Reject { Assert-WindowsDeploymentPayload $root windowsSystem 'C:\Data' $true $true 'http://localhost:5000' } "Consistent but foreign role accepted for $item."
    $svc.PathName = $process.CommandLine = $saved
    $svc.State = 'Stopped'
    $number = $svc.ProcessId
    $svc.ProcessId = 0
    $policyItem = $fixturePolicies[$item]
    Assert-WindowsServiceBinding $svc $policyItem.Executable $policyItem.Account $policyItem.Command
    $svc.ProcessId = $number
    Reject { Assert-WindowsServiceBinding $svc $policyItem.Executable $policyItem.Account $policyItem.Command } "Stopped $item retained a PID."
    $svc.State = 'Running'
}
$script:services.Remove('RelaxKonOSGuardian')
Assert-WindowsDeploymentPayload $root windowsSystem 'C:\Data' $false $true 'http://localhost:5000'
Check $true 'Unselected Guardian is not required.'
$script:services.RelaxKonOSServer.PathName = $server + ' --urls http://localhost:5000'
Reject { Assert-WindowsServicePayload RelaxKonOSServer $server $true LocalService $fixturePolicies.RelaxKonOSServer.Command } 'Unquoted service path with spaces must fail.'
Set-Fixture RelaxKonOSServer $server 101
$script:processes[101].ExecutablePath = $null
Reject { Assert-WindowsServicePayload RelaxKonOSServer $server $true LocalService $fixturePolicies.RelaxKonOSServer.Command } 'Unavailable process path must fail closed.'
Set-Fixture RelaxKonOSServer $server 101
$script:services.RelaxKonOSServer.ProcessId = 0
Reject { Assert-WindowsServicePayload RelaxKonOSServer $server $true LocalService $fixturePolicies.RelaxKonOSServer.Command } 'Stopped service must fail.'
Set-Fixture RelaxKonOSServer $server 101
$script:changeDuringRead = $true
Reject { Assert-WindowsServicePayload RelaxKonOSServer $server $true LocalService $fixturePolicies.RelaxKonOSServer.Command } 'SCM process change during inspection must fail.'
$script:changeDuringRead = $false
Assert-DeploymentExecutablePath $server.ToUpperInvariant() $server 'Case-insensitive Windows path'
Check $true 'Path case does not change identity.'

$script:started = [datetime]::Parse('2026-10-24T01:00:00Z').ToUniversalTime()
$script:runtime = [pscustomobject]@{ pid = 201; executable = $server; startedAtUtc = $script:started.ToString('O') }
$script:personalProcess = [pscustomobject]@{ Path = $server; StartTime = $script:started }
function Get-Content { [CmdletBinding()] param([string] $LiteralPath, [switch] $Raw, [string] $Encoding) $script:runtime | ConvertTo-Json }
function Get-Process { [CmdletBinding()] param([int] $Id) $script:personalProcess }
Assert-WindowsDeploymentPayload $root windowsUser 'C:\Data' $false $true 'http://localhost:5000'
Check $true 'Current personal runtime passes.'
$script:runtime.executable = $server.Replace('0.1.5', 'gitfix')
Reject { Assert-WindowsPersonalPayload 'C:\Data' $server } 'Old personal runtime record must fail.'
$script:runtime.executable = $server
$script:personalProcess.Path = $server.Replace('0.1.5', 'gitfix')
Reject { Assert-WindowsPersonalPayload 'C:\Data' $server } 'Old personal running process must fail.'
$script:personalProcess.Path = $server
$script:personalProcess.StartTime = $script:started.AddSeconds(1)
Reject { Assert-WindowsPersonalPayload 'C:\Data' $server } 'Reused personal PID must fail.'
$script:personalProcess.StartTime = $script:started
Remove-Item Function:\Get-Content

# The runtime producer writes BOM-less UTF-8 even on Windows PowerShell.
$testData = Join-Path ([IO.Path]::GetTempPath()) ('rk-runtime-' + [guid]::NewGuid().ToString('N'))
$recordFile = Join-Path $testData 'runtime.json'
$null = New-Item -ItemType Directory -Path $testData
try {
    $unicodeRoot = 'C:\Users\' + [char]0x7528 + [char]0x6237 + '\versions\test'
    $unicodeExe = Join-Path $unicodeRoot 'server\RelaxKonOS.Server.exe'
    $script:personalProcess.Path = $unicodeExe
    $script:runtime.executable = $unicodeExe
    [IO.File]::WriteAllText($recordFile, ($script:runtime | ConvertTo-Json -Compress), [Text.UTF8Encoding]::new($false))
    Assert-WindowsDeploymentPayload $unicodeRoot windowsUser $testData $false $true 'http://localhost:5000'
    Check $true 'Personal runtime must match the UTF-8 executable path.'
    Reject { Assert-WindowsPersonalPayload $testData $server } 'Changed personal executable path must still fail.'
    'PASS personal runtime verified a Unicode executable path and rejected a different path'
} finally {
    $script:personalProcess.Path = $server
    $script:runtime.executable = $server
    [IO.File]::Delete($recordFile)
    [IO.Directory]::Delete($testData)
}

$tokens = $null; $errors = $null
$bootstrap = [Management.Automation.Language.Parser]::ParseFile((Join-Path $repository 'deployment/bootstrap/Install-RelaxKonOS.ps1'), [ref]$tokens, [ref]$errors)
Check ($errors.Count -eq 0) 'Bootstrap parses.'
& {
    foreach ($name in @('Get-StateValue','Assert-OfflineWorkerPayload','Assert-ActivationPayloads')) {
        $node = $bootstrap.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name }, $true)
        . ([scriptblock]::Create($node.Extent.Text))
    }
    $Mode = 'windowsSystem'
    $GuardianSelected = $true
    $existingState = [pscustomobject]@{ version = 'active' }
    function Get-VersionRoot([string] $v) { "C:\versions\$v" }
    function Get-Content {
        [CmdletBinding()] param([string] $LiteralPath, [switch] $Raw, [string] $Encoding)
        if ($LiteralPath -in @('C:\guardian\RelaxKonOS.Guardian.Agent.runtimeconfig.json',
            'C:\versions\active\guardian\RelaxKonOS.Guardian.Agent.runtimeconfig.json')) {
            return '{"runtimeOptions":{"configProperties":{"RelaxKonOS.GuardianHeartbeat":' + $agentMarker + '}}}'
        }
        $value = switch ($LiteralPath) {
            'C:\candidate\RelaxKonOS.Server.runtimeconfig.json' { $targetMarker }
            'C:\versions\active\server\RelaxKonOS.Server.runtimeconfig.json' { $activeMarker }
            default { throw 'Unexpected runtime path.' }
        }
        $inbound = if ($LiteralPath -like '*\active\*') { $currentInbound } else { $candidateInbound }
        $property = if ($inbound) { '"RelaxKonOS.InboundRecoveryPolicy":' + $inbound + ',' } else { '' }
        return '{"runtimeOptions":{"configProperties":{' + $property + '"RelaxKonOS.DockerServiceAndApiWatch":' + $dockerMarker + ',"RelaxKonOS.GuardianHeartbeat":' + $heartbeatMarker + ',"RelaxKonOS.TunnelWatchService":' + $watchMarker + ',"RelaxKonOS.SubscriptionRefreshService":' + $subscriptionMarker + ',"RelaxKonOS.CertificateRenewalService":' + $value + '}}}'
    }
    $dockerMarker = $heartbeatMarker = $agentMarker = 'true'
    $watchMarker = 'true'
    $subscriptionMarker = 'true'
    $currentInbound = $candidateInbound = 'true'
    foreach ($Action in @('upgrade', 'rollback')) {
        $targetMarker = 'true'
        $activeMarker = 'true'
        Assert-ActivationPayloads 'C:\candidate'
        foreach ($bad in @('false','null','1','"true"','[true]')) {
            $candidateInbound = $bad
            Reject { Assert-ActivationPayloads 'C:\candidate' } 'Candidate lacks shared recovery support.'
            $candidateInbound = 'true'
            $currentInbound = $bad
            Reject { Assert-ActivationPayloads 'C:\candidate' } 'Fallback lacks shared recovery support.'
            $currentInbound = 'true'
            $dockerMarker = $bad
            Reject { Assert-ActivationPayloads 'C:\candidate' } 'Invalid Docker watch capability accepted.'
            $dockerMarker = 'true'
            $heartbeatMarker = $bad
            Reject { Assert-ActivationPayloads 'C:\candidate' } 'Invalid heartbeat service capability accepted.'
            $heartbeatMarker = 'true'
            $agentMarker = $bad
            Reject { Assert-ActivationPayloads 'C:\candidate' } 'Invalid Guardian heartbeat accepted.'
            $GuardianSelected = $false
            Assert-ActivationPayloads 'C:\candidate'
            $GuardianSelected = $true
            $agentMarker = 'true'
            $watchMarker = $bad
            Reject { Assert-ActivationPayloads 'C:\candidate' } 'Invalid tunnel watch capability accepted.'
            $watchMarker = 'true'
            $subscriptionMarker = $bad
            Reject { Assert-ActivationPayloads 'C:\candidate' } 'Invalid subscription capability accepted.'
            $subscriptionMarker = 'true'
            $activeMarker = $bad
            Reject { Assert-ActivationPayloads 'C:\candidate' } 'Cannot restore current version.'
            $activeMarker = 'true'
            $targetMarker = $bad
            Reject { Assert-ActivationPayloads 'C:\candidate' } 'Invalid candidate marker.'
            $targetMarker = 'true'
        }
    }
    $candidateInbound = ''
    foreach ($Action in @('install','upgrade','repair','rollback')) {
        Reject { Assert-ActivationPayloads 'C:\candidate' } 'Missing inbound recovery property.'
    }
    $candidateInbound = 'true'
    $currentInbound = ''
    $Action = 'rollback'
    Reject { Assert-ActivationPayloads 'C:\candidate' } 'Missing recovery property in current version.'
    $Action = 'repair'
    $activeMarker = 'false'
    Assert-ActivationPayloads 'C:\candidate'
    $Mode = 'windowsUser'
    $candidateInbound = ''
    $targetMarker = 'false'
    Assert-ActivationPayloads 'C:\candidate'
}
& {
    $node = $bootstrap.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Assert-ExistingServiceBindings'}, $true)
    . ([scriptblock]::Create($node.Extent.Text))
    $DataRoot = 'C:\Data'
    $url = 'http://localhost:5000'
    Set-Fixture RelaxKonOSServer $server 101
    Assert-ExistingServiceBindings $root $url $false
    Reject { Assert-ExistingServiceBindings $root $url $true } 'Fresh installation would take over registered services.'
    foreach ($item in $script:services.Keys) {
        $entry = $script:services[$item]
        $proc = $script:processes[$entry.ProcessId]
        $saved = $proc.CommandLine
        $proc.CommandLine += ' --foreign'
        Reject { Assert-ExistingServiceBindings $root $url $false } "Activation would stop a foreign $item process."
        $proc.CommandLine = $saved
    }
    Write-Output 'PASS activation rejected service takeover and mismatched running roles before dispatch.'
}
$health = $bootstrap.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Test-LoopbackHealth' }, $true)
Invoke-Expression $health.Extent.Text
if (-not ('RelaxKonOSDeploymentHealthProbe' -as [type])) { Add-Type 'public static class RelaxKonOSDeploymentHealthProbe { public static bool Check(string url) { return true; } }' }
# The desktop probe above is stubbed. PowerShell Core must also avoid contacting a local installation.
function Invoke-WebRequest {
    [CmdletBinding()] param([uri] $Uri, [switch] $NoProxy, [switch] $SkipCertificateCheck,
        [int] $MaximumRedirection, [int] $TimeoutSec)
    if ($Uri.AbsoluteUri -ne 'http://127.0.0.1:5000/healthz') { throw 'Unexpected test endpoint.' }
    return [pscustomobject]@{ StatusCode = 200 }
}
function Get-InstalledEnginePath { $verification }
function Get-VersionRoot([string] $v) { $root.Replace('0.1.5', $v) }
$Mode = 'windowsSystem'; $GuardianSelected = $false; $AutoStartSelected = $true; $DataRoot = 'C:\Data'; $targetVersion = '0.1.5'
Set-Fixture RelaxKonOSServer $server 101
$script:processes[101].ExecutablePath = $server.Replace('0.1.5', 'gitfix')
$WarningPreference = 'SilentlyContinue'
Check (-not (Test-LoopbackHealth 'http://localhost:5000' $targetVersion)) 'Healthy HTTP cannot mask an old Server process.'
Set-Fixture RelaxKonOSServer $server 101
Check (Test-LoopbackHealth 'http://localhost:5000' $targetVersion) 'Healthy HTTP and current payload pass.'
Check (-not (Test-LoopbackHealth 'http://localhost:5000' '0.1.4')) 'Health must verify the restored version, not the candidate.'
Remove-Item Function:\Invoke-WebRequest

$runtimeAst = [Management.Automation.Language.Parser]::ParseFile((Join-Path $repository 'deployment/windows/RelaxKonOSPersonalRuntime.ps1'), [ref]$tokens, [ref]$errors)
$start = $runtimeAst.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Start-PersonalServer' }, $true)
$reuse = $start.Find({ param($node) $node -is [Management.Automation.Language.IfStatementAst] -and $node.Extent.Text.StartsWith('if (Test-Path -LiteralPath $record)') }, $true)
function Test-Path { param([string] $LiteralPath) $true }
function Get-Content { [CmdletBinding()] param([string] $LiteralPath, [switch] $Raw, [string] $Encoding) $script:runtime | ConvertTo-Json }
$record = 'C:\Data\runtime.json'; $executable = $server
. ([scriptblock]::Create($reuse.Extent.Text))
Check $true 'Personal startup may reuse the current verified release.'
$script:runtime.executable = $server.Replace('0.1.5', 'gitfix')
$script:personalProcess.Path = $script:runtime.executable
Reject { . ([scriptblock]::Create($reuse.Extent.Text)) } 'Personal startup must not silently reuse a valid but old release.'
Remove-Item Function:\Test-Path
Remove-Item Function:\Get-Content

$packager = [Management.Automation.Language.Parser]::ParseFile((Join-Path $repository 'deployment/packaging/New-RelaxKonOSRelease.ps1'), [ref]$tokens, [ref]$errors)
$complete = $packager.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Complete-Package' }, $true)
Invoke-Expression $complete.Extent.Text
$platform = 'windows'
$missingPackage = Join-Path ([IO.Path]::GetTempPath()) ('relaxkonos-absent-' + [guid]::NewGuid().ToString('N'))
$missingCheck = $false
try { Complete-Package @{ Kind = 'server'; Directory = $missingPackage } @{} } catch {
    $missingCheck = $_.Exception.Message.Contains('missing deployment/windows/RelaxKonOSDeploymentVerification.ps1')
}
Check $missingCheck 'Packaging must reject a Windows bundle missing the runtime verifier.'

foreach ($file in @('deployment/bootstrap/Uninstall-RelaxKonOS.ps1', 'Tests/Deployment/WindowsStatelessAcceptance.ps1', 'deployment/windows/RelaxKonOSDeploymentVerification.ps1', 'deployment/windows/Set-RelaxKonOSPersonalPrivileges.ps1',
    'deployment/windows/RelaxKonOSUninstallWorkspace.ps1', 'deployment/windows/Install-RelaxKonOSServices.ps1', 'deployment/windows/RelaxKonOSPersonalRuntime.ps1', 'deployment/packaging/New-RelaxKonOSRelease.ps1')) {
    $null = [Management.Automation.Language.Parser]::ParseFile((Join-Path $repository $file), [ref]$tokens, [ref]$errors)
    Check ($errors.Count -eq 0) "$file parses."
}
Write-Output "PASS: $script:checks Windows deployment payload checks. No live services changed."
