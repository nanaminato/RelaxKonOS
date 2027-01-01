[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [ValidateSet('auto', 'zh-CN', 'en-US', 'ja-JP')]
    [string] $Language = 'auto',
    [ValidateSet('windowsSystem', 'windowsUser')]
    [string] $Mode = 'windowsSystem',
    [string] $InstallRoot = (Join-Path $env:ProgramFiles 'RelaxKonOS'),
    [string] $DataRoot = (Join-Path $env:ProgramData 'RelaxKonOS'),
    [switch] $RemoveData,
    [string] $RemoveComponents = '',
    [string] $GitAuthorizations = '',
    [string] $ProxyAuthorizations = '',
    [string] $TunnelAuthorizations = '',
    [string] $BackupAuthorizations = '',
    [string] $ComposeAuthorizations = '',
    [string] $DeploymentAuthorization = '',
    [string] $CertificateAuthorizations = '',
    [string] $InboundAuthorization = '',
    [string] $NginxRetentionAuthorization = '',
    [ValidatePattern('\Abkm-[0-9a-f]{64}\z')][string] $BookmarkAuthorization,
    [ValidatePattern('\Ahst-[0-9a-f]{64}\z')][string] $HistoryAuthorization,
    [ValidatePattern('^uplan-[0-9a-f]{32}$')][string] $ResumePlan,
    [switch] $KeepGuardian,
    # Deleting data is irreversible, so it requires an explicit second confirmation from the caller
    # in addition to -RemoveData.
    [switch] $ConfirmRemoveData,
    [string] $ExpectedInstallationId,
    [switch] $NonInteractive
)

$ErrorActionPreference = 'Stop'

function Select-Language {
    if ($Language -ne 'auto') { return $Language }
    $culture = [Globalization.CultureInfo]::CurrentUICulture.Name
    if ($culture -like 'ja*') { return 'ja-JP' }
    if ($culture -like 'zh*') { return 'zh-CN' }
    return 'en-US'
}

