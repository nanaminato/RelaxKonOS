#Requires -Version 5.1
# Use an empty disposable VM. Resume only a retained personal test by its exact ID.
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Bundle, [Parameter(Mandatory)][string] $Launcher,
    [switch] $ConfirmMachineChanges, [switch] $ExerciseTunnelWatch,
    [ValidateSet('windowsSystem','windowsUser')][string] $Mode='windowsSystem',
    [ValidatePattern('\Arki-[0-9a-f]{32}\z')][string] $RetainedTestId)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$personal = $Mode -eq 'windowsUser'
$account = [Security.Principal.WindowsIdentity]::GetCurrent()
$admin = [Security.Principal.WindowsPrincipal]::new($account).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if ($admin -eq $personal -or ($personal -and $ExerciseTunnelWatch)) { throw 'Unexpected token or service scope.' }
$program = if ($personal) { Join-Path $env:LOCALAPPDATA 'RelaxKonOS-Personal\program' } else { Join-Path $env:ProgramFiles 'RelaxKonOS' }
$data = if ($personal) { Join-Path $env:LOCALAPPDATA 'RelaxKonOS-Personal\data' } else { Join-Path $env:ProgramData 'RelaxKonOS' }
$components = if ($personal) { Join-Path $env:ProgramFiles ('RelaxKonOS-Personal\' + $account.User.Value) } else { Join-Path $env:ProgramData 'RelaxKonOS-Components' }
$startup = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if ($personal -and (Get-ItemProperty -LiteralPath $startup -Name RelaxKonOSPersonal -ErrorAction SilentlyContinue)) {
    throw 'Existing startup registration.'
}
$parent = if ($personal) { $env:LOCALAPPDATA } else { $env:ProgramFiles }
$priorWorkspaces = @([IO.Directory]::GetDirectories($parent,'RelaxKonOS-Uninstall-*'))
if (!$ConfirmMachineChanges -or (Get-Service 'RelaxKonOS*' -ErrorAction SilentlyContinue) -or
    (Get-Process 'RelaxKonOS*' -ErrorAction SilentlyContinue)) { throw 'Requires a clean disposable VM.' }
foreach ($dir in $program,$data,$components) {
    if ($dir -eq $data -and $RetainedTestId -and $personal) { continue }
    if (Test-Path -LiteralPath $dir) { throw 'Unexpected existing installation.' }
}
$engine = Join-Path $Bundle 'deployment\bootstrap\Install-RelaxKonOS.ps1'
$work = Join-Path $PSScriptRoot ('launch-' + [guid]::NewGuid().ToString('N'))
# Match the system broker's private staging ACL and invoking-account owner.
$acl = [Security.AccessControl.DirectorySecurity]::new()
$acl.SetAccessRuleProtection($true, $false)
$acl.SetOwner([Security.Principal.WindowsIdentity]::GetCurrent().User)
$principals = @('S-1-5-32-544','S-1-5-18')
if ($personal) { $principals += $account.User.Value }
foreach ($sid in $principals) {
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        [Security.Principal.SecurityIdentifier]::new($sid), 'FullControl', 'ContainerInherit, ObjectInherit', 'None', 'Allow'))
}
if ($PSVersionTable.PSEdition -eq 'Desktop') {
    [IO.DirectoryInfo]::new($work).Create($acl)
    $executable = Join-Path $PSHOME 'powershell.exe'
} else {
    [IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new($work), $acl)
    $executable = Join-Path $PSHOME 'pwsh.exe'
}
"PASS $Mode acceptance host $($PSVersionTable.PSEdition) $($PSVersionTable.PSVersion)"
$entry = Join-Path $work 'RelaxKonOS-Deploy.ps1'
Copy-Item -LiteralPath $Launcher -Destination $entry
$roots = @((Join-Path $work 'Shared Files'),(Join-Path $work ('Shared ' + [char]0x6587 + [char]0x4ef6)))
foreach ($root in $roots) { [void][IO.Directory]::CreateDirectory($root) }
$policy = Join-Path $work 'file-roots.json'
[IO.File]::WriteAllText($policy,(ConvertTo-Json -InputObject $roots -Compress))
$stateFile = Join-Path $data 'install-state.json'
$settings = if ($personal) { Join-Path $components 'helper.json' } else { Join-Path $data 'privileged-helper\helper.json' }
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()
$original = $null
if ($RetainedTestId) {
    if (!$personal) { throw 'Only a personal test may be resumed.' }
    $prior = [IO.File]::ReadAllText($stateFile) | ConvertFrom-Json
    $savedPath = Join-Path $data 'deployment\appsettings.host.json'
    if ($prior.installed -ne $false -or $prior.installationId -cne $RetainedTestId -or
        $prior.mode -cne $Mode -or $prior.installRoot -ine $program -or $prior.dataRoot -ine $data -or
        $prior.purgeDatabaseSha256 -or (Get-FileHash $savedPath).Hash -cne $prior.retainedIdentitySha256) {
        throw 'Not the expected retained test.'
    }
    $keys = [IO.File]::ReadAllText($savedPath) | ConvertFrom-Json
    $original = @($RetainedTestId,$keys.Jwt.Secret,$keys.Observability.InstanceId,$keys.Observability.AuditHmacKey)
}
if ($ExerciseTunnelWatch) {
    $selection = [pscustomobject]@{
        TunnelDefinitionId = [guid]::NewGuid().ToString('D')
        TunnelServiceId = [guid]::NewGuid().ToString('D')
        TunnelSampleSeconds = 5
    }
}
foreach ($policyName in 'retain','delete') {
    & $engine -NonInteractive -Mode $Mode -InstallRoot $program -DataRoot $data -BundlePath $Bundle -Language en-US -NetworkProfile local -CertificateMode none -ServerPort $port -GuardianEnabled false -FileAccess whitelist -FileRootsFile $policy | Out-Null
    $active = [IO.File]::ReadAllText($stateFile) | ConvertFrom-Json
    $actual = ([IO.File]::ReadAllText($settings) | ConvertFrom-Json).fileAllowedRoots
    if (!$active.installed -or $active.mode -cne $Mode -or $active.installationId -cnotmatch '\Arki-[a-f0-9]{32}\z' -or
        $active.installRoot -ine $program -or $active.dataRoot -ine $data -or $active.fileAccess -cne 'whitelist' -or
        $actual.Count -ne 2 -or $actual[0] -cne $roots[0] -or $actual[1] -cne $roots[1]) { throw 'Unexpected installation or policy.' }
    $config = Join-Path $program ('versions\' + $active.version + '\server\appsettings.host.json')
    $hostSettings = [IO.File]::ReadAllText($config) | ConvertFrom-Json
    $current = @($active.installationId,$hostSettings.Jwt.Secret,$hostSettings.Observability.InstanceId,$hostSettings.Observability.AuditHmacKey)
    if (!$original) { $original = $current }
    foreach ($i in 0..3) { if (!$current[$i] -or $current[$i] -cne $original[$i]) { throw 'Installation identity changed.' } }
    if ((Invoke-RestMethod "http://127.0.0.1:$port/healthz" -TimeoutSec 5).status -ne 'healthy') { throw 'Unhealthy service.' }
    "PASS $Mode $policyName healthy original identity, two exact Helper roots including Unicode"
    if ($ExerciseTunnelWatch) {
        $service = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSTunnelWatch'"
        $serverDir = Split-Path -Parent $config
        $file = Join-Path $serverDir 'appsettings.tunnel-watch.json'
        $worker = [IO.File]::ReadAllText($file) | ConvertFrom-Json
        $helper = [IO.File]::ReadAllText($settings) | ConvertFrom-Json
        $serviceSid = ([Security.Principal.NTAccount]::new('NT SERVICE','RelaxKonOSTunnelWatch')).Translate([Security.Principal.SecurityIdentifier])
        $readers = @((Get-Acl -LiteralPath $file).GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]) |
            ForEach-Object { $_.IdentityReference.Value })
        if (!$service.ProcessId -or $service.State -ne 'Running' -or $service.StartName -ne 'NT AUTHORITY\LocalService' -or
            $service.PathName -cne ('"' + (Join-Path $serverDir 'RelaxKonOS.Server.exe') + '" tunnel-watch-worker') -or
            $service.StartMode -ne 'Auto' -or $serviceSid.Value -notin $readers -or
            @($readers | Where-Object { $_ -notin @($serviceSid.Value,'S-1-5-18','S-1-5-32-544') }).Count -or
            $worker.GuardianHeartbeat -isnot [bool] -or $worker.GuardianHeartbeat -or
            $worker.Jwt -or $worker.GuardianAgent -or $worker.Certificate -or $worker.Observability.AuditHmacKey -or
            $worker.Observability.InstanceId -cne $hostSettings.Observability.InstanceId -or
            $worker.Storage.DatabasePath -ine (Join-Path $data 'server\relaxkonos.db')) {
            throw 'Unexpected tunnel watch identity, executable or permissions.'
        }
        if ($policyName -eq 'retain') {
            if ($worker.EventAlerts.TunnelServiceId -or $helper.TunnelWatch -or $worker.PrivilegedHelper.SharedSecret) {
                throw 'Unconfigured watch acquired a target or key.'
            }
            $hostSettings | Add-Member -NotePropertyName EventAlerts -NotePropertyValue $selection
            [IO.File]::WriteAllText($config, ($hostSettings | ConvertTo-Json -Depth 32), [Text.UTF8Encoding]::new($false))
            'PASS WindowsSystem idle watch, automatic LocalService, exact payload and dedicated configuration ACL'
        } else {
            foreach ($source in $hostSettings,$worker) {
                if ($source.EventAlerts.TunnelDefinitionId -cne $selection.TunnelDefinitionId -or
                    $source.EventAlerts.TunnelServiceId -cne $selection.TunnelServiceId -or
                    $source.EventAlerts.TunnelSampleSeconds -ne 5) { throw 'Lost tunnel watch selection.' }
            }
            $key = $worker.PrivilegedHelper.SharedSecret
            if (!$key -or $key -cne $helper.TunnelWatch.SharedSecret -or
                $helper.TunnelWatch.ServiceId -cne $selection.TunnelServiceId -or
                $key -in @($helper.SharedSecret,$helper.ProxyExpiry.SharedSecret) -or
                $worker.PrivilegedHelper.PipeName -cne 'relaxkonos-privileged-helper-tunnel-watch') {
                throw 'Tunnel watch pipe isolation failed.'
            }
            $lock = Join-Path $data 'server\module-management\host.lock'
            Stop-Service RelaxKonOSServer -ErrorAction Stop
            try {
                $generation = [guid]::new([IO.File]::ReadAllBytes($lock))
                if ($generation -eq [guid]::Empty) { throw 'Missing Core generation.' }
                Start-Sleep -Seconds 12
            } finally { Start-Service RelaxKonOSServer -ErrorAction Stop }
            $healthy = $false
            for ($attempt = 0; $attempt -lt 45; $attempt++) {
                try { $healthy = (Invoke-RestMethod "http://127.0.0.1:$port/healthz" -TimeoutSec 3).status -eq 'healthy' }
                catch { $healthy = $false }
                if ($healthy) { break }
                Start-Sleep -Seconds 1
            }
            if (!$healthy -or (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSTunnelWatch'").ProcessId -ne $service.ProcessId) {
                throw 'Tunnel watch changed during Core restart.'
            }
            'PASS WindowsSystem retained target, separate pipe key, absent definition, stable worker through Core restart'
        }
    }
    if ($personal) {
        $runtime = [IO.File]::ReadAllText((Join-Path $data 'runtime.json')) | ConvertFrom-Json
        $running = Get-Process -Id $runtime.pid -ErrorAction Stop
        $helperName = 'RelaxKonOSPersonalHelper-' + $account.User.Value
        if ($running.Path -ine (Join-Path (Split-Path -Parent $config) 'RelaxKonOS.Server.exe') -or
            (Get-Service $helperName).Status -ne 'Running' -or
            !(Get-ItemProperty -LiteralPath $startup -Name RelaxKonOSPersonal -ErrorAction SilentlyContinue)) {
            throw 'Personal runtime or startup missing.'
        }
    }
    $operation = [guid]::NewGuid().ToString('D')
    $request = @{schemaVersion=1; operationId=$operation; kind='uninstall'; options=@{
        source='officialStable'; network='loopback'; mode=$Mode; language='en-US'; retention=$policyName
        installRoot=$program; dataRoot=$data; expectedInstallationId=$original[0]; confirmed=$true
    }}
    [IO.File]::WriteAllText((Join-Path $work 'request.json'),($request | ConvertTo-Json -Depth 5 -Compress))
    $run = @('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',$entry)
    # Windows PowerShell 5.1 treats progress notes on redirected native stderr
    # as terminating errors under Stop. Keep the two native streams separate.
    $outFile = Join-Path $work "$policyName.events"
    $launchArgs = $run.Clone()
    $launchArgs[-1] = '"' + $entry + '"'
    if ($personal) { $run += '-Personal'; $launchArgs += '-Personal' }
    $process = Start-Process -FilePath $executable -ArgumentList $launchArgs -WindowStyle Hidden -Wait -PassThru `
        -RedirectStandardOutput $outFile -RedirectStandardError (Join-Path $work "$policyName.stderr")
    $events = @([IO.File]::ReadAllLines($outFile))
    $exitCode = $process.ExitCode
    $report = & $executable @run -QueryOperationId $operation | ConvertFrom-Json
    if ($exitCode -or $LASTEXITCODE -or !$events.Count -or $report.state -cne 'succeeded' -or
        $report.operationId -cne $operation -or $report.result.mode -cne $Mode -or
        $report.result.dataRetained -isnot [bool] -or $report.result.dataRetained -ne ($policyName -eq 'retain') -or
        $report.result.healthy -ne $false -or $report.result.serviceNames.Count) {
        throw "Unexpected $policyName launcher result $exitCode $($report.problemCode)"
    }
    $last = $events[-1] | ConvertFrom-Json
    if ($last.state -cne 'succeeded' -or $last.phase -cne 'completed' -or $last.operationId -cne $operation -or
        (Test-Path -LiteralPath $program) -or (Get-Service 'RelaxKonOS*' -ErrorAction SilentlyContinue)) {
        throw 'Unverified completion or service removal.'
    }
    if (@([IO.Directory]::GetDirectories($parent,'RelaxKonOS-Uninstall-*') | Where-Object { $_ -notin $priorWorkspaces }).Count) {
        throw 'New coordinator workspace survived removal.'
    }
    if ($personal) {
        if (!$running.HasExited -or (Test-Path $settings) -or (Test-Path (Join-Path $data 'runtime.json')) -or
            (Get-ItemProperty -LiteralPath $startup -Name RelaxKonOSPersonal -ErrorAction SilentlyContinue)) {
            throw 'Personal runtime, Helper configuration or startup survived.'
        }
        "PASS windowsUser $policyName removed runtime, Helper, startup and coordinator workspace"
    }
    if ($policyName -eq 'retain') {
        $saved = [IO.File]::ReadAllText($stateFile) | ConvertFrom-Json
        if ($ExerciseTunnelWatch) {
            $savedIdentity = Get-Content -LiteralPath (Join-Path $data 'deployment\appsettings.host.json') -Raw | ConvertFrom-Json
            if ($savedIdentity.EventAlerts.TunnelDefinitionId -cne $selection.TunnelDefinitionId -or
                $savedIdentity.EventAlerts.TunnelServiceId -cne $selection.TunnelServiceId -or
                $savedIdentity.EventAlerts.TunnelSampleSeconds -ne 5 -or $savedIdentity.PrivilegedHelper -or
                $savedIdentity.EventAlerts.SharedSecret) { throw 'Watch policy was not retained safely.' }
            'PASS retained definition, service and sample interval without Helper configuration'
        }
        if ($saved.installed -or $saved.installationId -cne $original[0] -or $report.installationId -cne $original[0] -or
            $report.result.installationId -cne $original[0] -or $saved.version -cne $active.version -or
            (Get-FileHash -LiteralPath (Join-Path $data 'deployment\appsettings.host.json')).Hash -cne $saved.retainedIdentitySha256) {
            throw 'Unexpected retention result.'
        }
    } elseif ($report.installationId -or $report.result.installationId -or (Test-Path -LiteralPath $data) -or
              (Test-Path -LiteralPath $components)) { throw 'Incomplete cleanup.' }
    if ($ExerciseTunnelWatch) {
        if ((Get-Service RelaxKonOSTunnelWatch -ErrorAction SilentlyContinue) -or
            (Get-Process -Id $service.ProcessId -ErrorAction SilentlyContinue) -or (Test-Path -LiteralPath $file)) {
            throw 'Tunnel watch cleanup incomplete.'
        }
        "PASS $Mode $policyName removed watch registration, process and settings"
    }
    "PASS $Mode $policyName installed engine removal, terminal event and independent journal query matched disk"
    # The installed engine has already been removed. Reuse this ID across
    # invalid, conflicting and byte-identical submissions by independent hosts.
    $requestFile = Join-Path $work 'request.json'
    $originalRequest = [IO.File]::ReadAllText($requestFile)
    $receipt = & $executable @run -QueryOperationId $operation
    if ($LASTEXITCODE -or !$receipt) { throw 'Missing original receipt.' }
    $opposite = if ($policyName -eq 'retain') { 'delete' } else { 'retain' }
    foreach ($change in 'bogus',$opposite) {
        $request.options.retention = $change
        [IO.File]::WriteAllText($requestFile, ($request | ConvertTo-Json -Depth 5 -Compress))
        $expected = if ($change -eq 'bogus') { 'invalid_request' } else { 'idempotency_conflict' }
        $rejected = & $executable @run | ConvertFrom-Json
        if ($LASTEXITCODE -ne 2 -or $rejected.operationId -cne $operation -or
            $rejected.problemCode -cne "server-deployment.$expected") { throw "Expected $expected." }
    }
    [IO.File]::WriteAllText($requestFile, $originalRequest)
    $replay = @(& $executable @run)
    if ($LASTEXITCODE -or $replay.Count -ne 1 -or $replay[0] -cne $receipt) { throw 'Replay changed the receipt.' }
    $after = & $executable @run -QueryOperationId $operation
    if ($LASTEXITCODE -or $after -cne $receipt -or (Test-Path -LiteralPath $stateFile) -ne ($policyName -eq 'retain')) {
        throw 'Policy change or replay modified the original removal outcome.'
    }
    "PASS $Mode $policyName invalid and opposite policies rejected, identical replay and independent query"
}
