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
