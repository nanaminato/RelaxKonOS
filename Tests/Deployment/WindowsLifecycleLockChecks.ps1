[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('windowsSystem','windowsUser')][string] $Mode,
    [string] $Bootstrap
)
$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$admin = ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if ($admin -ne ($Mode -eq 'windowsSystem')) { throw 'Use the installation mode matching the current token.' }
if (!$Bootstrap) { $Bootstrap = Join-Path $PSScriptRoot '..\..\deployment\bootstrap' }
$Bootstrap = (Resolve-Path -LiteralPath $Bootstrap).Path
$scopeName = if ($admin) { 'System' } else { $identity.User.Value }
$name = "Global\RelaxKonOS.Deployment.$scopeName"
$root = Join-Path $env:LOCALAPPDATA ('RelaxKonOS-absent-' + [guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $root) { throw 'Expected nonexistent test paths.' }

# Both commands must fail before any service or installation-state inspection.
# The test never requests installation, component selection or data removal.
$probe = {
    param($Bootstrap, $Mode, $Root)
    $ErrorActionPreference = 'Stop'
    $settings = @{
        Mode=$Mode; NonInteractive=$true; Language='en-US'
        InstallRoot=(Join-Path $Root 'program'); DataRoot=(Join-Path $Root 'data')
        ExpectedInstallationId=('rki-' + [guid]::NewGuid().ToString('N'))
    }
    try { & (Join-Path $Bootstrap 'Install-RelaxKonOS.ps1') @settings -Action repair }
    catch { $_.Exception.Message }
    try { & (Join-Path $Bootstrap 'Uninstall-RelaxKonOS.ps1') @settings }
    catch { $_.Exception.Message }
}

$created = $false
$lease = [Threading.Mutex]::new($false, $name, [ref]$created)
try {
    if (!$created) { throw 'Another deployment is already running.' }
    $job = Start-Job -ScriptBlock $probe -ArgumentList $Bootstrap,$Mode,$root
    try {
        if (!(Wait-Job -Job $job -Timeout 30)) { throw 'Contender did not return.' }
        $answers = @(Receive-Job -Job $job)
        if ($answers.Count -ne 2 -or @($answers | Where-Object { $_ -cne 'Another RelaxKonOS deployment is in progress.' }).Count) {
            throw "Unexpected deployment admission result: $answers"
        }
    } finally { Remove-Job -Job $job -Force }
} finally { $lease.Dispose() }

# The empty data root cannot supply an installation. The second attempt
# must reach validation and release its handle even on an exception.
$after = @(& $probe $Bootstrap $Mode $root)
if ($after.Count -ne 2 -or $after[0] -notmatch 'not installed|Unexpected certificate renewal service' -or
    $after[1] -cne 'Refusing to remove an installation without a matching active record.') {
    throw "Unexpected unlocked checks: $after"
}
$reopened = [Threading.Mutex]::new($false, $name, [ref]$created)
try {
    if (!$created -or (Test-Path -LiteralPath $root)) { throw 'Stale deployment lease or unexpected filesystem change.' }
} finally { $reopened.Dispose() }
Write-Output "PASS $Mode cross-process deployment exclusion and release after failure"
