#requires -Version 7.5
# The apphost below is the test executable, under a fresh TEMP. It runs only
# the real stop listener, approval lifecycle and a private SQLite fixture.
[CmdletBinding()]
param(
    [string]$Bin = (Join-Path $PSScriptRoot '../Server/RelaxKonOS.Server.Tests/bin/Release/net10.0'),
    [string]$Bundle
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'Run with Windows x64 PowerShell.'
}
$Bin = (Resolve-Path -LiteralPath $Bin).Path
if ($Bundle) {
    $Bundle = (Resolve-Path -LiteralPath $Bundle).Path
    $deployment = Join-Path $Bundle 'deployment'
    $coordinator = Join-Path $Bundle 'payload/windows/server/RelaxKonOS.Server.exe'
} else {
    $deployment = (Resolve-Path (Join-Path $PSScriptRoot '../../deployment')).Path
    $coordinator = Join-Path $Bin 'RelaxKonOS.Server.exe'
}
$runtimeScript = Join-Path $deployment 'windows/RelaxKonOSPersonalRuntime.ps1'
. $runtimeScript
$path = Join-Path $deployment 'bootstrap/Uninstall-RelaxKonOS.ps1'
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($path,[ref]$tokens,[ref]$errors)
if ($errors.Count) { throw 'Invalid uninstall script.' }
foreach ($name in 'Read-PlanLine','Assert-PlanReceipt','Invoke-RemovalPlan') {
    $definition = $ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
        $node.Name -eq $name},$false)
    if (!$definition) { throw "Missing $name." }
    . ([scriptblock]::Create($definition.Extent.Text))
}

function New-TestProcess([string]$File, [string[]]$Arguments) {
    $info = [Diagnostics.ProcessStartInfo]::new($File)
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $info.RedirectStandardOutput = $info.RedirectStandardError = $true
    $info.WorkingDirectory = $root.FullName
    $info.Environment['TMP'] = $info.Environment['TEMP'] = $root.FullName
    $child = [Diagnostics.Process]::Start($info)
    $children.Add($child)
    $null = $child.StandardError.ReadToEndAsync()
    return $child
}

# Substitute only the machine operations. Use the production stop, pipe,
# plan parser, offline coordinator and database writes.
function Clear-RetryGrant { }
function Get-RemovalRevision { return $revision }
function Stop-PlatformWrites {
    try {
        if ($WindowsPowerShell) {
            # Use a process-local policy for the trusted local runtime script on a fresh VM.
            & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -Command {
                param($runtimeScript,$program,$data)
                $ErrorActionPreference = 'Stop'
                . $runtimeScript
                Stop-PersonalServer $program $data -Drain
            } -Args $runtimeScript,$program,$data
            if ($LASTEXITCODE) { throw 'Windows PowerShell stop failed.' }
        } else {
            Stop-PersonalServer $program $data -Drain
        }
    } catch {
        if ($core.HasExited) { throw "Drain failed, original handle exit status $($core.ExitCode)." }
        throw
    }
    if (!$core.HasExited -or $core.ExitCode -ne 0 -or (Test-Path -LiteralPath $record)) {
        throw 'Personal runtime failed to drain.'
    }
}
function Assert-IndependentRemoval { if (!$core.HasExited) { throw 'Core still running.' } }
function Assert-RemovalScope([string]$Step) {
    if (!$core.HasExited -or ($Step -cnotin 'bookmarks','programs','data' -and $Step -cnotin $businessTargets)) { throw 'Wrong scope.' }
    if ($Step -eq 'data') {
        $checks.Add($Step)
        if ($checks.Count -eq $FailDataCheck) { throw 'Fixture data scope changed.' }
    }
}
function Remove-PlatformPrograms { $actions.Add('programs') }
function Remove-PlatformData { $actions.Add('data') }

function Test-BackupRestart([string]$Case, [string]$Expected) {
    $restart = New-TestProcess $exe @('--personal-browser-stop-fixture',$Case)
    $restart.StandardInput.WriteLine(($fixture.restart | ConvertTo-Json -Compress))
    $restart.StandardInput.Close()
    if (!$restart.WaitForExit(30000) -or $restart.ExitCode -ne 0 -or
        $restart.StandardOutput.ReadToEnd().Trim() -cne $Expected) { throw "Failed backup restart case $Case." }
}

