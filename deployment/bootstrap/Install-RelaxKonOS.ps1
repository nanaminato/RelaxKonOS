[CmdletBinding()]
param(
    [switch] $RestorePayload,
    [ValidateSet('true', 'false')][string] $AutoStart,
    [ValidateSet('true', 'false')][string] $GuardianEnabled,
    [ValidateSet('auto', 'zh-CN', 'en-US', 'ja-JP')]
    [string] $Language = 'auto',
    # The launcher drives a fixed action set; the default keeps the historical interactive install.
    [ValidateSet('install', 'upgrade', 'repair', 'rollback', 'configure')]
    [string] $Action = 'install',
    [ValidateSet('linuxSystem', 'linuxUser', 'windowsSystem', 'windowsUser')]
    [string] $Mode = 'windowsSystem',
    [string] $BundlePath,
    [string] $ReleaseUri,
    [string] $ReleaseSha256,
    [string] $ReleaseCatalogBaseUri = 'https://downloads.relaxkon.com/relaxkonos/stable/latest',
    [string] $InstallRoot = (Join-Path $env:ProgramFiles 'RelaxKonOS'),
    [string] $DataRoot = (Join-Path $env:ProgramData 'RelaxKonOS'),
    [ValidateSet('local', 'lan')]
    [string] $NetworkProfile = 'local',
    [ValidateRange(1, 65535)]
    [int] $ServerPort = 5000,
    [ValidateSet('none', 'custom', 'self-signed')]
    [string] $CertificateMode = 'none',
    [string] $CertificatePath,
    [string] $CertificatePassword,
    [string] $CertificatePasswordFile,
    [string] $SelfSignedIdentities,
    [ValidateSet('restricted', 'full', 'whitelist')]
    [string] $FileAccess = 'restricted',
    [string] $FileRootsFile,
    [switch] $AddFirewallRule,
    # The caller's view of the managed installation. When present it must match the host, so a
    # stale client cannot upgrade, repair or roll back a different installation instance.
    [string] $ExpectedInstallationId,
    [switch] $NonInteractive
)

$ErrorActionPreference = 'Stop'
$InstallerBoundParameters = @{} + $PSBoundParameters

$Text = @{
    'zh-CN' = @{ title = 'RelaxKonOS 服务端安装器'; source = '选择安装来源：1) 官方稳定版（默认）  2) 本地发布目录  3) 自定义发布 ZIP URL'; local = '本地发布目录'; remote = '发布 ZIP URL'; hash = '发布 ZIP 的 SHA-256'; network = '网络模式：1) 仅本机（推荐）  2) 局域网 HTTP'; file = '权限助手文件范围：1) 仅 RelaxKonOS 数据目录（推荐）  2) 白名单  3) 所有本地磁盘'; confirm = '确认开始安装？[Y/n]'; elevation = '需要管理员权限，正在请求 UAC 提升。'; done = '安装完成。'; health = '健康检查通过。'; lan = '局域网模式不会自动开放防火墙；请仅为受信任来源创建入站规则。' }
    'en-US' = @{ title = 'RelaxKonOS Server Installer'; source = 'Select source: 1) official stable release (default)  2) local release directory  3) custom release ZIP URL'; local = 'Local release directory'; remote = 'Release ZIP URL'; hash = 'SHA-256 of release ZIP'; network = 'Network: 1) local only (recommended)  2) LAN HTTP'; file = 'Privileged file access: 1) RelaxKonOS data only (recommended)  2) whitelist  3) all local disks'; confirm = 'Start installation? [Y/n]'; elevation = 'Administrator permission is required; requesting UAC elevation.'; done = 'Installation completed.'; health = 'Health check passed.'; lan = 'LAN mode does not open the firewall automatically; create an inbound rule only for trusted sources.' }
    'ja-JP' = @{ title = 'RelaxKonOS サーバー インストーラー'; source = 'インストール元: 1) 公式安定版（既定）  2) ローカル リリース ディレクトリ  3) カスタム リリース ZIP URL'; local = 'ローカル リリース ディレクトリ'; remote = 'リリース ZIP URL'; hash = 'リリース ZIP の SHA-256'; network = 'ネットワーク: 1) ローカルのみ（推奨）  2) LAN HTTP'; file = '特権ヘルパーのファイル範囲: 1) RelaxKonOS データのみ（推奨）  2) ホワイトリスト  3) 全ローカルディスク'; confirm = 'インストールを開始しますか？ [Y/n]'; elevation = '管理者権限が必要です。UAC 昇格を要求します。'; done = 'インストールが完了しました。'; health = 'ヘルスチェックに成功しました。'; lan = 'LAN モードはファイアウォールを自動変更しません。信頼できる送信元だけを許可してください。' }
}

function Select-Language {
    if ($Language -ne 'auto') { return $Language }
    $culture = [Globalization.CultureInfo]::CurrentUICulture.Name
    if ($culture -like 'ja*') { return 'ja-JP' }
    if ($culture -like 'zh*') { return 'zh-CN' }
    return 'en-US'
}

$Language = Select-Language
$M = $Text[$Language]

function Quote-Argument([string] $Value) { return '"' + $Value.Replace('"', '\"') + '"' }
function Test-Administrator {
    $principal = [Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}
function Read-Required([string] $Prompt) {
    do { $value = Read-Host $Prompt } while ([string]::IsNullOrWhiteSpace($value))
    return $value.Trim()
}
function Resolve-ContainedPath([string] $Root, [string] $Relative) {
    if ([IO.Path]::IsPathRooted($Relative)) { throw 'Release manifest paths must be relative.' }
    $candidate = [IO.Path]::GetFullPath((Join-Path $Root $Relative))
    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    if (-not $candidate.StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase)) { throw 'Release manifest path escapes the bundle.' }
    return $candidate
}
function Get-CurrentRuntime {
    $architecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture
    if ($architecture -eq [Runtime.InteropServices.Architecture]::Arm64) { return 'win-arm64' }
    if ($architecture -eq [Runtime.InteropServices.Architecture]::X64) { return 'win-x64' }
    throw "Unsupported Windows architecture: $architecture"
}
function Test-UsablePfxCertificate([string] $Path, [string] $Password) {
    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    try {
        $certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new(
            [IO.Path]::GetFullPath($Path), $Password,
            [Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet)
        return $certificate.HasPrivateKey -and $certificate.NotAfter.ToUniversalTime() -gt [DateTime]::UtcNow
    } catch { return $false }
}
function Select-CertificateMode {
    $prompts = switch ($Language) {
        'zh-CN' { @{ Mode = '证书模式：1) 不使用证书（默认）  2) 使用自己的 PFX 证书  3) 生成自签名证书'; Path = 'PFX 证书文件路径'; Password = 'PFX 证书密码（如无密码直接回车）'; Invalid = '证书无效、已过期、没有私钥或密码不正确，请重新选择证书文件。'; Names = '自签名证书名称（用逗号分隔，默认 localhost）' } }
        'ja-JP' { @{ Mode = '証明書: 1) 使用しない（既定） 2) 自分の PFX 証明書 3) 自己署名証明書を生成'; Path = 'PFX 証明書ファイルパス'; Password = 'PFX パスワード（パスワードなしの場合は Enter）'; Invalid = '証明書が無効、期限切れ、秘密鍵なし、またはパスワードが違います。証明書を選び直してください。'; Names = '自己署名証明書の DNS 名（カンマ区切り、既定: localhost）' } }
        default { @{ Mode = 'TLS certificate: 1) no certificate (default)  2) use your PFX certificate  3) generate a self-signed certificate'; Path = 'PFX certificate file path'; Password = 'PFX password (press Enter when there is no password)'; Invalid = 'The certificate is invalid, expired, missing its private key, or the password is incorrect. Choose the certificate again.'; Names = 'Self-signed certificate DNS names, comma-separated (default: localhost)' } }
    }
    while ($true) {
        $choice = Read-Host $prompts.Mode
        if ([string]::IsNullOrWhiteSpace($choice)) { $choice = '1' }
        if ($choice -eq '1') { $script:CertificateMode = 'none'; return }
        if ($choice -eq '3') {
            $script:CertificateMode = 'self-signed'
            $script:SelfSignedIdentities = Read-Host $prompts.Names
            if ([string]::IsNullOrWhiteSpace($script:SelfSignedIdentities)) { $script:SelfSignedIdentities = 'localhost' }
            return
        }
        if ($choice -eq '2') {
            $script:CertificateMode = 'custom'
            $script:CertificatePath = Read-Required $prompts.Path
            $securePassword = Read-Host $prompts.Password -AsSecureString
            $script:CertificatePassword = [Net.NetworkCredential]::new('', $securePassword).Password
            if (Test-UsablePfxCertificate $script:CertificatePath $script:CertificatePassword) { return }
            Write-Warning $prompts.Invalid
            continue
        }
        Write-Warning 'Invalid certificate selection.'
    }
}

# --- installation identity and state -------------------------------------------------------------
# The installation id is issued once by the first installation and then reused for the lifetime of
# the data root, so a client's managed tunnel keeps the same login identity across upgrades,
# repairs, rollbacks and a reinstall over retained data.
function New-InstallationId {
    $bytes = New-Object byte[] 16
    $generator = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $generator.GetBytes($bytes) }
    finally { $generator.Dispose() }
    return 'rki-' + (($bytes | ForEach-Object { $_.ToString('x2') }) -join '')
}