function Quote-Argument([string] $Value) { return '"' + $Value.Replace('"', '\"') + '"' }
function Test-Administrator {
    $principal = [Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if ($BookmarkAuthorization -and ($ResumePlan -or $BookmarkAuthorization -cnotmatch '\Abkm-[0-9a-f]{64}\z')) {
    throw 'Invalid bookmark authorization or retry selection.'
}
$businessTargets = @()
$approvalIds = @()
if ($BookmarkAuthorization) {
    $businessTargets += 'browser.bookmarks'
    $approvalIds += $BookmarkAuthorization
}
if ($HistoryAuthorization) {
    if ($ResumePlan -or $HistoryAuthorization -cnotmatch '\Ahst-[0-9a-f]{64}\z') {
        throw 'Invalid history authorization or retry selection.'
    }
    $businessTargets += 'browser.history'
    $approvalIds += $HistoryAuthorization
}
if ($GitAuthorizations) {
    if ($RemoveData -or $ResumePlan -or $GitAuthorizations.Length -gt 1631 -or
        $GitAuthorizations -cnotmatch '\A(gcr|ghr)-[0-9a-f]{32}-[0-9a-f]{64}(,(gcr|ghr)-[0-9a-f]{32}-[0-9a-f]{64}){0,15}\z') {
        throw 'Invalid Git approvals or uninstall mode.'
    }
    foreach ($approval in ($GitAuthorizations -split ',')) {
        $kind = if ($approval.StartsWith('gcr-')) { 'git.credentials' } else { 'git.history' }
        $target = $kind + '.' + $approval.Substring(4,32)
        if ($target -cin $businessTargets) { throw 'Duplicate Git record.' }
        $businessTargets += $target
        $approvalIds += $approval
    }
}
if ($ProxyAuthorizations) {
    if ($ResumePlan -or $ProxyAuthorizations.Length -gt 1631 -or
        $ProxyAuthorizations -cnotmatch '\A(prf|sub)-[0-9a-f]{32}-[0-9a-f]{64}(,(prf|sub)-[0-9a-f]{32}-[0-9a-f]{64}){0,15}\z') {
        throw 'Invalid proxy approvals or uninstall mode.'
    }
    foreach ($approval in ($ProxyAuthorizations -split ',')) {
        $kind = if ($approval.StartsWith('prf-')) { 'proxy.profiles' } else { 'proxy.subscriptions' }
        $target = $kind + '.' + $approval.Substring(4,32)
        if ($target -cin $businessTargets) { throw 'Duplicate proxy record.' }
        $businessTargets += $target
        $approvalIds += $approval
    }
}
if ($TunnelAuthorizations) {
    if ($ResumePlan -or $TunnelAuthorizations.Length -gt 1631 -or
        $TunnelAuthorizations -cnotmatch '\A(tpf|tdf)-[0-9a-f]{32}-[0-9a-f]{64}(,(tpf|tdf)-[0-9a-f]{32}-[0-9a-f]{64}){0,15}\z') {
        throw 'Invalid tunnel approvals or uninstall mode.'
    }
    foreach ($approval in ($TunnelAuthorizations -split ',')) {
        $kind = if ($approval.StartsWith('tpf-')) { 'tunnels.profiles' } else { 'tunnels.definitions' }
        $target = $kind + '.' + $approval.Substring(4,32)
        if ($target -cin $businessTargets) { throw 'Duplicate tunnel record.' }
        $businessTargets += $target
        $approvalIds += $approval
    }
}
if ($BackupAuthorizations) {
    if ($ResumePlan -or $RemoveData -or
        $BackupAuthorizations -cnotmatch '\Abdf-[0-9a-f]{32}-[0-9a-f]{64}(,bdf-[0-9a-f]{32}-[0-9a-f]{64}){0,15}\z') {
        throw 'Invalid definition backup approval or uninstall mode.'
    }
    foreach ($approval in ($BackupAuthorizations -split ',')) {
        $target = 'application-deployments.definition-backup.' + $approval.Substring(4,32)
        if ($target -cin $businessTargets) { throw 'Duplicate definition backup.' }
        $businessTargets += $target
        $approvalIds += $approval
    }
}
if ($ComposeAuthorizations) {
    if ($ResumePlan -or $RemoveData -or
        $ComposeAuthorizations -cnotmatch '\Acps-[0-9a-f]{32}-[0-9a-f]{64}(,cps-[0-9a-f]{32}-[0-9a-f]{64}){0,15}\z') {
        throw 'Invalid Compose source approval or uninstall mode.'
    }
    foreach ($approval in ($ComposeAuthorizations -split ',')) {
        $target = 'docker.compose-sources.' + $approval.Substring(4,32)
        if ($target -cin $businessTargets) { throw 'Duplicate Compose project.' }
        $businessTargets += $target
        $approvalIds += $approval
    }
}
if ($DeploymentAuthorization) {
    if ($ResumePlan -or $RemoveData -or
        $DeploymentAuthorization -cnotmatch '\Adpl-[0-9a-f]{32}-[0-9a-f]{64}\z') {
        throw 'Invalid retained deployment approval or uninstall mode.'
    }
    $businessTargets += 'application-deployments.instances.' + $DeploymentAuthorization.Substring(4,32)
    $approvalIds += $DeploymentAuthorization
}
if ($CertificateAuthorizations) {
    if ($ResumePlan -or $RemoveData -or
        $CertificateAuthorizations -cnotmatch '\Acrt-[0-9a-f]{32}-[0-9a-f]{64}(,crt-[0-9a-f]{32}-[0-9a-f]{64}){0,15}\z') {
        throw 'Invalid certificate approval or uninstall mode.'
    }
    foreach ($approval in ($CertificateAuthorizations -split ',')) {
        $target = 'certificates.leaves.' + $approval.Substring(4,32)
        if ($target -cin $businessTargets) { throw 'Duplicate certificate.' }
        $businessTargets += $target
        $approvalIds += $approval
    }
}
if ($InboundAuthorization) {
    if ($Mode -ne 'windowsSystem' -or $ResumePlan -or $RemoveData -or
        $InboundAuthorization -cnotmatch '\A(?:inc|inp|ins|ind|inr)-[0-9a-f]{32}-[0-9a-f]{64}\z') {
        throw 'Invalid inbound approval or uninstall mode.'
    }
    $kind = switch -CaseSensitive ($InboundAuthorization.Substring(0,3)) {
        'inp' { 'proxy.principals' }
        'ind' { 'proxy.inbound-drafts' }
        'inr' { 'proxy.inbound-retirement' }
        'ins' { 'proxy.inbound-subscriptions' }
        'inc' { 'proxy.inbound' }
    }
    $businessTargets += $kind + '.' + $InboundAuthorization.Substring(4,32)
    $approvalIds += $InboundAuthorization
}
if ($NginxRetentionAuthorization) {
    if ($ResumePlan -or $RemoveData -or
        $NginxRetentionAuthorization -cnotmatch '\Angx-[0-9a-f]{32}-[0-9a-f]{64}\z') {
        throw 'Invalid retained Nginx approval or uninstall mode.'
    }
    $businessTargets += 'webserver.nginx-retained.' + $NginxRetentionAuthorization.Substring(4,32)
    $approvalIds += $NginxRetentionAuthorization
}
if (@($businessTargets | Where-Object { $_ -cnotin 'browser.bookmarks','browser.history' }).Count -gt 16) {
    throw 'Too many selected records.'
}
$businessSelection = if ($approvalIds.Count) { $approvalIds -join ',' } else { 'none' }
$Language = Select-Language
$Text = @{
    'zh-CN' = @{ title = 'RelaxKonOS 卸载器'; elevation = '需要管理员权限，正在请求 UAC 提升。'; confirm = '删除 RelaxKonOS 服务和程序文件？[y/N]'; keepData = '保留数据目录：'; removed = '卸载完成。'; dataRemoved = '数据目录已删除。'; dataKept = '数据目录已保留。使用 -RemoveData 可同时删除。'; dataConfirm = '-RemoveData 需要同时传入 -ConfirmRemoveData 才能删除数据。'; foreign = '拒绝删除属于其他安装实例的数据目录。'; idMismatch = '宿主安装标识与请求不一致。'; unrecognized = '拒绝删除无法识别的安装目录：' }
    'en-US' = @{ title = 'RelaxKonOS Uninstaller'; elevation = 'Administrator permission is required; requesting UAC elevation.'; confirm = 'Remove RelaxKonOS services and program files? [y/N]'; keepData = 'Keeping data directory:'; removed = 'Uninstallation completed.'; dataRemoved = 'The data directory was removed.'; dataKept = 'The data directory was kept. Use -RemoveData to delete it too.'; dataConfirm = '-RemoveData requires -ConfirmRemoveData before data can be deleted.'; foreign = 'Refusing to remove data recorded for another installation.'; idMismatch = 'The host installation id does not match the request.'; unrecognized = 'Refusing to remove an unrecognised installation directory: ' }
    'ja-JP' = @{ title = 'RelaxKonOS アンインストーラー'; elevation = '管理者権限が必要です。UAC 昇格を要求します。'; confirm = 'RelaxKonOS のサービスとプログラムファイルを削除しますか？ [y/N]'; keepData = 'データディレクトリを保持します:'; removed = 'アンインストールが完了しました。'; dataRemoved = 'データディレクトリを削除しました。'; dataKept = '-RemoveData を指定しないため、データディレクトリを保持しました。'; dataConfirm = 'データを削除するには -RemoveData と -ConfirmRemoveData の両方が必要です。'; foreign = '別のインストールに記録されたデータディレクトリは削除しません。'; idMismatch = 'ホストのインストール ID がリクエストと一致しません。'; unrecognized = '認識できないインストール ディレクトリは削除しません: ' }
}[$Language]

if ($WhatIfPreference) {
    [void]$PSCmdlet.ShouldProcess($InstallRoot, 'Uninstall RelaxKonOS (clean managed components first when removing data)')
    return
}
# A DLL mapped by this PowerShell process stays locked even after all SCM services stop.
# Check the invoking process before elevation too, since it waits for the elevated child.
function Assert-UninstallerModulesDetached([string[]] $Roots) {
    $prefixes = @($Roots | ForEach-Object { [IO.Path]::GetFullPath($_).TrimEnd('\') + '\' })
    $process = [Diagnostics.Process]::GetCurrentProcess()
    try {
        foreach ($module in $process.Modules) {
            $path = [IO.Path]::GetFullPath($module.FileName)
            foreach ($prefix in $prefixes) {
                if ($path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
                    throw 'This PowerShell process has loaded installation files. Close it and run uninstall in a fresh process.'
                }
            }
        }
    } finally { $process.Dispose() }
}
$removalRoots = @($InstallRoot)
if ($RemoveData) { $removalRoots += $DataRoot }
Assert-UninstallerModulesDetached $removalRoots

if ($Mode -eq 'windowsSystem' -and -not (Test-Administrator)) {
    Write-Host $Text.elevation
    $elevationArguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Quote-Argument $PSCommandPath), '-Language', $Language,
        '-Mode', $Mode, '-InstallRoot', (Quote-Argument $InstallRoot), '-DataRoot', (Quote-Argument $DataRoot))
    if ($RemoveComponents) { $elevationArguments += @('-RemoveComponents', (Quote-Argument $RemoveComponents)) }
    if ($CertificateAuthorizations) { $elevationArguments += @('-CertificateAuthorizations', $CertificateAuthorizations) }
    if ($NginxRetentionAuthorization) { $elevationArguments += @('-NginxRetentionAuthorization', $NginxRetentionAuthorization) }
    if ($InboundAuthorization) { $elevationArguments += @('-InboundAuthorization', $InboundAuthorization) }
    if ($DeploymentAuthorization) { $elevationArguments += @('-DeploymentAuthorization', $DeploymentAuthorization) }
    if ($ComposeAuthorizations) { $elevationArguments += @('-ComposeAuthorizations', $ComposeAuthorizations) }
    if ($BackupAuthorizations) { $elevationArguments += @('-BackupAuthorizations', $BackupAuthorizations) }
    if ($TunnelAuthorizations) { $elevationArguments += @('-TunnelAuthorizations', $TunnelAuthorizations) }
    if ($GitAuthorizations) { $elevationArguments += @('-GitAuthorizations', $GitAuthorizations) }
    if ($ProxyAuthorizations) { $elevationArguments += @('-ProxyAuthorizations', $ProxyAuthorizations) }
    if ($BookmarkAuthorization) { $elevationArguments += @('-BookmarkAuthorization', $BookmarkAuthorization) }
    if ($HistoryAuthorization) { $elevationArguments += @('-HistoryAuthorization', $HistoryAuthorization) }
    if ($ResumePlan) { $elevationArguments += @('-ResumePlan', $ResumePlan) }
    if ($RemoveData) { $elevationArguments += '-RemoveData' }
    if ($KeepGuardian) { $elevationArguments += '-KeepGuardian' }
    if ($ConfirmRemoveData) { $elevationArguments += '-ConfirmRemoveData' }
    if ($ExpectedInstallationId) { $elevationArguments += @('-ExpectedInstallationId', $ExpectedInstallationId) }
    if ($NonInteractive) { $elevationArguments += '-NonInteractive' }
    if ($WhatIfPreference) { $elevationArguments += '-WhatIf' }
    $powerShellExecutable = Join-Path $PSHOME 'powershell.exe'
    if (-not (Test-Path -LiteralPath $powerShellExecutable)) { $powerShellExecutable = (Get-Command pwsh -ErrorAction Stop).Source }
    $process = Start-Process -FilePath $powerShellExecutable -ArgumentList ($elevationArguments -join ' ') -Verb RunAs -Wait -PassThru
    exit $process.ExitCode
}

# The bootstrap scripts must also run before an installation exists. Hold
# the named handle across preflight, confirmation, service changes and cleanup.
# Do not wait on a stale plan or admit a reentrant invocation on this thread.
$leaseScope = if ($Mode -eq 'windowsSystem') { 'System' } else { [Security.Principal.WindowsIdentity]::GetCurrent().User.Value }
$createdLease = $false
$deploymentLease = [Threading.Mutex]::new($false, "Global\RelaxKonOS.Deployment.$leaseScope", [ref]$createdLease)
try {
if (-not $createdLease) { throw 'Another RelaxKonOS deployment is in progress.' }

$InstallRoot = [IO.Path]::GetFullPath($InstallRoot)
$DataRoot = [IO.Path]::GetFullPath($DataRoot)
if ($InstallRoot.TrimEnd('\') -eq $DataRoot.TrimEnd('\') -or
    $InstallRoot.StartsWith($DataRoot.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -or
    $DataRoot.StartsWith($InstallRoot.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Install and data paths must not overlap.'
}
$statePath = Join-Path $DataRoot 'install-state.json'

# Directory names alone do not identify the installation across a service stop.
if (-not ('RelaxKonOS.UninstallDirectory' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace RelaxKonOS {
    public static class UninstallDirectory {
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle file, [Out] uint[] info);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true, ExactSpelling=true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, System.Text.StringBuilder path,
            uint size, uint flags);
        public static string PhysicalPath(string path) {
            using (var h = CreateFileW(path, 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero)) {
                var buffer = new System.Text.StringBuilder(32768);
                var info = new uint[13];
                if (h.IsInvalid || !GetFileInformationByHandle(h, info) || (info[0] & 0x10) == 0)
                    throw new IOException("Cannot open local directory.");
                uint count = GetFinalPathNameByHandleW(h, buffer, (uint)buffer.Capacity, 1); // VOLUME_NAME_GUID
                if (count == 0 || count >= buffer.Capacity) throw new IOException("Unresolved volume path.");
                return buffer.ToString();
            }
        }
        public static string Stamp(string path) {
            using (var h = CreateFileW(path, 0x80, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero)) {
                var info = new uint[13];
                if (h.IsInvalid || !GetFileInformationByHandle(h, info) || (info[0] & 0x410) != 0x10)
                    throw new IOException("Cannot verify a physical installation directory.");
                return string.Format("{0:x8}:{1:x8}{2:x8}", info[7], info[11], info[12]);
            }
        }
    }
}
'@
}
function Get-PhysicalDirectory([string] $Path) {
    $cursor = [IO.Path]::GetFullPath($Path)
    if ($cursor -notmatch '^[A-Za-z]:\\[^\\]' -or $cursor -ne $Path) { throw 'Invalid local directory.' }
    $stamp = [RelaxKonOS.UninstallDirectory]::Stamp($cursor)
    while ($cursor = [IO.Path]::GetDirectoryName($cursor)) {
        if ([IO.File]::GetAttributes($cursor) -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked installation ancestor.' }
    }
    return $stamp
}
function Get-FileStamp([string] $Path) {
    if ([IO.File]::GetAttributes($Path) -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked installation file.' }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256 -ErrorAction Stop).Hash
}
function Get-RemovalHash([string[]] $Fields) {
    $bytes = [Text.Encoding]::UTF8.GetBytes(($Fields -join [char]0))
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
}
function Get-DataStamp {
    $root = Get-PhysicalDirectory $DataRoot
    # Recheck both retention choices before any stop or irreversible step.
    # Enumerate names so even a dangling recovery link blocks the operation.
    if ([IO.Directory]::GetFileSystemEntries($DataRoot, 'deployment').Length) {
        $directory = Join-Path $DataRoot 'deployment'
        [void](Get-PhysicalDirectory $directory)
        if ([IO.Directory]::GetFileSystemEntries($directory, '.purge-sqlite').Length) {
            throw 'Unexpected database recovery material.'
        }
    }
    $digest = if ($removalFiles.Record) { $removalFiles.Record.OriginalDigest() } else { Get-FileStamp $statePath }
    return Get-RemovalHash @($root, (Get-PhysicalDirectory (Join-Path $DataRoot 'server')), $digest)
}
. (Join-Path $PSScriptRoot '..\windows\RelaxKonOSDatabaseRecovery.ps1')
$removalFiles = @{}
$initialData = Get-DataStamp

# The install-state file is the only authority for what this engine may remove. It must record this
# exact install root and, when the caller supplied one, the same managed installation id.
function Read-ActiveRemovalRecord([ref]$Digest) {
    try { $record = Read-BoundInstallationRecord $DataRoot $InstallRoot $Mode $Digest }
    catch { $record = $null }
    if (!$record -or !$record.installed) {
        throw 'Refusing to remove an installation without a matching active record.'
    }
    if ($ExpectedInstallationId -and $record.installationId -cne $ExpectedInstallationId) { throw $Text.idMismatch }
    return $record
}
$activeDigest = $null
$state = Read-ActiveRemovalRecord ([ref]$activeDigest)
if ((Get-DataStamp) -cne $initialData) { throw 'Installation changed while reading state.' }
$activePayload = Join-Path $InstallRoot ('versions\' + $state.version)
if (-not (Test-Path -LiteralPath (Join-Path $activePayload 'server\RelaxKonOS.Server.exe') -PathType Leaf)) {
    throw 'Active Server payload cannot be verified.'
}
$serverRoot = Join-Path $activePayload 'server'
$activeServer = Join-Path $serverRoot 'RelaxKonOS.Server.exe'
$currentLink = Join-Path $InstallRoot 'current'
function Assert-CurrentRelease {
    $current = Get-Item -LiteralPath $currentLink -Force
    if (-not ($current.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        [IO.Path]::GetFullPath([string]$current.Target).TrimEnd('\') -ne $activePayload.TrimEnd('\')) {
        throw 'Foreign current release junction.'
    }
}
function New-RetainedHostIdentity($Settings, [string] $InstallMode) {
    $identity = @{ Jwt = @{ Secret = $Settings.Jwt.Secret }
        Observability = @{ InstanceId = $Settings.Observability.InstanceId; AuditHmacKey = $Settings.Observability.AuditHmacKey } }
    if ($InstallMode -eq 'windowsSystem' -and $null -ne $Settings.EventAlerts) {
        # Keep only the public target and interval. The installer rotates the pipe key.
        $identity.EventAlerts = Get-TunnelWatchPolicy $Settings
    }
    if ($InstallMode -eq 'windowsSystem' -and $null -ne $Settings.Certificate) {
        $policy = $Settings.Certificate
        if ($policy -isnot [pscustomobject]) { throw 'Cannot retain an ambiguous certificate policy.' }
        $identity.Certificate = @{}
        foreach ($key in @('DirectoryUrl','DirectoryRootDer','ChallengeRoot','RenewalFallbackDays',
                'RenewalRetryMaxAttempts','RenewalRetryBaseDelayMinutes','VersionRetentionCount')) {
            if ($policy.PSObject.Properties[$key]) {
                $value = $policy.$key
                if ($value -isnot [string] -and $value -isnot [int] -and $value -isnot [long]) {
                    throw 'Cannot retain an ambiguous certificate setting.'
                }
                $identity.Certificate[$key] = $value
            }
        }
    }
    return $identity
}

function Read-RemovalHostIdentity {
    $file = [RelaxKonOS.StoppedDatabases]::OpenVerifiedRecord(
        (Join-Path $activePayload 'server\appsettings.host.json'), $initialHostDigest)
    try {
        return New-RetainedHostIdentity (Read-HostIdentityDocument $file) $Mode
    } finally { $file.Dispose() }
}
function Get-InstallationStamp {
    Assert-CurrentRelease
    $null = Read-RemovalHostIdentity
    return Get-RemovalHash @($Mode, $InstallRoot, $DataRoot, (Get-DataStamp), (Get-PhysicalDirectory $InstallRoot),
        (Get-PhysicalDirectory $serverRoot), (Get-FileStamp $activeServer), (Get-FileStamp (Join-Path $serverRoot 'RelaxKonOS.Server.dll')),
        $initialHostDigest)
}
$initialHostDigest = Get-FileStamp (Join-Path $serverRoot 'appsettings.host.json')
# Reject ambiguous or incomplete keys before the coordinator can stop services.
$initialInstallation = Get-InstallationStamp
function Get-ServiceStamp($Service, [string] $StartMode = $Service.StartMode) {
    return Get-RemovalHash @($Service.Name, $Service.PathName, $Service.StartName, $StartMode)
}
$registrations = @{}
$frozenServices = @{}
function Test-ServiceRegistration([string] $Name, $Service) {
    if (!$Service -or !$registrations.ContainsKey($Name)) { return $false }
    $expected = if ($frozenServices.ContainsKey($Name)) { $frozenServices[$Name].Stamp } else { $registrations[$Name] }
    return (Get-ServiceStamp $Service) -ceq $expected
}
function Set-RegistrationStart([string] $Name, [string] $Start) {
    & sc.exe config $Name start= $Start | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not configure service startup: $Name" }
}
function Suspend-Registration([string] $Name, $Registration, $Controller) {
    # An earlier crash can leave a restart queued even after a normal stop.
    # Pin the SCM object until deletion or rollback. Keep the original plan
    # revision, but require the disabled stamp for every subsequent inspection.
    $restore = switch ($Registration.StartMode) {
        'Disabled' { $null }
        'Manual' { 'demand' }
        'Auto' { if ($Registration.DelayedAutoStart) { 'delayed-auto' } else { 'auto' } }
        default { throw "Unsupported service startup: $Name" }
    }
    $hold = @{ Handle=$Controller.ServiceHandle; Restore=$restore; Stamp=(Get-ServiceStamp $Registration 'Disabled') }
    try {
        if ($hold.Handle.IsInvalid -or !(Test-ServiceRegistration $Name (Get-CimInstance Win32_Service -Filter "Name='$Name'" -ErrorAction Stop))) {
            throw "Service changed: $Name"
        }
        if ($restore) { Set-RegistrationStart $Name 'disabled' }
        $frozenServices.Add($Name, $hold)
    } catch {
        $hold.Handle.Dispose()
        throw
    }
    if (!(Test-ServiceRegistration $Name (Get-CimInstance Win32_Service -Filter "Name='$Name'" -ErrorAction Stop))) {
        throw "Service changed: $Name"
    }
}
function Restore-Registrations {
    $failed = @()
    foreach ($name in @($frozenServices.Keys)) {
        $hold = $frozenServices[$name]
        try {
            if (!$hold.Restore) { continue }
            $service = Get-CimInstance Win32_Service -Filter "Name='$name'" -ErrorAction Stop
            if (!(Test-ServiceRegistration $name $service)) { throw "Service changed: $name" }
            Set-RegistrationStart $name $hold.Restore
            $current = Get-CimInstance Win32_Service -Filter "Name='$name'" -ErrorAction Stop
            if (!$current -or (Get-ServiceStamp $current) -cne $registrations[$name] -or
                ($current.StartMode -eq 'Auto' -and [bool]$current.DelayedAutoStart -ne ($hold.Restore -eq 'delayed-auto'))) {
                throw "Service changed: $name"
            }
        } catch { $failed += $name }
        finally {
            $hold.Handle.Dispose()
            $frozenServices.Remove($name)
        }
    }
    if ($failed.Count) { throw "Failed to restore service startup: $($failed -join ', ')" }
}
function Assert-Registrations([switch] $Stopped, [switch] $AllowMaintenanceHelper) {
    if ($Mode -eq 'windowsUser') {
        if ($Stopped -and (Test-Path -LiteralPath (Join-Path $DataRoot 'runtime.json'))) { throw 'Personal Server restarted.' }
        return
    }
    foreach ($name in $ownedServices.Keys) {
        $service = Get-CimInstance Win32_Service -Filter "Name='$name'" -ErrorAction Stop
        if ($service) {
            if (!(Test-ServiceRegistration $name $service)) { throw "Service changed: $name" }
            if ($Stopped -and $service.State -ne 'Stopped' -and
                -not ($AllowMaintenanceHelper -and $name -eq 'RelaxKonOSPrivilegedHelper') -and -not ($KeepGuardian -and $name -eq 'RelaxKonOSGuardian')) {
                throw "Service still running: $name"
            }
        } elseif ($registrations.ContainsKey($name)) { throw "Missing service: $name" }
    }
}

function Assert-ProxyServerIndependent {
    if ($Mode -ne 'windowsSystem') { return }
    $machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64')
    try {
        $policy = $machine.OpenSubKey('SOFTWARE\Policies\RelaxKonOS')
        if ($policy) {
            try {
                if ($policy.GetValueNames() -contains 'SubscriptionRefresh') {
                    throw 'Remove the SubscriptionRefresh policy value and verify pending draft writes before uninstalling.'
                }
            } finally { $policy.Dispose() }
        }
    } finally { $machine.Dispose() }
    $services = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Services')
    if (-not $services) { throw 'Cannot verify service registrations.' }
    try {
        if ($services.GetSubKeyNames() -match '^RelaxKonOSComponent-SingBox-') {
            throw 'Resolve the managed sing-box service registration before uninstalling its credential expiry worker.'
        }
    } finally { $services.Dispose() }
}
Assert-ProxyServerIndependent
function Assert-ExternalGuardianPath([string] $Path) {
    if ($Path -notmatch '^[A-Za-z]:\\' -or $Path.Contains('~') -or $Path.Contains('%')) {
        throw 'Unsupported Guardian dependency path.'
    }
    $resolved = [IO.Path]::GetFullPath($Path)
    foreach ($root in @($InstallRoot,$DataRoot)) {
        if ($resolved.TrimEnd('\') -eq $root.TrimEnd('\') -or
            $resolved.StartsWith($root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Guardian workload depends on platform files.'
        }
    }
    while ($resolved) {
        if ([IO.File]::GetAttributes($resolved) -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked Guardian dependency.' }
        $resolved = [IO.Path]::GetDirectoryName($resolved)
    }
}

function Assert-GuardianTasks {
    foreach ($file in @('workloads.json','scripts.json')) {
        $path = Join-Path $DataRoot ('guardian\' + $file)
        if (-not (Test-Path -LiteralPath $path -ErrorAction Stop)) { continue }
        if ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked Guardian state.' }
        $raw = [IO.File]::ReadAllText($path)
        if (-not $raw.TrimStart().StartsWith('[')) { throw 'Invalid Guardian state.' }
        $tasks = ConvertFrom-Json -InputObject $raw -ErrorAction Stop
        if ($null -eq $tasks -and $raw -notmatch '^\s*\[\s*\]\s*$') { throw 'Invalid Guardian state.' }
        foreach ($task in $tasks) {
            if ($file -eq 'workloads.json' -and $KeepGuardian) {
                if (-not [IO.File]::Exists($task.executablePath) -or -not [IO.Directory]::Exists($task.workingDirectory) -or
                    $task.arguments -isnot [array] -or $task.runAsIdentity -cne 'S-1-5-18') {
                    throw 'Cannot verify independent Guardian workload.'
                }
                Assert-ExternalGuardianPath $task.executablePath
                Assert-ExternalGuardianPath $task.workingDirectory
                foreach ($argument in $task.arguments) {
                    if ($argument -isnot [string] -or $argument -match '[\\/:~%]|\.\.' -or
                        $argument -match '^(?:[^=]+=)?[^=]+\.[A-Za-z0-9]+$') {
                        throw 'Cannot establish independence of Guardian workload arguments.'
                    }
                }
            } elseif ($file -eq 'workloads.json' -or $task.state -cnotin @('cancelled','succeeded','failed','timedOut','interrupted')) {
                throw 'Guardian work must be handed off or retired before uninstall.'
            }
        }
    }
}

function Assert-GuardianJournals {
    $directory = Join-Path $DataRoot 'guardian'
    $required = $KeepGuardian -or ($state.guardianEnabled -and $state.autoStart) -or
        (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'" -ErrorAction Stop).ProcessId
    if (-not $required -and -not (Test-Path -LiteralPath $directory -ErrorAction Stop)) { return }
    $null = Get-PhysicalDirectory $directory
    if (-not $required -and -not (Get-ChildItem -Force -LiteralPath $directory -ErrorAction Stop |
        Where-Object { $_.Name -match '^(workload-|script-claims\.|\.run-)|^(\.owner\.lock|scripts\.json|workloads\.json)$' })) { return }
    $modeName = if ($KeepGuardian) { 'keep' } else { 'remove' }
    $image = if ($KeepGuardian) { Join-Path $InstallRoot ('guardian-service\' + $state.version) }
        else { Join-Path $activePayload 'guardian' }
    $null = Get-PhysicalDirectory $image
    $check = Join-Path $image 'RelaxKonOS.Guardian.Agent.exe'
    $null = Get-FileStamp $check
    $PSNativeCommandUseErrorActionPreference = $false
    $result = @(& $check '--check-uninstall' $modeName $directory 2>$null)
    if ($LASTEXITCODE -ne 0 -or $result.Count -ne 1 -or $result[0] -cne 'guardian-uninstall-ok') {
        throw 'Guardian workload or script journal cannot establish a safe uninstall.'
    }
}

function Remove-PlatformEntry([string] $Path, [string] $Parent, [switch] $DeferHostIdentity) {
    $full = [IO.Path]::GetFullPath($Path)
    if ([IO.Path]::GetDirectoryName($full) -ne $Parent) { throw 'Unexpected platform child.' }
    if ($Parent -ieq (Join-Path $DataRoot 'server') -and
        [RelaxKonOS.StoppedDatabases]::IsMember([IO.Path]::GetFileName($full))) {
        throw 'Database member appeared during recursive cleanup.'
    }
    $attributes = [IO.File]::GetAttributes($full)
    if ($attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected platform link.' }
    if ($attributes -band [IO.FileAttributes]::Directory) {
        $identity = $null
        $snapshot = $null
        foreach ($entry in [IO.Directory]::GetFileSystemEntries($full)) {
            if ($DeferHostIdentity -and [IO.Path]::GetFileName($entry) -eq '.purge-sqlite') {
                $snapshot = $entry
                continue
            }
            if ($DeferHostIdentity -and [IO.Path]::GetFileName($entry) -eq 'appsettings.host.json') {
                $identity = $entry
                continue
            }
            Remove-PlatformEntry $entry $full
        }
        if ($snapshot) { Remove-PlatformEntry $snapshot $full }
        if ($identity) { Remove-PlatformEntry $identity $full }
        [IO.Directory]::Delete($full, $false)
    } else {
        if ($attributes -band [IO.FileAttributes]::ReadOnly) {
            [IO.File]::SetAttributes($full, ($attributes -band (-bnot [IO.FileAttributes]::ReadOnly)))
        }
        [IO.File]::Delete($full)
    }
}
function Remove-PlatformChildren([string] $Root, [string] $Keep, $SnapshotRecord, [string] $RegistrationHash) {
    $exact = [IO.Path]::GetFullPath($Root).TrimEnd('\')
    if ($exact -notin @($InstallRoot.TrimEnd('\'),$DataRoot.TrimEnd('\')) -or $exact.Length -lt 4 -or
        [IO.File]::GetAttributes($exact) -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe platform root.' }
    if ($null -ne $SnapshotRecord) {
        if ($exact -ine $DataRoot.TrimEnd('\')) { throw 'Unexpected database removal root.' }
        Invoke-StoppedDatabaseRecovery $exact $Mode $SnapshotRecord -RemoveWithRegistration $RegistrationHash
    }
    # Delete the database copy, identity and record last, in that order.
    $deployment = $null
    $record = $null
    foreach ($child in [IO.Directory]::GetFileSystemEntries($exact)) {
        $path = [IO.Path]::GetFullPath($child)
        if ([IO.Path]::GetDirectoryName($path) -ne $exact) { throw 'Unexpected platform child.' }
        if ([IO.Path]::GetFileName($path) -eq $Keep) { continue }
        if ($exact -eq $DataRoot.TrimEnd('\')) {
            if ([IO.Path]::GetFileName($path) -eq 'deployment') { $deployment = $path; continue }
            if ([IO.Path]::GetFileName($path) -eq 'install-state.json') { $record = $path; continue }
        }
        Remove-PlatformEntry $path $exact
    }
    if ($null -ne $SnapshotRecord -and
        [IO.Directory]::GetFileSystemEntries($exact,'server').Length) {
        throw 'Server data reappeared before snapshot retirement.'
    }
    if ($deployment) { Remove-PlatformEntry $deployment $exact -DeferHostIdentity }
    if ($record) { Remove-PlatformEntry $record $exact }
}
if (-not $KeepGuardian -and $Mode -eq 'windowsSystem' -and (Test-Path -LiteralPath (Join-Path $DataRoot 'guardian\handoff.json') -ErrorAction Stop)) {
    throw 'Finish the pending Guardian handoff before ordinary removal.'
}
if ($KeepGuardian) {
    if ($Mode -ne 'windowsSystem' -or $RemoveComponents -or $state.guardianEnabled -isnot [bool] -or
        -not $state.guardianEnabled -or $state.autoStart -isnot [bool] -or -not $state.autoStart) {
        throw 'Cannot keep Guardian without automatic system service startup or during component removal.'
    }
    # Bind the helper source to this engine. Execute only the bytes already checked.
    $verifyPath = Join-Path $InstallRoot 'deployment\windows\RelaxKonOSDeploymentVerification.ps1'
    $verification = [IO.File]::ReadAllText($verifyPath).Replace([string][char]13 + [char]10, [string][char]10)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $hash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($verification))).Replace('-','') }
    finally { $sha.Dispose() }
    if ($hash -cne 'C1809E89993DC1EB2D52509FA6ADAC150EB9C4E3C7A6E622A39CB3D9C3753D40') { throw 'Guardian verifier mismatch.' }
    . ([scriptblock]::Create($verification))
    $listen = [Uri]$state.listenUrl
    $healthUrl = $listen.Scheme + '://127.0.0.1:' + $listen.Port + '/healthz'
    $retainedAgent = Get-GuardianHandoff $InstallRoot $DataRoot $state.version $healthUrl -CheckHost
}
if ($Mode -eq 'windowsSystem') {
    $ownedServices = @{
        RelaxKonOSCertificateRenewal = 'server\RelaxKonOS.Server.exe'
        RelaxKonOSSubscriptionRefresh = 'server\RelaxKonOS.Server.exe'
        RelaxKonOSTunnelWatch = 'server\RelaxKonOS.Server.exe'
        RelaxKonOSProxyExpiry = 'server\RelaxKonOS.Server.exe'
        RelaxKonOSServer = 'server\RelaxKonOS.Server.exe'
        RelaxKonOSGuardian = $null
        RelaxKonOSPrivilegedHelper = 'privileged-helper\RelaxKonOS.PrivilegedHelper.exe'
    }
    foreach ($name in $ownedServices.Keys) {
        $service = Get-CimInstance Win32_Service -Filter "Name='$name'" -ErrorAction Stop
        if (-not $service) { continue }
        $registrations[$name] = Get-ServiceStamp $service
        $binary = if ($name -eq 'RelaxKonOSGuardian') {
            Join-Path $InstallRoot ("guardian-service\" + $state.version + '\RelaxKonOS.Guardian.Agent.exe')
        } else { Join-Path $activePayload $ownedServices[$name] }
        if ($service.PathName -notmatch ('^"' + [regex]::Escape($binary) + '"(?:\s|$)')) {
            throw "Service ownership mismatch: $name"
        }
        if ($name -eq 'RelaxKonOSCertificateRenewal' -and (
            $service.StartName -ne 'NT AUTHORITY\LocalService' -or
            $service.PathName -cne ('"' + $binary + '" certificate-renewal-worker'))) {
            throw 'Certificate renewal identity or command mismatch.'
        }
        if ($name -eq 'RelaxKonOSSubscriptionRefresh' -and (
            $service.StartName -ne 'NT AUTHORITY\LocalService' -or
            $service.PathName -cne ('"' + $binary + '" subscription-refresh-worker'))) {
            throw 'Subscription refresh identity or command mismatch.'
        }
        if ($name -eq 'RelaxKonOSTunnelWatch' -and (
            $service.StartName -ne 'NT AUTHORITY\LocalService' -or
            $service.PathName -cne ('"' + $binary + '" tunnel-watch-worker'))) {
            throw 'Tunnel watch identity or command mismatch.'
        }
        if ($name -eq 'RelaxKonOSProxyExpiry' -and $service.PathName -ne ('"' + $binary + '" proxy-expiry-worker')) {
            throw 'Proxy expiry service arguments do not match the installed worker.'
        }
    }
    Assert-GuardianTasks
    Assert-GuardianJournals
}
$selectedComponents = @($RemoveComponents -split ',' | Where-Object { $_ })
if (($selectedComponents -join ',') -ne $RemoveComponents -or
    $selectedComponents.Count -ne @($selectedComponents | Select-Object -Unique).Count -or
    @($selectedComponents | Where-Object { $_ -notin @('smb','nginx','frp','mihomo') }).Count) { throw 'Invalid component selection.' }
$RemoveComponents = (@('smb','nginx','frp','mihomo') | Where-Object { $_ -in $selectedComponents }) -join ','
if ($RemoveData -and -not $ConfirmRemoveData) { throw $Text.dataConfirm }
if ($RemoveData -and (Test-Path -LiteralPath $DataRoot) -and -not $state) {
    throw "Refusing to remove data without an install-state.json file: $DataRoot"
}
# Native references are independent of RelaxKonOS ownership. Even a hidden, external
# share can be damaged by deleting programs or data. Never remove or modify a share.
function Get-ActiveSmbFolders {
    # The SMB provider includes scoped and temporary shares. Never infer absence
    # from an empty or incomplete provider result on a running server.
    $ipc = $false
    $rows = Get-CimInstance -Namespace root/Microsoft/Windows/SMB -ClassName MSFT_SmbShare -ErrorAction Stop -Property Name,Path,ShareType,Special,Temporary,ScopeName
    foreach ($share in $rows) {
        if (!$share.Name -or !$share.ScopeName -or $null -eq $share.ShareType -or
            $null -eq $share.Special -or $null -eq $share.Temporary) { throw 'Incomplete SMB evidence.' }
        if ($share.ShareType -eq 3 -and $share.Name -eq 'IPC$' -and $share.Special -and !$share.Path) {
            if ($share.ScopeName -eq '*') { $ipc = $true }
            continue
        }
        if ($share.ShareType -ne 0 -or !$share.Path) { throw 'Unexpected SMB resource.' }
        if ($share.Special -and !$share.Temporary -and $share.ScopeName -eq '*' -and
            $share.Name -match '^[A-Za-z]\$$' -and $share.Path -eq ($share.Name.Substring(0,1) + ':\')) { continue }
        $share.Path
    }
    if (!$ipc) { throw 'Missing local SMB provider evidence.' }
}
function Get-SharedFolderPaths {
    # Persistent shares may survive a stopped LanmanServer. Read only their folder values.
    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Services\LanmanServer\Shares')
    if ($key) {
        try {
            foreach ($name in $key.GetValueNames()) {
                if ($key.GetValueKind($name) -ne 'MultiString') { throw 'Unexpected share metadata.' }
                $values = @($key.GetValue($name) | Where-Object { $_ -match '^Path=' })
                if ($values.Count -ne 1) { throw 'Unresolved share folder.' }
                $values[0].Substring(5)
            }
        } finally { $key.Dispose() }
    }
    $service = Get-Service -Name LanmanServer -ErrorAction Stop
    if ($service.Status -eq 'Stopped') { return }
    if ($service.Status -ne 'Running') { throw 'Unstable SMB service.' }
    Get-ActiveSmbFolders
    foreach ($share in Get-CimInstance -ClassName Win32_Share -Property Name,Path,Type -ErrorAction Stop) {
        if ($null -eq $share.Type -or !$share.Name) { throw 'Incomplete native share.' }
        if (([long]$share.Type -band 65535) -ne 0) { continue }
        # The built-in drive administration share would otherwise cover the whole volume.
        if ([long]$share.Type -eq 2147483648 -and $share.Name -match '^[A-Za-z]\$$' -and
            $share.Path -eq ($share.Name.Substring(0,1) + ':\')) { continue }
        if (!$share.Path) { throw 'No native share path.' }
        $share.Path
    }
    $service.Refresh()
    if ($service.Status -ne 'Running') { throw 'Unstable SMB service.' }
}
function Assert-SharedFoldersDetached([string[]] $Roots) {
    if ($Mode -ne 'windowsSystem') { return }
    try {
        $targets = @($Roots | ForEach-Object { [RelaxKonOS.UninstallDirectory]::PhysicalPath($_).TrimEnd('\') + '\' })
        $logical = @($Roots | ForEach-Object { [IO.Path]::GetFullPath($_).TrimEnd('\') + '\' })
        foreach ($folder in @(Get-SharedFolderPaths)) {
            if ($folder -notmatch '^[A-Za-z]:\\' -or $folder.Substring(2).Contains(':')) { throw 'Nonlocal share.' }
            $path = [IO.Path]::GetFullPath($folder).TrimEnd('\') + '\'
            $resolved = [RelaxKonOS.UninstallDirectory]::PhysicalPath($folder).TrimEnd('\') + '\'
            for ($index = 0; $index -lt $targets.Count; $index++) {
                if ($path.StartsWith($logical[$index], [StringComparison]::OrdinalIgnoreCase) -or
                    $logical[$index].StartsWith($path, [StringComparison]::OrdinalIgnoreCase) -or
                    $resolved.StartsWith($targets[$index], [StringComparison]::OrdinalIgnoreCase) -or
                    $targets[$index].StartsWith($resolved, [StringComparison]::OrdinalIgnoreCase)) {
                    throw 'deployment.smb_path_in_use'
                }
            }
        }
    } catch {
        if ($_.Exception.Message -ceq 'deployment.smb_path_in_use') { throw }
        throw 'deployment.smb_references_unknown'
    }
}
# Explicit SMB maintenance always includes the data root, even on retain.
# Identifying a reference does not establish ownership or permit share removal.
if ($Mode -eq 'windowsSystem' -and 'smb' -in $selectedComponents) {
    $removalRoots = @($InstallRoot,$DataRoot)
    Assert-SharedFoldersDetached $removalRoots
}
function Assert-PurgePaths {
    foreach ($base in @($DataRoot, (Join-Path $DataRoot 'server'))) {
        $attributes = [IO.File]::GetAttributes($base)
        if (($attributes -band [IO.FileAttributes]::ReparsePoint) -or -not ($attributes -band [IO.FileAttributes]::Directory)) {
            throw 'Refusing to clear an unverified platform data directory.'
        }
        if ([IO.Directory]::GetFileSystemEntries($base, 'databases').Length -gt 0) {
            throw 'Refusing to remove platform data while retained database storage is nested inside DataRoot.'
        }
    }
    foreach ($relativeJournal in @('server\deployment\pending-transaction.json', 'deployment\pending-transaction.json', 'server\tunnels\frpc-publication.journal.json')) {
        $journalPath = Join-Path $DataRoot $relativeJournal
        if (Test-Path -LiteralPath $journalPath) {
            throw "Refusing to remove platform data while unresolved transaction exists: $journalPath"
        }
    }
    foreach ($relative in @('Proxy\state\inbound\proxy-server.protected', 'Proxy\state\inbound\proxy-server.protected.staged',
            'Proxy\config\inbound\proxy-server.head', 'managed-mihomo')) {
        if (Test-Path -LiteralPath (Join-Path $DataRoot $relative) -ErrorAction Stop) {
            throw "Refusing to remove platform data with unresolved proxy ownership: $relative"
        }
    }
    # Component cleanup only inspects Mihomo. Never let a successful check
    # against the fixed runtime root authorize clearing a different data root.
    foreach ($base in @($DataRoot, (Join-Path $DataRoot 'server'))) {
        foreach ($relative in @('managed-mihomo','Proxy\state\mihomo-runtime.json','Proxy\engines\mihomo')) {
            $cursor = $base
            $target = Join-Path $base $relative
            foreach ($part in $relative.Split('\')) {
                if ([IO.Directory]::GetFileSystemEntries($cursor, $part).Length -eq 0) { break }
                $cursor = Join-Path $cursor $part
                $attr = [IO.File]::GetAttributes($cursor)
                if ($cursor -eq $target -or ($attr -band [IO.FileAttributes]::ReparsePoint) -or
                    -not ($attr -band [IO.FileAttributes]::Directory)) {
                    throw 'Refusing to remove platform data containing retained Mihomo files.'
                }
            }
        }
    }
}
# Keep only settings needed to reopen the same installation and renew its certificates.
# The installer reconstructs owned storage paths and validates the CA before starting SCM.
function Assert-PurgeSafety {
    if (-not ($RemoveData -or $approvalIds.Count)) { return }
    if ($RemoveData) { Assert-PurgePaths }
    $server = Join-Path $activePayload 'server\RelaxKonOS.Server.exe'
    $PSNativeCommandUseErrorActionPreference = $false
    if ($approvalIds.Count) {
        $policy = if ($RemoveData) { 'delete' } else { 'retain' }
        $businessMode = if ($Mode -eq 'windowsUser') { 'windowsUser' } else { 'windowsSystem' }
        $result = @(& $server 'check-business-uninstall' (Join-Path $DataRoot 'server') $businessSelection $policy $businessMode 2>$null)
        if ($LASTEXITCODE -eq 0 -and $result.Count -eq 1 -and $result[0] -ceq 'business-check-ok') { return }
        throw 'Business approval or purge blocked.'
    }
    $result = @(& $server 'check-data-purge' (Join-Path $DataRoot 'server') 2>$null)
    if ($LASTEXITCODE -eq 0 -and $result.Count -eq 1 -and $result[0] -ceq 'purge-check-ok') { return }
    if ($LASTEXITCODE -eq 66 -and $result.Count -eq 1 -and
        $result[0] -cmatch '\Apurge-blocked( (retained|unresolved)=[a-z.-]{1,64}){1,64}\z') {
        throw "$($result[0]). Data was preserved."
    }
    throw 'Purge check failed. Data was preserved.'
}
function Assert-ComponentState {
    foreach ($base in @($DataRoot, (Join-Path $DataRoot 'server'))) {
        $directory = Join-Path $base 'deployment'
        if ([IO.Directory]::GetFileSystemEntries($base, 'deployment').Length -eq 0) { continue }
        $attributes = [IO.File]::GetAttributes($directory)
        if (($attributes -band [IO.FileAttributes]::ReparsePoint) -or -not ($attributes -band [IO.FileAttributes]::Directory) -or
            [IO.Directory]::GetFileSystemEntries($directory, 'pending-transaction.json').Length -gt 0) {
            throw 'Unresolved component transaction. Reconcile it before cleanup.'
        }
    }
    $server = Join-Path $activePayload 'server\RelaxKonOS.Server.exe'
    $originalDotnetEnvironment = $env:DOTNET_ENVIRONMENT
    $originalAspnetEnvironment = $env:ASPNETCORE_ENVIRONMENT
    try {
        $env:DOTNET_ENVIRONMENT = 'Production'
        $env:ASPNETCORE_ENVIRONMENT = 'Production'
        $result = & $server '--contentRoot' (Split-Path -Parent $server) '--maintenance=check-component-state' '--maintenanceDataRoot' $DataRoot '--maintenanceComponents' $RemoveComponents
        if ($Mode -eq 'windowsSystem' -and 'smb' -in $selectedComponents) {
            if ($LASTEXITCODE -ne 0 -or @($result).Count -ne 1 -or "$result" -cne 'component-check-ok smb-ledgers-empty') {
                throw 'deployment.smb_references_unknown'
            }
        } elseif ($LASTEXITCODE -ne 0 -or @($result).Count -ne 1 -or "$result" -cne 'component-check-ok') {
            throw 'Module recovery, unreadable state or retained runtime files prevent component cleanup.'
        }
    } finally {
        $env:DOTNET_ENVIRONMENT = $originalDotnetEnvironment
        $env:ASPNETCORE_ENVIRONMENT = $originalAspnetEnvironment
    }
}
if ($RemoveComponents) { Assert-ComponentState }
Assert-PurgeSafety

if (-not $NonInteractive) {
    Write-Host "`n$($Text.title)" -ForegroundColor Cyan
    if (-not $RemoveData) { Write-Host "$($Text.keepData) $DataRoot" -ForegroundColor Yellow }
    if ((Read-Host $Text.confirm) -notmatch '^(y|yes)$') { return }
}

function Assert-ComponentExecutionReceipt($Receipt, [string] $Selection) {
    $record = $Receipt.Execution
    $id = $Receipt.OperationId
    if ($record.planId -cne $id -or $record.planRevision -cnotmatch '^[0-9A-F]{64}$' -or
        $record.succeeded -isnot [bool] -or -not $record.succeeded -or
        $record.failed -isnot [array] -or $record.failed.Count -ne 0 -or
        $record.notExecuted -isnot [array] -or $record.notExecuted.Count -ne 0) {
        throw 'Unverified component execution.'
    }
    $expected = @("FreezeConflictingWrites/$id", "ReverifyPlanRevision/$($record.planRevision)", "VerifyRetainedIndependence/$id")
    foreach ($name in $Selection.Split(',')) {
        $expected += @("ProcessExplicitComponents/$name", "VerifyComponentReceipts/$name")
    }
    if ($record.completed -isnot [array] -or $record.completed.Count -ne $expected.Count) {
        throw 'Incomplete component execution.'
    }
    for ($index = 0; $index -lt $expected.Count; $index++) {
        $item = $record.completed[$index]
        if ($item.status -cne 'Completed' -or $item.errorCode -or "$($item.stage)/$($item.targetId)" -cne $expected[$index]) {
            throw 'Unexpected component checkpoint.'
        }
    }
}

function Invoke-ManagedComponentCleanup {
    $cleanupServer = Join-Path $activePayload 'server\RelaxKonOS.Server.exe'
    if (-not (Test-Path -LiteralPath $cleanupServer -PathType Leaf)) { throw 'Missing active cleanup program.' }
    $originalDotnetEnvironment = $env:DOTNET_ENVIRONMENT
    $originalAspnetEnvironment = $env:ASPNETCORE_ENVIRONMENT
    try {
        $env:DOTNET_ENVIRONMENT = 'Production'
        $env:ASPNETCORE_ENVIRONMENT = 'Production'
        $maintenanceOutput = & $cleanupServer '--contentRoot' (Split-Path -Parent $cleanupServer) '--maintenance=remove-managed-components' '--maintenanceDataRoot' $DataRoot '--maintenanceComponents' $RemoveComponents
        if ($LASTEXITCODE -ne 0) { throw 'Managed component cleanup failed; program files and data were preserved for repair.' }
    } finally {
        $env:DOTNET_ENVIRONMENT = $originalDotnetEnvironment
        $env:ASPNETCORE_ENVIRONMENT = $originalAspnetEnvironment
    }
    $confirmation = @($maintenanceOutput | Where-Object { $_ -cmatch '^cleanup-ok ' })
    if ($confirmation.Count -ne 1 -or $confirmation[0] -cnotmatch '^cleanup-ok [A-F0-9]{64}$') {
        throw 'Missing component cleanup confirmation.'
    }
    return $confirmation[0]
}

function Confirm-ManagedComponentCleanup([string] $Confirmation) {
    $receipt = Join-Path $DataRoot 'server\deployment\component-cleanup.json'
    if (-not (Test-Path -LiteralPath $receipt -PathType Leaf)) { throw 'Managed component cleanup produced no receipt; data was preserved.' }
    $file = Get-Item -LiteralPath $receipt -Force
    if ($file.Length -gt 65536 -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe cleanup receipt.' }
    $content = [IO.File]::ReadAllBytes($receipt)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $digest = [BitConverter]::ToString($sha.ComputeHash($content)).Replace('-', '') } finally { $sha.Dispose() }
    if ($Confirmation -cne "cleanup-ok $digest") {
        throw 'Managed component cleanup receipt does not match this operation.'
    }
    $cleanupReceipt = [Text.Encoding]::UTF8.GetString($content) | ConvertFrom-Json
    Assert-ComponentExecutionReceipt $cleanupReceipt $RemoveComponents
    $componentNames = @($cleanupReceipt.Components | ForEach-Object { $_.Component }) -join ','
    if ($cleanupReceipt.Succeeded -isnot [bool] -or -not $cleanupReceipt.Succeeded -or
        [guid]::ParseExact($cleanupReceipt.OperationId, 'D') -eq [guid]::Empty -or
        $componentNames -cne $RemoveComponents -or
        @($cleanupReceipt.Components | Where-Object { $_.Succeeded -isnot [bool] -or -not $_.Succeeded }).Count -ne 0) {
        throw 'Managed component cleanup receipt is incomplete; data was preserved.'
    }
    $receiptRoot = if ($Mode -eq 'windowsUser') { Join-Path $env:LOCALAPPDATA 'RelaxKonOS-Deployment' } else { Join-Path $env:ProgramData 'RelaxKonOS-Deployment' }
    New-Item -ItemType Directory -Path $receiptRoot -Force | Out-Null
    if ((Get-Item -LiteralPath $receiptRoot -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'Unsafe cleanup audit directory.'
    }
    $destination = Join-Path $receiptRoot 'component-cleanup.json'
    $temporary = Join-Path $receiptRoot ([guid]::NewGuid().ToString('N') + '.tmp')
    $stream = [IO.File]::Open($temporary, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        try { $stream.Write($content, 0, $content.Length); $stream.Flush($true) } finally { $stream.Dispose() }
        if ([IO.File]::Exists($destination)) { [IO.File]::Replace($temporary, $destination, [System.Management.Automation.Language.NullString]::Value) }
        else { [IO.File]::Move($temporary, $destination) }
    } catch {
        # The local receipt and grant must survive an archive failure, but
        # the private staging copy created above has no recovery role.
        if (-not ((Get-Item -LiteralPath $receiptRoot -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            [IO.File]::Delete($temporary)
        }
        throw
    }
}
if ($Mode -eq 'windowsUser') {
    if (Test-Administrator) { throw 'Personal uninstall must run without elevation.' }
    $prefix = [IO.Path]::GetFullPath($env:LOCALAPPDATA).TrimEnd('\') + '\RelaxKonOS-Personal\'
    foreach ($root in @($InstallRoot, $DataRoot)) {
        if (-not $root.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe personal root.' }
    }
    . (Join-Path $InstallRoot 'deployment\windows\RelaxKonOSPersonalRuntime.ps1')
    . (Join-Path $InstallRoot 'deployment\windows\RelaxKonOSPersonalPrivileges.ps1')
}
$guardianDirectory = Join-Path $DataRoot 'guardian'
$marker = Join-Path $guardianDirectory 'handoff.json'
$choice = if ($KeepGuardian) { 'keep' } elseif ($registrations.ContainsKey('RelaxKonOSGuardian')) { 'remove' } else { 'absent' }
$retention = if ($RemoveData) { 'delete' } else { 'retain' }
$serviceNames = @('RelaxKonOSCertificateRenewal','RelaxKonOSSubscriptionRefresh', 'RelaxKonOSTunnelWatch','RelaxKonOSGuardian',
    'RelaxKonOSServer','RelaxKonOSProxyExpiry','RelaxKonOSPrivilegedHelper') | Where-Object {
        $registrations.ContainsKey($_) -and ($_ -ne 'RelaxKonOSGuardian' -or -not $KeepGuardian)
    }
if (-not $NonInteractive) {
    foreach ($target in $businessTargets) {
        if (-not $PSCmdlet.ShouldProcess($target, 'Delete approved business records')) { return }
    }
    if ($RemoveComponents -and -not $PSCmdlet.ShouldProcess($RemoveComponents, 'Clean up managed components')) { return }
    if ($KeepGuardian -and -not $PSCmdlet.ShouldProcess($InstallRoot, 'Detach Guardian')) { return }
    foreach ($name in $serviceNames) {
        if (-not $PSCmdlet.ShouldProcess($name, 'Stop and delete service')) { return }
    }
    if (-not $PSCmdlet.ShouldProcess($InstallRoot, 'Remove RelaxKonOS program files')) { return }
    if ($RemoveData -and -not $PSCmdlet.ShouldProcess($DataRoot, 'Remove RelaxKonOS data')) { return }
}
$evidence = @{ Data = $initialData }
function Get-RemovalRevision {
    Assert-SharedFoldersDetached $removalRoots
    Assert-Registrations
    $stamp = Get-InstallationStamp
    if ($stamp -cne $initialInstallation -or (Get-DataStamp) -cne $initialData) { throw 'Installation changed.' }
    return Get-RemovalHash (@($stamp,$choice,$retention,$RemoveComponents,$businessSelection) + @($registrations.Values | Sort-Object))
}
function Stop-RegisteredService([string] $Name) {
    $service = Get-Service -Name $Name -ErrorAction Stop
    $process = $null
    try {
        $registration = Get-CimInstance Win32_Service -Filter "Name='$Name'" -ErrorAction Stop
        if (!$registration -or !$registrations.ContainsKey($Name) -or
            (Get-ServiceStamp $registration) -cne $registrations[$Name]) { throw "Service changed: $Name" }
        Suspend-Registration $Name $registration $service
        if ($service.Status -ne 'Stopped') {
            # SCM can report Stopped before the CLR releases the installed image.
            # Pin the process before stopping and recheck the service-to-PID binding.
            if ($registration.ProcessId -le 0) { throw "Service changed: $Name" }
            $process = [Diagnostics.Process]::GetProcessById($registration.ProcessId)
            [void]$process.Handle
            $current = Get-CimInstance Win32_Service -Filter "Name='$Name'" -ErrorAction Stop
            if (!$current -or $current.ProcessId -ne $process.Id -or $process.HasExited -or
                !(Test-ServiceRegistration $Name $current)) { throw "Service changed: $Name" }
            Stop-Service -Name $Name -ErrorAction Stop
        } elseif ($registration.ProcessId -ne 0) {
            throw "Service changed: $Name"
        }
        $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
        if ($process -and !$process.WaitForExit(30000)) { throw "Service process has not exited: $Name" }
    } finally {
        if ($process) { $process.Dispose() }
        $service.Dispose()
    }
}
function Stop-PlatformWrites {
    if ((Get-RemovalRevision) -cne $revision) { throw 'Changed before stop.' }
    Assert-ProxyServerIndependent
    Assert-PurgeSafety
    if ($Mode -eq 'windowsSystem' -and 'smb' -in $selectedComponents) { Assert-ComponentState }
    Start-RemovalPublication
    if ((Get-RemovalRevision) -cne $revision) { throw 'Changed while reserving removal files.' }
    if ($Mode -eq 'windowsUser') { Stop-PersonalServer $InstallRoot $DataRoot -Drain:([bool]$approvalIds.Count) }
    else {
        if ($KeepGuardian) { Disable-GuardianServerMonitor $guardianDirectory }
        foreach ($name in $serviceNames) {
            if ($RemoveComponents -and $name -eq 'RelaxKonOSPrivilegedHelper') { continue }
            Stop-RegisteredService $name
        }
    }
    Assert-PurgeSafety
    Assert-Registrations -Stopped -AllowMaintenanceHelper:([bool]$RemoveComponents)
}

function Assert-MaintenanceScope {
    if (-not $RemoveComponents -or (Get-RemovalRevision) -cne $revision) { throw 'Component scope changed.' }
    Assert-Registrations -Stopped -AllowMaintenanceHelper
    Assert-ProxyServerIndependent
    Assert-ComponentState
}

function Complete-Maintenance([string] $Confirmation) {
    Confirm-ManagedComponentCleanup $Confirmation
    if ($registrations.ContainsKey('RelaxKonOSPrivilegedHelper')) { Stop-RegisteredService 'RelaxKonOSPrivilegedHelper' }
    Assert-Registrations -Stopped
    Assert-PurgeSafety
}

function Publish-GuardianHandoff {
    if (-not [IO.File]::Exists($marker)) {
        $temp = Join-Path $guardianDirectory ('handoff.' + [guid]::NewGuid().ToString('N') + '.tmp')
        $record = @{ version=$state.version; installRoot=$InstallRoot; dataRoot=$DataRoot; configHash=$confirmed.ConfigHash }
        $bytes = [Text.Encoding]::UTF8.GetBytes(($record | ConvertTo-Json -Compress))
        $writer = [IO.File]::Open($temp, 'CreateNew', 'Write', 'None')
        try {
            try { $writer.Write($bytes,0,$bytes.Length); $writer.Flush($true) } finally { $writer.Dispose() }
            [IO.File]::Move($temp,$marker)
        } finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }
    }
}
function Assert-IndependentRemoval {
    Assert-Registrations -Stopped -AllowMaintenanceHelper:([bool]$RemoveComponents)
    Assert-ProxyServerIndependent
    if ($Mode -eq 'windowsSystem') { Assert-GuardianTasks; Assert-GuardianJournals }
    if ($KeepGuardian) {
        $confirmed = Get-GuardianHandoff $InstallRoot $DataRoot $state.version $healthUrl -CheckHost
        if ($confirmed.ProcessId -ne $retainedAgent.ProcessId -or $confirmed.ConfigHash -cne $retainedAgent.ConfigHash) {
            throw 'Guardian changed before detach.'
        }
        Publish-GuardianHandoff
    }
}
function Assert-Continuity {
    if (-not $KeepGuardian) { return }
    $service = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'" -ErrorAction Stop
    if ($service.State -ne 'Running' -or $service.ProcessId -ne $retainedAgent.ProcessId -or
        -not [IO.File]::Exists($marker)) { throw 'Independent Guardian continuity check failed.' }
}
function Assert-RemovalScope([string] $Step) {
    Assert-Registrations -Stopped
    Assert-ProxyServerIndependent
    if ($Mode -eq 'windowsSystem') {
        Assert-GuardianTasks
        if ($Step -ne 'data' -or $KeepGuardian) { Assert-GuardianJournals }
    }
    Assert-Continuity
    if ((Get-DataStamp) -cne $evidence.Data) { throw 'Platform data identity changed.' }
    if ($Step -eq 'data') {
        if (-not $RemoveData) { throw 'Data removal not selected.' }
        Assert-SharedFoldersDetached @($DataRoot)
        Assert-PurgePaths
    } else {
        Assert-SharedFoldersDetached $removalRoots
        if ((Get-InstallationStamp) -cne $initialInstallation) { throw 'Platform files changed.' }
        if ($RemoveData) { Assert-PurgePaths }
    }
}
function Remove-Registration([string] $Name) {
    $service = Get-CimInstance Win32_Service -Filter "Name='$Name'" -ErrorAction Stop
    if (!$frozenServices.ContainsKey($Name) -or !$service -or $service.State -ne 'Stopped' -or !(Test-ServiceRegistration $Name $service)) {
        throw "Service changed before removal: $Name"
    }
    & sc.exe delete $Name | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Service removal failed: $Name" }
    $frozenServices[$Name].Handle.Dispose()
    $frozenServices.Remove($Name)
    $registrations.Remove($Name)
}
function Start-RemovalPublication {
    if ($removalFiles.Count -or $activeDigest -cnotmatch '\A[0-9A-F]{64}\z') { throw 'Missing or duplicate removal reservation.' }
    $null = Get-ServerDataJunctions
    $retainedDeployment = Join-Path $DataRoot 'deployment'
    [void][IO.Directory]::CreateDirectory($retainedDeployment)
    [void](Get-PhysicalDirectory $retainedDeployment)
    $owner = if ($Mode -eq 'windowsUser') { [Security.Principal.WindowsIdentity]::GetCurrent().User.Value } else { 'S-1-5-32-544' }
    & icacls $retainedDeployment /inheritance:r /grant:r ("*$owner" + ':(OI)(CI)F') '*S-1-5-18:(OI)(CI)F' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not protect retained deployment settings.' }
    $identity = Read-RemovalHostIdentity
    $identityFile = Join-Path $retainedDeployment 'appsettings.host.json'
    $removalFiles.Identity = Write-InstallationFile $identityFile $identity $Mode -Stage
    $retained = [ordered]@{
        schemaVersion   = 1
        installed       = $false
        retainedIdentitySha256 = $removalFiles.Identity.Expected
        purgeDatabaseSha256 = $null
        mode            = $state.mode
        installationId  = [string]$state.installationId
        version         = [string]$state.version
        previousVersion = $null
        installedAtUtc  = [DateTime]::UtcNow.ToString('O')
        installRoot     = $InstallRoot
        dataRoot        = $DataRoot
        networkProfile  = $state.networkProfile
        listenUrl       = $state.listenUrl
        certificateMode = $state.certificateMode
        fileAccess      = $state.fileAccess
        guardianEnabled = $state.guardianEnabled
        autoStart       = $state.autoStart
    }
    $removalFiles.Record = Write-InstallationFile $statePath $retained $Mode -PriorDigest $activeDigest -Stage
}
function Close-RemovalPublication {
    try { if ($removalFiles.Record) { $removalFiles.Record.Dispose() } }
    finally {
        if ($removalFiles.Identity) { $removalFiles.Identity.Dispose() }
        $removalFiles.Clear()
    }
}
function Get-ServerDataJunctions {
    $versionsRoot = Join-Path $InstallRoot 'versions'
    Assert-CurrentRelease
    foreach ($version in [IO.Directory]::GetDirectories($versionsRoot)) {
        [void](Get-PhysicalDirectory $version)
        $server = Join-Path $version 'server'
        if (-not [IO.Directory]::Exists($server)) { continue }
        [void](Get-PhysicalDirectory $server)
        $dataLink = Join-Path $server 'data'
        if (-not (Test-Path -LiteralPath $dataLink)) { continue }
        $link = Get-Item -LiteralPath $dataLink -Force
        if (($link.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) { continue }
        if ([IO.Path]::GetFullPath([string]$link.Target).TrimEnd('\') -ne (Join-Path $DataRoot 'server')) {
            throw 'Refusing to remove a payload with a foreign Server data junction.'
        }
        $dataLink
    }
}
function Remove-ProgramTree {
    # Check all versions before publishing. A failed registration must leave
    # current and every data junction in place for repair.
    $null = Get-ServerDataJunctions
    $directory = Join-Path $DataRoot 'deployment'
    $locks = [Collections.Generic.Stack[IDisposable]]::new()
    try {
        $locks.Push([RelaxKonOS.StoppedDatabases]::LockDirectory($DataRoot))
        $locks.Push([RelaxKonOS.StoppedDatabases]::LockDirectory($directory))
        $locks.Push([RelaxKonOS.StoppedDatabases]::OpenVerifiedRecord(
            (Join-Path $directory 'appsettings.host.json'), $removalFiles.Identity.Expected))
        # Services are already detached. Reinstall can replace an abandoned
        # payload even if the process stops before the first junction removal.
        $digest = $removalFiles.Record.Publish()
        $removalFiles.Remove('Record')
        $locks.Push([RelaxKonOS.StoppedDatabases]::OpenVerifiedRecord($statePath, $digest))
        foreach ($dataLink in @(Get-ServerDataJunctions)) {
            [IO.Directory]::Delete($dataLink, $false)
        }
        Assert-CurrentRelease
        [IO.Directory]::Delete($currentLink, $false)
        if ($KeepGuardian) { Remove-PlatformChildren $InstallRoot 'guardian-service' }
        else { Remove-PlatformChildren $InstallRoot ''; [IO.Directory]::Delete($InstallRoot, $false) }
    } finally {
        while ($locks.Count) { $locks.Pop().Dispose() }
    }
}
function Remove-PlatformPrograms {
    # A last-minute refusal of data cleanup must leave the identity usable for reinstall.
    $null = $removalFiles.Identity.Publish()
    if ($Mode -eq 'windowsUser') {
        Set-PersonalPrivileges $InstallRoot $DataRoot ([string]$state.version) -Action 'uninstall'
        Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'RelaxKonOSPersonal' -ErrorAction SilentlyContinue
    }
    foreach ($name in $serviceNames) {
        if ($name -ne 'RelaxKonOSGuardian') { Remove-Registration $name }
    }
    Assert-RemovalScope 'programs'
    if ($KeepGuardian) {
        $confirmed = Get-GuardianHandoff $InstallRoot $DataRoot $state.version $healthUrl -Reattach -CheckHost
        if ($confirmed.ProcessId -ne $retainedAgent.ProcessId) { throw 'Guardian changed before platform removal.' }
    }
    Remove-ProgramTree
    $evidence.Data = Get-DataStamp
    Assert-Continuity
}
function Remove-PlatformData {
    $record = Read-BoundInstallationRecord $DataRoot $InstallRoot $Mode
    if (!$record -or $record.installed -or $record.installationId -cne $state.installationId -or
        $record.version -cne $state.version -or !$record.PSObject.Properties['purgeDatabaseSha256'] -or
        $null -ne $record.purgeDatabaseSha256 -or $record.retainedIdentitySha256 -isnot [string] -or
        $record.retainedIdentitySha256 -cnotmatch '\A[0-9A-F]{64}\z') { throw 'Invalid retained installation before purge.' }
    $keys = [RelaxKonOS.StoppedDatabases]::OpenVerifiedRecord(
        (Join-Path $DataRoot 'deployment\appsettings.host.json'), $record.retainedIdentitySha256)
    try {
        $registration = @{ Hash = $null }
        Invoke-StoppedDatabaseRecovery $DataRoot $Mode $record -CommitSnapshot {
            param([string] $Digest)
            $record.purgeDatabaseSha256 = $Digest
            $registration.Hash = Write-InstallationFile $statePath $record $Mode -PassThruDigest
            $saved = Read-BoundInstallationRecord $DataRoot $InstallRoot $Mode
            return $saved -and !$saved.installed -and $saved.installationId -ceq $record.installationId -and
                $saved.version -ceq $record.version -and $saved.purgeDatabaseSha256 -is [string] -and
                $saved.purgeDatabaseSha256 -ceq $Digest -and $saved.retainedIdentitySha256 -is [string] -and
                $saved.retainedIdentitySha256 -ceq $record.retainedIdentitySha256
        }
    } finally { $keys.Dispose() }
    if ($KeepGuardian) { Remove-PlatformChildren $DataRoot 'guardian' $record $registration.Hash }
    else { Remove-PlatformChildren $DataRoot '' $record $registration.Hash; [IO.Directory]::Delete($DataRoot, $false) }
    Assert-Continuity
}

function Read-PlanLine($Process,
    [ValidateSet('plan','action','component-approval','removal-approval','receipt','end')][string] $Phase,
    [int] $Timeout = 30000) {
    # Never include response text or target IDs in an error. A line can carry a retry grant.
    try {
        if ($Phase -eq 'end') {
            # A descendant can inherit the output pipe after the coordinator exits.
            # Read only one character to reject trailing data without waiting for an unbounded drain.
            $read = $Process.StandardOutput.ReadAsync([char[]]::new(1), 0, 1)
        } else { $read = $Process.StandardOutput.ReadLineAsync() }
        $ready = $read.Wait($Timeout)
    } catch { throw "Uninstall coordinator read failed ($Phase)." }
    if (-not $ready) { throw "Uninstall coordinator timed out ($Phase)." }
    if ($Phase -eq 'end') {
        if ($read.Result -ne 0) { throw 'Unexpected output after uninstall receipt.' }
        return
    }
    $line = $read.Result
    if ($null -eq $line) { throw "Uninstall coordinator closed output ($Phase)." }
    if (-not $line.Length) { throw "Uninstall coordinator returned an empty line ($Phase)." }
    if ($line.Length -gt 16384) { throw "Uninstall coordinator response too long ($Phase)." }
    return $line
}
# Keep the single-use grant in the verified program tree, outside immutable
# releases. Bind it to the Windows principal and the exact installation revision.
function Clear-RetryGrant {
    if ([IO.Directory]::GetFileSystemEntries($InstallRoot, 'uninstall-retry.dpapi').Length) {
        if ([IO.File]::GetAttributes($grantPath) -band ([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::Directory)) {
            throw 'Unsafe retry grant.'
        }
        [IO.File]::Delete($grantPath)
    }
}
function Save-RetryGrant([string] $Id, [string] $Proof, [string] $Receipt) {
    if ((Get-InstallationStamp) -cne $initialInstallation -or
        ($componentBatch -ceq 'none' -and $Proof) -or
        ($componentBatch -cne 'none' -and $Proof -cnotmatch '^cleanup-ok [A-F0-9]{64}$')) {
        throw 'Cannot authorize changed installation.'
    }
    Add-Type -AssemblyName System.Security
    $json = @{id=$Id; proof=$Proof; receipt=$Receipt; components=$componentBatch} | ConvertTo-Json -Compress
    $bytes = [Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($json),
        [Text.Encoding]::UTF8.GetBytes($revision), [Security.Cryptography.DataProtectionScope]::CurrentUser)
    $stream = [IO.File]::Open($grantPath,'CreateNew','Write','None')
    try { $stream.Write($bytes,0,$bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
}
function Read-RetryGrant {
    if (-not $retryEligible -or (Get-InstallationStamp) -cne $initialInstallation) { throw 'Invalid retry scope.' }
    $file = Get-Item -LiteralPath $grantPath -Force
    if ($file.Length -gt 65536 -or $file.Attributes -band ([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::Directory)) {
        throw 'Unsafe retry grant.'
    }
    Add-Type -AssemblyName System.Security
    $bytes = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($grantPath),
        [Text.Encoding]::UTF8.GetBytes($revision), [Security.Cryptography.DataProtectionScope]::CurrentUser)
    $grant = [Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json
    $expectedProof = ''
    if ($componentBatch -cne 'none') {
        $folder = Join-Path $DataRoot 'server\deployment'
        [void](Get-PhysicalDirectory $folder)
        $digest = Get-FileStamp (Join-Path $folder 'component-cleanup.json')
        $expectedProof = "cleanup-ok $digest"
    }
    if ($grant.id -cne $ResumePlan -or $grant.proof -cne $expectedProof -or
        $grant.components -cne $componentBatch -or $grant.receipt -isnot [string] -or
        $grant.receipt.Length -gt 16384 -or $grant.receipt -match '[\r\n]') { throw 'Retry evidence mismatch.' }
    return $grant
}

function Assert-PlanReceipt($Receipt, $Plan, $Steps, [int] $Completed, [switch] $Resumed, [switch] $DataApproved) {
    $targets = @{
        freeze = "FreezeConflictingWrites/$($Plan.planId)"
        revision = "ReverifyPlanRevision/$($Plan.revision)"
        bookmarks = 'ProcessExplicitBusinessData/browser.bookmarks'
        independence = "VerifyRetainedIndependence/$($Plan.planId)"
        components = "ProcessExplicitComponents/batch.$($Plan.components)"
        'verify-components' = "VerifyComponentReceipts/batch.$($Plan.components)"
        guardian = 'RemovePrograms/executor.guardian'
        programs = 'RemovePrograms/platform.binaries'
        data = 'CleanPlatformData/platform.data'
    }
    foreach ($target in $businessTargets) {
        if ($target -cne 'browser.bookmarks') { $targets[$target] = "ProcessExplicitBusinessData/$target" }
    }
    if ($Receipt.planId -isnot [string] -or $Receipt.planRevision -isnot [string] -or
        $Receipt.planId -cne $Plan.planId -or $Receipt.planRevision -cne $Plan.revision -or
        ($Completed -eq $Steps.Count -and [bool]$DataApproved -ne ($Steps -ccontains 'data')) -or
        $Receipt.recoveryMaterialPreserved -isnot [bool] -or $Receipt.recoveryMaterialPreserved -eq [bool]$DataApproved -or
        $Receipt.succeeded -isnot [bool] -or $Receipt.succeeded -ne ($Completed -eq $Steps.Count)) {
        throw 'Mismatched uninstall receipt.'
    }
    $skipSeen = $false
    $index = 0
    foreach ($group in @('Completed','Failed','NotExecuted')) {
        if ($Receipt.$group -isnot [array]) { throw 'Incomplete uninstall receipt.' }
        foreach ($row in $Receipt.$group) {
            if ($row.stage -isnot [string] -or $row.targetId -isnot [string] -or $row.status -isnot [string] -or
                ($group -eq 'Failed' -and ($row.errorCode -isnot [string] -or $row.errorCode -cnotmatch '\Auninstall\.[a-z0-9_-]+\z')) -or
                ($group -ne 'Failed' -and $null -ne $row.errorCode) -or
                ($group -eq 'NotExecuted' -and $null -ne $row.message)) { throw 'Invalid uninstall checkpoint evidence.' }
            # A retry still reports an already completed batch if a prior check failed.
            if ($Resumed -and -not $skipSeen -and $group -eq 'Completed' -and $index -eq [Math]::Min(3, $Completed)) {
                if ($row.status -cne 'SkippedAlreadyCompleted' -or
                    "$($row.stage)/$($row.targetId)" -cne $targets.components -or $row.errorCode) { throw 'Invalid resumed component checkpoint.' }
                $skipSeen = $true
                continue
            }
            $status = if ($index -lt $Completed) { 'Completed' } elseif ($index -eq $Completed) { 'Failed' } else { 'NotExecuted' }
            if ($index -ge $Steps.Count -or $group -cne $status -or $row.status -cne $status -or
                "$($row.stage)/$($row.targetId)" -cne $targets[$Steps[$index]] -or
                ($group -eq 'Completed' -and $row.errorCode)) { throw 'Unexpected uninstall checkpoint.' }
            $index++
        }
    }
    if (($Resumed -and -not $skipSeen) -or $index -ne $Steps.Count) { throw 'Missing uninstall checkpoint.' }
}
function Invoke-RemovalPlan($Process) {
    $confirmation = $null
    if ($ResumePlan) {
        $prior = Read-RetryGrant
        $Process.StandardInput.WriteLine($prior.receipt)
        $confirmation = $prior.proof
    }
    $line = Read-PlanLine $Process 'plan'
    if (-not $line.StartsWith('plan ')) { throw 'Missing uninstall plan.' }
    $plan = $line.Substring(5) | ConvertFrom-Json
    if ($plan.planId -isnot [string] -or $plan.planId -cnotmatch '\Auplan-[a-f0-9]{32}\z' -or
        $plan.revision -isnot [string] -or $plan.revision -cne $revision -or
        $plan.retention -isnot [string] -or $plan.retention -cne $retention -or
        $plan.guardian -isnot [string] -or $plan.guardian -cne $choice -or
        $plan.components -isnot [string] -or $plan.components -cne $componentBatch -or
        $plan.businessTargets -isnot [array] -or $plan.businessTargets.Count -ne $businessTargets.Count) {
        throw 'Unexpected uninstall selection.'
    }
    for ($i = 0; $i -lt $businessTargets.Count; $i++) {
        if ($plan.businessTargets[$i] -isnot [string] -or $plan.businessTargets[$i] -cne $businessTargets[$i]) {
            throw 'Unexpected uninstall selection.'
        }
    }
    $steps = @('freeze','revision','independence')
    if ($ResumePlan) {
        if ($plan.planId -cne $ResumePlan) { throw 'Wrong retry plan.' }
        if ($componentBatch -cne 'none') { $steps += 'verify-components' }
    } elseif ($componentBatch -cne 'none') { $steps += @('components','verify-components') }
    foreach ($target in $businessTargets) {
        if ($target -ceq 'browser.bookmarks') { $steps += 'bookmarks' } else { $steps += $target }
    }
    if ($choice -eq 'remove') { $steps += 'guardian' }
    $steps += 'programs'
    if ($RemoveData) { $steps += 'data' }
    $completed = 0
    $dataApproved = $false
    $failure = $null
    foreach ($step in $steps) {
        # The owner must approve a separate UAC action during the last business step.
        # The worker and coordinator still enforce the original authorization deadline.
        $waitForOwner = $Mode -eq 'windowsUser' -and $NginxRetentionAuthorization -and
            $completed -gt 0 -and $steps[$completed-1] -ceq ('webserver.nginx-retained.' + $NginxRetentionAuthorization.Substring(4,32))
        $line = if ($waitForOwner) { Read-PlanLine $Process 'action' 330000 } else { Read-PlanLine $Process 'action' }
        if ($line.StartsWith('receipt ') -and $step -eq 'independence' -and ($RemoveData -or $approvalIds.Count)) {
            # The stopped ledger was unreadable or had pending work.
            $completed--
            $failure = 'Stopped platform data failed verification.'
            break
        }
        if ($line.StartsWith('receipt ') -and $completed -gt 0 -and ($steps[$completed-1] -eq 'bookmarks' -or $steps[$completed-1] -cin $businessTargets)) {
            $completed--
            $failure = 'Business removal failed. Check the execution and record receipts.'
            break
        }
        if ($line -cne $step) { throw 'Unexpected uninstall action.' }
        $reply = "$step ok"
        $awaitingApproval = $false
        $decision = $null
        try {
            switch ($step) {
                'freeze' {
                    if (-not $ResumePlan) { Clear-RetryGrant }
                    Stop-PlatformWrites
                    if ($ResumePlan) {
                        $latest = Read-RetryGrant
                        if ($prior.receipt -cne $latest.receipt -or $prior.proof -cne $latest.proof) { throw 'Retry grant changed.' }
                        Clear-RetryGrant
                    }
                }
                'revision' { $reply = 'revision ' + (Get-RemovalRevision) }
                'independence' { Assert-IndependentRemoval }
                'bookmarks' { Assert-RemovalScope $step }
                { $_ -cin $businessTargets } { Assert-RemovalScope $step }
                'components' {
                    Assert-MaintenanceScope
                    if ($RemoveData) {
                        $awaitingApproval = $true
                        $Process.StandardInput.WriteLine("$step ready")
                        $decision = Read-PlanLine $Process 'component-approval'
                        if ($decision -cnotin "$step approved","$step denied") { throw 'Unexpected uninstall decision.' }
                        $awaitingApproval = $false
                        if ($decision -ceq "$step denied") { throw 'Platform purge safety changed.' }
                        Assert-MaintenanceScope
                    }
                    $confirmation = Invoke-ManagedComponentCleanup
                }
                'verify-components' { Complete-Maintenance $confirmation }
                default {
                    Assert-RemovalScope $step
                    if ($RemoveData) {
                        $awaitingApproval = $true
                        $Process.StandardInput.WriteLine("$step ready")
                        $decision = Read-PlanLine $Process 'removal-approval'
                        if ($decision -cnotin "$step approved","$step denied") { throw 'Unexpected uninstall decision.' }
                        $awaitingApproval = $false
                        if ($decision -ceq "$step denied") { throw 'Platform purge safety changed.' }
                        # A subsequent failure cannot undo the approval already received.
                        if ($step -ceq 'data') { $dataApproved = $true }
                        Assert-RemovalScope $step
                    }
                    switch ($step) {
                        'guardian' {
                            Remove-Registration 'RelaxKonOSGuardian'
                            Remove-PlatformEntry (Join-Path $InstallRoot 'guardian-service') $InstallRoot
                        }
                        'programs' { Remove-PlatformPrograms }
                        'data' { Remove-PlatformData }
                    }
                }
            }
        } catch {
            # A lost decision leaves the pipe out of sync. Never send a reply or
            # issue a second read while the first one may still be outstanding.
            if ($awaitingApproval) { throw }
            $failure = $_
            $reply = "$step failed"
        }
        $Process.StandardInput.WriteLine($reply)
        if ($failure) { break }
        $completed++
    }
    if (-not $line.StartsWith('receipt ')) { $line = Read-PlanLine $Process 'receipt' }
    $Process.StandardInput.Close()
    $expectedCode = if ($failure) { 66 } else { 0 }
    if (-not $line.StartsWith('receipt ') -or -not $Process.WaitForExit(30000) -or
        $Process.ExitCode -ne $expectedCode) { throw 'Missing final uninstall receipt.' }
    Read-PlanLine $Process 'end'
    $receipt = $line.Substring(8) | ConvertFrom-Json
    Assert-PlanReceipt $receipt $plan $steps $completed -DataApproved:$dataApproved -Resumed:([bool]$ResumePlan -and $componentBatch -cne 'none')
    $firstProgram = if ($choice -eq 'remove') { 'guardian' } else { 'programs' }
    $prefix = if ($Mode -eq 'windowsSystem') { 'uninstall.system_' } else { 'uninstall.user_' }
    # A denied approval precedes the first removal. Exceptions during removal
    # must not issue a new grant even if the installation stamp still matches.
    if ($failure -and $retryEligible -and $receipt.failed.Count -eq 1 -and (
        ($step -ceq 'verify-components' -and $receipt.failed[0].errorCode -ceq ($prefix + 'verify-components_failed')) -or
        ($RemoveData -and !$KeepGuardian -and $step -ceq $firstProgram -and $decision -ceq "$step denied" -and
            $receipt.failed[0].errorCode -ceq ($prefix + 'purge_drift')))) {
        Save-RetryGrant $plan.planId $confirmation $line.Substring(8)
    }
    Write-Output ('uninstall-execution ' + $line.Substring(8))
    if ($failure) { throw $failure }
}

function Close-CoordinatorWorkspace($Owner) {
    try {
        $Owner.StandardInput.Close()
        if (!$Owner.WaitForExit(60000) -or $Owner.ExitCode -ne 0) {
            throw 'Uninstall coordinator workspace cleanup was not confirmed.'
        }
    } finally { $Owner.Dispose() }
}
function Start-CoordinatorWorkspace([string]$Workspace,[string]$Source,[string]$Scope) {
    $scriptPath = Join-Path $PSScriptRoot '..\windows\RelaxKonOSUninstallWorkspace.ps1'
    $hostName = if ($PSVersionTable.PSEdition -eq 'Desktop') { 'powershell.exe' } else { 'pwsh.exe' }
    $owner = [Diagnostics.Process]::new()
    $start = $owner.StartInfo
    $start.FileName = Join-Path $PSHOME $hostName
    $start.WorkingDirectory = [IO.Path]::GetDirectoryName($Workspace)
    $start.Arguments = @('-NoProfile','-NonInteractive','-File',(Quote-Argument $scriptPath),
        '-Mode',$Scope,'-Name',[IO.Path]::GetFileName($Workspace),'-Source',(Quote-Argument $Source)) -join ' '
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $running = $false
    try {
        $running = $owner.Start()
        if (!$running) { throw 'Uninstall workspace process unavailable.' }
        $owner.BeginErrorReadLine()
        $ready = $owner.StandardOutput.ReadLineAsync()
        if (!$ready.Wait(90000) -or !$ready.Result -or $ready.Result -cne ('ready ' + (Get-PhysicalDirectory $Workspace))) {
            throw 'Unverified uninstall workspace.'
        }
        return $owner
    } catch {
        if ($running) { Close-CoordinatorWorkspace $owner } else { $owner.Dispose() }
        throw
    }
}

# Windows locks the executable and loaded libraries until exit. Run only the
# release runtime and assemblies outside both trees, without host configuration.
$revision = Get-RemovalRevision
$componentBatch = if ($RemoveComponents) { $RemoveComponents } else { 'none' }
$retryEligible = -not ($approvalIds.Count) -and (
    ($RemoveData -and !$KeepGuardian -and $componentBatch -ceq 'none') -or $componentBatch -ceq 'mihomo' -or
    ($Mode -eq 'windowsSystem' -and $componentBatch -cin @('smb','smb,mihomo')))
$grantPath = Join-Path $InstallRoot 'uninstall-retry.dpapi'
if ($ResumePlan -and (-not $retryEligible -or $ResumePlan -cnotmatch '^uplan-[a-f0-9]{32}$')) { throw 'Unsupported retry scope.' }
$parent = if ($Mode -eq 'windowsUser') { [Environment]::GetFolderPath('LocalApplicationData') } else { [Environment]::GetFolderPath('ProgramFiles') }
[void](Get-PhysicalDirectory $parent)
$work = Join-Path $parent ('RelaxKonOS-Uninstall-' + [guid]::NewGuid().ToString('N'))
foreach ($root in @($InstallRoot,$DataRoot)) {
    if ($work.StartsWith($root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe coordinator location.' }
}
$driver = [Diagnostics.Process]::new()
$started = $false
$workspaceOwner = Start-CoordinatorWorkspace $work $serverRoot $Mode
try {
    $start = $driver.StartInfo
    $start.WorkingDirectory = $work
    $start.FileName = Join-Path $work 'RelaxKonOS.Server.exe'
    $action = if ($Mode -eq 'windowsUser') { 'coordinate-user-uninstall' } else { 'coordinate-system-uninstall' }
    if ($ResumePlan) { $action = $action.Replace('coordinate-', 'resume-') }
    $start.Arguments = @($action,$revision,$retention,$choice,(Quote-Argument $InstallRoot),(Quote-Argument $DataRoot),$componentBatch,$businessSelection) -join ' '
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $started = $driver.Start()
    if (-not $started) { throw 'Could not start uninstall coordinator.' }
    $driver.BeginErrorReadLine()
    try { Invoke-RemovalPlan $driver } finally {
        try { Close-RemovalPublication } finally { Restore-Registrations }
    }
} finally {
    try {
        if ($started -and -not $driver.HasExited) {
            $driver.StandardInput.Close()
            if (-not $driver.WaitForExit(5000)) { $driver.Kill(); $driver.WaitForExit() }
        }
    } finally {
        $driver.Dispose()
        Close-CoordinatorWorkspace $workspaceOwner
    }
}
if ($RemoveData) { Write-Host $Text.dataRemoved -ForegroundColor Green }
else { Write-Host $Text.dataKept -ForegroundColor Yellow }
if ($KeepGuardian) { Write-Host 'Independent Guardian and its state were retained.' }
Write-Host $Text.removed -ForegroundColor Green
} finally { $deploymentLease.Dispose() }