function Test-Handoff([bool]$RemoveData, [switch]$FailedExit, [switch]$WindowsPowerShell, [int]$FailDataCheck=0, [switch]$Backups, [switch]$LockLast) {
    $Mode = 'windowsUser'
    $ResumePlan = $null
    $retryEligible = $false
    $revision = 'a'*64
    $retention = if ($RemoveData) { 'delete' } else { 'retain' }
    $choice = 'absent'
    $componentBatch = 'none'
    $businessTargets = @('browser.bookmarks','browser.history')
    $actions = [Collections.Generic.List[string]]::new()
    $checks = [Collections.Generic.List[string]]::new()
    $outcome = if ($FailedExit) { 'failure' } elseif ($Backups) { 'backups' } else { 'success' }
    $core = New-TestProcess $exe @('--personal-browser-stop-fixture',$outcome)
    $line = Read-PlanLine $core 'plan'
    try { $fixture = $line | ConvertFrom-Json } catch { throw 'Unexpected fixture response.' }
    $data = $fixture.root
    if ([IO.Path]::GetDirectoryName($data) -cne $root.FullName -or
        [IO.Path]::GetFileName($data) -cnotmatch '^p5bookmarks-[a-zA-Z0-9]{8}\.[a-zA-Z0-9]{3}$' -or
        $fixture.selection -cnotmatch '\Abkm-[0-9a-f]{64},hst-[0-9a-f]{64}(,bdf-[0-9a-f]{32}-[0-9a-f]{64}){0,2}\z') {
        throw 'Unexpected fixture scope.'
    }
    $approvalIds = $fixture.selection -split ','
    if ($approvalIds.Count -ne (2 + 2 * [int]$Backups.IsPresent)) { throw 'Wrong approval count.' }
    if ($Backups) {
        if ($fixture.sibling -cnotmatch '\A[0-9a-f]{32}\z') { throw 'Invalid sibling.' }
        $objects = Join-Path $data 'server\backup-recovery\objects'
        $sibling = Join-Path $objects "$($fixture.sibling)\definition.rkbr"
        $digest = (Get-FileHash -LiteralPath $sibling).Hash
        $selected = foreach ($code in $approvalIds[2..3]) {
            $id = $code.Substring(4,32)
            $businessTargets += "application-deployments.definition-backup.$id"
            $object = Join-Path $objects "$id\definition.rkbr"
            if (!(Test-Path -LiteralPath $object -PathType Leaf)) { throw 'Missing selected backup.' }
            $object
        }
    }
    $record = Join-Path $data 'runtime.json'
    $runtime = @{pid=$core.Id; executable=$exe; startedAtUtc=$core.StartTime.ToUniversalTime().ToString('O')}
    if ($FailedExit) {
        $runtime.executable = Join-Path $server 'other.exe'
        [IO.File]::WriteAllText($record,($runtime | ConvertTo-Json -Compress))
        try {
            Stop-PersonalServer $program $data -Drain
            throw 'Mismatched runtime accepted.'
        } catch {
            if ($_.Exception.Message -notlike 'Personal runtime identity changed*' -or
                $core.HasExited -or !(Test-Path -LiteralPath $record)) { throw }
        }
        $runtime.executable = $exe
    }
    [IO.File]::WriteAllText($record,($runtime | ConvertTo-Json -Compress))
    $argv = @('coordinate-user-uninstall',$revision,$retention,$choice,$program,$data,$componentBatch,$fixture.selection)
    $driver = New-TestProcess $coordinator $argv
    if ($FailedExit) {
        try {
            Invoke-RemovalPlan $driver | Out-Null
            throw 'Failed stop accepted.'
        } catch {
            if ($_.Exception.Message -cne 'Drain failed, original handle exit status 7.' -or
                !(Test-Path -LiteralPath $record) -or $actions.Count -or $driver.ExitCode -ne 66) { throw }
        }
        Write-Output 'PASS WindowsUser rejected changed executable and nonzero exit, kept runtime and blocked platform removal'
        return
    }
    if ($LockLast) {
        $lines = [Collections.Generic.List[string]]::new()
        $last = $selected[1]
        $lastHash = (Get-FileHash -LiteralPath $last).Hash
        $lock = [IO.File]::Open($last, 'Open', 'Read', 'ReadWrite')
        try {
            Invoke-RemovalPlan $driver | ForEach-Object { $lines.Add($_) }
            throw 'Locked backup removed.'
        } catch {
            if ($_.Exception.Message -cne 'Business removal failed. Check the execution and record receipts.' -or
                $driver.ExitCode -ne 66) { throw }
        } finally { $lock.Dispose() }
    } elseif ($FailDataCheck) {
        $lines = [Collections.Generic.List[string]]::new()
        try {
            Invoke-RemovalPlan $driver | ForEach-Object { $lines.Add($_) }
            throw 'Expected data failure.'
        } catch {
            if ($_.Exception.Message -cne 'Fixture data scope changed.' -or $driver.ExitCode -ne 66) { throw }
        }
    } else {
        try { $lines = @(Invoke-RemovalPlan $driver) }
        catch {
            if ($_.Exception.Message -ceq 'Uninstall coordinator closed output (plan).' -and $driver.WaitForExit(5000)) {
                throw "Coordinator exited before the plan with status $($driver.ExitCode)."
            }
            throw
        }
    }
    if ($lines.Count -ne 1 -or $lines[0] -cnotlike 'uninstall-execution *' -or $lines[0] -cmatch '(bkm|hst|bdf)-') {
        throw 'Unexpected removal response.'
    }
    $result = $lines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
    if ($LockLast) {
        $targets = @($result.completed | Where-Object stage -CEQ 'ProcessExplicitBusinessData' | ForEach-Object targetId)
        if ($result.succeeded -or !$result.recoveryMaterialPreserved -or $actions.Count -or
            $result.completed.Count -ne 6 -or ($targets -join ',') -cne ($businessTargets[0..2] -join ',') -or
            $result.failed.Count -ne 1 -or $result.failed[0].targetId -cne $businessTargets[3] -or
            $result.failed[0].stage -cne 'ProcessExplicitBusinessData' -or
            $result.failed[0].errorCode -cne 'uninstall.user_business_audit_incomplete' -or
            $result.notExecuted.Count -ne 1 -or $result.notExecuted[0].stage -cne 'RemovePrograms' -or
            (Test-Path -LiteralPath $selected[0]) -or (Get-FileHash -LiteralPath $last).Hash -cne $lastHash -or
            (Get-FileHash -LiteralPath $sibling).Hash -cne $digest) { throw 'Wrong locked backup failure boundary.' }
        # An identical copy has a different file identity. Only the original may be retired on startup.
        [IO.File]::Move($last,"$last.held")
        try {
            [IO.File]::Copy("$last.held",$last)
            Test-BackupRestart replacement 'replacement retained'
            if ((Get-FileHash -LiteralPath $last).Hash -cne $lastHash) { throw 'Replacement modified.' }
        } finally {
            [IO.File]::Delete($last)
            [IO.File]::Move("$last.held",$last)
        }
        Test-BackupRestart recover 'original reconciled'
    } elseif ($FailDataCheck) {
        if ($result.succeeded -or $result.failed.Count -ne 1 -or $result.notExecuted.Count -or
            $result.failed[0].stage -cne 'CleanPlatformData' -or $result.failed[0].errorCode -cne 'uninstall.user_data_failed' -or
            $result.completed.Count -ne 6 -or ($actions -join ',') -cne 'programs' -or $checks.Count -ne $FailDataCheck -or
            $result.recoveryMaterialPreserved -ne ($FailDataCheck -eq 1)) { throw 'Incorrect failure boundary.' }
    } else {
        $expected = if ($RemoveData) { 'programs,data' } else { 'programs' }
        if (!$result.succeeded -or $result.recoveryMaterialPreserved -eq $RemoveData -or
            ($actions -join ',') -cne $expected) { throw 'Unexpected personal removal order.' }
    }
    if ($Backups) {
        $targets = @($result.completed | Where-Object stage -CEQ 'ProcessExplicitBusinessData' | ForEach-Object targetId)
        $expectedTargets = if ($LockLast) { $businessTargets[0..2] } else { $businessTargets }
        if (($targets -join ',') -cne ($expectedTargets -join ',') -or
            (Test-Path -LiteralPath $selected[0]) -or (Test-Path -LiteralPath $selected[1]) -or
            (Get-FileHash -LiteralPath $sibling).Hash -cne $digest) { throw 'Wrong backup scope or receipt order.' }
    }
    $replay = New-TestProcess $coordinator $argv
    $replay.StandardInput.Close()
    if (!$replay.WaitForExit(15000) -or $replay.ExitCode -ne 66 -or $replay.StandardOutput.ReadToEnd()) {
        throw 'Spent browser approvals produced another plan.'
    }
    if ($FailDataCheck) {
        $boundary = if ($FailDataCheck -eq 1) { 'before' } else { 'after' }
        Write-Output "PASS WindowsUser scope refusal $boundary data approval, six completed steps, correct recovery flag and replay refused"
        return
    }
    $shell = if ($WindowsPowerShell) { 'Windows PowerShell' } else { 'pwsh' }
    if ($Backups) {
        if ($LockLast) {
            Write-Output "PASS WindowsUser $shell locked final backup blocked program removal, six checkpoints, replacement retained, original recovered without key, both receipts stable and replay refused"
            return
        }
        Write-Output "PASS WindowsUser $shell shutdown seal, bookmarks, history, two ordered backup removals, sibling bytes intact, replay refused"
        return
    }
    Write-Output "PASS WindowsUser $retention $shell stop signal, shutdown seal, two SQLite removals, $($result.completed.Count) checkpoints and replay refusal"
}

