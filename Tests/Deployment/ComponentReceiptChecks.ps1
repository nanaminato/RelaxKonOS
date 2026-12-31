# Pure verification only. Never execute the uninstaller or any cleanup commands.
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '../../deployment/bootstrap/Uninstall-RelaxKonOS.ps1'
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($source, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw 'Invalid PowerShell syntax.' }
$verify = $ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
    $node.Name -eq 'Assert-ComponentExecutionReceipt' }, $true)
. ([scriptblock]::Create($verify.Extent.Text))

$id = [guid]::NewGuid().ToString('D')
$revision = 'A' * 64
$steps = @(
    @{stage='FreezeConflictingWrites';targetId=$id;status='Completed'}
    @{stage='ReverifyPlanRevision';targetId=$revision;status='Completed'}
    @{stage='VerifyRetainedIndependence';targetId=$id;status='Completed'}
    @{stage='ProcessExplicitComponents';targetId='frp';status='Completed'}
    @{stage='VerifyComponentReceipts';targetId='frp';status='Completed'}
)
$execution = @{planId=$id;planRevision=$revision;succeeded=$true;completed=$steps;failed=@();notExecuted=@()}
$json = @{OperationId=$id;Execution=$execution} | ConvertTo-Json -Depth 6
Assert-ComponentExecutionReceipt ($json | ConvertFrom-Json) 'frp'
foreach ($mutate in @(
    { param($r) $r.Execution = $null }
    { param($r) $r.Execution.completed = $r.Execution.completed[0..3] }
    { param($r) $r.Execution.completed[-1].targetId = 'mihomo' }
    { param($r) $r.Execution.completed[2].stage = 'RemovePrograms' }
    { param($r) $r.Execution.completed[1].targetId = 'B' * 64 }
    { param($r) $r.Execution.completed[4].status = 'SkippedAlreadyCompleted' }
    { param($r) $r.Execution.failed = @('failure') }
    { param($r) $r.Execution.notExecuted = @('pending') }
    { param($r) $r.Execution.planId = [guid]::NewGuid().ToString('D') }
)) {
    $record = $json | ConvertFrom-Json
    & $mutate $record
    $denied = $false
    try { Assert-ComponentExecutionReceipt $record 'frp' } catch { $denied = $true }
    if (-not $denied) { throw "Invalid execution accepted by verifier ($mutate)" }
}
Write-Output 'PASS component-only receipt and nine refused stage or scope mutations'

$verify = $ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
    $node.Name -eq 'Assert-PlanReceipt' }, $true)
. ([scriptblock]::Create($verify.Extent.Text))
$plan = @{planId='uplan-' + [guid]::NewGuid().ToString('N');revision='a' * 64}
$actions = @('freeze','revision','independence','guardian','programs','data')
$execution = @{
    planId=$plan.planId; planRevision=$plan.revision; succeeded=$false; recoveryMaterialPreserved=$true
    completed=@(
        @{stage='FreezeConflictingWrites';targetId=$plan.planId;status='Completed'}
        @{stage='ReverifyPlanRevision';targetId=$plan.revision;status='Completed'}
        @{stage='VerifyRetainedIndependence';targetId=$plan.planId;status='Completed'}
        @{stage='RemovePrograms';targetId='executor.guardian';status='Completed';errorCode=$null}
    )
    failed=@(@{stage='RemovePrograms';targetId='platform.binaries';status='Failed';errorCode='uninstall.system_programs_failed'})
    notExecuted=@(@{stage='CleanPlatformData';targetId='platform.data';status='NotExecuted'})
}
$json = $execution | ConvertTo-Json -Depth 5
Assert-PlanReceipt ($json | ConvertFrom-Json) $plan $actions 4
foreach ($mutate in @(
    { param($r) $r.planId = 'other' }
    { param($r) $r.planId = @($r.planId) }
    { param($r) $r.planRevision = @($r.planRevision) }
    { param($r) $r.failed[0].errorCode = @($r.failed[0].errorCode) }
    { param($r) $r.failed[0].errorCode = $null }
    { param($r) $r.completed[1].targetId = @($r.completed[1].targetId) }
    { param($r) $r.completed[3].errorCode = $false }
    { param($r) $r.notExecuted[0] | Add-Member NoteProperty errorCode 'uninstall.system_data_failed' }
    { param($r) $r.planRevision = 'other' }
    { param($r) $r.succeeded = $true }
    { param($r) $r.recoveryMaterialPreserved = $false }
    { param($r) $r.recoveryMaterialPreserved = 'true' }
    { param($r) $r.PSObject.Properties.Remove('recoveryMaterialPreserved') }
    { param($r) $r.completed[3].errorCode = 'failed' }
    { param($r) $r.failed[0].status = 'Completed' }
    { param($r) $r.failed[0].targetId = 'platform.data' }
    { param($r) $r.notExecuted = @() }
    { param($r) $r.notExecuted[0].stage = 'RemovePrograms' }
    { param($r) $r.notExecuted += $r.notExecuted[0] }
)) {
    $record = $json | ConvertFrom-Json
    & $mutate $record
    $denied = $false
    try { Assert-PlanReceipt $record $plan $actions 4 } catch { $denied = $true }
    if (-not $denied) { throw "Wrong platform receipt accepted ($mutate)" }
}
Write-Output 'PASS platform failure receipt and nineteen refused plan or checkpoint mutations'