function Get-InstallStatePath { return (Join-Path $DataRoot 'install-state.json') }

function Read-InstallState([ref]$RecordDigest) {
    return Read-BoundInstallationRecord $DataRoot $InstallRoot $Mode $RecordDigest
}

# The final data cleanup can stop between deletion of the protected identity
# and deletion of the installation record. Never reuse just half of the pair.
function Open-RetainedIdentity($State) {
    $directory = Join-Path $DataRoot 'deployment'
    $path = Join-Path $directory 'appsettings.host.json'
    $copy = Join-Path $directory '.purge-sqlite'
    if ($null -eq $State) {
        if (Test-Path -LiteralPath $copy -ErrorAction Stop) { throw 'Database copy has no installation record.' }
        if (Test-Path -LiteralPath $path) { throw 'Retained identity has no installation record.' }
        Assert-NewServerStore $DataRoot
        return $null
    }
    $file = $null
    try {
        if ($State.installed -ne $false -or $State.mode -ne $Mode -or
            !$State.PSObject.Properties['purgeDatabaseSha256'] -or
            ($null -ne $State.purgeDatabaseSha256 -and ($State.purgeDatabaseSha256 -isnot [string] -or
                $State.purgeDatabaseSha256 -cnotmatch '\A[0-9A-F]{64}\z')) -or
            ($null -eq $State.purgeDatabaseSha256 -and (Test-Path -LiteralPath $copy -ErrorAction Stop)) -or
            $State.retainedIdentitySha256 -isnot [string] -or
            $State.retainedIdentitySha256 -cnotmatch '\A[0-9A-F]{64}\z') { throw [IO.InvalidDataException]::new() }
        foreach ($item in @($DataRoot, $directory, $path)) {
            if ([IO.File]::GetAttributes($item) -band [IO.FileAttributes]::ReparsePoint) { throw [IO.InvalidDataException]::new() }
        }
        $file = [RelaxKonOS.StoppedDatabases]::OpenDocument($path)
        if (!$file) { throw [IO.InvalidDataException]::new() }
        if ((Get-FileHash -InputStream $file -Algorithm SHA256).Hash -cne $State.retainedIdentitySha256) { throw [IO.InvalidDataException]::new() }
        $null = Read-HostIdentityDocument $file
        return $file
    } catch {
        if ($file) { $file.Dispose() }
        throw 'Missing or changed retained identity. Restore the matching installation record and host identity before reinstalling.'
    }
}

function Get-StateValue($State, [string] $Name) {
    if ($null -eq $State) { return $null }
    $property = $State.PSObject.Properties[$Name]
    if ($null -eq $property) { return $null }
    if ($property.Value -is [string] -and [string]::IsNullOrWhiteSpace($property.Value)) { return $null }
    return $property.Value
}

function Write-InstallState($State) {
    New-Item -ItemType Directory -Path $DataRoot -Force | Out-Null
    $path = Get-InstallStatePath
    Write-InstallationFile $path $State $Mode
    Set-PersonalStartup $State
}

