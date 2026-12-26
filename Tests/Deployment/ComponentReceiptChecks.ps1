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
    planId=$plan.planId; planRevision=$plan.revision; succeeded=$false
    completed=@(
        @{stage='FreezeConflictingWrites';targetId=$plan.planId;status='Completed'}
        @{stage='ReverifyPlanRevision';targetId=$plan.revision;status='Completed'}
        @{stage='VerifyRetainedIndependence';targetId=$plan.planId;status='Completed'}
        @{stage='RemovePrograms';targetId='executor.guardian';status='Completed';errorCode=$null}
    )
    failed=@(@{stage='RemovePrograms';targetId='platform.binaries';status='Failed'})
    notExecuted=@(@{stage='CleanPlatformData';targetId='platform.data';status='NotExecuted'})
}
$json = $execution | ConvertTo-Json -Depth 5
Assert-PlanReceipt ($json | ConvertFrom-Json) $plan $actions 4
foreach ($mutate in @(
    { param($r) $r.planId = 'other' }
    { param($r) $r.planRevision = 'other' }
    { param($r) $r.succeeded = $true }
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
Write-Output 'PASS platform failure receipt and nine refused plan or checkpoint mutations'
