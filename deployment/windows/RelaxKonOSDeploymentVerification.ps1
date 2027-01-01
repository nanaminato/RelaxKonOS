# Read-only deployment checks shared by the elevated service installers and bootstrap.
function Assert-DeploymentExecutablePath([string] $Actual, [string] $Expected, [string] $Subject) {
    foreach ($path in @($Actual, $Expected)) {
        if ([string]::IsNullOrWhiteSpace($path) -or $path -notmatch '^(?:[A-Za-z]:[\\/]|\\\\)') {
            throw "$Subject executable path is unavailable or is not absolute."
        }
    }
    if (-not [string]::Equals([IO.Path]::GetFullPath($Actual), [IO.Path]::GetFullPath($Expected), [StringComparison]::OrdinalIgnoreCase)) {
        throw "$Subject is using an unexpected executable: $Actual; expected: $Expected. Check the service startup configuration and running release."
    }
}

function Get-WindowsServicePolicies([string] $VersionRoot, [string] $DataRoot, [string] $ListenUrl) {
    $server = Join-Path $VersionRoot 'server\RelaxKonOS.Server.exe'
    $install = Split-Path -Parent (Split-Path -Parent $VersionRoot)
    $guardian = Get-GuardianProgramPath $install (Split-Path -Leaf $VersionRoot)
    $helper = Join-Path $VersionRoot 'privileged-helper\RelaxKonOS.PrivilegedHelper.exe'
    $guardianConfig = Join-Path $DataRoot 'guardian\guardian.json'
    $helperConfig = Join-Path $DataRoot 'privileged-helper\helper.json'
    $uri = [Uri]$ListenUrl
    if (!$uri.IsAbsoluteUri -or $uri.Scheme -notin 'http','https') { throw 'Invalid service URL.' }
    $policies = @{
        RelaxKonOSServer = @{ Executable=$server; Account='LocalService'; Command=('"'+$server+'" --urls "'+$uri.AbsoluteUri.TrimEnd('/')+'"') }
        RelaxKonOSGuardian = @{ Executable=$guardian; Account='LocalSystem'; Command=('"'+$guardian+'" --config "'+$guardianConfig+'"') }
        RelaxKonOSPrivilegedHelper = @{ Executable=$helper; Account='LocalSystem'; Command=('"'+$helper+'" --windows-service --config "'+$helperConfig+'"') }
    }
    $workers = @{
        RelaxKonOSProxyExpiry = 'proxy-expiry-worker'
        RelaxKonOSCertificateRenewal = 'certificate-renewal-worker'
        RelaxKonOSSubscriptionRefresh = 'subscription-refresh-worker'
        RelaxKonOSTunnelWatch = 'tunnel-watch-worker'
    }
    foreach ($name in $workers.Keys) {
        $policies[$name] = @{ Executable=$server; Account='LocalService'; Command=('"'+$server+'" '+$workers[$name]) }
    }
    return $policies
}

function Assert-WindowsServiceBinding($Service, [string] $ExpectedExecutable,
        [ValidateSet('LocalService','LocalSystem')][string] $Account, [string] $ExpectedCommand) {
    $expectedName = if ($Account -eq 'LocalSystem') { 'LocalSystem' } else { 'NT AUTHORITY\LocalService' }
    $expectedSid = if ($Account -eq 'LocalSystem') { 'S-1-5-18' } else { 'S-1-5-19' }
    if (@($Service).Count -ne 1 -or !$Account -or !$ExpectedCommand -or
        $Service.StartName -ne $expectedName -or $Service.PathName -cne $ExpectedCommand) {
        throw 'Unexpected service account or command.'
    }
    if ($Service.State -eq 'Stopped' -and $Service.ProcessId -eq 0) { return }
    if ($Service.State -ne 'Running' -or $Service.ProcessId -le 0) { throw 'Unstable service process.' }
    $serviceProcessId = [int]$Service.ProcessId
    $process = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId=$serviceProcessId" -ErrorAction Stop
    if (@($process).Count -ne 1 -or $process.CommandLine -cne $ExpectedCommand) {
        throw 'Running service configuration mismatch.'
    }
    Assert-DeploymentExecutablePath ([string]$process.ExecutablePath) $ExpectedExecutable 'Running service'
    $owner = Invoke-CimMethod -InputObject $process -MethodName GetOwnerSid -ErrorAction Stop
    if ($null -eq $owner.ReturnValue -or $owner.ReturnValue -ne 0 -or $owner.Sid -ne $expectedSid) {
        throw 'Running service identity mismatch.'
    }
}

