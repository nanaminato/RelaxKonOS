# Fixed per-user runtime. Never stop a PID without verifying its executable and start time.
function Stop-PersonalServer([string] $InstallRoot, [string] $DataRoot, [switch] $Drain) {
    $record = Join-Path $DataRoot 'runtime.json'
    if (-not (Test-Path -LiteralPath $record)) { return }
    $runtime = Get-Content -LiteralPath $record -Raw -Encoding UTF8 | ConvertFrom-Json
    $recordedStart = if ($runtime.startedAtUtc -is [datetime]) { $runtime.startedAtUtc.ToUniversalTime().ToString('O') } else { [string]$runtime.startedAtUtc }
    $process = Get-Process -Id $runtime.pid -ErrorAction SilentlyContinue
    if ($process) {
        $prefix = [IO.Path]::GetFullPath($InstallRoot).TrimEnd('\') + '\versions\'
        if (-not $process.Path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or
            $runtime.executable -ne $process.Path -or [IO.Path]::GetFileName($process.Path) -ne 'RelaxKonOS.Server.exe' -or
            $process.StartTime.ToUniversalTime().ToString('O') -ne $recordedStart) {
            throw 'Personal runtime identity changed; refusing to stop this process.'
        }
        if ($Drain) {
            $signal = $null
            try {
                # Get-Process attaches by PID. Retain a handle before signaling so
                # ExitCode stays available even when the process exits immediately.
                $null = $process.Handle
                $name = "RelaxKonOS.Personal.Stop.$($process.Id).$($process.StartTime.ToFileTimeUtc())"
                $signal = [Threading.EventWaitHandle]::OpenExisting($name)
                if (!$signal.Set() -or !$process.WaitForExit(30000) -or $process.ExitCode -ne 0) {
                    throw 'Personal shutdown did not complete.'
                }
            } finally {
                if ($signal) { $signal.Dispose() }
                $process.Dispose()
            }
        } else {
            Stop-Process -Id $process.Id -ErrorAction Stop
            $process.WaitForExit()
        }
    }
    Remove-Item -LiteralPath $record -Force
}

function Start-PersonalServer([string] $InstallRoot, [string] $DataRoot, [string] $Version, [string] $ListenUrl) {
    $principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Personal Server must run without elevation.' }
    if (-not $Version) {
        . (Join-Path $PSScriptRoot 'RelaxKonOSDatabaseRecovery.ps1')
        $state = Read-BoundInstallationRecord $DataRoot $InstallRoot 'windowsUser'
        if (!$state -or !$state.installed) { throw 'No personal installation.' }
        $config = Join-Path $InstallRoot ('versions\' + $state.version + '\server\appsettings.host.json')
        $stream = [RelaxKonOS.StoppedDatabases]::OpenDocument($config)
        if (!$stream) { throw 'Missing personal host identity.' }
        try { $null = Read-HostIdentityDocument $stream } finally { $stream.Dispose() }
        $Version = $state.version; $ListenUrl = $state.listenUrl
    }
    if ($Version -notmatch '^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$') { throw 'Invalid personal version.' }
    $serverRoot = Join-Path $InstallRoot ('versions\' + $Version + '\server')
    $executable = Join-Path $serverRoot 'RelaxKonOS.Server.exe'
    $record = Join-Path $DataRoot 'runtime.json'
    if (Test-Path -LiteralPath $record) {
        $runtime = Get-Content -LiteralPath $record -Raw -Encoding UTF8 | ConvertFrom-Json
        $recordedStart = if ($runtime.startedAtUtc -is [datetime]) { $runtime.startedAtUtc.ToUniversalTime().ToString('O') } else { [string]$runtime.startedAtUtc }
        $running = Get-Process -Id $runtime.pid -ErrorAction SilentlyContinue
        if ($running) {
            if ($running.Path -eq $runtime.executable -and $running.StartTime.ToUniversalTime().ToString('O') -eq $recordedStart -and
                [string]::Equals([IO.Path]::GetFullPath($running.Path), [IO.Path]::GetFullPath($executable), [StringComparison]::OrdinalIgnoreCase)) { return }
            throw 'A different or unverifiable personal Server process is still running; stop the recorded runtime before starting this release.'
        }
    }
    if ($ListenUrl -match '[\s"]') { throw 'Invalid personal listen URL.' }
    $logs = Join-Path $DataRoot 'logs'
    New-Item -ItemType Directory -Path $logs -Force | Out-Null
    # Never redirect the server's standard streams here. A redirected Start-Process creates the
    # child with handle inheritance enabled, so the server inherits the deployment pipeline's
    # write ends; it holds them for its whole lifetime, the launcher's engine-output pipe never
    # reaches EOF, no terminal operation record is written and the client stays on "installing"
    # even though the server is running and healthy. Without redirection the child inherits
    # nothing. The server writes its own log under $logs.
    $process = Start-Process -FilePath $executable -WorkingDirectory $serverRoot -WindowStyle Hidden -PassThru `
        -ArgumentList @('--urls', $ListenUrl)
    Start-Sleep -Milliseconds 500
    if ($process.HasExited) {
        Write-Warning ('The personal server exited immediately with exit code ' + $process.ExitCode + '; inspect ' + $logs + '.')
    }
    $runtime = @{ pid = $process.Id; executable = $executable; startedAtUtc = $process.StartTime.ToUniversalTime().ToString('O') }
    [IO.File]::WriteAllText($record, ($runtime | ConvertTo-Json -Compress), [Text.UTF8Encoding]::new($false))
}
