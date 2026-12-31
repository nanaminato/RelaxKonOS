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