function Assert-WindowsServicePayload([string] $Name, [string] $ExpectedExecutable,
        [bool] $Automatic, [string] $Account, [string] $ExpectedCommand) {
    if (!$PSBoundParameters.ContainsKey('Automatic') -or $Name -notmatch '^[A-Za-z0-9_.-]+$') {
        throw 'Invalid managed service policy.'
    }
    $expectedMode = if ($Automatic) { 'Auto' } else { 'Manual' }
    $service = Get-CimInstance -ClassName Win32_Service -Filter ("Name='" + $Name + "'") -ErrorAction Stop
    if (@($service).Count -ne 1 -or $service.State -ne 'Running' -or $service.StartMode -ne $expectedMode) {
        throw "$Name is not running with the requested startup mode."
    }
    Assert-WindowsServiceBinding $service $ExpectedExecutable $Account $ExpectedCommand
    $confirmed = Get-CimInstance -ClassName Win32_Service -Filter ("Name='" + $Name + "'") -ErrorAction Stop
    if (@($confirmed).Count -ne 1 -or $confirmed.StartMode -ne $expectedMode -or
        $confirmed.StartName -ne $service.StartName -or $confirmed.State -ne 'Running' -or
        $confirmed.ProcessId -ne $service.ProcessId -or $confirmed.PathName -cne $ExpectedCommand) {
        throw "$Name changed during deployment verification."
    }
}

function Assert-WindowsPersonalPayload([string] $DataRoot, [string] $ExpectedExecutable) {
    $runtime = Get-Content -LiteralPath (Join-Path $DataRoot 'runtime.json') -Raw -Encoding UTF8 -ErrorAction Stop | ConvertFrom-Json
    $runtimeProcessId = 0
    if (-not [int]::TryParse([string]$runtime.pid, [ref]$runtimeProcessId) -or $runtimeProcessId -le 0) { throw 'Invalid personal runtime process id.' }
    Assert-DeploymentExecutablePath ([string]$runtime.executable) $ExpectedExecutable 'Personal runtime record'
    $process = Get-Process -Id $runtimeProcessId -ErrorAction Stop
    Assert-DeploymentExecutablePath ([string]$process.Path) $ExpectedExecutable 'Personal Server process'
    # PowerShell 7 converts ISO JSON timestamps to DateTime; Windows PowerShell 5.1 keeps strings.
    $recordedStart = if ($runtime.startedAtUtc -is [datetime]) { $runtime.startedAtUtc.ToUniversalTime().ToString('O') } else { [string]$runtime.startedAtUtc }
    if ($process.StartTime.ToUniversalTime().ToString('O') -ne $recordedStart) {
        throw 'Personal Server process identity changed; the runtime record is stale.'
    }
}

function Assert-WindowsDeploymentPayload([string] $VersionRoot, [string] $Mode, [string] $DataRoot, [bool] $GuardianEnabled, [bool] $AutoStart, [string] $ListenUrl) {
    if (!$PSBoundParameters.ContainsKey('AutoStart')) { throw 'Missing deployment startup policy.' }
    $server = Join-Path $VersionRoot 'server\RelaxKonOS.Server.exe'
    if ($Mode -eq 'windowsUser') {
        Assert-WindowsPersonalPayload $DataRoot $server
        return
    }
    if ($Mode -ne 'windowsSystem') { throw 'Unsupported Windows deployment mode.' }
    $policies = Get-WindowsServicePolicies $VersionRoot $DataRoot $ListenUrl
    foreach ($name in $policies.Keys) {
        if ($name -eq 'RelaxKonOSGuardian' -and !$GuardianEnabled) { continue }
        $policy = $policies[$name]
        $automatic = $AutoStart -or $name -eq 'RelaxKonOSPrivilegedHelper'
        Assert-WindowsServicePayload $name $policy.Executable $automatic $policy.Account $policy.Command
    }
}

