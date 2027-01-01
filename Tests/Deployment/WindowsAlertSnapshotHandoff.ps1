#requires -Version 7.4
# Install the two isolated debug APKs first. No device credential or user account is needed.
param(
    [Parameter(Mandatory)][int]$TransportId,
    [Parameter(Mandatory)][string]$Archive,
    [switch]$WakeScreen,
    [string]$ServerTests = "Tests/Server/RelaxKonOS.Server.Tests/bin/Debug/net10.0/RelaxKonOS.Server.Tests.exe",
    [string]$DesktopTests = "Tests/Client/RelaxKonOS.WindowPreviews.Tests/bin/Release/net10.0/RelaxKonOS.WindowPreviews.Tests.exe"
)
$ErrorActionPreference = 'Stop'
$completed = $false
$runner = 'app.relaxkonos.mobile.statelesscheck.test/androidx.test.runner.AndroidJUnitRunner'
$class = 'app.relaxkonos.mobile.ui.manage.operations.AlertSnapshotHandoffTest'
$start = [Diagnostics.ProcessStartInfo]::new((Resolve-Path $ServerTests).Path)
$start.UseShellExecute = $false
$start.RedirectStandardOutput = $true
$start.CreateNoWindow = $true
foreach ($value in @('--event-alerts-only', (Resolve-Path $DesktopTests).Path, (Resolve-Path $Archive).Path, '--phone')) {
    $start.ArgumentList.Add($value)
}
$server = [Diagnostics.Process]::Start($start)
try {
    while ($null -ne ($line = $server.StandardOutput.ReadLine())) {
        if ($line -cnotmatch '^ALERT_PHONE (\d+) ([A-F0-9]{64}) ([0-9a-f-]{36})$') { Write-Output $line; continue }
        $port, $pin, $incident = $Matches[1], $Matches[2], $Matches[3]
        # Keep draining Kestrel and desktop logs while instrumentation waits for recovery.
        $remaining = $server.StandardOutput.ReadToEndAsync()
        $localPort = $port
        & adb -t $TransportId reverse --no-rebind "tcp:$localPort" "tcp:$port"
        if ($LASTEXITCODE) { throw 'Could not forward test port.' }
        try {
            if ($WakeScreen) {
                & adb -t $TransportId shell input keyevent KEYCODE_WAKEUP
                if ($LASTEXITCODE) { throw 'Cannot wake test device.' }
            }
            $output = & adb -t $TransportId shell am instrument -w -r -e class $class -e snapshotPort $localPort -e snapshotPin $pin -e snapshotId $incident $runner
            $code = $LASTEXITCODE
            $report = $output -join "`n"
            Write-Output $report
            if ($code -or $report -notmatch '(?m)^OK \(1 test\)\s*$' -or $report -notmatch '(?m)^INSTRUMENTATION_CODE: -1\s*$' -or
                $report -match '(?m)^(?:FAILURES!!!|INSTRUMENTATION_FAILED:|INSTRUMENTATION_STATUS_CODE: -[1234])') {
                throw 'Android snapshot handoff did not complete.'
            }
            Write-Output "PASS phone confirmed Guardian $incident, two summary states and both history IDs."
            $completed = $true
        }
        finally {
            & adb -t $TransportId reverse --remove "tcp:$localPort"
            if ($LASTEXITCODE) { throw 'Could not release test port.' }
        }
        Write-Output $remaining.GetAwaiter().GetResult()
        break
    }
    $server.WaitForExit()
    if ($server.ExitCode -or !$completed) { throw 'Combined server, desktop and Android handoff failed.' }
}
finally {
    if (!$server.HasExited) { $server.Kill($true); $server.WaitForExit() }
    $server.Dispose()
}
