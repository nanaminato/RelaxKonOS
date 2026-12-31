[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Bundle,
    [ValidateSet('Database','Record','BeforeSnapshotRecord','AfterSnapshotRecord','BeforeDetach','AfterDataDetach')][string] $InterruptAt,
    [switch] $ExerciseRegistrationLock,
    [switch] $ExerciseIdentityPreflight,
    [switch] $VerifyInterruption,
    [switch] $WaitForPowerCut,
    [switch] $PauseForWorkspaceLock,
    [switch] $ConfirmMachineChanges
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (!$ConfirmMachineChanges -or !([Security.Principal.WindowsPrincipal]$identity).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Requires a disposable, empty Windows VM and explicit confirmation.' }
$program = Join-Path $env:ProgramFiles 'RelaxKonOS'
$data = Join-Path $env:ProgramData 'RelaxKonOS'
$components = Join-Path $env:ProgramData 'RelaxKonOS-Components'
if ($PauseForWorkspaceLock -and ($InterruptAt -ne 'AfterDataDetach' -or $VerifyInterruption -or
    $ExerciseRegistrationLock -or $ExerciseIdentityPreflight -or $WaitForPowerCut -or ![Console]::IsInputRedirected)) {
    throw 'Run through WindowsCoordinatorLockChecks.ps1.'
}
if ($ExerciseRegistrationLock -and $InterruptAt) { throw 'Run the registration lock check separately.' }
if (($VerifyInterruption -or $WaitForPowerCut) -and !$InterruptAt) { throw 'Select an interruption point.' }
$snapshotExit = $InterruptAt -in @('BeforeSnapshotRecord','AfterSnapshotRecord')
$junctionExit = $InterruptAt -in @('BeforeDetach','AfterDataDetach')
if (($snapshotExit -or $junctionExit) -and $WaitForPowerCut) { throw 'Registration and junction checks only support process exit.' }
$checkpoint = Join-Path (Split-Path -Parent (Resolve-Path -LiteralPath $Bundle).Path) 'purge-interruption.json'
if ($InterruptAt -and ((Test-Path -LiteralPath $checkpoint) -ne [bool]$VerifyInterruption)) {
    throw 'Unexpected test checkpoint state.'
}
foreach ($path in @($program,$data,$components)) {
    if ($VerifyInterruption -and ($path -eq $data -or ($junctionExit -and $path -eq $program))) { continue }
    if (Test-Path -LiteralPath $path) { throw "Expected an unused path $path" }
}
if (Get-Service -Name 'RelaxKonOS*' -ErrorAction SilentlyContinue) { throw 'Unexpected service registration.' }
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()
$options = @{ Mode='windowsSystem'; Language='en-US'; InstallRoot=$program; DataRoot=$data; NonInteractive=$true }
function Assert-CoreHealth {
    $deadline = [DateTime]::UtcNow.AddSeconds(50)
    while ([DateTime]::UtcNow -lt $deadline) {
        try {
            if ((Invoke-RestMethod -Uri "http://127.0.0.1:$port/healthz" -TimeoutSec 3).status -eq 'healthy') { return }
        } catch { }
        Start-Sleep -Milliseconds 500
    }
    throw 'Core health failed.'
}

$install = Join-Path $Bundle 'deployment\bootstrap\Install-RelaxKonOS.ps1'
$uninstall = Join-Path $Bundle 'deployment\bootstrap\Uninstall-RelaxKonOS.ps1'
$stateFile = Join-Path $data 'install-state.json'
function Assert-PrivateRecord([string]$Path) {
    $file = Get-Item -LiteralPath $Path -Force
    if ($file.LinkType -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Linked installation record.' }
    $acl = Get-Acl -LiteralPath $Path
    $rules = $acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])
    if (!$acl.AreAccessRulesProtected -or $rules.Count -ne 2 -or
        'S-1-5-18' -notin $rules.IdentityReference.Value -or 'S-1-5-32-544' -notin $rules.IdentityReference.Value) {
        throw 'Unexpected system record access.'
    }
    foreach ($rule in $rules) {
        if ($rule.AccessControlType -ne 'Allow' -or $rule.FileSystemRights -ne 'FullControl') { throw 'Unexpected system access rule.' }
    }
    if ([IO.Directory]::GetFiles($file.DirectoryName,'*.tmp') | Where-Object {
        [IO.Path]::GetFileName($_) -cmatch '^[a-f0-9]{32}\.tmp$'
    }) { throw 'Unpublished installation file survived.' }
}
function Install-TestRelease {
    & $install @options -BundlePath $Bundle -ServerPort $port -NetworkProfile local -CertificateMode none -GuardianEnabled false | Out-Null
    Assert-CoreHealth
    Assert-PrivateRecord $stateFile
    $state = Get-Content -Raw -LiteralPath $stateFile | ConvertFrom-Json
    if (!$state.installed -or $state.installationId -cnotmatch '^rki-[0-9a-f]{32}$' -or $state.mode -ne 'windowsSystem' -or
        $state.listenUrl -ne "http://127.0.0.1:$port" -or $state.guardianEnabled -or
        $state.installRoot -ne $program -or $state.dataRoot -ne $data) { throw 'Unexpected installation.' }
    return $state
}
function Read-HostIdentity([string] $Path) {
    $config = Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json
    $id = [guid]::ParseExact($config.Observability.InstanceId, 'D')
    if ($id -eq [guid]::Empty -or !$config.Jwt.Secret -or !$config.Observability.AuditHmacKey) { throw 'Incomplete host identity.' }
    return $id, $config.Jwt.Secret, $config.Observability.AuditHmacKey
}
function Assert-SameIdentity([string] $Path) {
    $current = Read-HostIdentity $Path
    if ($current[0] -ne $identity[0] -or $current[1] -cne $identity[1] -or $current[2] -cne $identity[2]) {
        throw 'Installation identity changed.'
    }
}
function Assert-Detached {
    if ((Get-Service -Name 'RelaxKonOS*' -ErrorAction SilentlyContinue) -or (Test-Path -LiteralPath $program)) {
        throw 'Platform programs or registrations remain.'
    }
}
function Get-IdentityDigest([string] $Path) {
    $values = Read-HostIdentity $Path
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($values -join "|"))))
}

