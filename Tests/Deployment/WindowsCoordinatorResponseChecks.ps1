# Run with Windows PowerShell 5.1 and PowerShell 7. Only read the protocol function.
$ErrorActionPreference = 'Stop'
$path = Join-Path $PSScriptRoot '../../deployment/bootstrap/Uninstall-RelaxKonOS.ps1'
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Invalid bootstrap.' }
$functionNode = $ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
    $node.Name -eq 'Read-PlanLine'}, $false)
. ([scriptblock]::Create($functionNode.Extent.Text))

function Assert-ReadFailure($Task, $Phase, $Reason) {
    $reader = [pscustomobject]@{ ReadTask=$Task }
    $reader | Add-Member ScriptMethod ReadLineAsync { return $this.ReadTask }
    $message = ''
    try { $null = Read-PlanLine @{StandardOutput=$reader} $Phase 5 }
    catch { $message = $_.Exception.Message }
    if ($message -cne "Uninstall coordinator $Reason ($Phase).") { throw "Wrong or unsafe diagnostic for $Phase." }
}
$source = [Threading.Tasks.TaskCompletionSource[string]]::new()
Assert-ReadFailure $source.Task plan 'timed out'
$source.SetException([IO.IOException]::new('private detail'))
Assert-ReadFailure $source.Task action 'read failed'
$empty = [IO.StringReader]::new('')
try { Assert-ReadFailure ($empty.ReadLineAsync()) component-approval 'closed output' }
finally { $empty.Dispose() }
Assert-ReadFailure ([Threading.Tasks.Task]::FromResult('')) removal-approval 'returned an empty line'
Assert-ReadFailure ([Threading.Tasks.Task]::FromResult('x' * 16385)) receipt 'response too long'
$line = 'x' * 16384
$reader = [IO.StringReader]::new($line)
try {
    if ((Read-PlanLine @{StandardOutput=$reader} receipt) -cne $line) { throw 'Boundary line lost.' }
} finally { $reader.Dispose() }
Write-Output "PASS PowerShell $($PSVersionTable.PSVersion) coordinator timeout, fault, EOF, blank, long and limit"

# Require real EOF. Simulate an inherited writer with a task that never completes.
$writer = [Threading.Tasks.TaskCompletionSource[int]]::new()
$pending = [pscustomobject]@{ ReadTask=$writer.Task }
$pending | Add-Member ScriptMethod ReadAsync { return $this.ReadTask }
try { Read-PlanLine @{StandardOutput=$pending} end 5; throw 'Accepted an open writer.' }
catch { if ($_.Exception.Message -cne 'Uninstall coordinator timed out (end).') { throw } }
$writer.SetResult(0)
Read-PlanLine @{StandardOutput=$pending} end 5
foreach ($extra in @("x", [Environment]::NewLine)) {
    $reader = [IO.StringReader]::new($extra)
    try { Read-PlanLine @{StandardOutput=$reader} end 100; throw 'Accepted trailing output.' }
    catch { if ($_.Exception.Message -cne 'Unexpected output after uninstall receipt.') { throw } }
    finally { $reader.Dispose() }
}
Write-Output 'PASS open output timed out, EOF accepted, trailing text and blank lines rejected'

# Run the production driver against in-memory pipes. No platform mutation is allowed.
$invoke = $ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
    $node.Name -eq 'Invoke-RemovalPlan'}, $false)