function Get-GuardianProgramPath([string] $Root, [string] $Version) {
    if ($Version -cnotmatch '\A[0-9A-Za-z][0-9A-Za-z._-]{0,63}\z' -or $Version.EndsWith('.') -or
        $Version -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)') { throw 'Invalid Guardian version.' }
    return Join-Path $Root "guardian-service\$Version\RelaxKonOS.Guardian.Agent.exe"
}

function Assert-GuardianPrivateItem([string] $Path) {
    if ([IO.File]::GetAttributes($Path) -band [IO.FileAttributes]::ReparsePoint) { throw 'Guardian path is a link.' }
    $acl = Get-Acl -LiteralPath $Path -ErrorAction Stop
    $trusted = @('S-1-5-18','S-1-5-32-544')
    if ($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin $trusted) {
        throw 'Untrusted Guardian owner.'
    }
    foreach ($rule in $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
        if ($rule.AccessControlType -eq 'Allow' -and $rule.IdentityReference.Value -notin $trusted) {
            throw 'Untrusted Guardian access.'
        }
    }
}

function Assert-GuardianProgram([string] $Source, [string] $Program) {
    Assert-GuardianPrivateItem (Split-Path -Parent $Program)
    Assert-GuardianPrivateItem $Program
    if ([IO.File]::GetAttributes($Source) -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe Guardian source.' }
    $files = [IO.Directory]::GetFileSystemEntries($Source)
    if ($files.Length -ne [IO.Directory]::GetFileSystemEntries($Program).Length -or
        -not [IO.File]::Exists((Join-Path $Source 'RelaxKonOS.Guardian.Agent.exe'))) {
        throw 'Incomplete Guardian program.'
    }
    foreach ($file in $files) {
        $copy = Join-Path $Program ([IO.Path]::GetFileName($file))
        if ([IO.File]::GetAttributes($file) -band ([IO.FileAttributes]::Directory -bor [IO.FileAttributes]::ReparsePoint)) {
            throw 'Expected a flat Guardian publish directory.'
        }
        Assert-GuardianPrivateItem $copy
        if (-not [IO.File]::Exists($copy) -or
            (Get-FileHash -LiteralPath $file -Algorithm SHA256 -ErrorAction Stop).Hash -cne
            (Get-FileHash -LiteralPath $copy -Algorithm SHA256 -ErrorAction Stop).Hash) {
            throw 'Guardian published file mismatch.'
        }
    }
}

function Disable-GuardianServerMonitor([string] $Directory, [int] $WaitMilliseconds = 75000) {
    $item = Get-Item -LiteralPath $Directory -Force -ErrorAction Stop
    if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Guardian directory must be a local directory, not a junction.'
    }
    $binding = Join-Path $Directory 'server-monitor.enabled'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        try {
            [IO.File]::Delete($binding)
            return
        } catch [IO.IOException] {
            # The Agent pins this file until any in-flight SCM restart has completed.
            if (($_.Exception.GetBaseException().HResult -band 0xffff) -ne 32 -or $clock.ElapsedMilliseconds -ge $WaitMilliseconds) {
                throw 'Cannot suspend the Guardian Server monitor.'
            }
            Start-Sleep -Milliseconds 100
        }
    }
}