function Get-StoppedDigests([string] $Root) {
    $server = Join-Path $Root 'server'
    $hashes = foreach ($name in @('relaxkonos.db','security-audit.db','event-alerts.db')) {
        foreach ($suffix in @('','-wal','-journal')) {
            $path = Join-Path $server ($name + $suffix)
            if ([IO.File]::Exists($path)) {
                if ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked database.' }
                $name + $suffix + '=' + (Get-FileHash -LiteralPath $path).Hash
            } elseif (!$suffix -and $name -eq 'relaxkonos.db') { throw 'Missing stopped database.' }
        }
    }
    return $hashes -join ','
}

# Check the actual residual files, including a missing half of the identity pair.
# Never let the checkpoint supply a target path or material for reconstruction.
function Assert-Interruption([string] $Point, [string] $Id) {
    if (!$junctionExit) { Assert-Detached }
    foreach ($entry in @($data, $stateFile)) {
        if ([IO.File]::GetAttributes($entry) -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link.' }
    }
    $state = Get-Content -Raw -LiteralPath $stateFile | ConvertFrom-Json
    Assert-PrivateRecord $stateFile
    if ($Point -ne 'Record') { Assert-PrivateRecord (Join-Path $deployment 'appsettings.host.json') }
    $digestValid = if ($junctionExit -or $Point -eq 'BeforeSnapshotRecord') { $null -eq $state.purgeDatabaseSha256 }
                   else { $state.purgeDatabaseSha256 -cmatch '^[0-9A-F]{64}$' }
    if ($state.installed -ne $false -or $state.mode -ne 'windowsSystem' -or
        $state.installRoot -ne $program -or $state.dataRoot -ne $data -or
        $state.installationId -cne $Id -or $Id -cnotmatch '^rki-[0-9a-f]{32}$' -or
        !$state.PSObject.Properties['purgeDatabaseSha256'] -or !$digestValid) { throw 'Unexpected interruption record.' }
    if ($junctionExit) {
        $version = (Get-Content -LiteralPath (Join-Path $Bundle 'manifest.json') -Raw | ConvertFrom-Json).version
        if ($state.version -cne $version -or $version -cnotmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$') { throw 'Unexpected release.' }
        $release = Join-Path $program ('versions\' + $version)
        foreach ($dir in @($program,(Join-Path $program 'versions'),$release,(Join-Path $release 'server'),
                (Join-Path $data 'server'),$deployment)) {
            if ([IO.File]::GetAttributes($dir) -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected linked root.' }
        }
        $current = Get-Item -LiteralPath (Join-Path $program 'current') -Force
        if ($current.LinkType -ne 'Junction' -or $current.Target.TrimEnd('\') -ine $release) { throw 'Unexpected current link.' }
        $server = Join-Path $release 'server'
        if ($Point -eq 'BeforeDetach') {
            $link = Get-Item -LiteralPath (Join-Path $server 'data') -Force
            if ($link.LinkType -ne 'Junction' -or $link.Target.TrimEnd('\') -ine (Join-Path $data 'server')) { throw 'Unexpected data link.' }
        } elseif ([IO.Directory]::GetFileSystemEntries($server,'data').Length) { throw 'Data link still present.' }
        Write-Output "PASS WindowsSystem $Point current and data junction states matched the checkpoint"
    }
    if ($snapshotExit -or $junctionExit) {
        if ([IO.Directory]::GetFileSystemEntries($deployment, '.purge-sqlite').Length -or
            (Get-FileHash -LiteralPath (Join-Path $deployment 'appsettings.host.json')).Hash -cne $state.retainedIdentitySha256) {
            throw 'Uncommitted snapshot or changed identity after exit.'
        }
        return
    }
    $names = (Get-ChildItem -LiteralPath $data -Force | Sort-Object Name).Name -join ','
    if ($Point -eq 'Database') {
        if ($names -cne 'deployment,install-state.json' -or
            [IO.File]::GetAttributes($deployment) -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected database stage.' }
        foreach ($name in @('appsettings.host.json','.purge-sqlite')) {
            $file = Join-Path $deployment $name
            if ([IO.File]::GetAttributes($file) -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected recovery link.' }
            $hash = if ($name -eq '.purge-sqlite') { $state.purgeDatabaseSha256 } else { $state.retainedIdentitySha256 }
            if ((Get-FileHash -LiteralPath $file).Hash -cne $hash) { throw 'Recovery file changed.' }
        }
    } elseif ($names -cne 'install-state.json') { throw 'Unexpected state at identity boundary.' }
}

$deployment = Join-Path $data 'deployment'
if ($VerifyInterruption) {
    if ([IO.File]::GetAttributes($checkpoint) -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected checkpoint link.' }
    $point = Get-Content -LiteralPath $checkpoint -Raw | ConvertFrom-Json
    $rebooted = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().Ticks -gt $point.boot
    if ($point.stage -cne $InterruptAt -or $point.power -ne [bool]$WaitForPowerCut -or
        $rebooted -ne [bool]$WaitForPowerCut -or $point.machine -ne $env:COMPUTERNAME -or
        $point.installer -cne (Get-FileHash $install).Hash -or $point.uninstaller -cne (Get-FileHash $uninstall).Hash) {
        throw 'Checkpoint or boot mismatch.'
    }
    if (!$WaitForPowerCut) {
        if ($point.workspace -cnotmatch '\ARelaxKonOS-Uninstall-[a-f0-9]{32}\z') { throw 'No workspace evidence.' }
        $limit = [DateTime]::UtcNow.AddSeconds(60)
        while ([IO.Directory]::GetFileSystemEntries($env:ProgramFiles,$point.workspace).Length) {
            if ([DateTime]::UtcNow -ge $limit) { throw 'Interrupted coordinator workspace remains.' }
            Start-Sleep -Milliseconds 250
        }
        "PASS WindowsSystem $InterruptAt coordinator workspace removed after bootstrap process exit"
    }
    Assert-Interruption $InterruptAt $point.id
    Write-Output "PASS WindowsSystem $InterruptAt private single-link records, no unpublished files"
    if ((Get-FileHash -LiteralPath $stateFile).Hash -cne $point.record) { throw 'Uninstall record changed.' }
    if ($snapshotExit -or $junctionExit) {
        if ($point.databases -cne (Get-StoppedDigests $data)) { throw 'Original databases changed during exit.' }
        Write-Output "PASS WindowsSystem $InterruptAt no snapshot, stopped database hashes and host identity unchanged"
    }
    if ($InterruptAt -eq 'Database' -or $snapshotExit -or $junctionExit) {
        $next = Install-TestRelease
        $settings = Join-Path $program ('versions\' + $next.version + '\server\appsettings.host.json')
        if ($next.installationId -cne $point.id -or (Get-IdentityDigest $settings) -cne $point.identityDigest -or
            (Test-Path -LiteralPath (Join-Path $deployment '.purge-sqlite'))) { throw 'Reinstall lost recovery evidence.' }
        Write-Output "PASS WindowsSystem $InterruptAt interruption bootChanged=$rebooted, original installation and keys healthy after retained recovery"
        $receipt = & $uninstall @options -ExpectedInstallationId $next.installationId -RemoveData -ConfirmRemoveData |
            Where-Object { "$_".StartsWith('uninstall-execution ') } |
            ForEach-Object { $_.Substring('uninstall-execution '.Length) | ConvertFrom-Json }
        if (!$receipt.succeeded -or $receipt.completed[-1].targetId -cne 'platform.data') { throw 'Incomplete fresh purge.' }
    } else {
        try {
            $null = Install-TestRelease
            throw 'Accepted an incomplete identity.'
        } catch {
            if ($_.Exception.Message -notlike 'Missing or changed retained identity.*') { throw }
        }
        if (!$WaitForPowerCut) {
        if ($point.workspace -cnotmatch '\ARelaxKonOS-Uninstall-[a-f0-9]{32}\z') { throw 'No workspace evidence.' }
        $limit = [DateTime]::UtcNow.AddSeconds(60)
        while ([IO.Directory]::GetFileSystemEntries($env:ProgramFiles,$point.workspace).Length) {
            if ([DateTime]::UtcNow -ge $limit) { throw 'Interrupted coordinator workspace remains.' }
            Start-Sleep -Milliseconds 250
        }
        "PASS WindowsSystem $InterruptAt coordinator workspace removed after bootstrap process exit"
    }
    Assert-Interruption $InterruptAt $point.id
        if ((Get-FileHash -LiteralPath $stateFile).Hash -cne $point.record) { throw 'Rejected reinstall changed the record.' }
        Write-Output "PASS WindowsSystem Record interruption bootChanged=$rebooted, incomplete identity refused before installation, sole record unchanged"
        # Only remove the sole verified record of this fresh, disposable fixture.
        [IO.File]::Delete($stateFile)
        [IO.Directory]::Delete($data, $false)
    }
    Assert-Detached
    if ((Test-Path -LiteralPath $data) -or (Test-Path -LiteralPath $components)) { throw 'Test roots remain.' }
    [IO.File]::Delete($checkpoint)
    Write-Output 'PASS WindowsSystem interrupted fixture services, programs, data and checkpoint absent'
    return
}

function Assert-RemovalIdentityPreflight {
    $service = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'"
    if (!$service.ProcessId -or $service.State -ne 'Running') { throw 'Missing live Server.' }
    $bytes = [IO.File]::ReadAllBytes($stateFile)
    $text = [IO.File]::ReadAllText($stateFile)
    $prior = (Get-FileHash -LiteralPath $stateFile).Hash
    $aliasPath = Join-Path (Split-Path -Parent $settings) ('identity-test-' + [guid]::NewGuid().ToString('N'))
    foreach ($kind in 'duplicate','flag','linkedHost') {
        try {
            if ($kind -eq 'linkedHost') {
                New-Item -ItemType HardLink -Path $aliasPath -Target $settings -ErrorAction Stop | Out-Null
            } else {
                $bad = if ($kind -eq 'duplicate') { '{"insta\u006cled":false,' + $text.TrimStart().Substring(1) }
                       else { $text -creplace '"autoStart"\s*:\s*(true|false)', '"autoStart":"true"' }
                if ($bad -ceq $text) { throw 'Failed to seed invalid record.' }
                [IO.File]::WriteAllText($stateFile, $bad)
            }
            $expected = (Get-FileHash -LiteralPath $stateFile).Hash
            foreach ($purge in $false,$true) {
                try {
                    & $uninstall @options -ExpectedInstallationId $first.installationId -RemoveData:$purge -ConfirmRemoveData:$purge | Out-Null
                    throw 'Accepted an ambiguous installation.'
                } catch {
                    if ($kind -eq 'linkedHost') {
                        if ($_.Exception.GetBaseException().Message -cne 'Unsafe stopped database path.') { throw }
                    } elseif ($_.Exception.Message -cne 'Refusing to remove an installation without a matching active record.') { throw }
                }
                $current = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'"
                if ($current.ProcessId -ne $service.ProcessId -or $current.State -ne 'Running' -or
                    (Get-FileHash -LiteralPath $stateFile).Hash -cne $expected) { throw 'Unexpected change on refusal.' }
                Assert-CoreHealth
            }
        } finally {
            if ($kind -eq 'linkedHost') { [IO.File]::Delete($aliasPath) }
            else { [IO.File]::WriteAllBytes($stateFile,$bytes) }
        }
        if ((Get-FileHash -LiteralPath $stateFile).Hash -cne $prior) { throw 'Lost original installation.' }
        Assert-PrivateRecord $stateFile
        Assert-SameIdentity $settings
        Write-Output "PASS WindowsSystem $kind retain and purge refused with original Server PID, health and record unchanged"
    }
}
$first = Install-TestRelease
$settings = Join-Path $program ('versions\' + $first.version + '\server\appsettings.host.json')
$identity = Read-HostIdentity $settings
if ($ExerciseIdentityPreflight) { Assert-RemovalIdentityPreflight }
if ($ExerciseRegistrationLock) {
    $prior = (Get-FileHash -LiteralPath $stateFile).Hash
    $saved = Join-Path $deployment 'appsettings.host.json'
    if (Test-Path $saved) { throw 'Unexpected prior identity.' }
    $release = Join-Path $program ('versions\' + $first.version)
    $original = @{}
    foreach ($service in Get-CimInstance Win32_Service -Filter "Name LIKE 'RelaxKonOS%'") {
        if (!$service.ProcessId -or $service.State -ne 'Running') { throw 'Expected running service.' }
        $original[$service.Name] = @($service.ProcessId,(Get-Process -Id $service.ProcessId).StartTime,$service.StartMode)
    }
    if (!$original.ContainsKey('RelaxKonOSServer') -or !$original.ContainsKey('RelaxKonOSPrivilegedHelper') -or
        !$original.ContainsKey('RelaxKonOSTunnelWatch')) { throw 'Missing original registration.' }
    foreach ($kind in 'registration','retainedIdentity') {
        $target = if ($kind -eq 'registration') { $stateFile } else { $saved }
        if ($target -eq $saved) {
            [void][IO.Directory]::CreateDirectory($deployment)
            [IO.File]::WriteAllText($saved,'fixture')
        }
        $targetHash = (Get-FileHash $target).Hash
        $handle = [IO.File]::Open($target,'Open','Read','Read')
        try {
            foreach ($purge in $false,$true) {
                $receipts = [Collections.Generic.List[string]]::new()
                try {
                    & $uninstall @options -ExpectedInstallationId $first.installationId -RemoveData:$purge -ConfirmRemoveData:$purge | ForEach-Object {
                        if ("$_".StartsWith('uninstall-execution ')) { $receipts.Add("$_") }
                    }
                    throw 'Unexpected success with locked file.'
                } catch {
                    $cause = $_.Exception.GetBaseException()
                    if ($cause -isnot [ComponentModel.Win32Exception] -or $cause.NativeErrorCode -ne 32) { throw }
                }
                if ($receipts.Count -ne 1) { throw 'Expected a single failure receipt.' }
                $failed = $receipts[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
                if ($failed.succeeded -ne $false -or !$failed.recoveryMaterialPreserved -or
                    $failed.completed.Count -ne 0 -or $failed.failed.Count -ne 1 -or
                    $failed.failed[0].stage -cne 'FreezeConflictingWrites' -or
                    $failed.failed[0].errorCode -cne 'uninstall.system_freeze_failed' -or
                    'platform.binaries' -cnotin $failed.notExecuted.targetId -or
                    ('platform.data' -cin $failed.notExecuted.targetId) -ne $purge) { throw 'Unexpected failed stage.' }
                foreach ($name in $original.Keys) {
                    $current = Get-CimInstance Win32_Service -Filter "Name='$name'"
                    $before = $original[$name]
                    if ($current.State -ne 'Running' -or $current.ProcessId -ne $before[0] -or
                        (Get-Process -Id $current.ProcessId).StartTime -ne $before[1] -or
                        $current.StartMode -ne $before[2]) { throw 'Service changed after refusal.' }
                }
                $current = Get-Item -LiteralPath (Join-Path $program 'current') -Force
                $link = Get-Item -LiteralPath (Join-Path $release 'server\data') -Force
                if ((Get-FileHash $target).Hash -cne $targetHash -or (Get-FileHash $stateFile).Hash -cne $prior -or
                    $current.LinkType -ne 'Junction' -or $current.Target.TrimEnd('\') -ine $release -or
                    $link.LinkType -ne 'Junction' -or $link.Target.TrimEnd('\') -ine (Join-Path $data 'server') -or
                    (Test-Path (Join-Path $deployment '.purge-sqlite')) -or
                    ($target -eq $stateFile -and (Test-Path $saved)) -or
                    (Get-ChildItem -LiteralPath $deployment -Filter '*.tmp' -Force)) { throw 'Changes after refusal.' }
                Assert-PrivateRecord $stateFile
                Assert-SameIdentity $settings
                Assert-CoreHealth
                "PASS WindowsSystem locked $kind purge=$purge refused at freeze, unchanged running services, records and links"
            }
        } finally { $handle.Dispose() }
        if ($target -eq $saved -and [IO.File]::ReadAllText($saved) -ceq 'fixture') { [IO.File]::Delete($saved) }
    }
    $receipt = & $uninstall @options -ExpectedInstallationId $first.installationId -RemoveData -ConfirmRemoveData |
        Where-Object { "$_".StartsWith('uninstall-execution ') } |
        ForEach-Object { $_.Substring('uninstall-execution '.Length) | ConvertFrom-Json }
    Assert-Detached
    if (!$receipt.succeeded -or $receipt.planId -ceq $failed.planId -or $receipt.completed[-1].targetId -cne 'platform.data' -or
        (Test-Path -LiteralPath $data) -or (Test-Path -LiteralPath $components)) { throw 'Incomplete purge after release.' }
    Write-Output 'PASS WindowsSystem fresh purge without repair cleared services, programs and data'
    return
}
if ($InterruptAt) {
    # Run in a dedicated pwsh process. Pause the stock uninstaller at one
    # specific instruction without modifying the release or its target list.
    $anchor = if ($InterruptAt -eq 'BeforeDetach') {
        'foreach ($dataLink in @(Get-ServerDataJunctions))'
    } elseif ($InterruptAt -eq 'AfterDataDetach') {
        '[IO.Directory]::Delete($currentLink, $false)'
    } elseif ($InterruptAt -eq 'BeforeSnapshotRecord') {
        'Write-InstallationFile $statePath $record'
    } elseif ($InterruptAt -eq 'AfterSnapshotRecord') {
        '$saved = Read-BoundInstallationRecord $DataRoot $InstallRoot $Mode'
    } elseif ($InterruptAt -eq 'Database') {
        'if ($deployment) { Remove-PlatformEntry $deployment $exact -DeferHostIdentity }'
    } else {
        'if ($record) { Remove-PlatformEntry $record $exact }'
    }
    $locations = @(Select-String -LiteralPath $uninstall -SimpleMatch $anchor)
    if ($locations.Count -ne 1) { throw 'Unrecognized uninstall script.' }
    $global:purgeTestPoint = @{
        stage=$InterruptAt; id=$first.installationId; machine=$env:COMPUTERNAME; power=[bool]$WaitForPowerCut
        boot=(Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().Ticks
        installer=(Get-FileHash $install).Hash; uninstaller=(Get-FileHash $uninstall).Hash
        identityDigest=(Get-IdentityDigest $settings)
    }
    $global:purgeTestMarker = $checkpoint
    $global:purgePauseForLock = $PauseForWorkspaceLock
    $global:purgeTestRoot = $data
    $breakpoint = Set-PSBreakpoint -Script $uninstall -Line $locations[0].LineNumber -Action {
        $snapshot = $global:purgeTestPoint.stage -in @('BeforeSnapshotRecord','AfterSnapshotRecord')
        $junction = $global:purgeTestPoint.stage -in @('BeforeDetach','AfterDataDetach')
        if (!$snapshot -and !$junction -and $exact -ne $global:purgeTestRoot) { return }
        try {
            if (!$workspaceOwner -or $workspaceOwner.HasExited -or $driver.HasExited -or
                [IO.Path]::GetDirectoryName($work) -ine $env:ProgramFiles -or
                [IO.Path]::GetFileName($work) -cnotmatch '\ARelaxKonOS-Uninstall-[a-f0-9]{32}\z' -or
                !(Test-Path -LiteralPath (Join-Path $work 'RelaxKonOS.Server.exe') -PathType Leaf)) {
                throw 'Missing active coordinator workspace.'
            }
            $global:purgeTestPoint.workspace = [IO.Path]::GetFileName($work)
            if ($junction) {
                $committed = Read-BoundInstallationRecord $DataRoot $InstallRoot $Mode
                if ($DataRoot -ne $global:purgeTestRoot -or !$committed -or $committed.installed -or
                    $committed.installationId -cne $global:purgeTestPoint.id) {
                    throw 'Unexpected detach scope.'
                }
                foreach ($file in @($statePath,(Join-Path $DataRoot 'deployment\appsettings.host.json'))) {
                    try {
                        [IO.File]::Open($file,'Open','Write','ReadWrite').Dispose()
                        throw 'Record was writable during detach.'
                    } catch [IO.IOException] {
                        if (($_.Exception.GetBaseException().HResult -band 65535) -ne 32) { throw }
                    }
                }
                $global:purgeTestPoint.databases = Get-StoppedDigests $global:purgeTestRoot
            }
            if ($snapshot) {
                if ($DataRoot -ne $global:purgeTestRoot -or $Digest -cnotmatch '^[0-9A-F]{64}$') {
                    throw 'Unexpected snapshot scope.'
                }
                # A writable identity here could invalidate the only recovery
                # material before the registry readback completes.
                $keysPath = Join-Path $DataRoot 'deployment\appsettings.host.json'
                try {
                    [IO.File]::Open($keysPath,'Open','Write','ReadWrite').Dispose()
                    throw 'Retained keys were writable during snapshot registration.'
                } catch [IO.IOException] {
                    if (($_.Exception.GetBaseException().HResult -band 65535) -ne 32) { throw }
                }
                $global:purgeTestPoint.databases = Get-StoppedDigests $global:purgeTestRoot
            }
            $global:purgeTestPoint.record = (Get-FileHash -LiteralPath (Join-Path $global:purgeTestRoot 'install-state.json')).Hash
            $bytes = [Text.Encoding]::UTF8.GetBytes(($global:purgeTestPoint | ConvertTo-Json -Compress))
            $stream = [IO.File]::Open($global:purgeTestMarker, 'CreateNew', 'Write', 'None')
            try { $stream.Write($bytes); $stream.Flush($true) } finally { $stream.Dispose() }
            if ($global:purgePauseForLock) {
                [Console]::Out.WriteLine('workspace ' + $global:purgeTestPoint.workspace)
                [Console]::Out.Flush()
                if ([Console]::In.ReadLine() -cne 'locked') { throw 'No lock confirmation.' }
            }
            if ($global:purgeTestPoint.power) { Start-Sleep -Seconds 300 }
        } catch { [Environment]::Exit(77) }
        [Environment]::Exit(76)
    }
    try {
        & $uninstall @options -ExpectedInstallationId $first.installationId -RemoveData -ConfirmRemoveData | Out-Null
        throw 'Expected interruption was not reached.'
    } finally { Remove-PSBreakpoint -Breakpoint $breakpoint }
}
[void][IO.Directory]::CreateDirectory($deployment)
if ((Get-Item -LiteralPath $deployment -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Invalid deployment directory.' }
$busy = Join-Path $deployment 'zz-purge-acceptance.lock'
$handle = [IO.File]::Open($busy, 'CreateNew', 'Write', 'Read')
$seen = [Collections.Generic.List[string]]::new()
try {
    & $uninstall @options -ExpectedInstallationId $first.installationId -RemoveData -ConfirmRemoveData | ForEach-Object {
        if ("$_".StartsWith('uninstall-execution ')) { $seen.Add("$_") }
    }
    throw 'Purge unexpectedly succeeded.'
} catch {
    # The coordinator rethrows a PowerShell error record after emitting its receipt.
    $cause = $_.Exception.GetBaseException()
    if ($cause -isnot [IO.IOException] -or ($cause.HResult -band 65535) -ne 32 -or
        !$cause.Message.Contains($busy)) { throw }
} finally { $handle.Dispose() }

if ($seen.Count -ne 1) { throw 'Missing failure receipt.' }
$failure = $seen[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
if ($failure.succeeded -ne $false -or $failure.completed[-1].targetId -ne 'platform.binaries' -or
    $failure.failed.Count -ne 1 -or $failure.failed[0].targetId -ne 'platform.data' -or
    $failure.notExecuted.Count -ne 0 -or !(Test-Path -LiteralPath $busy) -or
    (Test-Path -LiteralPath (Join-Path $data 'server'))) { throw 'Expected a partial purge with a failed final stage.' }
Assert-Detached
$retained = Get-Content -Raw -LiteralPath $stateFile | ConvertFrom-Json
if ($retained.installed -ne $false -or $retained.installationId -cne $first.installationId) { throw 'Retained record lost.' }
Assert-SameIdentity (Join-Path $deployment 'appsettings.host.json')
Write-Output "PASS partial purge $($failure.planId) failed at $($failure.failed[0].targetId) with sharing violation, retained identity intact"
$next = Install-TestRelease
if ($next.installationId -cne $first.installationId -or $next.version -cne $first.version) { throw 'Reinstall changed the installation.' }
Assert-SameIdentity $settings
Write-Output "PASS reinstalled $($first.installationId) with the same instance, JWT and audit identity, healthy"
$success = & $uninstall @options -ExpectedInstallationId $first.installationId -RemoveData -ConfirmRemoveData |
    Where-Object { "$_".StartsWith('uninstall-execution ') } |
    ForEach-Object { $_.Substring('uninstall-execution '.Length) | ConvertFrom-Json }
Assert-Detached
if ($success.succeeded -ne $true -or $success.planId -ceq $failure.planId -or
    $success.completed.Count -ne 5 -or $success.completed[-1].targetId -cne 'platform.data' -or
    (Test-Path -LiteralPath $data) -or (Test-Path -LiteralPath $components)) { throw 'Retry failed.' }
Write-Output "PASS fresh purge plan $($success.planId) completed all five steps, service registrations and roots absent"
