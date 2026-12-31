# --- lock and idempotency ------------------------------------------------------------------------
# One write operation per host at a time. The lock and records live outside ephemeral staging and
# survive uninstall, so another client and a reconnect observe the same state.
function Enter-WriteLock {
    try {
        $script:lockStream = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    } catch {
        Stop-Launcher 'server-deployment.write_lock_held' 'another deployment operation is already running on this host'
    }
}

# Only these phases are recorded while Invoke-UninstallAction owns deploy.lock.
# A busy lock is inconclusive. Never infer completion from service or file absence.
function Test-UnfinishedRemoval($Receipt) {
    return ($Receipt.operationId -ceq $script:record.operationId -and
        $Receipt.kind -ceq 'uninstall' -and $Receipt.state -ceq 'running' -and
        $Receipt.phase -cin @('preflight','snapshotting','stopping','finalizing'))
}

function Read-OperationReceipt([string] $Path) {
    $text = [IO.File]::ReadAllText($Path).TrimEnd("`r", "`n")
    if (-not (Test-UnfinishedRemoval (ConvertFrom-StrictJsonObject $text))) { return $text }
    try {
        $lease = [IO.File]::Open($lockPath, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    } catch [IO.IOException] {
        return $text
    }
    try {
        # The owner could have committed a terminal receipt while we acquired the lock.
        $item = Get-Item -LiteralPath $Path -Force
        if ($item.LinkType -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Unexpected link in deployment journal.'
        }
        $text = [IO.File]::ReadAllText($Path).TrimEnd("`r", "`n")
        $receipt = ConvertFrom-StrictJsonObject $text
        if (-not (Test-UnfinishedRemoval $receipt)) { return $text }
        $receipt.phase = 'interrupted'
        $receipt.state = 'interrupted'
        $receipt.problemCode = 'server-deployment.interrupted'
        $receipt.safeMessage = 'Uninstall launcher stopped. Check the engine and host state before taking further action.'
        $receipt.cancellable = $false
        $receipt.progress = $null
        $receipt.result = $null
        $receipt.completedAtUtc = Get-NowUtc
        $receipt.timestampUtc = $receipt.completedAtUtc
        # Write-Event can have published one more event than the last saved record.
        $receipt.sequence = [long]$receipt.sequence + 2
        $line = ConvertTo-JsonText $receipt
        $temporary = $Path + '.' + [guid]::NewGuid().ToString('N') + '.new'
        try {
            [IO.File]::WriteAllText($temporary, $line + "`n", [Text.UTF8Encoding]::new($false))
            [IO.File]::Replace($temporary, $Path, [NullString]::Value)
        } finally {
            if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) }
        }
        return $line
    } finally { $lease.Dispose() }
}

function Test-Idempotency {
    $digestPath = Get-OperationDigestPath
    if (-not (Test-Path -LiteralPath $digestPath -PathType Leaf)) { return }
    $existing = ([IO.File]::ReadAllText($digestPath)).Trim()
    if ($existing -ne (Get-RequestDigest)) {
        Stop-Launcher 'server-deployment.idempotency_conflict' 'operationId was already used for a different request' 2 $false
    }
    # Same operation, same request: replay the recorded outcome instead of acting twice.
    $recordPath = Get-OperationRecordPath
    if (Test-Path -LiteralPath $recordPath -PathType Leaf) {
        Write-JsonLine (Read-OperationReceipt $recordPath)
    } else {
        Stop-Launcher 'server-deployment.recovery_unknown' 'the earlier operation has no durable receipt; inspect host state before retrying'
    }
    exit 0
}

function Save-RequestDigest {
    [IO.File]::WriteAllText((Get-OperationDigestPath), (Get-RequestDigest), [Text.UTF8Encoding]::new($false))
}

