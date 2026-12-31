#Requires -Version 5.1
# Run the standalone launcher with a private journal and no engine. Keep deploy.lock
# held for all action requests, so no request can progress past acquiringLock.
[CmdletBinding()]
param([string] $Launcher, [switch] $SystemJournal)
$ErrorActionPreference = 'Stop'
if (!$Launcher) { $Launcher = Join-Path $PSScriptRoot '../../deployment/launcher/RelaxKonOS-Deploy.ps1' }
$exe = if ($PSVersionTable.PSEdition -eq 'Desktop') { "$PSHOME\powershell.exe" } else { "$PSHOME\pwsh.exe" }
$root = Join-Path ([IO.Path]::GetTempPath()) ('rk-claim-' + [guid]::NewGuid().ToString('N'))
$mode = 'windowsUser'
$journal = Join-Path $root 'RelaxKonOS-Personal\deployment'
if ($SystemJournal) {
    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'System journal requires elevation.' }
    $mode = 'windowsSystem'
    $journal = Join-Path $root 'RelaxKonOS-Deployment'
}
$operations = Join-Path $journal 'operations'
$operation = [guid]::NewGuid().ToString('D')
$path = Join-Path $operations $operation
$entry = Join-Path $root 'launcher.ps1'
$inputFile = Join-Path $root 'request.json'
$original = $env:LOCALAPPDATA
$children = @()
function Start-TestLauncher([string]$Extra = '') {
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $exe
    $scope = if ($SystemJournal) { ' ' } else { ' -Personal ' }
    $info.Arguments = '-NoProfile -NonInteractive -File "' + $entry + '"' + $scope + $Extra
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.StandardOutputEncoding = [Text.Encoding]::UTF8
    $info.EnvironmentVariables['LOCALAPPDATA'] = $root
    $info.EnvironmentVariables['ProgramData'] = $root
    $child = [Diagnostics.Process]::Start($info)
    $script:children += $child
    return $child
}
function Read-TestLauncher($Child, [int[]]$Codes) {
    if (!$Child.WaitForExit(45000) -or $Child.ExitCode -notin $Codes) { throw "Unexpected launcher exit $($Child.ExitCode)" }
    $text = $Child.StandardOutput.ReadToEnd().Trim()
    if ($text) { return ($text.Split([char]10)[-1] | ConvertFrom-Json) }
}
function Assert-Failure([string]$Code) {
    $reply = Read-TestLauncher (Start-TestLauncher) @(2)
    if ($reply.problemCode -cne "server-deployment.$Code") { throw "Expected $Code, got $($reply.problemCode)" }
}
function Set-TestRequest([string]$Policy) {
    $text = '{"schemaVersion":1,"operationId":"' + $operation + '","kind":"uninstall","options":{"source":"officialStable","network":"loopback","mode":"' + $mode + '","retention":"' + $Policy + '","confirmed":true}}'
    [IO.File]::WriteAllText($inputFile, $text)
}
try {
    [void][IO.Directory]::CreateDirectory($operations)
    $acl = Get-Acl -LiteralPath $root
    $acl.SetOwner([Security.Principal.WindowsIdentity]::GetCurrent().User)
    Set-Acl -LiteralPath $root -AclObject $acl
    Copy-Item -LiteralPath $Launcher -Destination $entry
    $held = [IO.File]::Open((Join-Path $journal 'deploy.lock'), 'CreateNew', 'ReadWrite', 'None')
    try {
        Set-TestRequest retain
        Assert-Failure write_lock_held
        $first = [IO.File]::ReadAllText("$path.json")
        $digest = [IO.File]::ReadAllText("$path.digest")
        Set-TestRequest bogus
        Assert-Failure invalid_request
        Set-TestRequest delete
        Assert-Failure idempotency_conflict
        if ([IO.File]::ReadAllText("$path.json") -cne $first -or [IO.File]::ReadAllText("$path.digest") -cne $digest) {
            throw 'Rejected request overwrote the original receipt or digest.'
        }
        "PASS $mode PowerShell $($PSVersionTable.PSVersion) invalid policy and conflicting retention preserved original receipt"
        Set-TestRequest retain
        $reply = Read-TestLauncher (Start-TestLauncher) @(0)
        if ($reply.problemCode -cne 'server-deployment.write_lock_held') { throw 'Replay did not return the original failure.' }
        [IO.File]::Move("$path.digest","$path.held")
        Assert-Failure recovery_unknown
        if ([IO.File]::Exists("$path.digest") -or [IO.File]::ReadAllText("$path.json") -cne $first) { throw 'Orphan receipt reused.' }
    } finally { $held.Dispose() }
    $null = Read-TestLauncher (Start-TestLauncher "-ClearOperationId $operation") @(65)
    if ([IO.File]::ReadAllText("$path.json") -cne $first) { throw 'Orphan receipt cleared.' }
    [IO.File]::Move("$path.held","$path.digest")
    $null = Read-TestLauncher (Start-TestLauncher "-ClearOperationId $operation") @(0)
    $held = [IO.File]::Open((Join-Path $journal 'deploy.lock'), 'Open', 'ReadWrite', 'None')
    try {
        Assert-Failure recovery_unknown
        if ([IO.File]::Exists("$path.json") -or [IO.File]::ReadAllText("$path.digest") -cne $digest) { throw 'Cleared receipt recreated.' }
        'PASS original replay, lost digest and cleared receipt kept separate'
        $operation = [guid]::NewGuid().ToString('D')
        $path = Join-Path $operations $operation
        Set-TestRequest retain
        $race = @(1..5 | ForEach-Object { Start-TestLauncher })
        foreach ($child in $race) {
            $reply = Read-TestLauncher $child @(0,2)
            $early = $child.ExitCode -eq 0 -and $reply.state -ceq 'running' -and
                $reply.phase -cin @('validatingRequest','acquiringLock') -and $reply.sequence -in @(1,2)
            if ($reply.operationId -cne $operation -or (!$early -and
                $reply.problemCode -cnotin @('server-deployment.write_lock_held','server-deployment.recovery_unknown'))) {
                throw "Unexpected concurrent result: $($reply.state) $($reply.phase) $($reply.problemCode)"
            }
        }
        $events = @([IO.File]::ReadAllLines("$path.jsonl") | ForEach-Object { ($_ | ConvertFrom-Json).phase })
        if (($events -join ',') -cne 'validatingRequest,acquiringLock' -or
            ([IO.File]::ReadAllText("$path.json") | ConvertFrom-Json).problemCode -cne 'server-deployment.write_lock_held' -or
            (Get-ChildItem -LiteralPath $operations -Filter '*.new')) { throw 'Multiple writers or incomplete claim.' }
        'PASS five launcher processes, one removal attempt, no engine execution'
    } finally { $held.Dispose() }
} finally {
    foreach ($child in $children) { $child.WaitForExit(); $child.Dispose() }
    if ($env:LOCALAPPDATA -cne $original) { throw 'Changed parent profile.' }
    if ([IO.Directory]::Exists($root)) { [IO.Directory]::Delete($root,$true) }
}
