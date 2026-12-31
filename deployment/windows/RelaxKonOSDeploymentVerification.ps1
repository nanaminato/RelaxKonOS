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

function Assert-WindowsServicePayload([string] $Name, [string] $ExpectedExecutable) {
    if ($Name -notmatch '^[A-Za-z0-9_.-]+$') { throw 'Invalid managed service name.' }
    $service = Get-CimInstance -ClassName Win32_Service -Filter ("Name='" + $Name + "'") -ErrorAction Stop
    if (-not $service -or $service.State -ne 'Running' -or $service.ProcessId -le 0) {
        throw "$Name has no running service process."
    }
    # Require an unambiguous executable token; do not interpret the command line as PowerShell.
    $command = [string]$service.PathName
    $match = [regex]::Match($command, '^\s*"([^"\r\n]+\.exe)"(?:\s|$)|^\s*([^\s"]+\.exe)(?:\s|$)', 'IgnoreCase')
    if (-not $match.Success) { throw "$Name has an ambiguous service executable path. Quote paths containing spaces." }
    $configured = if ($match.Groups[1].Success) { $match.Groups[1].Value } else { $match.Groups[2].Value }
    Assert-DeploymentExecutablePath $configured $ExpectedExecutable "$Name startup configuration"
    if ($Name -eq 'RelaxKonOSProxyExpiry' -and $command -ne ('"' + $ExpectedExecutable + '" proxy-expiry-worker')) {
        throw 'Unexpected proxy expiry command.'
    }
    if ($Name -eq 'RelaxKonOSCertificateRenewal' -and (
            $command -cne ('"' + $ExpectedExecutable + '" certificate-renewal-worker') -or
            $service.StartName -ne 'NT AUTHORITY\LocalService')) {
        throw 'Unexpected certificate renewal command or identity.'
    }
    if ($Name -eq 'RelaxKonOSSubscriptionRefresh' -and (
            $command -cne ('"' + $ExpectedExecutable + '" subscription-refresh-worker') -or
            $service.StartName -ne 'NT AUTHORITY\LocalService')) {
        throw 'Unexpected subscription refresh command or identity.'
    }
    if ($Name -eq 'RelaxKonOSTunnelWatch' -and (
            $command -cne ('"' + $ExpectedExecutable + '" tunnel-watch-worker') -or
            $service.StartName -ne 'NT AUTHORITY\LocalService')) {
        throw 'Unexpected tunnel watch command or identity.'
    }
    $serviceProcessId = [int]$service.ProcessId
    $process = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId=$serviceProcessId" -ErrorAction Stop
    Assert-DeploymentExecutablePath ([string]$process.ExecutablePath) $ExpectedExecutable "$Name running process"
    # Fail closed if SCM changed the process during inspection.
    $confirmed = Get-CimInstance -ClassName Win32_Service -Filter ("Name='" + $Name + "'") -ErrorAction Stop
    if ($confirmed.StartName -ne $service.StartName -or $confirmed.State -ne 'Running' -or $confirmed.ProcessId -ne $serviceProcessId -or $confirmed.PathName -ne $service.PathName) {
        throw "$Name changed during deployment verification; retry after the service has settled."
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

function Assert-WindowsDeploymentPayload([string] $VersionRoot, [string] $Mode, [string] $DataRoot, [bool] $GuardianEnabled) {
    $server = Join-Path $VersionRoot 'server\RelaxKonOS.Server.exe'
    if ($Mode -eq 'windowsUser') {
        Assert-WindowsPersonalPayload $DataRoot $server
        return
    }
    if ($Mode -ne 'windowsSystem') { throw 'Unsupported Windows deployment mode.' }
    Assert-WindowsServicePayload 'RelaxKonOSServer' $server
    Assert-WindowsServicePayload 'RelaxKonOSProxyExpiry' $server
    Assert-WindowsServicePayload 'RelaxKonOSCertificateRenewal' $server
    Assert-WindowsServicePayload 'RelaxKonOSSubscriptionRefresh' $server
    Assert-WindowsServicePayload 'RelaxKonOSTunnelWatch' $server
    Assert-WindowsServicePayload 'RelaxKonOSPrivilegedHelper' (Join-Path $VersionRoot 'privileged-helper\RelaxKonOS.PrivilegedHelper.exe')
    if ($GuardianEnabled) {
        $install = Split-Path -Parent (Split-Path -Parent $VersionRoot)
        Assert-WindowsServicePayload 'RelaxKonOSGuardian' (Get-GuardianProgramPath $install (Split-Path -Leaf $VersionRoot))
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
    Assert-WindowsServicePayload 'RelaxKonOSGuardian' $exe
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