$children = [Collections.Generic.List[Diagnostics.Process]]::new()
$root = [IO.Directory]::CreateTempSubdirectory('rk-browser-host-')
try {
    $program = Join-Path $root.FullName 'program'
    $server = [IO.Directory]::CreateDirectory((Join-Path $program 'versions\fixture\server')).FullName
    $exe = Join-Path $server 'RelaxKonOS.Server.exe'
    [IO.File]::Copy((Join-Path $Bin 'RelaxKonOS.Server.Tests.exe'),$exe)
    foreach ($file in Get-ChildItem -LiteralPath $Bin -File) {
        if ($file.Extension -eq '.dll' -or $file.Name -in 'RelaxKonOS.Server.Tests.deps.json','RelaxKonOS.Server.Tests.runtimeconfig.json') {
            $file.CopyTo((Join-Path $server $file.Name)) | Out-Null
        }
    }
    $sqlite = 'runtimes\win-x64\native\e_sqlite3.dll'
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName((Join-Path $server $sqlite)))
    [IO.File]::Copy((Join-Path $Bin $sqlite),(Join-Path $server $sqlite))
    Test-Handoff $false
    Test-Handoff $true
    Test-Handoff $false -FailedExit
    Test-Handoff $false -WindowsPowerShell
    Test-Handoff $true -WindowsPowerShell
    Test-Handoff $true -FailDataCheck 1
    Test-Handoff $true -FailDataCheck 2
    Test-Handoff $false -Backups
    Test-Handoff $false -Backups -WindowsPowerShell
    Test-Handoff $false -Backups -LockLast
    Test-Handoff $false -Backups -LockLast -WindowsPowerShell
} finally {
    foreach ($child in $children) {
        if (!$child.HasExited) { $child.Kill(); $child.WaitForExit() }
        $child.Dispose()
    }
    if ($root.Parent.FullName -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -or
        $root.Name -cnotmatch '^rk-browser-host-[a-zA-Z0-9]{8}\.[a-zA-Z0-9]{3}$' -or
        (Resolve-Path -LiteralPath $root.FullName).Path -cne $root.FullName -or
        ($root.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-ChildItem -LiteralPath $root.FullName -Force -Recurse -Attributes ReparsePoint)) {
        throw 'Unexpected test directory.'
    }
    $root.Delete($true)
}