# A failed data action alone cannot tell us whether the coordinator approved it.
$late = $json | ConvertFrom-Json
$late.completed += @{stage='RemovePrograms';targetId='platform.binaries';status='Completed'}
$late.failed = @(@{stage='CleanPlatformData';targetId='platform.data';status='Failed';errorCode='uninstall.system_data_failed'})
$late.notExecuted = @()
foreach ($approved in @($false,$true)) {
    $late.recoveryMaterialPreserved = !$approved
    Assert-PlanReceipt $late $plan $actions 5 -DataApproved:$approved
    $late.recoveryMaterialPreserved = $approved
    try { Assert-PlanReceipt $late $plan $actions 5 -DataApproved:$approved; throw 'Contradictory purge evidence accepted.' }
    catch { if ($_.Exception.Message -cne 'Mismatched uninstall receipt.') { throw } }
}
Write-Output 'PASS Windows data failure distinguishes denied purge from failure after approval'

# A failed retry still carries a completed, non-replayed action from the prior process.
$plan.components = 'mihomo'
$actions = @('freeze','revision','independence','verify-components','programs')
$skipped = @{stage='ProcessExplicitComponents';targetId='batch.mihomo';status='SkippedAlreadyCompleted';errorCode=$null}
$early = @{
    planId=$plan.planId; planRevision=$plan.revision; succeeded=$false; recoveryMaterialPreserved=$true
    completed=@($execution.completed[0],$skipped)
    failed=@(@{stage='ReverifyPlanRevision';targetId=$plan.revision;status='Failed';errorCode='uninstall.plan_revision_drift'})
    notExecuted=@(
        @{stage='VerifyRetainedIndependence';targetId=$plan.planId;status='NotExecuted'}
        @{stage='VerifyComponentReceipts';targetId='batch.mihomo';status='NotExecuted'}
        @{stage='RemovePrograms';targetId='platform.binaries';status='NotExecuted'}
    )
}
Assert-PlanReceipt $early $plan $actions 1 -Resumed
$json = $early | ConvertTo-Json -Depth 5
foreach ($mutate in @(
    { param($r) $r.completed[1].status = 'Completed' }
    { param($r) $r.completed[1].targetId = 'batch.frp' }
    { param($r) $r.completed[1].errorCode = 'failed' }
    { param($r) $r.completed[1].stage = 'VerifyComponentReceipts' }
    { param($r) $r.completed += $r.completed[1] }
    { param($r) $r.completed = @($r.completed[0]) }
    { param($r) $r.notExecuted[1].status = 'SkippedAlreadyCompleted' }
)) {
    $record = $json | ConvertFrom-Json
    & $mutate $record
    $denied = $false
    try { Assert-PlanReceipt $record $plan $actions 1 -Resumed } catch { $denied = $true }
    if (-not $denied) { throw "Invalid retry receipt accepted ($mutate)" }
}
Write-Output 'PASS earlier retry failure preserves one skipped batch and refuses seven receipt mutations'