. ([scriptblock]::Create($invoke.Extent.Text))
function Clear-RetryGrant {}
function Stop-PlatformWrites {}
function Get-RemovalRevision { return $revision }
function Assert-IndependentRemoval {}
function Assert-RemovalScope {}
function Assert-MaintenanceScope {}
function Remove-PlatformPrograms { throw 'Unexpected program removal.' }
function Invoke-ManagedComponentCleanup { throw 'Unexpected component cleanup.' }
function Save-RetryGrant { throw 'Unexpected retry grant.' }
$revision = 'b' * 64
$choice = 'absent'
$Mode = 'windowsSystem'
$retention = 'delete'
$RemoveData = $retryEligible = $true
$businessTargets = @()
foreach ($case in @('components','programs')) {
    $componentBatch = if ($case -eq 'components') { 'mihomo' } else { 'none' }
    $phase = if ($case -eq 'components') { 'component-approval' } else { 'removal-approval' }
    $plan = @{planId='uplan-' + ('a' * 32); revision=$revision; retention=$retention
        guardian=$choice; components=$componentBatch; businessTargets=@()} | ConvertTo-Json -Compress
    foreach ($decision in 'closed','wrong','denied') {
        $lines = @("plan $plan",'freeze','revision','independence',$case)
        if ($decision -eq 'wrong') { $lines += 'data approved' }
        if ($decision -eq 'denied') { $lines += "$case denied" }
        $reader = [IO.StringReader]::new(($lines -join [Environment]::NewLine))
        $sink = [IO.StringWriter]::new()
        try {
            $message = ''
            try { Invoke-RemovalPlan @{StandardOutput=$reader; StandardInput=$sink} }
            catch { $message = $_.Exception.Message }
            $expected = @('freeze ok',"revision $revision",'independence ok',"$case ready")
            $reason = "Uninstall coordinator closed output ($phase)."
            if ($decision -eq 'wrong') { $reason = 'Unexpected uninstall decision.' }
            if ($decision -eq 'denied') {
                # A real refusal is acknowledged and the engine waits for its failure receipt.
                $expected += "$case failed"
                $reason = 'Uninstall coordinator closed output (receipt).'
            }
            if ($message -cne $reason -or $sink.ToString().TrimEnd() -cne ($expected -join [Environment]::NewLine)) {
                throw "Wrong state after $case decision $decision."
            }
        } finally { $reader.Dispose(); $sink.Dispose() }
    }
    Write-Output "PASS $case stops on lost or mismatched approval, explicit denial alone acknowledged"
}

# A valid-looking recovery receipt alone cannot prove which decision was read.
$node = $ast.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and
    $n.Name -eq 'Assert-PlanReceipt'}, $false)
. ([scriptblock]::Create($node.Extent.Text))
function Save-RetryGrant { $script:saved = $true }
function Clear-RetryGrant { $script:frozen = $true }
$selection = $plan | ConvertFrom-Json
foreach ($field in 'planId','revision','retention','guardian','components') {
    $bad = $plan | ConvertFrom-Json
    $bad.$field = @($bad.$field)
    $reader = [IO.StringReader]::new("plan " + ($bad | ConvertTo-Json -Depth 4 -Compress) + [Environment]::NewLine + "freeze")
    $sink = [IO.StringWriter]::new()
    $script:frozen = $false
    try { Invoke-RemovalPlan @{StandardOutput=$reader;StandardInput=$sink}; throw 'Expected rejection.' }
    catch { if ($_.Exception.Message -cne 'Unexpected uninstall selection.' -or $script:frozen) { throw } }
    finally { $reader.Dispose(); $sink.Dispose() }
}
Write-Output 'PASS array-valued plan fields rejected before freeze'
$report = @{planId=$selection.planId; planRevision=$revision; succeeded=$false; recoveryMaterialPreserved=$true
    completed=@(
        @{stage='FreezeConflictingWrites';targetId=$selection.planId;status='Completed'}
        @{stage='ReverifyPlanRevision';targetId=$revision;status='Completed'}
        @{stage='VerifyRetainedIndependence';targetId=$selection.planId;status='Completed'}
    )
    failed=@(@{stage='RemovePrograms';targetId='platform.binaries';status='Failed';errorCode='uninstall.system_purge_drift'})
    notExecuted=@(@{stage='CleanPlatformData';targetId='platform.data';status='NotExecuted'})}
foreach ($answer in 'approved','denied') {
    $rows = @("plan $plan",'freeze','revision','independence','programs',"programs $answer",
        ('receipt ' + ($report | ConvertTo-Json -Depth 6 -Compress)))
    $reader = [IO.StringReader]::new(($rows -join [Environment]::NewLine))
    $sink = [IO.StringWriter]::new()
    $child = [pscustomobject]@{StandardOutput=$reader;StandardInput=$sink;ExitCode=66}
    $child | Add-Member ScriptMethod WaitForExit { return $true }
    $script:saved = $false
    $cause = ''
    try { Invoke-RemovalPlan $child | Out-Null }
    catch { $cause = $_.Exception.Message }
    finally { $reader.Dispose(); $sink.Dispose() }
    $expected = if ($answer -eq 'approved') { 'Unexpected program removal.' } else { 'Platform purge safety changed.' }
    if ($cause -cne $expected -or $script:saved -ne ($answer -eq 'denied')) { throw "Wrong retry decision for $answer." }
}
Write-Output 'PASS drift receipt only grants retry after explicit denial, never after approval and a failed removal'
