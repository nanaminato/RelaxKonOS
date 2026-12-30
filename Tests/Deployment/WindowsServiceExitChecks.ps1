# Exercise the bootstrap function with a synthetic SCM and a real process handle.
[CmdletBinding()]
param([string]$Script = (Join-Path $PSScriptRoot '../../deployment/bootstrap/Uninstall-RelaxKonOS.ps1'))
$ErrorActionPreference = 'Stop'
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile((Resolve-Path $Script).Path, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Unable to parse uninstaller.' }
$stop = $ast.Find({ param($node)
    $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Stop-RegisteredService'
}, $true)
. ([scriptblock]::Create($stop.Extent.Text))
$registrations = @{ RelaxKonOSServer = 'owned' }
function Get-ServiceStamp($Service) { $Service.Stamp }
function Get-CimInstance($ClassName, $Filter) {
    if ($ClassName -ne 'Win32_Service' -or $Filter -cne "Name='RelaxKonOSServer'") { throw 'Wrong query.' }
    $script:queries++
    [pscustomobject]@{
        ProcessId = if ($idle) { 0 } elseif ($drift -and $script:queries -gt 1) { $PID + 1 } else { $child.Id }
        Stamp = if ($foreign) { 'changed' } else { 'owned' }
    }
}
function Get-Service($Name) {
    if ($Name -cne 'RelaxKonOSServer') { throw 'Unexpected service.' }
    $controller = [pscustomobject]@{ Status = if ($idle) { 'Stopped' } else { 'Running' } }
    $controller | Add-Member ScriptMethod WaitForStatus { param($status,$timeout)
        if ((!$script:stopped -and !$idle) -or $status -ne 'Stopped') { throw 'Unexpected status.' }
    }
    $controller | Add-Member ScriptMethod Dispose { $script:disposed = $true }
    $controller
}
function Stop-Service($Name) {
    if ($Name -cne 'RelaxKonOSServer') { throw 'Wrong service.' }
    $script:stopped = $true
}
$child = Start-Process -FilePath (Get-Process -Id $PID).Path -WindowStyle Hidden -PassThru -ArgumentList @(
    '-NoProfile', '-NonInteractive', '-Command', 'Start-Sleep -Milliseconds 2200')
try {
    $idle = $foreign = $false
    $drift = $false
    $queries = 0
    $disposed = $stopped = $false
    Stop-RegisteredService 'RelaxKonOSServer'
    if (!$child.HasExited -or !$disposed -or !$stopped) { throw 'SCM stopped before the process released its image.' }
    Write-Output 'PASS service removal waited for the original process after SCM stopped'
} finally {
    [void]$child.WaitForExit(10000)
    $child.Dispose()
}

$child = Get-Process -Id $PID
try {
    foreach ($foreign in @($true, $false)) {
        $drift = !$foreign
        $queries = 0
        $disposed = $stopped = $rejected = $false
        try { Stop-RegisteredService 'RelaxKonOSServer' } catch { $rejected = $_.Exception.Message -like 'Service changed*' }
        if (!$rejected -or $stopped -or !$disposed) { throw 'Service registration or PID drift was not refused.' }
    }
    Write-Output 'PASS service registration and process replacement refused before stopping'
} finally { $child.Dispose() }

$idle = $true
$drift = $foreign = $disposed = $stopped = $false
Stop-RegisteredService 'RelaxKonOSServer'
if ($stopped -or !$disposed) { throw 'An idle service should not receive a stop command.' }
Write-Output 'PASS stopped service without a process needs no further stop'
