[CmdletBinding(SupportsShouldProcess)]
param(
    [bool] $AutoStart = $true,
    [bool] $GuardianEnabled = $true,
    [string] $InstallRoot = (Join-Path $env:ProgramFiles 'RelaxKonOS'),
    [string] $ServerExecutable,
    [string] $GuardianExecutable,
    [Parameter(Mandatory)][string] $GuardianVersion,
    [string] $PrivilegedHelperExecutable,
    [int] $ServerPort = 5000,
    [string] $ServerListenUrl,
    [string] $DataRoot = (Join-Path $env:ProgramData 'RelaxKonOS'),
    [ValidateSet('none', 'custom', 'self-signed')]
    [string] $CertificateMode = 'none',
    [string] $CertificatePath,
    [string] $CertificatePassword,
    [string] $SelfSignedIdentities,
    [string] $ServerServiceName = 'RelaxKonOSServer',
    [string] $GuardianServiceName = 'RelaxKonOSGuardian',
    [string] $PrivilegedHelperServiceName = 'RelaxKonOSPrivilegedHelper',
    [ValidateSet('restricted', 'full', 'whitelist')]
    [string] $FileAccess = 'restricted',
    [string] $FileRootsFile,
    # This remains opt-in until Windows LocalSystem/S4U acceptance has passed on the target host.
    # It drives both sides of the same capability gate: the Helper's user-execution pipe and the
    # Server's choice of backend.
    [switch] $EnableWindowsUserExecution
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RelaxKonOSDeploymentVerification.ps1')

if (-not ([Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this signed deployment script from an elevated Administrator session.'
}

$InstallRoot = [IO.Path]::GetFullPath($InstallRoot)
$ServerExecutable = if ([string]::IsNullOrWhiteSpace($ServerExecutable)) { Join-Path $InstallRoot 'server\RelaxKonOS.Server.exe' } else { $ServerExecutable }
$GuardianExecutable = if ([string]::IsNullOrWhiteSpace($GuardianExecutable)) { Join-Path $InstallRoot 'guardian\RelaxKonOS.Guardian.Agent.exe' } else { $GuardianExecutable }
$PrivilegedHelperExecutable = if ([string]::IsNullOrWhiteSpace($PrivilegedHelperExecutable)) { Join-Path $InstallRoot 'privileged-helper\RelaxKonOS.PrivilegedHelper.exe' } else { $PrivilegedHelperExecutable }
$ServerExecutable = [IO.Path]::GetFullPath($ServerExecutable)
$GuardianExecutable = [IO.Path]::GetFullPath($GuardianExecutable)
$PrivilegedHelperExecutable = [IO.Path]::GetFullPath($PrivilegedHelperExecutable)
if (-not (Test-Path -LiteralPath $ServerExecutable -PathType Leaf) -or ($GuardianEnabled -and -not (Test-Path -LiteralPath $GuardianExecutable -PathType Leaf)) -or -not (Test-Path -LiteralPath $PrivilegedHelperExecutable -PathType Leaf)) {
    throw 'ServerExecutable, GuardianExecutable, and PrivilegedHelperExecutable must all exist.'
}
if ($ServerPort -lt 1 -or $ServerPort -gt 65535) { throw 'ServerPort must be between 1 and 65535.' }
if ([string]::IsNullOrWhiteSpace($ServerListenUrl)) { $ServerListenUrl = "http://127.0.0.1:$ServerPort" }
try { $serverListenUri = [Uri]$ServerListenUrl } catch { throw 'ServerListenUrl must be an absolute HTTP or HTTPS URL.' }
if (-not $serverListenUri.IsAbsoluteUri -or $serverListenUri.Scheme -notin @('http', 'https') -or $serverListenUri.Port -ne $ServerPort) {
    throw 'ServerListenUrl must be an absolute HTTP or HTTPS URL using ServerPort.'
}
if ($CertificateMode -eq 'custom' -and ([string]::IsNullOrWhiteSpace($CertificatePath) -or -not (Test-Path -LiteralPath $CertificatePath -PathType Leaf))) {
    throw '-CertificateMode custom requires an existing -CertificatePath PFX file.'
}
if ($CertificateMode -ne 'custom' -and (-not [string]::IsNullOrWhiteSpace($CertificatePath) -or -not [string]::IsNullOrWhiteSpace($CertificatePassword))) {
    throw '-CertificatePath and -CertificatePassword are valid only with -CertificateMode custom.'
}
if (($CertificateMode -eq 'none' -and $serverListenUri.Scheme -ne 'http') -or ($CertificateMode -ne 'none' -and $serverListenUri.Scheme -ne 'https')) {
    throw 'Certificate mode and ServerListenUrl scheme must agree: none uses HTTP; custom and self-signed use HTTPS.'
}
$DataRoot = [IO.Path]::GetFullPath($DataRoot)

. (Join-Path $PSScriptRoot 'RelaxKonOSDatabaseRecovery.ps1')
$serverHostConfig = Join-Path (Split-Path -Parent $ServerExecutable) 'appsettings.host.json'
$existingServerSettings = Read-ServerIdentity $DataRoot $serverHostConfig $InstallRoot 'windowsSystem'

$renewalName = 'RelaxKonOSCertificateRenewal'
$renewalCommand = '"' + $ServerExecutable + '" certificate-renewal-worker'
$subscriptionName = 'RelaxKonOSSubscriptionRefresh'
$subscriptionCommand = '"' + $ServerExecutable + '" subscription-refresh-worker'
$tunnelWatchName = 'RelaxKonOSTunnelWatch'
$tunnelWatchCommand = '"' + $ServerExecutable + '" tunnel-watch-worker'
$runtimeFile = Join-Path (Split-Path -Parent $ServerExecutable) 'RelaxKonOS.Server.runtimeconfig.json'
$runtime = Get-Content -LiteralPath $runtimeFile -Raw -ErrorAction Stop | ConvertFrom-Json
$support = $runtime.runtimeOptions.configProperties.'RelaxKonOS.CertificateRenewalService'
if ($support -isnot [bool] -or -not $support) {
    throw 'Payload does not support certificate renewal services.'
}
$support = $runtime.runtimeOptions.configProperties.'RelaxKonOS.SubscriptionRefreshService'
if ($support -isnot [bool] -or -not $support) {
    throw 'Payload does not support subscription refresh services.'
}
$support = $runtime.runtimeOptions.configProperties.'RelaxKonOS.InboundRecoveryPolicy'
if ($support -isnot [bool] -or -not $support) {
    throw 'Server payload cannot enforce the shared inbound recovery policy.'
}
$support = $runtime.runtimeOptions.configProperties.'RelaxKonOS.TunnelWatchService'
if ($support -isnot [bool] -or -not $support) {
    throw 'Payload does not support tunnel watch services.'
}
$support = $runtime.runtimeOptions.configProperties.'RelaxKonOS.DockerServiceAndApiWatch'
if ($support -isnot [bool] -or -not $support) {
    throw 'Server payload lacks Docker service and API monitoring support.'
}
$support = $runtime.runtimeOptions.configProperties.'RelaxKonOS.GuardianHeartbeat'
if ($support -isnot [bool] -or -not $support) {
    throw 'Server payload lacks Guardian heartbeat support.'
}
if ($GuardianEnabled) {
    $agentFile = Join-Path (Split-Path -Parent $GuardianExecutable) 'RelaxKonOS.Guardian.Agent.runtimeconfig.json'
    $agentRuntime = Get-Content -LiteralPath $agentFile -Raw -Encoding UTF8 -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
    $support = $agentRuntime.runtimeOptions.configProperties.'RelaxKonOS.GuardianHeartbeat'
    if ($support -isnot [bool] -or -not $support) {
        throw 'Guardian payload lacks heartbeat support.'
    }
}
$previousWorker = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSCertificateRenewal'" -ErrorAction Stop
if ($previousWorker) {
    $prefix = [regex]::Escape($InstallRoot.TrimEnd('\') + '\versions\')
    if ($previousWorker.StartName -ne 'NT AUTHORITY\LocalService' -or
        $previousWorker.PathName -notmatch ('^"' + $prefix + '[A-Za-z0-9][A-Za-z0-9._-]{0,63}\\server\\RelaxKonOS\.Server\.exe" certificate-renewal-worker$')) {
        throw 'Certificate renewal service ownership mismatch.'
    }
    if ($previousWorker.State -ne 'Stopped') { Stop-Service -Name $renewalName -ErrorAction Stop }
}
$previousWorker = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSSubscriptionRefresh'" -ErrorAction Stop
if ($previousWorker) {
    $prefix = [regex]::Escape($InstallRoot.TrimEnd('\') + '\versions\')
    if ($previousWorker.StartName -ne 'NT AUTHORITY\LocalService' -or
        $previousWorker.PathName -notmatch ('^"' + $prefix + '[A-Za-z0-9][A-Za-z0-9._-]{0,63}\\server\\RelaxKonOS\.Server\.exe" subscription-refresh-worker$')) {
        throw 'Subscription refresh service ownership mismatch.'
    }
    if ($previousWorker.State -ne 'Stopped') { Stop-Service -Name $subscriptionName -ErrorAction Stop }
}
$previousWorker = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSTunnelWatch'" -ErrorAction Stop
if ($previousWorker) {
    $prefix = [regex]::Escape($InstallRoot.TrimEnd('\') + '\versions\')
    if ($previousWorker.StartName -ne 'NT AUTHORITY\LocalService' -or
        $previousWorker.PathName -notmatch ('^"' + $prefix + '[A-Za-z0-9][A-Za-z0-9._-]{0,63}\\server\\RelaxKonOS\.Server\.exe" tunnel-watch-worker$')) {
        throw 'Tunnel watch service ownership mismatch.'
    }
    if ($previousWorker.State -ne 'Stopped') { Stop-Service -Name $tunnelWatchName -ErrorAction Stop }
}

function New-ComposeDirectoryAcl([string] $ServiceSid) {
    if ($ServiceSid -cnotmatch '\AS-1-5-80-(?:[0-9]+-){4}[0-9]+\z') { throw 'Invalid Compose service SID.' }
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetAccessRuleProtection($true, $false)
    $acl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
    foreach ($principal in @('S-1-5-18', 'S-1-5-32-544', $ServiceSid)) {
        $rights = if ($principal -eq $ServiceSid) { 'Modify' } else { 'FullControl' }
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            [Security.Principal.SecurityIdentifier]::new($principal), $rights, 'ContainerInherit, ObjectInherit', 'None', 'Allow'))
    }
    return $acl
}

function New-OfflineWorkerSettings([string] $Data, $HostSettings) {
    $settings = [ordered]@{
        Server = @{ Mode = 'system' }
        PrivilegedHelper = @{ UserExecutionBackend = 'disabled' }
        Storage = @{ Provider = 'sqlite'; DatabasePath = (Join-Path $Data 'relaxkonos.db') }
        Certificate = @{
            StorageRoot = (Join-Path $Data 'managed-certificates')
            DirectoryUrl = 'https://acme-v02.api.letsencrypt.org/directory'
        }
    }
    # Both owners must renew against the same CA, including after a version switch.
    $policy = $HostSettings.Certificate
    if ($null -ne $policy) {
        if ($policy -isnot [pscustomobject]) { throw 'Invalid certificate policy.' }
        if ($policy.PSObject.Properties['DirectoryUrl']) {
            $url = $policy.DirectoryUrl
            $uri = $null
            if ($url -isnot [string] -or -not [Uri]::TryCreate($url, [UriKind]::Absolute, [ref]$uri) -or
                $uri.Scheme -ne 'https' -or $uri.UserInfo -or $uri.Query -or $uri.Fragment -or
                -not $uri.IsWellFormedOriginalString()) { throw 'Invalid ACME directory URL.' }
            $settings.Certificate.DirectoryUrl = $url
        }
        if ($policy.PSObject.Properties['DirectoryRootDer']) {
            $encoded = $policy.DirectoryRootDer
            if ($encoded -isnot [string] -or $encoded.Length -gt 32768) { throw 'Invalid ACME trust anchor.' }
            $bytes = [Convert]::FromBase64String($encoded)
            if ([Security.Cryptography.X509Certificates.X509Certificate2]::GetCertContentType($bytes) -ne 'Cert') {
                throw 'Expected a public ACME CA certificate.'
            }
            $anchor = [Security.Cryptography.X509Certificates.X509Certificate2]::new($bytes)
            try {
                if (-not $anchor.Extensions['2.5.29.19'].CertificateAuthority -or
                    [Convert]::ToBase64String($anchor.RawData) -cne $encoded) { throw 'Invalid ACME CA certificate.' }
                $settings.Certificate.DirectoryRootDer = $encoded
            } finally { $anchor.Dispose() }
        }
        foreach ($key in @('RenewalFallbackDays','RenewalRetryMaxAttempts','RenewalRetryBaseDelayMinutes','VersionRetentionCount')) {
            if ($policy.PSObject.Properties[$key]) {
                $number = $policy.$key
                if (($number -isnot [int] -and $number -isnot [long]) -or $number -lt 1 -or $number -gt [int]::MaxValue) {
                    throw 'Invalid certificate renewal setting.'
                }
                $settings.Certificate[$key] = $number
            }
        }
        if ($policy.PSObject.Properties['ChallengeRoot']) {
            $path = $policy.ChallengeRoot
            if ($path -isnot [string] -or $path -notmatch '^[A-Za-z]:\\' -or
                [IO.Path]::GetFullPath($path) -ne $path) { throw 'Invalid challenge directory.' }
            $settings.Certificate.ChallengeRoot = $path
        }
    }
    if ($HostSettings -and $HostSettings.ModuleManagement) {
        $settings.ModuleManagement = @{}
        foreach ($key in @('Authority', 'Mode')) {
            if ($HostSettings.ModuleManagement.$key) { $settings.ModuleManagement[$key] = $HostSettings.ModuleManagement.$key }
        }
    }
    if ($HostSettings -and $HostSettings.Modules) {
        $settings.Modules = @{}
        foreach ($module in $HostSettings.Modules.PSObject.Properties) {
            if ($module.Name -notmatch '^[A-Za-z0-9._-]+$' -or $module.Value.Enabled -isnot [bool]) {
                throw 'Cannot determine offline module selection.'
            }
            $settings.Modules[$module.Name] = @{ Enabled = $module.Value.Enabled }
        }
    }
    return $settings
}

function Fill-CryptographicRandomBytes([byte[]] $Bytes) {
    $generator = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $generator.GetBytes($Bytes) }
    finally { $generator.Dispose() }
}

function Publish-GuardianProgram([string] $Root, [string] $Version, [string] $Source, $PrivateAcl) {
    $exe = Get-GuardianProgramPath $Root $Version
    $directory = Split-Path -Parent $exe
    $parent = Split-Path -Parent $directory
    if ([IO.File]::GetAttributes($Root) -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe install root.' }
    if (-not [IO.Directory]::Exists($parent)) {
        $created = New-Item -ItemType Directory -Path $parent -ErrorAction Stop
        Set-Acl -LiteralPath $created.FullName -AclObject $PrivateAcl -ErrorAction Stop
    }
    Assert-GuardianPrivateItem $parent
    if (-not [IO.Directory]::Exists($directory)) {
        $stage = Join-Path $parent ('.publish-' + [guid]::NewGuid().ToString('N'))
        [IO.Directory]::CreateDirectory($stage) | Out-Null
        try {
            if ([IO.File]::GetAttributes($Source) -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe Guardian source.' }
            foreach ($file in [IO.Directory]::GetFileSystemEntries($Source)) {
                if ([IO.File]::GetAttributes($file) -band ([IO.FileAttributes]::Directory -bor [IO.FileAttributes]::ReparsePoint)) {
                    throw 'Expected a flat Guardian publish directory.'
                }
                [IO.File]::Copy($file, (Join-Path $stage ([IO.Path]::GetFileName($file))))
            }
            Assert-GuardianProgram $Source $stage
            [IO.Directory]::Move($stage, $directory)
        } finally {
            if ([IO.Directory]::Exists($stage)) {
                foreach ($file in [IO.Directory]::GetFiles($stage)) { [IO.File]::Delete($file) }
                [IO.Directory]::Delete($stage, $false)
            }
        }
    } else {
        Assert-GuardianProgram $Source $directory
    }
    return $exe
}

function Enable-GuardianServerMonitor([string] $Directory, [string] $ServiceName, [string] $HealthUrl) {
    if ($ServiceName -notmatch '^[A-Za-z0-9_.-]{1,256}$' -or
        $HealthUrl -notmatch '^https?://127\.0\.0\.1:[0-9]{1,5}/healthz$' -or ([uri]$HealthUrl).Port -lt 1) {
        throw 'Invalid Guardian monitor target.'
    }
    $file = Join-Path $Directory 'server-monitor.enabled'
    $staged = Join-Path $Directory ('server-monitor.' + [guid]::NewGuid().ToString('N') + '.tmp')
    $bytes = [Text.Encoding]::UTF8.GetBytes("$ServiceName`n$HealthUrl`n")
    $stream = [IO.File]::Open($staged, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        try { $stream.Write($bytes, 0, $bytes.Length); $stream.Flush($true) }
        finally { $stream.Dispose() }
        [IO.File]::Move($staged, $file)
    } finally {
        if ([IO.File]::Exists($staged)) { [IO.File]::Delete($staged) }
    }
}

. (Join-Path $PSScriptRoot 'RelaxKonOSFileRoots.ps1')

function Get-FullLocalFileRoots {
    $roots = @([IO.DriveInfo]::GetDrives() |
        Where-Object {
            $_.IsReady -and ($_.DriveType -eq [IO.DriveType]::Fixed -or $_.DriveType -eq [IO.DriveType]::Removable -or $_.DriveType -eq [IO.DriveType]::Ram)
        } |
        ForEach-Object { $_.RootDirectory.FullName } |
        Select-Object -Unique)
    if ($roots.Count -eq 0) { throw 'No ready local file-system volume was found for -FileAccess full.' }
    return $roots
}

if ($FileAccess -eq 'whitelist') {
    $fileAllowedRoots = @(Get-WhitelistedFileRoots $FileRootsFile)
} elseif (-not [string]::IsNullOrWhiteSpace($FileRootsFile)) {
    throw '-FileRootsFile is valid only with -FileAccess whitelist.'
} elseif ($FileAccess -eq 'full') {
    # Explicit opt-in: permits all paths on the local volumes present during installation.
    # UNC paths are deliberately excluded because they have separate credentials and trust boundaries.
    $fileAllowedRoots = @(Get-FullLocalFileRoots)
    Write-Warning "Full file access is enabled for local volume roots: $($fileAllowedRoots -join ', ')"
} else {
    $fileAllowedRoots = @($DataRoot)
}

$guardianData = Join-Path $DataRoot 'guardian'
$composeData = Join-Path $DataRoot 'docker-compose'
$serverData = Join-Path $DataRoot 'server'
$certificateData = Join-Path $serverData 'certificates'
$managedCertificateData = Join-Path $serverData 'managed-certificates'
$proxyData = Join-Path $env:ProgramData 'RelaxKonOS\Proxy'
$observabilityLogData = Join-Path $DataRoot 'logs\runtime'
$guardianConfig = Join-Path $guardianData 'guardian.json'
$handoffFile = Join-Path $guardianData 'handoff.json'
$reattach = Test-Path -LiteralPath $handoffFile -ErrorAction Stop
$healthUrl = $serverListenUri.Scheme + "://127.0.0.1:$ServerPort/healthz"
if ($reattach) {
    if (-not $GuardianEnabled -or -not $AutoStart -or $GuardianServiceName -cne 'RelaxKonOSGuardian' -or
        $ServerServiceName -cne 'RelaxKonOSServer') { throw 'Cannot replace a retained Guardian.' }
    $retainedAgent = Get-GuardianHandoff $InstallRoot $DataRoot $GuardianVersion $healthUrl -Reattach
}
$privilegedData = Join-Path $DataRoot 'privileged-helper'
$privilegedConfig = Join-Path $privilegedData 'helper.json'
New-Item -ItemType Directory -Force -Path $guardianData | Out-Null
if ((Get-Item -LiteralPath $guardianData -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw 'Unsafe Guardian directory.'
}
# Protect the directory before publishing any configuration, including the IPC secret.
$guardianAcl = [Security.AccessControl.DirectorySecurity]::new()
$guardianAcl.SetAccessRuleProtection($true, $false)
foreach ($principal in @('S-1-5-18', 'S-1-5-32-544')) {
    $guardianAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        [Security.Principal.SecurityIdentifier]::new($principal), 'FullControl', 'ContainerInherit, ObjectInherit', 'None', 'Allow'))
}
$guardianAcl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
Set-Acl -LiteralPath $guardianData -AclObject $guardianAcl -ErrorAction Stop
if ($GuardianEnabled) {
    $GuardianExecutable = Publish-GuardianProgram $InstallRoot $GuardianVersion (Split-Path -Parent $GuardianExecutable) $guardianAcl
}
Disable-GuardianServerMonitor $guardianData
foreach ($directory in @($DataRoot, $composeData)) {
    try { $attributes = [IO.File]::GetAttributes($directory) }
    catch [IO.FileNotFoundException] {
        if ($directory -eq $DataRoot) { throw }
        New-Item -ItemType Directory -Path $composeData -ErrorAction Stop | Out-Null
        $attributes = [IO.File]::GetAttributes($directory)
    }
    if (($attributes -band [IO.FileAttributes]::ReparsePoint) -or -not ($attributes -band [IO.FileAttributes]::Directory)) {
        throw 'Unsafe Compose directory.'
    }
}
$sidOutput = (& sc.exe showsid $ServerServiceName) -join " "
$serverServiceSid = [regex]::Match($sidOutput, 'S-1-5-80-(?:[0-9]+-){4}[0-9]+').Value
if ($LASTEXITCODE -ne 0 -or -not $serverServiceSid) { throw "Could not resolve service SID for $ServerServiceName." }
# Only the Server service, not every process running as LocalService, owns Compose recovery.
Set-Acl -LiteralPath $composeData -AclObject (New-ComposeDirectoryAcl $serverServiceSid) -ErrorAction Stop
New-Item -ItemType Directory -Force -Path $serverData | Out-Null
New-Item -ItemType Directory -Force -Path $managedCertificateData | Out-Null
New-Item -ItemType Directory -Force -Path $proxyData | Out-Null
New-Item -ItemType Directory -Force -Path $observabilityLogData | Out-Null
New-Item -ItemType Directory -Force -Path $privilegedData | Out-Null

function Set-ServerDataLink([string] $Link, [string] $Target) {
    if (Test-Path -LiteralPath $Link) {
        $item = Get-Item -LiteralPath $Link -Force
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            if ([IO.Path]::GetFullPath($item.Target).TrimEnd('\') -ne [IO.Path]::GetFullPath($Target).TrimEnd('\')) {
                throw 'The Server data junction points to a different data directory.'
            }
            return
        }
        if (-not $item.PSIsContainer -or @(Get-ChildItem -LiteralPath $Link -Force).Count -ne 0) {
            throw 'Refusing to replace an existing Server data directory containing files.'
        }
        [IO.Directory]::Delete($Link, $false)
    }
    New-Item -ItemType Junction -Path $Link -Target $Target | Out-Null
}

# Relative data stores share the persistent, writable server directory across versions.
Set-ServerDataLink (Join-Path (Split-Path -Parent $ServerExecutable) 'data') $serverData

function Install-BootstrapCertificate {
    if ($CertificateMode -eq 'none') { return $null }

    New-Item -ItemType Directory -Force -Path $certificateData | Out-Null
    $destination = Join-Path $certificateData 'bootstrap.pfx'
    if ($CertificateMode -eq 'custom') {
        try {
            $certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new(
                [IO.Path]::GetFullPath($CertificatePath), $CertificatePassword,
                [Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet)
            if (-not $certificate.HasPrivateKey -or $certificate.NotAfter.ToUniversalTime() -le [DateTime]::UtcNow) {
                throw 'The PFX does not contain a valid private key certificate.'
            }
        } catch { throw "The supplied PFX certificate is invalid, expired, missing a private key, or its password is incorrect: $($_.Exception.Message)" }
        if ([IO.Path]::GetFullPath($CertificatePath) -ne [IO.Path]::GetFullPath($destination)) {
            Copy-Item -LiteralPath $CertificatePath -Destination $destination -Force
        }
        return [ordered]@{ Path = $destination; Password = $CertificatePassword }
    }

    $identities = @($SelfSignedIdentities -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    if ($identities.Count -eq 0) { $identities = @('localhost') }
    foreach ($identity in $identities) {
        if ($identity -notmatch '^[A-Za-z0-9][A-Za-z0-9.-]*$') { throw "Invalid self-signed certificate DNS name: $identity" }
    }
    $passwordBytes = New-Object byte[] 48
    Fill-CryptographicRandomBytes $passwordBytes
    $password = [Convert]::ToBase64String($passwordBytes)
    $securePassword = ConvertTo-SecureString -String $password -AsPlainText -Force
    $sanEntries = @($identities | ForEach-Object {
        $ipAddress = $null
        if ([Net.IPAddress]::TryParse($_, [ref]$ipAddress)) { 'IPAddress=' + $ipAddress.ToString() }
        else { 'DNS=' + $_ }
    })
    $temporaryCertificate = New-SelfSignedCertificate -Subject ('CN=' + $identities[0]) -TextExtension @('2.5.29.17={text}' + ($sanEntries -join '&')) -CertStoreLocation 'Cert:\CurrentUser\My' -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -NotAfter ([DateTime]::UtcNow.AddYears(5))
    try {
        Export-PfxCertificate -Cert $temporaryCertificate -FilePath $destination -Password $securePassword -Force | Out-Null
    } finally {
        Remove-Item -LiteralPath ("Cert:\CurrentUser\My\" + $temporaryCertificate.Thumbprint) -Force -ErrorAction SilentlyContinue
    }
    return [ordered]@{ Path = $destination; Password = $password }
}
$bootstrapCertificate = Install-BootstrapCertificate
$secretBytes = New-Object byte[] 48
Fill-CryptographicRandomBytes $secretBytes
$sharedSecret = if ($reattach) {
    ([IO.File]::ReadAllText($guardianConfig) | ConvertFrom-Json -ErrorAction Stop).sharedSecret
} else { [Convert]::ToBase64String($secretBytes) }
$helperSecretBytes = New-Object byte[] 48
Fill-CryptographicRandomBytes $helperSecretBytes
$helperSecret = [Convert]::ToBase64String($helperSecretBytes)
# Keep a valid production token key over an in-place repair or upgrade. Replacing it would
# immediately invalidate every active client session for no security benefit.
$jwtSecret = $existingServerSettings.Jwt.Secret
$observabilityInstanceId = $existingServerSettings.Observability.InstanceId
$observabilityAuditHmacKey = $existingServerSettings.Observability.AuditHmacKey
if ([string]::IsNullOrWhiteSpace($jwtSecret)) {
    $jwtSecretBytes = New-Object byte[] 48
    Fill-CryptographicRandomBytes $jwtSecretBytes
    $jwtSecret = [Convert]::ToBase64String($jwtSecretBytes)
}
if ([string]::IsNullOrWhiteSpace($observabilityInstanceId)) { $observabilityInstanceId = [guid]::NewGuid().ToString() }
if ([string]::IsNullOrWhiteSpace($observabilityAuditHmacKey)) {
    $observabilityKeyBytes = New-Object byte[] 48
    Fill-CryptographicRandomBytes $observabilityKeyBytes
    $observabilityAuditHmacKey = [Convert]::ToBase64String($observabilityKeyBytes)
}

$agentSettings = [ordered]@{
    pipeName = 'relaxkonos-guardian'
    sharedSecret = $sharedSecret
    dataDirectory = $guardianData
    protectedServerMonitor = [ordered]@{
        serviceName = $ServerServiceName
        serverServiceSid = $serverServiceSid
        healthUrl = $healthUrl
        intervalSeconds = 15
        timeoutSeconds = 5
        failureThreshold = 3
    }
}
$watchPolicy = Get-TunnelWatchPolicy $existingServerSettings
$renewalSettings = New-OfflineWorkerSettings $serverData $existingServerSettings
$serverSettings = [ordered]@{
    Jwt = [ordered]@{
        Secret = $jwtSecret
    }
    GuardianAgent = [ordered]@{
        Enabled = $GuardianEnabled
        PipeName = 'relaxkonos-guardian'
        SharedSecret = $sharedSecret
    }
    Certificate = $renewalSettings.Certificate
    DockerCompose = [ordered]@{
        DataDirectory = $composeData
    }
    Storage = [ordered]@{
        DatabasePath = (Join-Path $serverData 'relaxkonos.db')
    }
    PrivilegedHelper = [ordered]@{
        PipeName = 'relaxkonos-privileged-helper'
        SharedSecret = $helperSecret
        TimeoutSeconds = 30
        # The deployment never selects the in-process debugging backend, and only asks for the Helper
        # backend while the LocalSystem/S4U gate above is open. Writing 'disabled' otherwise keeps the
        # Server from dialling a pipe the Helper was told not to create.
        UserExecutionBackend = $(if ($EnableWindowsUserExecution.IsPresent) { 'helper' } else { 'disabled' })
    }
    Observability = [ordered]@{
        InstanceId = $observabilityInstanceId
        LogDirectory = $observabilityLogData
        AuditDatabasePath = (Join-Path $serverData 'security-audit.db')
        AuditHmacKey = $observabilityAuditHmacKey
    }
}
if ($bootstrapCertificate) {
    $serverSettings.Kestrel = [ordered]@{
        Certificates = [ordered]@{
            Default = [ordered]@{ Path = $bootstrapCertificate.Path; Password = $bootstrapCertificate.Password }
        }
    }
}
# Publish the IPC secret from a new file in the protected directory.
if (-not $reattach) {
    $agentStaging = Join-Path $guardianData ('guardian.' + [guid]::NewGuid().ToString('N') + '.tmp')
    $agentBytes = [Text.Encoding]::UTF8.GetBytes(($agentSettings | ConvertTo-Json -Depth 5))
    $agentWriter = [IO.File]::Open($agentStaging, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        try { $agentWriter.Write($agentBytes, 0, $agentBytes.Length); $agentWriter.Flush($true) }
        finally { $agentWriter.Dispose() }
        $publishedAcl = Get-Acl -LiteralPath $agentStaging -ErrorAction Stop
        $publishedAcl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
        Set-Acl -LiteralPath $agentStaging -AclObject $publishedAcl -ErrorAction Stop
        if ([IO.File]::Exists($guardianConfig)) {
            if ([IO.File]::GetAttributes($guardianConfig) -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Unsafe Guardian configuration path.'
            }
            # Replace preserves the prior file ACL. Accept only files inheriting the protected directory.
            $existingAcl = Get-Acl -LiteralPath $guardianConfig -ErrorAction Stop
            if ($existingAcl.AreAccessRulesProtected -or $existingAcl.GetAccessRules($true, $false,
                    [Security.Principal.SecurityIdentifier]).Count -ne 0 -or
                $existingAcl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin @('S-1-5-18','S-1-5-32-544')) {
                throw 'Unexpected Guardian configuration owner or explicit access rules.'
            }
            [IO.File]::Replace($agentStaging, $guardianConfig, [System.Management.Automation.Language.NullString]::Value)
        } else {
            [IO.File]::Move($agentStaging, $guardianConfig)
        }
    } finally {
        if ([IO.File]::Exists($agentStaging)) { [IO.File]::Delete($agentStaging) }
    }
}

# The Agent is privileged only to restart the one installer-declared Server service.
# Keep secret-bearing files readable by SYSTEM and Administrators only.
& icacls $privilegedData /inheritance:r /grant:r 'SYSTEM:(OI)(CI)F' 'Administrators:(OI)(CI)F' | Out-Null

function Restart-InstalledServer {
    [CmdletBinding()]
    param([string] $Name, [string] $ExpectedCommand)
    $since = Get-Date
    try {
        Restart-Service -Name $Name -Force -ErrorAction Stop
    } catch {
        # A cold image can miss the SCM dispatcher deadline. Never retry a
        # failed stop, an application crash or an unverified service registration.
        # SCM can return before event 7009 becomes visible and before the
        # disconnected process exits. Recheck the registration on every poll.
        for ($poll = 0; $poll -lt 12; $poll++) {
            if ($poll) { Start-Sleep -Milliseconds 500 }
            $timeouts = @(Get-WinEvent -FilterHashtable @{
                LogName = 'System'; ProviderName = 'Service Control Manager'; Id = 7009; StartTime = $since
            } -ErrorAction SilentlyContinue | Where-Object {
                $_.TimeCreated -ge $since -and $_.Properties.Count -ge 2 -and $_.Properties[1].Value -ceq $Name
            })
            if ($timeouts.Count -gt 1) { throw }
            if (!$timeouts.Count) { continue }
            $processes = @(Get-CimInstance -ClassName Win32_Process -Filter "Name='RelaxKonOS.Server.exe'" -ErrorAction Stop |
                Where-Object { !$_.CommandLine -or $_.CommandLine -ieq $ExpectedCommand })
            $service = @(Get-CimInstance -ClassName Win32_Service -ErrorAction Stop | Where-Object { $_.Name -ceq $Name })
            if ($service.Count -ne 1 -or $service[0].State -ne 'Stopped' -or $service[0].ProcessId -ne 0 -or
                $service[0].PathName -cne $ExpectedCommand -or $service[0].StartName -ine 'NT AUTHORITY\LocalService') { throw }
            if (!$processes.Count) { break }
        }
        if ($poll -ge 12) { throw }
        Write-Warning "SCM timed out waiting for $Name to connect. Retrying the verified stopped service once."
        Start-Service -Name $Name -ErrorAction Stop
    }
}

function Install-OrUpdateService([string] $Name, [string] $BinaryPath, [bool] $Automatic = $AutoStart) {
    if (Get-Service -Name $Name -ErrorAction SilentlyContinue) {
        # Pass the quoted executable path as a structured value; PowerShell 5.1 strips
        # embedded quotes when passing this value to sc.exe's native command line.
        $service = Get-CimInstance -ClassName Win32_Service | Where-Object { $_.Name -eq $Name }
        $change = Invoke-CimMethod -InputObject $service -MethodName Change -Arguments @{ PathName = $BinaryPath; StartMode = $(if ($Automatic) { 'Automatic' } else { 'Manual' }) }
        if ($change.ReturnValue -ne 0) { throw "Could not configure service '$Name' (Win32_Service.Change code $($change.ReturnValue))." }
    } else {
        New-Service -Name $Name -DisplayName $Name -BinaryPathName $BinaryPath -StartupType $(if ($Automatic) { 'Automatic' } else { 'Manual' }) | Out-Null
    }
    & sc.exe failure $Name reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not configure recovery for service '$Name' (sc.exe exit code $LASTEXITCODE)." }
}

if ($GuardianEnabled) {
    if (-not $reattach) { Install-OrUpdateService $GuardianServiceName ('"' + $GuardianExecutable + '" --config "' + $guardianConfig + '"') }
} elseif (Get-Service -Name $GuardianServiceName -ErrorAction SilentlyContinue) {
    Stop-Service -Name $GuardianServiceName -Force
    & sc.exe delete $GuardianServiceName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not remove the Guardian service.' }
}
$serverCommand = ('"' + $ServerExecutable + '" --urls "' + $serverListenUri.AbsoluteUri.TrimEnd('/') + '"')
Install-OrUpdateService $ServerServiceName $serverCommand

# The Server keeps a service SID even while running as LocalService. It is the sole non-admin
# identity allowed to connect to the Helper pipe and read its machine secret.
& sc.exe sidtype $ServerServiceName unrestricted | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not enable the service SID for '$ServerServiceName' (sc.exe exit code $LASTEXITCODE)." }
& sc.exe config $ServerServiceName obj= 'NT AUTHORITY\LocalService' | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not set '$ServerServiceName' to run as LocalService (sc.exe exit code $LASTEXITCODE)." }

$expiryServiceName = 'RelaxKonOSProxyExpiry'
$expiryBinary = '"' + $ServerExecutable + '" proxy-expiry-worker'
$expiryExisting = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSProxyExpiry'" -ErrorAction Stop
if ($expiryExisting) {
    $ownedPrefix = [IO.Path]::GetFullPath($InstallRoot).TrimEnd('\') + '\versions\'
    if ($expiryExisting.PathName -notmatch '^"([^"]+)" proxy-expiry-worker$' -or
        -not [IO.Path]::GetFullPath($Matches[1]).StartsWith($ownedPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Proxy expiry service ownership mismatch.'
    }
}
Install-OrUpdateService $expiryServiceName $expiryBinary
& sc.exe sidtype $expiryServiceName unrestricted | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Cannot enable proxy expiry SID.' }
$expirySid = [regex]::Match(((& sc.exe showsid $expiryServiceName) -join " "), 'S-1-5-80-(?:\d+-){3,}\d+').Value
if (-not $expirySid -or $expirySid -eq $serverServiceSid) { throw 'Cannot resolve a dedicated proxy expiry SID.' }
& sc.exe config $expiryServiceName obj= 'NT AUTHORITY\LocalService' | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Cannot configure proxy expiry service identity.' }
$expirySecretBytes = New-Object byte[] 48
Fill-CryptographicRandomBytes $expirySecretBytes
$expirySecret = [Convert]::ToBase64String($expirySecretBytes)
$expiryMac = [Security.Cryptography.HMACSHA256]::new([Convert]::FromBase64String($observabilityAuditHmacKey))
try {
    $expiryAuditBytes = $expiryMac.ComputeHash([Text.Encoding]::UTF8.GetBytes('RelaxKonOS.ProxyExpiry.Audit.v1'))
} finally { $expiryMac.Dispose() }
$expiryAudit = Join-Path $proxyData 'expiry-audit'
$expirySettings = [ordered]@{
    Server = @{ Mode = 'system' }
    PrivilegedHelper = @{ PipeName = 'relaxkonos-privileged-helper-proxy-expiry'; SharedSecret = $expirySecret; UserExecutionBackend = 'disabled' }
    Observability = @{
        InstanceId = $observabilityInstanceId
        LogDirectory = (Join-Path $expiryAudit 'logs')
        AuditDatabasePath = (Join-Path $expiryAudit 'security-audit.db')
        AuditHmacKey = [Convert]::ToBase64String($expiryAuditBytes)
    }
}
$expiryConfig = Join-Path (Split-Path -Parent $ServerExecutable) 'appsettings.proxy-expiry.json'
$null = Publish-PrivateConfiguration $expiryConfig ([Text.Encoding]::UTF8.GetBytes(($expirySettings | ConvertTo-Json -Depth 5))) 'windowsSystem' $expirySid

function Install-OfflineWorker($workerName, $workerCommand, $Kind, $workerSettings) {
    Install-OrUpdateService $workerName $workerCommand
    & sc.exe sidtype $workerName unrestricted | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Cannot enable offline worker SID.' }
    $workerSid = [regex]::Match(((& sc.exe showsid $workerName) -join " "), 'S-1-5-80-(?:\d+-){4}\d+').Value
    if (-not $workerSid -or $workerSid -in @($expirySid, $serverServiceSid)) { throw 'Invalid worker service SID.' }
    & sc.exe config $workerName obj= 'NT AUTHORITY\LocalService' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Cannot set offline worker identity.' }
    $workerConfig = Join-Path (Split-Path -Parent $ServerExecutable) ("appsettings." + $Kind + ".json")
    $body = [Text.Encoding]::UTF8.GetBytes(($workerSettings | ConvertTo-Json -Depth 8))
    $null = Publish-PrivateConfiguration $workerConfig $body 'windowsSystem' $workerSid
    return $workerSid
}
$renewalSid = Install-OfflineWorker $renewalName $renewalCommand 'renewal' $renewalSettings
$subscriptionSettings = New-OfflineWorkerSettings $serverData $existingServerSettings
$subscriptionSettings.Remove('Certificate')
$subscriptionSid = Install-OfflineWorker $subscriptionName $subscriptionCommand 'subscription' $subscriptionSettings
if ($subscriptionSid -eq $renewalSid) { throw 'Offline service SID collision.' }
$watchSettings = New-OfflineWorkerSettings $serverData $existingServerSettings
$watchSettings.Remove('Certificate')
$watchSettings.GuardianHeartbeat = ($GuardianEnabled -and $GuardianServiceName -ceq 'RelaxKonOSGuardian')
$watchSettings.Observability = @{ InstanceId = $observabilityInstanceId }
if ($watchPolicy) {
    $watchSettings.EventAlerts = $watchPolicy
    $serverSettings.EventAlerts = $watchPolicy
}
$heartbeatActive = $watchSettings.GuardianHeartbeat -and (!$watchPolicy -or $watchPolicy.Enabled)
if ($heartbeatActive -and $existingServerSettings.EventAlerts.DatabasePath -and
    $existingServerSettings.EventAlerts.DatabasePath -cne 'data/event-alerts.db') {
    throw 'Guardian standby requires the installed event database.'
}
$dockerWatchActive = $watchPolicy -and $watchPolicy.Enabled -and @($watchPolicy.Keys | Where-Object {
    $_ -like 'Docker*' -and $_ -notin 'DockerSampleSeconds','DockerStoppedSamples' -and $watchPolicy[$_]
}).Count -gt 0
$watchActive = $watchPolicy -and $watchPolicy.Enabled -and $watchPolicy.TunnelServiceId
if ($watchActive) {
    $watchBytes = New-Object byte[] 48
    Fill-CryptographicRandomBytes $watchBytes
    $watchSettings.PrivilegedHelper.PipeName = 'relaxkonos-privileged-helper-tunnel-watch'
    $watchSettings.PrivilegedHelper.SharedSecret = [Convert]::ToBase64String($watchBytes)
}
$tunnelWatchSid = Install-OfflineWorker $tunnelWatchName $tunnelWatchCommand 'tunnel-watch' $watchSettings
if ($tunnelWatchSid -ne 'S-1-5-80-2999077168-3703600517-674606217-2574407306-3066540918' -or
    $tunnelWatchSid -in @($renewalSid, $subscriptionSid)) { throw 'Unexpected tunnel watch service SID.' }

. (Join-Path $PSScriptRoot 'RelaxKonOSModuleHostRuntime.ps1')
$moduleHostPolicy = Install-RelaxKonOSModuleHostRuntime (Join-Path (Split-Path -Parent $ServerExecutable) 'module-host') (Join-Path $privilegedData 'module-host') (Join-Path $serverData 'module-management\packages')
$helperSettings = [ordered]@{
    moduleHosts = $moduleHostPolicy
    pipeName = 'relaxkonos-privileged-helper'
    sharedSecret = $helperSecret
    serverServiceSid = $serverServiceSid
    proxyExpiry = @{ ServiceSid = $expirySid; SharedSecret = $expirySecret }
    fileAllowedRoots = @($fileAllowedRoots)
    allowedServiceIds = @($ServerServiceName, $GuardianServiceName)
    helperExecutableSha256 = (Get-FileHash -LiteralPath $PrivilegedHelperExecutable -Algorithm SHA256).Hash
    enableWindowsUserExecution = $EnableWindowsUserExecution.IsPresent
    userExecutionTimeoutSeconds = 25
    nginxRoot = (Join-Path $env:ProgramData 'RelaxKonOS\webserver\nginx')
    runtimePrivateRoot = (Join-Path $env:ProgramData 'RelaxKonOS\privileged-runtimes')
    nginxTlsRoots = @($managedCertificateData)
    runtimeArchiveRoots = @((Join-Path $serverData 'runtimes\frp'), (Join-Path $serverData 'webserver-packages'))
}
if ($watchActive) {
    $helperSettings.tunnelWatch = @{ ServiceId = $watchPolicy.TunnelServiceId; SharedSecret = $watchSettings.PrivilegedHelper.SharedSecret }
}
$hostBytes = [Text.Encoding]::UTF8.GetBytes((ConvertTo-RelaxKonOSModuleHostConfigurationJson $serverSettings $existingServerSettings))
$null = Publish-PrivateConfiguration $serverHostConfig $hostBytes 'windowsSystem' $serverServiceSid
$null = Publish-PrivateConfiguration $privilegedConfig ([Text.Encoding]::UTF8.GetBytes(($helperSettings | ConvertTo-Json -Depth 5))) 'windowsSystem'
if ($bootstrapCertificate) {
    & icacls $bootstrapCertificate.Path /inheritance:r /grant:r 'SYSTEM:F' 'Administrators:F' ("*" + $serverServiceSid + ':R') | Out-Null
}
& icacls $serverData /inheritance:r /grant:r 'SYSTEM:(OI)(CI)F' 'Administrators:(OI)(CI)F' ("*" + $serverServiceSid + ':(OI)(CI)M') | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Cannot protect server data.' }
# SQLite sidecars and atomic ledgers are created directly inside serverData.
# Do not propagate the worker grant to unrelated trees or the bootstrap PFX.
$acl = Get-Acl -LiteralPath $serverData -ErrorAction Stop
$workerSids = @($renewalSid, $subscriptionSid)
$acl.PurgeAccessRules([Security.Principal.SecurityIdentifier]::new($tunnelWatchSid))
if ($watchActive -or $heartbeatActive -or $dockerWatchActive) { $workerSids += $tunnelWatchSid }
else {
    # An idle service only checks the installer junction and directory attributes.
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        [Security.Principal.SecurityIdentifier]::new($tunnelWatchSid), 'ReadAttributes, Synchronize', 'None', 'None', 'Allow'))
}
foreach ($sid in $workerSids) {
    $identity = [Security.Principal.SecurityIdentifier]::new($sid)
    $acl.PurgeAccessRules($identity)
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        $identity, 'ReadAndExecute, CreateFiles', 'None', 'None', 'Allow'))
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        $identity, 'Modify', 'ObjectInherit', 'InheritOnly, NoPropagateInherit', 'Allow'))
}
Set-Acl -LiteralPath $serverData -AclObject $acl -ErrorAction Stop
& icacls $managedCertificateData /inheritance:r /grant:r 'SYSTEM:(OI)(CI)F' 'Administrators:(OI)(CI)F' ("*" + $serverServiceSid + ':(OI)(CI)M') ("*" + $renewalSid + ':(OI)(CI)M') | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Unable to protect managed certificate storage.' }
& icacls $observabilityLogData /inheritance:r /grant:r 'SYSTEM:(OI)(CI)F' 'Administrators:(OI)(CI)F' ("*" + $serverServiceSid + ':(OI)(CI)M') | Out-Null
# The Server owns the verified Mihomo runtime, controller configuration, GEO data, state, and
# diagnostics below this fixed root.  The LocalSystem Helper retains service-management rights;
# the Server service SID needs Modify so first installation does not fail before that boundary.
# Synchronous CreateFile handles require Synchronize alongside ReadAttributes on each ancestor.
# Neither right inherits to children or grants permission to list the proxy root.
& icacls $proxyData /inheritance:r /grant:r 'SYSTEM:(OI)(CI)F' 'Administrators:(OI)(CI)F' ("*" + $serverServiceSid + ':(OI)(CI)M') ("*" + $subscriptionSid + ':(RA,S)') ("*" + $expirySid + ':(RA,S)') | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Cannot protect proxy root.' }
foreach ($relative in @('state','config','state\inbound','config\inbound','expiry-audit')) {
    $path = Join-Path $proxyData $relative
    if (-not (Test-Path -LiteralPath $path)) { New-Item -ItemType Directory -Path $path | Out-Null }
    $item = Get-Item -LiteralPath $path -Force
    if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe proxy expiry directory.' }
    # The expiry SID pins each ancestor of the inbound ledger and head.
    # Ancestor metadata access must never propagate to sibling records.
    $rights = if ($relative -in @('state','config')) { '(RA,S)' } else { '(OI)(CI)M' }
    & icacls $path /grant:r ("*" + $expirySid + ':' + $rights) | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Cannot grant access to proxy expiry storage.' }
}
# Keep controller and inbound data out of the worker's write scope.
foreach ($relative in @('state','config','config\profiles','engines','logs')) {
    $path = Join-Path $proxyData $relative
    if (-not (Test-Path -LiteralPath $path)) { New-Item -ItemType Directory -Path $path | Out-Null }
    $item = Get-Item -LiteralPath $path -Force
    if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe subscription directory.' }
    $rights = switch ($relative) {
        'config\profiles' { '(OI)(CI)M' }
        'logs' { '(OI)(CI)M' }
        # An engines\mihomo directory is evidence of a retained installation.
        # Let the runtime create it with inherited read and execute rights.
        'engines' { '(OI)(CI)RX' }
        'state' { '(OI)(NP)R' }
        'config' { '(OI)(NP)R' }
        default { 'RX' }
    }
    & icacls $path /grant:r ("*" + $subscriptionSid + ':' + $rights) | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Cannot grant access to subscription storage.' }
}
Install-OrUpdateService $PrivilegedHelperServiceName ('"' + $PrivilegedHelperExecutable + '" --windows-service --config "' + $privilegedConfig + '"') -Automatic $true

if ($PSCmdlet.ShouldProcess('RelaxKonOS services', 'Start or restart')) {
    if ($GuardianEnabled -and -not $reattach) { Restart-Service -Name $GuardianServiceName -Force }
    Restart-Service -Name $PrivilegedHelperServiceName -Force
    Restart-InstalledServer $ServerServiceName $serverCommand
    Restart-Service -Name $expiryServiceName -Force
    Restart-Service -Name $renewalName -Force
    Restart-Service -Name $subscriptionName -Force
    Restart-Service -Name $tunnelWatchName -Force
    $startedServices = @($PrivilegedHelperServiceName, $ServerServiceName, $expiryServiceName, $renewalName, $subscriptionName, $tunnelWatchName)
    if ($GuardianEnabled) { $startedServices += $GuardianServiceName }
    foreach ($startedService in $startedServices) { (Get-Service -Name $startedService).WaitForStatus('Running', [TimeSpan]::FromSeconds(30)) }
    Assert-WindowsServicePayload $PrivilegedHelperServiceName $PrivilegedHelperExecutable $true LocalSystem ('"'+$PrivilegedHelperExecutable+'" --windows-service --config "'+$privilegedConfig+'"')
    Assert-WindowsServicePayload $ServerServiceName $ServerExecutable $AutoStart LocalService $serverCommand
    Assert-WindowsServicePayload $expiryServiceName $ServerExecutable $AutoStart LocalService $expiryBinary
    Assert-WindowsServicePayload $renewalName $ServerExecutable $AutoStart LocalService $renewalCommand
    Assert-WindowsServicePayload $subscriptionName $ServerExecutable $AutoStart LocalService $subscriptionCommand
    Assert-WindowsServicePayload $tunnelWatchName $ServerExecutable $AutoStart LocalService $tunnelWatchCommand
    if ($GuardianEnabled) {
        Assert-WindowsServicePayload $GuardianServiceName $GuardianExecutable $AutoStart LocalSystem ('"'+$GuardianExecutable+'" --config "'+$guardianConfig+'"')
        if ($reattach) {
            $confirmed = Get-GuardianHandoff $InstallRoot $DataRoot $GuardianVersion $healthUrl -Reattach -CheckHost
            if ($confirmed.ProcessId -ne $retainedAgent.ProcessId) { throw 'Retained Guardian was restarted.' }
        }
        Enable-GuardianServerMonitor $guardianData $ServerServiceName $agentSettings.protectedServerMonitor.healthUrl
    }
}

Write-Host "Installed $GuardianServiceName, $PrivilegedHelperServiceName (LocalSystem), $ServerServiceName, $renewalName, $subscriptionName, $tunnelWatchName and $expiryServiceName (LocalService). Listening on $($serverListenUri.AbsoluteUri.TrimEnd('/'))."
