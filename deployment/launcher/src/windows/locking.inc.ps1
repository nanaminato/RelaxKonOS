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
    $text = Read-RecordFile $Path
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
        $text = Read-RecordFile $Path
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
        Write-RecordFile $Path $line
        return $line
    } finally { $lease.Dispose() }
}

# Publish a complete digest exactly once. Only the process that publishes it
# may write a receipt, including when validation fails in a competing process.
function Register-OperationRequest {
    $digestPath = Get-OperationDigestPath
    $recordPath = Get-OperationRecordPath
    $digest = Get-RequestDigest
    if (!(Test-Path -LiteralPath $digestPath)) {
        foreach ($evidence in @($recordPath, (Get-OperationEventsPath), (Get-OperationDiagnosticsPath))) {
            if ((Test-Path -LiteralPath $evidence) -and !(Test-Path -LiteralPath $digestPath)) {
                Stop-Launcher 'server-deployment.recovery_unknown' 'Existing operation has no request digest.'
            }
        }
        $temporary = $digestPath + '.' + [guid]::NewGuid().ToString('N') + '.new'
        $stream = [IO.File]::Open($temporary, 'CreateNew', 'Write', 'None')
        try {
            try {
                $bytes = [Text.Encoding]::ASCII.GetBytes($digest)
                $stream.Write($bytes, 0, $bytes.Length)
                $stream.Flush($true)
            } finally { $stream.Dispose() }
            try {
                [IO.File]::Move($temporary, $digestPath)
                $script:ownsRequest = $true
                return
            } catch [IO.IOException] {
                if (![IO.File]::Exists($digestPath)) { throw }
            }
        } finally {
            if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) }
        }
    }
    $item = Get-Item -LiteralPath $digestPath -Force
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Stop-Launcher 'server-deployment.recovery_unknown' 'Invalid operation digest file.'
    }
    $existing = [IO.File]::ReadAllText($digestPath)
    if ($existing -cnotmatch '\A[0-9a-f]{64}\z') {
        Stop-Launcher 'server-deployment.recovery_unknown' 'Incomplete operation digest.'
    }
    if ($existing -cne $digest) {
        Stop-Launcher 'server-deployment.idempotency_conflict' 'operationId was already used for a different request'
    }
    if (!(Test-Path -LiteralPath $recordPath -PathType Leaf) -or
        ((Get-Item -LiteralPath $recordPath -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Stop-Launcher 'server-deployment.recovery_unknown' 'The earlier operation has no durable receipt. Inspect host state before retrying.'
    }
    Write-JsonLine (Read-OperationReceipt $recordPath)
    exit 0
}
