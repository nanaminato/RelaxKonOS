# Exercise the bootstrap function with a synthetic SCM and a real process handle.
[CmdletBinding()]
param([string]$Script)
if (!$Script) { $Script = Join-Path $PSScriptRoot '../../deployment/bootstrap/Uninstall-RelaxKonOS.ps1' }
$ErrorActionPreference = 'Stop'
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile((Resolve-Path $Script).Path, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Unable to parse uninstaller.' }
foreach ($name in 'Get-RemovalHash','Get-ServiceStamp','Test-ServiceRegistration','Suspend-Registration',
    'Restore-Registrations','Stop-RegisteredService','Remove-Registration') {
    $definition = $ast.Find({ param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $true)
    . ([scriptblock]::Create($definition.Extent.Text))
}
. (Join-Path $PSScriptRoot '../../deployment/windows/RelaxKonOSDeploymentVerification.ps1')
$ownedServices = @{ RelaxKonOSServer = @{Executable='C:\Fixture\server.exe';Account='LocalService';Command='owned'} }
$bindingDrift = $false
function Invoke-CimMethod {
    [CmdletBinding()]param($InputObject,$MethodName)
    if ($MethodName -ne 'GetOwnerSid') { throw 'Unexpected process lookup.' }
    [pscustomobject]@{ReturnValue=0;Sid='S-1-5-19'}
}
$frozenServices = @{}
$startup = 'Auto'
$delayed = $false
$changes = @()
function Set-RegistrationStart($Name, $Start) {
    if ($Name -cne 'RelaxKonOSServer') { throw 'Wrong service.' }
    $script:changes += $Start
    $script:startup = switch ($Start) {
        'disabled' { 'Disabled' }
        'demand' { 'Manual' }
        'auto' { 'Auto' }
        'delayed-auto' { 'Auto' }
        default { throw 'Invalid mode.' }
    }
    $script:delayed = $Start -eq 'delayed-auto'
}
function sc.exe($action,$Name) {
    if ($action -ne 'delete' -or $Name -ne 'RelaxKonOSServer' -or $startup -ne 'Disabled') { throw 'Unexpected deletion.' }
    $script:LASTEXITCODE = 0
}
function Get-CimInstance($ClassName, $Filter) {
    if ($ClassName -eq 'Win32_Process' -and $Filter -eq "ProcessId=$($child.Id)") {
        return [pscustomobject]@{ ExecutablePath='C:\Fixture\server.exe';CommandLine=$(if ($bindingDrift) {'foreign'} else {'owned'}) }
    }
    if ($ClassName -ne 'Win32_Service' -or $Filter -cne "Name='RelaxKonOSServer'") { throw 'Wrong query.' }
    $script:queries++
    [pscustomobject]@{
        ProcessId = if ($idle) { 0 } elseif ($drift -and $script:queries -gt 1) { $PID + 1 } else { $child.Id }
        Name = 'RelaxKonOSServer'
        PathName = if ($foreign) { 'changed' } else { 'owned' }
        StartName = 'NT AUTHORITY\LocalService'
        State = if ($idle) { 'Stopped' } else { 'Running' }
        StartMode = $startup
        DelayedAutoStart = $delayed
    }
}
function Get-Service($Name) {
    if ($Name -cne 'RelaxKonOSServer') { throw 'Unexpected service.' }
    $handle = [pscustomobject]@{ IsInvalid=$false }
    $handle | Add-Member ScriptMethod Dispose { $script:released = $true }
    $controller = [pscustomobject]@{ ServiceHandle=$handle; Status = if ($idle) { 'Stopped' } else { 'Running' } }
    $controller | Add-Member ScriptMethod WaitForStatus { param($status,$timeout)
        if ((!$script:stopped -and !$idle) -or $status -ne 'Stopped') { throw 'Unexpected status.' }
    }
    $controller | Add-Member ScriptMethod Dispose { $script:disposed = $true }
    $controller
}
function Stop-Service($Name) {
    if ($Name -cne 'RelaxKonOSServer') { throw 'Wrong service.' }
    if ($startup -ne 'Disabled') { throw 'Recovery may still restart this service.' }
    $script:stopped = $true
}
$registrations = @{ RelaxKonOSServer = Get-ServiceStamp ([pscustomobject]@{
    Name='RelaxKonOSServer'; PathName='owned'; StartName='NT AUTHORITY\LocalService'; StartMode='Auto'
}) }
$original = $registrations.RelaxKonOSServer
$released = $false
$child = Start-Process -FilePath (Get-Process -Id $PID).Path -WindowStyle Hidden -PassThru -ArgumentList @(
    '-NoProfile', '-NonInteractive', '-Command', 'Start-Sleep -Milliseconds 2200')
try {
    $idle = $foreign = $false
    $drift = $false
    $queries = 0
    $disposed = $stopped = $false
    Stop-RegisteredService 'RelaxKonOSServer'
    if (!$child.HasExited -or !$disposed -or !$stopped) { throw 'SCM stopped before the process released its image.' }
    if ($released -or $registrations.RelaxKonOSServer -cne $original -or $startup -ne 'Disabled') { throw 'Lost hold or revision.' }
    Restore-Registrations
    if (!$released -or $startup -ne 'Auto') { throw 'Startup not restored.' }
    Write-Output 'PASS service removal waited for the original process after SCM stopped'
} finally {
    [void]$child.WaitForExit(10000)
    $child.Dispose()
}

$child = Get-Process -Id $PID
try {
    $bindingDrift = $true
    $stopped = $rejected = $false
    try { Stop-RegisteredService 'RelaxKonOSServer' } catch { $rejected = $_.Exception.Message -like '*configuration mismatch*' }
    Restore-Registrations
    if (!$rejected -or $stopped -or $startup -ne 'Auto') { throw 'Process role drift was not safely refused.' }
    Write-Output 'PASS process role drift blocked before stop and registration restored'
    $bindingDrift = $false
    foreach ($foreign in @($true, $false)) {
        $drift = !$foreign
        $queries = 0
        $disposed = $stopped = $rejected = $false
        try { Stop-RegisteredService 'RelaxKonOSServer' } catch { $rejected = $_.Exception.Message -like 'Service changed*' }
        Restore-Registrations
        if (!$rejected -or $stopped -or !$disposed) { throw 'Service registration or PID drift was not refused.' }
    }
    Write-Output 'PASS service registration and process replacement refused before stopping'
} finally { $child.Dispose() }

$idle = $true
$drift = $foreign = $disposed = $stopped = $false
Stop-RegisteredService 'RelaxKonOSServer'
if ($stopped -or !$disposed) { throw 'An idle service should not receive a stop command.' }
Write-Output 'PASS stopped service without a process needs no further stop'

Remove-Registration 'RelaxKonOSServer'
Restore-Registrations
if ($frozenServices.Count -or $registrations.Count -or $startup -ne 'Disabled') { throw 'Reconfigured deleted service.' }
foreach ($mode in 'Manual','Auto','Disabled') {
    $startup = $mode
    $delayed = $mode -eq 'Auto'
    $changes = @()
    $released = $false
    $registrations.RelaxKonOSServer = Get-ServiceStamp (Get-CimInstance Win32_Service "Name='RelaxKonOSServer'")
    Stop-RegisteredService 'RelaxKonOSServer'
    if ($startup -ne 'Disabled') { throw 'Idle service can still restart.' }
    Restore-Registrations
    if (!$released -or $startup -ne $mode -or $delayed -ne ($mode -eq 'Auto') -or ($mode -eq 'Disabled' -and $changes.Count)) {
        throw 'Changed original startup.'
    }
}
Write-Output 'PASS idle services pinned until deletion or rollback with manual, delayed and disabled startup preserved'
foreach ($case in 'identity','startup') {
    $foreign = $false
    $startup = 'Auto'
    $registrations.RelaxKonOSServer = $original
    Stop-RegisteredService 'RelaxKonOSServer'
    $foreign = $case -eq 'identity'
    if (!$foreign) { $startup = 'Manual' }
    $changes = @()
    $rejected = $released = $false
    try { Restore-Registrations } catch { $rejected = $_.Exception.Message -like 'Failed to restore*' }
    if (!$rejected -or !$released -or $changes.Count) { throw 'Overwrote external change.' }
}
Write-Output 'PASS rollback refuses changed service identity and startup mode'