function Get-GuardianHandoff([string] $Root, [string] $Data, [string] $Version, [string] $Url,
                            [switch] $Reattach, [switch] $CheckHost) {
    $exe = Get-GuardianProgramPath $Root $Version
    $dir = Join-Path $Data 'guardian'
    $config = Join-Path $dir 'guardian.json'
    $record = Join-Path $dir 'handoff.json'
    foreach ($path in @($Root,$Data)) {
        if ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked Guardian root.' }
    }
    Assert-GuardianPrivateItem $dir
    Assert-GuardianPrivateItem $config
    $active = Join-Path $Root "versions\$Version"
    Assert-GuardianProgram (Join-Path $active 'guardian') (Split-Path -Parent $exe)
    $registration = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'" -ErrorAction Stop
    if (-not $registration -or $registration.StartName -ne 'LocalSystem' -or $registration.StartMode -ne 'Auto' -or
        $registration.PathName -ne ('"' + $exe + '" --config "' + $config + '"')) {
        throw 'Independent Guardian registration mismatch.'
    }
    Assert-WindowsServicePayload 'RelaxKonOSGuardian' $exe $true LocalSystem $registration.PathName
    $running = Get-CimInstance Win32_Process -Filter ("ProcessId=" + [int]$registration.ProcessId) -ErrorAction Stop
    if ($running.CommandLine -ne $registration.PathName -or $running.ExecutablePath -ne $exe) {
        throw 'Running Guardian configuration mismatch.'
    }
    $settings = [IO.File]::ReadAllText($config) | ConvertFrom-Json -ErrorAction Stop
    $monitor = $settings.protectedServerMonitor
    $sid = [regex]::Match(((& sc.exe showsid RelaxKonOSServer) -join " "), 'S-1-5-80-(?:[0-9]+-){4}[0-9]+').Value
    if ($LASTEXITCODE -ne 0 -or -not $sid -or $monitor.serverServiceSid -cne $sid -or
        $monitor.serviceName -cne 'RelaxKonOSServer' -or $Url -notmatch '^https?://127\.0\.0\.1:[0-9]{1,5}/healthz$' -or
        $monitor.healthUrl -cne $Url -or $settings.dataDirectory -ne $dir -or $settings.mode -or
        $settings.pipeName -cne 'relaxkonos-guardian' -or $settings.sharedSecret -cnotmatch '\A[A-Za-z0-9+/]{64}\z') {
        throw 'Independent Guardian settings mismatch.'
    }
    $digest = (Get-FileHash -LiteralPath $config -Algorithm SHA256 -ErrorAction Stop).Hash
    if ($Reattach -or (Test-Path -LiteralPath $record -ErrorAction Stop)) {
        Assert-GuardianPrivateItem $record
        $saved = [IO.File]::ReadAllText($record) | ConvertFrom-Json -ErrorAction Stop
        if ($saved.version -cne $Version -or $saved.installRoot -ne $Root -or $saved.dataRoot -ne $Data -or
            $saved.configHash -cne $digest) { throw 'Guardian handoff record mismatch.' }
    }
    if ($CheckHost) {
        $hostPath = Join-Path $active 'server\appsettings.host.json'
        $selected = ([IO.File]::ReadAllText($hostPath) | ConvertFrom-Json -ErrorAction Stop).GuardianAgent
        if ($selected.Enabled -isnot [bool] -or -not $selected.Enabled -or $selected.PipeName -cne $settings.pipeName -or
            $selected.SharedSecret -cne $settings.sharedSecret) { throw 'Guardian host selection mismatch.' }
        & (Join-Path $active 'server\RelaxKonOS.Server.exe') guardian-health --host-config $hostPath | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Guardian authentication failed.' }
    }
    $confirmed = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'" -ErrorAction Stop
    if ($confirmed.ProcessId -ne $registration.ProcessId -or $confirmed.State -ne 'Running' -or
        $confirmed.PathName -ne $registration.PathName) { throw 'Guardian changed during handoff.' }
    return [pscustomobject]@{ ProcessId = $registration.ProcessId; ConfigHash = $digest }
}
