# Local journal files only. Exercise both the live and abandoned lock cases.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$protocolVersion = 1
$source = Join-Path $PSScriptRoot '../../deployment/launcher/src/windows'
foreach ($name in 'journal','json-reader','locking') { . (Join-Path $source "$name.inc.ps1") }
$operationsRoot = Join-Path ([IO.Path]::GetTempPath()) ('rk-journal-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($operationsRoot)
$lockPath = Join-Path $operationsRoot 'deploy.lock'
$record.operationId = [guid]::NewGuid().ToString('D')
$path = Get-OperationRecordPath
try {
    $record.kind = 'uninstall'
    $record.state = 'running'
    $record.phase = 'stopping'
    $record.sequence = 5
    $record.startedAtUtc = Get-NowUtc
    Save-Record
    $before = Get-RecordJson
    if ((Read-OperationReceipt $path) -cne $before) { throw 'Missing lock file inferred as interruption.' }
    $owner = [IO.File]::Open($lockPath,'CreateNew','ReadWrite','None')
    try {
        if ((Read-OperationReceipt $path) -cne $before) { throw 'Active removal changed.' }
    } finally { $owner.Dispose() }
    foreach ($phase in 'preflight','snapshotting','stopping','finalizing') {
        $record.phase = $phase
        Save-Record
        $line = Read-OperationReceipt $path
        $saved = ConvertFrom-StrictJsonObject $line
        if ($saved.operationId -cne $record.operationId -or $saved.kind -cne 'uninstall' -or
            $saved.phase -cne 'interrupted' -or $saved.state -cne 'interrupted' -or $saved.sequence -ne 7 -or
            !$saved.completedAtUtc -or $saved.cancellable -or $null -ne $saved.result -or
            $saved.problemCode -cne 'server-deployment.interrupted' -or
            [IO.File]::ReadAllText($path).TrimEnd() -cne $line -or (Read-OperationReceipt $path) -cne $line) {
            throw "Unstable interruption receipt after $phase."
        }
    }
    foreach ($scenario in 'uninstall running acquiringLock','uninstall running validatingRequest',
        'upgrade running preflight','uninstall succeeded completed','uninstall failed failed') {
        $record.kind,$record.state,$record.phase = $scenario.Split(' ')
        Save-Record
        if ((Read-OperationReceipt $path) -cne (Get-RecordJson)) { throw "Changed $scenario." }
    }
    'PASS Windows removal journal: busy and missing lock, four abandoned phases, stable replay and five unaffected states'
} finally {
    [IO.File]::Delete($path)
    [IO.File]::Delete($lockPath)
    [IO.Directory]::Delete($operationsRoot)
}