function Set-PersonalStartup($State) {
    if ($Mode -eq 'windowsUser') {
        # Register sign-in startup only after the runtime has passed health and state was committed.
        $startup = Join-Path $InstallRoot 'Start-PersonalServer.ps1'
        $powerShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        if ($State.autoStart) { New-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'RelaxKonOSPersonal' -Value ('"' + $powerShell + '" -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $startup + '"') -PropertyType String -Force | Out-Null }
        else { Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'RelaxKonOSPersonal' -ErrorAction SilentlyContinue }
    }
}

# --- versioned payload ---------------------------------------------------------------------------
function Get-VersionsRoot { return (Join-Path $InstallRoot 'versions') }
function Get-VersionRoot([string] $Version) { return (Join-Path (Get-VersionsRoot) $Version) }
function Get-CurrentLink { return (Join-Path $InstallRoot 'current') }

# The live payload is reached through one junction, so switching versions is a single reparse-point
# retarget instead of a copy that can be interrupted half way.
function Set-CurrentVersion([string] $Version) {
    $link = Get-CurrentLink
    $target = Get-VersionRoot $Version
    if (-not (Test-Path -LiteralPath $target -PathType Container)) { throw "The payload for version $Version is not present on this host." }
    if (Test-Path -LiteralPath $link) {
        $item = Get-Item -LiteralPath $link -Force
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) {
            throw "Refusing to replace $link because it is not a RelaxKonOS version junction."
        }
        # Delete the link itself; a junction must never be removed recursively.
        [IO.Directory]::Delete($link, $false)
    }
    New-Item -ItemType Junction -Path $link -Target $target | Out-Null
}

function Assert-OfflineWorkerPayload([string] $ServerDirectory) {
    $runtimeFile = Join-Path $ServerDirectory 'RelaxKonOS.Server.runtimeconfig.json'
    $runtime = Get-Content -LiteralPath $runtimeFile -Raw -Encoding UTF8 -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
    $support = $runtime.runtimeOptions.configProperties.'RelaxKonOS.CertificateRenewalService'
    if ($support -isnot [bool] -or -not $support) {
        throw 'This Windows system payload cannot run the dedicated renewal service.'
    }
    $support = $runtime.runtimeOptions.configProperties.'RelaxKonOS.SubscriptionRefreshService'
    if ($support -isnot [bool] -or -not $support) {
        throw 'This Windows system payload cannot run the dedicated subscription service.'
    }
    $support = $runtime.runtimeOptions.configProperties.'RelaxKonOS.InboundRecoveryPolicy'
    if ($support -isnot [bool] -or -not $support) {
        throw 'Server payload cannot enforce the shared inbound recovery policy.'
    }
    $support = $runtime.runtimeOptions.configProperties.'RelaxKonOS.TunnelWatchService'
    if ($support -isnot [bool] -or -not $support) {
        throw 'This Windows system payload cannot run the dedicated tunnel watch service.'
    }
    $support = $runtime.runtimeOptions.configProperties.'RelaxKonOS.DockerServiceAndApiWatch'
    if ($support -isnot [bool] -or -not $support) {
        throw 'Server payload lacks Docker service and API monitoring support.'
    }
    $support = $runtime.runtimeOptions.configProperties.'RelaxKonOS.GuardianHeartbeat'
    if ($support -isnot [bool] -or -not $support) {
        throw 'Server payload lacks Guardian heartbeat support.'
    }
    if ($GuardianSelected) {
        $agentFile = Join-Path (Split-Path -Parent $ServerDirectory) 'guardian\RelaxKonOS.Guardian.Agent.runtimeconfig.json'
        $agentRuntime = Get-Content -LiteralPath $agentFile -Raw -Encoding UTF8 -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
        $support = $agentRuntime.runtimeOptions.configProperties.'RelaxKonOS.GuardianHeartbeat'
        if ($support -isnot [bool] -or -not $support) {
            throw 'Guardian payload lacks heartbeat support.'
        }
    }
}

function Assert-ExistingServiceBindings([string] $VersionRoot, [string] $ListenUrl, [bool] $Fresh) {
    $policies = Get-WindowsServicePolicies $VersionRoot $DataRoot $ListenUrl
    foreach ($name in $policies.Keys) {
        # A retained Guardian is checked against its handoff before reattachment.
        if ($Fresh -and $name -eq 'RelaxKonOSGuardian') { continue }
        $registration = Get-CimInstance Win32_Service -Filter "Name='$name'" -ErrorAction Stop
        if (!$registration) { continue }
        if ($Fresh) { throw "Cannot replace an existing $name service during installation." }
        $policy = $policies[$name]
        Assert-WindowsServiceBinding $registration $policy.Executable $policy.Account $policy.Command
    }
}

function Assert-ActivationPayloads([string] $CandidateDirectory) {
    if ($Mode -ne 'windowsSystem') { return }
    Assert-OfflineWorkerPayload $CandidateDirectory
    if ($Action -in @('upgrade', 'rollback')) {
        # The same service installer must also be able to re-activate the
        # running version if the candidate fails its SCM or health checks.
        $currentVersion = Get-StateValue $existingState 'version'
        if (-not $currentVersion) { throw 'Missing recovery version.' }
        Assert-OfflineWorkerPayload (Join-Path (Get-VersionRoot $currentVersion) 'server')
    }
}

function Copy-ReleasePayload([string] $BundleRoot, $Manifest, [string] $Version, [switch] $ReplacePublishedVersion) {
    $versionRoot = Get-VersionRoot $Version
    if (Test-Path -LiteralPath $versionRoot) {
        $link = Get-CurrentLink
        if (Test-Path -LiteralPath $link) {
            $target = (Get-Item -LiteralPath $link -Force).Target
            if ($target -and ([IO.Path]::GetFullPath($target)).TrimEnd('\') -eq $versionRoot.TrimEnd('\')) {
                if (-not $ReplacePublishedVersion) { throw "Version $Version is already the published version on this host; use -Action repair to re-apply it." }
                # A failed install can leave this junction behind without an installed record.
                # Detach it so the same version can be staged again instead of blocking retries.
                [IO.Directory]::Delete($link, $false)
            }
        }
        $versionsRoot = [IO.Path]::GetFullPath((Get-VersionsRoot)).TrimEnd('\') + '\'
        if (-not ([IO.Path]::GetFullPath($versionRoot)).StartsWith($versionsRoot, [StringComparison]::OrdinalIgnoreCase) -or
            ((Get-Item -LiteralPath $versionRoot -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Refusing to remove a version directory outside the managed versions root.'
        }
        # Detach persistent data before removing an abandoned payload, never recurse into its junction.
        $dataLink = Join-Path $versionRoot 'server\data'
        if (Test-Path -LiteralPath $dataLink) {
            if ((Get-Item -LiteralPath $dataLink -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                [IO.Directory]::Delete($dataLink, $false)
            }
        }
        Remove-Item -LiteralPath $versionRoot -Recurse -Force
    }
    New-Item -ItemType Directory -Path $versionRoot -Force | Out-Null
    $server = Resolve-ContainedPath $BundleRoot $Manifest.payload.windows.server
    $guardian = Resolve-ContainedPath $BundleRoot $Manifest.payload.windows.guardian
    $helper = Resolve-ContainedPath $BundleRoot $Manifest.payload.windows.privilegedHelper
    $componentSources = @{
        server = Split-Path -Parent $server
        guardian = Split-Path -Parent $guardian
        'privileged-helper' = Split-Path -Parent $helper
    }
    foreach ($component in $componentSources.Keys) {
        $destination = Join-Path $versionRoot $component
        New-Item -ItemType Directory -Path $destination -Force | Out-Null
        Get-ChildItem -LiteralPath $componentSources[$component] -Force | Copy-Item -Destination $destination -Recurse -Force
    }
    # Keep the deployment scripts beside the installation so repair and rollback work over SSH
    # without re-uploading a package.
    $deploymentSource = Join-Path $BundleRoot 'deployment'
    if (Test-Path -LiteralPath $deploymentSource -PathType Container) {
        $deploymentDestination = Join-Path $InstallRoot 'deployment'
        New-Item -ItemType Directory -Path $deploymentDestination -Force | Out-Null
        Get-ChildItem -LiteralPath $deploymentSource -Force | Copy-Item -Destination $deploymentDestination -Recurse -Force
    }
    return $versionRoot
}

# The service host config carries the production token key. A new version directory has no config,
# so the previous key is carried over before the installer can regenerate it and invalidate every
# active client session.
function Copy-HostConfig([string] $FromVersion, [string] $ToVersion, [switch] $Force) {
    if (-not $FromVersion -or $FromVersion -eq $ToVersion) { return }
    $source = Join-Path (Get-VersionRoot $FromVersion) 'server\appsettings.host.json'
    $destination = Join-Path (Get-VersionRoot $ToVersion) 'server\appsettings.host.json'
    $locks = [Collections.Generic.Stack[IDisposable]]::new()
    try {
        Lock-ConfigurationParents $source $locks
        $file = [RelaxKonOS.StoppedDatabases]::OpenDocument($source)
        if (!$file) { throw 'Missing active host identity.' }
        try {
            $null = Read-HostIdentityDocument $file
            if (!$Force -and (Test-Path -LiteralPath $destination)) { throw 'Unexpected candidate host identity.' }
            $file.Position = 0
            $buffer = [IO.MemoryStream]::new()
            try {
                $file.CopyTo($buffer)
                $null = Publish-PrivateConfiguration $destination $buffer.ToArray() $Mode
            } finally { $buffer.Dispose() }
        } finally { $file.Dispose() }
    } finally {
        while ($locks.Count) { $locks.Pop().Dispose() }
    }
}

function Get-InstalledEnginePath([string] $RelativePath) {
    $installed = Join-Path $InstallRoot $RelativePath
    if (Test-Path -LiteralPath $installed -PathType Leaf) { return $installed }
    return ''
}

function Invoke-ServicesInstaller([string] $Version, [string] $ListenUrl) {
    if ($Mode -eq 'windowsUser') {
        & (Get-InstalledEnginePath 'deployment\windows\Install-RelaxKonOSPersonal.ps1') -InstallRoot $InstallRoot -DataRoot $DataRoot -Version $Version -ListenUrl $ListenUrl -CertificateMode $CertificateMode -CertificatePath $CertificatePath -CertificatePassword $CertificatePassword -SelfSignedIdentities $SelfSignedIdentities -FileAccess $FileAccess -FileRootsFile $FileRootsFile -AddFirewallRule:$AddFirewallRule
        return
    }
    $engine = Get-InstalledEnginePath 'deployment\windows\Install-RelaxKonOSServices.ps1'
    if (-not $engine) { throw 'The installed RelaxKonOS deployment scripts are missing; reinstall or repair is required.' }
    $versionRoot = Get-VersionRoot $Version
    $server = Join-Path $versionRoot 'server\RelaxKonOS.Server.exe'
    $guardian = Join-Path $versionRoot 'guardian\RelaxKonOS.Guardian.Agent.exe'
    $helper = Join-Path $versionRoot 'privileged-helper\RelaxKonOS.PrivilegedHelper.exe'
    $requiredPayload = @($server, $helper); if ($GuardianSelected) { $requiredPayload += $guardian }
    foreach ($file in $requiredPayload) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "The payload for version $Version is incomplete: $file" }
    }
    & $engine -InstallRoot $InstallRoot -ServerExecutable $server -GuardianExecutable $guardian -GuardianVersion $Version -PrivilegedHelperExecutable $helper `
        -ServerPort $ServerPort -ServerListenUrl $ListenUrl -DataRoot $DataRoot -CertificateMode $CertificateMode -CertificatePath $CertificatePath `
        -CertificatePassword $CertificatePassword -SelfSignedIdentities $SelfSignedIdentities -FileAccess $FileAccess -FileRootsFile $FileRootsFile `
        -EnableWindowsUserExecution -GuardianEnabled $GuardianSelected -AutoStart $AutoStartSelected
    if ($LASTEXITCODE -ne 0) { throw "Service installer failed with exit code $LASTEXITCODE." }
}

function Stop-RelaxKonOSServices {
    if ($Mode -eq 'windowsUser') {
        . (Get-InstalledEnginePath 'deployment\windows\RelaxKonOSPersonalRuntime.ps1')
        Stop-PersonalServer $InstallRoot $DataRoot
        return
    }
    foreach ($serviceName in @('RelaxKonOSCertificateRenewal', 'RelaxKonOSSubscriptionRefresh', 'RelaxKonOSTunnelWatch', 'RelaxKonOSGuardian', 'RelaxKonOSServer', 'RelaxKonOSProxyExpiry', 'RelaxKonOSPrivilegedHelper')) {
        $service = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
        if ($service -and $service.Status -ne 'Stopped') { Stop-Service -Name $serviceName -Force }
    }
}

function Test-LoopbackHealth([string] $ListenUrl, [string] $ExpectedVersion) {
    if (-not $ExpectedVersion) { throw 'Missing health check version.' }
    if ($PSVersionTable.PSEdition -eq 'Desktop' -and -not ('RelaxKonOSDeploymentHealthProbe' -as [type])) {
        Add-Type -TypeDefinition @"
using System;
using System.Net;
public static class RelaxKonOSDeploymentHealthProbe {
    public static bool Check(string url) {
        try {
            var uri = new Uri(url);
            if (!uri.IsLoopback) return false;
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.Proxy = null;
            request.Timeout = 5000;
            request.ServerCertificateValidationCallback = (sender, certificate, chain, errors) => true;
            using (var response = (HttpWebResponse)request.GetResponse()) return response.StatusCode == HttpStatusCode.OK;
        } catch { return false; }
    }
}
"@
    }
    $endpoint = [UriBuilder]::new($ListenUrl)
    $endpoint.Host = '127.0.0.1'
    $endpoint.Path = '/healthz'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $healthy = if ($PSVersionTable.PSEdition -eq 'Desktop') {
            [RelaxKonOSDeploymentHealthProbe]::Check($endpoint.Uri.AbsoluteUri)
        } else {
            try {
                $response = Invoke-WebRequest -Uri $endpoint.Uri -NoProxy -SkipCertificateCheck -MaximumRedirection 0 -TimeoutSec 5 -ErrorAction Stop
                $response.StatusCode -eq 200
            } catch { $false }
        }
        if ($healthy) {
            try {
                . (Get-InstalledEnginePath 'deployment\windows\RelaxKonOSDeploymentVerification.ps1')
                Assert-WindowsDeploymentPayload (Get-VersionRoot $ExpectedVersion) $Mode $DataRoot $GuardianSelected $AutoStartSelected $ListenUrl
            } catch {
                Write-Warning ('Deployment runtime verification failed: ' + $_.Exception.Message)
                return $false
            }
            if (-not $GuardianSelected) { return $true }
            $guardianCheckServer = Join-Path (Get-VersionRoot $ExpectedVersion) 'server\RelaxKonOS.Server.exe'
            $guardianCheckConfig = Join-Path (Split-Path -Parent $guardianCheckServer) 'appsettings.host.json'
            & $guardianCheckServer guardian-health --host-config $guardianCheckConfig | Out-Null
            if ($LASTEXITCODE -eq 0) { return $true }
        }
        Start-Sleep -Milliseconds 500
    } while ($clock.Elapsed.TotalSeconds -lt 60)
    return $false
}

function Get-ListenUrl([string] $Network, [string] $Certificate, [int] $Port) {
    $listenHost = if ($Network -eq 'lan') { '0.0.0.0' } else { '127.0.0.1' }
    $listenScheme = if ($Certificate -eq 'none') { 'http' } else { 'https' }
    return "${listenScheme}://${listenHost}:$Port"
}

# Capture the live installation's settings before publishing any replacement.
# Certificate passwords remain in memory. Never print recovery objects.
function Get-ActivationRecovery($State, [string] $OriginalRootsFile) {
    $version = Get-StateValue $State 'version'
    $url = Get-StateValue $State 'listenUrl'
    $access = Get-StateValue $State 'fileAccess'
    $tls = Get-StateValue $State 'certificateMode'
    $network = Get-StateValue $State 'networkProfile'
    $guardian = Get-StateValue $State 'guardianEnabled'
    $automatic = Get-StateValue $State 'autoStart'
    if (-not $version -or $guardian -isnot [bool] -or $automatic -isnot [bool] -or
        $access -notin @('restricted','full','whitelist') -or ($access -eq 'whitelist' -and -not $OriginalRootsFile) -or
        $network -notin @('local','lan') -or $tls -notin @('none','custom','self-signed') -or
        -not $url -or ([uri]$url).Port -lt 1 -or $url -cne (Get-ListenUrl $network $tls ([uri]$url).Port)) {
        throw 'Cannot verify the recorded Windows activation settings.'
    }
    if ($access -ne 'whitelist') { $OriginalRootsFile = $null }
    $result = @{
        Version = $version; ListenUrl = $url; Guardian = $guardian; Automatic = $automatic
        Access = $access; Roots = $OriginalRootsFile; Pfx = $null; Password = $null; Digest = $null
    }
    if ($tls -ne 'none') {
        $config = Join-Path (Get-VersionRoot $version) 'server\appsettings.host.json'
        $current = (Get-Content -LiteralPath $config -Raw -Encoding UTF8 -ErrorAction Stop | ConvertFrom-Json).Kestrel.Certificates.Default
        $result.Pfx = Join-Path $DataRoot 'server\certificates\bootstrap.pfx'
        if ($current.Path -ne $result.Pfx -or -not (Test-UsablePfxCertificate $result.Pfx $current.Password)) {
            throw 'Cannot verify the installed TLS identity for recovery.'
        }
        $result.Password = $current.Password
        $result.Digest = (Get-FileHash -LiteralPath $result.Pfx -Algorithm SHA256 -ErrorAction Stop).Hash
    }
    return $result
}

function Restore-PreviousActivation($Recovery) {
    # These local variables are consumed by Invoke-ServicesInstaller, in place
    # of the failed request's listener, access policy and service selection.
    $GuardianSelected = $Recovery.Guardian
    $AutoStartSelected = $Recovery.Automatic
    $ServerPort = ([uri]$Recovery.ListenUrl).Port
    $FileAccess = $Recovery.Access
    $FileRootsFile = $Recovery.Roots
    $AddFirewallRule = $false
    $CertificateMode = 'none'
    $CertificatePath = $Recovery.Pfx
    $CertificatePassword = $Recovery.Password
    if ($CertificatePath) {
        $CertificateMode = 'custom'
        if ((Get-FileHash -LiteralPath $CertificatePath -Algorithm SHA256 -ErrorAction Stop).Hash -cne $Recovery.Digest) {
            throw 'The installed TLS identity changed during activation.'
        }
    }
    Set-CurrentVersion $Recovery.Version
    Invoke-ServicesInstaller $Recovery.Version $Recovery.ListenUrl
    if (-not (Test-LoopbackHealth $Recovery.ListenUrl $Recovery.Version)) {
        throw 'Previous service payload or listener failed verification.'
    }
}

function Open-ActivationRecord([string] $Digest) {
    return [RelaxKonOS.StoppedDatabases]::OpenVerifiedRecord((Get-InstallStatePath),$Digest)
}

function Switch-InstalledVersion([string] $Candidate, [string] $ListenUrl, $Recovery) {
    if ($Recovery.RecordDigest -cnotmatch '\A[0-9A-F]{64}\z') { throw 'Missing activation record digest.' }
    $publishing = $false
    try {
        Stop-RelaxKonOSServices
        Set-CurrentVersion $Candidate
        Invoke-ServicesInstaller $Candidate $ListenUrl
        if (-not (Test-LoopbackHealth $ListenUrl $Candidate)) {
            throw 'Candidate service payload or listener failed verification.'
        }
        $next = [ordered]@{
            schemaVersion = 1; installed = $true; mode = $Mode; installationId = $installationId
            version = $Candidate; previousVersion = $Recovery.Version; installedAtUtc = [DateTime]::UtcNow.ToString('O')
            installRoot = $InstallRoot; dataRoot = $DataRoot; networkProfile = $NetworkProfile; listenUrl = $ListenUrl
            certificateMode = $CertificateMode; fileAccess = $FileAccess; guardianEnabled = $GuardianSelected; autoStart = $AutoStartSelected
        }
        $publishing = $true
        Write-InstallationFile (Get-InstallStatePath) $next $Mode -PriorDigest $Recovery.RecordDigest
    } catch {
        $failure = $_.Exception.Message
        # The new record may already be visible if final read-back failed.
        # Restore only while the exact previous record is still held open.
        try { $originalFile = Open-ActivationRecord $Recovery.RecordDigest }
        catch { throw "Activation of $Candidate failed. Cannot verify previous installation record. Inspect the active payload before retrying." }
        if ($publishing) { $failure = 'Installation record publication failed.' }
        try {
            Stop-RelaxKonOSServices
            Restore-PreviousActivation $Recovery
        } catch {
            throw "Activation of $Candidate failed. Recovery of $($Recovery.Version) was not verified. $($_.Exception.Message)"
        } finally { $originalFile.Dispose() }
        throw "Activation of $Candidate failed. Version $($Recovery.Version) passed recovery checks. $failure"
    }
    # Registration follows a committed version. A registry failure must not revert the payload.
    Set-PersonalStartup $next
}

if ($Mode -notin @('windowsSystem', 'windowsUser')) { throw 'Unsupported Windows installation mode.' }
if ($Mode -eq 'windowsUser') {
    if (Test-Administrator) { throw 'Personal mode must be installed without elevation.' }
    if (-not $InstallerBoundParameters.ContainsKey('InstallRoot')) { $InstallRoot = Join-Path $env:LOCALAPPDATA 'RelaxKonOS-Personal\program' }
    if (-not $InstallerBoundParameters.ContainsKey('DataRoot')) { $DataRoot = Join-Path $env:LOCALAPPDATA 'RelaxKonOS-Personal\data' }
    foreach ($root in @($InstallRoot, $DataRoot)) {
        if (-not [IO.Path]::GetFullPath($root).StartsWith(([IO.Path]::GetFullPath($env:LOCALAPPDATA).TrimEnd('\') + '\'), [StringComparison]::OrdinalIgnoreCase)) { throw 'Personal roots must be inside LocalAppData.' }
    }
}
if ($Action -ne 'install' -and $Action -ne 'upgrade' -and -not $NonInteractive) {
    throw "Action $Action requires -NonInteractive; the deployment launcher drives upgrade, repair and rollback."
}

if ($Mode -eq 'windowsSystem' -and -not (Test-Administrator)) {
    if ($NonInteractive) {
        # A remote SSH session cannot answer a UAC prompt, so this is a hard preflight failure.
        throw 'Windows System Mode requires an elevated administrator session; run the launcher from an elevated SSH account.'
    }
    Write-Host $M.elevation
    $elevationArguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Quote-Argument $PSCommandPath), '-Language', $Language,
        '-Action', $Action, '-Mode', $Mode, '-InstallRoot', (Quote-Argument $InstallRoot), '-DataRoot', (Quote-Argument $DataRoot),
        '-NetworkProfile', $NetworkProfile, '-ServerPort', $ServerPort, '-CertificateMode', $CertificateMode, '-FileAccess', $FileAccess)
    if ($PSBoundParameters.ContainsKey('GuardianEnabled')) { $elevationArguments += @('-GuardianEnabled', $GuardianEnabled) }
    if ($BundlePath) { $elevationArguments += @('-BundlePath', (Quote-Argument $BundlePath)) }
    if ($ReleaseUri) { $elevationArguments += @('-ReleaseUri', (Quote-Argument $ReleaseUri)) }
    if ($ReleaseSha256) { $elevationArguments += @('-ReleaseSha256', $ReleaseSha256) }
    if ($ReleaseCatalogBaseUri) { $elevationArguments += @('-ReleaseCatalogBaseUri', (Quote-Argument $ReleaseCatalogBaseUri)) }
    if ($FileRootsFile) { $elevationArguments += @('-FileRootsFile', (Quote-Argument $FileRootsFile)) }
    if ($CertificatePath) { $elevationArguments += @('-CertificatePath', (Quote-Argument $CertificatePath)) }
    if ($CertificatePasswordFile) { $elevationArguments += @('-CertificatePasswordFile', (Quote-Argument $CertificatePasswordFile)) }
    elseif ($CertificatePassword) { $elevationArguments += @('-CertificatePassword', (Quote-Argument $CertificatePassword)) }
    if ($SelfSignedIdentities) { $elevationArguments += @('-SelfSignedIdentities', (Quote-Argument $SelfSignedIdentities)) }
    if ($ExpectedInstallationId) { $elevationArguments += @('-ExpectedInstallationId', $ExpectedInstallationId) }
    if ($NonInteractive) { $elevationArguments += '-NonInteractive' }
    $powerShellExecutable = Join-Path $PSHOME 'powershell.exe'
    if (-not (Test-Path -LiteralPath $powerShellExecutable)) { $powerShellExecutable = (Get-Command pwsh -ErrorAction Stop).Source }
    $process = Start-Process -FilePath $powerShellExecutable -ArgumentList ($elevationArguments -join ' ') -Verb RunAs -Wait -PassThru
    exit $process.ExitCode
}

if ($CertificatePasswordFile) {
    if (-not (Test-Path -LiteralPath $CertificatePasswordFile -PathType Leaf)) { throw 'CertificatePasswordFile does not exist.' }
    $CertificatePassword = [IO.File]::ReadAllText($CertificatePasswordFile, [Text.UTF8Encoding]::new($false))
}

# The bootstrap scripts must also run before an installation exists. Hold
# the named handle across preflight, confirmation, service changes and cleanup.
# Do not wait on a stale plan or admit a reentrant invocation on this thread.
$leaseScope = if ($Mode -eq 'windowsSystem') { 'System' } else { [Security.Principal.WindowsIdentity]::GetCurrent().User.Value }
$createdLease = $false
$retainedIdentityHandle = $null
$deploymentLease = [Threading.Mutex]::new($false, "Global\RelaxKonOS.Deployment.$leaseScope", [ref]$createdLease)
try {
if (-not $createdLease) { throw 'Another RelaxKonOS deployment is in progress.' }

$InstallRoot = [IO.Path]::GetFullPath($InstallRoot)
$DataRoot = [IO.Path]::GetFullPath($DataRoot)
. (Join-Path $PSScriptRoot '..\windows\RelaxKonOSDatabaseRecovery.ps1')
$activeDigest = $null
$existingState = Read-InstallState ([ref]$activeDigest)
if ($Mode -eq 'windowsSystem') {
    $renewal = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSCertificateRenewal'" -ErrorAction Stop
    if ($renewal) {
        if ($Action -eq 'install' -or -not $existingState -or $renewal.StartName -ne 'NT AUTHORITY\LocalService') {
            throw 'Unexpected certificate renewal service.'
        }
        $installedServer = Join-Path (Get-VersionRoot (Get-StateValue $existingState 'version')) 'server\RelaxKonOS.Server.exe'
        if ($renewal.PathName -cne ('"' + $installedServer + '" certificate-renewal-worker')) {
            throw 'Certificate renewal service belongs to a different payload.'
        }
    }
    $subscription = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSSubscriptionRefresh'" -ErrorAction Stop
    if ($subscription) {
        if ($Action -eq 'install' -or -not $existingState -or $subscription.StartName -ne 'NT AUTHORITY\LocalService') {
            throw 'Unexpected subscription refresh service.'
        }
        $installedServer = Join-Path (Get-VersionRoot (Get-StateValue $existingState 'version')) 'server\RelaxKonOS.Server.exe'
        if ($subscription.PathName -cne ('"' + $installedServer + '" subscription-refresh-worker')) {
            throw 'Subscription refresh service belongs to a different payload.'
        }
    }
    $tunnelWatch = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSTunnelWatch'" -ErrorAction Stop
    if ($tunnelWatch) {
        if ($Action -eq 'install' -or -not $existingState -or $tunnelWatch.StartName -ne 'NT AUTHORITY\LocalService') {
            throw 'Unexpected tunnel watch service.'
        }
        $installedServer = Join-Path (Get-VersionRoot (Get-StateValue $existingState 'version')) 'server\RelaxKonOS.Server.exe'
        if ($tunnelWatch.PathName -cne ('"' + $installedServer + '" tunnel-watch-worker')) {
            throw 'Tunnel watch service belongs to a different payload.'
        }
    }
}
if ($Mode -eq 'windowsSystem' -and $Action -ne 'install' -and
    (Test-Path -LiteralPath (Join-Path $DataRoot 'guardian\handoff.json') -ErrorAction Stop)) {
    throw 'Finish the pending Guardian handoff before changing the installation.'
}

# Upgrade, repair and rollback continue an existing installation: parameters the caller did not
# explicitly set are inherited from the recorded installation instead of silently reset to defaults.
function Resolve-Setting([string] $Name, $Explicit, $Recorded, $Default) {
    if ($script:InstallerBoundParameters.ContainsKey($Name)) { return $Explicit }
    if ($null -ne $Recorded -and -not [string]::IsNullOrWhiteSpace([string]$Recorded)) { return $Recorded }
    return $Default
}

if ($Action -eq 'install') {
    if ($existingState -and (Get-StateValue $existingState 'installed') -eq $true) {
        throw 'RelaxKonOS is already installed on this host; use -Action upgrade or -Action repair.'
    }
    $retainedIdentityHandle = Open-RetainedIdentity $existingState
} else {
    if (-not $existingState -or (Get-StateValue $existingState 'installed') -ne $true) {
        throw "RelaxKonOS is not installed on this host; -Action $Action is not available."
    }
    if ((Get-StateValue $existingState 'installRoot') -ne $InstallRoot -or
        (Get-StateValue $existingState 'dataRoot') -ne $DataRoot) {
        throw 'The installation record belongs to different install/data directories; pass the recorded directories explicitly.'
    }
    $recordedInstallationId = Get-StateValue $existingState 'installationId'
    if ($ExpectedInstallationId) {
        if (-not $recordedInstallationId) { throw 'The host has no managed installation id to compare against.' }
        if ($recordedInstallationId -ne $ExpectedInstallationId) { throw 'The host installation id does not match the request.' }
    }
}

if ($Action -ne 'install' -and (Get-StateValue $existingState 'guardianEnabled') -isnot [bool]) {
    throw 'The installation record lacks Guardian selection; redeploy using the current installation contract.'
}
# The command line carries "true"/"false" strings. Resolve them into real booleans in new
# variables: assigning the comparison back into a [string]-typed parameter re-coerces the value to
# "False"/"True", and a non-empty string is truthy. That made -GuardianEnabled false behave as
# enabled (aborting Windows personal mode) and would silently force auto-start on.
$AutoStartSelected = [string](Resolve-Setting 'AutoStart' $AutoStart (Get-StateValue $existingState 'autoStart') $true) -eq 'true'
$GuardianSelected = [string](Resolve-Setting 'GuardianEnabled' $GuardianEnabled (Get-StateValue $existingState 'guardianEnabled') ($Mode -ne 'windowsUser')) -eq 'true'
if ($Mode -eq 'windowsUser' -and $GuardianSelected) { throw 'Guardian is unavailable in Windows personal mode.' }
$NetworkProfile = Resolve-Setting 'NetworkProfile' $NetworkProfile (Get-StateValue $existingState 'networkProfile') 'local'
$CertificateMode = Resolve-Setting 'CertificateMode' $CertificateMode (Get-StateValue $existingState 'certificateMode') 'none'
$FileAccess = Resolve-Setting 'FileAccess' $FileAccess (Get-StateValue $existingState 'fileAccess') 'restricted'
$ServerPort = Resolve-Setting 'ServerPort' $ServerPort $null 5000
if (-not $PSBoundParameters.ContainsKey('ServerPort')) {
    $recordedListenUrl = Get-StateValue $existingState 'listenUrl'
    if ($recordedListenUrl) {
        try { $ServerPort = ([Uri]$recordedListenUrl).Port } catch { $ServerPort = 5000 }
    }
}

$installationId = if ($existingState) { Get-StateValue $existingState 'installationId' } else { $null }
if (-not $installationId) { $installationId = New-InstallationId }

# Preserve existing TLS material during ordinary maintenance. An upgrade that first enables
# TLS must generate its requested certificate because an HTTP installation has no PFX to reuse.
$recordedCertificateMode = Get-StateValue $existingState 'certificateMode'
$enablingSelfSignedTls = $Action -eq 'upgrade' -and
    $PSBoundParameters.ContainsKey('CertificateMode') -and $CertificateMode -eq 'self-signed' -and
    ([string]::IsNullOrWhiteSpace([string]$recordedCertificateMode) -or $recordedCertificateMode -eq 'none')
if ($Action -ne 'install' -and $CertificateMode -ne 'none' -and -not $PSBoundParameters.ContainsKey('CertificatePath') -and
    -not $enablingSelfSignedTls -and
    -not ($Action -eq 'repair' -and $PSBoundParameters.ContainsKey('CertificateMode') -and $CertificateMode -eq 'self-signed')) {
    $installedCertificate = Join-Path $DataRoot 'server\certificates\bootstrap.pfx'
    if (-not (Test-Path -LiteralPath $installedCertificate -PathType Leaf)) {
        throw 'The installed TLS certificate is missing; reinstall is required.'
    }
    $recordedCertificatePassword = $null
    $activeVersion = Get-StateValue $existingState 'version'
    if ($activeVersion) {
        $activeHostConfig = Join-Path (Get-VersionRoot $activeVersion) 'server\appsettings.host.json'
        if (Test-Path -LiteralPath $activeHostConfig -PathType Leaf) {
            try {
                $activeSettings = Get-Content -LiteralPath $activeHostConfig -Raw -Encoding UTF8 | ConvertFrom-Json
                $recordedCertificatePassword = $activeSettings.Kestrel.Certificates.Default.Password
            } catch { $recordedCertificatePassword = $null }
        }
    }
    if ([string]::IsNullOrWhiteSpace([string]$recordedCertificatePassword)) {
        throw 'The installed TLS certificate password is missing; reinstall is required.'
    }
    $CertificateMode = 'custom'
    $CertificatePath = $installedCertificate
    $CertificatePassword = [string]$recordedCertificatePassword
}

$temporaryDirectory = $null
$maintenancePolicyDirectory = $null
try {
    $originalRootsFile = $null
    $reuseRoots = $Action -ne 'install' -and $FileAccess -eq 'whitelist' -and -not $FileRootsFile
    $switching = $Action -in @('upgrade', 'rollback')
    if ($reuseRoots -or ($switching -and (Get-StateValue $existingState 'fileAccess') -eq 'whitelist')) {
        $policyPath = if ($Mode -eq 'windowsUser') {
            $ownerSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
            Join-Path $env:ProgramFiles ('RelaxKonOS-Personal\' + $ownerSid + '\helper.json')
        } else { Join-Path $DataRoot 'privileged-helper\helper.json' }
        $policy = Get-Content -LiteralPath $policyPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if (-not $policy.fileAllowedRoots -or $policy.fileAllowedRoots.Count -eq 0) { throw 'The installed whitelist is missing; repair it before configuring.' }
        $maintenancePolicyDirectory = Join-Path $DataRoot ('maintenance-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $maintenancePolicyDirectory | Out-Null
        $originalRootsFile = Join-Path $maintenancePolicyDirectory 'file-roots.json'
        [IO.File]::WriteAllText($originalRootsFile, (ConvertTo-Json -InputObject @($policy.fileAllowedRoots)), [Text.UTF8Encoding]::new($false))
        if ($reuseRoots) { $FileRootsFile = $originalRootsFile }
    }
    if ($switching) {
        $recovery = Get-ActivationRecovery $existingState $originalRootsFile
        $recovery.RecordDigest = $activeDigest
    }
    # --- resolve the release payload -----------------------------------------------------------------
    $manifest = $null
    $targetVersion = $null
    if ($Action -in @('install', 'upgrade')) {
        if (-not $BundlePath -and -not $ReleaseUri) {
            if ($NonInteractive) { throw 'A bundle or release URI is required for install and upgrade.' }
            $source = Read-Host $M.source
            if ([string]::IsNullOrWhiteSpace($source)) { $source = '1' }
            if ($source -eq '2') { $BundlePath = Read-Required $M.local }
            elseif ($source -eq '3') { $ReleaseUri = Read-Required $M.remote; $ReleaseSha256 = Read-Required $M.hash }
            elseif ($source -ne '1') { throw 'Invalid source selection.' }
        }
        if (-not $BundlePath -and -not $ReleaseUri) {
            $runtime = Get-CurrentRuntime
            $catalogUri = $ReleaseCatalogBaseUri.TrimEnd('/') + "/$runtime.json"
            try { $releaseDescriptor = Invoke-RestMethod -Uri $catalogUri } catch { throw "Could not load the default release descriptor: $catalogUri" }
            if ($releaseDescriptor.schemaVersion -ne 1 -or $releaseDescriptor.packageKind -ne 'server' -or $releaseDescriptor.runtime -ne $runtime -or $releaseDescriptor.url -notmatch '^https://' -or $releaseDescriptor.sha256 -notmatch '^[A-Fa-f0-9]{64}$') {
                throw 'The default release descriptor is invalid.'
            }
            $ReleaseUri = $releaseDescriptor.url
            $ReleaseSha256 = $releaseDescriptor.sha256
        }
        if ([bool]$BundlePath -eq [bool]$ReleaseUri) { throw 'Specify exactly one of BundlePath or ReleaseUri.' }

        if ($ReleaseUri) {
            if ($ReleaseSha256 -notmatch '^[A-Fa-f0-9]{64}$') { throw 'ReleaseSha256 is required for an online release and must be a SHA-256 value.' }
            $temporaryDirectory = Join-Path ([IO.Path]::GetTempPath()) ('RelaxKonOS-install-' + [Guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $temporaryDirectory | Out-Null
            $archive = Join-Path $temporaryDirectory 'release.zip'
            Invoke-WebRequest -Uri $ReleaseUri -OutFile $archive
            $actualHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
            if (-not $actualHash.Equals($ReleaseSha256, [StringComparison]::OrdinalIgnoreCase)) { throw 'Release ZIP SHA-256 verification failed.' }
            $BundlePath = Join-Path $temporaryDirectory 'bundle'
            Expand-Archive -LiteralPath $archive -DestinationPath $BundlePath
        }

        $BundlePath = [IO.Path]::GetFullPath($BundlePath)
        if (Test-Path -LiteralPath $BundlePath -PathType Leaf) {
            if ([IO.Path]::GetExtension($BundlePath) -ne '.zip') { throw 'A local release file must be a ZIP archive.' }
            $temporaryDirectory = Join-Path ([IO.Path]::GetTempPath()) ('RelaxKonOS-offline-' + [Guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path $temporaryDirectory | Out-Null
            Expand-Archive -LiteralPath $BundlePath -DestinationPath $temporaryDirectory
            $BundlePath = $temporaryDirectory
        }
        if (-not (Test-Path -LiteralPath $BundlePath -PathType Container)) { throw 'BundlePath must be a release directory or ZIP archive.' }
        $manifestPath = Join-Path $BundlePath 'manifest.json'
        if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw 'The release bundle must contain manifest.json.' }
        $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
        $runtime = Get-CurrentRuntime
        if ($manifest.schemaVersion -ne 1 -or $manifest.packageKind -ne 'server' -or $manifest.runtime -ne $runtime -or -not $manifest.payload.windows) {
            throw "This release package is not compatible with $runtime."
        }
        if ([string]::IsNullOrWhiteSpace([string]$manifest.version)) { throw 'The release manifest has no version.' }
        $targetVersion = [string]$manifest.version
    } else {
        $targetVersion = if ($Action -eq 'rollback') { Get-StateValue $existingState 'previousVersion' } else { Get-StateValue $existingState 'version' }
        if (-not $targetVersion) { throw "There is no recorded version for -Action $Action." }
    }

    if ($Mode -eq 'windowsSystem') {
        if ($Action -in @('install', 'upgrade')) {
            $candidate = Resolve-ContainedPath $BundlePath $manifest.payload.windows.server
            Assert-ActivationPayloads (Split-Path -Parent $candidate)
        } elseif ($Action -eq 'repair' -and $BundlePath) {
            Assert-ActivationPayloads (Resolve-ContainedPath $BundlePath 'payload\windows\server')
        } else {
            Assert-ActivationPayloads (Join-Path (Get-VersionRoot $targetVersion) 'server')
        }
    }
    $effectiveListenUrl = Get-ListenUrl $NetworkProfile $CertificateMode $ServerPort
    if ($Mode -eq 'windowsSystem' -and $Action -ne 'install') {
        . (Join-Path $PSScriptRoot '..\windows\RelaxKonOSDeploymentVerification.ps1')
        Assert-ExistingServiceBindings (Get-VersionRoot (Get-StateValue $existingState 'version')) (Get-StateValue $existingState 'listenUrl') $false
    }
    if ($Action -in @('install', 'upgrade')) {
        if ($NetworkProfile -eq 'lan') { Write-Warning $M.lan }
        if ($FileAccess -eq 'whitelist' -and -not $FileRootsFile) {
            if ($NonInteractive) { throw 'FileRootsFile is required for whitelist access.' }
            $FileRootsFile = Read-Required 'Whitelist JSON file'
        }
        if ($FileAccess -eq 'full') { Write-Warning 'Full file access permits privileged operations across every local volume.' }
        if ($CertificateMode -eq 'custom' -and -not (Test-UsablePfxCertificate $CertificatePath $CertificatePassword)) {
            throw 'The supplied PFX certificate is invalid, expired, missing a private key, or its password is incorrect.'
        }
        if ($CertificateMode -eq 'self-signed' -and [string]::IsNullOrWhiteSpace($SelfSignedIdentities)) { $SelfSignedIdentities = 'localhost' }
        if (-not $NonInteractive) {
            $network = Read-Host $M.network
            if ($network) {
                $selectedNetwork = @{ '1' = 'local'; '2' = 'lan' }[$network]
                if (-not $selectedNetwork) { throw 'Invalid network selection.' }
                $NetworkProfile = $selectedNetwork
                $effectiveListenUrl = Get-ListenUrl $NetworkProfile $CertificateMode $ServerPort
            }
            $access = Read-Host $M.file
            if ($access) {
                $selectedAccess = @{ '1' = 'restricted'; '2' = 'whitelist'; '3' = 'full' }[$access]
                if (-not $selectedAccess) { throw 'Invalid file-access selection.' }
                $FileAccess = $selectedAccess
            }
            if ($FileAccess -eq 'whitelist' -and -not $FileRootsFile) { $FileRootsFile = Read-Required 'Whitelist JSON file' }
            if ((Read-Host $M.confirm) -match '^(n|no)$') { return }
        }
        if ($Action -eq 'install') {
            # Release verification and interactive prompts can outlive the original check.
            $currentRecord = Read-InstallState
            if (($currentRecord | ConvertTo-Json -Depth 8 -Compress) -cne ($existingState | ConvertTo-Json -Depth 8 -Compress)) {
                throw 'Installation record changed during release verification.'
            }
            if (!$currentRecord) { Assert-NewServerStore $DataRoot }
            $reattach = $false
            if ($Mode -eq 'windowsSystem') {
                . (Join-Path $PSScriptRoot '..\windows\RelaxKonOSDeploymentVerification.ps1')
                Assert-ExistingServiceBindings (Get-VersionRoot $targetVersion) $effectiveListenUrl $true
                $handoffFile = Join-Path $DataRoot 'guardian\handoff.json'
                $reattach = Test-Path -LiteralPath $handoffFile -PathType Leaf -ErrorAction Stop
                $service = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'" -ErrorAction Stop
                if ($reattach) {
                    $saved = [IO.File]::ReadAllText($handoffFile) | ConvertFrom-Json -ErrorAction Stop
                    if (-not $GuardianSelected -or -not $AutoStartSelected -or -not $service -or
                        $saved.installRoot -ne $InstallRoot -or $saved.dataRoot -ne $DataRoot -or $saved.version -cne $targetVersion) {
                        throw 'Reinstall with the retained Guardian version, roots and automatic startup.'
                    }
                } elseif ($service) { throw 'Cannot replace a Guardian service without its handoff record.' }
            }
            if ($existingState -and $existingState.purgeDatabaseSha256) {
                try { Invoke-StoppedDatabaseRecovery $DataRoot $Mode $existingState }
                catch { throw 'Missing or changed stopped databases. Restore the matching database set before reinstalling.' }
            }
            New-Item -ItemType Directory -Path (Get-VersionsRoot) -Force | Out-Null
            Copy-ReleasePayload $BundlePath $manifest $targetVersion -ReplacePublishedVersion | Out-Null
            Set-CurrentVersion $targetVersion
            Invoke-ServicesInstaller $targetVersion $effectiveListenUrl
        } else {
            $previousVersion = Get-StateValue $existingState 'version'
            New-Item -ItemType Directory -Path (Get-VersionsRoot) -Force | Out-Null
            Copy-ReleasePayload $BundlePath $manifest $targetVersion | Out-Null
            # Carry the production token key and TLS material forward before the services installer
            # can regenerate them, which would invalidate every active client session.
            Copy-HostConfig $previousVersion $targetVersion
            Switch-InstalledVersion $targetVersion $effectiveListenUrl $recovery
            Write-Host "$($M.done) $effectiveListenUrl" -ForegroundColor Green
            exit 0
        }
    } elseif ($Action -eq 'configure') {
        $originalFileAccess = Get-StateValue $existingState 'fileAccess'
        $originalPolicyPath = if ($Mode -eq 'windowsUser') {
            $ownerSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
            Join-Path $env:ProgramFiles ('RelaxKonOS-Personal\' + $ownerSid + '\helper.json')
        } else { Join-Path $DataRoot 'privileged-helper\helper.json' }
        $originalRoots = @((Get-Content -LiteralPath $originalPolicyPath -Raw -Encoding UTF8 | ConvertFrom-Json).fileAllowedRoots)
        try {
            Stop-RelaxKonOSServices
            Invoke-ServicesInstaller $targetVersion $effectiveListenUrl
            if (-not (Test-LoopbackHealth $effectiveListenUrl $targetVersion)) { throw 'Configured Server is unhealthy.' }
        } catch {
            $configurationError = $_
            $GuardianSelected = (Get-StateValue $existingState 'guardianEnabled') -eq $true
            $FileAccess = $originalFileAccess
            $FileRootsFile = $null
            if ($FileAccess -eq 'whitelist') {
                if (-not $maintenancePolicyDirectory) {
                    $maintenancePolicyDirectory = Join-Path $DataRoot ('maintenance-' + [guid]::NewGuid().ToString('N'))
                    New-Item -ItemType Directory -Path $maintenancePolicyDirectory | Out-Null
                }
                $FileRootsFile = Join-Path $maintenancePolicyDirectory 'previous-roots.json'
                [IO.File]::WriteAllText($FileRootsFile, (ConvertTo-Json -InputObject @($originalRoots)), [Text.UTF8Encoding]::new($false))
            }
            $AutoStartSelected = (Get-StateValue $existingState 'autoStart') -eq $true
            $ServerPort = ([Uri](Get-StateValue $existingState 'listenUrl')).Port
            Stop-RelaxKonOSServices
            Invoke-ServicesInstaller $targetVersion (Get-StateValue $existingState 'listenUrl')
            if (-not (Test-LoopbackHealth (Get-StateValue $existingState 'listenUrl') $targetVersion)) { throw "Configuration failed and recovery requires attention: $configurationError" }
            throw "Configuration failed; previous settings restored: $configurationError"
        }
    } elseif ($Action -eq 'repair') {
        if ($BundlePath) {
            $repairManifest = Get-Content -LiteralPath (Join-Path $BundlePath 'manifest.json') -Raw | ConvertFrom-Json
            if (-not $repairManifest.files -or @($repairManifest.files).Count -eq 0) { throw 'Repair package requires a complete file inventory.' }
            if (-not $RestorePayload -or $repairManifest.version -ne $targetVersion -or $repairManifest.packageKind -ne 'server' -or $repairManifest.runtime -ne (Get-CurrentRuntime)) { throw 'Repair package must match the installed version and architecture.' }
            foreach ($item in $repairManifest.files) {
                $source = Resolve-ContainedPath $BundlePath $item.path
                if ((Get-Item -LiteralPath $source).Length -ne $item.length -or (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $item.sha256) { throw 'Repair package inventory mismatch.' }
            }
            Stop-RelaxKonOSServices
            $versionRoot = Get-VersionRoot $targetVersion
            foreach ($item in $repairManifest.files) {
                if ($item.path -notmatch '^payload/windows/(server|guardian|privileged-helper)/(.+)$') { continue }
                $relative = $Matches[1] + '\' + $Matches[2]
                $destination = Resolve-ContainedPath $versionRoot $relative
                $ancestor = $destination
                while ($ancestor -and $ancestor.StartsWith([IO.Path]::GetFullPath($versionRoot), [StringComparison]::OrdinalIgnoreCase)) {
                    if ((Test-Path -LiteralPath $ancestor) -and ((Get-Item -LiteralPath $ancestor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Repair must not traverse persistent data links.' }
                    $ancestor = [IO.Path]::GetDirectoryName($ancestor)
                }
                if ((Test-Path -LiteralPath $destination) -and ((Get-Item -LiteralPath $destination -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe repair destination.' }
                New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
                Copy-Item -LiteralPath (Resolve-ContainedPath $BundlePath $item.path) -Destination $destination -Force
            }
        }
        Set-CurrentVersion $targetVersion
        Invoke-ServicesInstaller $targetVersion $effectiveListenUrl
    } elseif ($Action -eq 'rollback') {
        $fromVersion = Get-StateValue $existingState 'version'
        # The target version directory still holds the host config it was installed with, so the
        # token key has to be overwritten with the live one to keep active sessions valid.
        Copy-HostConfig $fromVersion $targetVersion -Force
        Switch-InstalledVersion $targetVersion $effectiveListenUrl $recovery
        Write-Host "$($M.done) $effectiveListenUrl" -ForegroundColor Green
        exit 0
    }

    if (-not (Test-LoopbackHealth $effectiveListenUrl $targetVersion)) { throw 'The server did not pass its health check.' }
    Write-InstallState ([ordered]@{
        schemaVersion = 1; installed = $true; mode = $Mode; installationId = $installationId
        version = $targetVersion; previousVersion = (Get-StateValue $existingState 'previousVersion'); installedAtUtc = [DateTime]::UtcNow.ToString('O')
        installRoot = $InstallRoot; dataRoot = $DataRoot; networkProfile = $NetworkProfile; listenUrl = $effectiveListenUrl
        certificateMode = $CertificateMode; fileAccess = $FileAccess; guardianEnabled = $GuardianSelected; autoStart = $AutoStartSelected
    })
    if ($Action -eq 'install' -and $reattach) { [IO.File]::Delete($handoffFile) }
    Write-Host $M.health -ForegroundColor Green
    Write-Host "$($M.done) $effectiveListenUrl" -ForegroundColor Green
}
finally {
    if ($maintenancePolicyDirectory -and (Test-Path -LiteralPath $maintenancePolicyDirectory)) {
        if ([IO.Path]::GetFullPath((Split-Path -Parent $maintenancePolicyDirectory)) -ne [IO.Path]::GetFullPath($DataRoot)) { throw 'Maintenance fixture escaped the data root.' }
        Remove-Item -LiteralPath $maintenancePolicyDirectory -Recurse -Force
    }
    if ($temporaryDirectory -and (Test-Path -LiteralPath $temporaryDirectory)) { Remove-Item -LiteralPath $temporaryDirectory -Recurse -Force }
}
} finally {
    if ($retainedIdentityHandle) { $retainedIdentityHandle.Dispose() }
    $deploymentLease.Dispose()
}
