[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('windowsSystem', 'windowsUser')][string] $Mode,
    [Parameter(Mandatory)][string] $Bundle,
    [ValidatePattern('^[a-fA-F0-9]{64}$')][string] $ExpiryFixtureSha256,
    [switch] $ExerciseBusinessDataRetention,
    [switch] $ExerciseNginxStorageOnly,
    [switch] $ExerciseGitStorageOnly,
    [switch] $ExerciseGitUninstall,
    [switch] $ExerciseCleanupRetry,
    [switch] $ExercisePartialDataOnly,
    [switch] $ExerciseIdentityScopeOnly,
    [switch] $ExercisePartialDatabaseOnly,
    [switch] $ExerciseLateJournalOnly,
    [switch] $JournalAtRemoval,
    [switch] $ExercisePartialProgramOnly,
    [switch] $ExerciseComponentBatchOnly,
    [switch] $ExerciseComponentRetryOnly,
    [switch] $ExerciseRetirementUninstallOnly,
    [switch] $ExerciseInboundRuntimeOnly,
    [switch] $ExerciseInboundUninstallOnly,
    [switch] $RemoteInboundCheckpoint,
    [switch] $ExerciseInboundDesktopOnly,
    [switch] $ExerciseInboundAndroidOnly,
    [switch] $InboundPrincipal,
    [switch] $InboundSubscription,
    [switch] $InboundDraft,
    [switch] $InboundRetirement,
    [switch] $RetirementHandoff,
    [switch] $ExerciseCertificateExpiryOnly,
    [switch] $ExerciseCertificateUninstallOnly,
    [switch] $ExerciseCertificateDesktopOnly,
    [switch] $ExerciseCertificateAndroidOnly,
    [switch] $ExerciseCertificateRemoteBatchOnly,
    [switch] $ExerciseBookmarkUninstallOnly,
    [securestring] $PersonalOwnerPassword,
    [switch] $ExerciseBookmarkDesktopOnly,
    [switch] $ExerciseHistoryDesktopOnly,
    [switch] $ExerciseComposeUninstallOnly,
    [switch] $ExerciseComposePipeOnly,
    [switch] $ExerciseComposeBatchOnly,
    [switch] $ExerciseDeploymentUninstallOnly,
    [switch] $ExerciseDeploymentCustomOnly,
    [switch] $ExerciseDeploymentSplitOnly,
    [switch] $ExerciseDeploymentLockedOnly,
    [switch] $ExerciseDeploymentBatchOnly,
    [switch] $ExerciseComposeDesktopOnly,
    [switch] $ExerciseComposeAndroidOnly,
    [switch] $ExerciseComposeRemoteDesktopBatchOnly,
    [switch] $ExerciseComposeAndroidBatchOnly,
    [switch] $ExerciseBackupUninstallOnly,
    [switch] $ExerciseBackupDesktopOnly,
    [switch] $ExerciseBackupAndroidOnly,
    [switch] $TabletRecords,
    [switch] $ExerciseBackupCustomOnly,
    [switch] $ExerciseBackupBatchOnly,
    [switch] $ExerciseBackupRemoteBatchOnly,
    [switch] $ExerciseBackupLockedOnly,
    [switch] $ExerciseProxyUninstallOnly,
    [switch] $ExerciseProxyAndroidOnly,
    [switch] $ExerciseTunnelUninstallOnly,
    [ValidateSet('definition','profile')][string] $ExerciseTunnelAndroid,
    [switch] $ExerciseProxyDesktopOnly,
    [switch] $ExerciseTunnelDesktopOnly,
    [switch] $ExerciseNginxOnly,
    [switch] $ExerciseRunningNginxOnly,
    [switch] $ExerciseNginxReloadRecoveryOnly,
    [switch] $ExerciseNginxWithdrawalRecoveryOnly,
    [switch] $ExerciseNginxPublicationRecoveryOnly,
    [switch] $ExerciseNginxCertificatePublicationOnly,
    [switch] $ExerciseNginxBlankProviderOnly,
    [switch] $ExerciseNginxRetentionOnly,
    [switch] $ExerciseNginxRecoveryOnly,
    [switch] $WaitForNginxReader,
    [switch] $ExerciseNginxDesktopOnly,
    [switch] $ExerciseNginxAndroidOnly,
    [switch] $ExerciseNginxBookmarkOnly,
    [switch] $ExerciseNginxBookmarkConflictOnly,
    [ValidatePattern('^[a-fA-F0-9]{64}$')][string] $GuardianTreeSha256,
    [switch] $ExerciseGuardianPending,
    [switch] $ExerciseGuardianHandoff,
    [switch] $ExerciseGuardianStream,
    [switch] $ExerciseLatePurgeRefusal,
    [switch] $ExerciseSqlitePurgeOnly,
    [switch] $ExerciseTailscaleDisable,
    [switch] $ConfirmMachineChanges
)
$ErrorActionPreference = 'Stop'
if ($ExerciseGitUninstall) { $ExerciseGitStorageOnly = $true }
$ProgressPreference = 'SilentlyContinue'
if (-not $ConfirmMachineChanges) { throw 'Run only in an isolated fresh Windows VM with -ConfirmMachineChanges.' }
if ($RemoteInboundCheckpoint -and (!$ExerciseInboundUninstallOnly -or $Mode -ne 'windowsSystem' -or
    ![Console]::IsInputRedirected -or ![Console]::IsOutputRedirected)) {
    throw 'Use a private controller pipe for the Windows system inbound uninstall test.'
}
$browserDesktop = $ExerciseBookmarkDesktopOnly -or $ExerciseHistoryDesktopOnly
$inboundKinds = @($InboundPrincipal,$InboundSubscription,$InboundDraft,$InboundRetirement,$RetirementHandoff | Where-Object { $_ })
if ($inboundKinds.Count -gt 1 -or ($inboundKinds.Count -and
    ($ExerciseInboundUninstallOnly -or !($ExerciseInboundDesktopOnly -xor $ExerciseInboundAndroidOnly)))) {
    throw 'Choose one inbound client and one target type.'
}
$deferredRetirement = $ExerciseRetirementUninstallOnly -or $RetirementHandoff
$inboundExercise = $ExerciseRetirementUninstallOnly -or $ExerciseInboundRuntimeOnly -or $ExerciseInboundUninstallOnly -or $ExerciseInboundDesktopOnly -or $ExerciseInboundAndroidOnly
$remoteCertificate = $ExerciseCertificateAndroidOnly -or $ExerciseCertificateRemoteBatchOnly
$certificateExercise = $inboundExercise -or $ExerciseCertificateExpiryOnly -or $ExerciseCertificateUninstallOnly -or $ExerciseCertificateDesktopOnly -or $remoteCertificate
$desktopRecords = $ExerciseNginxDesktopOnly -or $ExerciseInboundDesktopOnly -or $ExerciseCertificateDesktopOnly -or $ExerciseComposeDesktopOnly -or $browserDesktop -or $ExerciseBackupDesktopOnly -or $ExerciseProxyDesktopOnly -or $ExerciseTunnelDesktopOnly
$nginxBookmark = $ExerciseNginxBookmarkOnly -or $ExerciseNginxBookmarkConflictOnly
$nginxClient = $ExerciseNginxDesktopOnly -or $ExerciseNginxAndroidOnly
if ($ExerciseNginxBlankProviderOnly) { $ExerciseNginxCertificatePublicationOnly = $true }
if ($ExerciseNginxCertificatePublicationOnly) {
    if ($Mode -ne 'windowsSystem' -or (Get-NetTCPConnection -State Listen | Where-Object LocalPort -eq 443)) {
        throw 'Certificate publication needs an isolated Windows system installation and unused TCP port 443.'
    }
    . "$PSScriptRoot\WindowsCertificateFixtureClient.ps1"
    $ExerciseNginxPublicationRecoveryOnly = $true
}
if ($ExerciseNginxWithdrawalRecoveryOnly -or $ExerciseNginxPublicationRecoveryOnly) { $ExerciseNginxReloadRecoveryOnly = $true }
if ($ExerciseNginxReloadRecoveryOnly) { $ExerciseRunningNginxOnly = $true }
$runningNginx = $nginxClient -or $ExerciseRunningNginxOnly -or $nginxBookmark -or $ExerciseNginxRetentionOnly -or $ExerciseNginxRecoveryOnly
$exerciseNginx = $ExerciseNginxOnly -or $runningNginx
$remoteBackup = $ExerciseBackupRemoteBatchOnly -or $ExerciseBackupAndroidOnly
$backupBatch = $ExerciseBackupBatchOnly -or $ExerciseBackupRemoteBatchOnly
$exerciseBackup = $backupBatch -or $ExerciseBackupAndroidOnly -or $ExerciseBackupLockedOnly -or $ExerciseBackupUninstallOnly -or $ExerciseBackupDesktopOnly -or $ExerciseBackupCustomOnly
$composeAndroid = $ExerciseComposeAndroidOnly -or $ExerciseComposeAndroidBatchOnly
$remoteCompose = $ExerciseComposeRemoteDesktopBatchOnly -or $composeAndroid
$composeBatch = $ExerciseComposeBatchOnly -or $ExerciseComposeRemoteDesktopBatchOnly -or $ExerciseComposeAndroidBatchOnly
$clientCompose = $ExerciseComposeDesktopOnly -or $remoteCompose
$simulateCompose = $ExerciseComposePipeOnly -or $composeBatch -or $clientCompose
$exerciseDeployment = $ExerciseDeploymentUninstallOnly -or $ExerciseDeploymentCustomOnly -or $ExerciseDeploymentSplitOnly -or $ExerciseDeploymentLockedOnly -or $ExerciseDeploymentBatchOnly
$exerciseCompose = $ExerciseComposeUninstallOnly -or $simulateCompose
if (($exerciseCompose -or $exerciseDeployment) -and $PSVersionTable.PSVersion -lt [version]'7.5') { throw 'Compose checks require PowerShell 7.5 or later.' }
$personalBackup = $Mode -eq 'windowsUser' -and ($ExerciseBackupUninstallOnly -or $ExerciseBackupBatchOnly -or $ExerciseBackupLockedOnly)
$personalCompose = $Mode -eq 'windowsUser' -and ($ExerciseComposeUninstallOnly -or $ExerciseComposeBatchOnly)
$personalDeployment = $Mode -eq 'windowsUser' -and ($ExerciseDeploymentUninstallOnly -or $ExerciseDeploymentLockedOnly)
$personalProxy = $Mode -eq 'windowsUser' -and $ExerciseProxyUninstallOnly
$personalTunnel = $Mode -eq 'windowsUser' -and $ExerciseTunnelUninstallOnly
$personalCertificate = $Mode -eq 'windowsUser' -and $ExerciseCertificateUninstallOnly
$personalNginx = $Mode -eq 'windowsUser' -and ($ExerciseNginxRetentionOnly -or $ExerciseNginxRecoveryOnly)
if ($WaitForNginxReader -and !$personalNginx) { throw 'External reader requires a personal Nginx retention or recovery test.' }
$personalRecords = $personalNginx -or $personalCertificate -or $personalTunnel -or $personalProxy -or $personalDeployment -or $personalCompose -or
    $personalBackup -or ($Mode -eq 'windowsUser' -and ($ExerciseBookmarkUninstallOnly -or $ExerciseGitStorageOnly))
if ($PSBoundParameters.ContainsKey('PersonalOwnerPassword') -and !$personalRecords) {
    throw 'Owner credentials are only used by personal record removal cases.'
}
if ($TabletRecords -and ($Mode -ne 'windowsSystem' -or
    !($ExerciseBackupRemoteBatchOnly -or $ExerciseProxyAndroidOnly -or $ExerciseTunnelAndroid))) {
    throw 'Expected a Windows system tablet record review.'
}
$useHttps = $ExerciseGitStorageOnly -or $TabletRecords -or $nginxClient -or $certificateExercise -or $ExerciseBookmarkUninstallOnly -or $personalRecords
if ($useHttps) {
    if ($PSVersionTable.PSVersion -lt [version]'7.5') { throw 'HTTPS checks require PowerShell 7.5 or later.' }
    . "$PSScriptRoot\WindowsCertificateFixtureClient.ps1"
}
if ($ExerciseGuardianStream -and ($PSBoundParameters.Keys | Where-Object {
    $_ -notin 'Mode','Bundle','ExerciseGuardianStream','ConfirmMachineChanges'
})) { throw 'Use the dedicated WindowsSystem Guardian stream fixture.' }
$exerciseRecords = $ExerciseGuardianStream -or $ExerciseGitStorageOnly -or $certificateExercise -or $exerciseDeployment -or $exerciseCompose -or $ExerciseProxyAndroidOnly -or $ExerciseTunnelAndroid -or $exerciseBackup -or $exerciseNginx -or $ExerciseBookmarkUninstallOnly -or $ExerciseProxyUninstallOnly -or $desktopRecords -or $ExerciseTunnelUninstallOnly
$desktopFixture = Join-Path $PSScriptRoot 'desktop\RelaxKonOS.WindowPreviews.Tests.exe'
if (($desktopRecords -or $ExerciseGuardianStream) -and !(Test-Path -LiteralPath $desktopFixture -PathType Leaf)) { throw 'Missing desktop fixture.' }
if ($exerciseRecords -and (($Mode -ne 'windowsSystem' -and !$personalRecords) -or $PSVersionTable.PSVersion.Major -lt 7 -or
    @($PSBoundParameters.Keys | Where-Object {
        $_ -like 'Exercise*' -or $_ -like '*Sha256'
    }).Count -ne 1)) { throw 'Run one supported account removal case on an isolated VM with pwsh.' }
if ($JournalAtRemoval -and !$ExerciseLateJournalOnly) { throw 'JournalAtRemoval requires the late journal test.' }
if ($ExerciseLateJournalOnly -and @($PSBoundParameters.Keys | Where-Object {
    $_ -notin 'Mode','Bundle','ConfirmMachineChanges','ExerciseLateJournalOnly','JournalAtRemoval'
}).Count) { throw 'Run the late journal test separately.' }
if ($ExercisePartialDatabaseOnly -and @($PSBoundParameters.Keys | Where-Object {
    $_ -like 'Exercise*' -and $_ -ne 'ExercisePartialDatabaseOnly' -or $_ -like '*Sha256'
}).Count) { throw 'Run the locked database test separately.' }
if ($ExercisePartialProgramOnly -and @($PSBoundParameters.Keys | Where-Object {
    $_ -like 'Exercise*' -and $_ -ne 'ExercisePartialProgramOnly' -or $_ -like '*Sha256'
}).Count) { throw 'Run the locked program test separately.' }
if ($ExerciseIdentityScopeOnly -and @($PSBoundParameters.Keys | Where-Object {
    $_ -notin 'Mode','Bundle','ExerciseIdentityScopeOnly','ConfirmMachineChanges'
}).Count) { throw 'Run the identity preflight case separately on an empty VM.' }
if ($ExercisePartialDataOnly -and @($PSBoundParameters.Keys | Where-Object {
    $_ -like 'Exercise*' -and $_ -ne 'ExercisePartialDataOnly' -or $_ -like '*Sha256'
}).Count) { throw 'Run the locked file test separately.' }
if ($ExerciseComponentRetryOnly -and @($PSBoundParameters.Keys | Where-Object {
    $_ -like 'Exercise*' -and $_ -ne 'ExerciseComponentRetryOnly' -or $_ -like '*Sha256'
}).Count) { throw 'Run the component retry case separately.' }
if ($ExerciseComponentBatchOnly -and @($PSBoundParameters.Keys | Where-Object {
    $_ -like 'Exercise*' -and $_ -ne 'ExerciseComponentBatchOnly' -or $_ -like '*Sha256'
}).Count) { throw 'Run the component batch case separately.' }
if (($ExerciseNginxOnly -or $ExerciseNginxWithdrawalRecoveryOnly -or $ExerciseNginxPublicationRecoveryOnly) -and $PSVersionTable.PSVersion -lt [version]'7.5') { throw 'Publication checks require PowerShell 7.5 or later.' }
if ($exerciseNginx) {
    $nginxArchive = Join-Path $PSScriptRoot 'nginx-1.30.6.zip'
    if ((Get-FileHash -LiteralPath $nginxArchive).Hash -ne 'c6ee35edb0a861063323f709192ae50d1eefaf2ea7d00678bd2b22d8542dc61e' -or
        (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'retained-nginx')) -or
        (Get-Process nginx -ErrorAction SilentlyContinue) -or (Get-Service '*nginx*' -ErrorAction SilentlyContinue)) {
        throw 'Expected a clean VM and pinned Nginx archive.'
    }
}
if ($ExerciseNginxAndroidOnly -or $ExerciseInboundAndroidOnly -or $remoteCertificate -or $remoteCompose -or $ExerciseProxyAndroidOnly -or $remoteBackup -or $ExerciseTunnelAndroid) {
    if (![Console]::IsInputRedirected -or ![Console]::IsOutputRedirected) { throw 'Requires private client acceptance pipes.' }
    $mobileSecret = [Console]::ReadLine()
    if ($mobileSecret -cnotmatch '\AAa1![0-9a-f]{60}\z') { throw 'Expected a one-time test account secret.' }
}
$personal = $Mode -eq 'windowsUser'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$admin = ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if ($ExerciseNginxStorageOnly -and ($personal -or
    @($PSBoundParameters.Keys | Where-Object { $_ -notin 'Mode','Bundle','ExerciseNginxStorageOnly','ConfirmMachineChanges' }).Count)) {
    throw 'Run the storage-only case separately on a clean Windows system VM.'
}
if ($ExerciseTailscaleDisable -and ($personal -or !$ExerciseSqlitePurgeOnly)) {
    throw 'The SCM disable test requires windowsSystem and ExerciseSqlitePurgeOnly.'
}
if ($ExerciseSqlitePurgeOnly -and ($ExerciseGuardianHandoff -or $GuardianTreeSha256 -or $ExerciseGuardianPending -or
    $ExerciseLatePurgeRefusal -or $ExerciseCleanupRetry -or $ExerciseBusinessDataRetention -or $ExpiryFixtureSha256)) {
    throw 'Run the SQLite purge case separately.'
}
if ($ExerciseGuardianHandoff -and ($GuardianTreeSha256 -or $ExerciseGuardianPending)) {
    throw 'Run live handoff separately from controller recovery.'
}
if (($GuardianTreeSha256 -or $ExerciseGuardianPending -or $ExerciseGuardianHandoff) -and ($personal -or $ExerciseCleanupRetry -or $ExerciseBusinessDataRetention -or
    $ExerciseLatePurgeRefusal -or $ExpiryFixtureSha256)) { throw 'Select only Guardian recovery on an empty system VM.' }
if ($admin -eq $personal) { throw 'System requires elevation. Personal requires an interactive standard token.' }
$install = Join-Path $Bundle 'deployment\bootstrap\Install-RelaxKonOS.ps1'
$uninstall = Join-Path $Bundle 'deployment\bootstrap\Uninstall-RelaxKonOS.ps1'
$program = if ($personal) { Join-Path $env:LOCALAPPDATA 'RelaxKonOS-Personal\program' } else { Join-Path $env:ProgramFiles 'RelaxKonOS' }
$data = if ($personal) { Join-Path $env:LOCALAPPDATA 'RelaxKonOS-Personal\data' } else { Join-Path $env:ProgramData 'RelaxKonOS' }
[string[]]$services = if ($personal) { 'RelaxKonOSPersonalHelper-' + $identity.User.Value } else {
    @('RelaxKonOSGuardian','RelaxKonOSPrivilegedHelper','RelaxKonOSProxyExpiry','RelaxKonOSCertificateRenewal', 'RelaxKonOSSubscriptionRefresh', 'RelaxKonOSTunnelWatch','RelaxKonOSServer')
}
$startup = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
function Test-PersonalStartup {
    return [bool](Get-ItemProperty -LiteralPath $startup -Name RelaxKonOSPersonal -ErrorAction SilentlyContinue)
}
if ((Test-Path -LiteralPath $program) -or (Test-Path -LiteralPath $data) -or
    (Get-Service -Name 'RelaxKonOS*' -ErrorAction SilentlyContinue) -or
    (Get-Process -Name 'RelaxKonOS*' -ErrorAction SilentlyContinue) -or (Test-PersonalStartup) -or
    ($personal -and (Test-Path -LiteralPath (Join-Path $env:ProgramFiles ('RelaxKonOS-Personal\' + $identity.User.Value))))) {
    throw 'Existing installation or startup detected. Refusing acceptance.'
}
$stateFile = Join-Path $data 'install-state.json'
function Get-NginxLauncherSnapshot([string]$Root) {
    # Only the independent launcher's history can predate this test.
    $rows = [Collections.Generic.List[string]]::new()
    foreach ($entry in Get-ChildItem -LiteralPath $Root -Force -ErrorAction Stop) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected receipt directory.' }
        if (!$entry.PSIsContainer -and $entry.Name -ceq 'deploy.lock') {
            $rows.Add('lock=' + (Get-FileHash -LiteralPath $entry.FullName -ErrorAction Stop).Hash)
        } elseif ($entry.PSIsContainer -and $entry.Name -ceq 'operations') {
            $rows.Add('operations')
            foreach ($file in Get-ChildItem -LiteralPath $entry.FullName -Force -ErrorAction Stop) {
                if ($file.PSIsContainer -or $file.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                    throw 'Unexpected receipt directory.'
                }
                $rows.Add($file.Name + '=' + (Get-FileHash -LiteralPath $file.FullName -ErrorAction Stop).Hash)
            }
        } else { throw 'Unexpected receipt directory.' }
    }
    $rows.Sort([StringComparer]::Ordinal)
    return ($rows -join '|')
}
$receiptBase = if ($personal) { $env:LOCALAPPDATA } else { $env:ProgramData }
$receiptRoot = Join-Path $receiptBase 'RelaxKonOS-Deployment'
$existingAudit = Test-Path -LiteralPath $receiptRoot
# The stream test does not read or clear component receipts. Leave existing operation history alone.
if (($ExerciseComponentBatchOnly -or $ExerciseComponentRetryOnly -or $exerciseRecords) -and $existingAudit -and (
    ((Get-Item -LiteralPath $receiptRoot -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    (!$ExerciseGuardianStream -and !$ExerciseNginxRecoveryOnly -and [IO.Directory]::GetFileSystemEntries($receiptRoot).Length))) { throw 'Unexpected receipt directory.' }
if ($ExerciseNginxRecoveryOnly -and $existingAudit) {
    $launcherSnapshot = Get-NginxLauncherSnapshot $receiptRoot
}
if ($ExerciseCleanupRetry -and (Test-Path -LiteralPath $receiptRoot)) {
    throw 'The cleanup retry requires a clean VM without existing external receipts.'
}
$outside = Join-Path $PSScriptRoot ('independent-' + [guid]::NewGuid().ToString('N'))
[IO.File]::WriteAllText($outside,'independent')
$marker = Join-Path $data 'server\acceptance-marker'
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()
$options = @{Mode=$Mode; Language='en-US'; InstallRoot=$program; DataRoot=$data; NonInteractive=$true}
function Read-Record { return ([IO.File]::ReadAllText($stateFile) | ConvertFrom-Json) }
function Assert-Health {
    if ($useHttps) {
        $http = [CertificateFixtureClient]::Open("https://127.0.0.1:$port/",$script:certificatePin)
        try {
            if ((Invoke-CertificateFixtureRequest GET healthz).status -ne 'healthy') { throw 'HTTPS health failed.' }
        } finally { $http.Dispose() }
    } elseif ((Invoke-RestMethod -Uri "http://127.0.0.1:$port/healthz" -TimeoutSec 10).status -ne 'healthy') { throw 'Health failed.' }
    foreach ($service in $services) {
        if ($ExerciseCertificateExpiryOnly -and $service -eq 'RelaxKonOSGuardian') {
            if (Get-Service $service -ErrorAction SilentlyContinue) { throw 'Guardian should not supervise the offline exercise.' }
            continue
        }
        if ((Get-Service -Name $service).Status -ne 'Running') { throw "Not running $service" }
    }
    if ($personal -and -not (Test-PersonalStartup)) { throw 'Missing startup registration.' }
}
function Assert-SubscriptionPermissions([string]$Server, [string]$Root) {
    $sid = ([Security.Principal.NTAccount]::new('NT SERVICE','RelaxKonOSSubscriptionRefresh')).Translate([Security.Principal.SecurityIdentifier])
    $expiry = ([Security.Principal.NTAccount]::new('NT SERVICE','RelaxKonOSProxyExpiry')).Translate([Security.Principal.SecurityIdentifier])
    foreach ($entry in 'Proxy','Proxy\state','Proxy\config','Proxy\config\profiles','Proxy\logs','Proxy\engines') {
        $acl = Get-Acl -LiteralPath (Join-Path $Root $entry)
        $rules = @($acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) |
            Where-Object { $_.IdentityReference -eq $expiry })
        if ($entry -in 'Proxy','Proxy\state','Proxy\config') {
            if ($rules.Count -ne 1 -or $rules[0].AccessControlType -ne 'Allow' -or $rules[0].IsInherited -or
                $rules[0].InheritanceFlags -ne 'None' -or $rules[0].PropagationFlags -ne 'None' -or
                $rules[0].FileSystemRights -ne [Security.AccessControl.FileSystemRights]'ReadAttributes, Synchronize') {
                throw "Unexpected expiry SID rights for $entry."
            }
        } elseif ($rules.Count) { throw "Expiry SID has unexpected access to $entry." }
    }
    $ancestor = Get-Acl -LiteralPath (Join-Path $Root 'Proxy')
    $top = @($ancestor.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) |
        Where-Object { $_.IdentityReference -eq $sid })
    if ($top.Count -ne 1 -or $top[0].AccessControlType -ne 'Allow' -or $top[0].InheritanceFlags -ne 'None' -or
        $top[0].FileSystemRights -ne [Security.AccessControl.FileSystemRights]'ReadAttributes, Synchronize') {
        throw 'Subscription SID requires read attributes and synchronize only on the proxy root.'
    }
    $expected = @{
        'server\relaxkonos.db' = 'Modify'
        'Proxy\config\profiles' = 'Modify'
        'Proxy\logs' = 'Modify'
        'Proxy\engines' = 'ReadAndExecute'
        'Proxy\state' = 'Read'
        'Proxy\config' = 'Read'
    }
    foreach ($entry in $expected.GetEnumerator()) {
        $acl = Get-Acl -LiteralPath (Join-Path $Root $entry.Key)
        $rules = @($acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) |
            Where-Object { $_.IdentityReference -eq $sid })
        if ($rules.Count -ne 1 -or $rules[0].AccessControlType -ne 'Allow' -or
            $rules[0].FileSystemRights -ne [Security.AccessControl.FileSystemRights]($entry.Value + ', Synchronize')) {
            throw "Unexpected subscription SID rights for $($entry.Key)."
        }
    }
    foreach ($file in @('appsettings.host.json','appsettings.proxy-expiry.json','appsettings.renewal.json')) {
        $acl = Get-Acl -LiteralPath (Join-Path $Server $file)
        if (!$acl.AreAccessRulesProtected -or ($acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) |
            Where-Object { $_.IdentityReference -eq $sid })) { throw "Unexpected worker grant for $file." }
    }
    foreach ($entry in @('server\managed-certificates','docker-compose','guardian','Proxy\config\inbound','Proxy\state\inbound','Proxy\expiry-audit')) {
        $acl = Get-Acl -LiteralPath (Join-Path $Root $entry)
        if ($acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) |
            Where-Object { $_.IdentityReference -eq $sid }) { throw "Unexpected subscription SID rule for $entry." }
    }
}
function Read-Identity {
    $record = Read-Record
    if ($record.installed -ne $true -or $record.installationId -cnotmatch '^rki-[0-9a-f]{32}$' -or
        $record.mode -ne $Mode -or $record.installRoot -ne $program -or $record.dataRoot -ne $data) { throw 'Invalid identity.' }
    $config = Join-Path $program ('versions\' + $record.version + '\server\appsettings.host.json')
    $settings = [IO.File]::ReadAllText($config) | ConvertFrom-Json
    if ($settings.Jwt.Secret.Length -lt 32 -or -not $settings.Observability.InstanceId -or
        $settings.Observability.AuditHmacKey.Length -lt 32) { throw 'Missing identity keys.' }
    $identity = @($record.installationId, $settings.Jwt.Secret, $settings.Observability.InstanceId, $settings.Observability.AuditHmacKey)
    if (-not $personal) {
        $worker = [IO.File]::ReadAllText((Join-Path (Split-Path -Parent $config) 'appsettings.proxy-expiry.json')) | ConvertFrom-Json
        $key = $worker.Observability.AuditHmacKey
        if ([Convert]::FromBase64String($key).Length -ne 32 -or $key -ceq $settings.Observability.AuditHmacKey) {
            throw 'Missing or reused expiry audit key.'
        }
        $identity += $key
    }
    return $identity
}
function Install-Candidate {
    $tls = if ($useHttps) { 'self-signed' } else { 'none' }
    # The app validates the IP SAN even after reviewing the self-signed leaf.
    $identities = if ($ExerciseGitStorageOnly -or $TabletRecords -or $ExerciseNginxAndroidOnly -or $ExerciseInboundAndroidOnly -or $ExerciseBookmarkUninstallOnly -or $personalRecords) { @{SelfSignedIdentities='localhost,127.0.0.1'} } else { @{} }
    if ($ExerciseCertificateExpiryOnly) { $identities.GuardianEnabled = 'false' }
    & $install @options -BundlePath $Bundle -ServerPort $port -NetworkProfile local -CertificateMode $tls @identities
    if ($useHttps) {
        $config = Join-Path $program ('versions\' + (Read-Record).version + '\server\appsettings.host.json')
        $bootstrap = ([IO.File]::ReadAllText($config) | ConvertFrom-Json).Kestrel.Certificates.Default
        if ($bootstrap.Path -ne "$data\server\certificates\bootstrap.pfx") { throw 'Unexpected bootstrap certificate.' }
        $pfx = [Security.Cryptography.X509Certificates.X509CertificateLoader]::LoadPkcs12FromFile(
            $bootstrap.Path, $bootstrap.Password, [Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet)
        try { $script:certificatePin = $pfx.GetCertHashString('SHA256') } finally { $pfx.Dispose() }
    }
    Assert-Health
    if (-not $personal) {
        Assert-SubscriptionPermissions (Join-Path $program ('versions\' + (Read-Record).version + '\server')) $data
        if ($ExerciseCertificateExpiryOnly) {
            if ((Read-Record).guardianEnabled -ne $false) { throw 'Expected an unsupervised Core.' }
            return
        }
        $agentJournal = Join-Path $data 'guardian\workload-events.db'
        $coreJournal = Join-Path $data 'server\event-alerts.db'
        $until = [DateTime]::UtcNow.AddSeconds(30)
        do {
            if ((Test-Path -LiteralPath $agentJournal -PathType Leaf) -and
                (Test-Path -LiteralPath $coreJournal -PathType Leaf) -and
                (Get-Item -LiteralPath $agentJournal).Length -gt 0 -and
                (Get-Item -LiteralPath $coreJournal).Length -gt 0) { return }
            Start-Sleep -Milliseconds 500
        } while ([DateTime]::UtcNow -lt $until)
        throw 'Persistent Guardian and Core journals are missing.'
    }
}
function Assert-ExpiryRead([string] $auditFile) {
    $archive = Join-Path $PSScriptRoot 'stateless-win-fixture.zip'
    if ((Get-FileHash -LiteralPath $archive).Hash -ne $ExpiryFixtureSha256) { throw 'Wrong expiry fixture package.' }
    $fixtureName = 'RelaxKonOSAcceptanceExpiry'
    $dir = Join-Path $env:ProgramFiles ('RelaxKonOS-ExpiryFixture-' + [guid]::NewGuid().ToString('N'))
    $exe = Join-Path $dir 'RelaxKonOS.ModuleHost.Windows.Tests.exe'
    $output = Join-Path $dir 'fixture'
    $state = Join-Path $data 'Proxy\state\inbound\proxy-server.protected'
    $head = Join-Path $data 'Proxy\config\inbound\proxy-server.head'
    $index = $state + '.expiry'
    foreach ($file in @($dir,$head,$state,$index,($state+'.staged'))) {
        if (Test-Path -LiteralPath $file) { throw 'Expected an unused expiry fixture and empty installation.' }
    }
    if (Get-Service -Name 'RelaxKonOSComponent-SingBox-*' -ErrorAction SilentlyContinue) { throw 'Managed runtime detected.' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $dir)
    try {
        New-Item -ItemType Directory -Path $output | Out-Null
        $serverDir = Join-Path $program ('versions\' + (Read-Record).version + '\server')
        $core = Get-Content -Raw -LiteralPath (Join-Path $serverDir 'appsettings.host.json') | ConvertFrom-Json
        $workerSettings = Get-Content -Raw -LiteralPath (Join-Path $serverDir 'appsettings.proxy-expiry.json') | ConvertFrom-Json
        $instance = [guid]::ParseExact($core.Observability.InstanceId, 'D')
        if ($instance -eq [guid]::Empty -or $instance -ne [guid]$workerSettings.Observability.InstanceId) {
            throw 'Core and the expiry worker need a shared installation identity.'
        }
        [IO.File]::WriteAllText((Join-Path $dir 'instance-id'), $instance.ToString('D'))
        $binary = '"' + $exe + '" --expiry-fixture-service'
        New-Service -Name $fixtureName -BinaryPathName $binary -StartupType Manual | Out-Null
        try {
            & sc.exe config $fixtureName obj= 'NT AUTHORITY\LocalService' | Out-Null
            if ($LASTEXITCODE -ne 0) { throw 'Cannot set LocalService identity.' }
            & sc.exe sidtype $fixtureName unrestricted | Out-Null
            if ($LASTEXITCODE -ne 0) { throw 'Cannot set fixture SID.' }
            & icacls $output /grant:r ("NT SERVICE\" + $fixtureName + ':(OI)(CI)M') | Out-Null
            if ($LASTEXITCODE -ne 0) { throw 'Cannot isolate synthetic ledger.' }
            Start-Service -Name $fixtureName
            Stop-Service -Name $fixtureName
        } finally {
            if ((Get-Service -Name $fixtureName).Status -ne 'Stopped') { Stop-Service -Name $fixtureName }
            & sc.exe delete $fixtureName | Out-Null
            if ($LASTEXITCODE -ne 0) { throw 'Cannot remove fixture generator.' }
        }
        Stop-Service -Name RelaxKonOSServer -ErrorAction Stop
        if ((Get-Service -Name RelaxKonOSServer).Status -ne 'Stopped') { throw 'Server did not stop.' }
        try {
            [IO.File]::Copy((Join-Path $output 'state\inbound\proxy-server.protected'),$state)
            [IO.File]::Copy((Join-Path $output 'config\inbound\proxy-server.head'),$head)
            $until = [DateTime]::UtcNow.AddSeconds(14)
            while (-not (Test-Path -LiteralPath $index -PathType Leaf)) {
                if ([DateTime]::UtcNow -ge $until) { throw 'Expiry service could not rebuild the missing protected index.' }
                Start-Sleep -Milliseconds 250
            }
            Start-Sleep -Seconds 2
            & $exe --expiry-fixture-audit $auditFile
            if ($LASTEXITCODE -ne 0 -or (Get-Service -Name RelaxKonOSServer).Status -ne 'Stopped') {
                throw 'Expected authenticated expiry Helper read while Core was stopped.'
            }
            Write-Output 'PASS expiry service rebuilt protected index and authenticated to the installed Helper with Server stopped'
        } finally {
            foreach ($file in @($head,$state,$index)) {
                if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file -Force }
            }
        }
    } finally {
        if ((Resolve-Path -LiteralPath $dir).Path -ne $dir -or
            (Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint -or
            (Get-ChildItem -LiteralPath $dir -Force -Recurse -Attributes ReparsePoint)) { throw 'Unsafe fixture directory.' }
        Remove-Item -LiteralPath $dir -Force -Recurse
    }
}
function Assert-GuardianRestart {
    $worker = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSProxyExpiry'"
    if ($worker.StartName -ne 'NT AUTHORITY\LocalService' -or $worker.PathName -notmatch ' proxy-expiry-worker$' -or
        -not $worker.ProcessId) { throw 'Wrong expiry worker identity.' }
    $versionRoot = Join-Path $program ('versions\' + (Read-Record).version)
    $renewal = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSCertificateRenewal'"
    $renewalSettings = [IO.File]::ReadAllText((Join-Path $versionRoot 'server\appsettings.renewal.json')) | ConvertFrom-Json
    if (-not $renewal.ProcessId -or $renewal.StartName -ne 'NT AUTHORITY\LocalService' -or
        $renewal.PathName -cne ('"' + (Join-Path $versionRoot 'server\RelaxKonOS.Server.exe') + '" certificate-renewal-worker') -or
        $renewalSettings.Jwt -or $renewalSettings.GuardianAgent -or $renewalSettings.PrivilegedHelper.SharedSecret -or
        $renewalSettings.Storage.DatabasePath -ne (Join-Path $data 'server\relaxkonos.db') -or
        $renewalSettings.Certificate.StorageRoot -ne (Join-Path $data 'server\managed-certificates')) {
        throw 'Certificate renewal service configuration or identity differs from the installed release.'
    }
    $subscription = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSSubscriptionRefresh'"
    $subscriptionSettings = [IO.File]::ReadAllText((Join-Path $versionRoot 'server\appsettings.subscription.json')) | ConvertFrom-Json
    if (-not $subscription.ProcessId -or $subscription.StartName -ne 'NT AUTHORITY\LocalService' -or
        $subscription.PathName -cne ('"' + (Join-Path $versionRoot 'server\RelaxKonOS.Server.exe') + '" subscription-refresh-worker') -or
        $subscriptionSettings.Jwt -or $subscriptionSettings.GuardianAgent -or $subscriptionSettings.PrivilegedHelper.SharedSecret -or
        $subscriptionSettings.Storage.DatabasePath -ne (Join-Path $data 'server\relaxkonos.db') -or
        $subscriptionSettings.Certificate) {
        throw 'Subscription refresh service configuration or identity differs from the installed release.'
    }
    $tunnelWatch = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSTunnelWatch'"
    $tunnelWatchSettings = [IO.File]::ReadAllText((Join-Path $versionRoot 'server\appsettings.tunnel-watch.json')) | ConvertFrom-Json
    if (-not $tunnelWatch.ProcessId -or $tunnelWatch.StartName -ne 'NT AUTHORITY\LocalService' -or
        $tunnelWatch.PathName -cne ('"' + (Join-Path $versionRoot 'server\RelaxKonOS.Server.exe') + '" tunnel-watch-worker') -or
        $tunnelWatchSettings.Jwt -or $tunnelWatchSettings.GuardianAgent -or $tunnelWatchSettings.PrivilegedHelper.SharedSecret -or
        $tunnelWatchSettings.Storage.DatabasePath -ne (Join-Path $data 'server\relaxkonos.db') -or
        $tunnelWatchSettings.Certificate) {
        throw 'Tunnel watch service configuration or identity differs from the installed release.'
    }
    $workerConfig = [IO.File]::ReadAllText((Join-Path $versionRoot 'server\appsettings.proxy-expiry.json')) | ConvertFrom-Json
    $coreConfig = [IO.File]::ReadAllText((Join-Path $versionRoot 'server\appsettings.host.json')) | ConvertFrom-Json
    if ($tunnelWatchSettings.GuardianHeartbeat -isnot [bool] -or
        $tunnelWatchSettings.GuardianHeartbeat -ne $coreConfig.GuardianAgent.Enabled) {
        throw 'Offline Guardian policy differs from Core.'
    }
    if ($workerConfig.Jwt -or $workerConfig.GuardianAgent -or
        $workerConfig.PrivilegedHelper.SharedSecret -eq $coreConfig.PrivilegedHelper.SharedSecret -or
        $workerConfig.PrivilegedHelper.PipeName -ne 'relaxkonos-privileged-helper-proxy-expiry' -or
        -not (Test-Path -LiteralPath $workerConfig.Observability.AuditDatabasePath -PathType Leaf)) {
        throw 'Missing or unisolated expiry worker configuration.'
    }
    $configuration = [IO.File]::ReadAllText((Join-Path $data 'guardian\guardian.json')) | ConvertFrom-Json
    $binding = [IO.File]::ReadAllText((Join-Path $data 'guardian\server-monitor.enabled'))
    $sid = [regex]::Match(((& sc.exe showsid RelaxKonOSServer) -join " "), 'S-1-5-80-(?:[0-9]+-){4}[0-9]+').Value
    if ($LASTEXITCODE -ne 0 -or -not $sid -or $configuration.protectedServerMonitor.serverServiceSid -cne $sid -or
        $configuration.protectedServerMonitor.serviceName -cne 'RelaxKonOSServer' -or
        $binding -cne ("RelaxKonOSServer`n" + $configuration.protectedServerMonitor.healthUrl + "`n")) {
        throw 'Guardian watchdog binding does not match the running Server.'
    }
    $composePath = Join-Path $data 'docker-compose'
    $acl = Get-Acl -LiteralPath $composePath -ErrorAction Stop
    $rules = $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])
    $writer = @($rules | Where-Object { $_.IdentityReference.Value -eq $sid })
    if ($coreConfig.DockerCompose.DataDirectory -ne $composePath -or -not $acl.AreAccessRulesProtected -or
        $rules.Count -ne 3 -or $writer.Count -ne 1 -or $writer[0].AccessControlType -ne 'Allow' -or
        $writer[0].InheritanceFlags -ne 'ContainerInherit, ObjectInherit' -or
        $writer[0].FileSystemRights -ne 'Modify, Synchronize' -or
        @($rules | Where-Object { $_.IdentityReference.Value -notin @($sid,'S-1-5-18','S-1-5-32-544') }).Count) {
        throw 'Compose data ACL differs from Server service ownership.'
    }
    $registration = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'"
    $expected = Join-Path $program ('guardian-service\' + (Read-Record).version + '\RelaxKonOS.Guardian.Agent.exe')
    if ($registration.PathName -ne ('"' + $expected + '" --config "' + (Join-Path $data 'guardian\guardian.json') + '"') -or
        (Get-Process -Id $registration.ProcessId).Path -ne $expected) {
        throw 'Guardian must run from its independent service directory.'
    }
    $guardian = $registration.ProcessId
    $helper = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSPrivilegedHelper'").ProcessId
    $before = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId
    if (-not $guardian -or -not $helper -or -not $before) { throw 'Incomplete service identity.' }
    if ($ExpiryFixtureSha256) { Assert-ExpiryRead $workerConfig.Observability.AuditDatabasePath }
    else { Stop-Service -Name RelaxKonOSServer -ErrorAction Stop }
    if ((Get-Service -Name RelaxKonOSServer).Status -ne 'Stopped') { throw 'Server did not stop.' }
    $until = [DateTime]::UtcNow.AddSeconds(105)
    do {
        Start-Sleep -Seconds 2
        $after = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId
        if ($after -and $after -ne $before) {
            try { Assert-Health } catch { continue }
            if ((Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSCertificateRenewal'").ProcessId -ne $renewal.ProcessId -or
                (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSSubscriptionRefresh'").ProcessId -ne $subscription.ProcessId -or
                (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSTunnelWatch'").ProcessId -ne $tunnelWatch.ProcessId -or
                (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSProxyExpiry'").ProcessId -ne $worker.ProcessId -or
                (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'").ProcessId -ne $guardian -or
                (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSPrivilegedHelper'").ProcessId -ne $helper) {
                throw 'The Guardian or Helper changed during the outage.'
            }
            Write-Output 'PASS Windows system journals and automatic Server recovery with unchanged Guardian, expiry worker and Helper'
            return
        }
    } while ([DateTime]::UtcNow -lt $until)
    throw 'Server did not recover after a controlled stop.'
}
function Get-PersonalRecordProcess {
    $record = Read-Record
    $runtime = Get-Content -LiteralPath (Join-Path $data 'runtime.json') -Raw | ConvertFrom-Json -DateKind String
    if ($record.installed -ne $true -or $record.installRoot -ne $program -or $record.dataRoot -ne $data -or
        $record.version -cnotmatch '\A[a-zA-Z0-9][a-zA-Z0-9.+_-]*\z' -or $runtime.pid -isnot [long] -or $runtime.pid -le 0) {
        throw 'Invalid personal runtime registration.'
    }
    $expected = Join-Path $program ('versions\' + $record.version + '\server\RelaxKonOS.Server.exe')
    $running = Get-Process -Id $runtime.pid -ErrorAction Stop
    $processInfo = Get-CimInstance Win32_Process -Filter "ProcessId=$($running.Id)" -ErrorAction Stop
    $owner = Invoke-CimMethod -InputObject $processInfo -MethodName GetOwnerSid -ErrorAction Stop
    $started = $running.StartTime.ToUniversalTime().ToString('O')
    if ($record.mode -cne 'windowsUser' -or $record.installationId -cne $original[0] -or
        $owner.ReturnValue -ne 0 -or $owner.Sid -cne $identity.User.Value -or $running.Id -ne $runtime.pid -or
        $running.Path -ne $expected -or $runtime.executable -ne $expected -or
        $started -cne $runtime.startedAtUtc -or $running.SessionId -ne [Diagnostics.Process]::GetCurrentProcess().SessionId) {
        throw 'Unexpected personal Server process.'
    }
    return $running
}
function Invoke-Removal([hashtable]$flags) {
    $lines = @(& $uninstall @options @flags -ExpectedInstallationId $original[0] | Where-Object { "$_" -clike 'uninstall-execution *' })
    Assert-Removed
    if ($lines.Count -ne 1) { throw 'Missing uninstall receipt.' }
    $result = $lines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
    if (!$result.succeeded -or $result.failed.Count -or $result.notExecuted.Count) { throw 'Incomplete uninstall.' }
    return $result
}

function Assert-Blocked([hashtable] $flags,[string] $expected) {
    if ($personalRecords) {
        $core = Get-PersonalRecordProcess
        $coreStart = $core.StartTime.ToFileTimeUtc()
    }
    $before = @(foreach ($service in $services) { (Get-CimInstance Win32_Service -Filter "Name='$service'").ProcessId })
    try {
        & $uninstall @options @flags -ExpectedInstallationId $original[0]
        throw 'Unexpected successful uninstall.'
    } catch {
        if ($_.Exception.Message -notlike $expected) { throw }
    }
    Assert-Health
    $after = @(foreach ($service in $services) { (Get-CimInstance Win32_Service -Filter "Name='$service'").ProcessId })
    if (Compare-Object $before $after) { throw 'Service restarted during preflight.' }
    if ($personalRecords) {
        $current = Get-PersonalRecordProcess
        if ($current.Id -ne $core.Id -or $current.StartTime.ToFileTimeUtc() -ne $coreStart) {
            throw 'Personal Core restarted during preflight.'
        }
    }
}
function Import-AcceptanceSqlite {
    $record = Read-Record
    # Keep all test DLLs outside the installed program tree during removal.
    $tools = Join-Path $Bundle 'payload\windows\server'
    $server = Join-Path $program ('versions\' + $record.version + '\server')
    $assemblies = 'SQLitePCLRaw.core','SQLitePCLRaw.provider.e_sqlite3','SQLitePCLRaw.batteries_v2','Microsoft.Data.Sqlite'
    foreach ($name in ($assemblies + 'e_sqlite3')) {
        if ((Get-FileHash -LiteralPath "$tools\$name.dll").Hash -cne (Get-FileHash -LiteralPath "$server\$name.dll").Hash) {
            throw 'SQLite test dependency differs from installation.'
        }
    }
    foreach ($name in $assemblies) { [void][Reflection.Assembly]::LoadFrom("$tools\$name.dll") }
    [SQLitePCL.Batteries_V2]::Init()
}
function Invoke-RetainedRowFixture([ValidateSet('seed','check','release')][string]$Action, [switch]$Subscription, [switch]$Tunnel, [switch]$ProxyProfile, [switch]$FirewallResponsibility, [switch]$ShareOwnership) {
    $record = Read-Record
    if (!$record.installed -or $record.installationId -cne $original[0] -or $record.dataRoot -ne $data -or
        $record.mode -ne $Mode -or $record.version -cnotmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$') {
        throw 'Unexpected fixture installation.'
    }
    $database = Join-Path $data 'server\relaxkonos.db'
    foreach ($path in $data,"$data\server",$database) {
        if ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Unsafe retention fixture path.'
        }
    }
    if ($Action -eq 'seed' -and !$Subscription -and !$Tunnel -and !$ProxyProfile) {
        Import-AcceptanceSqlite
    }
    $connection = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$database;Mode=ReadWrite;Pooling=False")
    try {
        $connection.Open()
        $transaction = $connection.BeginTransaction()
        $command = $connection.CreateCommand()
        $command.Transaction = $transaction
        if ($ShareOwnership) {
            $table = 'smb_windows_ownership_ledger'
            $row = "share_id='$shareId' AND share_name='$shareId' AND path_hash='test' AND snapshot_hash='test' AND reconciliation_required=0 AND updated_at='fixture' AND creation_operation IS NULL AND creation_snapshot IS NULL AND pending_operation IS NULL AND normalized_name IS NULL"
            $insert = "INSERT INTO smb_windows_ownership_ledger(share_id,share_name,path_hash,snapshot_hash,reconciliation_required,updated_at) VALUES('$shareId','$shareId','test','test',0,'fixture')"
        } elseif ($FirewallResponsibility) {
            $table = 'firewall_rule_responsibilities'
            $row = "binding_hash='$testReceipt' AND receipt_id='$testReceipt' AND generation=2 AND protected_record=zeroblob(32)"
            $insert = "INSERT INTO firewall_rule_responsibilities VALUES('$testReceipt','$testReceipt',2,zeroblob(32))"
        } elseif ($ProxyProfile) {
            $stamp = '2026-01-01 00:00:00+00:00'
            $table = 'proxy_profiles'
            $row = "profile_id='$profileId' AND name='$profileId' AND engine_id='mihomo' AND is_active=0 AND revision=1 AND created_at='$stamp' AND updated_at='$stamp'"
            $insert = "INSERT INTO proxy_profiles VALUES('$profileId','$profileId','mihomo',0,1,'$stamp','$stamp')"
        } elseif ($Tunnel) {
            $stamp = '2026-01-01 00:00:00+00:00'
            $table = 'tunnel_secrets'
            $row = "Id='$tunnelId' AND ServerProfileId='$fixtureUser' AND Purpose='token' AND ProtectedValue='fixture' AND CreatedAt='$stamp' AND UpdatedAt='$stamp'"
            $insert = "INSERT INTO tunnel_secrets(Id,ServerProfileId,Purpose,ProtectedValue,CreatedAt,UpdatedAt) VALUES('$tunnelId','$fixtureUser','token','fixture','$stamp','$stamp')"
        } elseif ($Subscription) {
            $table = 'proxy_subscriptions'
            $stamp = '2026-01-01T00:00:00.0000000+00:00'
            $row = "subscription_id='$subscriptionId' AND name='$subscriptionId' AND profile_id='$subscriptionId' AND protected_url='fixture' AND created_at='$stamp' AND updated_at='$stamp' AND download_route=0 AND last_updated_at IS NULL AND last_draft_refresh_operation_id IS NULL AND pending_draft_operation_id IS NULL AND pending_draft_identity IS NULL AND pending_draft_previous_identity IS NULL AND pending_draft_retrieved_at IS NULL AND pending_draft_abandoning=0 AND pending_draft_slot IS NULL AND pending_draft_executor IS NULL AND last_draft_slot IS NULL AND last_draft_executor IS NULL AND last_draft_not_applied_at IS NULL"
            $insert = "INSERT INTO proxy_subscriptions(subscription_id,name,profile_id,protected_url,created_at,updated_at) VALUES('$subscriptionId','$subscriptionId','$subscriptionId','fixture','$stamp','$stamp')"
        } else {
            $table = 'bookmarks'
            $row = "Id='$bookmarkId' AND UserId='$fixtureUser' AND Title='retained' AND Url='https://bookmark.test/' AND CreatedAt='2026-01-01 00:00:00+00:00'"
            $insert = "INSERT INTO bookmarks(Id,UserId,Title,Url,CreatedAt) VALUES('$bookmarkId','$fixtureUser','retained','https://bookmark.test/','2026-01-01 00:00:00+00:00')"
        }
        $command.CommandText = "SELECT COUNT(*) FROM $table"
        $expected = if ($Action -eq 'seed') { 0 } else { 1 }
        if ($command.ExecuteScalar() -ne $expected) { throw "Unexpected inventory in $table." }
        if ($Action -eq 'seed') {
            $command.CommandText = $insert
            if ($command.ExecuteNonQuery() -ne 1) { throw "Could not seed isolated row in $table." }
        }
        $command.CommandText = "SELECT COUNT(*) FROM $table WHERE $row"
        if ($command.ExecuteScalar() -ne 1) { throw "Row drifted in $table during retention." }
        if ($Action -eq 'release') {
            $command.CommandText = "DELETE FROM $table WHERE $row"
            if ($command.ExecuteNonQuery() -ne 1) { throw "Expected one synthetic row in $table." }
        }
        $transaction.Commit()
    } finally { $connection.Dispose() }
}
function Assert-ProxyPurgeBlockers {
    foreach ($relative in @('Proxy\state\inbound\proxy-server.protected','Proxy\state\inbound\proxy-server.protected.staged',
            'Proxy\config\inbound\proxy-server.head')) {
        $file = Join-Path $data $relative
        if (Test-Path -LiteralPath $file) { throw 'Unexpected proxy data in empty VM.' }
        [IO.File]::WriteAllText($file,'fixture')
        try {
            Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} '*unresolved proxy ownership*'
            if ([IO.File]::ReadAllText($file) -ne 'fixture') { throw 'Unowned proxy data changed.' }
        } finally { Remove-Item -LiteralPath $file -Force }
    }
    Write-Output 'PASS Windows protected inbound ledger, staging and authorization head blocked purge before stop'
}
function Assert-CleanupRetry {
    $fixtureState = Join-Path $data 'Proxy\state'
    $file = Join-Path $fixtureState 'mihomo-runtime.json'
    $receipt = Join-Path $data 'server\deployment\component-cleanup.json'
    $external = Join-Path $receiptRoot 'component-cleanup.json'
    if ((Test-Path -LiteralPath $file) -or (Test-Path -LiteralPath $receipt) -or (Test-Path -LiteralPath $receiptRoot)) {
        throw 'This test requires an empty component inventory and no existing cleanup receipts.'
    }
    if ($personal) { [IO.Directory]::CreateDirectory($fixtureState) | Out-Null }
    [IO.File]::WriteAllText($file,'fixture')
    Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} '*retained Mihomo files*'
    Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true;RemoveComponents='mihomo'} '*Module recovery, unreadable state*'
    if (Test-Path -LiteralPath $receipt) { throw 'Preflight started component cleanup.' }
    Assert-Blocked @{RemoveComponents='frp,mihomo'} '*Module recovery, unreadable state*'
    if ((Test-Path -LiteralPath $receipt) -or (Test-Path -LiteralPath $external) -or
        [IO.File]::ReadAllText($file) -ne 'fixture' -or [IO.File]::ReadAllText($marker) -ne 'retained' -or
        (Read-Identity)[0] -ne $original[0]) { throw 'Preflight changed runtime data or dispatched cleanup.' }
    Write-Output 'PASS mixed selection blocked before stopping services or starting cleanup'
    $request = @{ExpectedInstallationId=$original[0]; RemoveComponents='mihomo'}
    Remove-Item -LiteralPath $file -Force
    & $uninstall @options @request -RemoveData -ConfirmRemoveData
    Assert-Removed
    $result = [IO.File]::ReadAllText($external) | ConvertFrom-Json
    if ((Test-Path -LiteralPath $data) -or $result.Succeeded -ne $true -or @($result.Components).Count -ne 1 -or
        $result.Execution.planId -cne $result.OperationId -or $result.Execution.completed.Count -ne 5 -or
        $result.Execution.completed[-1].stage -cne 'VerifyComponentReceipts' -or
        $result.Components[0].Component -ne 'mihomo' -or $result.Components[0].Succeeded -ne $true) {
        throw 'The retry receipt does not prove the selected component completed.'
    }
    Remove-Item -LiteralPath $external -Force
    [IO.Directory]::Delete($receiptRoot, $false)
    Write-Output 'PASS retry after retiring fixture confirmed exactly one component outside the purged data root'
}
function Invoke-GuardianCheck([hashtable]$Body, [switch]$AllowFailure) {
    $service = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'"
    if ($service.State -ne 'Running' -or $service.StartName -ne 'LocalSystem') { throw 'Unexpected Guardian identity.' }
    $config = [IO.File]::ReadAllText((Join-Path $data 'guardian\guardian.json')) | ConvertFrom-Json
    if ($config.pipeName -cne 'relaxkonos-guardian' -or -not $config.sharedSecret) { throw 'Missing Guardian IPC binding.' }
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $config.pipeName, 'InOut', 'Asynchronous', 'Identification')
    try {
        $pipe.Connect(15000)
        [uint32]$peer = 0
        if (-not [GuardianAcceptancePipe]::GetNamedPipeServerProcessId($pipe.SafePipeHandle, [ref]$peer) -or
            $peer -ne $service.ProcessId) { throw 'Guardian pipe does not belong to the installed service.' }
        $request = $Body.Clone()
        $request.sharedSecret = $config.sharedSecret
        $request.correlation = @{correlationId=[guid]::NewGuid().ToString('D')}
        $bytes = [Text.Encoding]::UTF8.GetBytes(($request | ConvertTo-Json -Depth 6 -Compress) + [char]10)
        $pipe.Write($bytes, 0, $bytes.Length)
        $reader = [IO.StreamReader]::new($pipe)
        $line = $reader.ReadLineAsync()
        if (-not $line.Wait(15000)) { throw 'Guardian response timed out.' }
        $response = $line.Result | ConvertFrom-Json
        if (!$AllowFailure -and !$response.success) { throw "Guardian action failed $($response.problemCode)" }
        return $response
    } finally { $pipe.Dispose() }
}
function Invoke-GuardianScriptCheck([hashtable]$Job, [switch]$Read, [switch]$Conflict) {
    $request = @{command='script-submit'; ownerIdentity=$Job.ownerIdentity}
    if ($Read) { $request.command='script-get'; $request.workloadId=$Job.id } else { $request.script=$Job }
    $response = Invoke-GuardianCheck $request -AllowFailure
    if ($Conflict) {
        if ($response.success -or $response.problemCode -cne 'guardian.script_conflict') { throw 'Changed script was accepted.' }
        return
    }
    if (-not $response.success -or $response.scriptTask.id -cne $Job.id -or
        $response.scriptTask.ownerIdentity -cne $Job.ownerIdentity) { throw "Guardian script failed $($response.problemCode)" }
    return $response.scriptTask
}
function Get-GuardianEvents([int]$Count) {
    $until = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $batch = (Invoke-GuardianCheck @{command='events-read-v1'; eventCursor=@{source=[guid]::Empty.ToString('D'); sequence=0}}).events
        if ($null -ne $batch -and $batch.items.Count -eq $Count) { return $batch }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $until)
    throw "Guardian did not return $Count pending events."
}

function Read-GuardianScalar([string]$Relative, [string]$Sql) {
    $path = Join-Path $data $Relative
    if ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected journal link.' }
    $db = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$path;Mode=ReadOnly;Pooling=False")
    try {
        $db.Open()
        $query = $db.CreateCommand()
        $query.CommandText = $Sql
        return $query.ExecuteScalar()
    } finally { $db.Dispose() }
}

function Test-GuardianStream {
    Assert-TestListener
    Initialize-GuardianAcceptancePipe
    $coreId = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId
    $agentId = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'").ProcessId
    $key = [guid]::NewGuid().ToString('D')
    $directory = Join-Path $data 'guardian'
    $flag = Join-Path $directory "$key.txt"
    if (!$coreId -or !$agentId -or (Test-Path -LiteralPath $flag)) { throw 'Unexpected Guardian fixture.' }
    # The same fixed definition prints one known line per launch.
    $job = @{id=$key; name='Session revocation'; runAs='SYSTEM'; runAsIdentity='S-1-5-18'
        executablePath=(Join-Path ([Environment]::SystemDirectory) 'findstr.exe')
        arguments=@('/L','revocation',"$key.txt"); workingDirectory=$directory
        maxRestartAttempts=0; enabledOnBoot=$false}
    $client = $null
    $created = $false
    [IO.File]::WriteAllText($flag,"before-revocation`r`n")
    try {
        $null = Invoke-GuardianCheck @{command='upsert';definition=$job}
        $created = $true
        $null = Invoke-GuardianCheck @{command='start';workloadId=$key}
        for ($n=0;$n -lt 50;$n++) {
            $logs = (Invoke-GuardianCheck @{command='logs';workloadId=$key}).logs
            if ($logs.message -ccontains 'before-revocation') { break }
            Start-Sleep -Milliseconds 200
        }
        if ($n -eq 50) { throw 'Missing initial Guardian log.' }
        Write-Output 'PASS Guardian captured first workload marker'
        $start = [Diagnostics.ProcessStartInfo]::new($desktopFixture)
        $start.WorkingDirectory = Split-Path -Parent $desktopFixture
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardInput = $start.RedirectStandardOutput = $true
        foreach ($value in '--guardian-windows-live',"$port",$key,$accountName) { $start.ArgumentList.Add($value) }
        Assert-TestListener
        $client = [Diagnostics.Process]::Start($start)
        $client.StandardInput.WriteLine($secret)
        $client.StandardInput.Close()
        $revoked = $false
        $timer = [Diagnostics.Stopwatch]::StartNew()
        while ($true) {
            $read = $client.StandardOutput.ReadLineAsync()
            $remaining = 150000 - [int]$timer.ElapsedMilliseconds
            if ($remaining -le 0 -or !$read.Wait($remaining)) { throw 'Guardian client timeout.' }
            if ($null -eq $read.Result) { break }
            if ($read.Result -ceq 'READY revoked' -and !$revoked) {
                $revoked = $true
                [IO.File]::WriteAllText($flag,"after-revocation`r`n")
                $null = Invoke-GuardianCheck @{command='start';workloadId=$key}
            } elseif ($read.Result -cmatch '^(PASS |STOP Guardian client )') {
                Write-Output $read.Result
            }
        }
        if (!$client.WaitForExit(5000) -or $client.ExitCode -ne 0 -or !$revoked) { throw 'Guardian desktop check failed.' }
        Assert-TestListener
        if ((Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId -ne $coreId -or
            (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'").ProcessId -ne $agentId) {
            throw 'Service restarted during revocation.'
        }
        Write-Output 'PASS WindowsSystem original Core and Guardian processes survived single-session logout'
    } finally {
        if ($client) {
            if (!$client.HasExited) { $client.Kill(); $client.WaitForExit() }
            $client.Dispose()
        }
        if ($created) { $null = Invoke-GuardianCheck @{command='delete';workloadId=$key} }
        Remove-Item -LiteralPath $flag
    }
}

function Assert-GuardianPendingRefusal {
    Initialize-GuardianAcceptancePipe
    Import-AcceptanceSqlite
    $core = Get-Process -Id (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId
    $id = [guid]::NewGuid().ToString('D')
    $root = [Environment]::SystemDirectory
    $job = @{
        id=$id; name='Pending refusal'; runAs='SYSTEM'; runAsIdentity='S-1-5-18'
        executablePath=(Join-Path $root 'ping.exe'); workingDirectory=$root
        arguments=@('-n','60','127.0.0.1'); maxRestartAttempts=0; enabledOnBoot=$true
    }
    $journal = 'guardian\workload-runs.db'
    $null = Invoke-GuardianCheck @{command='upsert';definition=$job}
    $null = Invoke-GuardianCheck @{command='start';workloadId=$id}
    $query = "SELECT run||':'||boot||':'||hex(intent)||':'||generation||':'||pid FROM runs,supervisor WHERE workload='$id' AND state='running' AND restarts=0 AND observed=executor"
    $run,$boot,$intent,$generation,$childId = (Read-GuardianScalar $journal $query).Split(':')
    if ($run -cnotmatch '^[a-f0-9]{32}$' -or $boot -cnotmatch '^[a-f0-9]{32}$' -or
        $intent -cnotmatch '^[A-F0-9]{64}$' -or $generation -notmatch '^[1-9][0-9]*$') { throw 'Unexpected launch.' }
    $child = Get-Process -Id ([int]$childId)
    if ($child.Path -ne $job.executablePath) { throw 'Unexpected workload.' }
    $check = Join-Path $program ('guardian-service\' + (Read-Record).version + '\RelaxKonOS.Guardian.Agent.exe')
    $directory = Join-Path $data 'guardian'
    $verified = & $check '--check-uninstall' 'keep' $directory
    if ($LASTEXITCODE -ne 0 -or $verified -cne 'guardian-uninstall-ok') { throw 'Live journal rejected.' }
    $snapshot = Join-Path $directory 'workloads.json'
    $saved = [IO.File]::ReadAllBytes($snapshot)
    try {
        [IO.File]::WriteAllText($snapshot,'[]')
        Assert-Blocked @{} '*Guardian workload or script journal*'
        Assert-Blocked @{KeepGuardian=$true} '*Guardian workload or script journal*'
    } finally { [IO.File]::WriteAllBytes($snapshot,$saved) }
    if ($child.HasExited -or $core.HasExited) { throw 'Guardian preflight stopped the workload or Core.' }
    Write-Output 'PASS Windows system validated live Guardian and rejected both uninstall choices with hidden workload'
    $null = Invoke-GuardianCheck @{command='stop';workloadId=$id}
    if (!$child.WaitForExit(10000) -or (Read-GuardianScalar $journal 'SELECT count(*) FROM runs') -ne 0) {
        throw 'Expected an empty journal and verified child exit.'
    }

    # Reproduce a partial restore without a PID, lock file or pending proof.
    # Only change the isolated fixture with the service and workload stopped.
    $match = "workload='$id' AND run='$run' AND state='pending' AND proof IS NULL AND boot='$boot' AND intent=X'$intent' AND pid IS NULL AND stop=0 AND restarts=0"
    function Set-PendingFixture([switch]$Remove) {
        Stop-Service RelaxKonOSGuardian
        (Get-Service RelaxKonOSGuardian).WaitForStatus('Stopped',[TimeSpan]::FromSeconds(20))
        $path = Join-Path $data $journal
        if ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint -or
            (Test-Path -LiteralPath (Join-Path $data "guardian\.run-$run"))) { throw 'Unexpected journal link or run file.' }
        $db = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$path;Mode=ReadWrite;Pooling=False")
        try {
            $db.Open()
            $cmd = $db.CreateCommand()
            $cmd.CommandText = if ($Remove) { "DELETE FROM runs WHERE $match" } else {
                "INSERT INTO runs(workload,run,intent,state,restarts,boot) SELECT '$id','$run',X'$intent','pending',0,'$boot' WHERE NOT EXISTS (SELECT 1 FROM runs)"
            }
            if ($cmd.ExecuteNonQuery() -ne 1) { throw 'Unexpected fixture change.' }
        } finally { $db.Dispose() }
        Start-Service RelaxKonOSGuardian
        (Get-Service RelaxKonOSGuardian).WaitForStatus('Running',[TimeSpan]::FromSeconds(30))
    }
    Set-PendingFixture
    foreach ($action in @('list','start','stop','restart','delete')) {
        $reply = Invoke-GuardianCheck @{command=$action;workloadId=$id} -AllowFailure
        if ($reply.success -or $reply.problemCode -cne 'guardian.workload_ledger_unavailable') {
            throw "Unexpected response to $action after an invalid pending restore."
        }
    }
    if ((Read-GuardianScalar $journal "SELECT count(*) FROM runs,supervisor WHERE $match AND generation=$generation") -ne 1) {
        throw 'Control changed or evidence was lost.'
    }
    Write-Output "PASS Windows system refused invalid pending launch $run generation $generation, list, start, stop, restart and delete"
    Set-PendingFixture -Remove
    # SCM Running precedes the controller's startup scan and the child's first report.
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $report = Read-GuardianScalar $journal $query
        if ($report) { break }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    if (!$report) { throw 'No running workload report after offline fixture removal.' }
    $after = $report.Split(':')
    if ($after[0] -ceq $run -or $after[1] -cne $boot -or [long]$after[3] -ne (1+[long]$generation) -or $core.HasExited) {
        throw 'Expected a new boot-enabled launch under the next controller and the original Core.'
    }
    $replacement = Get-Process -Id ([int]$after[4])
    $null = Invoke-GuardianCheck @{command='delete';workloadId=$id}
    if (!$replacement.WaitForExit(10000) -or (Read-GuardianScalar $journal 'SELECT count(*) FROM runs') -ne 0) {
        throw 'Failed to delete the replacement.'
    }
    Assert-Health
    Write-Output "PASS removed synthetic row offline, automatic launch $($after[0]), generation $($after[3]), verified delete, Core $($core.Id) unchanged"
}

function Assert-GuardianWorkloadRestart {
    Import-AcceptanceSqlite
    $id = [guid]::NewGuid().ToString('D')
    $root = [Environment]::SystemDirectory
    $job = @{
        id=$id; name='Continuous'; runAs='SYSTEM'; runAsIdentity='S-1-5-18'
        executablePath=(Join-Path $root 'ping.exe'); workingDirectory=$root
        arguments=@('-n','90','127.0.0.1'); maxRestartAttempts=0; enabledOnBoot=$true
    }
    $journal = 'guardian\workload-runs.db'
    $sql = "SELECT task||':'||generation||':'||run||':'||pid||':'||boot FROM supervisor,runs WHERE workload='$id' AND state='running' AND observed=executor"
    $null = Invoke-GuardianCheck @{command='upsert';definition=$job}
    $null = Invoke-GuardianCheck @{command='start';workloadId=$id}
    $before = (Read-GuardianScalar $journal $sql).Split(':')
    $boot = [guid]::ParseExact($before[4],'N')
    if ($boot -eq [guid]::Empty) { throw 'Missing boot identity.' }
    $child = Get-Process -Id ([int]$before[3])
    if ($child.Path -ne $job.executablePath) { throw 'Unexpected child image.' }
    $startTime = $child.StartTime
    $until = [DateTime]::UtcNow.AddSeconds(12)
    do {
        $lines = (Invoke-GuardianCheck @{command='logs';workloadId=$id}).logs
        if ($lines.Count) { break }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $until)
    if (-not $lines.Count) { throw 'Missing output before controller exit.' }
    $controller = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'"
    $expected = Join-Path $program ('guardian-service\' + (Read-Record).version + '\RelaxKonOS.Guardian.Agent.exe')
    $agent = Get-Process -Id $controller.ProcessId
    if ($controller.StartName -ne 'LocalSystem' -or $agent.Path -ne $expected -or
        $controller.PathName -ne ('"' + $expected + '" --config "' + (Join-Path $data 'guardian\guardian.json') + '"')) {
        throw 'Unexpected controller image.'
    }
    $agent.Kill()
    if (-not $agent.WaitForExit(10000)) { throw 'Controller did not exit.' }
    Start-Sleep -Seconds 2
    if ((Get-Service -Name RelaxKonOSGuardian).Status -eq 'Stopped') { Start-Service -Name RelaxKonOSGuardian }
    (Get-Service -Name RelaxKonOSGuardian).WaitForStatus('Running',[TimeSpan]::FromSeconds(30))
    $null = Invoke-GuardianCheck @{command='start';workloadId=$id}
    $after = (Read-GuardianScalar $journal $sql).Split(':')
    $next = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'").ProcessId
    if ($next -eq $controller.ProcessId -or $after[4] -cne $before[4] -or $after[0] -ne $before[0] -or [long]$after[1] -ne (1+[long]$before[1]) -or
        $after[2] -ne $before[2] -or $after[3] -ne $before[3] -or $child.HasExited -or
        (Get-Process -Id $child.Id).StartTime -ne $startTime) { throw 'Workload handoff failed.' }
    $prior = (Invoke-GuardianCheck @{command='logs';workloadId=$id}).logs
    Start-Sleep -Seconds 3
    $latest = (Invoke-GuardianCheck @{command='logs';workloadId=$id}).logs
    if ($latest.Count -le $prior.Count -or $latest[0].timestamp -ne $lines[0].timestamp) { throw 'Output did not survive handoff.' }
    $null = Invoke-GuardianCheck @{command='delete';workloadId=$id}
    if (-not $child.WaitForExit(10000)) { throw 'Original workload did not stop.' }
    Write-Output "PASS Windows system controller hard exit $($agent.Id) to $next, task $($before[0]), generations $($before[1]) to $($after[1]), retained PID $($child.Id), stable boot identity, continuous logs and delete"
}

function Assert-GuardianOfflineRetirement([string] $Tree) {
    Initialize-GuardianAcceptancePipe
    Import-AcceptanceSqlite
    $id = [guid]::NewGuid().ToString('D')
    $root = [Environment]::SystemDirectory
    $job = @{
        id=$id; name='Offline recovery'; runAs='SYSTEM'; runAsIdentity='S-1-5-18'
        executablePath=$Tree; workingDirectory=(Split-Path -Parent $Tree)
        arguments=@('--guardian-tree')
        maxRestartAttempts=0; enabledOnBoot=$true
    }
    $journal = 'guardian\workload-runs.db'
    $sql = "SELECT task||':'||generation||':'||run||':'||pid||':'||boot FROM supervisor,runs WHERE workload='$id' AND state='running' AND observed=executor"
    $expected = Join-Path $program ('guardian-service\' + (Read-Record).version + '\RelaxKonOS.Guardian.Agent.exe')
    $config = Join-Path $data 'guardian\guardian.json'
    $controller = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'"
    $agent = Get-Process -Id $controller.ProcessId
    if ($controller.StartName -ne 'LocalSystem' -or $agent.Path -ne $expected -or
        $controller.PathName -ne ('"' + $expected + '" --config "' + $config + '"')) { throw 'Unexpected Guardian.' }
    $corePid = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId
    function Invoke-OfflineCheck([string[]] $Arguments, [int] $Code=0) {
        $PSNativeCommandUseErrorActionPreference = $false
        $result = & $expected @Arguments 2>&1
        if ($LASTEXITCODE -ne $Code) { throw "Offline check $($Arguments[0]) returned $LASTEXITCODE instead of $Code." }
        if (!$Code) { return ($result | ConvertFrom-Json -NoEnumerate) }
    }
    $null = Invoke-GuardianCheck @{command='upsert';definition=$job}
    $null = Invoke-GuardianCheck @{command='start';workloadId=$id}
    $before = (Read-GuardianScalar $journal $sql).Split(':')
    $run = $before[2]
    $target = [int]$before[3]
    $child = Get-Process -Id $target
    $launcher = Get-CimInstance Win32_Process -Filter "ProcessId=$target"
    $parent = Get-CimInstance Win32_Process -Filter "ProcessId=$($launcher.ParentProcessId)"
    $holder = Get-Process -Id $parent.ProcessId
    if ($child.Path -ne $job.executablePath -or $holder.Path -ne $expected -or $parent.ParentProcessId -ne $agent.Id -or
        $parent.CommandLine -notlike '* --workload-host' -or $run -cnotmatch '^[0-9a-f]{32}$') { throw 'Unexpected host chain.' }
    $until = [DateTime]::UtcNow.AddSeconds(7)
    do {
        $descendant = Get-CimInstance Win32_Process -Filter "ParentProcessId=$target AND Name='RelaxKonOS.ModuleHost.Windows.Tests.exe'"
        if ($descendant) { break }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $until)
    if (!$descendant -or $descendant.ExecutablePath -ne $Tree) { throw 'Missing test descendant.' }
    $leaf = Get-Process -Id $descendant.ProcessId
    $inspect = '--inspect-interrupted-workloads'
    $retire = '--retire-interrupted-workload'
    $confirm = '--verified-exit-and-effects'
    Invoke-OfflineCheck @($retire,$run,$confirm) 66
    $agent.Kill()
    if (!$agent.WaitForExit(5000)) { throw 'Controller did not exit.' }
    (Get-Service RelaxKonOSGuardian).WaitForStatus('Stopped',[TimeSpan]::FromSeconds(5))
    Invoke-OfflineCheck @($retire,$run,$confirm) 66
    $holder.Kill()
    if (!$holder.WaitForExit(5000) -or $child.HasExited) { throw 'Invalid lost-host fixture.' }
    Invoke-OfflineCheck @($retire,$run,$confirm) 66
    if ($child.HasExited -or !$child.WaitForExit(20000) -or $leaf.HasExited) { throw 'Expected a surviving descendant.' }
    Invoke-OfflineCheck @($retire,$run,$confirm) 66
    if ($leaf.HasExited -or !$leaf.WaitForExit(25000)) { throw 'Descendant exit not observed.' }
    Write-Output "PASS stopped service, lost holder, live process $target and surviving child $($leaf.Id) blocked premature retirement"
    $review = Invoke-OfflineCheck @($inspect)
    if ($review.workload -cne $id -or $review.run -cne $run -or $review.launcherPid -ne $target -or
        !$review.enabledOnBoot) { throw 'Unexpected review.' }
    Invoke-OfflineCheck @($retire,$run) 64
    Invoke-OfflineCheck @($retire,[guid]::NewGuid().ToString('N'),$confirm) 66
    $lock = [IO.File]::Open((Join-Path $data "guardian\.run-$run"),'Open','ReadWrite','None')
    try { Invoke-OfflineCheck @($retire,$run,$confirm) 66 } finally { $lock.Dispose() }
    $bytes = [IO.File]::ReadAllBytes($config)
    try {
        [IO.File]::AppendAllText($config,' ')
        Invoke-OfflineCheck @($retire,$run,$confirm) 66
    } finally { [IO.File]::WriteAllBytes($config,$bytes) }
    if ((Read-GuardianScalar $journal $sql) -cne ($before -join ':')) { throw 'Rejected requests changed the launch.' }
    $receipt = Invoke-OfflineCheck @($retire,$run,$confirm)
    if ($receipt.run -cne $run -or $receipt.workload -cne $id) { throw 'Wrong run retired.' }
    Invoke-OfflineCheck @($retire,$run,$confirm) 66
    $saved = Read-GuardianScalar $journal "SELECT supervisor_task||':'||generation||':'||boot||':'||length(proof) FROM retirements WHERE run='$run' AND workload='$id'"
    if ($saved -cne "$($before[0]):$($before[1]):$($before[4]):32" -or
        (Read-GuardianScalar $journal 'SELECT count(*) FROM runs') -ne 0) { throw 'Missing transaction receipt.' }
    Write-Output "PASS same boot retirement $id $run $saved after wrong ID, lock, changed configuration and replay refused"
    Start-Service RelaxKonOSGuardian
    (Get-Service RelaxKonOSGuardian).WaitForStatus('Running',[TimeSpan]::FromSeconds(30))
    $null = Invoke-GuardianCheck @{command='start';workloadId=$id}
    $after = (Read-GuardianScalar $journal $sql).Split(':')
    $null = Invoke-GuardianCheck @{command='start';workloadId=$id}
    if ($after[0] -cne $before[0] -or [int]$after[1] -ne ([int]$before[1]+1) -or
        $after[2] -ceq $run -or $after[4] -cne $before[4] -or
        (Read-GuardianScalar $journal $sql) -cne ($after -join ':') -or
        (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId -ne $corePid) {
        throw 'Guardian replacement failed.'
    }
    $replacement = Get-Process -Id ([int]$after[3])
    if ($replacement.Path -ne $job.executablePath) { throw 'Unexpected replacement process.' }
    $null = Invoke-GuardianCheck @{command='delete';workloadId=$id}
    if (!$replacement.WaitForExit(10000) -or (Read-GuardianScalar $journal 'SELECT count(*) FROM runs') -ne 0) {
        throw 'Replacement did not stop.'
    }
    Assert-Health
    Write-Output "PASS configured recovery $($after[0]) generation $($after[1]) run $($after[2]), idempotent start, delete and unchanged Core $corePid"
}
function Assert-OfflineGuardianHeartbeat {
    Import-AcceptanceSqlite
    $alerts = 'server\event-alerts.db'
    $checkpoint = "SELECT sequence FROM event_source_checkpoints WHERE source_name='guardian-heartbeat'"
    $events = "SELECT COUNT(*) FROM operational_events WHERE source_event_key LIKE 'guardian-heartbeat:%'"
    $watchPid = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSTunnelWatch'").ProcessId
    if (!$watchPid) { throw 'No standby process.' }
    $until = [DateTime]::UtcNow.AddSeconds(25)
    do {
        $baseline = Read-GuardianScalar $alerts $checkpoint
        if ($null -ne $baseline -and $baseline % 2 -eq 0) { break }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $until)
    if ($null -eq $baseline -or $baseline % 2) { throw 'Missing healthy Guardian baseline.' }
    $prior = Read-GuardianScalar $alerts $events
    function Wait-OfflineTransition([int]$Step) {
        $deadline = [DateTime]::UtcNow.AddSeconds(35)
        do {
            if ((Get-Service RelaxKonOSServer).Status -ne 'Stopped' -or
                (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSTunnelWatch'").ProcessId -ne $watchPid) {
                throw 'Core resumed or standby changed during offline sample.'
            }
            if ((Read-GuardianScalar $alerts $checkpoint) -eq ($baseline + $Step) -and
                (Read-GuardianScalar $alerts $events) -eq ($prior + $Step)) { return }
            Start-Sleep -Milliseconds 500
        } while ([DateTime]::UtcNow -lt $deadline)
        throw "Missing offline Guardian transition $Step."
    }
    Stop-Service RelaxKonOSServer -ErrorAction Stop
    try {
        Stop-Service RelaxKonOSGuardian -ErrorAction Stop
        try { Wait-OfflineTransition 1 }
        finally { Start-Service RelaxKonOSGuardian -ErrorAction Stop }
        Wait-OfflineTransition 2
    } finally { Start-Service RelaxKonOSServer -ErrorAction Stop }
    Assert-Health
    Start-Sleep -Seconds 12
    if ((Read-GuardianScalar $alerts $checkpoint) -ne ($baseline+2) -or
        (Read-GuardianScalar $alerts $events) -ne ($prior+2)) { throw 'Duplicate Guardian transition after Core resumed.' }
    Write-Output "PASS WindowsSystem standby PID $watchPid, offline Guardian sequence $baseline -> $($baseline+2), no duplicate on return"
}

function Assert-GuardianEventRestart {
    Import-AcceptanceSqlite
    $id = [guid]::NewGuid().ToString('D')
    $root = [Environment]::SystemDirectory
    $job = @{
        id=$id; name='Guardian event check'; runAs='SYSTEM'; runAsIdentity='S-1-5-18'
        executablePath=(Join-Path $root 'where.exe'); workingDirectory=$root
        arguments=@((Join-Path $root $id)); maxRestartAttempts=0
    }
    $journal = 'guardian\workload-events.db'
    $alerts = 'server\event-alerts.db'
    $readOwner = "SELECT executor FROM observer WHERE singleton=1"
    $readGeneration = "SELECT generation FROM observer WHERE singleton=1"
    $owner = Read-GuardianScalar $journal $readOwner
    $generation = Read-GuardianScalar $journal $readGeneration
    $prior = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'").ProcessId
    Stop-Service -Name RelaxKonOSServer
    try {
        $start = Get-GuardianEvents 0
        $seq = [long]$start.acknowledgedThrough
        $source = ([guid]$start.source).ToString('N')
        $null = Invoke-GuardianCheck @{command='upsert';definition=$job}
        $null = Invoke-GuardianCheck @{command='start';workloadId=$id}
        $failure = Get-GuardianEvents 1
        if ($failure.items[0].workload -ne $id -or $failure.items[0].recovered -or
            $failure.items[0].sequence -ne ($seq+1)) { throw 'Wrong failure event.' }
        $null = Invoke-GuardianCheck @{command='delete';workloadId=$id}
        Restart-Service -Name RelaxKonOSGuardian
        $replayed = Get-GuardianEvents 1
        $next = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'").ProcessId
        if ($next -eq $prior -or ($replayed | ConvertTo-Json -Depth 5) -cne ($failure | ConvertTo-Json -Depth 5) -or
            (Read-GuardianScalar $journal $readOwner) -ceq $owner -or
            (Read-GuardianScalar $journal "SELECT previous FROM observer WHERE singleton=1") -cne $owner -or
            (Read-GuardianScalar $journal $readGeneration) -ne ($generation+1)) { throw 'Guardian event handoff failed.' }
        $job.executablePath = Join-Path $root 'ping.exe'
        $job.arguments = @('-n','30','127.0.0.1')
        $job.healthCheck = @{type='process';intervalSeconds=1}
        $null = Invoke-GuardianCheck @{command='upsert';definition=$job}
        $null = Invoke-GuardianCheck @{command='start';workloadId=$id}
        $pair = Get-GuardianEvents 2
        $null = Invoke-GuardianCheck @{command='delete';workloadId=$id}
        if ($pair.source -ne $start.source -or $pair.items[1].workload -ne $id -or !$pair.items[1].recovered -or
            $pair.items[1].sequence -ne ($seq+2) -or $pair.acknowledgedThrough -ne $seq -or
            (Get-Service RelaxKonOSServer).Status -ne 'Stopped') { throw 'Recovery not recorded offline.' }
    } finally { Start-Service -Name RelaxKonOSServer }
    $end = Get-GuardianEvents 0
    if ($end.source -ne $start.source -or $end.acknowledgedThrough -ne ($seq+2) -or
        (Read-GuardianScalar $alerts "SELECT sequence FROM event_source_checkpoints WHERE source_name='guardian' AND source_instance_id='$source'") -ne ($seq+2) -or
        (Read-GuardianScalar $alerts "SELECT count(*) FROM operational_events WHERE lower(target_resource_id)='$id'") -ne 2 -or
        (Read-GuardianScalar $alerts "SELECT count(*) FROM operational_alerts WHERE lower(target_resource_id)='$id' AND occurrence_count=1 AND resolution_reason='source-recovered'") -ne 1) {
        throw 'Core did not commit the expected events and resolution.'
    }
    Assert-Health
    Write-Output "PASS Windows Guardian watcher $source $id $prior $next $generation $($generation+1) $seq $($seq+2) one resolved incident"
}
function Assert-GuardianReceipt([hashtable]$Job, $Receipt) {
    $replay = Invoke-GuardianScriptCheck $Job
    if ($replay.state -cne 'succeeded' -or $replay.exitCode -ne 0 -or $replay.createdAt -ne $Receipt.createdAt -or
        $replay.finishedAt -ne $Receipt.finishedAt -or
        ($replay.output | ConvertTo-Json -Compress) -cne ($Receipt.output | ConvertTo-Json -Compress)) {
        throw 'Replayed script lost its original outcome.'
    }
    $changed = $Job.Clone()
    $changed.timeoutSeconds++
    Invoke-GuardianScriptCheck $changed -Conflict
}
function Initialize-GuardianAcceptancePipe {
    if (-not ('GuardianAcceptancePipe' -as [type])) {
        Add-Type -TypeDefinition @'
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
public static class GuardianAcceptancePipe {
    [DllImport("kernel32.dll")]
    public static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);
}
'@
    }
}
function Test-GuardianScriptRestart([hashtable]$Job) {
    Initialize-GuardianAcceptancePipe
    $before = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'").ProcessId
    $core = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId
    $result = Invoke-GuardianScriptCheck $Job
    $until = [DateTime]::UtcNow.AddSeconds(20)
    while ($result.state -in @('queued','running') -and [DateTime]::UtcNow -lt $until) {
        Start-Sleep -Milliseconds 200
        $result = Invoke-GuardianScriptCheck $Job -Read
    }
    if ($result.state -cne 'succeeded' -or -not $result.finishedAt -or
        ($result.output.text -join ' ') -notmatch '\bS-1-5-18\b') { throw 'LocalSystem script did not complete.' }
    Restart-Service -Name RelaxKonOSGuardian -ErrorAction Stop
    $after = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'").ProcessId
    if ($after -eq $before -or $core -ne (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId) {
        throw 'Guardian did not restart independently.'
    }
    Assert-GuardianReceipt $Job $result
    Assert-Health
    Write-Host "PASS Windows system script $($Job.id) after Guardian restart $before -> $after with Core $core"
    return $result
}
function Test-LiveGuardianHandoff {
    $scriptJob = @{
        id=[guid]::NewGuid().ToString('D'); ownerIdentity=$identity.User.Value
        workingDirectory=[Environment]::SystemDirectory; executablePath=(Join-Path ([Environment]::SystemDirectory) 'whoami.exe')
        arguments=@('/user'); environment=@{}; timeoutSeconds=15; runAs='SYSTEM'; runAsIdentity='S-1-5-18'
    }
    $scriptReceipt = Test-GuardianScriptRestart $scriptJob
    if ($ExerciseGuardianHandoff) { Import-AcceptanceSqlite }
    else {
        Assert-GuardianWorkloadRestart
        Assert-GuardianEventRestart
    }
    Assert-OfflineGuardianHeartbeat
    $workId = [guid]::NewGuid().ToString('D')
    $root = [Environment]::SystemDirectory
    $job = @{
        id=$workId; name='Handoff continuity'; runAs='SYSTEM'; runAsIdentity='S-1-5-18'
        executablePath=(Join-Path $root 'ping.exe'); workingDirectory=$root
        arguments=@('-4','-n','900','localhost'); maxRestartAttempts=0; enabledOnBoot=$false
    }
    $journal = 'guardian\workload-runs.db'
    $query = "SELECT run||':'||pid||':'||boot||':'||generation FROM runs,supervisor WHERE workload='$workId' AND state='running' AND stop=0 AND observed=executor"
    $null = Invoke-GuardianCheck @{command='upsert';definition=$job}
    $null = Invoke-GuardianCheck @{command='start';workloadId=$workId}
    $runIdentity = Read-GuardianScalar $journal $query
    if ($runIdentity -cnotmatch '^[a-f0-9]{32}:[1-9][0-9]*:[a-f0-9]{32}:[1-9][0-9]*$') { throw 'Missing live workload.' }
    $child = Get-Process -Id ([int]$runIdentity.Split(':')[1])
    if ($child.Path -ne $job.executablePath) { throw 'Unexpected handoff child.' }
    $created = $child.StartTime
    function Assert-ContinuousOutput {
        if ($child.HasExited -or (Get-Process -Id $child.Id).StartTime -ne $created -or
            (Read-GuardianScalar $journal $query) -cne $runIdentity) { throw 'Handoff changed workload identity.' }
        $lines = (Invoke-GuardianCheck @{command='logs';workloadId=$workId}).logs
        $last = if ($lines.Count) { $lines[-1].timestamp }
        $until = [DateTime]::UtcNow.AddSeconds(12)
        do {
            Start-Sleep -Milliseconds 400
            $next = (Invoke-GuardianCheck @{command='logs';workloadId=$workId}).logs
            if ($next.Count -and $next[-1].timestamp -ne $last) { return }
        } while ([DateTime]::UtcNow -lt $until)
        throw 'No new workload output.'
    }
    function Assert-IndependentGuardian([bool] $Purge) {
        $before = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'"
        $guardianRoot = Join-Path $data 'guardian'
        $savedHash = (Get-FileHash -LiteralPath (Join-Path $guardianRoot 'guardian.json')).Hash
        $record = Join-Path $guardianRoot 'handoff.json'
        $authorization = Join-Path $guardianRoot 'server-monitor.enabled'
        $id = (Read-Record).installationId
        $agentStart = (Get-Process -Id $before.ProcessId).StartTime
        $retry = $ExerciseGuardianHandoff -and !$Purge
        if ($retry) {
            $registration = (Get-FileHash -LiteralPath $stateFile).Hash
            $receipts = [Collections.Generic.List[string]]::new()
            $lock = [IO.File]::Open($stateFile,'Open','Read','Read')
            try {
                & $uninstall @options -ExpectedInstallationId $id -KeepGuardian -RemoveData -ConfirmRemoveData | ForEach-Object {
                    if ("$_".StartsWith('uninstall-execution ')) { $receipts.Add("$_") }
                }
                throw 'Unexpected handoff with locked installation record.'
            } catch {
                $cause = $_.Exception.GetBaseException()
                if ($cause -isnot [ComponentModel.Win32Exception] -or $cause.NativeErrorCode -ne 32) { throw }
            } finally { $lock.Dispose() }
            if ($receipts.Count -ne 1) { throw 'Expected one failed handoff receipt.' }
            $failed = $receipts[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
            if (!$failed.planId -or $failed.succeeded -ne $false -or $failed.failed.Count -ne 1 -or
                $failed.failed[0].targetId -cne 'platform.binaries' -or $failed.notExecuted.Count -ne 1 -or
                $failed.notExecuted[0].targetId -cne 'platform.data') { throw 'Wrong handoff failure stage.' }
            $handoff = (Get-FileHash -LiteralPath $record).Hash
            $database = Join-Path $data 'server\relaxkonos.db'
            $stopped = (Get-FileHash -LiteralPath $database).Hash
            foreach ($action in 'repair','remove') {
                try {
                    if ($action -eq 'repair') { & $install @options -ExpectedInstallationId $id -Action repair }
                    else { & $uninstall @options -ExpectedInstallationId $id }
                    throw 'Unexpected change during pending handoff.'
                } catch {
                    if ($_.Exception.Message -notlike 'Finish the pending Guardian handoff before *') { throw }
                }
            }
            if ((Get-Service -Name 'RelaxKonOS*' | Where-Object Name -ne 'RelaxKonOSGuardian') -or
                (Test-Path -LiteralPath $authorization) -or (Get-FileHash -LiteralPath $record).Hash -cne $handoff -or
                (Get-FileHash -LiteralPath $stateFile).Hash -cne $registration) { throw 'Pending handoff changed.' }
            Assert-ContinuousOutput
            Write-Output 'PASS WindowsSystem Guardian record lock failed at platform.binaries, data skipped, pending repair and ordinary removal refused, task still producing output'
        }
        $result = @(& $uninstall @options -ExpectedInstallationId $id -KeepGuardian -RemoveData:$Purge -ConfirmRemoveData:$Purge |
            Where-Object { "$_".StartsWith('uninstall-execution ') } |
            ForEach-Object { $_.Substring('uninstall-execution '.Length) | ConvertFrom-Json })
        if ($result.Count -ne 1 -or !$result[0].succeeded) { throw 'Missing successful handoff receipt.' }
        if ($retry) {
            $retained = Read-Record
            if (!$result[0].planId -or $result[0].planId -ceq $failed.planId -or
                $result[0].completed[-1].targetId -cne 'platform.binaries' -or
                $retained.installed -ne $false -or $retained.installationId -cne $id -or
                (Get-FileHash -LiteralPath $record).Hash -cne $handoff -or
                (Get-FileHash -LiteralPath $database).Hash -cne $stopped) { throw 'Invalid retention after handoff retry.' }
            Write-Output 'PASS WindowsSystem fresh keep plan retained pending handoff, original installation ID and stopped main database'
        }
        if (-not (Test-Path -LiteralPath $record -PathType Leaf) -or (Test-Path -LiteralPath $authorization) -or
            (Test-Path -LiteralPath (Join-Path $program 'versions')) -or (Test-Path -LiteralPath (Join-Path $program 'deployment')) -or
            (Test-Path -LiteralPath (Join-Path $data 'server')) -eq $Purge -or (Test-Path -LiteralPath $stateFile) -eq $Purge) {
            throw 'Guardian detach retained incorrect files.'
        }
        foreach ($name in $services) {
            if ($name -ne 'RelaxKonOSGuardian' -and (Get-Service -Name $name -ErrorAction SilentlyContinue)) {
                throw 'Platform service survived Guardian detach.'
            }
        }
        foreach ($stage in @('detached','attached')) {
            if ($stage -eq 'attached') {
                Install-Candidate
                if ($retry) {
                    $attached = Read-Identity
                    for ($i=0; $i -lt $original.Count; $i++) {
                        if ($attached[$i] -cne $original[$i]) { throw 'Identity changed during handoff retry.' }
                    }
                    Write-Output 'PASS WindowsSystem reattached healthy Server with original instance, JWT and audit keys'
                }
                if ((Test-Path -LiteralPath $record) -or -not (Test-Path -LiteralPath $authorization) -or
                    ((Read-Record).installationId -eq $id) -eq $Purge) { throw 'Unexpected reattachment state.' }
            }
            $after = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'"
            if ($after.ProcessId -ne $before.ProcessId -or $after.State -ne 'Running' -or $after.PathName -ne $before.PathName -or
                (Get-Process -Id $after.ProcessId).StartTime -ne $agentStart -or
                (Get-FileHash -LiteralPath (Join-Path $guardianRoot 'guardian.json')).Hash -ne $savedHash) {
                throw 'Guardian continuity lost.'
            }
            Assert-ContinuousOutput
            Write-Output "PASS live Windows workload $runIdentity $stage purge=$Purge stable creation time and fresh output"
            Assert-GuardianReceipt $scriptJob $scriptReceipt
            Write-Output "PASS Windows system script $($scriptJob.id) $stage purge=$Purge retained receipt and rejected changed timeout"
        }
        Write-Output "PASS independent Windows Guardian retained and reattached, purge=$Purge"
    }
    Assert-ContinuousOutput
    Assert-IndependentGuardian $false
    Assert-IndependentGuardian $true
    $null = Invoke-GuardianCheck @{command='delete';workloadId=$workId}
    if (!$child.WaitForExit(10000) -or (Read-GuardianScalar $journal 'SELECT count(*) FROM runs') -ne 0) {
        throw 'Handoff workload did not retire.'
    }
    Write-Output "PASS handoff child retired and journal empty $runIdentity"
}
function Assert-TailscaleDisabledStartup([string] $Kind, [string] $Journal, [switch] $Settled) {
    $key = 'HKLM:\SYSTEM\CurrentControlSet\Services\RelaxKonOSServer'
    if ((Get-Item -LiteralPath $key).GetValueNames() -contains 'Environment') {
        throw 'Refusing to replace existing Server environment.'
    }
    function Confirm-TailscaleRoutes([int] $Expected) {
        $until = [DateTime]::UtcNow.AddSeconds(40)
        do {
            try {
                $id = [Guid]::NewGuid().ToString('D')
                $reads = @('status','control',"login/operations/$id/challenge")
                $writes = @()
                foreach ($base in 'operations','login/operations') {
                    $reads += @("$base/$id","$base/$id/recovery")
                    $writes += @($base,"$base/$id/execute","$base/$id/recovery/close")
                }
                foreach ($method in 'GET','POST') {
                    $paths = if ($method -eq 'GET') { $reads } else { $writes }
                    foreach ($path in $paths) {
                        $url = "http://127.0.0.1:$port/api/v1.0/tailscale/$path"
                        $result = Invoke-WebRequest -Uri $url -Method $method -SkipHttpErrorCheck -TimeoutSec 12
                        if ($result.StatusCode -ne $Expected) {
                            throw "Unexpected Tailscale $method $path HTTP status $($result.StatusCode)"
                        }
                    }
                }
                Write-Output "PASS WindowsSystem Tailscale seven GET and six POST routes, HTTP $Expected"
                Assert-Health
                return
            } catch [System.Net.Http.HttpRequestException], [System.Threading.Tasks.TaskCanceledException] { Start-Sleep -Milliseconds 300 }
        } while ([DateTime]::UtcNow -lt $until)
        throw 'Tailscale routes unavailable.'
    }
    $before = (Get-FileHash -LiteralPath $Journal).Hash
    $other = @(foreach ($name in 'RelaxKonOSGuardian','RelaxKonOSPrivilegedHelper') {
        (Get-CimInstance Win32_Service -Filter "Name='$name'").ProcessId
    })
    Stop-Service RelaxKonOSServer
    New-ItemProperty -LiteralPath $key -Name Environment -PropertyType MultiString -Value @('Modules__Tailscale__Enabled=false') | Out-Null
    try {
        if ($Settled) {
            Start-Service RelaxKonOSServer
            Confirm-TailscaleRoutes 404
        } else {
            $reason = if ($Kind -eq 'login') { 'login' } else { 'control' }
            $since = Get-Date
            try { Start-Service RelaxKonOSServer -ErrorAction Stop } catch [Microsoft.PowerShell.Commands.ServiceCommandException] {}
            $until = [DateTime]::UtcNow.AddSeconds(18)
            do {
                $failure = Get-WinEvent -FilterHashtable @{LogName='Application';Id=1026;StartTime=$since} -ErrorAction SilentlyContinue |
                    Where-Object { $_.Message -like "*relaxkonos.tailscale is disabled*Tailscale $reason receipts require verification.*" }
                if ($failure -and (Get-Service RelaxKonOSServer).Status -eq 'Stopped') { break }
                Start-Sleep -Milliseconds 300
            } while ([DateTime]::UtcNow -lt $until)
            if (!$failure -or (Get-Service RelaxKonOSServer).Status -ne 'Stopped') { throw 'Missing Tailscale disabled startup failure.' }
        }
    } finally {
        Remove-ItemProperty -LiteralPath $key -Name Environment
        if ((Get-Service RelaxKonOSServer).Status -ne 'Stopped') { Stop-Service RelaxKonOSServer }
        Start-Service RelaxKonOSServer
        Confirm-TailscaleRoutes 401
    }
    $after = @(foreach ($name in 'RelaxKonOSGuardian','RelaxKonOSPrivilegedHelper') {
        (Get-CimInstance Win32_Service -Filter "Name='$name'").ProcessId
    })
    if ((Compare-Object $other $after) -or $before -cne (Get-FileHash -LiteralPath $Journal).Hash) {
        throw 'Independent service or Tailscale journal changed.'
    }
    if ($Settled) { Write-Output "PASS WindowsSystem tailscale.$Kind settled disabled HTTP 404, enabled HTTP 401, same journal and independent services" }
    else { Write-Output "PASS WindowsSystem tailscale.$Kind disabled startup refused with matching event 1026, enabled HTTP 401, same journal and independent services" }
}
function Assert-FirewallResponsibilityRetention {
    $testReceipt = [guid]::NewGuid().ToString('N')
    Invoke-RetainedRowFixture seed -FirewallResponsibility
    Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} 'purge-blocked retained=firewall.responsibilities. Data was preserved.'
    Invoke-RetainedRowFixture release -FirewallResponsibility
    Write-Output "PASS firewall responsibility alone blocked $Mode purge before shutdown"
}
function Assert-TailscalePurgeRefusal {
    Import-AcceptanceSqlite
    foreach ($kind in 'operations','login') {
        $directory = Join-Path $data "server\tailscale-$kind"
        $table = if ($kind -eq 'login') { 'login_operations' } else { 'operations' }
        New-Item -ItemType Directory -Path $directory -ErrorAction Stop | Out-Null
        $path = Join-Path $directory 'operations.db'
        $db = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$path;Pooling=False")
        try {
            $db.Open()
            $query = $db.CreateCommand()
            $query.CommandText = "CREATE TABLE $table (id TEXT PRIMARY KEY, document BLOB NOT NULL, pending INTEGER NOT NULL CHECK(pending IN (0,1)));"
            [void]$query.ExecuteNonQuery()
            $query.CommandText = "INSERT INTO $table VALUES ('$([guid]::NewGuid().ToString('D'))',randomblob(120),1)"
            if ($query.ExecuteNonQuery() -ne 1) { throw 'Cannot seed the Tailscale purge fixture.' }
            Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} "purge-blocked unresolved=tailscale.$kind. Data was preserved."
            if ($ExerciseTailscaleDisable) {
                $query.Dispose()
                $db.Close()
                Assert-TailscaleDisabledStartup $kind $path
                $db.Open()
                $query = $db.CreateCommand()
            }
            $query.CommandText = "UPDATE $table SET pending=0 WHERE pending=1"
            if ($query.ExecuteNonQuery() -ne 1) { throw 'Lost the pending Tailscale test row.' }
        } finally { $db.Dispose() }
        if ($ExerciseTailscaleDisable) { Assert-TailscaleDisabledStartup $kind $path -Settled }
        Write-Output "PASS tailscale.$kind blocked $Mode purge before shutdown, retained settled fixture for later purge"
    }
}
# Pin the stopped SQLite files against replacement during the update. Keep
# the connection until the receipt arrives so closing it cannot unlink the WAL.
function Set-LateSqliteChange([hashtable] $Fixture) {
    $path = $Fixture.Path
    $files = [Collections.Generic.List[IO.FileStream]]::new()
    try {
        $names = @($path)
        if (Test-Path -LiteralPath "${path}-wal") { $names += "${path}-wal","${path}-shm" }
        foreach ($name in $names) {
            if ((Get-Item -LiteralPath $name).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Unexpected SQLite fixture link.'
            }
            $files.Add([IO.File]::Open($name, 'Open', 'Read', 'ReadWrite'))
        }
        $lengths = @($files | ForEach-Object { $_.Length })
        if (($files.Count -gt 1 -and $lengths[1] -ne 0) -or (Test-Path -LiteralPath "${path}-journal")) { throw 'Expected a clean checkpoint.' }
        $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($files[0]))
        $Fixture.Database.Open()
        $sql = $Fixture.Database.CreateCommand()
        $sql.CommandText = 'PRAGMA journal_mode'
        $Fixture.Mode = $sql.ExecuteScalar()
        if (($Fixture.Mode -eq 'delete' -and $files.Count -ne 1) -or
            ($Fixture.Mode -eq 'wal' -and $files.Count -ne 3) -or $Fixture.Mode -notin 'delete','wal') {
            throw 'Unexpected SQLite journal layout.'
        }
        $sql.CommandText = 'PRAGMA user_version'
        $Fixture.Version = [int]$sql.ExecuteScalar()
        $sql.CommandText = 'PRAGMA user_version=' + ($Fixture.Version -bxor 1)
        [void]$sql.ExecuteNonQuery()
        if ($Fixture.Mode -eq 'wal') {
            $sql.CommandText = 'PRAGMA wal_checkpoint(TRUNCATE)'
            if ($sql.ExecuteScalar() -ne 0) { throw 'Cannot checkpoint SQLite fixture.' }
        } else {
            $Fixture.Database.Close()
            if ((Test-Path -LiteralPath "${path}-wal") -or (Test-Path -LiteralPath "${path}-shm")) {
                throw 'Unexpected SQLite sidecar.'
            }
        }
        $files[0].Position = 0
        if ($hash -ceq [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($files[0])) -or
            ($lengths -join ',') -cne (($files | ForEach-Object { $_.Length }) -join ',') -or
            (Test-Path -LiteralPath "${path}-journal")) { throw 'Expected only an in-place SQLite change.' }
        $Fixture.Changed = $true
    } finally { foreach ($file in $files) { $file.Dispose() } }
}
function Assert-LatePurgeRefusal([ValidateSet('operation','directory','content','sqlite')][string] $LateChangeKind) {
    if ($LateChangeKind -eq 'sqlite') {
        Import-AcceptanceSqlite
        $sqlitePath = Join-Path $data 'server\relaxkonos.db'
        $sqliteFixture = @{
            Path = $sqlitePath
            Database = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$sqlitePath;Mode=ReadWrite;Pooling=False")
            Changed = $false
        }
    }
    $lateLedger = Join-Path $data 'server\module-management\state.json'
    $observedLedgerHashes = [Collections.Generic.List[string]]::new()
    $materials = Join-Path $data 'server\managed-certificates'
    $originalDirectory = Join-Path $data 'server\original-certificates'
    if ($LateChangeKind -eq 'directory' -and ((Test-Path -LiteralPath $originalDirectory) -or
        -not (Test-Path -LiteralPath $materials -PathType Container) -or
        (Get-ChildItem -Force -LiteralPath $materials))) { throw 'Expected empty certificate storage.' }
    $before = Read-Identity
    $pending = Join-Path $data 'server\module-management\package-startup.json'
    if (Test-Path -LiteralPath $pending) { throw 'Expected empty module startup state.' }
    $seen = [Collections.Generic.List[string]]::new()
    # Inject only after programs have been removed, before the final data approval.
    # Breakpoint actions can swallow exceptions. Surface failures to the caller.
    $pause = Set-PSBreakpoint -Script $uninstall -Command Assert-Continuity -Action {
        if (-not [IO.Directory]::Exists($program) -and -not [IO.File]::Exists($pending)) {
            if ($LateChangeKind -eq 'directory') {
                if (-not [IO.Directory]::Exists($originalDirectory)) {
                    [IO.Directory]::Move($materials, $originalDirectory)
                    [IO.Directory]::CreateDirectory($materials) | Out-Null
                }
            } elseif ($LateChangeKind -eq 'content') {
                if (!$observedLedgerHashes.Count) {
                    if ((Get-Item -LiteralPath $lateLedger).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                        throw 'Unexpected module ledger link.'
                    }
                    $observedLedgerHashes.Add((Get-FileHash -LiteralPath $lateLedger).Hash)
                    [IO.File]::AppendAllText($lateLedger, ' ')
                }
            } elseif ($LateChangeKind -eq 'sqlite') {
                if (!$sqliteFixture.Changed -and !$sqliteFixture.Failure) {
                    try { Set-LateSqliteChange $sqliteFixture }
                    catch { $sqliteFixture.Failure = $_ }
                }
            } else { [IO.File]::WriteAllText($pending,'late-transaction') }
        }
    }
    try {
        & $uninstall @options -ExpectedInstallationId $before[0] -RemoveData -ConfirmRemoveData | ForEach-Object {
            if ("$_".StartsWith('uninstall-execution ')) { $seen.Add("$_") }
            Write-Output $_
        }
        throw 'Changed stopped state did not block purge.'
    } catch {
        if ($_.Exception.Message -ne 'Platform purge safety changed.') { throw }
    } finally {
        Remove-PSBreakpoint $pause
        if ($LateChangeKind -eq 'sqlite') {
            $sqliteFixture.Database.Dispose()
            if ($sqliteFixture.Failure) { throw $sqliteFixture.Failure }
            if (!$sqliteFixture.Changed) { throw 'SQLite fixture did not run.' }
        }
    }
    if ($seen.Count -ne 1) { throw 'Missing late refusal receipt.' }
    $receipt = $seen[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
    $expectedCode = if ($personal) { 'uninstall.user_purge_drift' } else { 'uninstall.system_purge_drift' }
    if ($receipt.succeeded -or $receipt.recoveryMaterialPreserved -ne $true -or $receipt.completed[-1].targetId -ne 'platform.binaries' -or
        $receipt.failed[0].errorCode -ne $expectedCode -or $receipt.failed[0].targetId -ne 'platform.data' -or
        (Read-Record).installed -ne $false -or
        [IO.File]::ReadAllText($marker) -cne 'retained') { throw 'Late purge did not preserve recovery state.' }
    Assert-Removed
    if ($LateChangeKind -eq 'directory') {
        if (-not [IO.Directory]::Exists($originalDirectory) -or (Test-Path -LiteralPath $pending)) {
            throw 'Unexpected certificate directory state.'
        }
        [IO.Directory]::Delete($materials, $false)
        [IO.Directory]::Move($originalDirectory, $materials)
    } elseif ($LateChangeKind -eq 'content') {
        if ($observedLedgerHashes.Count -ne 1 -or (Test-Path -LiteralPath $pending)) { throw 'Unexpected content fixture.' }
        $stream = [IO.File]::Open($lateLedger, 'Open', 'ReadWrite', 'None')
        try {
            $bytes = [byte[]]::new($stream.Length - 1)
            $stream.ReadExactly($bytes, 0, $bytes.Length)
            if ($stream.ReadByte() -ne 32 -or [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -cne $observedLedgerHashes[0]) {
                throw 'Unexpected ledger mutation.'
            }
            $stream.SetLength($bytes.Length)
        } finally { $stream.Dispose() }
    } elseif ($LateChangeKind -eq 'sqlite') {
        if (!$sqliteFixture.Changed -or (Test-Path -LiteralPath $pending)) { throw 'Missing SQLite change.' }
        $connection = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$sqlitePath;Mode=ReadWrite;Pooling=False")
        try {
            $connection.Open()
            $sql = $connection.CreateCommand()
            $sql.CommandText = 'PRAGMA quick_check'
            if ($sql.ExecuteScalar() -cne 'ok') { throw 'Retained database damaged.' }
            $sql.CommandText = 'PRAGMA user_version'
            if ($sql.ExecuteScalar() -ne ($sqliteFixture.Version -bxor 1)) { throw 'Missing retained metadata.' }
            $sql.CommandText = 'PRAGMA user_version=' + $sqliteFixture.Version
            [void]$sql.ExecuteNonQuery()
        } finally { $connection.Dispose() }
        Write-Output "PASS in-place SQLite metadata retained, quick_check ok, journal $($sqliteFixture.Mode)"
    } else {
        if ([IO.File]::ReadAllText($pending) -cne 'late-transaction') { throw 'Lost pending transaction.' }
        [IO.File]::Delete($pending)
    }
    Install-Candidate
    $after = Read-Identity
    for ($i=0; $i -lt $before.Count; $i++) { if ($before[$i] -cne $after[$i]) { throw 'Identity lost after late refusal.' } }
    Write-Output "PASS late data change refused after program removal, original identity reinstalled, change $LateChangeKind"
}
function Assert-PersonalBusinessStop($Failure, $Previous, [uint32]$HelperId) {
    $state = Read-Record
    $service = Get-CimInstance Win32_Service -Filter "Name='$($services[0])'"
    if ($state.mode -cne 'windowsUser' -or !$state.installed -or $state.installationId -cne $original[0] -or
        !$Previous.HasExited -or (Test-Path -LiteralPath (Join-Path $data runtime.json)) -or
        !$HelperId -or $service.State -cne 'Running' -or $service.ProcessId -ne $HelperId -or
        !$Failure.recoveryMaterialPreserved -or $Failure.completed.Count -ne 3 -or
        $Failure.notExecuted.Count -ne 1 -or $Failure.notExecuted[0].targetId -cne 'platform.binaries') {
        throw 'Unexpected personal business stop boundary.'
    }
}

function Test-ReadSharingViolation([string]$Path) {
    try {
        $other = [IO.File]::OpenRead($Path)
        $other.Dispose()
        return $false
    } catch [IO.IOException] {
        if (($_.Exception.GetBaseException().HResult -band 65535) -ne 32) { throw }
        return $true
    }
}
function Assert-EmptyPersonalNginxStorage([string]$Root) {
    # Only the empty protected component parent can outlive the approved removal.
    $directory = Get-Item -LiteralPath $Root -Force -ErrorAction Stop
    if (!$directory.PSIsContainer -or $directory.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'Invalid personal component root.'
    }
    $remaining = @(Get-ChildItem -LiteralPath $Root -Force -ErrorAction Stop)
    if ($remaining.Count -ne 1 -or !$remaining[0].PSIsContainer -or $remaining[0].Name -cne 'webserver' -or
        $remaining[0].Attributes -band [IO.FileAttributes]::ReparsePoint -or
        [IO.Directory]::GetFileSystemEntries($remaining[0].FullName).Length) {
        throw 'Unexpected personal Nginx or Helper leftovers.'
    }
}
function Assert-PersonalRecordRemoval($Receipt, [bool]$Purge, [string[]]$BusinessTargets) {
    # No Guardian or component removal was requested on the personal installation.
    $targets = @($BusinessTargets) + 'platform.binaries'
    if ($Purge) { $targets += 'platform.data' }
    if (!$Receipt.succeeded -or $Receipt.failed.Count -or $Receipt.notExecuted.Count -or
        $Receipt.recoveryMaterialPreserved -ne (!$Purge) -or $Receipt.completed.Count -ne (3 + $targets.Count) -or
        ($Receipt.completed[3..($Receipt.completed.Count-1)].targetId -join ',') -cne ($targets -join ',')) {
        throw 'Unexpected personal record removal receipt.'
    }
    $helperRoot = Join-Path $env:ProgramFiles ('RelaxKonOS-Personal\' + $identity.User.Value)
    if ($personalNginx) { Assert-EmptyPersonalNginxStorage $helperRoot }
    if ((Test-Path -LiteralPath (Join-Path $data 'runtime.json')) -or
        (!$personalNginx -and (Test-Path -LiteralPath $helperRoot))) {
        throw 'Personal runtime or Helper survived removal.'
    }
}
function Assert-Removed {
    if ((Test-Path -LiteralPath $program) -or (Test-PersonalStartup)) { throw 'Program or startup survived uninstall.' }
    foreach ($service in $services) {
        if (Get-Service -Name $service -ErrorAction SilentlyContinue) { throw "Service survived uninstall $service" }
    }
    if ([IO.File]::ReadAllText($outside) -ne 'independent') { throw 'Independent data was changed.' }
}
function Open-RecordFixtureClient {
    $client = [CertificateFixtureClient]::Open("https://127.0.0.1:$port/api/v1.0/", $script:certificatePin)
    foreach ($key in $headers.Keys) { $client.DefaultRequestHeaders.Add($key, [string]$headers[$key]) }
    return $client
}
function Test-GitBuildStorage {
    $ledger = Join-Path $data 'server\custom-git\builds.json'
    $route = 'git/builds/credentials'
    $flags = @{RemoveData=$true;ConfirmRemoveData=$true}
    $reason = 'purge-blocked retained=git.credentials. Data was preserved.'
    function Restart-GitFixture([switch] $Custom) {
        $config = Join-Path $program ('versions\' + (Read-Record).version + '\server\appsettings.host.json')
        $bytes = [IO.File]::ReadAllBytes($config)
        $settings = [IO.File]::ReadAllText($config) | ConvertFrom-Json -AsHashtable
        if ($settings.ContainsKey('GitBuilds')) { throw 'Unexpected initial Git configuration.' }
        if ($personalRecords) {
            Assert-TestListener
            . (Join-Path $program 'deployment\windows\RelaxKonOSPersonalRuntime.ps1')
            Stop-PersonalServer $program $data -Drain
        } else {
            $coreProcess = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId
            if (!$coreProcess) { throw 'Missing Git test service process.' }
            try { Stop-Service RelaxKonOSServer -ErrorAction Stop }
            catch {
                $failure = $_
                Start-Sleep -Seconds 2
                $current = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'"
                if ($current.State -eq 'Running' -and $current.ProcessId -eq $coreProcess -and $current.AcceptStop) {
                    Write-Warning 'Retrying one Git test service stop after verifying the same running process.'
                    Stop-Service RelaxKonOSServer -ErrorAction Stop
                } elseif ($current.State -ne 'Stopped' -and
                    ($current.State -ne 'Stop Pending' -or $current.ProcessId -ne $coreProcess)) { throw $failure }
            }
            (Get-Service RelaxKonOSServer).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(45))
        }
        try {
            if ($Custom) {
                $settings.GitBuilds = @{RootDirectory='data/custom-git'}
                [IO.File]::WriteAllText($config, ($settings | ConvertTo-Json -Depth 40 -Compress))
            }
            if ($personalRecords) { Start-PersonalServer $program $data } else { Start-Service RelaxKonOSServer }
            for ($i=0; $i -lt 60; $i++) {
                try { Assert-Health; break } catch { Start-Sleep -Milliseconds 500 }
            }
            Assert-Health
        } finally { if ($Custom) { [IO.File]::WriteAllBytes($config, $bytes) } }
        $headers.Clear()
        Invoke-BookmarkTest $route '' 401 GET
        $body = @{identifier=$accountName; password=$credential.GetNetworkCredential().Password; deviceName='Git storage'; clientPlatform='windows'; clientVersion='1.0.0'}
        $login = Invoke-BookmarkTest 'auth/login' ($body | ConvertTo-Json -Compress) | ConvertFrom-Json
        if (!$login.tokens.accessToken -or $login.assignedRole -ne 'controller') { throw 'Missing Git controller.' }
        $headers.Authorization = 'Bearer ' + $login.tokens.accessToken
        $login.user.id
    }
    function Assert-GitStorage {
        Assert-Blocked $flags $reason
        if ((Get-FileHash -LiteralPath $ledger).Hash -cne $stamp) { throw 'Git ledger changed during refusal.' }
        $again = Read-Identity
        for ($i=0; $i -lt $original.Count; $i++) {
            if ($original[$i] -cne $again[$i]) { throw 'Retained identity changed.' }
        }
    }

    if (Test-Path -LiteralPath (Split-Path -Parent $ledger)) { throw 'Expected empty Git storage.' }
    $subject = Restart-GitFixture -Custom
    if (@(Invoke-BookmarkTest $route '' 200 GET | ConvertFrom-Json).Count) { throw 'Unexpected existing Git credentials.' }
    $value = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(40))
    $created = Invoke-BookmarkTest $route (@{name='fixture';token=$value} | ConvertTo-Json -Compress) | ConvertFrom-Json
    $raw = [IO.File]::ReadAllText($ledger)
    $saved = ($raw | ConvertFrom-Json).credentials
    if (!$created.id -or $created.name -cne 'fixture' -or $saved.Count -ne 1 -or !$saved[0].protectedToken -or
        $saved[0].owner -ne $subject -or $saved[0].id -ne $created.id -or $raw.Contains($value)) { throw 'Unexpected Git credential storage.' }
    $remove = "$route/$($created.id)/removal"
    function New-GitApproval {
        $review = Invoke-BookmarkTest "$remove/review" '' | ConvertFrom-Json
        if ($review.planId -cnotmatch '^uplan-[0-9a-f]{32}$' -or $review.credentialId -cne $created.id -or
            $review.dataId -cne 'git.credentials' -or !$review.proof) { throw 'Invalid Git review.' }
        @{review=$review;confirmedDataId='git.credentials';confirmedCredentialId=$created.id}
    }
    function Assert-GitReceipt($Receipt) {
        if ($Receipt.credentialId -cne $created.id -or $Receipt.dataId -cne 'git.credentials' -or
            $Receipt.planId -cne $approval.review.planId) { throw 'Unexpected Git receipt.' }
    }
    $stale = New-GitApproval | ConvertTo-Json -Depth 6 -Compress
    $stamp = (Get-FileHash -LiteralPath $ledger).Hash
    if ((Restart-GitFixture) -ne $subject -or @(Invoke-BookmarkTest $route '' 200 GET | ConvertFrom-Json).Count) {
        throw 'Reset exposed previous Git storage or account changed.'
    }
    Assert-GitStorage
    Write-Output "PASS $modeLabel protected Git build credential blocked purge before shutdown after config reset"
    $retained = Invoke-Removal @{}
    if ($personalRecords) { Assert-PersonalRecordRemoval $retained $false @() }
    Install-Candidate
    if ((Restart-GitFixture -Custom) -ne $subject) { throw 'Git owner changed after reinstall.' }
    $reopened = @(Invoke-BookmarkTest $route '' 200 GET | ConvertFrom-Json)
    if ($reopened.Count -ne 1 -or $reopened[0].id -ne $created.id) { throw 'Missing original Git credential.' }
    Assert-GitStorage
    Write-Output "PASS $modeLabel original Git build owner, credential ID, installation identity, keys and ledger after reinstall"
    $null = Invoke-BookmarkTest "$remove/apply" $stale 409
    if ((Get-FileHash -LiteralPath $ledger).Hash -cne $stamp) { throw 'Stale Git removal changed the ledger.' }
    $approval = New-GitApproval
    $request = $approval | ConvertTo-Json -Depth 6 -Compress
    Assert-GitReceipt (Invoke-BookmarkTest "$remove/apply" $request | ConvertFrom-Json)
    $removedStamp = (Get-FileHash -LiteralPath $ledger).Hash
    Assert-GitReceipt (Invoke-BookmarkTest "$remove/apply" $request | ConvertFrom-Json)
    if ((Restart-GitFixture -Custom) -ne $subject -or @(Invoke-BookmarkTest $route '' 200 GET | ConvertFrom-Json).Count) {
        throw 'Unexpected Git credential after removal.'
    }
    Assert-GitReceipt (Invoke-BookmarkTest "$route/removal/receipts/$($approval.review.planId)" '' 200 GET | ConvertFrom-Json)
    if ((Get-FileHash -LiteralPath $ledger).Hash -cne $removedStamp -or $removedStamp -ceq $stamp) {
        throw 'Git removal receipt was rewritten or never persisted.'
    }
    Write-Output "PASS $modeLabel old Git review refused after reinstall, reviewed removal, idempotent replay and receipt after restart"

    # The default store is active. Only seed the custom test ledger while it is offline.
    if ((Restart-GitFixture) -ne $subject) { throw 'Git owner changed after reset.' }
    $gitFixtureLedger = [IO.File]::ReadAllText($ledger) | ConvertFrom-Json -AsHashtable
    if ($gitFixtureLedger.builds.Count -or $gitFixtureLedger.credentials.Count -or $gitFixtureLedger.credentialRemovals.Count -ne 1) {
        throw 'Unexpected ledger before Git history test.'
    }
    $opId = [guid]::NewGuid().ToString('D')
    $key = 'removed-build-test'
    $keyBytes = [Text.Encoding]::UTF8.GetBytes("$subject`n$key")
    $keyHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($keyBytes)).ToLowerInvariant()
    $source = @{repositoryUrl='https://github.com/example/project.git';reference='refs/heads/main';
                commitSha='a'*40;contextDirectory='.';dockerfile='Dockerfile'}
    $operation = $source + @{id=$opId;state='cancelled';problemCode='git-build.cancelled';imageReference=$null;
                            imageId=$null;createdAt='2026-01-01T00:00:00Z';finishedAt='2026-01-01T00:01:00Z';
                            logs=@('fixture-output')}
    $gitFixtureLedger.builds = @(@{owner=$subject;keyHash=$keyHash;requestHash='a'*64;operation=$operation;dispatchStarted=$true})
    [IO.File]::WriteAllText($ledger, ($gitFixtureLedger | ConvertTo-Json -Depth 12 -Compress))
    $reason = 'purge-blocked retained=git.history. Data was preserved.'
    $stamp = (Get-FileHash -LiteralPath $ledger).Hash
    Assert-GitStorage
    if ((Restart-GitFixture -Custom) -ne $subject) { throw 'Git owner changed before history removal.' }
    $history = @(Invoke-BookmarkTest 'git/builds' '' 200 GET | ConvertFrom-Json)
    if ($history.Count -ne 1 -or $history[0].id -cne $opId) { throw 'Missing test history.' }
    $path = "git/builds/$opId/removal"
    $review = Invoke-BookmarkTest "$path/review" '' | ConvertFrom-Json
    if ($review.operationId -cne $opId -or $review.dataId -cne 'git.history' -or
        $review.planId -cnotmatch '^uplan-[0-9a-f]{32}$') { throw 'Unexpected Git history review.' }
    $historyBody = @{review=$review;confirmedOperationId=$opId;confirmedDataId='git.credentials'}
    $null = Invoke-BookmarkTest "$path/apply" ($historyBody | ConvertTo-Json -Depth 6 -Compress) 409
    if ((Get-FileHash -LiteralPath $ledger).Hash -cne $stamp) { throw 'Wrong category changed Git history.' }
    $historyBody.confirmedDataId = 'git.history'
    function Assert-HistoryReceipt($Receipt) {
        if ($Receipt.operationId -cne $opId -or $Receipt.planId -cne $review.planId -or $Receipt.dataId -cne 'git.history') {
            throw 'Unexpected Git history receipt.'
        }
    }
    if ($ExerciseGitUninstall) {
        function New-GitGrant($Kind, $Record, $Prefix) {
            $target = @{ dataId=$Kind; recordId=$Record }
            $base = 'git/builds/uninstall'
            $plan = Invoke-BookmarkTest "$base/review" ($target | ConvertTo-Json -Compress) | ConvertFrom-Json
            $body = @{review=$plan; confirmedTarget=$target} | ConvertTo-Json -Depth 8 -Compress
            $grant = Invoke-BookmarkTest "$base/authorize" $body | ConvertFrom-Json
            $expected = '^' + $Prefix + '-' + $Record.Replace('-','') + '-[a-f0-9]{64}$'
            if ($grant.authorizationId -cnotmatch $expected -or $grant.planId -cne $plan.planId -or
                $grant.target.dataId -cne $Kind -or $grant.target.recordId -cne $Record) { throw 'Invalid Git grant.' }
            return $grant
        }
        $extra = Invoke-BookmarkTest $route (@{name='offline';token=$value} | ConvertTo-Json -Compress) | ConvertFrom-Json
        $old = New-GitGrant 'git.credentials' $extra.id 'gcr'
        $null = Invoke-BookmarkTest 'git/builds/uninstall/revoke' (@{authorizationId=$old.authorizationId} | ConvertTo-Json -Compress) 204
        $selected = New-GitGrant 'git.credentials' $extra.id 'gcr'
        $review = New-GitGrant 'git.history' $opId 'ghr'
        $pair = $selected.authorizationId + ',' + $review.authorizationId
        $stamp = (Get-FileHash -LiteralPath $ledger).Hash
        Assert-Blocked @{GitAuthorizations=$old.authorizationId} 'Business approval or purge blocked.'
        Assert-Blocked @{GitAuthorizations=$pair;RemoveData=$true;ConfirmRemoveData=$true} 'Invalid Git approvals or uninstall mode.'
        Assert-Blocked @{GitAuthorizations="$pair,$pair"} 'Duplicate Git record.'
        if ((Get-FileHash -LiteralPath $ledger).Hash -cne $stamp) { throw 'Rejected Git selection wrote records.' }
        Write-Output "PASS $modeLabel revoked Git grant, purge mix and duplicates refused before shutdown"
        $retained = Invoke-Removal @{GitAuthorizations=$pair}
        $targets = @(('git.credentials.' + $extra.id.Replace('-','')), ('git.history.' + $opId.Replace('-','')))
        $actual = @($retained.completed | Where-Object stage -eq 'ProcessExplicitBusinessData')
        if (!$retained.recoveryMaterialPreserved -or ($actual.targetId -join ',') -cne ($targets -join ',') -or
            ($retained | ConvertTo-Json -Depth 10 -Compress) -match 'gcr-|ghr-') { throw 'Unexpected Git uninstall receipt.' }
        if ($personalRecords) { Assert-PersonalRecordRemoval $retained $false $targets }
        $finalStamp = (Get-FileHash -LiteralPath $ledger).Hash
        $saved = [IO.File]::ReadAllText($ledger) | ConvertFrom-Json
        if ($saved.credentials.Count -or $saved.builds.Count -or $saved.credentialRemovals.Count -ne 2 -or
            $saved.historyRemovals.Count -ne 1 -or $saved.historyRemovals[0].keyHash -cne $keyHash) {
            throw 'Unexpected Git ledger after uninstall.'
        }
        Install-Candidate
        $again = Read-Identity
        if (Compare-Object $original $again) { throw 'Git reinstall changed identity.' }
        Assert-Blocked @{GitAuthorizations=$pair} 'Business approval or purge blocked.'
        Write-Output "PASS $modeLabel Git stage 6 credential and history receipts, preserved identity and spent grants refused on reinstall"
    } else {
        $payload = $historyBody | ConvertTo-Json -Depth 6 -Compress
        Assert-HistoryReceipt (Invoke-BookmarkTest "$path/apply" $payload | ConvertFrom-Json)
        $finalStamp = (Get-FileHash -LiteralPath $ledger).Hash
        Assert-HistoryReceipt (Invoke-BookmarkTest "$path/apply" $payload | ConvertFrom-Json)
    }
    if ((Restart-GitFixture -Custom) -ne $subject) { throw 'Unexpected owner after history removal.' }
    Assert-HistoryReceipt (Invoke-BookmarkTest "git/builds/history/removal/receipts/$($review.planId)" '' 200 GET | ConvertFrom-Json)
    Assert-GitReceipt (Invoke-BookmarkTest "$route/removal/receipts/$($approval.review.planId)" '' 200 GET | ConvertFrom-Json)
    if ($ExerciseGitUninstall) {
        $item = Invoke-BookmarkTest "$route/removal/receipts/$($selected.planId)" '' 200 GET | ConvertFrom-Json
        if ($item.planId -cne $selected.planId -or $item.credentialId -cne $extra.id -or $item.dataId -cne 'git.credentials') {
            throw 'Missing offline Git credential receipt.'
        }
    }
    $null = Invoke-BookmarkTest "git/builds/$opId" '' 404 GET
    Assert-TestListener
    $http = Open-RecordFixtureClient
    try {
        $null = Invoke-CertificateFixtureRequest 'POST' 'git/builds' $source 409 $key 'git-build.idempotency-conflict'
    } finally { $http.Dispose() }
    if ((Get-FileHash -LiteralPath $ledger).Hash -cne $finalStamp -or
        [IO.File]::ReadAllText($ledger) -match 'fixture-output|github[.]com' -or
        @(Invoke-BookmarkTest 'git/builds' '' 200 GET | ConvertFrom-Json).Count) { throw 'Unexpected remaining history.' }
    Write-Output "PASS $modeLabel seeded Git history blocked purge, reviewed removal, original receipts and retired key refused after restart"
    $purged = Invoke-Removal $flags
    if ($personalRecords) { Assert-PersonalRecordRemoval $purged $true @() }
    if (Test-Path -LiteralPath $data) { throw 'Unexpected final purge.' }
    Remove-Item -LiteralPath $outside
    Write-Output "PASS $modeLabel final purge with Git receipts only and no transfer"
}

function Test-CustomNginxStorage {
    Import-AcceptanceSqlite
    $config = Join-Path $program ('versions\' + (Read-Record).version + '\server\appsettings.host.json')
    $bytes = [IO.File]::ReadAllBytes($config)
    $settings = [IO.File]::ReadAllText($config) | ConvertFrom-Json -AsHashtable
    $siteRoot = Join-Path $data 'server\custom-nginx'
    $site = Join-Path $siteRoot 'fixture.conf'
    if ($settings.ContainsKey('NginxManaged') -or (Test-Path -LiteralPath $siteRoot)) { throw 'Expected an empty Nginx fixture.' }

    function Start-StorageCore {
        Start-Service RelaxKonOSServer
        for ($i = 0; $i -lt 60; $i++) {
            try { Assert-Health; return } catch { Start-Sleep -Milliseconds 500 }
        }
        throw 'Core failed to start.'
    }
    function Assert-StorageRoot {
        $db = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$data\server\relaxkonos.db;Mode=ReadOnly;Pooling=False")
        try {
            $db.Open()
            $cmd = $db.CreateCommand()
            try {
                $cmd.CommandText = "SELECT COUNT(*) FROM nginx_storage_roots WHERE relative_path='server\custom-nginx'"
                if ($cmd.ExecuteScalar() -ne 1) { throw 'Missing custom Nginx registration.' }
            } finally { $cmd.Dispose() }
        } finally { $db.Dispose() }
    }
    $settings.NginxManaged = @{InstallationRoot=$siteRoot}
    Stop-Service RelaxKonOSServer
    try {
        [IO.File]::WriteAllText($config, ($settings | ConvertTo-Json -Depth 40 -Compress))
        Start-StorageCore
        Assert-StorageRoot
        Stop-Service RelaxKonOSServer
    } finally { [IO.File]::WriteAllBytes($config, $bytes) }
    Start-StorageCore
    Assert-StorageRoot
    [void][IO.Directory]::CreateDirectory($siteRoot)
    $stream = [IO.File]::Open($site, 'CreateNew', 'Write', 'None')
    try { $stream.WriteByte(71); $stream.Flush($true) } finally { $stream.Dispose() }
    $stamp = (Get-FileHash -LiteralPath $site).Hash
    $flags = @{RemoveData=$true;ConfirmRemoveData=$true}
    $reason = 'purge-blocked retained=webserver.nginx. Data was preserved.'
    Assert-Blocked $flags $reason
    if ((Get-FileHash -LiteralPath $site).Hash -cne $stamp) { throw 'Site changed during refusal.' }
    Write-Output 'PASS WindowsSystem custom Nginx registration blocked purge after configuration reset without stopping services'
    $null = Invoke-Removal @{}
    Install-Candidate
    $again = Read-Identity
    for ($i=0; $i -lt $original.Count; $i++) {
        if ($original[$i] -cne $again[$i]) { throw 'Retained identity changed.' }
    }
    Assert-StorageRoot
    Assert-Blocked $flags $reason
    if ((Get-FileHash -LiteralPath $site).Hash -cne $stamp) { throw 'Retained site changed.' }
    Write-Output 'PASS WindowsSystem custom Nginx root, installation identity, keys and site survived reinstall and repeated preflight'
    $saved = "$outside-site.conf"
    [IO.File]::Move($site,$saved)
    $null = Invoke-Removal $flags
    if ((Test-Path -LiteralPath $data) -or (Get-FileHash -LiteralPath $saved).Hash -cne $stamp) { throw 'Unexpected final purge.' }
    Remove-Item -LiteralPath $outside,$saved
    Write-Output 'PASS WindowsSystem final purge only after transferring the site, external copy intact'
}

function Test-StoppedNginxPublications {
    $instances = @(Invoke-BookmarkTest 'webservers' '' 200 GET | ConvertFrom-Json | Where-Object {
        $_.managementMode -eq 'Managed' -and $_.executablePath -eq "$nginx\nginx.exe"
    })
    if ($instances.Count -ne 1 -or (Get-Process nginx -ErrorAction SilentlyContinue)) { throw 'Expected one stopped installation.' }
    $instance = $instances[0].id
    $endpoint = "webservers/$instance/publication-records"
    $directory = "$nginx\conf\conf.d\relaxkonos.d"
    $metadata = "$directory\sites.json"
    $config = "$directory\published.conf"
    function Read-Publication([string]$Route = $endpoint) {
        Invoke-BookmarkTest $Route '' 200 GET | ConvertFrom-Json -DateKind String
    }
    function Review-Publication($Intent) {
        $null = Invoke-BookmarkTest 'privileged/elevation' (@{capability='NginxConfigurationWrite';target=$instance} | ConvertTo-Json -Compress)
        $review = Invoke-BookmarkTest "$endpoint/preview" ($Intent | ConvertTo-Json -Depth 12 -Compress) | ConvertFrom-Json -DateKind String
        if ($review.siteId -cne 'published' -or $review.expectedRevision -cne $Intent.expectedRevision -or
            [guid]$review.operationId -eq [guid]::Empty) { throw 'Review mismatch.' }
        return @{intent=$Intent;review=$review;confirmed=$true}
    }
    function Restart-PublicationServer {
        $before = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId
        Restart-Service -Name RelaxKonOSServer
        Wait-PublicationServer $before
    }
    function Wait-PublicationServer([int]$before) {
        $limit = [DateTime]::UtcNow.AddSeconds(60)
        while ($true) {
            try { Assert-TestListener; Assert-Health; break }
            catch { if ([DateTime]::UtcNow -ge $limit) { throw }; Start-Sleep -Milliseconds 500 }
        }
        if ($before -eq (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId -or
            (Get-Process nginx -ErrorAction SilentlyContinue)) { throw 'Expected Core restart only.' }
        Connect-NginxTest
    }
    $empty = Read-Publication
    if ($empty.records.Count -ne 0 -or $empty.revision -cnotmatch '^[a-f0-9]{64}$' -or $empty.pendingOperationId -or
        !(Test-Path -LiteralPath $directory -PathType Container)) { throw 'Missing initial graph.' }
    Write-Output 'PASS WindowsSystem fresh managed Nginx graph with empty records and a full revision'
    $site = @{id='published'; name='Managed'; bindings=@(@{domain='published.example.test';port=18085}); rootPath="$nginx\html"}
    $create = Review-Publication @{expectedRevision=$empty.revision;definition=$site}
    $result = Invoke-BookmarkTest "$endpoint/commit" ($create | ConvertTo-Json -Depth 12 -Compress) | ConvertFrom-Json -DateKind String
    $snapshot = Read-Publication
    if ($result.operationId -cne $create.review.operationId -or $snapshot.records.Count -ne 1 -or
        $snapshot.records[0].updatedAt -cne $result.record.updatedAt -or $snapshot.revision -ceq $empty.revision -or
        (Read-Publication "$endpoint/operations/$($result.operationId)").outcome -cne 'committed') { throw 'Create not proven.' }
    Write-Output 'PASS WindowsSystem stopped managed Nginx create, configuration test, record and scoped receipt'
    if ($ExerciseNginxWithdrawalRecoveryOnly) { return }
    # Kill only this disposable VM's pinned Core after the replacement is
    # visible and before nginx -t can seal a new metadata checkpoint.
    $previous = (Get-FileHash -LiteralPath $config).Hash
    $oldRecords = (Get-FileHash -LiteralPath $metadata).Hash
    $proposal = $site.Clone()
    $proposal.expectedUpdatedAt = $snapshot.records[0].updatedAt
    $proposal.bindings = @(@{domain='published.example.test';port=18087})
    $attempt = Review-Publication @{expectedRevision=$snapshot.revision;definition=$proposal}
    $interrupted = [guid]$attempt.review.operationId
    $proof = "$endpoint/operations/$interrupted"
    $backup = "$config.rollback"
    $stage = "$directory\sites.$($interrupted.ToString('N')).stage"
    if ((Test-Path -LiteralPath $backup) -or (Test-Path -LiteralPath $stage)) { throw 'Unexpected interrupted state.' }
    $core = Get-Process -Id (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId
    $null = $core.Handle
    Assert-TestListener
    if ($core.HasExited -or !$core.Path.StartsWith("$program\",[StringComparison]::OrdinalIgnoreCase)) { throw 'Wrong service image.' }
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $handler.UseProxy = $false
    $client = [Net.Http.HttpClient]::new($handler)
    $body = [Net.Http.StringContent]::new(($attempt | ConvertTo-Json -Depth 12 -Compress),[Text.Encoding]::UTF8,'application/json')
    try {
        $client.DefaultRequestHeaders.Add('Authorization',$headers.Authorization)
        $client.Timeout = [TimeSpan]::FromSeconds(20)
        $deadline = [Diagnostics.Stopwatch]::StartNew()
        $request = $client.PostAsync("http://127.0.0.1:$port/api/v1.0/$endpoint/commit",$body)
        while (!$request.IsCompleted -and $deadline.Elapsed.TotalSeconds -lt 20) {
            if ([IO.File]::Exists($backup) -and [IO.File]::Exists($config)) {
                $core.Kill()
                break
            }
            [Threading.Thread]::Sleep(1)
        }
        if (!$core.WaitForExit(5000) -or !(Test-Path -LiteralPath $stage) -or
            (Get-FileHash -LiteralPath $backup).Hash -cne $previous -or (Get-FileHash -LiteralPath $config).Hash -ceq $previous -or
            (Get-FileHash -LiteralPath $metadata).Hash -cne $oldRecords) { throw 'Missed configuration switch.' }
    } finally { $client.Dispose(); $body.Dispose() }
    Write-Output 'PASS WindowsSystem Core killed after managed config promotion with original rollback, switched bytes, staged candidate and untouched metadata'
    $service = Get-Service RelaxKonOSServer
    if ($service.Status -eq 'Stopped') { Start-Service -Name RelaxKonOSServer }
    Wait-PublicationServer $core.Id
    $blocked = Read-Publication
    if ((Read-Publication $proof).outcome -cne 'unconfirmed' -or $blocked.pendingOperationId -ne $interrupted -or
        $blocked.revision -cne $snapshot.revision -or (Get-FileHash -LiteralPath $metadata).Hash -cne $oldRecords -or
        (Get-FileHash -LiteralPath $config).Hash -cne $previous -or
        (Get-ChildItem -LiteralPath $directory -Force | Where-Object Name -Match '\.(stage|rollback)$')) {
        throw 'Interrupted publication did not restore the reviewed graph.'
    }
    $null = Invoke-BookmarkTest 'privileged/elevation' (@{capability='NginxConfigurationWrite';target=$instance} | ConvertTo-Json -Compress)
    $confirm = @{confirmed=$true;expectedRevision=$blocked.revision} | ConvertTo-Json -Compress
    $ack = Invoke-BookmarkTest "$proof/acknowledge" $confirm | ConvertFrom-Json
    if ($ack.outcome -cne 'acknowledged' -or $ack.operationId -ne $interrupted -or (Read-Publication).pendingOperationId) {
        throw 'Acknowledgement failed.'
    }
    Write-Output 'PASS WindowsSystem stopped pre-reload rollback restores prior revision and bytes, clears stages and awaits explicit acknowledgement'
    foreach ($withdraw in @($false,$true)) {
        $intent = @{expectedRevision=$snapshot.revision}
        if ($withdraw) {
            $intent.withdrawId = 'published'
            $intent.withdrawUpdatedAt = $snapshot.records[0].updatedAt
        } else {
            $site.name = 'Updated'
            $site.bindings[0].port = 18086
            $site.expectedUpdatedAt = $snapshot.records[0].updatedAt
            $intent.definition = $site
        }
        $change = Review-Publication $intent
        $id = [guid]$change.review.operationId
        $proof = "$endpoint/operations/$id"
        $stage = "$directory\sites.$($id.ToString('N')).stage"
        $old = (Get-FileHash -LiteralPath $metadata).Hash
        $held = [IO.File]::Open($metadata,'Open','Read','Read')
        try { $null = Invoke-BookmarkTest "$endpoint/commit" ($change | ConvertTo-Json -Depth 12 -Compress) 422 }
        finally { $held.Dispose() }
        if ((Get-FileHash -LiteralPath $metadata).Hash -cne $old -or (Read-Publication $proof).outcome -cne 'unconfirmed' -or
            (Read-Publication).pendingOperationId -ne $id -or (Test-Path -LiteralPath $config) -eq $withdraw) { throw 'Missing recovery state.' }
        $candidate = (Get-FileHash -LiteralPath $stage).Hash
        if (!$withdraw) { $stamp = (Get-Item -LiteralPath $config).LastWriteTimeUtc; $digest = (Get-FileHash -LiteralPath $config).Hash }
        Write-Output "PASS WindowsSystem stopped Nginx metadata lock after config switch preserves old records and unconfirmed receipt withdraw=$withdraw"
        Restart-PublicationServer
        $snapshot = Read-Publication
        $receipt = Read-Publication $proof
        if ($receipt.operationId -ne $id -or $receipt.outcome -cne 'committed' -or $receipt.withdrawn -ne $withdraw -or
            $snapshot.pendingOperationId -or !$snapshot.revision -or $snapshot.revision -ceq $intent.expectedRevision -or
            (Get-FileHash -LiteralPath $metadata).Hash -cne $candidate -or
            (Get-ChildItem -LiteralPath $directory -Force | Where-Object Name -Match '\.(stage|rollback)$') -or
            (Test-Path -LiteralPath $config) -eq $withdraw) { throw 'Incomplete recovery.' }
        if ($withdraw) {
            if ($snapshot.records.Count -or $receipt.updatedAt) { throw 'Stale publication.' }
        } elseif ($snapshot.records.Count -ne 1 -or $snapshot.records[0].name -cne 'Updated' -or
            $snapshot.records[0].updatedAt -cne $receipt.updatedAt -or $snapshot.records[0].bindings[0].port -ne 18086 -or
            (Get-Item -LiteralPath $config).LastWriteTimeUtc -ne $stamp -or (Get-FileHash -LiteralPath $config).Hash -cne $digest) {
            throw 'Unexpected restored record or rewritten configuration.'
        }
        Write-Output "PASS WindowsSystem Core restart and fresh login recovered exact staged metadata and original operation without starting Nginx withdraw=$withdraw"
    }
}

function Start-NginxPublication([string]$endpoint, [string]$directory, [string]$change, [int]$bindingPort) {
    $prior = Invoke-BookmarkTest $endpoint '' 200 GET | ConvertFrom-Json -DateKind String
    $first = $change -eq 'create'
    $file = "$directory\published.conf"
    $metadata = "$directory\sites.json"
    if (!$prior.revision -or $prior.pendingOperationId -or
        ($first -and ($prior.records.Count -or (Test-Path -LiteralPath $file) -or (Test-Path -LiteralPath $metadata))) -or
        (!$first -and ($prior.records.Count -ne 1 -or $prior.records[0].id -cne 'published'))) {
        throw 'Missing reviewed publication or unexpected previous state.'
    }
    $intent = @{expectedRevision=$prior.revision}
    if ($change -eq 'withdraw') {
        $intent.withdrawId = 'published'
        $intent.withdrawUpdatedAt = $prior.records[0].updatedAt
    } else {
        $intent.definition = @{id='published';name=$change;rootPath="$nginx\html\$change"
            bindings=@(@{domain='published.example.test';port=$bindingPort})}
        if ($ExerciseNginxCertificatePublicationOnly) {
            $intent.definition.httpsEnabled = $true
            $intent.definition.certificateId = $siteLeaves[$change].id
        }
        if (!$first) { $intent.definition.expectedUpdatedAt = $prior.records[0].updatedAt }
    }
    $null = Invoke-BookmarkTest 'privileged/elevation' (@{capability='NginxConfigurationWrite';target=$instance} | ConvertTo-Json -Compress)
    $review = Invoke-BookmarkTest "$endpoint/preview" ($intent | ConvertTo-Json -Depth 12 -Compress) | ConvertFrom-Json -DateKind String
    $id = [guid]$review.operationId
    if ($id -eq [guid]::Empty -or $review.siteId -cne 'published' -or $review.expectedRevision -cne $prior.revision) {
        throw 'Wrong publication review.'
    }
    $draft = @{
        Id=$id; Revision=$prior.revision; Port=$bindingPort
        Stage="$directory\sites.$($id.ToString('N')).stage"
        PriorConfig=$(if (!$first) { (Get-FileHash -LiteralPath $file).Hash })
        PriorRecords=$(if (!$first) { (Get-FileHash -LiteralPath $metadata).Hash })
    }
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $handler.UseProxy = $false
    $client = [Net.Http.HttpClient]::new($handler)
    try {
        $payload = @{intent=$intent;review=$review;confirmed=$true} | ConvertTo-Json -Depth 12 -Compress
        $draft.Body = [Net.Http.StringContent]::new($payload, [Text.Encoding]::UTF8, 'application/json')
        $client.DefaultRequestHeaders.Add('Authorization',$headers.Authorization)
        $client.Timeout = [TimeSpan]::FromSeconds(30)
        Assert-TestListener
        $draft.Request = $client.PostAsync("http://127.0.0.1:$port/api/v1.0/$endpoint/commit",$draft.Body)
        $draft.Client = $client
        return $draft
    } catch { $client.Dispose(); throw }
}

function Assert-NginxPublication([string]$endpoint, [string]$directory, $draft, [string]$change, [string]$candidateHash, [string]$configDigest) {
    $removed = $change -eq 'withdraw'
    $receipt = Invoke-BookmarkTest "$endpoint/operations/$($draft.Id)" '' 200 GET | ConvertFrom-Json -DateKind String
    $current = Invoke-BookmarkTest $endpoint '' 200 GET | ConvertFrom-Json -DateKind String
    if ($receipt.operationId -ne $draft.Id -or $receipt.outcome -cne 'committed' -or $receipt.withdrawn -ne $removed -or
        $current.pendingOperationId -or !$current.revision -or $current.revision -ceq $draft.Revision -or
        (Test-Path -LiteralPath "$directory\published.conf") -eq $removed -or
        (Get-ChildItem -LiteralPath $directory -Force | Where-Object Name -Match '\.(stage|rollback)$') -or
        (Get-FileHash -LiteralPath "$directory\sites.json").Hash -cne $candidateHash) {
        throw 'Interrupted publication did not commit the exact candidate.'
    }
    if ($removed) {
        if ($current.records.Count -or $receipt.updatedAt) { throw 'Unexpected remaining record.' }
    } elseif ($current.records.Count -ne 1 -or $current.records[0].id -cne 'published' -or
        $current.records[0].name -cne $change -or $current.records[0].updatedAt -cne $receipt.updatedAt -or
        $current.records[0].bindings[0].port -ne $draft.Port -or
        (Get-FileHash -LiteralPath "$directory\published.conf").Hash -cne $configDigest) {
        throw 'Recovered publication does not match the staged site.'
    }
    Write-Output "PASS WindowsSystem $change receipt committed after Core restart with exact staged records, changed revision, no pending operation or rollback files"
}

function Test-ManagedNginxUninstall {
    $baseRoot = if ($personalNginx) { Join-Path $env:ProgramFiles ('RelaxKonOS-Personal\' + $identity.User.Value) } else { $data }
    $nginx = Join-Path $baseRoot 'webserver\nginx'
    $saved = Join-Path $PSScriptRoot 'retained-nginx'
    $external = Join-Path $receiptRoot 'component-cleanup.json'
    $marker = [guid]::NewGuid().ToString('N')
    function Check-Site([string]$root, [bool]$installed) {
        if ((Get-Item -LiteralPath $root -Force).Attributes -band [IO.FileAttributes]::ReparsePoint -or
            (Get-ChildItem -LiteralPath $root -Recurse -Force -Attributes ReparsePoint) -or
            [IO.File]::ReadAllText((Join-Path $root 'html\fixture.txt')) -cne $marker -or
            (Get-FileHash -LiteralPath (Join-Path $root 'conf\nginx.conf')).Hash -cne $configHash -or
            (Test-Path -LiteralPath (Join-Path $root 'nginx.exe')) -ne $installed) { throw 'Unexpected Nginx data.' }
        if ($installed -and (Get-FileHash -LiteralPath (Join-Path $root 'nginx.exe')).Hash -ne
            'fb41500aa2508f3d9f791e0888c75cacdbf21cd904826ae42a577e762e5858f5') { throw 'Wrong Nginx program.' }
    }
    function Check-PurgeRefused {
        Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} 'purge-blocked retained=webserver.nginx. Data was preserved.'
    }
    function Set-ReceiptConflict([bool]$enable) {
        # A prior online removal owns the only receipt. Force the next INSERT (after DELETE)
        # to fail inside the real repository transaction without changing any production path.
        Assert-NginxIdentity
        $path = Join-Path $data 'server\relaxkonos.db'
        foreach ($entry in $data,"$data\server",$path) {
            if ((Get-Item -LiteralPath $entry -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Unexpected linked fixture.'
            }
        }
        $db = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$path;Mode=ReadWrite;Pooling=False")
        try {
            $db.Open()
            $tx = $db.BeginTransaction()
            try {
                $sql = $db.CreateCommand()
                $sql.Transaction = $tx
                $sql.CommandText = 'SELECT COUNT(*) FROM bookmark_removal_receipts'
                if ($sql.ExecuteScalar() -ne 1) { throw 'Unexpected number of completed removals.' }
                $ddl = 'CREATE UNIQUE INDEX rk_acceptance_bookmark_conflict ON bookmark_removal_receipts(user_id)'
                if ($enable) { $sql.CommandText = $ddl }
                else {
                    $sql.CommandText = "SELECT sql FROM sqlite_schema WHERE type='index' AND name='rk_acceptance_bookmark_conflict'"
                    if ($sql.ExecuteScalar() -cne $ddl) { throw 'Test constraint changed.' }
                    $sql.CommandText = 'DROP INDEX rk_acceptance_bookmark_conflict'
                }
                [void]$sql.ExecuteNonQuery()
                $tx.Commit()
            } finally { $tx.Dispose() }
        } finally { $db.Dispose() }
    }
    function Connect-NginxTest {
        $headers.Clear()
        $body = @{identifier=$accountName; password=$credential.GetNetworkCredential().Password; deviceName='P5-Nginx'; clientPlatform='windows'; clientVersion='1.0.0'}
        $login = Invoke-BookmarkTest 'auth/login' ($body | ConvertTo-Json -Compress) | ConvertFrom-Json
        $headers.Authorization = 'Bearer ' + $login.tokens.accessToken
    }
    function Assert-NginxIdentity {
        $current = Read-Identity
        if ($current.Count -ne $original.Count) { throw 'Identity fields changed.' }
        for ($i=0; $i -lt $original.Count; $i++) {
            if ($current[$i] -cne $original[$i]) { throw 'Identity changed on reinstall.' }
        }
    }
    Connect-NginxTest
    if ($ExerciseNginxRetentionOnly -or $personalNginx) {
        $storage = Split-Path -Parent $nginx
        if ((Test-Path -LiteralPath $storage) -or (Invoke-BookmarkTest 'webservers/nginx/retained' '' 200 GET) -cne '[]' -or
            (Test-Path -LiteralPath $storage)) { throw 'Expected empty inventory without creating managed storage.' }
        Write-Output "PASS $modeLabel empty authenticated Nginx inventory before the first install, no directory created"
    }
    $null = Invoke-BookmarkTest 'privileged/elevation' '{"capability":"NginxInstall","target":"nginx"}'
    Assert-TestListener
    $http = @{Headers=$headers;TimeoutSec=60;MaximumRedirection=0;NoProxy=$true;SkipHttpErrorCheck=$true;Method='POST'}
    $base = "http://127.0.0.1:$port/api/v1.0/installations"
    if ($nginxClient -or $personalNginx) {
        $client = Open-RecordFixtureClient
        $form = [Net.Http.MultipartFormDataContent]::new()
        try {
            $form.Add([Net.Http.ByteArrayContent]::new([IO.File]::ReadAllBytes($nginxArchive)), 'package', 'nginx-1.30.6.zip')
            $response = $client.PostAsync('installations/Nginx/package',$form).GetAwaiter().GetResult()
            try {
                if ([int]$response.StatusCode -ne 200) { throw 'Pinned upload failed.' }
                $reference = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
            } finally { $response.Dispose() }
        } finally { $form.Dispose(); $client.Dispose() }
        $headers['Idempotency-Key'] = [guid]::NewGuid().ToString('N')
        $request = @{confirmed=$true; version='1.30.6'; fileReferenceId=$reference.id} | ConvertTo-Json -Compress
        $operation = [guid](Invoke-BookmarkTest 'installations/Nginx/Install' $request 202 | ConvertFrom-Json).operationId
    } else {
        $upload = Invoke-WebRequest @http -Uri "$base/Nginx/package" -Form @{package=Get-Item -LiteralPath $nginxArchive}
        if ($upload.StatusCode -ne 200) { throw "Nginx upload status $($upload.StatusCode)" }
        $reference = $upload.Content | ConvertFrom-Json
        $headers['Idempotency-Key'] = [guid]::NewGuid().ToString('N')
        $request = @{confirmed=$true; version='1.30.6'; fileReferenceId=$reference.id} | ConvertTo-Json -Compress
        Assert-TestListener
        $started = Invoke-WebRequest @http -Uri "$base/Nginx/Install" -Body $request -ContentType 'application/json'
        if ($started.StatusCode -ne 202) { throw "Nginx start status $($started.StatusCode)" }
        $operation = [guid]($started.Content | ConvertFrom-Json).operationId
    }
    $headers.Remove('Idempotency-Key')
    function Assert-NginxOperation([guid]$operation) {
        $limit = [DateTime]::UtcNow.AddSeconds(100)
        do {
            Start-Sleep -Milliseconds 500
            $status = Invoke-BookmarkTest "installations/$operation" '' 200 GET | ConvertFrom-Json
        } while ($status.state -in 'Queued','Running' -and [DateTime]::UtcNow -lt $limit)
        if ($status.state -ne 'Succeeded' -or $status.operationId -ne "$operation" -or $status.service -ne 'Nginx') {
            if ($status.problemCode -cmatch '^[a-z._]{1,80}$') { throw "Nginx operation failed $($status.problemCode)" }
            throw 'Nginx operation did not complete.'
        }
    }
    function Request-RetainedGrant {
        $review = Invoke-BookmarkTest "$api/$id/uninstall/review" '' | ConvertFrom-Json
        if ($review.target.id -ne $id -or $review.target.revision -cne $witness.Tree.Revision -or
            $review.target.files -ne $witness.Tree.Files -or $review.target.bytes -ne $witness.Tree.Bytes) { throw 'Wrong review.' }
        $route = "$api/$id/uninstall/authorize"
        $body = @{review=$review;confirmed=$false}
        Invoke-BookmarkTest $route ($body | ConvertTo-Json -Depth 5 -Compress) 400
        $body.confirmed = $true
        $valid = $body | ConvertTo-Json -Depth 5 -Compress
        $review.target.files++
        Invoke-BookmarkTest $route ($body | ConvertTo-Json -Depth 5 -Compress) 400
        $grant = Invoke-BookmarkTest $route $valid | ConvertFrom-Json
        if ($grant.id -ne $id -or $grant.planId -cne $review.planId -or
            $grant.authorizationId -cnotmatch ('\Angx-' + $id.ToString('N') + '-[a-f0-9]{64}\z')) { throw 'Wrong grant.' }
        return $grant
    }
    function Get-ReviewedNginxGrants {
        $entries = @(Invoke-BookmarkTest $api '' 200 GET | ConvertFrom-Json)
        if ($entries.Count -ne 1 -or $entries[0].id -ne $id -or $entries[0].revision -cne $witness.Tree.Revision) {
            throw 'Wrong retained inventory.'
        }
        $first = Request-RetainedGrant
        Invoke-BookmarkTest "$api/uninstall/revoke" (@{authorizationId=$first.authorizationId}|ConvertTo-Json -Compress) 204
        $null = Assert-Blocked @{NginxRetentionAuthorization=$first.authorizationId} $denied
        $accepted = Request-RetainedGrant
        return $first, $accepted
    }
    function Assert-RetainedNginxReceipt {
        Assert-Blocked $flags $denied
        Invoke-BookmarkTest "$api/uninstall/receipts/$($first.planId)" '' 404 GET
        $receipt = Invoke-BookmarkTest "$api/uninstall/receipts/$($accepted.planId)" '' 200 GET | ConvertFrom-Json
        if ($receipt.id -ne $id -or $receipt.revision -cne $witness.Tree.Revision -or $receipt.planId -cne $accepted.planId -or
            (Invoke-BookmarkTest $api '' 200 GET) -cne '[]') { throw 'Missing Nginx removal receipt.' }
    }
    function Test-RetainedInterruption {
        $journal = Join-Path (Split-Path -Parent $retained) ('nginx-removing-' + $id.ToString('N') + '.json')
        $record = Join-Path $retained '.helper-retained.json'
        Add-Type -TypeDefinition @'
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
public static class RetainedTreeLock {
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, System.IntPtr sa,
        uint disposition, uint flags, System.IntPtr template);
    public static SafeFileHandle Open(string path, bool personal) {
        // FILE_READ_ATTRIBUTES alone does not participate in Windows share checks.
        var held = CreateFileW(path, 0x80000000, 3, System.IntPtr.Zero, 3, 0x02200000, System.IntPtr.Zero);
        // The ordinary owner has no DELETE permission. Only the elevated
        // removal and its exact partial receipt can prove the conflict there.
        if (held.IsInvalid || personal) return held;
        using (var probe = CreateFileW(path, 0x10080, 3, System.IntPtr.Zero, 3, 0x02200000, System.IntPtr.Zero)) {
            var error = Marshal.GetLastWin32Error();
            if (!probe.IsInvalid || error != 32) {
                held.Dispose();
                throw new System.InvalidOperationException("Expected a deletion sharing violation.");
            }
        }
        return held;
    }
}
'@
        function Invoke-RetainedInterruption([string]$lockedPath, [hashtable]$choice) {
            $expectedCode = 'uninstall.system_nginx_removal_uncertain'
            if ($personalNginx) {
                $expectedCode = 'uninstall.user_nginx_removal_uncertain'
                $beforeLock = Get-PersonalRecordProcess
                $null = $beforeLock.Handle
                $helperId = (Get-CimInstance Win32_Service -Filter "Name='$($services[0])'").ProcessId
                if (!$helperId) { throw 'Missing personal Helper before Nginx lock.' }
            }
            $held = [RetainedTreeLock]::Open($lockedPath, $personalNginx)
            if ($held.IsInvalid) { throw 'Expected a non-deleting test handle.' }
            $records = [Collections.Generic.List[string]]::new()
            $failure = $null
            try {
                & $uninstall @options @choice -ExpectedInstallationId $original[0] | ForEach-Object {
                    if ("$_" -clike 'uninstall-execution *') { $records.Add($_) }
                }
            } catch { $failure = $_ } finally { $held.Dispose() }
            if ($failure.Exception.Message -cne 'Business removal failed. Check the execution and record receipts.' -or
                $records.Count -ne 1) {
                if ($failure) { throw $failure }
                throw 'Missing interrupted removal receipt.'
            }
            $failed = $records[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
            if ($failed.succeeded -or !$failed.recoveryMaterialPreserved -or $failed.failed.Count -ne 1 -or
                $failed.failed[0].stage -cne 'ProcessExplicitBusinessData' -or
                $failed.failed[0].targetId -cne ('webserver.nginx-retained.' + $id.ToString('N')) -or
                $failed.failed[0].errorCode -cne $expectedCode -or
                (!$personalNginx -and ($failed.notExecuted.targetId -join ',') -cne 'executor.guardian,platform.binaries') -or
                (Test-Path "$program\uninstall-retry.dpapi") -or !(Test-Path -LiteralPath $journal)) {
                throw 'Interrupted removal boundary not preserved.'
            }
            if ($personalNginx) {
                Assert-PersonalBusinessStop $failed $beforeLock $helperId
                . (Join-Path $program 'deployment\windows\RelaxKonOSPersonalRuntime.ps1')
                Start-PersonalServer $program $data
            } else {
                foreach ($name in $services) {
                    if ((Get-Service -Name $name).Status -ne 'Stopped') { throw 'Expected stopped service registrations.' }
                }
                foreach ($name in $services) { Start-Service -Name $name }
            }
            for ($i=0; $i -lt 60; $i++) {
                try { Assert-Health; break } catch { Start-Sleep -Milliseconds 500 }
            }
            Assert-Health
            Assert-NginxIdentity
            Connect-NginxTest
            Assert-Blocked $choice $denied
            if ($personalNginx) {
                $core = Get-PersonalRecordProcess
                $PSNativeCommandUseErrorActionPreference = $false
                $probe = @(& $core.Path 'check-data-purge' (Join-Path $data 'server') 2>$null)
                if ($LASTEXITCODE -ne 66 -or $probe.Count -ne 1 -or
                    $probe[0] -cne 'purge-blocked unresolved=webserver.nginx') {
                    throw 'Pending personal Nginx journal did not block purge.'
                }
            }
        }
        function Get-RetainedRetry([bool]$committed) {
            $inventory = @(Invoke-BookmarkTest $api '' 200 GET | ConvertFrom-Json)
            $recovery = $inventory[0].recovery
            if ($inventory.Count -ne 1 -or $inventory[0].id -ne $id -or
                $recovery.originalPlanId -cne $accepted.planId -or $recovery.receiptCommitted -ne $committed -or
                $recovery.digest -cnotmatch '\A[A-F0-9]{64}\z') { throw 'Unexpected recovery scope.' }
            if ($committed) {
                $done = Invoke-BookmarkTest "$api/uninstall/receipts/$($accepted.planId)" '' 200 GET | ConvertFrom-Json
                if ($done.id -ne $id -or $done.revision -cne $witness.Tree.Revision) { throw 'Missing committed receipt.' }
            } else { Invoke-BookmarkTest "$api/uninstall/receipts/$($accepted.planId)" '' 404 GET }
            $next = Request-RetainedGrant
            if ($next.planId -ceq $accepted.planId -or $next.authorizationId -ceq $accepted.authorizationId) {
                throw 'Recovery must require a fresh grant.'
            }
            if ($next.authorizationId -ceq $flags.NginxRetentionAuthorization) { throw 'Reused recovery grant.' }
            $flags.NginxRetentionAuthorization = $next.authorizationId
        }

        Invoke-RetainedInterruption (Join-Path $retained 'logs') $flags
        if ((Test-Path -LiteralPath $sample) -or !(Test-Path -LiteralPath $record)) { throw 'Wrong partial state.' }
        Get-RetainedRetry $false
        if ($personalNginx) {
            Write-Output 'PASS WindowsUser partial Nginx removal kept the witness, original Helper and pending journal, refused replay and purge'
        } else {
            $added = Join-Path $retained 'new-after-interruption.txt'
            [IO.File]::WriteAllText($added, $marker)
            try {
                Assert-Blocked $flags $denied
                if ([IO.File]::ReadAllText($added) -cne $marker) { throw 'New file changed.' }
            } finally { [IO.File]::Delete($added) }
            Write-Output 'PASS WindowsSystem interrupted Nginx directory removal preserved evidence, rejected old grant and protected newly added file'
        }
        Invoke-RetainedInterruption $retained $flags
        if (!(Test-Path -LiteralPath $retained) -or (Get-ChildItem -LiteralPath $retained -Force)) { throw 'Expected empty original root.' }
        Get-RetainedRetry $false
        if ($personalNginx) {
            Write-Output 'PASS WindowsUser original empty root retained, original plan uncommitted, refused replay and purge'
        } else {
            $aside = Join-Path $PSScriptRoot 'empty-original'
            [IO.Directory]::Move($retained,$aside)
            try {
                [IO.Directory]::CreateDirectory($retained) | Out-Null
                Assert-Blocked $flags $denied
                if (!(Test-Path -LiteralPath $retained)) { throw 'Replacement directory removed.' }
                [IO.Directory]::Delete($retained, $false)
            } finally { [IO.Directory]::Move($aside,$retained) }
            Write-Output 'PASS WindowsSystem empty Nginx root recovery refused same-name replacement and original plan remained uncommitted'
        }
        Invoke-RetainedInterruption $journal $flags
        if (Test-Path -LiteralPath $retained) { throw 'Directory retained after receipt commit.' }
        Get-RetainedRetry $true
        if (!$personalNginx) { Check-PurgeRefused }
        Write-Output "PASS $modeLabel journal lock preserved original Nginx receipt, refused replay and blocked purge before reconciliation"
    }
    Assert-NginxOperation $operation
    if ($personalNginx) {
        # The owner has read access to configuration, but no data access to site files.
        if ((Get-FileHash -LiteralPath "$nginx\nginx.exe").Hash -ine
            'fb41500aa2508f3d9f791e0888c75cacdbf21cd904826ae42a577e762e5858f5') { throw 'Wrong personal Nginx binary.' }
        $configHash = (Get-FileHash -LiteralPath "$nginx\conf\nginx.conf").Hash
        function Get-IndexLength([string]$Tree) {
            $index = @(Get-ChildItem -LiteralPath (Join-Path $Tree 'html') -Filter 'index.html' -File -Force)
            if ($index.Count -ne 1 -or $index[0].Length -le 0 -or $index[0].Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Missing protected sample site.'
            }
            return $index[0].Length
        }
        $indexLength = Get-IndexLength $nginx
        $sampleHash = (Get-FileHash -LiteralPath "$nginx\conf\mime.types").Hash
        $headers['Idempotency-Key'] = [guid]::NewGuid().ToString('N')
        $removal = [guid](Invoke-BookmarkTest 'installations/Nginx/Uninstall' '{"confirmed":true}' 202 | ConvertFrom-Json).operationId
        $headers.Remove('Idempotency-Key')
        Assert-NginxOperation $removal
        $folders = @(Get-ChildItem -LiteralPath $storage -Force)
        if ((Test-Path -LiteralPath $nginx) -or $folders.Count -ne 1 -or !$folders[0].PSIsContainer -or
            $folders[0].Attributes -band [IO.FileAttributes]::ReparsePoint -or
            $folders[0].Name -cnotmatch '^nginx-retained-[0-9a-f]{32}$') { throw 'Wrong personal retained tree.' }
        $retained = $folders[0].FullName
        $sample = Join-Path $retained 'conf\mime.types'
        if ((Test-Path -LiteralPath "$retained\nginx.exe") -or
            (Get-FileHash -LiteralPath "$retained\conf\nginx.conf").Hash -cne $configHash -or
            (Get-FileHash -LiteralPath $sample).Hash -cne $sampleHash -or (Get-IndexLength $retained) -ne $indexLength) {
            throw 'Personal retained site changed.'
        }
        Write-Output 'PASS WindowsUser pinned Nginx installed and removed online, sample site and configuration retained without binary'
        $id = [guid]::ParseExact($folders[0].Name.Substring('nginx-retained-'.Length),'N')
        $witness = Get-Content -LiteralPath "$retained\.helper-retained.json" -Raw | ConvertFrom-Json
        if ($witness.Id -ne $id -or $witness.Tree.Files -lt 2 -or $witness.Tree.Bytes -le 0 -or
            $witness.Tree.Revision -cnotmatch '\A[A-F0-9]{64}\z') { throw 'Invalid personal Nginx witness.' }
        $api = 'webservers/nginx/retained'
        $denied = 'Business approval or purge blocked.'
        $first, $accepted = Get-ReviewedNginxGrants
        $flags = @{NginxRetentionAuthorization=$accepted.authorizationId}
        Assert-Blocked @{NginxRetentionAuthorization=$accepted.authorizationId;RemoveData=$true;ConfirmRemoveData=$true} 'Invalid retained Nginx approval or uninstall mode.'
        Write-Output 'PASS WindowsUser rejected unconfirmed, altered and revoked plans and mixed purge before stop'
        # Never dispatch a removal to test a sharing conflict. A protected file
        # may allow a second reader even if the owner requested FileShare.None.
        $core = Get-PersonalRecordProcess
        $locked = $null
        try {
            if ($WaitForNginxReader) {
                if (Test-ReadSharingViolation $sample) { throw 'Unexpected prior reader.' }
                $beforeHelper = (Get-CimInstance Win32_Service -Filter "Name='$($services[0])'").ProcessId
                if (!$beforeHelper) { throw 'Missing personal Helper.' }
                Write-Output 'READY WindowsUser waiting for exclusive MIME reader'
                for ($attempt=0; $attempt -lt 240 -and !(Test-ReadSharingViolation $sample); $attempt++) {
                    Start-Sleep -Milliseconds 250
                }
            } elseif (!(Test-ReadSharingViolation $sample)) { $locked = [IO.File]::Open($sample,'Open','Read','None') }
            if (Test-ReadSharingViolation $sample) {
                $PSNativeCommandUseErrorActionPreference = $false
                $check = @(& $core.Path 'check-business-uninstall' (Join-Path $data 'server') $accepted.authorizationId 'retain' $Mode 2>$null)
                if ($LASTEXITCODE -ne 66 -or $check.Count -ne 1 -or $check[0] -cne 'business-check-blocked' -or
                    !(Test-ReadSharingViolation $sample) -or $core.HasExited) { throw 'Wrong locked configuration preflight.' }
                Write-Output 'PASS WindowsUser locked Nginx configuration refused by read-only preflight before stop'
            } else {
                if ($WaitForNginxReader) { throw 'External reader did not block the MIME file.' }
                Write-Output 'SKIP WindowsUser Nginx locked preflight because a second reader succeeded'
            }
        } finally { if ($locked) { $locked.Dispose() } }
        for ($attempt=0; $attempt -lt 60 -and (Test-ReadSharingViolation $sample); $attempt++) { Start-Sleep -Milliseconds 500 }
        if (Test-ReadSharingViolation $sample) { throw 'Configuration still locked.' }
        if ($WaitForNginxReader) {
            $check = @(& $core.Path 'check-business-uninstall' (Join-Path $data 'server') $accepted.authorizationId 'retain' $Mode 2>$null)
            if ($LASTEXITCODE -ne 0 -or $check.Count -ne 1 -or $check[0] -cne 'business-check-ok' -or
                (Get-FileHash -LiteralPath $sample).Hash -cne $sampleHash -or $core.HasExited -or
                (Get-PersonalRecordProcess).Id -ne $core.Id -or
                (Get-CimInstance Win32_Service -Filter "Name='$($services[0])'").ProcessId -ne $beforeHelper) {
                throw 'Unexpected personal preflight after release.'
            }
            Assert-Health
            Write-Output 'PASS WindowsUser original grant accepted after release, MIME hash, Helper and Core unchanged'
        }
        if ($ExerciseNginxRecoveryOnly) { Test-RetainedInterruption }
        $result = Invoke-Removal $flags
        Assert-PersonalRecordRemoval $result $false @(('webserver.nginx-retained.' + $id.ToString('N')))
        if ($result.completed[3].stage -cne 'ProcessExplicitBusinessData') { throw 'Wrong personal Nginx stage.' }
        Write-Output 'PASS WindowsUser approved retained tree removed at stage six and no Helper payload or journal remains'
        Install-Candidate
        Assert-NginxIdentity
        Connect-NginxTest
        Assert-RetainedNginxReceipt
        $last = Invoke-Removal @{RemoveData=$true;ConfirmRemoveData=$true}
        Assert-PersonalRecordRemoval $last $true @()
        if ($last.completed[-1].stage -cne 'CleanPlatformData' -or (Test-Path -LiteralPath $data)) { throw 'Personal purge incomplete.' }
        Write-Output 'PASS WindowsUser Nginx receipt after reinstall, revoked plan absent, spent code refused and final purge complete'
        return
    }
    function Test-PublicationDatabase([ValidateSet('seed','create','update','withdraw','removed')][string]$Step) {
        $database = "$data\server\relaxkonos.db"
        if ((Read-Identity)[0] -cne $original[0] -or
            ((Get-Item -LiteralPath $database -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-Content -LiteralPath $hostPath -Raw | ConvertFrom-Json).Storage.Provider -cne ' ') {
            throw 'Wrong temporary storage configuration.'
        }
        $access = if ($Step -eq 'seed') { 'ReadWrite' } else { 'ReadOnly' }
        $db = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$database;Mode=$access;Pooling=False")
        try {
            $db.Open()
            $query = $db.CreateCommand()
            $null = $query.Parameters.AddWithValue('@failed', [string]$siteLeaves.conflict.certificateId)
            $null = $query.Parameters.AddWithValue('@operation', [string]$siteLeaves.conflict.operationId)
            $query.CommandText = @"
SELECT count(*) FROM certificate_operations WHERE operation_id=@operation AND certificate_id=@failed
 AND state='Failed' AND problem_code='certificate.primary_domain_conflict' AND completed_at IS NOT NULL
"@
            if ($query.ExecuteScalar() -ne 1) { throw 'Missing rejected operation in SQLite.' }
            $query.Parameters.Clear()
            $query.CommandText = 'SELECT count(*) FROM certificate_records'
            $count = if ($Step -eq 'removed') { 0 } else { 2 }
            if ($query.ExecuteScalar() -ne $count) { throw 'Unexpected certificate count in SQLite.' }
            $query.CommandText = 'SELECT count(*) FROM nginx_certificate_bindings'
            $bound = $Step -in 'create','update'
            if ($query.ExecuteScalar() -ne [int]$bound) { throw 'Unexpected SQLite site binding count.' }
            if ($bound) {
                $null = $query.Parameters.AddWithValue('@instance', [string]$instance)
                $null = $query.Parameters.AddWithValue('@leaf', [string]$siteLeaves[$Step].id)
                $query.CommandText = @"
SELECT count(*) FROM nginx_certificate_bindings b JOIN certificate_records c ON c.certificate_id=b.certificate_id
 WHERE b.instance_id=@instance AND b.site_id='published' AND b.certificate_id=@leaf AND length(b.deployment_stamp)>0
"@
                if ($query.ExecuteScalar() -ne 1) { throw 'SQLite binding disagrees with the recovered certificate.' }
                $query.Parameters.Clear()
            }
            if ($Step -eq 'seed') {
                # Synthetic retry only. Self-signed material cannot dispatch an ACME renewal.
                $query.CommandText = @"
INSERT INTO certificate_renewal_attempts(attempt_id,certificate_id,operation_id,started_at,completed_at,problem_code,retry_after)
SELECT @attempt,certificate_id,@renew,@now,@now,'certificate.fixture_failure',@retry FROM certificate_records
WHERE certificate_id=@id AND NOT EXISTS (SELECT 1 FROM certificate_renewal_attempts)
"@
                $null = $query.Parameters.AddWithValue('@id', [string]$siteLeaves.create.id)
                $null = $query.Parameters.AddWithValue('@attempt', [guid]::NewGuid().ToString('D'))
                $null = $query.Parameters.AddWithValue('@renew', [guid]::NewGuid().ToString('D'))
                $null = $query.Parameters.AddWithValue('@now', [DateTimeOffset]::UtcNow.ToString('O'))
                $null = $query.Parameters.AddWithValue('@retry', $retryAt.ToString('O'))
                if ($query.ExecuteNonQuery() -ne 1) { throw 'Could not insert the isolated retry fixture.' }
            }
        } finally { $db.Dispose() }
        if ($Step -ne 'removed') {
            $info = Invoke-BookmarkTest "certificates/$($siteLeaves.create.id)" '' 200 GET | ConvertFrom-Json -DateKind String
            if ($info.renewal.automaticEnabled -or $info.renewal.consecutiveFailures -ne 1 -or
                [DateTimeOffset]::Parse($info.renewal.retryAfter) -ne $retryAt) { throw 'Lost synthetic renewal retry.' }
            Write-Output "PASS WindowsSystem blank provider $Step matched SQLite operation, certificate and binding rows plus synthetic retry via API"
        } else {
            Write-Output 'PASS WindowsSystem blank provider no certificate or binding rows after deletion, failed operation retained in SQLite'
        }
    }
    function Set-PublicationCertificates([switch]$Remove) {
        Assert-TestListener
        $handler = [Net.Http.HttpClientHandler]::new()
        $handler.UseProxy = $false
        $handler.AllowAutoRedirect = $false
        $http = [Net.Http.HttpClient]::new($handler)
        try {
            $http.BaseAddress = "http://127.0.0.1:$port/api/v1.0/"
            $http.DefaultRequestHeaders.Add('Authorization',$headers.Authorization)
            foreach ($key in 'create','update') {
                if (!$Remove) {
                    # The store enforces unique primary names. Both SAN sets cover the published host.
                    $siteLeaves[$key] = New-TestCertificate @("$key.example.test",'published.example.test')
                    continue
                }
                $expected = $siteLeaves[$key]
                $route = "certificates/$($expected.id)"
                $observed = Invoke-CertificateFixtureRequest GET $route
                $revision = $observed.deletionReview.revision
                if (!$revision -or $observed.fingerprintSha256 -cne $expected.fingerprintSha256) {
                    throw 'Wrong or still referenced certificate after withdrawal.'
                }
                Grant-Access CertificateDelete "$route/delete/$revision"
                $job = Invoke-CertificateFixtureRequest DELETE $route @{confirmed=$true;expectedRevision=$revision} 202 ([guid]::NewGuid())
                Wait-CertificateFixtureOperation $expected.id $job.operationId
            }
            if ($Remove) {
                if (Invoke-CertificateFixtureRequest GET certificates) { throw 'Certificate survived deletion.' }
                Write-Output 'PASS WindowsSystem withdrawal released both original certificates, reviewed deletions and empty inventory'
            } else {
                if (!$siteLeaves.create.id -or !$siteLeaves.update.id -or $siteLeaves.create.id -eq $siteLeaves.update.id -or
                    $siteLeaves.create.fingerprintSha256 -ceq $siteLeaves.update.fingerprintSha256) { throw 'Expected two distinct leaves.' }
                Write-Output 'PASS WindowsSystem issued two distinct managed leaves for the same published host'
                Grant-Access CertificateCreateSelfSigned 'certificates/self-signed'
                $conflict = Invoke-CertificateFixtureRequest POST 'certificates/self-signed' @{
                    domains=@('create.example.test','collision.example.test');validityDays=7
                } 202 ([guid]::NewGuid())
                if (!$conflict.certificateId -or !$conflict.operationId -or
                    $conflict.certificateId -in @($siteLeaves.create.id,$siteLeaves.update.id)) { throw 'Invalid conflicting request.' }
                $siteLeaves.conflict = $conflict
            }
            $failed = $siteLeaves.conflict
            Wait-CertificateFixtureOperation $failed.certificateId $failed.operationId 'certificate.primary_domain_conflict'
            Invoke-CertificateFixtureRequest GET "certificates/$($failed.certificateId)" $null 404
            if (Test-Path -LiteralPath "$data\server\managed-certificates\$($failed.certificateId)") {
                throw 'Failed registration left a material directory.'
            }
            if ($Remove) {
                Write-Output 'PASS WindowsSystem same failed operation after Core replacements, missing by ID and on disk with empty inventory'
            } else {
                Write-Output 'PASS WindowsSystem duplicate primary domain refused before publishing files, failed certificate ID returned 404'
            }
        } finally { $http.Dispose() }
    }
    function Assert-PublishedCertificate([string]$change, $successor) {
        $secure = @(Get-NetTCPConnection -State Listen | Where-Object LocalPort -eq 443)
        if ($change -eq 'withdraw') {
            if ($secure.Count) { throw 'HTTPS port still listening after withdrawal.' }
            Write-Output 'PASS WindowsSystem withdrawal also closed the HTTPS listener'
            return
        }
        $observed = Invoke-BookmarkTest $endpoint '' 200 GET | ConvertFrom-Json
        $expected = $siteLeaves[$change]
        if ($secure.Count -ne 1 -or $secure[0].OwningProcess -ne $successor.Id -or $successor.HasExited -or
            !$observed.records[0].httpsEnabled -or $observed.records[0].certificateId -ne $expected.id) {
            throw 'Unexpected HTTPS listener or certificate binding.'
        }
        [CertificateFixtureClient]::CheckLeaf(443,'published.example.test',$expected.fingerprintSha256.Replace(':','').ToUpperInvariant())
        Write-Output "PASS WindowsSystem $change recovered matching managed certificate ID and live SNI SHA256 on first successor"
    }
    function Assert-PublishedRoute([string]$change, $successor) {
        $listeners = @(Get-NetTCPConnection -State Listen | Where-Object LocalPort -eq $bindingPort)
        if ($change -eq 'withdraw') {
            if ($listeners.Count) { throw 'Removed site still listening.' }
            Write-Output 'PASS WindowsSystem withdrawal closed the previously verified live port'
            return
        }
        if ($listeners.Count -ne 1 -or $listeners[0].LocalAddress -ne '0.0.0.0' -or
            $listeners[0].OwningProcess -ne $successor.Id -or $successor.HasExited) { throw 'Unexpected published port owner.' }
        # These requests never carry platform credentials. Only a generated marker is served.
        $request = @{Headers=@{Host='published.example.test'};NoProxy=$true;TimeoutSec=4
            MaximumRedirection=0;SkipHttpErrorCheck=$true}
        $allowed = Invoke-WebRequest @request -Uri "http://127.0.0.1:$bindingPort/live.txt"
        $denied = Invoke-WebRequest @request -Uri "http://$($interfaceIp):$bindingPort/live.txt"
        if ($allowed.StatusCode -ne 200 -or [Text.Encoding]::UTF8.GetString($allowed.RawContentStream.ToArray()) -cne "$marker-$change" -or
            $denied.StatusCode -ne 403 -or [Text.Encoding]::UTF8.GetString($denied.RawContentStream.ToArray()).Contains($marker) -or
            $successor.HasExited) { throw 'Unexpected content or access policy on published site.' }
        Write-Output "PASS WindowsSystem $change port owned by original successor, matching loopback HTTP 200, guest interface HTTP 403 without marker"
    }
    $reloadTlsPort = 0
    function Assert-LiveSite([int]$otherPort = 0) {
        $service = @(Get-CimInstance Win32_Service -Filter "Name LIKE 'RelaxKonOSComponent-Nginx-%'")
        $current = @(Get-Process nginx -ErrorAction Stop)
        $listeners = @(Get-NetTCPConnection -State Listen | Where-Object { $_.OwningProcess -in $current.Id })
        if ($otherPort) {
            if ($ExerciseNginxCertificatePublicationOnly) { $listeners = @($listeners | Where-Object LocalPort -ne 443) }
            $listeners = @($listeners | Where-Object LocalPort -ne $otherPort)
        }
        if ($reloadTlsPort) {
            $tls = @($listeners | Where-Object LocalPort -eq $reloadTlsPort)
            if ($tls.Count -ne 1 -or $tls[0].LocalAddress -ne '127.0.0.1') { throw 'Unexpected TLS listener.' }
            [CertificateFixtureClient]::CheckLeaf($reloadTlsPort,'reload.example.test',$reloadPin)
            $listeners = @($listeners | Where-Object LocalPort -ne $reloadTlsPort)
        }
        if ($service.Count -ne 1 -or $service[0].State -ne 'Running' -or $service[0].StartMode -ne 'Auto' -or
            $service[0].ProcessId -ne $hostPid -or $current.Count -lt 2 -or
            @($current | Where-Object { $_.Path -ne "$nginx\nginx.exe" }).Count -or
            ($masterId -notin $current.Id) -or $listeners.Count -ne 1 -or
            $listeners[0].LocalAddress -ne '127.0.0.1' -or $listeners[0].LocalPort -ne $sitePort) {
            throw 'Expected the same independent service, master and loopback site.'
        }
        $probe = Invoke-WebRequest -NoProxy -Uri "http://127.0.0.1:$sitePort/fixture.txt" -TimeoutSec 5 -MaximumRedirection 0
        if ($probe.StatusCode -ne 200 -or [Text.Encoding]::UTF8.GetString($probe.RawContentStream.ToArray()) -cne $marker) {
            throw 'Wrong site content.'
        }
    }
    if ($runningNginx) {
        $instances = @(Invoke-BookmarkTest 'webservers' '' 200 GET | ConvertFrom-Json | Where-Object {
            $_.managementMode -eq 'Managed' -and $_.executablePath -eq "$nginx\nginx.exe"
        })
        if ($instances.Count -ne 1 -or !$instances[0].capabilities.canStart) { throw 'Missing managed Nginx.' }
        $instance = $instances[0].id
        function Assert-NginxRuntimeState([string]$Expected) {
            $observed = Invoke-BookmarkTest "webservers/$instance/status" '' 200 GET | ConvertFrom-Json
            if ($observed.instanceId -cne $instance -or $observed.runtimeState -cne $Expected) {
                throw 'Unexpected managed runtime state.'
            }
        }
        if ($ExerciseRunningNginxOnly) { Assert-NginxRuntimeState 'stopped' }
        if ($ExerciseNginxWithdrawalRecoveryOnly) { Test-StoppedNginxPublications }
        $null = Invoke-BookmarkTest 'privileged/elevation' (@{capability='NginxLifecycle';target=$instance} | ConvertTo-Json -Compress)
        $lease = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
        $lease.Start()
        try {
            $sitePort = $lease.LocalEndpoint.Port
            $config = "worker_processes 1; events {} http { server { listen 127.0.0.1:$sitePort; location / { root html; } } }"
            if ($ExerciseRunningNginxOnly) {
                $config = $config.Replace('location / {', 'location = /drain.txt { root html; limit_rate 1k; } location / {')
                [IO.File]::WriteAllText("$nginx\html\drain.txt", ('x' * 65536))
            }
            if ($ExerciseNginxReloadRecoveryOnly -and !$ExerciseNginxPublicationRecoveryOnly -and !$ExerciseNginxWithdrawalRecoveryOnly) {
                . "$PSScriptRoot\WindowsCertificateFixtureClient.ps1"
                $grants = ([IO.File]::ReadAllText("$data\privileged-helper\helper.json") | ConvertFrom-Json).nginxTlsRoots
                if (@($grants).Count -ne 1 -or @($grants)[0] -ine "$data\server\managed-certificates") {
                    throw 'Unexpected managed certificate grant.'
                }
                $tlsLease = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
                $tlsLease.Start()
                try { $reloadTlsPort = $tlsLease.LocalEndpoint.Port } finally { $tlsLease.Stop() }
                $reloadLeaf = "$nginx\conf\reload-test.pem"
                $reloadKey = "$nginx\conf\reload-test.key"
                if ((Test-Path $reloadLeaf) -or (Test-Path $reloadKey)) { throw 'Unexpected TLS fixture.' }
                $key = [Security.Cryptography.RSA]::Create(2048)
                try {
                    $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=reload.example.test',$key,
                        [Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
                    $instant = [DateTimeOffset]::UtcNow
                    $leaf = $request.CreateSelfSigned($instant.AddMinutes(-5),$instant.AddHours(2))
                    try {
                        $reloadPin = $leaf.GetCertHashString('SHA256')
                        [IO.File]::WriteAllText($reloadLeaf,$leaf.ExportCertificatePem())
                        [IO.File]::WriteAllText($reloadKey,$key.ExportPkcs8PrivateKeyPem())
                    } finally { $leaf.Dispose() }
                } finally { $key.Dispose() }
                $config = $config.Replace('http {', "http { server { listen 127.0.0.1:$reloadTlsPort ssl; server_name reload.example.test; ssl_certificate reload-test.pem; ssl_certificate_key reload-test.key; return 204; }")
            }
            if ($ExerciseNginxPublicationRecoveryOnly) {
                $interfaceIp = Get-NetIPAddress -AddressFamily IPv4 -AddressState Preferred |
                    Where-Object { $_.IPAddress -ne '127.0.0.1' -and !$_.SkipAsSource } |
                    Select-Object -First 1 -ExpandProperty IPAddress
                if (!$interfaceIp) { throw 'A guest interface is required for the access denial check.' }
                # Site records render wildcard listeners. Deny non-loopback clients at HTTP scope
                # before the first publication and throughout every restart.
                $config = $config.Replace('http { server {', 'http { server_tokens off; allow 127.0.0.1; deny all; include conf.d/*.conf; server {')
                foreach ($name in 'create','update') {
                    $folder = New-Item -ItemType Directory -Path "$nginx\html\$name"
                    [IO.File]::WriteAllText("$($folder.FullName)\live.txt", "$marker-$name")
                }
            }
            [IO.File]::WriteAllText("$nginx\conf\nginx.conf", $config)
        } finally { $lease.Stop() }
        $headers['Idempotency-Key'] = [guid]::NewGuid().ToString('N')
        Assert-TestListener
        if ($nginxClient) {
            $operation = [guid](Invoke-BookmarkTest "webservers/$instance/lifecycle/start" '' 202 | ConvertFrom-Json).operationId
        } else {
            $started = Invoke-WebRequest @http -Uri "http://127.0.0.1:$port/api/v1.0/webservers/$instance/lifecycle/start"
            if ($started.StatusCode -ne 202) { throw "Lifecycle status $($started.StatusCode)" }
            $operation = [guid]($started.Content | ConvertFrom-Json).operationId
        }
        $headers.Remove('Idempotency-Key')
        $limit = [DateTime]::UtcNow.AddSeconds(60)
        do {
            Start-Sleep -Milliseconds 500
            $status = Invoke-BookmarkTest "webservers/operations/$operation" '' 200 GET | ConvertFrom-Json
        } while ($status.state -in 'Queued','Running' -and [DateTime]::UtcNow -lt $limit)
        if ($status.state -ne 'Succeeded' -or $status.instanceId -ne $instance -or $status.operationId -ne "$operation") {
            throw "Managed Nginx start failed $($status.problemCode)"
        }
        $hostPid = (Get-CimInstance Win32_Service -Filter "Name LIKE 'RelaxKonOSComponent-Nginx-%'").ProcessId
        $masterId = [int][IO.File]::ReadAllText("$nginx\logs\nginx.pid")
    }
    $configHash = (Get-FileHash -LiteralPath "$nginx\conf\nginx.conf").Hash
    New-Item -ItemType File -Path "$nginx\html\fixture.txt" -Value $marker | Out-Null
    Check-Site $nginx $true
    if ($ExerciseNginxOnly -and !$runningNginx) { Test-StoppedNginxPublications }
    if ($ExerciseRunningNginxOnly) {
        Assert-LiveSite
        Assert-NginxRuntimeState 'running'
        $pidFile = "$nginx\logs\nginx.pid"
        $worker = @(Get-Process nginx | Where-Object { $_.Id -ne $masterId -and $_.Path -eq "$nginx\nginx.exe" })[0]
        if (!$worker -or $worker.HasExited -or $worker.Id -le 0) { throw 'Missing active Nginx worker.' }
        $originalPid = [IO.File]::ReadAllBytes($pidFile)
        try {
            # Another live process from the same executable is not the service's master.
            [IO.File]::WriteAllText($pidFile, [string]$worker.Id)
            Assert-NginxRuntimeState 'unknown'
            Assert-LiveSite
            [IO.File]::WriteAllText($pidFile, '')
            Assert-NginxRuntimeState 'unknown'
        } finally { [IO.File]::WriteAllBytes($pidFile, $originalPid) }
        Assert-NginxRuntimeState 'running'
        Write-Output 'PASS WindowsSystem Nginx stopped and running status, same-image worker PID and empty PID return Unknown, original master and loopback HTTP preserved'
        function Connect-ReplacementCore([int]$previousPid) {
            $limit = [DateTime]::UtcNow.AddSeconds(60)
            if ((Get-Service RelaxKonOSServer).Status -eq 'Stopped') { Start-Service -Name RelaxKonOSServer }
            while ($true) {
                try { Assert-TestListener; Assert-Health; break }
                catch { if ([DateTime]::UtcNow -ge $limit) { throw }; Start-Sleep -Milliseconds 500 }
            }
            Connect-NginxTest
            if ($previousPid -eq (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId) {
                throw 'Expected replacement Core.'
            }
        }
        function Test-NginxHandover([string]$change, [int]$bindingPort = 0) {
            $worker = @(Get-Process nginx | Where-Object { $_.Id -ne $masterId -and $_.Path -eq "$nginx\nginx.exe" })
            if ($worker.Count -ne 1) { throw 'Expected one initial worker.' }
            $worker = $worker[0]
            # Hold a real response open so a successful signal cannot pass for a completed reload.
            $null = $worker.Handle
            $draft = $null
            $configDigest = $null
            $publishing = $change -ne 'reload'
            $endpoint = "webservers/$instance/publication-records"
            $directory = "$nginx\conf\conf.d\relaxkonos.d"
            $download = [Net.Sockets.TcpClient]::new()
            try {
                $download.ReceiveTimeout = 5000
                $download.Connect([Net.IPAddress]::Loopback, $sitePort)
                $stream = $download.GetStream()
                $request = [Text.Encoding]::ASCII.GetBytes("GET /drain.txt HTTP/1.0`r`nHost: localhost`r`n`r`n")
                $stream.Write($request, 0, $request.Length)
                $line = [IO.StreamReader]::new($stream).ReadLine()
                if ($line -notmatch '^HTTP/1\.[01] 200 ') { throw 'Missing slow response.' }
                if (!$ExerciseNginxPublicationRecoveryOnly) {
                    $candidate = $config.Replace('location / {', "location = /generation { return 200 '$marker'; } location / {")
                    if ($ExerciseNginxWithdrawalRecoveryOnly) {
                        # The stopped site's wildcard listener is never started. Add its
                        # include on disk only after starting the loopback control site.
                        $candidate = $candidate.Replace('http { server {', 'http { include conf.d/*.conf; server {')
                    }
                    [IO.File]::WriteAllText("$nginx\conf\nginx.conf", $candidate)
                    $oldResponse = Invoke-WebRequest -NoProxy -Uri "http://127.0.0.1:$sitePort/generation" -SkipHttpErrorCheck -TimeoutSec 5 -MaximumRedirection 0
                    if ($oldResponse.StatusCode -ne 404) { throw 'Expected old route before dispatch.' }
                }
                if ($publishing) {
                    $draft = Start-NginxPublication $endpoint $directory $change $bindingPort
                    $reload = $draft.Id
                } else {
                    $null = Invoke-BookmarkTest 'privileged/elevation' (@{capability='NginxLifecycle';target=$instance} | ConvertTo-Json -Compress)
                    $headers['Idempotency-Key'] = [guid]::NewGuid().ToString('N')
                    Assert-TestListener
                    $reply = Invoke-WebRequest @http -Uri "http://127.0.0.1:$port/api/v1.0/webservers/$instance/lifecycle/reload"
                    $headers.Remove('Idempotency-Key')
                    $reload = [guid]($reply.Content | ConvertFrom-Json).operationId
                    if ($reply.StatusCode -ne 202 -or $reload -eq [guid]::Empty) { throw 'Missing reload admission.' }
                }
                $limit = [DateTime]::UtcNow.AddSeconds(10)
                do {
                    Start-Sleep -Milliseconds 100
                    # nginx -s reload briefly runs the same image outside the master's tree.
                    $next = @(Get-CimInstance Win32_Process -Filter "Name='nginx.exe' AND ParentProcessId=$masterId" |
                        Where-Object { $_.ProcessId -ne $worker.Id -and $_.ExecutablePath -eq "$nginx\nginx.exe" } |
                        ForEach-Object { Get-Process -Id $_.ProcessId })
                } while ($next.Count -ne 1 -and [DateTime]::UtcNow -lt $limit)
                if ($next.Count -ne 1) { throw 'Missing successor.' }
                $null = $next[0].Handle
                Start-Sleep -Milliseconds 700
                if ($publishing) {
                    $file = "$directory\published.conf"
                    $metadata = "$directory\sites.json"
                    if ($draft.Request.IsCompleted -or $worker.HasExited -or $next[0].HasExited -or
                        (Test-Path -LiteralPath $file) -eq ($change -eq 'withdraw')) { throw 'Expected pending publication.' }
                    if ($change -eq 'create') {
                        if ((Test-Path -LiteralPath "$file.rollback") -or (Test-Path -LiteralPath $metadata)) { throw 'Unexpected prior site.' }
                    } elseif ((Get-FileHash -LiteralPath "$file.rollback").Hash -cne $draft.PriorConfig -or
                        (Get-FileHash -LiteralPath $metadata).Hash -cne $draft.PriorRecords) { throw 'Prior records or rollback changed.' }
                    if ($change -ne 'withdraw') {
                        $configDigest = (Get-FileHash -LiteralPath $file).Hash
                        if ($configDigest -ceq $draft.PriorConfig) { throw 'Site config did not change.' }
                    }
                    $candidateHash = (Get-FileHash -LiteralPath $draft.Stage).Hash
                    Write-Output "PASS WindowsSystem $change awaiting drain, prior metadata and rollback state verified, candidate stage hashed"
                } else {
                    $pending = Invoke-BookmarkTest "webservers/operations/$reload" '' 200 GET | ConvertFrom-Json
                    if ($pending.operationId -ne "$reload" -or $pending.state -ine 'Running' -or
                        $worker.HasExited -or $next[0].HasExited) {
                        throw "Unexpected reload state $($pending.state) originalExited=$($worker.HasExited) successorExited=$($next[0].HasExited)"
                    }
                    Write-Output 'PASS WindowsSystem reload still Running after successor started with old worker serving a throttled download'
                }
                if ($ExerciseNginxReloadRecoveryOnly) {
                    $proofFile = "$nginx\.helper-last-reload.json"
                    $before = [IO.File]::ReadAllText($proofFile) | ConvertFrom-Json
                    $core = Get-Process -Id (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId
                    $null = $core.Handle
                    Assert-TestListener
                    if ($before.Id -ne "$reload" -or $before.Master -ne $masterId -or $before.Generation -or
                        $core.HasExited -or !$core.Path.StartsWith("$program\",[StringComparison]::OrdinalIgnoreCase) -or
                        $worker.HasExited -or $next[0].HasExited) { throw 'Unexpected pending proof or service.' }
                    if ($reloadTlsPort) {
                        foreach ($fileName in $reloadLeaf,$reloadKey) {
                            $writer = $null
                            try { $writer = [IO.File]::Open($fileName,'Open','Write','ReadWrite') }
                            catch [IO.IOException] { if (($_.Exception.HResult -band 0xffff) -ne 32) { throw } }
                            if ($writer) { $writer.Dispose(); throw 'Reload did not pin its TLS inputs.' }
                        }
                        Write-Output 'PASS WindowsSystem Helper blocked leaf and private key writers while both worker generations existed'
                    }
                    $core.Kill()
                    if (!$core.WaitForExit(5000) -or $worker.HasExited) { throw 'Missed the live handover.' }
                    Write-Output 'PASS WindowsSystem terminated only the disposable Core during drain with original pending reload ID and no final generation'
                }
            } finally {
                $download.Dispose()
                if ($draft) { $draft.Client.Dispose(); $draft.Body.Dispose() }
                if ($ExerciseNginxWithdrawalRecoveryOnly -and (Test-Path -LiteralPath "$nginx\conf\conf.d\relaxkonos.d\published.conf")) {
                    # Do not leave a wildcard site in the service's startup graph on failed admission.
                    [IO.File]::WriteAllText("$nginx\conf\nginx.conf", $config)
                }
            }
            if ($ExerciseNginxReloadRecoveryOnly) {
                if ($reloadTlsPort) {
                    $deadline = [DateTime]::UtcNow.AddSeconds(20)
                    do {
                        if ([DateTime]::UtcNow -ge $deadline) { throw 'Missing final TLS proof.' }
                        Start-Sleep -Milliseconds 200
                        $sealed = [IO.File]::ReadAllText($proofFile) | ConvertFrom-Json
                    } until ($sealed.Id -eq $reload -and $sealed.Generation -and $worker.HasExited)
                    # A PEM with trailing whitespace is still usable. The original
                    # reload receipt must nonetheless refuse the changed bytes.
                    $pem = [IO.File]::ReadAllBytes($reloadLeaf)
                    [IO.File]::AppendAllText($reloadLeaf, [Environment]::NewLine)
                    try {
                        Connect-ReplacementCore $core.Id
                        Start-Sleep -Seconds 6
                        $waiting = Invoke-BookmarkTest "webservers/operations/$reload" '' 200 GET | ConvertFrom-Json
                        if ($waiting.operationId -ne "$reload" -or $waiting.state -ine 'Running' -or $next[0].HasExited) {
                            throw 'Changed leaf was not kept pending.'
                        }
                        Assert-LiveSite
                        Write-Output 'PASS WindowsSystem changed certificate bytes kept original operation pending across Core restart and retry, same live leaf'
                    } finally { [IO.File]::WriteAllBytes($reloadLeaf, $pem) }
                } elseif ($change -eq 'update') {
                    # A confirmed worker generation alone cannot authorize different or unreadable records.
                    $held = [IO.File]::Open($draft.Stage, 'Open', 'Read', 'None')
                    try {
                        Connect-ReplacementCore $core.Id
                        $receipt = Invoke-BookmarkTest "$endpoint/operations/$reload" '' 200 GET | ConvertFrom-Json
                        $waiting = Invoke-BookmarkTest $endpoint '' 200 GET | ConvertFrom-Json
                        $sealed = [IO.File]::ReadAllText($proofFile) | ConvertFrom-Json
                        if ($receipt.outcome -cne 'unconfirmed' -or $waiting.pendingOperationId -ne $reload -or
                            $sealed.Id -ne $reload -or !$sealed.Generation -or
                            (Get-FileHash -LiteralPath "$file.rollback").Hash -cne $draft.PriorConfig -or
                            (Get-FileHash -LiteralPath $metadata).Hash -cne $draft.PriorRecords) {
                            throw 'Locked stage must block commit despite a confirmed handover.'
                        }
                        Write-Output 'PASS WindowsSystem locked update stage preserved prior records and rollback, matched Helper proof but remained unconfirmed'
                    } finally { $held.Dispose() }
                    $previousPid = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId
                    Restart-Service -Name RelaxKonOSServer
                    Connect-ReplacementCore $previousPid
                } else { Connect-ReplacementCore $core.Id }
            }
            if ($publishing) {
                Assert-NginxPublication $endpoint $directory $draft $change $candidateHash $configDigest
                if (!$worker.HasExited -or $next[0].HasExited -or @(Get-Process nginx).Count -ne 2) { throw 'Wrong successor.' }
            } else {
                $limit = [DateTime]::UtcNow.AddSeconds(20)
                do {
                    Start-Sleep -Milliseconds 250
                    $completed = Invoke-BookmarkTest "webservers/operations/$reload" '' 200 GET | ConvertFrom-Json
                } while ($completed.state -eq 'Running' -and [DateTime]::UtcNow -lt $limit)
                if ($completed.operationId -ne "$reload" -or $completed.instanceId -ne $instance -or $completed.state -ine 'Succeeded' -or
                    !$worker.HasExited -or $next[0].HasExited -or @(Get-Process nginx).Count -ne 2) { throw 'Reload outcome not proven.' }
            }
            if ($ExerciseNginxPublicationRecoveryOnly) {
                Assert-PublishedRoute $change $next[0]
                if ($ExerciseNginxCertificatePublicationOnly) { Assert-PublishedCertificate $change $next[0] }
                if ($change -eq 'withdraw') { Assert-LiveSite } else { Assert-LiveSite $bindingPort }
            } else {
                Assert-LiveSite
                $probe = Invoke-WebRequest -NoProxy -Uri "http://127.0.0.1:$sitePort/generation" -TimeoutSec 5 -MaximumRedirection 0
                if ($probe.StatusCode -ne 200 -or [Text.Encoding]::UTF8.GetString($probe.RawContentStream.ToArray()) -cne $marker) {
                    throw 'Wrong route after managed reload.'
                }
            }
            if ($ExerciseNginxReloadRecoveryOnly) {
                $after = [IO.File]::ReadAllText($proofFile) | ConvertFrom-Json
                $generation = "$($next[0].Id)/$($next[0].StartTime.ToUniversalTime().Ticks)"
                if ($after.Id -ne "$reload" -or $after.Master -ne $masterId -or $after.Graph -cne $before.Graph -or
                    $after.Graph -cnotmatch '^[a-fA-F0-9]{64}$' -or $after.Generation -cne $generation) {
                    throw 'New operation, configuration or generation during recovery.'
                }
                Write-Output 'PASS WindowsSystem replacement Core and fresh login returned original reload success for same graph and first successor without another turnover'
            }
            if ($ExerciseNginxPublicationRecoveryOnly) {
                Write-Output "PASS WindowsSystem live $change $reload recovered after drain under original service and master"
            } else {
                Write-Output "PASS WindowsSystem reload $reload succeeded after drain with original SCM host and master, new worker, old HTTP fixture and changed route 404 to 200"
            }
        }
        if ($ExerciseNginxPublicationRecoveryOnly) {
            $reservation = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
            $reservation.ExclusiveAddressUse = $true
            $reservation.Start()
            try { $bindingPort = $reservation.LocalEndpoint.Port } finally { $reservation.Stop() }
            $hostBytes = $null
            try {
                if ($ExerciseNginxBlankProviderOnly) {
                    Import-AcceptanceSqlite
                    Assert-NginxIdentity
                    $hostPath = Join-Path $program ('versions\' + (Read-Record).version + '\server\appsettings.host.json')
                    if ((Get-Item -LiteralPath $hostPath -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                        throw 'Unexpected Core settings link.'
                    }
                    $settings = Get-Content -LiteralPath $hostPath -Raw | ConvertFrom-Json -AsHashtable -DateKind String
                    if ($settings.Storage.DatabasePath -ine "$data\server\relaxkonos.db" -or $settings.Storage.Provider) {
                        throw 'Expected the original default provider.'
                    }
                    $settings.Storage.Provider = ' '
                    $previousPid = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'").ProcessId
                    $hostBytes = [IO.File]::ReadAllBytes($hostPath)
                    [IO.File]::WriteAllText($hostPath, ($settings | ConvertTo-Json -Depth 100))
                    Restart-Service -Name RelaxKonOSServer
                    Connect-ReplacementCore $previousPid
                    Assert-LiveSite
                }
                if ($ExerciseNginxCertificatePublicationOnly) {
                    $siteLeaves = @{}
                    Set-PublicationCertificates
                    if ($ExerciseNginxBlankProviderOnly) {
                        $retryAt = [DateTimeOffset]::UtcNow.AddHours(1)
                        Test-PublicationDatabase seed
                    }
                }
                $publicationStart = Get-Date
                foreach ($change in 'create','update','withdraw') {
                    Test-NginxHandover $change $bindingPort
                    if ($ExerciseNginxBlankProviderOnly) { Test-PublicationDatabase $change }
                    if ((Get-FileHash -LiteralPath "$nginx\conf\nginx.conf").Hash -cne $configHash) {
                        throw 'Main config changed across publication.'
                    }
                }
                if ($ExerciseNginxCertificatePublicationOnly) { Set-PublicationCertificates -Remove }
                if ($ExerciseNginxBlankProviderOnly) { Test-PublicationDatabase removed }
            } finally {
                if ($hostBytes) {
                    [IO.File]::WriteAllBytes($hostPath, $hostBytes)
                    if ((Get-FileHash -LiteralPath $hostPath).Hash -cne [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($hostBytes))) {
                        throw 'Core settings were not restored.'
                    }
                    Write-Output 'PASS WindowsSystem restored original Core settings bytes'
                }
            }
        } else {
            if ($ExerciseNginxWithdrawalRecoveryOnly) { Test-NginxHandover 'withdraw' }
            else { Test-NginxHandover 'reload' }
            $configHash = (Get-FileHash -LiteralPath "$nginx\conf\nginx.conf").Hash
        }
    }
    if ($runningNginx) { Assert-LiveSite }
    Check-PurgeRefused
    Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true;RemoveComponents='nginx'} 'purge-blocked retained=webserver.nginx. Data was preserved.'
    Write-Output 'PASS WindowsSystem Nginx 1.30.6 package upload, installation receipt, binary hash and two pre-stop purge refusals'
    $route = 'browser/bookmarks'
    if ($ExerciseNginxBookmarkConflictOnly) {
        Invoke-BookmarkTest $route '{"title":"Prior","url":"https://prior.example/"}' 201
        $review = Invoke-BookmarkTest "$route/removal/review" ''
        $body = '{"review":' + $review + ',"confirmedDataId":"browser.bookmarks"}'
        $seed = Invoke-BookmarkTest "$route/removal/apply" $body | ConvertFrom-Json
        if ($seed.planId -cne ($review | ConvertFrom-Json).planId -or $seed.removed -ne 1 -or
            (Invoke-BookmarkTest $route '' 200 GET) -cne '[]') { throw 'Prior removal missing.' }
    }
    if ($nginxBookmark) {
        Invoke-BookmarkTest $route '{"title":"Combined","url":"https://combined.example/"}' 201
        $savedBookmark = Invoke-BookmarkTest $route '' 200 GET
        if (@($savedBookmark | ConvertFrom-Json).Count -ne 1) { throw 'Expected one bookmark.' }
    }
    $headers.Clear()
    if ($ExerciseNginxPublicationRecoveryOnly) {
        # Observe the real delayed SCM recovery left by the last interrupted reload.
        $crashes = @(Get-WinEvent -FilterHashtable @{LogName='System';ProviderName='Service Control Manager'
            Id=7031;StartTime=$publicationStart} | Where-Object {
                $_.Properties[0].Value -eq 'RelaxKonOSServer' -and $_.Properties[2].Value -eq 60000
            })
        if ($crashes.Count -ne 3) { throw 'Missing queued Core restarts.' }
        $recoveryProbe = @{ Due=$crashes[0].TimeCreated.AddSeconds(60); Names=$services; Passed=$false }
        $pause = Set-PSBreakpoint -Script $uninstall -Command Assert-IndependentRemoval -Action {
            if (!$recoveryProbe.Passed -and (Get-Date) -lt $recoveryProbe.Due) {
                do {
                    $held = @(Get-CimInstance Win32_Service -Filter "Name LIKE 'RelaxKonOS%'" |
                        Where-Object Name -in $recoveryProbe.Names)
                    if ($held.Count -ne 6 -or ($held | Where-Object {
                        $_.StartMode -ne 'Disabled' -or $_.State -ne 'Stopped' -or $_.ProcessId -ne 0
                    })) { break }
                    if ((Get-Date) -ge $recoveryProbe.Due.AddSeconds(3)) { $recoveryProbe.Passed = $true; break }
                    Start-Sleep -Milliseconds 500
                } while ($true)
            }
        }
        try { $first = Invoke-Removal @{} } finally { Remove-PSBreakpoint $pause }
        if (!$recoveryProbe.Passed) { throw 'Missed the frozen SCM recovery window.' }
        Write-Output 'PASS WindowsSystem six frozen services stayed disabled and stopped across queued Core restart at 60000 ms'
    } else { $first = Invoke-Removal @{} }
    if ($first.completed.stage -contains 'ProcessExplicitComponents' -or
        $first.completed.stage -contains 'ProcessExplicitBusinessData') { throw 'Implicit removal.' }
    Check-Site $nginx $true
    if ($runningNginx) { Assert-LiveSite }
    Install-Candidate
    Assert-NginxIdentity
    Check-Site $nginx $true
    if ($runningNginx) { Assert-LiveSite }
    Write-Output 'PASS default platform uninstall and reinstall retained Nginx program, site and configuration'

    if ($runningNginx) {
        Write-Output 'PASS WindowsSystem managed Nginx loopback HTTP 200 with same automatic SCM service PID and master before, after uninstall and after reinstall'
    }
    $selection = @{RemoveComponents='nginx'}
    if ($nginxBookmark) {
        Connect-NginxTest
        if ((Invoke-BookmarkTest $route '' 200 GET) -cne $savedBookmark) { throw 'Implicit bookmark change.' }
        function New-BookmarkApproval {
            $review = Invoke-BookmarkTest "$route/uninstall/review" ''
            $body = '{"review":' + $review + ',"confirmedDataId":"browser.bookmarks"}'
            $approval = Invoke-BookmarkTest "$route/uninstall/authorize" $body | ConvertFrom-Json
            if ($approval.count -ne 1 -or $approval.authorizationId -cnotmatch '^bkm-[a-f0-9]{64}$' -or
                $approval.planId -cne ($review | ConvertFrom-Json).planId) { throw 'Unexpected bookmark grant.' }
            return $approval
        }
        $old = New-BookmarkApproval
        Invoke-BookmarkTest "$route/uninstall/revoke" (@{authorizationId=$old.authorizationId} | ConvertTo-Json -Compress) 204
        Assert-Blocked @{RemoveComponents='nginx';BookmarkAuthorization=$old.authorizationId} 'Business approval or purge blocked.'
        Assert-LiveSite
        $grant = New-BookmarkApproval
        if ($old.planId -ceq $grant.planId -or $old.authorizationId -ceq $grant.authorizationId) { throw 'Grant reused.' }
        Assert-Blocked @{RemoveComponents='nginx';BookmarkAuthorization=$grant.authorizationId;RemoveData=$true;ConfirmRemoveData=$true} 'Business approval or purge blocked.'
        Assert-LiveSite
        Check-Site $nginx $true
        if ((Test-Path $external) -or (Test-Path "$data\server\deployment\component-cleanup.json") -or
            (Invoke-BookmarkTest $route '' 200 GET) -cne $savedBookmark) { throw 'Unexpected preflight side effects.' }
        $selection.BookmarkAuthorization = $grant.authorizationId
        Write-Output 'PASS WindowsSystem revoked grant and unapproved site purge refused before stop with unchanged service, site, bookmark and no component receipt'
    }
    if ($ExerciseNginxBookmarkConflictOnly) {
        Import-AcceptanceSqlite
        Set-ReceiptConflict $true
        try {
            $records = [Collections.Generic.List[string]]::new()
            $failure = $null
            try {
                & $uninstall @options @selection -ExpectedInstallationId $original[0] | ForEach-Object {
                    if ("$_" -clike 'uninstall-execution *') { $records.Add($_) }
                }
            } catch { $failure = $_ }
            if ($failure.Exception.Message -cne 'Business removal failed. Check the execution and record receipts.' -or $records.Count -ne 1) {
                if ($failure) { throw $failure }
                throw 'Expected a single failed removal receipt.'
            }
            $second = $records[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
            if ($second.succeeded -or !$second.recoveryMaterialPreserved -or $second.completed.Count -ne 5 -or
                $second.failed.Count -ne 1 -or $second.failed[0].stage -cne 'ProcessExplicitBusinessData' -or
                $second.failed[0].targetId -cne 'browser.bookmarks' -or $second.failed[0].errorCode -cne 'uninstall.system_business_conflict' -or
                $second.notExecuted.Count -ne 2 -or ($second.notExecuted.targetId -join ',') -cne 'executor.guardian,platform.binaries' -or
                (Test-Path "$program\uninstall-retry.dpapi")) { throw 'Unexpected bookmark failure boundary.' }
            foreach ($service in $services) {
                if ((Get-Service -Name $service).Status -ne 'Stopped') { throw 'Expected stopped service registrations.' }
            }
            $dbFile = 'server\relaxkonos.db'
            if ((Read-GuardianScalar $dbFile 'SELECT COUNT(*) FROM bookmarks') -ne 1 -or
                (Read-GuardianScalar $dbFile 'SELECT COUNT(*) FROM bookmark_removal_receipts') -ne 1 -or
                (Read-GuardianScalar $dbFile 'SELECT COUNT(*) FROM business_uninstall_grants WHERE state=1') -ne 1) {
                throw 'Expected intact bookmark, original receipt and unconsumed sealed grant.'
            }
            Write-Output "PASS WindowsSystem five completed steps, bookmark conflict, Guardian and platform not executed, no retry grant $($second.planId)"
            Write-Output 'PASS offline transaction preserved one bookmark, one prior receipt and one unconsumed sealed grant'
        } finally { Set-ReceiptConflict $false }
    } else { $second = Invoke-Removal $selection }
    if ($ExerciseNginxBookmarkOnly) {
        if ($second.completed.Count -ne 8 -or $second.completed[5].stage -cne 'ProcessExplicitBusinessData' -or
            $second.completed[5].targetId -cne 'browser.bookmarks' -or $second.completed[6].stage -cne 'RemovePrograms' -or
            $second.completed[6].targetId -cne 'executor.guardian' -or $second.completed[7].stage -cne 'RemovePrograms' -or
            $second.completed[7].targetId -cne 'platform.binaries') {
            throw 'Unexpected component and bookmark removal order.'
        }
        Write-Output "PASS WindowsSystem component cleanup and verification before bookmark removal and program deletion $($second.planId)"
    }
    if ($runningNginx) {
        if (Get-NetTCPConnection -State Listen | Where-Object LocalPort -in $sitePort,$reloadTlsPort) { throw 'Site survived removal.' }
        Write-Output 'PASS loopback Nginx listener closed after explicit removal'
    }
    $inner = [IO.File]::ReadAllText($external) | ConvertFrom-Json
    if ($second.completed[3].stage -cne 'ProcessExplicitComponents' -or $second.completed[3].targetId -cne 'batch.nginx' -or
        $second.completed[4].stage -cne 'VerifyComponentReceipts' -or $second.completed[4].targetId -cne 'batch.nginx' -or
        !$inner.Succeeded -or !$inner.Execution.succeeded -or $inner.Execution.planId -cne $inner.OperationId -or
        $inner.Components.Count -ne 1 -or $inner.Components[0].Component -cne 'nginx' -or !$inner.Components[0].Succeeded -or
        (Get-FileHash -LiteralPath $external).Hash -cne (Get-FileHash -LiteralPath "$data\server\deployment\component-cleanup.json").Hash -or
        (Test-Path -LiteralPath $nginx) -or (Get-Process nginx -ErrorAction SilentlyContinue) -or
        (Get-Service 'RelaxKonOSComponent-Nginx-*' -ErrorAction SilentlyContinue)) { throw 'Unexpected component removal.' }
    $folders = @(Get-ChildItem -LiteralPath "$data\webserver" -Force)
    if ($folders.Count -ne 1 -or $folders[0].Name -cnotmatch '^nginx-retained-[0-9a-f]{32}$') { throw 'Missing retained directory.' }
    $retained = $folders[0].FullName
    Check-Site $retained $false
    Write-Output 'PASS explicit Nginx removal, nested and external receipts matched, binary absent, configuration and site intact'
    if ($ExerciseNginxBookmarkConflictOnly) {
        $archiveDigest = (Get-FileHash -LiteralPath $external).Hash
        foreach ($service in $services) { Start-Service -Name $service }
        for ($i=0; $i -lt 60; $i++) {
            try { Assert-Health; break } catch { Start-Sleep -Milliseconds 500 }
        }
        Assert-Health
        Assert-NginxIdentity
        Connect-NginxTest
        $priorReceipt = Invoke-BookmarkTest "$route/removal/receipts/$($seed.planId)" '' 200 GET | ConvertFrom-Json
        if ($priorReceipt.planId -cne $seed.planId -or $priorReceipt.removed -ne 1 -or
            (Invoke-BookmarkTest $route '' 200 GET) -cne $savedBookmark -or
            (Read-GuardianScalar $dbFile 'SELECT COUNT(*) FROM business_uninstall_grants') -ne 0) { throw 'Failed recovery checks.' }
        Invoke-BookmarkTest "$route/removal/receipts/$($grant.planId)" '' 404 GET
        Assert-Blocked @{BookmarkAuthorization=$grant.authorizationId} 'Business approval or purge blocked.'
        Write-Output 'PASS restarted original services, prior receipt and bookmark intact, failed receipt absent, sealed grant retired and reuse refused'
        $failedPlan = $grant.planId
        $grant = New-BookmarkApproval
        if ($failedPlan -ceq $grant.planId) { throw 'Expected a new bookmark plan.' }
        $fresh = Invoke-Removal @{BookmarkAuthorization=$grant.authorizationId}
        if ($fresh.planId -ceq $second.planId -or $fresh.completed.Count -ne 6 -or
            $fresh.completed[3].stage -cne 'ProcessExplicitBusinessData' -or $fresh.completed[3].targetId -cne 'browser.bookmarks' -or
            $fresh.completed.stage -contains 'ProcessExplicitComponents' -or
            (Get-FileHash -LiteralPath $external).Hash -cne $archiveDigest -or
            (Get-FileHash -LiteralPath "$data\server\deployment\component-cleanup.json").Hash -cne $archiveDigest) {
            throw 'Unexpected recovery removal.'
        }
        Check-Site $retained $false
        Write-Output "PASS new bookmark-only plan succeeded, component receipts unchanged and site preserved $($fresh.planId)"
    }
    Install-Candidate
    Assert-NginxIdentity
    if ($nginxBookmark) {
        Connect-NginxTest
        $receipt = Invoke-BookmarkTest "$route/removal/receipts/$($grant.planId)" '' 200 GET | ConvertFrom-Json
        if ($receipt.planId -cne $grant.planId -or $receipt.removed -ne 1 -or $receipt.dataId -cne 'browser.bookmarks' -or
            (Invoke-BookmarkTest $route '' 200 GET) -cne '[]') { throw 'Bookmark removal was not durable.' }
        Assert-Blocked @{BookmarkAuthorization=$grant.authorizationId} 'Business approval or purge blocked.'
        Write-Output 'PASS WindowsSystem same identity and keys, one durable bookmark receipt, empty list and replay refused'
    }
    Check-PurgeRefused
    Check-Site $retained $false
    if ($nginxClient -or $ExerciseNginxRetentionOnly -or $ExerciseNginxRecoveryOnly) {
        $id = [guid]::ParseExact($folders[0].Name.Substring('nginx-retained-'.Length),'N')
        $witness = Get-Content -Raw -LiteralPath (Join-Path $retained '.helper-retained.json') | ConvertFrom-Json
        if ($witness.Id -ne $id -or $witness.Tree.Files -lt 2 -or $witness.Tree.Directories -lt 2 -or
            $witness.Tree.Bytes -le 0 -or $witness.Tree.Revision -cnotmatch '\A[A-F0-9]{64}\z') { throw 'Missing Nginx evidence.' }
        Write-Output 'PASS WindowsSystem Nginx Helper retained the site and a bounded inventory after removing the running component'
        Connect-NginxTest
        $api = 'webservers/nginx/retained'
        $denied = 'Business approval or purge blocked.'
        $first, $accepted = Get-ReviewedNginxGrants
        $flags = @{NginxRetentionAuthorization=$accepted.authorizationId}
        $sample = Join-Path $retained 'html\fixture.txt'
        $bytes = [IO.File]::ReadAllBytes($sample)
        $changed = $bytes.Clone()
        $changed[0] = $changed[0] -bxor 1
        try {
            [IO.File]::WriteAllBytes($sample,$changed)
            Assert-Blocked $flags $denied
        } finally { [IO.File]::WriteAllBytes($sample,$bytes) }
        $locked = [IO.File]::Open($sample,'Open','Read','None')
        try { Assert-Blocked $flags $denied } finally { $locked.Dispose() }
        # A compatible reader may still veto DELETE. Never dispatch removal for
        # this test, even if a candidate incorrectly accepts the locked tree.
        $coordinator = Join-Path $program ('versions\' + (Read-Record).version + '\server\RelaxKonOS.Server.exe')
        $before = @(foreach ($service in $services) { (Get-CimInstance Win32_Service -Filter "Name='$service'").ProcessId })
        foreach ($path in @($sample,(Join-Path $retained '.helper-retained.json'))) {
            $locked = [IO.File]::Open($path,'Open','Read','Read')
            try {
                $PSNativeCommandUseErrorActionPreference = $false
                if (![IO.File]::ReadAllBytes($path).Length) { throw 'Expected readable content.' }
                $check = @(& $coordinator 'check-business-uninstall' (Join-Path $data 'server') $accepted.authorizationId 'retain' $Mode 2>$null)
                if ($LASTEXITCODE -ne 66 -or $check.Count -ne 1 -or $check[0] -cne 'business-check-blocked') {
                    throw 'Nginx preflight missed a delete-denying reader.'
                }
            } finally { $locked.Dispose() }
            $check = @(& $coordinator 'check-business-uninstall' (Join-Path $data 'server') $accepted.authorizationId 'retain' $Mode 2>$null)
            if ($LASTEXITCODE -ne 0 -or $check.Count -ne 1 -or $check[0] -cne 'business-check-ok') {
                throw 'Nginx preflight failed after releasing the reader.'
            }
        }
        Assert-Health
        $after = @(foreach ($service in $services) { (Get-CimInstance Win32_Service -Filter "Name='$service'").ProcessId })
        if (Compare-Object $before $after) { throw 'Service restarted during Nginx preflight.' }
        Write-Output 'PASS WindowsSystem Nginx preflight blocked readable file and witness without delete sharing, same approval accepted after release, service processes unchanged'
        Check-Site $retained $false
        Write-Output 'PASS WindowsSystem rejected unconfirmed, altered and revoked Nginx plans and blocked equal-length drift and locked contents before stop'
        if ($ExerciseNginxRecoveryOnly) { Test-RetainedInterruption }
        if ($nginxClient) {
            $child = $null
            if ($ExerciseNginxAndroidOnly) {
                Assert-TestListener
                [Console]::WriteLine("MOBILE $port $accountName $script:certificatePin $($id.ToString('D'))")
                if ([Console]::ReadLine() -cnotmatch '\A(uplan-[a-f0-9]{32}) (ngx-[a-f0-9]{32}-[a-f0-9]{64}) (ngx-[a-f0-9]{32}-[a-f0-9]{64})\z') {
                    throw 'Invalid Android Nginx selection.'
                }
                $selection = @{Plan=$Matches[1];Revoked=$Matches[2];Code=$Matches[3]}
            } else {
                $handoff = Start-DesktopHandoff 'nginx' $id.ToString('D')
                $child = $handoff.Child
                $selection = $handoff.Selection
            }
            try {
                $pattern = '\Angx-' + $id.ToString('N') + '-[a-f0-9]{64}\z'
                if ($selection.Code -cnotmatch $pattern -or $selection.Revoked -cnotmatch $pattern -or
                    $selection.Code -ceq $selection.Revoked -or $selection.Plan -cnotmatch '\Auplan-[a-f0-9]{32}\z' -or
                    $selection.Plan -ceq $accepted.planId -or ($child -and $selection.Revision -cne $witness.Tree.Revision)) {
                    throw 'Invalid Nginx selection.'
                }
                Assert-Blocked @{NginxRetentionAuthorization=$selection.Revoked} $denied
                Assert-Blocked $flags $denied
                $flags = @{NginxRetentionAuthorization=$selection.Code}
                $accepted = @{planId=$selection.Plan}
                if ($child) {
                    Write-Output 'PASS Windows desktop Nginx HWND, matching inventory, cancellation, hidden code, revocation and supersession'
                } else {
                    Write-Output 'PASS WindowsSystem Android Nginx cancelled, revoked first grant and superseded previous selection'
                }
                $result = Invoke-Removal $flags
                if ($child) {
                    $child.StandardInput.WriteLine('REMOVED')
                    $reply = $child.StandardOutput.ReadLineAsync()
                    if (!$reply.Wait(30000) -or $reply.Result -cne 'CLOSED' -or !$child.WaitForExit(10000) -or $child.ExitCode) {
                        throw 'Desktop Nginx handoff did not close.'
                    }
                    Write-Output 'PASS Windows desktop cleared displayed Nginx authorization after offline removal'
                } else {
                    [Console]::WriteLine('MOBILE REMOVED')
                    if ([Console]::ReadLine() -cne 'CLOSED') { throw 'Android Nginx handoff did not close.' }
                    Write-Output 'PASS WindowsSystem Android cleared displayed Nginx authorization after offline removal'
                }
            } finally {
                if ($child) {
                    $child.StandardInput.Close()
                    if (!$child.WaitForExit(5000)) { $child.Kill() }
                    $child.Dispose()
                }
            }
        } else { $result = Invoke-Removal $flags }
        $stage = @($result.completed | Where-Object stage -ceq 'ProcessExplicitBusinessData')
        if ($stage.Count -ne 1 -or $stage[0].targetId -cne ('webserver.nginx-retained.' + $id.ToString('N')) -or
            (Test-Path -LiteralPath $retained)) { throw 'Wrong retained deletion.' }
        if ($ExerciseNginxRecoveryOnly) {
            $journal = Join-Path (Split-Path -Parent $retained) ('nginx-removing-' + $id.ToString('N') + '.json')
            if (Test-Path -LiteralPath $journal) { throw 'Recovery record remained.' }
            Write-Output 'PASS WindowsSystem stage six reconciled the committed Nginx receipt and cleared only the pending journal'
        } else { Write-Output 'PASS WindowsSystem only approved retained Nginx tree removed by stage six' }
        Install-Candidate
        Assert-NginxIdentity
        Connect-NginxTest
        Assert-RetainedNginxReceipt
        if ($ExerciseNginxDesktopOnly) {
            $proof = $id.ToString('D') + '|' + $accepted.planId + '|' + $witness.Tree.Revision
            $handoff = Start-DesktopHandoff 'nginx' $proof
            $child = $handoff.Child
            try {
                if ($handoff.Selection.Verified -ne $true -or !$child.WaitForExit(10000) -or $child.ExitCode) {
                    throw 'Desktop receipt lookup failed.'
                }
            } finally {
                $child.StandardInput.Close()
                if (!$child.WaitForExit(5000)) { $child.Kill() }
                $child.Dispose()
            }
            Write-Output 'PASS Windows desktop reopened empty Nginx inventory and matched original receipt ID and revision after reinstall'
        }
        $last = Invoke-Removal @{RemoveData=$true;ConfirmRemoveData=$true}
        if ($last.completed[-1].stage -cne 'CleanPlatformData' -or (Test-Path -LiteralPath $data)) { throw 'Purge incomplete.' }
        Write-Output 'PASS WindowsSystem Nginx removal receipt retained after reinstall, cancelled plan absent, spent code refused and final purge complete'
        return
    }
    [IO.Directory]::Move($retained, $saved)
    $last = Invoke-Removal @{RemoveData=$true;ConfirmRemoveData=$true}
    if ($last.completed[-1].stage -ne 'CleanPlatformData' -or (Test-Path -LiteralPath $data)) { throw 'Purge incomplete.' }
    Check-Site $saved $false
    Write-Output 'PASS retained Nginx data blocked purge after reinstall, isolated fixture handoff survived final platform purge'
    Remove-Item -LiteralPath $saved -Recurse -Force
}
# Private empty VM only. No executable Docker commands, daemon changes or
# platform registration. Serve a fixed read-only inventory while the test runs.
function New-ComposeInventoryFixture {
    # Build in a new directory below the disposable installation. Only the test Core sees it on PATH.
    $dir = Join-Path $program 'inventory-fixture'
    New-Item -ItemType Directory -Path $dir | Out-Null
    $source = Join-Path $dir 'Inventory.cs'
    $exe = Join-Path $dir 'docker.exe'
    $code = @'
using System;
class Inventory {
    static int Main(string[] args) {
        if (Environment.GetEnvironmentVariable("DOCKER_HOST") != "npipe:////./pipe/docker_engine") return 64;
        switch (String.Join("\n", args)) {
            case "version\n--format\n{{json .Server}}":
                Console.WriteLine("{\"Version\":\"fixture\",\"Os\":\"windows\",\"Arch\":\"amd64\"}");
                return 0;
            case "compose\nls\n--all\n--format\njson":
                Console.WriteLine("[]");
                return 0;
            case "ps\n-a\n--no-trunc\n--format\n{{.ID}}\t{{.Names}}\t{{.Image}}\t{{.State}}\t{{.Status}}":
            case "ps\n--all\n--format\n{{.Label \"com.docker.compose.project\"}}\t{{.Label \"com.docker.compose.project.config_files\"}}":
            case "image\nls\n--no-trunc\n--format\n{{.ID}}\t{{.Repository}}\t{{.Tag}}\t{{.Size}}\t{{.CreatedSince}}":
            case "network\nls\n--no-trunc\n--format\n{{.ID}}\t{{.Name}}\t{{.Driver}}\t{{.Scope}}":
            case "volume\nls\n--format\n{{.Name}}\t{{.Driver}}\t{{.Mountpoint}}":
                return 0;
            default: return 64;
        }
    }
}
'@
    if ($exerciseDeployment) { $code = $code.Replace('\"windows\"','\"linux\"') }
    [IO.File]::WriteAllText($source,$code)
    try {
        & "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /noconfig /target:exe "/out:$exe" $source | Out-Null
        if ($LASTEXITCODE -or !(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Inventory fixture build failed.' }
    } finally { [IO.File]::Delete($source) }
    return $dir
}

function Start-ComposePipeFixture {
    if ((!$simulateCompose -and !$exerciseDeployment) -or !$ConfirmMachineChanges -or (Get-Command docker.exe -ErrorAction SilentlyContinue) -or
        (Get-Service '*docker*' -ErrorAction SilentlyContinue) -or
        ([IO.Directory]::GetFiles('\\.\pipe\') -like '*\docker_engine')) { throw 'Docker already present.' }
    $readers = if ($personalCompose -or $personalDeployment) {
        $identity.User.Value
    } else {
        'S-1-5-32-544'
        ([Security.Principal.NTAccount]::new('NT SERVICE','RelaxKonOSServer')).Translate([Security.Principal.SecurityIdentifier]).Value
    }
    $acl = [IO.Pipes.PipeSecurity]::new()
    $acl.SetAccessRuleProtection($true,$false)
    foreach ($sid in $readers) {
        $acl.AddAccessRule([IO.Pipes.PipeAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),'ReadWrite, CreateNewInstance','Allow'))
    }
    # An SSH administrator also carries the Network SID on local calls.
    # Enforce locality at the pipe boundary and restrict access by SID.
    if (-not ('ComposeFixturePipe' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public static class ComposeFixturePipe
{
    [StructLayout(LayoutKind.Sequential)]
    struct Security { public int Size; public IntPtr Descriptor; public int Inherit; }

    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern SafePipeHandle CreateNamedPipe(string name, uint flags, uint mode,
        uint instances, uint output, uint input, uint timeout, ref Security security);

    public static SafePipeHandle Open(byte[] descriptor)
    {
        var pin = GCHandle.Alloc(descriptor, GCHandleType.Pinned);
        try
        {
            var security = new Security { Size = Marshal.SizeOf<Security>(), Descriptor = pin.AddrOfPinnedObject() };
            // Duplex, overlapped, first instance only, reject remote clients.
            var handle = CreateNamedPipe(@"\\.\pipe\docker_engine", 0x40080003, 8, 1, 4096, 4096, 0, ref security);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            return handle;
        }
        finally { pin.Free(); }
    }
}
'@
    }
    $handle = [ComposeFixturePipe]::Open($acl.GetSecurityDescriptorBinaryForm())
    try { $pipe = [IO.Pipes.NamedPipeServerStream]::new('InOut',$true,$false,$handle) }
    catch { $handle.Dispose(); throw }
    $state = [hashtable]::Synchronized(@{ Changed=$false; ChangedReads=0; Volume=$false; BusyReads=0; ImageReads=0; Connections=0; Requests=0; Stop=$false })
    try {
        $job = Start-ThreadJob -ArgumentList $pipe,$state -ScriptBlock {
            param($pipe,$state)
            $ErrorActionPreference = 'Stop'
            while (!$state.Stop) {
                $pipe.WaitForConnection()
                $state.Connections++
                $inputStream = [IO.StreamReader]::new($pipe,[Text.Encoding]::ASCII,$false,4096,$true)
                try {
                    while ($line = $inputStream.ReadLine()) {
                        while ($inputStream.ReadLine()) { }
                        $body = switch -CaseSensitive ($line) {
                            'GET /v1.47/info HTTP/1.1' {
                                if ($state.Changed) { $state.ChangedReads++; '{"ID":"replaced","OSType":"linux","Architecture":"amd64"}' }
                                else { '{"ID":"fixture-daemon","OSType":"linux","Architecture":"amd64"}' }
                            }
                            'GET /v1.47/containers/json?all=1 HTTP/1.1' { '[]' }
                            'GET /v1.47/images/json?all=1 HTTP/1.1' { $state.ImageReads++; '[]' }
                            'GET /v1.47/networks HTTP/1.1' { '[]' }
                            'GET /v1.47/volumes HTTP/1.1' {
                                if ($state.Volume) {
                                    $state.BusyReads++
                                    '{"Volumes":[{"Name":"busy","Labels":{"com.docker.compose.project":"retired"},"Driver":"local","Options":null}],"Warnings":null}'
                                } else { '{"Volumes":[],"Warnings":null}' }
                            }
                            default { throw 'Unexpected engine request.' }
                        }
                        $state.Requests++
                        $nl = [Environment]::NewLine
                        $bytes = [Text.Encoding]::ASCII.GetBytes("HTTP/1.1 200 OK$nl" + "Content-Length: $($body.Length)$nl$nl$body")
                        $pipe.Write($bytes)
                    }
                } finally {
                    $inputStream.Dispose()
                    if (!$state.Stop) { $pipe.Disconnect() }
                }
            }
        }
        return @{Pipe=$pipe; State=$state; Job=$job}
    } catch { $pipe.Dispose(); throw }
}

function Remove-InboundTestLedger {
    if ((Read-Record).installationId -ne $original[0]) { throw 'Wrong test data directory.' }
    foreach ($relative in 'Proxy\state\inbound\proxy-server.protected.expiry','Proxy\state\inbound\proxy-server.protected',
            'Proxy\config\inbound\proxy-server.head') {
        $path = Join-Path $data $relative
        for ($entry = $path; $entry -ne $env:ProgramData; $entry = Split-Path -Parent $entry) {
            if (!$entry -or (Get-Item -LiteralPath $entry -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Unexpected test path.'
            }
        }
        Remove-Item -LiteralPath $path -Force
    }
}

function Start-PersonalDeploymentFixture([switch]$UseInventory) {
    # Only this child Core may see the synthetic CLI or alternate storage roots.
    $previousHost = $env:DOCKER_HOST
    $previousPath = $env:Path
    $previousCatalog = $env:ApplicationDeployments__RootDirectory
    $previousInputs = $env:ApplicationDeployments__SecretDirectory
    if ($previousCatalog -or $previousInputs) { throw 'Unexpected personal deployment overrides.' }
    try {
        if ($UseInventory) {
            if (!$cli -or !(Test-Path -LiteralPath "$cli\docker.exe" -PathType Leaf)) { throw 'Missing inventory fixture.' }
            $env:DOCKER_HOST = 'npipe:////./pipe/docker_engine'
            $env:Path = "$cli;$previousPath"
        }
        if ($customCatalog) { $env:ApplicationDeployments__RootDirectory = "data/$leafName" }
        if ($separateInputs) { $env:ApplicationDeployments__SecretDirectory = $inputsRoot }
        Start-PersonalServer $program $data
    } finally {
        $env:ApplicationDeployments__SecretDirectory = $previousInputs
        $env:ApplicationDeployments__RootDirectory = $previousCatalog
        $env:Path = $previousPath
        $env:DOCKER_HOST = $previousHost
    }
}
function Assert-DeploymentSibling($Original, $Target, $Remaining) {
    # A count and the owner alone also match a duplicated or rewritten revision.
    $prior = @($Original.revisions | Where-Object applicationId -CEQ $Target.id | Sort-Object id)
    $current = @($Remaining.revisions | Sort-Object id)
    if (!$Target.id -or $prior.Count -ne 2 -or !$prior[0].id -or !$prior[1].id -or
        $prior[0].id -eq $prior[1].id -or $Remaining.applications.Count -ne 1 -or
        $current.Count -ne 2 -or
        (ConvertTo-Json -InputObject $Target -Depth 100 -Compress -WarningAction Stop) -cne
        (ConvertTo-Json -InputObject $Remaining.applications[0] -Depth 100 -Compress -WarningAction Stop) -or
        (ConvertTo-Json -InputObject $prior -Depth 100 -Compress -WarningAction Stop) -cne
        (ConvertTo-Json -InputObject $current -Depth 100 -Compress -WarningAction Stop)) {
        throw 'Unselected deployment or its revisions changed.'
    }
}
function Assert-DetachedDeployment([string]$Directory, [bool]$Split, [hashtable]$Expected) {
    $inputs = if ($Split) { Join-Path $Directory 'private-inputs' } else { $Directory }
    foreach ($folder in @($Directory,$inputs)) {
        $item = Get-Item -LiteralPath $folder -Force -ErrorAction Stop
        if (!$item.PSIsContainer -or $item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Unexpected detached deployment directory.'
        }
    }
    foreach ($leaf in 'catalog.json','operations.json','secrets.json') {
        $parent = if ($leaf -eq 'secrets.json') { $inputs } else { $Directory }
        $file = Join-Path $parent $leaf
        $entry = Get-Item -LiteralPath $file -Force -ErrorAction Stop
        if ($entry.PSIsContainer -or $entry.Attributes -band [IO.FileAttributes]::ReparsePoint -or
            $Expected[$leaf] -cne (Get-FileHash -LiteralPath $file -ErrorAction Stop).Hash) {
            throw "Detached deployment changed $leaf."
        }
    }
}
function Test-RetainedDeploymentUninstall {
    # These three test ledgers come from --export-retained-deployment. Only the
    # Linux catalog service can perform the original template installation.
    $separateInputs = $ExerciseDeploymentSplitOnly -or $ExerciseDeploymentLockedOnly -or $ExerciseDeploymentBatchOnly
    $customCatalog = $ExerciseDeploymentCustomOnly -or $separateInputs
    $leafName = if ($customCatalog) { 'registered-deployments' } else { 'application-deployments' }
    $root = Join-Path $data "server\$leafName"
    $inputsRoot = if ($separateInputs) { Join-Path $data 'server\private-inputs' } else { $root }
    $inputFile = Join-Path $inputsRoot 'secrets.json'
    $archive = Join-Path $PSScriptRoot 'retained-deployment.zip'
    $service = 'HKLM:\SYSTEM\CurrentControlSet\Services\RelaxKonOSServer'
    if (!$personalDeployment -and (Get-Item $service).GetValueNames() -contains 'Environment') { throw 'Unexpected service environment.' }
    $pipe = Start-ComposePipeFixture
    function Stop-DeploymentFixture {
        if ($personalDeployment) {
            Assert-TestListener
            Stop-PersonalServer $program $data -Drain
        } else { Stop-Service RelaxKonOSServer }
    }
    function Start-DeploymentFixture([string[]] $variables) {
        if ($personalDeployment) {
            Start-PersonalDeploymentFixture -UseInventory:([bool]$variables.Count)
            for ($i=0; $i -lt 60; $i++) {
                try { Assert-Health; break } catch { Start-Sleep -Milliseconds 500 }
            }
            Assert-Health
            Assert-TestListener
            return
        }
        if ((Get-Item $service).GetValueNames() -contains 'Environment') { throw 'Unexpected service environment.' }
        if ($customCatalog) { $variables += "ApplicationDeployments__RootDirectory=data/$leafName" }
        if ($separateInputs) { $variables += "ApplicationDeployments__SecretDirectory=$inputsRoot" }
        New-ItemProperty -Path $service -Name Environment -PropertyType MultiString -Value $variables | Out-Null
        try {
            Start-Service RelaxKonOSServer
            for ($i=0; $i -lt 60; $i++) {
                try { Assert-Health; break } catch { Start-Sleep -Milliseconds 500 }
            }
            Assert-Health
        } finally { Remove-ItemProperty -Path $service -Name Environment }
    }
    function Connect-DeploymentFixture {
        $body = @{identifier=$accountName; password=$credential.GetNetworkCredential().Password; deviceName='P5 Deployment'; clientPlatform='windows'; clientVersion='1.0.0'}
        $login = Invoke-BookmarkTest 'auth/login' ($body | ConvertTo-Json -Compress) | ConvertFrom-Json
        if (!$login.tokens.accessToken -or $login.assignedRole -ne 'controller') { throw 'Missing deployment controller.' }
        $headers.Authorization = 'Bearer ' + $login.tokens.accessToken
    }
    try {
        $cli = New-ComposeInventoryFixture
        if ($personalDeployment) {
            . (Join-Path $program 'deployment\windows\RelaxKonOSPersonalRuntime.ps1')
        }
        Stop-DeploymentFixture
        $null = [IO.Directory]::CreateDirectory($root)
        if ((Get-Item -LiteralPath $root).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link.' }
        if ($separateInputs) {
            if (Test-Path -LiteralPath $inputsRoot) { throw 'Unexpected secret root.' }
            $null = [IO.Directory]::CreateDirectory($inputsRoot)
            if ((Get-Item -LiteralPath $inputsRoot).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link.' }
        }
        $zip = [IO.Compression.ZipFile]::OpenRead($archive)
        try {
            if ($zip.Entries.Count -ne 3) { throw 'Unexpected deployment input.' }
            foreach ($leaf in 'catalog.json','operations.json','secrets.json') {
                $entry = $zip.GetEntry($leaf)
                if (!$entry -or $entry.Length -gt 65536) { throw 'Missing fixture ledger.' }
                $file = if ($leaf -eq 'secrets.json') { $inputFile } else { Join-Path $root $leaf }
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$file,$false)
            }
        } finally { $zip.Dispose() }
        $records = [IO.File]::ReadAllText("$root\catalog.json") | ConvertFrom-Json -DateKind String
        $instance = $records.applications | Where-Object name -CEQ 'retained-site'
        $other = $records.applications | Where-Object name -CEQ 'upgrade-site'
        if (!$instance -or !$other -or $instance.desiredState -cne 'Retained' -or $records.applications.Count -ne 2) {
            throw 'Unexpected deployment inventory.'
        }
        $id = [guid]$instance.id
        $hex = $id.ToString('N')
        $operations = (Get-FileHash "$root\operations.json").Hash
        $protected = ([IO.File]::ReadAllText($inputFile) | ConvertFrom-Json).entries
        $sibling = ($protected | Where-Object applicationId -EQ $other.id | ConvertTo-Json -Depth 100 -Compress -WarningAction Stop)
        if ($protected.Count -ne 2 -or !$sibling) { throw 'Expected two test secrets.' }
        $variables = @('DOCKER_HOST=npipe:////./pipe/docker_engine',("Path=$cli;" + [Environment]::GetEnvironmentVariable('Path','Machine')))
        Start-DeploymentFixture $variables
        Write-Output "PASS $modeLabel loaded synthetic retained deployment with read-only CLI and pipe fixtures"
        Connect-DeploymentFixture
        $route = "application-deployments/applications/$id/catalog-removal"
        function New-DeploymentApproval {
            $review = Invoke-BookmarkTest "$route/uninstall/review" '' | ConvertFrom-Json -DateKind String
            if ($review.applicationId -ne $id -or $review.secretVersionCount -ne 1 -or $review.revisionCount -ne 1 -or
                $review.preservedVolumeCount -ne 1 -or $review.name -cne $instance.name) { throw 'Incorrect deployment review.' }
            $confirmation = @{review=$review; confirmedName=$instance.name; confirmedApplicationId=$id} | ConvertTo-Json -Depth 5 -Compress
            Invoke-BookmarkTest "$route/apply" $confirmation 409
            $grant = Invoke-BookmarkTest "$route/uninstall/authorize" $confirmation | ConvertFrom-Json
            if ($grant.planId -cne $review.planId -or $grant.authorizationId -cnotmatch "\Adpl-$hex-[a-f0-9]{64}\z") {
                throw 'Wrong deployment grant.'
            }
            return $grant
        }
        $old = New-DeploymentApproval
        $revoke = @{authorizationId=$old.authorizationId} | ConvertTo-Json -Compress
        Invoke-BookmarkTest 'application-deployments/catalog-removal/uninstall/revoke' $revoke 204
        Assert-Blocked @{DeploymentAuthorization=$old.authorizationId} 'Business approval or purge blocked.'
        $grant = New-DeploymentApproval
        $code = $grant.authorizationId
        Assert-Blocked @{DeploymentAuthorization=$code;RemoveData=$true;ConfirmRemoveData=$true} 'Invalid retained deployment approval or uninstall mode.'
        Assert-Blocked @{DeploymentAuthorization=$code;ResumePlan=('uplan-' + ('a'*32))} 'Invalid retained deployment approval or uninstall mode.'
        if ($separateInputs) {
            $before = (Get-FileHash -LiteralPath $inputFile).Hash
            $savedInput = Join-Path $inputsRoot 'original'
            [IO.File]::Move($inputFile,$savedInput)
            [IO.File]::Copy($savedInput,$inputFile)
            Assert-Blocked @{DeploymentAuthorization=$code} 'Business approval or purge blocked.'
            if ($before -cne (Get-FileHash -LiteralPath $inputFile).Hash) { throw 'Changed replacement.' }
            [IO.File]::Move($savedInput,$inputFile,$true)
            Write-Output "PASS $modeLabel separate secret file replacement with identical ciphertext refused before stop"
        }
        $pipe.State.Changed = $true
        Assert-Blocked @{DeploymentAuthorization=$code} 'Business approval or purge blocked.'
        if (!$pipe.State.ChangedReads) { throw 'Missing engine observation.' }
        $pipe.State.Changed = $false
        Write-Output "PASS $modeLabel deployment review, immediate-proof isolation, revoke, purge, resume and changed daemon refused before shutdown"
        [IO.File]::Delete("$cli\docker.exe")
        [IO.Directory]::Delete($cli,$false)
        if ($ExerciseDeploymentLockedOnly -or $ExerciseDeploymentBatchOnly) {
            $batch = @{}
            if ($ExerciseDeploymentBatchOnly) {
                $principals = 'proxy-server/principals'
                $headers['Idempotency-Key'] = [guid]::NewGuid().ToString()
                try {
                    $job = Invoke-BookmarkTest $principals '{"displayName":"Unprocessed"}' 202 | ConvertFrom-Json
                } finally { $headers.Remove('Idempotency-Key') }
                for ($i=0; $i -lt 80; $i++) {
                    $row = Invoke-BookmarkTest "proxy-server/operations/$($job.operationId)" '' 200 GET | ConvertFrom-Json
                    if ($row.state -notin 'queued','running') { break }
                    Start-Sleep -Milliseconds 250
                }
                if ($row.state -ne 'succeeded') { throw 'Principal creation failed.' }
                $owners = Invoke-BookmarkTest $principals '' 200 GET | ConvertFrom-Json -NoEnumerate
                if ($owners.Count -ne 1 -or !$owners[0].id -or $owners[0].credentialCount -ne 0) { throw 'Unexpected principal.' }
                $principalId = [guid]$owners[0].id
                $principalRoute = "$principals/$principalId/uninstall"
                function New-PrincipalApproval {
                    $offer = Invoke-BookmarkTest "$principalRoute/review" ''
                    $body = '{"review":' + $offer + ',"confirmed":true}'
                    $approved = Invoke-BookmarkTest "$principalRoute/authorize" $body | ConvertFrom-Json
                    if ($approved.principalId -ne $principalId -or $approved.planId -cne ($offer | ConvertFrom-Json).planId) {
                        throw 'Wrong principal approval.'
                    }
                    return $approved
                }
                $last = New-PrincipalApproval
                $bookmarks = 'browser/bookmarks'
                Invoke-BookmarkTest $bookmarks '{"title":"First","url":"https://first.example/"}' 201
                $offer = Invoke-BookmarkTest "$bookmarks/uninstall/review" ''
                $body = '{"review":' + $offer + ',"confirmedDataId":"browser.bookmarks"}'
                $first = Invoke-BookmarkTest "$bookmarks/uninstall/authorize" $body | ConvertFrom-Json
                if ($first.count -ne 1 -or $first.planId -cne ($offer | ConvertFrom-Json).planId) { throw 'Wrong first grant.' }
                $batch = @{InboundAuthorization=$last.authorizationId;BookmarkAuthorization=$first.authorizationId}
                function Assert-BatchBoundary {
                    $done = Invoke-BookmarkTest "$bookmarks/removal/receipts/$($first.planId)" '' 200 GET | ConvertFrom-Json
                    if ($done.removed -ne 1 -or $done.planId -cne $first.planId -or $done.dataId -cne 'browser.bookmarks' -or
                        (Invoke-BookmarkTest $bookmarks '' 200 GET) -cne '[]') { throw 'Wrong bookmark boundary.' }
                    # The removal revision is authenticated with a per-process key.
                    $current = Invoke-BookmarkTest $principals '' 200 GET | ConvertFrom-Json -NoEnumerate
                    if ($current.Count -ne 1 -or $current[0].id -ne $principalId -or
                        $current[0].displayName -cne $owners[0].displayName -or $current[0].credentialCount -ne 0 -or
                        $current[0].relaxKonOSUserId -cne $owners[0].relaxKonOSUserId -or
                        $current[0].removalRevision -cnotmatch '^[A-F0-9]{64}$' -or
                        $current[0].removalRevision -ceq $owners[0].removalRevision) { throw 'Wrong principal boundary.' }
                    Invoke-BookmarkTest "$principals/uninstall/receipts/$($last.planId)" '' 404 GET
                }
            }
            $expectedFailure = 'uninstall.system_deployment_removal_uncertain'
            if ($personalDeployment) {
                $expectedFailure = 'uninstall.user_deployment_removal_uncertain'
                $beforeLock = Get-PersonalRecordProcess
                $helperId = (Get-CimInstance Win32_Service -Filter "Name='$($services[0])'").ProcessId
                if (!$helperId) { throw 'Missing personal Helper before deployment lock.' }
            }
            # Reads remain possible, including preflight. Deny the atomic replacement
            # only until the coordinator reports the failed business-data stage.
            $held = [IO.File]::Open($inputFile,'Open','Read','ReadWrite')
            $checkpoints = [Collections.Generic.List[string]]::new()
            try {
                & $uninstall @options -ExpectedInstallationId $original[0] -DeploymentAuthorization $code @batch | ForEach-Object {
                    if ("$_" -clike 'uninstall-execution *') { $checkpoints.Add($_) }
                }
                throw 'Locked input unexpectedly replaced.'
            } catch {
                if ($_.Exception.Message -cne 'Business removal failed. Check the execution and record receipts.') { throw }
            } finally { $held.Dispose() }
            if ($checkpoints.Count -ne 1) { throw 'Expected one partial receipt.' }
            $failure = $checkpoints[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
            $pending = [IO.File]::ReadAllText("$root\catalog.json") | ConvertFrom-Json
            if ($failure.succeeded -ne $false -or $failure.failed.Count -ne 1 -or
                $failure.failed[0].stage -cne 'ProcessExplicitBusinessData' -or
                $failure.failed[0].targetId -cne "application-deployments.instances.$hex" -or
                $failure.failed[0].errorCode -cne $expectedFailure -or
                $failure.notExecuted[-1].stage -cne 'RemovePrograms' -or !(Read-Record).installed -or
                !$pending.secretPublication -or $pending.removals.Count -ne 1 -or
                $pending.removals[0].receipt.planId -cne $grant.planId -or
                $before -cne (Get-FileHash -LiteralPath $inputFile).Hash) { throw 'Unexpected partial retirement.' }
            if ($ExerciseDeploymentBatchOnly) {
                if ($checkpoints[0] -match 'bkm-|dpl-|inp-' -or $failure.completed.Count -ne 4 -or
                    $failure.completed[3].targetId -cne 'browser.bookmarks' -or $failure.notExecuted.Count -ne 3 -or
                    $failure.notExecuted[0].stage -cne 'ProcessExplicitBusinessData' -or
                    $failure.notExecuted[0].targetId -cne ('proxy.principals.' + $principalId.ToString('N')) -or
                    ($failure.notExecuted[1..2].targetId -join ',') -cne 'executor.guardian,platform.binaries') {
                    throw 'Wrong failed batch order.'
                }
                Write-Output 'PASS bookmark completed, deployment uncertain, principal and both program steps not executed'
            } elseif ($failure.notExecuted[0].stage -cne 'RemovePrograms') { throw 'Unexpected remaining business step.' }
            if ($personalDeployment) {
                Assert-PersonalBusinessStop $failure $beforeLock $helperId
                Write-Output 'PASS WindowsUser deployment decision retained after Core drain with original Helper and program'
            }
            Write-Output 'PASS locked deployment secret stopped stage six after catalog decision and before program removal'
            $pendingHash = (Get-FileHash "$root\catalog.json").Hash
            [IO.File]::Move($inputFile,$savedInput)
            [IO.File]::Copy($savedInput,$inputFile)
            if (!$personalDeployment) {
                foreach ($name in 'RelaxKonOSPrivilegedHelper','RelaxKonOSGuardian','RelaxKonOSProxyExpiry',
                    'RelaxKonOSCertificateRenewal','RelaxKonOSSubscriptionRefresh', 'RelaxKonOSTunnelWatch') { Start-Service -Name $name }
            }
            Start-DeploymentFixture @()
            Connect-DeploymentFixture
            if ($ExerciseDeploymentBatchOnly) { Assert-BatchBoundary }
            Invoke-BookmarkTest "$route/receipts/$($grant.planId)" '' 503 GET
            Stop-DeploymentFixture
            if ($pendingHash -cne (Get-FileHash "$root\catalog.json").Hash -or
                $before -cne (Get-FileHash -LiteralPath $inputFile).Hash) { throw 'Recovery changed a replacement.' }
            Write-Output 'PASS restart rejected identical replacement ciphertext, retained decision and withheld receipt'
            [IO.File]::Move($savedInput,$inputFile,$true)
            if ($ExerciseDeploymentLockedOnly) {
                # Restore the real ciphertext first. The operation file alone must prevent recovery.
                $historyFile = Join-Path $root 'operations.json'
                $savedHistory = Join-Path $root 'operations.original'
                [IO.File]::Move($historyFile,$savedHistory)
                [IO.File]::Copy($savedHistory,$historyFile)
                if ((Get-FileHash -LiteralPath $historyFile).Hash -cne $operations) { throw 'Changed history fixture.' }
                Start-DeploymentFixture @()
                Connect-DeploymentFixture
                Invoke-BookmarkTest "$route/receipts/$($grant.planId)" '' 503 GET
                Stop-DeploymentFixture
                if ($pendingHash -cne (Get-FileHash -LiteralPath "$root\catalog.json").Hash -or
                    $before -cne (Get-FileHash -LiteralPath $inputFile).Hash -or
                    $operations -cne (Get-FileHash -LiteralPath $historyFile).Hash -or
                    $operations -cne (Get-FileHash -LiteralPath $savedHistory).Hash) {
                    throw 'Unexpected change during history isolation.'
                }
                [IO.File]::Move($savedHistory,$historyFile,$true)
                Write-Output 'PASS original ciphertext with identical replacement operation ledger refused on restart, 503 receipt and unchanged ledgers'
            }
            Start-DeploymentFixture @()
            Connect-DeploymentFixture
            $recovered = Invoke-BookmarkTest "$route/receipts/$($grant.planId)" '' 200 GET | ConvertFrom-Json
            if ($recovered.applicationId -ne $id -or $recovered.planId -cne $grant.planId -or
                ([IO.File]::ReadAllText("$root\catalog.json") | ConvertFrom-Json).secretPublication) {
                throw 'Expected original receipt and resolved publication.'
            }
            Assert-Blocked @{DeploymentAuthorization=$code} 'Business approval or purge blocked.'
            Write-Output 'PASS original secret file restored, startup finished the same plan and refused replay'
            if ($ExerciseDeploymentBatchOnly) {
                Assert-BatchBoundary
                Assert-Blocked @{BookmarkAuthorization=$first.authorizationId} 'Business approval or purge blocked.'
                Assert-Blocked @{InboundAuthorization=$last.authorizationId} 'Business approval or purge blocked.'
                Write-Output 'PASS completed bookmark receipt and untouched principal survived both restarts, all three old grants refused'
                $fresh = New-PrincipalApproval
                if ($fresh.planId -ceq $last.planId -or $fresh.authorizationId -ceq $last.authorizationId) { throw 'Reused grant.' }
                $retry = Invoke-Removal @{InboundAuthorization=$fresh.authorizationId}
                if (!$retry.succeeded -or $retry.completed.Count -ne 6 -or
                    $retry.completed[3].targetId -cne $failure.notExecuted[0].targetId) { throw 'Wrong remaining target.' }
                Write-Output 'PASS new approval selected only the unprocessed principal before program removal'
            } elseif ($personalDeployment) {
                $retained = Invoke-Removal @{}
                Assert-PersonalRecordRemoval $retained $false @()
            } else {
                & $uninstall @options -ExpectedInstallationId $original[0] | Out-Null
            }
            Assert-Removed
        } else {
            $lines = @(& $uninstall @options -ExpectedInstallationId $original[0] -DeploymentAuthorization $code |
                Where-Object { "$_" -clike 'uninstall-execution *' })
            Assert-Removed
            $result = $lines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
            if ($lines.Count -ne 1 -or !$result.succeeded -or $result.completed[3].stage -cne 'ProcessExplicitBusinessData' -or
                $result.completed[3].targetId -cne "application-deployments.instances.$hex" -or
                $result.completed[4].stage -cne 'RemovePrograms' -or $pipe.Job.State -ne 'Running') { throw 'Unexpected deployment stages.' }
            if ($personalDeployment) { Assert-PersonalRecordRemoval $result $false @("application-deployments.instances.$hex") }
        }
        $after = [IO.File]::ReadAllText("$root\catalog.json") | ConvertFrom-Json -DateKind String
        $secrets = ([IO.File]::ReadAllText($inputFile) | ConvertFrom-Json).entries
        Assert-DeploymentSibling $records $other $after
        if ($operations -cne (Get-FileHash "$root\operations.json").Hash -or $secrets.Count -ne 1 -or
            $sibling -cne ($secrets[0] | ConvertTo-Json -Depth 100 -Compress -WarningAction Stop)) { throw 'Unexpected sibling or operation change.' }
        $retainedHashes = @{
            'catalog.json' = (Get-FileHash -LiteralPath "$root\catalog.json").Hash
            'operations.json' = $operations
            'secrets.json' = (Get-FileHash -LiteralPath $inputFile).Hash
        }
        Write-Output "PASS $modeLabel stage six retired one deployment with its revision and secret, preserved sibling ciphertext and operations"
    } finally {
        $pipe.State.Stop = $true
        $pipe.Pipe.Dispose()
        $pipe.Job | Remove-Job -Force
    }
    Install-Candidate
    if ((Read-Identity)[0] -cne $original[0]) { throw 'Installation identity changed.' }
    if ($customCatalog) {
        Stop-DeploymentFixture
        Start-DeploymentFixture @()
        if (Test-Path -LiteralPath "$data\server\application-deployments\catalog.json") {
            throw 'Unexpected catalog in default directory.'
        }
    }
    Connect-DeploymentFixture
    $receipt = Invoke-BookmarkTest "$route/receipts/$($grant.planId)" '' 200 GET | ConvertFrom-Json
    if ($receipt.applicationId -ne $id -or $receipt.planId -cne $grant.planId) { throw 'Missing deployment receipt.' }
    if ($ExerciseDeploymentBatchOnly) {
        $done = Invoke-BookmarkTest "$bookmarks/removal/receipts/$($first.planId)" '' 200 GET | ConvertFrom-Json
        $final = Invoke-BookmarkTest "$principals/uninstall/receipts/$($fresh.planId)" '' 200 GET | ConvertFrom-Json
        Invoke-BookmarkTest "$principals/uninstall/receipts/$($last.planId)" '' 404 GET
        if ($done.planId -cne $first.planId -or $done.removed -ne 1 -or $final.planId -cne $fresh.planId -or
            $final.principalId -ne $principalId -or (Invoke-BookmarkTest $principals '' 200 GET) -cne '[]') {
            throw 'Unexpected recovered batch receipts.'
        }
        Assert-Blocked @{InboundAuthorization=$fresh.authorizationId} 'Business approval or purge blocked.'
        Write-Output 'PASS reinstall recovered original bookmark and deployment receipts, only the fresh principal receipt exists'
    }
    Assert-Blocked @{DeploymentAuthorization=$code} 'Business approval or purge blocked.'
    # The encrypted inbound ledger is checked before the deployment inventory.
    $purgeBlocker = if ($ExerciseDeploymentBatchOnly) {
        '*unresolved proxy ownership: Proxy\state\inbound\proxy-server.protected'
    } else { '*application-deployments.state*' }
    Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} $purgeBlocker
    if ($separateInputs) {
        if (Test-Path -LiteralPath "$root\secrets.json") { throw 'Unexpected colocated secrets.' }
        Write-Output "PASS $modeLabel restored both registered roots and the original scoped removal receipt"
    }
    if ($customCatalog) {
        Write-Output "PASS $modeLabel registered custom deployment root and recovered scoped receipt outside the default location"
    }
    Write-Output "PASS $modeLabel same identity, recovered deployment receipt, refused replay and protected remaining data"
    & $uninstall @options -ExpectedInstallationId $original[0] | Out-Null
    Assert-Removed
    if ($ExerciseDeploymentBatchOnly) { Remove-InboundTestLedger }
    $saved = Join-Path $PSScriptRoot 'deployment-sibling'
    if ((Test-Path $saved) -or (Get-Item -LiteralPath $root).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected sibling path.' }
    [IO.Directory]::Move($root,$saved)
    if ($separateInputs) {
        if ((Get-Item -LiteralPath $inputsRoot).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link.' }
        [IO.Directory]::Move($inputsRoot,"$saved\private-inputs")
    }
    Install-Candidate
    $purged = Invoke-Removal @{RemoveData=$true;ConfirmRemoveData=$true}
    if ($personalDeployment) { Assert-PersonalRecordRemoval $purged $true @() }
    if (Test-Path -LiteralPath $data) { throw 'Unexpected final purge.' }
    Assert-DetachedDeployment $saved $separateInputs $retainedHashes
    $layout = if ($separateInputs) { 'separate' } else { 'colocated' }
    Write-Output "PASS $modeLabel $layout deployment catalog, operations and sibling ciphertext unchanged across reinstall and purge"
    Remove-Item -LiteralPath $outside
    Write-Output "PASS $modeLabel detached sibling retained through final test purge"
}

function Test-ComposeUninstall {
    $version = (Read-Record).version
    $config = Join-Path $program "versions\$version\server\appsettings.host.json"
    $leaf = if ($personalCompose) { 'compose' } else { 'docker-compose' }
    $root = Join-Path $data $leaf
    if (([IO.File]::ReadAllText($config) | ConvertFrom-Json).DockerCompose.DataDirectory -ne $root) {
        throw 'Unverified Compose configuration.'
    }
    if ($personalCompose -and !(Test-Path -LiteralPath $root)) {
        New-Item -ItemType Directory -Path $root | Out-Null
    }
    if ((Get-Item -LiteralPath $root).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unverified Compose root.' }
    if ($clientCompose) {
        if ((Get-Item -LiteralPath $config).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked settings.' }
        $originalSettings = [IO.File]::ReadAllBytes($config)
        $settings = [IO.File]::ReadAllText($config) | ConvertFrom-Json -AsHashtable -DateKind String
        $base = Join-Path $data 'projects-private'
        New-Item -ItemType Directory -Path $base | Out-Null
        Set-Acl -LiteralPath $base -AclObject (Get-Acl -LiteralPath $root)
        $root = Join-Path $base 'compose'
        New-Item -ItemType Directory -Path $root | Out-Null
        $settings.DockerCompose.DataDirectory = $root
    }
    $ledger = Join-Path $root 'stack-operations.json'
    if (!(Test-Path -LiteralPath $ledger)) { [IO.File]::WriteAllText($ledger,'{"entries":[],"audit":[]}') }
    $before = (Get-FileHash -LiteralPath $ledger).Hash
    function Digest([string]$text) { [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($text))) }
    $projects = @(if ($composeBatch) { 'second','retired' } else { 'retired' })
    foreach ($name in (@($projects) + 'untouched')) {
        $folder = Join-Path $root $name
        New-Item -ItemType Directory -Path $folder | Out-Null
        $source = 'services: {}'
        $resolved = '{"services":{}}'
        [IO.File]::WriteAllText("$folder\compose.source.yaml",$source)
        [IO.File]::WriteAllText("$folder\compose.resolved.yaml",$resolved)
        [IO.File]::WriteAllText("$folder\compose.receipt",(Digest ((Digest ($name + [char]10 + $source)) + (Digest $resolved))))
    }
    $saved = @(Get-ChildItem "$root\untouched" -File | Get-FileHash | ForEach-Object Hash)
    $fixture = $child = $cliDir = $null
    try {
        if ($simulateCompose) {
            $fixture = Start-ComposePipeFixture
            if ($personalCompose) {
                Assert-TestListener
                . (Join-Path $program 'deployment\windows\RelaxKonOSPersonalRuntime.ps1')
                Stop-PersonalServer $program $data -Drain
                $previousHost = $env:DOCKER_HOST
                try {
                    $env:DOCKER_HOST = 'npipe:////./pipe/docker_engine'
                    Start-PersonalServer $program $data
                } finally { $env:DOCKER_HOST = $previousHost }
                for ($i=0; $i -lt 60; $i++) {
                    try { Assert-Health; break } catch { Start-Sleep -Milliseconds 500 }
                }
                Assert-Health
                Assert-TestListener
            } else {
                $service = 'HKLM:\SYSTEM\CurrentControlSet\Services\RelaxKonOSServer'
                if ((Get-Item $service).GetValueNames() -contains 'Environment') { throw 'Unexpected service environment.' }
                $variables = @('DOCKER_HOST=npipe:////./pipe/docker_engine')
                if ($clientCompose) {
                    $cliDir = New-ComposeInventoryFixture
                    $variables += "Path=$cliDir;" + [Environment]::GetEnvironmentVariable('Path','Machine')
                }
                Stop-Service RelaxKonOSServer
                New-ItemProperty -Path $service -Name Environment -PropertyType MultiString -Value $variables | Out-Null
                try {
                    if ($clientCompose) { [IO.File]::WriteAllText($config, ($settings | ConvertTo-Json -Compress -Depth 100)) }
                    Start-Service RelaxKonOSServer
                    for ($i=0; $i -lt 60; $i++) {
                        try { Assert-Health; break } catch { Start-Sleep -Milliseconds 500 }
                    }
                    Assert-Health
                } finally {
                    Remove-ItemProperty -Path $service -Name Environment
                    if ($clientCompose) { [IO.File]::WriteAllBytes($config,$originalSettings) }
                }
            }
            if ($clientCompose) { Write-Output "PASS $modeLabel nested Compose directory configured with temporary read-only CLI fixture" }
            Write-Output "PASS $modeLabel disposable read-only pipe fixture active, no real Docker engine"
        }
        if ($remoteCompose) {
            Assert-TestListener
            [Console]::WriteLine("MOBILE $port $accountName $($projects -join ',')")
            $response = [Console]::ReadLine()
            $pattern = ($projects | ForEach-Object { 'cps-' + (Digest $_).Substring(0,32).ToLowerInvariant() + '-[a-f0-9]{64}' }) -join ','
            if (!$response -or $response -cnotmatch "\A($pattern) ($pattern)\z") { throw 'Invalid private Compose response.' }
            $revoked, $code = $response.Split(' ')
            if (@($response -split '[, ]' | Sort-Object -Unique).Count -ne (2 * $projects.Count)) { throw 'Reused Compose grant.' }
            if ($fixture.Job.State -ne 'Running') { throw 'Missing pipe fixture.' }
            if ($composeAndroid) {
                if (!$fixture.State.ImageReads) { throw 'Missing Android image inventory.' }
                Write-Output "PASS $modeLabel Android queried image inventory through the read-only pipe"
            } else {
                Write-Output "PASS $modeLabel remote desktop returned ordered Compose grants"
            }
        } elseif ($ExerciseComposeDesktopOnly) {
            $handoff = Start-DesktopHandoff 'compose' ''
            $child = $handoff.Child
            $revoked = $handoff.Revoked
            $code = $handoff.Code
            Write-Output "PASS $modeLabel desktop login, inventory, first grant closed and distinct replacement revealed"
        } else {
            $body = @{identifier=$accountName; password=$credential.GetNetworkCredential().Password; deviceName='P5 Compose'; clientPlatform='windows'; clientVersion='1.0.0'}
            $login = Invoke-BookmarkTest 'auth/login' ($body | ConvertTo-Json -Compress) | ConvertFrom-Json
            if (!$login.tokens.accessToken -or $login.assignedRole -ne 'controller') { throw 'Missing Compose controller.' }
            $headers.Authorization = 'Bearer ' + $login.tokens.accessToken
            function New-ComposeGrant([string]$Project='retired') {
                $review = Invoke-BookmarkTest "docker/compose/sources/$Project/uninstall/review" '' | ConvertFrom-Json -DateKind String
                $confirmation = @{review=$review; confirmed=$true} | ConvertTo-Json -Depth 5 -Compress
                $grant = Invoke-BookmarkTest "docker/compose/sources/$Project/uninstall/authorize" $confirmation | ConvertFrom-Json
                if ($grant.planId -cne $review.planId -or $grant.projectName -cne $Project -or
                    $grant.authorizationId -cnotmatch '\Acps-[a-f0-9]{32}-[a-f0-9]{64}\z') { throw 'Wrong Compose grant.' }
                return $grant.authorizationId
            }
            $revoked = New-ComposeGrant
            Invoke-BookmarkTest 'docker/compose/sources/uninstall/revoke' (@{authorizationId=$revoked} | ConvertTo-Json -Compress) 204
            $code = New-ComposeGrant
            if ($composeBatch) {
                $other = New-ComposeGrant 'second'
                $code = "$other,$code"
            }
        }
        if ($composeBatch) {
            $first, $last = $code.Split(',')
            $stale = $revoked.Split(',')[-1]
            Assert-Blocked @{ComposeAuthorizations="$last,$stale"} 'Duplicate Compose project.'
            Assert-Blocked @{ComposeAuthorizations="$first,$stale"} 'Business approval or purge blocked.'
            Write-Output "PASS $modeLabel duplicate project and revoked final grant blocked the entire Compose batch"
        }
        Assert-Blocked @{ComposeAuthorizations=$revoked} 'Business approval or purge blocked.'
        Assert-Blocked @{ComposeAuthorizations=$code; RemoveData=$true; ConfirmRemoveData=$true} 'Invalid Compose source approval or uninstall mode.'
        Assert-Blocked @{ComposeAuthorizations=$code; ResumePlan=('uplan-' + ('a'*32))} 'Invalid Compose source approval or uninstall mode.'
        if ($fixture) {
            $fixture.State.Volume = $true
            Assert-Blocked @{ComposeAuthorizations=$code} 'Business approval or purge blocked.'
            if (!$fixture.State.BusyReads) { throw 'Offline preflight never queried the busy volume.' }
            $fixture.State.Volume = $false
            Write-Output "PASS $modeLabel simulated project volume blocked uninstall before service stop"
        }
        Write-Output "PASS $modeLabel authenticated Compose review, revoke, purge and resume refusal with unchanged service PIDs"
        if ($cliDir) {
            [IO.File]::Delete("$cliDir\docker.exe")
            [IO.Directory]::Delete($cliDir,$false)
            $cliDir = $null
        }
        $lines = @(& $uninstall @options -ExpectedInstallationId $original[0] -ComposeAuthorizations $code |
            Where-Object { "$_" -clike 'uninstall-execution *' })
        Assert-Removed
        $result = $lines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
        $business = @($result.completed | Where-Object stage -CEQ 'ProcessExplicitBusinessData')
        $expected = @($projects | ForEach-Object { 'docker.compose-sources.' + (Digest $_).Substring(0,32).ToLowerInvariant() })
        if ($lines.Count -ne 1 -or $lines[0] -cmatch 'cps-' -or !$result.succeeded -or
            ($business.targetId -join ',') -cne ($expected -join ',') -or
            $result.completed[3 + $expected.Count].stage -cne 'RemovePrograms' -or
            @($projects | Where-Object { Test-Path -LiteralPath (Join-Path $root $_) }).Count -or
            $before -cne (Get-FileHash -LiteralPath $ledger).Hash -or
            (Compare-Object $saved @(Get-ChildItem "$root\untouched" -File | Get-FileHash | ForEach-Object Hash))) {
            throw 'Unexpected Compose removal scope.'
        }
        if ($personalCompose) { Assert-PersonalRecordRemoval $result $false $expected }
        if ($composeBatch) {
            Write-Output "PASS $modeLabel removed both Compose sources in order, sibling and ledger intact"
        } else {
            Write-Output "PASS $modeLabel stage 6 removed one Compose source, sibling and ledger intact"
        }
        if ($remoteCompose) {
            [Console]::WriteLine('MOBILE REMOVED')
            if ([Console]::ReadLine() -cne 'CLOSED') { throw 'Remote Compose dialog did not finish.' }
        } elseif ($child) {
            $child.StandardInput.WriteLine('REMOVED')
            if (!$child.WaitForExit(30000) -or $child.ExitCode -ne 0 -or $child.StandardOutput.ReadLine() -cne 'CLOSED') {
                throw 'Desktop did not clear the grant after shutdown.'
            }
            Write-Output 'PASS desktop cleared both displayed codes and reported uncertain revocation after server shutdown'
        }
        if ($fixture) {
            if ($fixture.Job.State -ne 'Running' -or $fixture.State.Connections -lt 7) { throw 'Missing pipe observation.' }
            Write-Output "PASS read-only fixture observed $($fixture.State.Connections) connections and $($fixture.State.Requests) GETs"
        }
    } finally {
        if ($child) {
            $child.StandardInput.Close()
            if (!$child.WaitForExit(5000)) { $child.Kill() }
            $child.Dispose()
        }
        if ($cliDir) {
            [IO.File]::Delete("$cliDir\docker.exe")
            [IO.Directory]::Delete($cliDir,$false)
        }
        if ($fixture) {
            $fixture.State.Stop = $true
            $fixture.Pipe.Dispose()
            $fixture.Job | Remove-Job -Force
        }
    }
    Install-Candidate
    if ((Read-Identity)[0] -cne $original[0]) { throw 'Installation identity changed.' }
    Assert-Blocked @{ComposeAuthorizations=$code} 'Business approval or purge blocked.'
    if ($composeBatch) {
        foreach ($item in $code.Split(',')) {
            Assert-Blocked @{ComposeAuthorizations=$item} 'Business approval or purge blocked.'
        }
        if (!$clientCompose) { Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} "*docker.$leaf.sources*" }
        Write-Output "PASS $modeLabel replay of either Compose grant refused after reinstall"
    }
    if ($clientCompose) {
        Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} 'purge-blocked retained=docker.custom-compose.sources. Data was preserved.'
        Write-Output "PASS $modeLabel custom Compose sibling blocked data purge after reinstall with default configuration"
    }
    $savedFolder = Join-Path $PSScriptRoot 'compose-sibling'
    if (Test-Path $savedFolder) { throw 'Unexpected sibling.' }
    [IO.Directory]::Move("$root\untouched",$savedFolder)
    $purged = Invoke-Removal @{RemoveData=$true;ConfirmRemoveData=$true}
    if ($personalCompose) { Assert-PersonalRecordRemoval $purged $true @() }
    if ((Test-Path $data) -or (Compare-Object $saved @(Get-ChildItem $savedFolder -File | Get-FileHash | ForEach-Object Hash))) {
        throw 'Unexpected final purge.'
    }
    foreach ($leaf in 'compose.source.yaml','compose.resolved.yaml','compose.receipt') { [IO.File]::Delete((Join-Path $savedFolder $leaf)) }
    [IO.Directory]::Delete($savedFolder,$false)
    Remove-Item -LiteralPath $outside
    Write-Output "PASS $modeLabel same-identity reinstall refused replay, fresh purge preserved independent sibling"
}

function Assert-OrphanedInbound {
    $ledger = Join-Path $data 'Proxy\state\inbound\proxy-server.protected'
    $head = Join-Path $data 'Proxy\config\inbound\proxy-server.head'
    foreach ($file in ($ledger+'.uninstall'),($head+'.uninstall'),($ledger+'.expiry'),($ledger+'.expiry.new')) {
        for ($dir = Split-Path -Parent $file; $dir -ne $env:ProgramData; $dir = Split-Path -Parent $dir) {
            if (!$dir -or (Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Unexpected inbound test directory.'
            }
        }
        $bytes = [Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
        $opened = [IO.File]::Open($file,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
        try { $opened.Write($bytes,0,$bytes.Length) } finally { $opened.Dispose() }
        try {
            Invoke-CertificateFixtureRequest GET proxy-server/credentials $null 409 -ExpectedProblem 'proxy_server.recovery_required'
            Invoke-CertificateFixtureRequest POST proxy-server/principals @{displayName='Rejected'} 409 ([guid]::NewGuid()) -ExpectedProblem 'proxy_server.recovery_required'
            Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} '*purge-blocked retained=proxy.inbound*'
            if ((Test-Path -LiteralPath $ledger) -or (Test-Path -LiteralPath $head)) { throw 'Recreated a missing generation.' }
        } finally {
            if (((Get-Item -LiteralPath $file -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                (Get-FileHash -LiteralPath $file).Hash -cne [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))) {
                throw 'Orphaned evidence changed.'
            }
            Remove-Item -LiteralPath $file -Force
        }
        if (Invoke-CertificateFixtureRequest GET proxy-server/credentials) { throw 'Unexpected ledger after removing the fixture.' }
        Write-Output "PASS WindowsSystem orphan $(Split-Path -Leaf $file) refused reads, queued changes and purge before stop"
    }
}

function Grant-Access([string]$capability, [string]$target) {
    $password = if ($personalCertificate) { $credential.GetNetworkCredential().Password } else { $secret }
    $grant = Invoke-CertificateFixtureRequest POST 'privileged/elevation' @{
        capability=$capability; target=$target; password=$password
    }
    if (!$grant.elevated) { throw 'Certificate elevation failed.' }
}

function New-TestCertificate([string[]]$domains) {
    Grant-Access CertificateCreateSelfSigned 'certificates/self-signed'
    $issued = Invoke-CertificateFixtureRequest POST 'certificates/self-signed' @{domains=$domains;validityDays=7} 202 ([guid]::NewGuid())
    Wait-CertificateFixtureOperation $issued.certificateId $issued.operationId
    return Invoke-CertificateFixtureRequest GET "certificates/$($issued.certificateId)"
}

function Test-BusinessOrder {
    # No live grants, installation paths or replies reach this protocol check.
    $coordinator = Join-Path $program ('versions\' + (Read-Record).version + '\server\RelaxKonOS.Server.exe')
    $probe = Join-Path $PSScriptRoot 'uninstall-order-probe'
    if (Test-Path -LiteralPath $probe) { throw 'Order test directory occupied.' }
    $suffix = '-' + ('a'*32) + '-' + ('b'*63)
    $before = @(foreach ($service in $services) { (Get-CimInstance Win32_Service -Filter "Name='$service'").ProcessId })
    foreach ($case in @(@('crt','inc',66), @('inc','crt',64), @('tdf','sub',64), @('sub','sub',64))) {
        $start = [Diagnostics.ProcessStartInfo]::new($coordinator)
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardInput = $start.RedirectStandardOutput = $start.RedirectStandardError = $true
        $selection = $case[0] + $suffix + 'b,' + $case[1] + $suffix + 'c'
        foreach ($part in @('coordinate-system-uninstall',('a'*64),'retain','absent',"$probe\program","$probe\data",'none',$selection)) {
            $start.ArgumentList.Add($part)
        }
        $child = [Diagnostics.Process]::Start($start)
        try {
            $child.StandardInput.Close()
            if (!$child.WaitForExit(15000) -or $child.ExitCode -ne $case[2] -or
                $child.StandardOutput.ReadToEnd() -or $child.StandardError.ReadToEnd()) {
                throw 'Unexpected coordinator order check result.'
            }
        } finally {
            if (!$child.HasExited) { $child.Kill(); $child.WaitForExit() }
            $child.Dispose()
        }
    }
    $after = @(foreach ($service in $services) { (Get-CimInstance Win32_Service -Filter "Name='$service'").ProcessId })
    if ((Test-Path -LiteralPath $probe) -or (Compare-Object $before $after)) { throw 'Coordinator changed the host.' }
    Write-Output 'PASS WindowsSystem coordinator refused category inversions and repeated record before inventory or stop'
}
# Independent calculation over this fixture's ciphertext. Only the installed
# services can authenticate it under their service SIDs and original key ring.
function Get-InboundFixtureReference {
    $ledger = Join-Path $data 'Proxy\state\inbound\proxy-server.protected'
    $head = Join-Path $data 'Proxy\config\inbound\proxy-server.head'
    $hex = (Get-FileHash -LiteralPath $ledger).Hash + (Get-FileHash -LiteralPath $head).Hash
    return 'RK-INBOUND-1-' + [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Convert]::FromHexString($hex)))
}

function Test-InboundServiceCheckpoint([string]$Earlier) {
    $units = @('RelaxKonOSServer', 'RelaxKonOSProxyExpiry')
    $keys = @{}
    foreach ($unit in $units) {
        $key = "HKLM:\SYSTEM\CurrentControlSet\Services\$unit"
        $service = Get-CimInstance Win32_Service -Filter "Name='$unit'"
        if ($service.StartName -ne 'NT AUTHORITY\LocalService' -or $service.State -ne 'Running' -or
            (Get-Item -LiteralPath $key).GetValueNames() -contains 'Environment') { throw 'Unexpected service registration.' }
        $keys[$unit] = $key
    }
    Stop-Service RelaxKonOSGuardian
    Stop-Service -Name $units
    $latest = Get-InboundFixtureReference
    if ($Earlier -cnotmatch '^RK-INBOUND-1-[0-9A-F]{64}$' -or $Earlier -ceq $latest) { throw 'Expected a different reference.' }
    $folder = Join-Path $program ('versions\' + (Read-Record).version + '\server')
    $core = Get-Content -Raw -LiteralPath (Join-Path $folder 'appsettings.host.json') | ConvertFrom-Json
    $expiry = Get-Content -Raw -LiteralPath (Join-Path $folder 'appsettings.proxy-expiry.json') | ConvertFrom-Json
    $instance = [guid]::ParseExact($core.Observability.InstanceId, 'D')
    if ($instance -eq [guid]::Empty -or $instance -ne [guid]$expiry.Observability.InstanceId) {
        throw 'The two services must have the same instance ID.'
    }
    Test-InboundCheckpointPair
    Stop-Service RelaxKonOSGuardian
    Stop-Service -Name $units
    $latest = Get-InboundFixtureReference
    if ($Earlier -ceq $latest) { throw 'Missing earlier generation.' }
    if ($RemoteInboundCheckpoint) {
        # Synthetic exports only. Send through the controller's private
        # channel, never in test logs, service environment or HTTP requests.
        [Console]::WriteLine("KEEPER INIT $instance $Earlier $latest")
        $remote = [Console]::ReadLine() | ConvertFrom-Json
        if ($remote.Url -cnotmatch ('^https://[0-9.]+:[0-9]+/v1/inbound/' + $instance + '/latest$') -or
            $remote.Pin -cnotmatch '^[0-9A-F]{64}$' -or $remote.Authority -cnotmatch '^[A-Za-z0-9+/]{1,8192}={0,2}$') {
            throw 'Invalid test keeper configuration.'
        }
        Test-InboundCheckpointPair $remote -CrossHost
        [Console]::WriteLine('KEEPER FINISH')
        if ([Console]::ReadLine() -cne 'VERIFIED') { throw 'Remote service request counts did not match.' }
        Write-Output 'PASS WindowsSystem two remote rollback refusals and two independent matching reads confirmed'
        return
    }
    Add-Type -Path (Join-Path $PSScriptRoot 'WindowsInboundCheckpointFixture.cs')
    $fixture = [WindowsInboundCheckpointFixture]::new($instance, $Earlier)
    try { Test-InboundCheckpointPair $fixture } finally { $fixture.Dispose() }
    Write-Output 'PASS WindowsSystem HTTPS custodian received four distinct challenges at the installed instance route'
}

# Called only with Guardian and both service processes stopped.
function Test-InboundCheckpointPair($Keeper = $null, [switch]$CrossHost) {
    $machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine','Registry64')
    $acl = [System.Security.AccessControl.RegistrySecurity]::new()
    $acl.SetSecurityDescriptorSddlForm('O:BAD:P(A;;KA;;;BA)(A;;KA;;;SY)(A;;KR;;;LS)')
    $policy = $machine.CreateSubKey('SOFTWARE\RelaxKonOS',
        [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, $acl)
    $id = $instance.ToString('D')
    try {
        if ($policy.GetValueNames() -contains 'InboundRecovery') { throw 'Existing machine recovery policy.' }
        $settings = [string[]]@($id, $Earlier)
        if ($Keeper) { $settings = [string[]]@($id, $Keeper.Url, $Keeper.Pin, $Keeper.Authority) }
        $policy.SetValue('InboundRecovery', $settings, 'MultiString')
        try {
            # Dot-source so manual rotation also changes the cleanup expectation.
            . Invoke-InboundCheckpointPair
        } finally {
            Assert-InboundFixturePolicy
            $policy.DeleteValue('InboundRecovery')
        }
    } finally {
        $policy.Dispose()
        $machine.Dispose()
    }
}

function Assert-InboundFixturePolicy {
    $current = $policy.GetValue('InboundRecovery')
    if ($current -isnot [string[]] -or ![string]::Equals(($current -join "`0"), ($settings -join "`0"),
        [StringComparison]::Ordinal)) { throw 'Machine policy changed during test. Inspect before cleanup.' }
}

function Invoke-InboundCheckpointPair {
    $kind = if ($CrossHost) { 'remote HTTPS' } elseif ($Keeper) { 'HTTPS' } else { 'manual' }
    $localKeeper = $Keeper -and !$CrossHost
    $before = if ($localKeeper) { $Keeper.Count } else { 0 }
    $scm = (Get-Process -Name services).Id
    foreach ($unit in $units) {
        $source = 'checkpoint-' + [guid]::NewGuid().ToString('N')
        # Windows can truncate the image name in process trace events.
        # Match the service manager's child to its own termination by PID.
        $filter = "ProcessName LIKE 'RelaxKonOS.Ser%'"
        $null = Register-CimIndicationEvent -SourceIdentifier $source -Query (
            "SELECT * FROM Win32_ProcessStopTrace WHERE $filter AND ExitStatus=66")
        try {
            $null = Register-CimIndicationEvent -SourceIdentifier "$source-start" -Query (
                "SELECT * FROM Win32_ProcessStartTrace WHERE $filter AND ParentProcessID=$scm")
            Assert-InboundFixturePolicy
            try { Start-Service $unit -ErrorAction Stop } catch [Microsoft.PowerShell.Commands.ServiceCommandException] {}
            $spawn = Wait-Event -SourceIdentifier "$source-start" -Timeout 12
            $stopped = Wait-Event -SourceIdentifier $source -Timeout 12
            if (!$spawn -or !$stopped -or $stopped.SourceEventArgs.NewEvent.ExitStatus -ne 66 -or
                $stopped.SourceEventArgs.NewEvent.ProcessID -ne $spawn.SourceEventArgs.NewEvent.ProcessID -or
                (Get-Service $unit).Status -ne 'Stopped' -or (Get-InboundFixtureReference) -cne $latest) {
                throw 'Service did not refuse the earlier generation.'
            }
            if ($localKeeper -and $Keeper.Count -ne (++$before)) { throw 'Missing or repeated HTTPS request.' }
            Write-Output "PASS WindowsSystem $kind $unit refused stale recovery reference with exit 66 and preserved current files"
        } finally {
            Unregister-Event -SourceIdentifier "$source-start" -ErrorAction SilentlyContinue
            Remove-Event -SourceIdentifier "$source-start" -ErrorAction SilentlyContinue
            Unregister-Event -SourceIdentifier $source
            Remove-Event -SourceIdentifier $source -ErrorAction SilentlyContinue
        }
    }
    if ($CrossHost) {
        [Console]::WriteLine('KEEPER RESTORE')
        if ([Console]::ReadLine() -cne 'RESTORED') { throw 'Remote registry not restored.' }
    } elseif ($Keeper) { $Keeper.Publish($latest) }
    else {
        Assert-InboundFixturePolicy
        $replacement = [string[]]@($id, $latest)
        $policy.SetValue('InboundRecovery', $replacement, 'MultiString')
        $settings = $replacement
    }
    $running = @{}
    foreach ($unit in $units) {
        Assert-InboundFixturePolicy
        Start-Service $unit
        $running[$unit] = (Get-CimInstance Win32_Service -Filter "Name='$unit'").ProcessId
        if ($localKeeper -and $Keeper.Count -ne (++$before)) { throw 'Missing or repeated HTTPS request.' }
    }
    if ($localKeeper -and $Keeper.Count -ne 4) { throw 'Expected four independent HTTPS challenges.' }
    Start-Service RelaxKonOSGuardian
    for ($attempt=0; $attempt -lt 40; $attempt++) {
        try { Assert-Health; break } catch { Start-Sleep -Milliseconds 500 }
    }
    Assert-Health
    foreach ($unit in $units) {
        if (!$running[$unit] -or $running[$unit] -ne (Get-CimInstance Win32_Service -Filter "Name='$unit'").ProcessId -or
            (Get-Item -LiteralPath $keys[$unit]).GetValueNames() -contains 'Environment') { throw 'Unexpected restart or test environment.' }
    }
    Assert-InboundFixturePolicy
    $blocked = 'Complete inbound recovery and verify both services before uninstalling.'
    Assert-Blocked @{} $blocked
    Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} $blocked
    Assert-InboundFixturePolicy
    Write-Output "PASS WindowsSystem $kind recovery blocked both retention and purge before service shutdown"
    if ($localKeeper -and $Keeper.Count -ne 4) { throw 'Unexpected HTTPS retry.' }
    Write-Output "PASS WindowsSystem $kind installed Core and expiry service accepted matching checkpoint with stable processes and HTTPS health"
}

function Test-InboundCredentialUninstall {
    if ($ExerciseInboundUninstallOnly) { Test-BusinessOrder }
    function Invoke-Draft([string]$method, [string]$route, [hashtable]$body, [string]$problem = '', [guid]$key = [guid]::NewGuid()) {
        $job = Invoke-CertificateFixtureRequest $method $route $body 202 $key
        for ($i=0; $i -lt 80; $i++) {
            $row = Invoke-CertificateFixtureRequest GET "proxy-server/operations/$($job.operationId)"
            if ($row.state -notin 'queued','running') { break }
            Start-Sleep -Milliseconds 250
        }
        $expected = if ($problem) { 'failed' } else { 'succeeded' }
        if ($row.state -ne $expected -or [string]$row.problemCode -cne $problem) {
            throw "Unexpected inbound operation result $($row.state) $($row.problemCode)"
        }
        if ($PSBoundParameters.ContainsKey('key')) { return $job.operationId }
    }
    function Complete-InboundRetirement {
        function Assert-RetiredPair {
            $state = Join-Path $data 'Proxy\state\inbound'
            $authority = Join-Path $data 'Proxy\config\inbound'
            $archive = Join-Path $state 'proxy-server.receipts'
            $seal = Join-Path $authority 'proxy-server.receipts.seal'
            if ((Get-ChildItem -LiteralPath $state -Force -Filter 'proxy-server.protected*') -or
                (Get-ChildItem -LiteralPath $authority -Force -Filter 'proxy-server.head*') -or
                [Convert]::ToHexString([IO.File]::ReadAllBytes($seal)) -cne (Get-FileHash -LiteralPath $archive).Hash) {
                throw 'Wrong scope of retirement.'
            }
        }
        if ($deferredRetirement) {
            Assert-Blocked @{InboundAuthorization=$cancelledCode} 'Business approval or purge blocked.'
            $lines = @(& $uninstall @options -ExpectedInstallationId $original[0] -InboundAuthorization $accepted.authorizationId |
                Where-Object { "$_" -clike 'uninstall-execution *' })
            if ($lines.Count -ne 1 -or $lines[0] -match 'inr-') { throw 'Invalid retirement report.' }
            $result = $lines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
            $steps = @($result.completed | Where-Object stage -ceq 'ProcessExplicitBusinessData')
            if (!$result.succeeded -or $steps.Count -ne 1 -or
                $steps[0].targetId -cne ('proxy.inbound-retirement.' + $retired.planId.Substring(6))) {
                throw 'Incorrect retirement target.'
            }
            Write-Output 'PASS WindowsSystem cancelled retirement blocked before stop and exact stage six target committed'
            if ($RetirementHandoff -and $ExerciseInboundAndroidOnly) {
                [Console]::WriteLine('MOBILE REMOVED')
                if ([Console]::ReadLine() -cne 'CLOSED') { throw 'Android retirement dialog did not close.' }
                Write-Output 'PASS Windows Android retirement dialog cleared after shutdown'
            } elseif ($RetirementHandoff) {
                $child.StandardInput.WriteLine('REMOVED')
                if (!$child.WaitForExit(25000) -or $child.ExitCode -ne 0 -or $child.StandardOutput.ReadLine() -cne 'CLOSED') {
                    throw 'Retirement dialog did not clear the code after shutdown.'
                }
                Write-Output 'PASS Windows desktop cleared the retirement code and reported uncertain revocation after shutdown'
            }
        } else {
            Assert-RetiredPair
            & $uninstall @options -ExpectedInstallationId $original[0] | Out-Null
        }
        Assert-Removed
        Assert-RetiredPair
        Install-Candidate
        if ((Read-Record).installationId -ne $original[0]) { throw 'Changed identity after retirement.' }
        if ($deferredRetirement) {
            Assert-Blocked @{InboundAuthorization=$accepted.authorizationId} 'Business approval or purge blocked.'
            Write-Output 'PASS WindowsSystem retained receipt pair verified and spent retirement grant rejected after reinstall'
        }
        Assert-TestListener
        $http = [CertificateFixtureClient]::Open($url,$script:certificatePin)
        try {
            $null = Connect-CertificateFixture $credential
            $result = Invoke-CertificateFixtureRequest GET "$retire/receipts/$($retired.planId)"
            if ($InboundRetirement -or $deferredRetirement) {
                Invoke-CertificateFixtureRequest GET "$retire/receipts/$cancelled" $null 404
            } elseif ($ExerciseInboundRuntimeOnly) {
                foreach ($item in $requests) {
                    $job = Invoke-CertificateFixtureRequest POST $item.route $item.body 202 $item.key
                    $row = Invoke-CertificateFixtureRequest GET "proxy-server/operations/$($item.operation)"
                    $expected = if ($item.problem) { 'failed' } else { 'succeeded' }
                    if ($job.operationId -ne $item.operation -or $row.state -ne $expected -or
                        [string]$row.problemCode -cne [string]$item.problem) {
                        throw 'Operation identity or outcome changed after reinstall.'
                    }
                }
            } else {
                $previous = Invoke-CertificateFixtureRequest GET "proxy-server/drafts/uninstall/receipts/$($accepted.planId)"
                if ($previous.draftId -ne $target.id) { throw 'Draft receipt changed.' }
            }
            $replay = Invoke-CertificateFixtureRequest PUT proxy-server/configuration $save 202 $saveKey
            $configuration = (Invoke-CertificateFixtureRequest GET proxy-server/configuration).configuration
            if ($result.planId -cne $retired.planId -or $result.configurationRevision -ne $retired.configurationRevision -or
                $result.retainedReceiptCount -ne $retired.retainedReceiptCount -or
                !$operation -or $operation -ne $replay.operationId -or $configuration.inbounds.Count -or
                $configuration.revision -ne $retired.configurationRevision -or (Invoke-CertificateFixtureRequest GET $base) -or
                (Invoke-CertificateFixtureRequest GET proxy-server/principals)) { throw 'Replay or receipt failure after retirement.' }
            Invoke-CertificateFixtureRequest POST "$retire/review" $null 409
            if ($InboundRetirement -or $deferredRetirement) {
                Write-Output 'PASS WindowsSystem cancelled plan absent, confirmed receipt present and save returned original operation after reinstall'
            } elseif ($ExerciseInboundRuntimeOnly) {
                Write-Output 'PASS WindowsSystem draft, committed, rejected and compensated publications and both removals replayed original outcomes after reinstall'
            } else {
                Write-Output 'PASS WindowsSystem retired receipt, draft receipt and original operation ID survived reinstall without recreating live state'
            }
        } finally { $http.Dispose() }
        Assert-RetiredPair
        & $uninstall @options -ExpectedInstallationId $original[0] -RemoveData -ConfirmRemoveData | Out-Null
        Assert-Removed
        if (Test-Path -LiteralPath $data) { throw 'Unexpected retained data.' }
        Remove-Item -LiteralPath $outside
        Write-Output 'PASS WindowsSystem disposed isolated inbound fixtures through product retirement and final platform purge'
        return
    }
    Assert-TestListener
    $url = "https://127.0.0.1:$port/api/v1.0/"
    $base = 'proxy-server/credentials'
    if ($ExerciseInboundRuntimeOnly) {
        . (Join-Path $PSScriptRoot 'WindowsInboundRuntimeFixture.ps1')
        return
    }
    if ($InboundRetirement -or $deferredRetirement) {
        $retire = 'proxy-server/ledger/retirement'
        $saveKey = [guid]::NewGuid()
        $save = @{expectedRevision=0; inbounds=@()}
        $http = [CertificateFixtureClient]::Open($url,$script:certificatePin)
        try {
            $null = Connect-CertificateFixture $credential
            $operation = Invoke-Draft PUT proxy-server/configuration $save -key $saveKey
            if ($deferredRetirement) {
                $offline = "$retire/uninstall"
                $online = Invoke-CertificateFixtureRequest POST "$retire/review"
                Invoke-CertificateFixtureRequest POST "$offline/authorize" @{review=$online;confirmed=$true} 400
                function New-RetirementGrant {
                    $review = Invoke-CertificateFixtureRequest POST "$offline/review"
                    if ($review.configurationRevision -ne 1 -or $review.retainedReceiptCount -ne 1 -or
                        $review.planId -cnotmatch '\Auplan-[a-f0-9]{32}\z') { throw 'Wrong retirement review.' }
                    Invoke-CertificateFixtureRequest POST "$retire/confirm" @{review=$review;confirmed=$true} 400
                    Invoke-CertificateFixtureRequest POST "$offline/authorize" @{review=$review;confirmed=$false} 400
                    $approved = Invoke-CertificateFixtureRequest POST "$offline/authorize" @{review=$review;confirmed=$true}
                    if ($approved.planId -cne $review.planId -or $approved.authorizationId -cnotmatch
                        ('\Ainr-' + $review.planId.Substring(6) + '-[0-9a-f]{64}\z')) { throw 'Wrong retirement authorization.' }
                    return $approved
                }
                $first = New-RetirementGrant
                $cancelled = $first.planId
                $cancelledCode = $first.authorizationId
                Invoke-CertificateFixtureRequest POST "$offline/revoke" @{authorizationId=$cancelledCode} 204
                $accepted = New-RetirementGrant
                Invoke-CertificateFixtureRequest GET "$retire/receipts/$($accepted.planId)" $null 404
                Write-Output 'PASS WindowsSystem online and uninstall proofs separated, explicit confirmation required, retirement deferred'
            }
        } finally { $http.Dispose() }
        Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} 'Refusing to remove platform data with unresolved proxy ownership: Proxy\state\inbound\proxy-server.protected'
        Write-Output 'PASS WindowsSystem empty configuration still blocked purge before retirement'
        if ($deferredRetirement) {
            $child = $null
            try {
                if ($RetirementHandoff) {
                    if ($ExerciseInboundAndroidOnly) {
                        Assert-TestListener
                        [Console]::WriteLine("MOBILE $port $accountName $script:certificatePin retire-uninstall:1")
                        if ([Console]::ReadLine() -cnotmatch '\A(uplan-[a-f0-9]{32}) (inr-[a-f0-9]{32}-[a-f0-9]{64}) (inr-[a-f0-9]{32}-[a-f0-9]{64})\z') {
                            throw 'Invalid Android retirement selection.'
                        }
                        $choice = @{Plan=$Matches[1]; Revoked=$Matches[2]; Code=$Matches[3]}
                    } else {
                        $handoff = Start-DesktopHandoff 'inbound' 'retire-uninstall:1'
                        $child = $handoff.Child
                        $choice = $handoff.Selection
                    }
                    if ($choice.Plan -cnotmatch '\Auplan-[a-f0-9]{32}\z' -or
                        $choice.Code -cnotmatch ('\Ainr-' + $choice.Plan.Substring(6) + '-[a-f0-9]{64}\z') -or
                        $choice.Revoked -cnotmatch '\Ainr-[a-f0-9]{32}-[a-f0-9]{64}\z' -or
                        $choice.Revoked.Substring(4,32) -ceq $choice.Plan.Substring(6) -or $choice.Plan -ceq $accepted.planId) {
                        throw 'Invalid retirement handoff.'
                    }
                    Assert-Blocked @{InboundAuthorization=$choice.Revoked} 'Business approval or purge blocked.'
                    Assert-Blocked @{InboundAuthorization=$accepted.authorizationId} 'Business approval or purge blocked.'
                    $accepted = @{authorizationId=$choice.Code; planId=$choice.Plan}
                    if ($ExerciseInboundAndroidOnly) {
                        Write-Output 'PASS Windows Android retirement superseded previous selection and revoked first code'
                    } else {
                        Write-Output 'PASS Windows desktop cancelled, revoked first code, superseded prior selection and handed off displayed retirement'
                    }
                }
                $retired = @{planId=$accepted.planId; configurationRevision=2; retainedReceiptCount=1}
                Complete-InboundRetirement
            } finally {
                if ($child) {
                    $child.StandardInput.Close()
                    if (!$child.WaitForExit(5000)) { $child.Kill() }
                    $child.Dispose()
                }
            }
            return
        }
        if ($ExerciseInboundAndroidOnly) {
            Assert-TestListener
            [Console]::WriteLine("MOBILE $port $accountName $script:certificatePin retire:1")
            if ([Console]::ReadLine() -cnotmatch '\A(uplan-[0-9a-f]{32}) (uplan-[0-9a-f]{32})\z') {
                throw 'Invalid Android retirement result.'
            }
            $cancelled = $Matches[1]
            $plan = $Matches[2]
        } else {
            $handoff = Start-DesktopHandoff 'inbound' 'retire:1'
            $child = $handoff.Child
            try {
                $cancelled = $handoff.Selection.Cancelled
                $plan = $handoff.Selection.Plan
                if (!$child.WaitForExit(15000) -or $child.ExitCode) { throw 'Desktop retirement failed.' }
            } finally {
                if (!$child.HasExited) { $child.Kill() }
                $child.Dispose()
            }
        }
        if ($cancelled -cnotmatch '\Auplan-[0-9a-f]{32}\z' -or $plan -cnotmatch '\Auplan-[0-9a-f]{32}\z' -or
            $cancelled -ceq $plan) { throw 'Expected two distinct plans.' }
        Write-Output 'PASS WindowsSystem client cancelled first review then confirmed a distinct retirement plan'
        $retired = @{planId=$plan; configurationRevision=2; retainedReceiptCount=1}
        Complete-InboundRetirement
        return
    }
    $http = [CertificateFixtureClient]::Open($url,$script:certificatePin)
    try {
        $null = Connect-CertificateFixture $credential
        if (Invoke-CertificateFixtureRequest GET $base) { throw 'Expected an empty inbound ledger.' }
        $certificateOptions = @{}
        $linkedId = [guid]::NewGuid()
        if ($ExerciseInboundUninstallOnly) {
            Assert-OrphanedInbound
            function Offer-Leaf($leaf) {
                $route = "certificates/$($leaf.id)/uninstall"
                $review = Invoke-CertificateFixtureRequest POST "$route/review"
                if ($review.material.revision -cne $leaf.deletionReview.revision -or
                    $review.fingerprintSha256 -cne $leaf.fingerprintSha256) { throw 'Certificate changed.' }
                Grant-Access CertificateDelete "$route/$($review.planId)/$($review.material.revision)"
                $grant = Invoke-CertificateFixtureRequest POST "$route/authorize" @{review=$review;confirmed=$true}
                if ($grant.planId -cne $review.planId -or $grant.certificateId -cne $leaf.id) { throw 'Unexpected certificate approval.' }
                return $grant
            }
            $linked = New-TestCertificate @('proxy.example.com')
            $free = New-TestCertificate @('free.example.test')
            $linkedId = $linked.id
            $linkedRoute = "certificates/$linkedId"
            $stale = Offer-Leaf $linked
        }
        $inbound = [guid]::NewGuid()
        Invoke-Draft PUT proxy-server/configuration @{expectedRevision=0; subscriptionBaseUrl='https://subs.example.com'; inbounds=@(@{
            id=$inbound;name='P5 Draft';protocol='trojan';listenAddress='127.0.0.1';listenPort=24443
            publicHost='proxy.example.com';publicPort=24443;serverName='proxy.example.com'
            certificateId=$linkedId;enabled=$false
        })}
        if ($ExerciseInboundUninstallOnly) {
            if ((Invoke-CertificateFixtureRequest GET $linkedRoute).deletionReview) { throw 'Linked certificate was removable.' }
            Invoke-CertificateFixtureRequest POST "$linkedRoute/uninstall/review" $null 409
            $prior = $linked.deletionReview.revision
            Grant-Access CertificateDelete "$linkedRoute/delete/$prior"
            $job = Invoke-CertificateFixtureRequest DELETE $linkedRoute @{confirmed=$true;expectedRevision=$prior} 202 ([guid]::NewGuid())
            Wait-CertificateFixtureOperation $linkedId $job.operationId 'certificate.material_unavailable'
            if ((Invoke-CertificateFixtureRequest GET $linkedRoute).fingerprintSha256 -cne $linked.fingerprintSha256) {
                throw 'Lost referenced material.'
            }
            Write-Output 'PASS WindowsSystem draft refused certificate handoff and stale online deletion'
        }
        Invoke-Draft POST proxy-server/principals @{displayName='P5 Review'}
        $owner = Invoke-CertificateFixtureRequest GET proxy-server/principals
        foreach ($name in 'online','offline','retained') {
            Invoke-Draft POST $base @{principalId=$owner.id;name=$name;inboundIds=@($inbound);enabled=($name -ceq 'retained')}
        }
        $rows = @(Invoke-CertificateFixtureRequest GET $base)
        if ($rows.Count -ne 3) { throw 'Unexpected draft count.' }
        $live = $rows | Where-Object name -ceq online
        $target = $rows | Where-Object name -ceq offline
        $other = $rows | Where-Object name -ceq retained
        $item = "$base/$($live.id)"
        Invoke-CertificateFixtureRequest DELETE $item $null 400
        Invoke-Draft POST "$item/rotate" @{enabled=$false}
        Invoke-Draft DELETE $item @{confirmed=$true;expectedRevision=$live.removalRevision} proxy_server.credential_changed
        $fresh = Invoke-CertificateFixtureRequest GET $base | Where-Object name -ceq online
        Invoke-Draft DELETE $item @{confirmed=$true;expectedRevision=$fresh.removalRevision}
        Write-Output 'PASS WindowsSystem inbound online delete of a disabled access record, bare request and rotated revision refusal'
        $route = "$base/$($target.id)/uninstall"
        Invoke-CertificateFixtureRequest POST "$base/$($other.id)/uninstall/review" $null 409
        $review = Invoke-CertificateFixtureRequest POST "$route/review"
        if ($review.credentialId -ne $target.id -or $review.name -cne 'offline') { throw 'Wrong review.' }
        Invoke-CertificateFixtureRequest POST "$route/authorize" @{review=$review;confirmed=$false} 400
        $body = @{review=$review;confirmed=$true}
        $revoked = Invoke-CertificateFixtureRequest POST "$route/authorize" $body
        Invoke-CertificateFixtureRequest POST "$base/uninstall/revoke" @{authorizationId=$revoked.authorizationId} 204
        Invoke-CertificateFixtureRequest POST "$route/authorize" $body 409
        $review = Invoke-CertificateFixtureRequest POST "$route/review"
        $accepted = Invoke-CertificateFixtureRequest POST "$route/authorize" @{review=$review;confirmed=$true}
        $hex = ([guid]$target.id).ToString('N')
        if ($accepted.authorizationId -cnotmatch ("\Ainc-" + $hex + "-[a-f0-9]{64}\z") -or
            $accepted.planId -cne $review.planId) { throw 'Mismatch in inbound authorization.' }
        if ($InboundDraft) {
            $draftId = $target.id
            $leaf = New-TestCertificate @('retired.example.com')
            $config = (Invoke-CertificateFixtureRequest GET proxy-server/configuration).configuration
            $keptInbound = $config.inbounds[0]
            $target = @{id=[guid]::NewGuid();name='Retired';protocol='trojan';listenAddress='127.0.0.1';listenPort=24444
                publicHost='retired.example.com';publicPort=24444;serverName='retired.example.com';certificateId=$leaf.id;enabled=$false}
            $change = @{expectedRevision=$config.revision;subscriptionBaseUrl=$config.subscriptionBaseUrl;inbounds=@($keptInbound,$target)}
            $temporary = $target.Clone()
            $temporary.id = [guid]::NewGuid()
            $temporary.name = 'Temporary'
            $temporary.listenPort = 24445
            $initial = $change.Clone()
            $initial.inbounds = @($keptInbound,$target,$temporary)
            Invoke-Draft PUT proxy-server/configuration $initial
            $before = (Invoke-CertificateFixtureRequest GET proxy-server/configuration).configuration
            if ($before.inbounds.Count -ne 3 -or $before.inbounds[0].id -ne $keptInbound.id -or
                $before.inbounds[1].id -ne $target.id -or $before.inbounds[2].id -ne $temporary.id) { throw 'Missing temporary draft.' }
            Invoke-Draft PUT proxy-server/configuration $change proxy_server.revision_conflict
            $change.expectedRevision = $before.revision
            $invalid = $change.Clone()
            $invalid.inbounds = @($target,$temporary)
            Invoke-Draft PUT proxy-server/configuration $invalid proxy_server.inbound_has_credentials
            $unchanged = (Invoke-CertificateFixtureRequest GET proxy-server/configuration).configuration
            if ((ConvertTo-Json $before -Depth 20) -cne (ConvertTo-Json $unchanged -Depth 20)) { throw 'Rejected change mutated configuration.' }
            Invoke-Draft PUT proxy-server/configuration $change
            $after = (Invoke-CertificateFixtureRequest GET proxy-server/configuration).configuration
            $before.revision++
            $before.inbounds = @($before.inbounds[0],$before.inbounds[1])
            $survivors = @(Invoke-CertificateFixtureRequest GET $base)
            if ((ConvertTo-Json $before -Depth 20) -cne (ConvertTo-Json $after -Depth 20) -or $survivors.Count -ne 2 -or
                $draftId -notin $survivors.id -or $other.id -notin $survivors.id) { throw 'Online draft removal changed another record.' }
            if ((Invoke-CertificateFixtureRequest GET "certificates/$($leaf.id)").deletionReview) { throw 'Draft failed to retain certificate.' }
            Write-Output 'PASS WindowsSystem online draft removal by configuration revision preserved siblings, both access records and certificate reference after stale and linked rejection'
            Invoke-CertificateFixtureRequest POST "proxy-server/drafts/$inbound/uninstall/review" $null 409
            $route = "proxy-server/drafts/$($target.id)/uninstall"
            $review = Invoke-CertificateFixtureRequest POST "$route/review"
            Invoke-CertificateFixtureRequest POST "$route/authorize" @{review=$review;confirmed=$false} 400
            $altered = $review.PSObject.Copy()
            $altered.removesKey = $true
            Invoke-CertificateFixtureRequest POST "$route/authorize" @{review=$altered;confirmed=$true} 400
            $change.expectedRevision = $review.configurationRevision
            Invoke-Draft PUT proxy-server/configuration $change
            Invoke-CertificateFixtureRequest POST "$route/authorize" @{review=$review;confirmed=$true} 409
            $review = Invoke-CertificateFixtureRequest POST "$route/review"
            if ($review.draftId -ne $target.id -or $review.removesKey -or $review.certificateId -ne $leaf.id) { throw 'Wrong draft review.' }
            $accepted = Invoke-CertificateFixtureRequest POST "$route/authorize" @{review=$review;confirmed=$true}
            if ($accepted.draftId -ne $target.id -or $accepted.planId -cne $review.planId) { throw 'Wrong draft grant.' }
            $hex = ([guid]$target.id).ToString('N')
            Write-Output 'PASS WindowsSystem referenced draft, stale and altered draft review refused with linked certificate protected'
        } elseif ($InboundSubscription) {
            $draftId = $target.id
            $subscriptions = 'proxy-server/subscriptions'
            $issue = @{credentialId=$other.id;formats=@('uri')}
            $target = (Invoke-CertificateFixtureRequest POST $subscriptions $issue 201 ([guid]::NewGuid())).subscription
            $untouched = (Invoke-CertificateFixtureRequest POST $subscriptions $issue 201 ([guid]::NewGuid())).subscription
            $hex = ([guid]$target.id).ToString('N')
            Invoke-Draft DELETE "$subscriptions/$($target.id)" @{}
            $route = "$subscriptions/$($target.id)/uninstall"
            $review = Invoke-CertificateFixtureRequest POST "$route/review"
            $accepted = Invoke-CertificateFixtureRequest POST "$route/authorize" @{review=$review;confirmed=$true}
            if ($accepted.subscriptionId -ne $target.id -or $accepted.planId -cne $review.planId) { throw 'Wrong subscription grant.' }
        } elseif ($InboundPrincipal) {
            $draftId = $target.id
            Invoke-Draft POST proxy-server/principals @{displayName='Offline';relaxKonOSUserId='linked'}
            $target = Invoke-CertificateFixtureRequest GET proxy-server/principals | Where-Object id -ne $owner.id
            if (!$target.id -or $target.credentialCount -ne 0) { throw 'Missing principal.' }
            $hex = ([guid]$target.id).ToString('N')
            $route = "proxy-server/principals/$($target.id)/uninstall"
            $review = Invoke-CertificateFixtureRequest POST "$route/review"
            $accepted = Invoke-CertificateFixtureRequest POST "$route/authorize" @{review=$review;confirmed=$true}
            if ($accepted.principalId -ne $target.id -or $accepted.planId -cne $review.planId) { throw 'Wrong principal grant.' }
        }
        if ($ExerciseInboundUninstallOnly) {
            $preHandoffReference = Get-InboundFixtureReference
            $selectedLeaf = Offer-Leaf $free
            $certificateOptions = @{CertificateAuthorizations=$selectedLeaf.authorizationId}
            Assert-Blocked @{CertificateAuthorizations=$stale.authorizationId;InboundAuthorization=$accepted.authorizationId} 'Business approval or purge blocked.'
            Assert-Blocked @{CertificateAuthorizations=$selectedLeaf.authorizationId;InboundAuthorization=$revoked.authorizationId} 'Business approval or purge blocked.'
            Write-Output 'PASS WindowsSystem changed inbound generation or revoked credential blocked the entire pair'
        }
    } finally { $http.Dispose() }
    Assert-Blocked @{InboundAuthorization=$revoked.authorizationId} 'Business approval or purge blocked.'
    Assert-Blocked @{InboundAuthorization=$accepted.authorizationId;RemoveData=$true;ConfirmRemoveData=$true} 'Invalid inbound approval or uninstall mode.'
    Write-Output 'PASS WindowsSystem enabled access record, unconfirmed request, revocation, reuse and purge blocked before stop'
    $child = $null
    try {
        if ($ExerciseInboundDesktopOnly -or $ExerciseInboundAndroidOnly) {
            $kind = if ($InboundDraft) { 'ind' } elseif ($InboundSubscription) { 'ins' } elseif ($InboundPrincipal) { 'inp' } else { 'inc' }
            if ($ExerciseInboundAndroidOnly) {
                Assert-TestListener
                [Console]::WriteLine("MOBILE $port $accountName $script:certificatePin $($target.id)")
                $raw = [Console]::ReadLine()
                if ($raw -cnotmatch "\A(uplan-[a-f0-9]{32}) ($kind-[a-f0-9]{32}-[a-f0-9]{64}) ($kind-[a-f0-9]{32}-[a-f0-9]{64})\z") {
                    throw 'Invalid Android inbound reply.'
                }
                $choice = @{Plan=$Matches[1]; Revoked=$Matches[2]; Code=$Matches[3]}
            } else {
                $handoff = Start-DesktopHandoff 'inbound' $target.id
                $child = $handoff.Child
                $choice = $handoff.Selection
            }
            $pattern = "\A$kind-$hex-[0-9a-f]{64}\z"
            if ($choice.Code -cnotmatch $pattern -or $choice.Revoked -cnotmatch $pattern -or
                $choice.Revoked -ceq $choice.Code -or $choice.Plan -cnotmatch '\Auplan-[0-9a-f]{32}\z' -or
                $choice.Plan -ceq $accepted.planId -or $choice.Code -ceq $accepted.authorizationId) {
                throw 'Invalid client inbound selection.'
            }
            Assert-Blocked @{InboundAuthorization=$accepted.authorizationId} 'Business approval or purge blocked.'
            Assert-Blocked @{InboundAuthorization=$choice.Revoked} 'Business approval or purge blocked.'
            $accepted = @{authorizationId=$choice.Code; planId=$choice.Plan}
            if ($ExerciseInboundAndroidOnly) {
                Write-Output 'PASS WindowsSystem Android inbound manager revoked and superseded codes blocked before stop'
            } else {
                Write-Output 'PASS Windows native inbound manager cancelled review, revoked first code, superseded previous selection and handed off displayed code'
            }
        }
        $lines = @(& $uninstall @options -ExpectedInstallationId $original[0] @certificateOptions -InboundAuthorization $accepted.authorizationId |
            Where-Object { "$_" -clike 'uninstall-execution *' })
        Assert-Removed
        if ($lines.Count -ne 1 -or $lines[0] -match 'ind-|ins-|inc-|inp-|crt-') { throw 'Invalid uninstall report.' }
        $result = $lines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
        $steps = @($result.completed | Where-Object stage -ceq 'ProcessExplicitBusinessData')
        $expectedTarget = if ($InboundDraft) { "proxy.inbound-drafts.$hex" } elseif ($InboundSubscription) { "proxy.inbound-subscriptions.$hex" } elseif ($InboundPrincipal) { "proxy.principals.$hex" } else { "proxy.inbound.$hex" }
        if (!$result.succeeded -or $steps.Count -ne (1 + $certificateOptions.Count) -or $steps[-1].targetId -cne $expectedTarget) {
            throw 'Unexpected inbound uninstall scope.'
        }
        if ($ExerciseInboundUninstallOnly) {
            if ($steps[0].targetId -cne ('certificates.leaves.' + ([guid]$free.id).ToString('N'))) { throw 'Wrong certificate target.' }
            Write-Output "PASS WindowsSystem stage six removed selected certificate then credential $($result.planId)"
        } else {
            Write-Output "PASS WindowsSystem stage six selected only the reviewed inbound ID $($result.planId)"
        }
        if ($ExerciseInboundAndroidOnly) {
            [Console]::WriteLine('MOBILE REMOVED')
            if ([Console]::ReadLine() -cne 'CLOSED') { throw 'Android inbound dialog did not close.' }
        } elseif ($child) {
            $child.StandardInput.WriteLine('REMOVED')
            if (!$child.WaitForExit(25000) -or $child.ExitCode -ne 0 -or $child.StandardOutput.ReadLine() -cne 'CLOSED') {
                throw 'Inbound dialog did not clear the code after shutdown.'
            }
            Write-Output 'PASS Windows native inbound manager cleared code and reported uncertain revocation after shutdown'
        }
    } finally {
        if ($child) {
            $child.StandardInput.Close()
            if (!$child.WaitForExit(5000)) { $child.Kill() }
            $child.Dispose()
        }
    }
    Install-Candidate
    if ((Read-Identity)[0] -cne $original[0]) { throw 'Installation identity changed.' }
    Assert-Blocked @{InboundAuthorization=$accepted.authorizationId} 'Business approval or purge blocked.'
    if ($ExerciseInboundUninstallOnly) { Assert-Blocked $certificateOptions 'Business approval or purge blocked.' }
    Assert-TestListener
    $http = [CertificateFixtureClient]::Open($url,$script:certificatePin)
    try {
        $null = Connect-CertificateFixture $credential
        if ($ExerciseInboundUninstallOnly) {
            $kept = Invoke-CertificateFixtureRequest GET $linkedRoute
            Invoke-CertificateFixtureRequest GET "certificates/$($free.id)" $null 404
            $audit = Invoke-CertificateFixtureRequest GET "certificates/uninstall/receipts/$($selectedLeaf.planId)"
            if ($kept.deletionReview -or $kept.fingerprintSha256 -cne $linked.fingerprintSha256 -or
                $audit.certificateId -cne $free.id -or $audit.removedVersions -ne 1 -or $audit.planId -cne $selectedLeaf.planId) {
                throw 'Unexpected retained certificate or receipt.'
            }
            Write-Output "PASS WindowsSystem selected certificate receipt and retained inbound dependency $($audit.planId)"
        }
        $remaining = @(Invoke-CertificateFixtureRequest GET $base)
        if ($InboundDraft) {
            $receipt = Invoke-CertificateFixtureRequest GET "proxy-server/drafts/uninstall/receipts/$($accepted.planId)"
            foreach ($collection in 'credentials','principals','subscriptions') {
                Invoke-CertificateFixtureRequest GET "proxy-server/$collection/uninstall/receipts/$($accepted.planId)" $null 404
            }
            $owners = @(Invoke-CertificateFixtureRequest GET proxy-server/principals)
            $after = (Invoke-CertificateFixtureRequest GET proxy-server/configuration).configuration
            $keptLeaf = Invoke-CertificateFixtureRequest GET "certificates/$($leaf.id)"
            if ($receipt.draftId -ne $target.id -or $receipt.planId -cne $accepted.planId -or
                $owners.Count -ne 1 -or $owners[0].id -ne $owner.id -or $owners[0].credentialCount -ne 2 -or
                $remaining.Count -ne 2 -or $draftId -notin $remaining.id -or $other.id -notin $remaining.id -or
                @($remaining | Where-Object { $_.principalId -ne $owner.id -or $_.inboundIds.Count -ne 1 -or $_.inboundIds[0] -ne $keptInbound.id }).Count -or
                $after.revision -ne ($review.configurationRevision + 1) -or $after.subscriptionBaseUrl -cne $config.subscriptionBaseUrl -or
                $after.inbounds.Count -ne 1 -or ($after.inbounds[0] | ConvertTo-Json -Compress) -cne ($keptInbound | ConvertTo-Json -Compress) -or
                !$keptLeaf.deletionReview -or $keptLeaf.fingerprintSha256 -cne $leaf.fingerprintSha256) { throw 'Incorrect draft handoff.' }
            Write-Output 'PASS WindowsSystem inbound draft receipt, revision advanced, sibling and both credentials preserved, certificate intact and released'
            $leafRoute = "certificates/$($leaf.id)"
            $revision = $keptLeaf.deletionReview.revision
            Grant-Access CertificateDelete "$leafRoute/delete/$revision"
            $job = Invoke-CertificateFixtureRequest DELETE $leafRoute @{confirmed=$true;expectedRevision=$revision} 202 ([guid]::NewGuid())
            Wait-CertificateFixtureOperation $leaf.id $job.operationId
            Invoke-CertificateFixtureRequest GET $leafRoute $null 404
            Write-Output 'PASS WindowsSystem released test certificate removed only by separate confirmed operation'
            $retire = 'proxy-server/ledger/retirement'
            Invoke-CertificateFixtureRequest POST "$retire/review" $null 409
            foreach ($entry in $remaining) {
                if ($entry.enabled) { Invoke-Draft POST "$base/$($entry.id)/rotate" @{enabled=$false} }
            }
            foreach ($entry in (Invoke-CertificateFixtureRequest GET $base)) {
                Invoke-Draft DELETE "$base/$($entry.id)" @{confirmed=$true;expectedRevision=$entry.removalRevision}
            }
            $principal = Invoke-CertificateFixtureRequest GET proxy-server/principals
            Invoke-Draft DELETE "proxy-server/principals/$($principal.id)" @{confirmed=$true;expectedRevision=$principal.removalRevision}
            if ((Invoke-CertificateFixtureRequest GET proxy-server/principals) -or (Invoke-CertificateFixtureRequest GET $base)) {
                throw 'Records survived explicit removal.'
            }
            Invoke-CertificateFixtureRequest POST "$retire/review" $null 409
            Invoke-Draft PUT proxy-server/configuration @{expectedRevision=$after.revision;inbounds=@()}
            $prior = Invoke-CertificateFixtureRequest POST "$retire/review"
            $save = @{expectedRevision=$prior.configurationRevision;inbounds=@()}
            $saveKey = [guid]::NewGuid()
            $operation = Invoke-Draft PUT proxy-server/configuration $save -key $saveKey
            Invoke-CertificateFixtureRequest POST "$retire/confirm" @{confirmed=$true;review=$prior} 409
            $offer = Invoke-CertificateFixtureRequest POST "$retire/review"
            if ($offer.configurationRevision -ne ($after.revision + 2) -or $offer.retainedReceiptCount -lt 1) { throw 'Incorrect retirement review.' }
            Invoke-CertificateFixtureRequest POST "$retire/confirm" @{confirmed=$false;review=$offer} 400
            $altered = $offer.PSObject.Copy()
            $altered.retainedReceiptCount = 0
            Invoke-CertificateFixtureRequest POST "$retire/confirm" @{confirmed=$true;review=$altered} 400
            $confirmed = @{confirmed=$true;review=$offer}
            $retired = Invoke-CertificateFixtureRequest POST "$retire/confirm" $confirmed
            if ($retired.planId -cne $offer.planId -or $retired.retainedReceiptCount -ne $offer.retainedReceiptCount -or
                $retired.configurationRevision -ne ($offer.configurationRevision + 1)) { throw 'Incorrect retirement result.' }
            Invoke-CertificateFixtureRequest POST "$retire/confirm" $confirmed 409
            Invoke-CertificateFixtureRequest GET "$retire/receipts/$($prior.planId)" $null 404
            Write-Output 'PASS WindowsSystem nonempty, stale, altered, unconfirmed and reused retirement denied, empty ledger retired after independent record removals'
        } elseif ($InboundSubscription) {
            $receipt = Invoke-CertificateFixtureRequest GET "$subscriptions/uninstall/receipts/$($accepted.planId)"
            Invoke-CertificateFixtureRequest GET "$base/uninstall/receipts/$($accepted.planId)" $null 404
            Invoke-CertificateFixtureRequest GET "proxy-server/principals/uninstall/receipts/$($accepted.planId)" $null 404
            $owners = @(Invoke-CertificateFixtureRequest GET proxy-server/principals)
            $subs = @(Invoke-CertificateFixtureRequest GET $subscriptions)
            if ($receipt.subscriptionId -ne $target.id -or $receipt.planId -cne $accepted.planId -or
                $owners.Count -ne 1 -or $owners[0].id -ne $owner.id -or $owners[0].credentialCount -ne 2 -or
                $remaining.Count -ne 2 -or $draftId -notin $remaining.id -or $other.id -notin $remaining.id -or
                @($remaining | Where-Object principalId -ne $owner.id).Count -or $subs.Count -ne 1 -or
                ($subs[0] | ConvertTo-Json -Compress) -cne ($untouched | ConvertTo-Json -Compress)) { throw 'Incorrect subscription handoff.' }
            Write-Output 'PASS WindowsSystem inbound subscription receipt kept sibling, both credentials and their owner'
        } elseif ($InboundPrincipal) {
            $receipt = Invoke-CertificateFixtureRequest GET "proxy-server/principals/uninstall/receipts/$($accepted.planId)"
            Invoke-CertificateFixtureRequest GET "$base/uninstall/receipts/$($accepted.planId)" $null 404
            $owners = @(Invoke-CertificateFixtureRequest GET proxy-server/principals)
            if ($receipt.principalId -ne $target.id -or $receipt.planId -cne $accepted.planId -or
                $owners.Count -ne 1 -or $owners[0].id -ne $owner.id -or $owners[0].credentialCount -ne 2 -or
                $remaining.Count -ne 2 -or $draftId -notin $remaining.id -or $other.id -notin $remaining.id -or
                @($remaining | Where-Object principalId -ne $owner.id).Count) { throw 'Incorrect principal handoff.' }
            Write-Output 'PASS WindowsSystem inbound principal receipt kept both credentials and their owner'
        } else {
            $receipt = Invoke-CertificateFixtureRequest GET "$base/uninstall/receipts/$($accepted.planId)"
            if ($remaining.Count -ne 1 -or !$remaining[0].enabled -or $remaining[0].applied -or $remaining[0].id -ne $other.id -or
                $receipt.credentialId -ne $target.id -or $receipt.planId -cne $accepted.planId) { throw 'Incorrect inbound receipt or retained sibling.' }
        }
        Write-Output "PASS WindowsSystem inbound same identity, sibling, replay refusal and scoped receipt $($receipt.planId)"
    } finally { $http.Dispose() }
    if ($ExerciseInboundUninstallOnly) {
        $principals = 'proxy-server/principals'
        function Get-SparePrincipal {
            $spare = @(Invoke-CertificateFixtureRequest GET $principals | Where-Object id -ne $owner.id)
            if ($spare.Count -ne 1 -or $spare[0].credentialCount -ne 0) { throw 'Unexpected unused principal.' }
            return $spare[0]
        }
        function Request-PrincipalGrant($candidate) {
            $route = "$principals/$($candidate.id)/uninstall"
            $review = Invoke-CertificateFixtureRequest POST "$route/review"
            if ($review.principalId -ne $candidate.id -or $review.displayName -cne $candidate.displayName -or
                $review.relaxKonOSUserId -cne $candidate.relaxKonOSUserId -or $review.removalRevision -cne $candidate.removalRevision) {
                throw 'Incorrect principal review.'
            }
            $grant = Invoke-CertificateFixtureRequest POST "$route/authorize" @{review=$review;confirmed=$true}
            $identityHex = ([guid]$candidate.id).ToString('N')
            if ($grant.planId -cne $review.planId -or $grant.principalId -ne $candidate.id -or
                $grant.authorizationId -cnotmatch "\Ainp-$identityHex-[a-f0-9]{64}\z") { throw 'Incorrect principal grant.' }
            return $grant
        }
        $http = [CertificateFixtureClient]::Open($url,$script:certificatePin)
        try {
            $null = Connect-CertificateFixture $credential
            Invoke-CertificateFixtureRequest GET "$principals/uninstall/receipts/$($accepted.planId)" $null 404
            $used = Invoke-CertificateFixtureRequest GET $principals
            if ($used.id -ne $owner.id -or $used.credentialCount -ne 1) { throw 'Owner changed.' }
            Invoke-CertificateFixtureRequest POST "$principals/$($owner.id)/uninstall/review" $null 409
            Invoke-Draft DELETE "$principals/$($owner.id)" @{confirmed=$true;expectedRevision=$used.removalRevision} proxy_server.principal_has_credentials
            Invoke-Draft POST $principals @{displayName='Unused';relaxKonOSUserId='linked'}
            $spare = Get-SparePrincipal
            $path = "$principals/$($spare.id)"
            $review = Invoke-CertificateFixtureRequest POST "$path/uninstall/review"
            Invoke-CertificateFixtureRequest POST "$path/uninstall/authorize" @{review=$review;confirmed=$false} 400
            Invoke-Draft PUT $path @{displayName='Unused';relaxKonOSUserId='other'}
            Invoke-CertificateFixtureRequest POST "$path/uninstall/authorize" @{review=$review;confirmed=$true} 409
            Invoke-CertificateFixtureRequest DELETE $path $null 400
            Invoke-Draft DELETE $path @{confirmed=$true;expectedRevision=$spare.removalRevision} proxy_server.principal_changed
            Invoke-Draft DELETE $path @{confirmed=$true;expectedRevision=(Get-SparePrincipal).removalRevision}
            $kept = @(Invoke-CertificateFixtureRequest GET $principals)
            if ($kept.Count -ne 1 -or $kept[0].id -ne $owner.id) { throw 'Online deletion escaped scope.' }
            Write-Output 'PASS WindowsSystem principal in use, absent consent, changed account and stale review refused, fresh deletion confined'
            Invoke-Draft POST $principals @{displayName='Offline';relaxKonOSUserId='linked'}
            $spare = Get-SparePrincipal
            $cancelled = Request-PrincipalGrant $spare
            Invoke-CertificateFixtureRequest POST "$base/uninstall/revoke" @{authorizationId=$cancelled.authorizationId} 400
            Invoke-CertificateFixtureRequest POST "$principals/uninstall/revoke" @{authorizationId=$cancelled.authorizationId} 204
            $handoff = Request-PrincipalGrant $spare
        } finally { $http.Dispose() }
        Assert-Blocked @{InboundAuthorization=$cancelled.authorizationId} 'Business approval or purge blocked.'
        Assert-Blocked @{InboundAuthorization=$handoff.authorizationId;RemoveData=$true;ConfirmRemoveData=$true} 'Invalid inbound approval or uninstall mode.'
        Import-AcceptanceSqlite
        function Set-TestReceiptSchema([string]$sql) {
            $database = Join-Path $data 'server\relaxkonos.db'
            $connection = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$database;Mode=ReadWrite;Pooling=False")
            try {
                $connection.Open()
                $command = $connection.CreateCommand()
                $command.CommandText = $sql
                [void]$command.ExecuteNonQuery()
            } finally { $connection.Dispose() }
        }
        foreach ($fixture in @(
            @{CreateSql='CREATE TRIGGER fixture_receipt AFTER INSERT ON inbound_removal_receipts BEGIN SELECT 1; END';Undo='DROP TRIGGER fixture_receipt'},
            @{CreateSql='CREATE TABLE fixture_link (ref TEXT REFERENCES inbound_removal_receipts(plan_id))';Undo='DROP TABLE fixture_link'}
        )) {
            Set-TestReceiptSchema $fixture.CreateSql
            try { Assert-Blocked @{InboundAuthorization=$handoff.authorizationId} 'Business approval or purge blocked.' }
            finally { Set-TestReceiptSchema $fixture.Undo }
        }
        Write-Output 'PASS WindowsSystem receipt trigger and foreign key each blocked principal removal before stop'
        $lines = @(& $uninstall @options -ExpectedInstallationId $original[0] -InboundAuthorization $handoff.authorizationId |
            Where-Object { "$_" -clike 'uninstall-execution *' })
        Assert-Removed
        if ($lines.Count -ne 1 -or $lines[0] -match 'ind-|ins-|inc-|inp-|crt-') { throw 'Invalid principal removal report.' }
        $result = $lines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
        $steps = @($result.completed | Where-Object stage -ceq 'ProcessExplicitBusinessData')
        if (!$result.succeeded -or $steps.Count -ne 1 -or $steps[0].targetId -cne ('proxy.principals.' + ([guid]$spare.id).ToString('N'))) {
            throw 'Incorrect principal target.'
        }
        Install-Candidate
        if ((Read-Identity)[0] -cne $original[0]) { throw 'Identity changed after principal removal.' }
        Assert-Blocked @{InboundAuthorization=$handoff.authorizationId} 'Business approval or purge blocked.'
        Write-Output 'PASS WindowsSystem principal cancellation, purge refusal, stage six identity and replay'
        Assert-TestListener
        $http = [CertificateFixtureClient]::Open($url,$script:certificatePin)
        try {
            $null = Connect-CertificateFixture $credential
            $saved = Invoke-CertificateFixtureRequest GET "$principals/uninstall/receipts/$($handoff.planId)"
            Invoke-CertificateFixtureRequest GET "$base/uninstall/receipts/$($handoff.planId)" $null 404
            $prior = Invoke-CertificateFixtureRequest GET "$base/uninstall/receipts/$($accepted.planId)"
            $owners = @(Invoke-CertificateFixtureRequest GET $principals)
            $siblings = @(Invoke-CertificateFixtureRequest GET $base)
            if ($owners.Count -ne 1 -or $owners[0].id -ne $owner.id -or $owners[0].credentialCount -ne 1 -or
                $siblings.Count -ne 1 -or $siblings[0].id -ne $other.id -or $siblings[0].principalId -ne $owner.id -or
                $saved.planId -cne $handoff.planId -or $saved.principalId -ne $spare.id -or
                $prior.planId -cne $accepted.planId -or $prior.credentialId -ne $target.id) { throw 'Lost principal evidence.' }
            Write-Output 'PASS WindowsSystem principal removal receipt, credential receipt and owner survived second reinstall'
            $subscriptions = 'proxy-server/subscriptions'
            if (Invoke-CertificateFixtureRequest GET $subscriptions) { throw 'Expected no subscriptions.' }
            $issue = @{credentialId=$other.id;formats=@('uri')}
            $onlineKey = [guid]::NewGuid()
            $offlineKey = [guid]::NewGuid()
            $online = Invoke-CertificateFixtureRequest POST $subscriptions $issue 201 $onlineKey
            $offline = Invoke-CertificateFixtureRequest POST $subscriptions $issue 201 $offlineKey
            $keptSub = (Invoke-CertificateFixtureRequest POST $subscriptions $issue 201 ([guid]::NewGuid())).subscription
            foreach ($issued in $online,$offline) {
                if (!$issued.token -or $issued.subscription.removalRevision) { throw 'Invalid subscription issue.' }
                $path = "$subscriptions/$($issued.subscription.id)"
                Invoke-CertificateFixtureRequest POST "$path/uninstall/review" $null 409
                Invoke-Draft DELETE $path @{}
            }
            $rows = @(Invoke-CertificateFixtureRequest GET $subscriptions)
            $onlineRow = $rows | Where-Object id -eq $online.subscription.id
            $offlineRow = $rows | Where-Object id -eq $offline.subscription.id
            if ($rows.Count -ne 3 -or !$onlineRow.revoked -or !$offlineRow.revoked) { throw 'Missing revoked records.' }
            $path = "$subscriptions/$($onlineRow.id)/removal/apply"
            Invoke-CertificateFixtureRequest POST $path @{confirmed=$false;expectedRevision=$onlineRow.removalRevision} 400 ([guid]::NewGuid())
            Invoke-Draft POST $path @{confirmed=$true;expectedRevision=$onlineRow.removalRevision}
            Invoke-CertificateFixtureRequest POST $subscriptions $issue 400 $onlineKey proxy_server.subscription_not_found
            Invoke-CertificateFixtureRequest GET "proxy-subscriptions/$($online.token)/uri" $null 404
            if (@(Invoke-CertificateFixtureRequest GET $subscriptions).Count -ne 2) { throw 'Unexpected subscription count.' }
            Write-Output 'PASS WindowsSystem online deletion rejected active and unconfirmed records, old link and repeated issuance denied'
            function Request-SubscriptionGrant {
                $root = "$subscriptions/$($offlineRow.id)/uninstall"
                $review = Invoke-CertificateFixtureRequest POST "$root/review"
                if ($review.subscriptionId -ne $offlineRow.id -or $review.credentialId -ne $other.id -or
                    $review.removalRevision -cne $offlineRow.removalRevision) { throw 'Invalid subscription review.' }
                Invoke-CertificateFixtureRequest POST "$root/authorize" @{confirmed=$false;review=$review} 400
                $grant = Invoke-CertificateFixtureRequest POST "$root/authorize" @{confirmed=$true;review=$review}
                if ($grant.planId -cne $review.planId -or $grant.subscriptionId -ne $offlineRow.id -or
                    $grant.authorizationId -cnotmatch ('^ins-' + ([guid]$offlineRow.id).ToString('N') + '-[a-f0-9]{64}$')) {
                    throw 'Incorrect subscription grant.'
                }
                return $grant
            }
            $cancel = @{authorizationId=(Request-SubscriptionGrant).authorizationId}
            Invoke-CertificateFixtureRequest POST "$principals/uninstall/revoke" $cancel 400
            Invoke-CertificateFixtureRequest POST "$subscriptions/uninstall/revoke" $cancel 204
            $subGrant = Request-SubscriptionGrant
        } finally { $http.Dispose() }
        Assert-Blocked @{InboundAuthorization=$cancel.authorizationId} 'Business approval or purge blocked.'
        Assert-Blocked @{InboundAuthorization=$subGrant.authorizationId;RemoveData=$true;ConfirmRemoveData=$true} 'Invalid inbound approval or uninstall mode.'
        $lines = @(& $uninstall @options -ExpectedInstallationId $original[0] -InboundAuthorization $subGrant.authorizationId |
            Where-Object { "$_" -clike 'uninstall-execution *' })
        Assert-Removed
        if ($lines.Count -ne 1 -or $lines[0] -match 'ind-|ins-|inc-|inp-|crt-') { throw 'Invalid subscription removal report.' }
        $result = $lines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
        $steps = @($result.completed | Where-Object stage -ceq 'ProcessExplicitBusinessData')
        if (!$result.succeeded -or $steps.Count -ne 1 -or $steps[0].targetId -cne ('proxy.inbound-subscriptions.' + ([guid]$offlineRow.id).ToString('N'))) {
            throw 'Incorrect subscription target.'
        }
        Install-Candidate
        if ((Read-Identity)[0] -cne $original[0]) { throw 'Identity changed after subscription removal.' }
        Assert-Blocked @{InboundAuthorization=$subGrant.authorizationId} 'Business approval or purge blocked.'
        Write-Output 'PASS WindowsSystem subscription cancellation, purge refusal, stage six identity and replay'
        Assert-TestListener
        $http = [CertificateFixtureClient]::Open($url,$script:certificatePin)
        try {
            $null = Connect-CertificateFixture $credential
            $saved = Invoke-CertificateFixtureRequest GET "$subscriptions/uninstall/receipts/$($subGrant.planId)"
            foreach ($kind in $principals,$base) {
                Invoke-CertificateFixtureRequest GET "$kind/uninstall/receipts/$($subGrant.planId)" $null 404
            }
            $prior = Invoke-CertificateFixtureRequest GET "$base/uninstall/receipts/$($accepted.planId)"
            $earlier = Invoke-CertificateFixtureRequest GET "$principals/uninstall/receipts/$($handoff.planId)"
            Invoke-CertificateFixtureRequest POST $subscriptions $issue 400 $offlineKey proxy_server.subscription_not_found
            Invoke-CertificateFixtureRequest GET "proxy-subscriptions/$($offline.token)/uri" $null 404
            $siblings = @(Invoke-CertificateFixtureRequest GET $base)
            $remaining = @(Invoke-CertificateFixtureRequest GET $subscriptions)
            if ($saved.planId -cne $subGrant.planId -or $saved.subscriptionId -ne $offlineRow.id -or
                $prior.credentialId -ne $target.id -or $earlier.principalId -ne $spare.id -or
                $siblings.Count -ne 1 -or $siblings[0].id -ne $other.id -or $siblings[0].principalId -ne $owner.id -or
                $remaining.Count -ne 1 -or ($remaining[0] | ConvertTo-Json -Compress) -cne ($keptSub | ConvertTo-Json -Compress)) {
                throw 'Unexpected subscription receipt or retained records.'
            }
            Write-Output 'PASS WindowsSystem subscription receipt isolated, original issuance refused, sibling and previous receipts retained after third reinstall'
        } finally { $http.Dispose() }
    }
    if ($ExerciseInboundUninstallOnly) { Test-InboundServiceCheckpoint $preHandoffReference }
    if ($InboundDraft) { Complete-InboundRetirement; return }
    # End product verification before disposing of the isolated, synthetic ledger.
    & $uninstall @options -ExpectedInstallationId $original[0] | Out-Null
    Assert-Removed
    Remove-InboundTestLedger
    Install-Candidate
    if ($ExerciseInboundUninstallOnly) {
        Assert-TestListener
        $http = [CertificateFixtureClient]::Open($url,$script:certificatePin)
        try {
            $null = Connect-CertificateFixture $credential
            $leaf = Invoke-CertificateFixtureRequest GET $linkedRoute
            if (!$leaf.deletionReview -or $leaf.fingerprintSha256 -cne $linked.fingerprintSha256) { throw 'Wrong cleanup certificate.' }
            $revision = $leaf.deletionReview.revision
            Grant-Access CertificateDelete "$linkedRoute/delete/$revision"
            $job = Invoke-CertificateFixtureRequest DELETE $linkedRoute @{confirmed=$true;expectedRevision=$revision} 202 ([guid]::NewGuid())
            Wait-CertificateFixtureOperation $linkedId $job.operationId
            if (Invoke-CertificateFixtureRequest GET certificates) { throw 'Unexpected certificate after cleanup.' }
        } finally { $http.Dispose() }
    }
    & $uninstall @options -ExpectedInstallationId $original[0] -RemoveData -ConfirmRemoveData | Out-Null
    Assert-Removed
    if (Test-Path -LiteralPath $data) { throw 'Unexpected retained data.' }
    Remove-Item -LiteralPath $outside
    Write-Output 'PASS WindowsSystem disposed isolated inbound fixtures and performed a fresh clean uninstall'
}

function Test-CertificateExpiry {
    $serverRoot = Join-Path $program ('versions\' + (Read-Record).version + '\server')
    $schedule = Join-Path $data 'server\certificate-renewal-runs.json'
    $policy = Join-Path $serverRoot 'appsettings.renewal.json'
    $saved = [IO.File]::ReadAllBytes($policy)
    $worker = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSCertificateRenewal'"
    if ($worker.State -ne 'Running' -or $worker.StartName -ne 'NT AUTHORITY\LocalService' -or
        (Test-Path -LiteralPath $schedule)) { throw 'Expected a fresh system renewal service.' }
    $workerProcess = Get-Process -Id $worker.ProcessId
    $url = "https://127.0.0.1:$port/api/v1.0/"
    $route = 'event-alerts/events?type=certificate.expiring_soon'
    Assert-TestListener
    $http = [CertificateFixtureClient]::Open($url,$script:certificatePin)
    try {
        $null = Connect-CertificateFixture $credential
        Grant-Access CertificateCreateSelfSigned 'certificates/self-signed'
        $issued = Invoke-CertificateFixtureRequest POST 'certificates/self-signed' @{domains=@('localhost');validityDays=45} 202 ([guid]::NewGuid())
        Wait-CertificateFixtureOperation $issued.certificateId $issued.operationId
        $leafId = [guid]$issued.certificateId
        if ((Invoke-CertificateFixtureRequest GET $route).items.Count) { throw 'Unexpected initial warning.' }
    } finally { $http.Dispose() }
    Stop-Service RelaxKonOSServer
    if (Test-Path -LiteralPath $schedule) { throw 'Core scanned before the offline exercise.' }
    Write-Output 'PASS WindowsSystem 45-day leaf issued via pinned HTTPS, no alert under Core 30-day policy'
    try {
        # The dedicated worker reopens its restricted settings for every pass.
        $settings = [IO.File]::ReadAllText($policy) | ConvertFrom-Json -AsHashtable
        if ($settings.Jwt -or $settings.Observability -or !$settings.Certificate) { throw 'Unexpected worker settings.' }
        $settings.Certificate['RenewalFallbackDays'] = 60
        [IO.File]::WriteAllText($policy, ($settings | ConvertTo-Json -Depth 20))
        $until = [DateTime]::UtcNow.AddMinutes(17)
        do {
            Start-Sleep -Seconds 3
            if ($workerProcess.HasExited -or (Get-Service RelaxKonOSServer).Status -ne 'Stopped') { throw 'Offline ownership changed.' }
            if (Test-Path -LiteralPath $schedule) {
                $rows = @([IO.File]::ReadAllText($schedule) | ConvertFrom-Json)
                if ($rows.Count -ne 1 -or $rows[0].ExecutorId -cne 'certificate.offline') { throw 'Wrong scan owner.' }
                if ($rows[0].CompletedAt) { break }
            }
            if ([DateTime]::UtcNow -ge $until) { throw 'Offline scan did not complete.' }
        } while ($true)
        $sample = $rows[0].OfflineExpiry
        if (!$sample.At -or $sample.Warning.Count -ne 1 -or [guid]$sample.Warning[0] -ne $leafId -or
            $sample.Expired.Count -or $rows[0].Operations.Count) { throw 'Unexpected offline certificate sample.' }
        $stamp = (Get-FileHash -LiteralPath $schedule).Hash
        Write-Output 'PASS WindowsSystem LocalService recorded one expiry warning before renewal with Core stopped'
    } finally { [IO.File]::WriteAllBytes($policy, $saved) }
    foreach ($round in 1,2) {
        Start-Service RelaxKonOSServer
        $until = [DateTime]::UtcNow.AddSeconds(60)
        do {
            try { Assert-Health; break }
            catch { if ([DateTime]::UtcNow -ge $until) { throw }; Start-Sleep -Milliseconds 500 }
        } while ($true)
        Assert-TestListener
        $http = [CertificateFixtureClient]::Open($url,$script:certificatePin)
        try {
            $null = Connect-CertificateFixture $credential
            do {
                $events = (Invoke-CertificateFixtureRequest GET $route).items
                if ($events.Count -ge 2) { break }
                if ([DateTime]::UtcNow -ge $until) { throw 'Missing replay.' }
                Start-Sleep -Milliseconds 300
            } while ($true)
            $alerts = @((Invoke-CertificateFixtureRequest GET 'event-alerts/alerts').items | Where-Object type -eq 'certificate.expiring_soon')
            if ($events.Count -ne 2 -or $events[1].problemCode -cne 'certificate.expiring_soon' -or
                [guid]$events[1].correlationId -ne [guid]$rows[0].Id -or $events[0].problemCode -cne 'certificate.expiry_cleared' -or
                $alerts.Count -ne 1 -or $alerts[0].status -ne 'resolved' -or $alerts[0].occurrenceCount -ne 1 -or
                [guid]$alerts[0].remediationTarget.resourceId -ne $leafId -or $workerProcess.HasExited -or
                (Get-FileHash -LiteralPath $schedule).Hash -cne $stamp) { throw 'Unexpected alert or changed offline scan.' }
            Write-Output "PASS WindowsSystem Core start $round, matched offline scan and leaf, one warning and one recovery"
            if ($round -eq 2) {
                $leaf = "certificates/$leafId"
                $revision = (Invoke-CertificateFixtureRequest GET $leaf).deletionReview.revision
                Grant-Access CertificateDelete "$leaf/delete/$revision"
                $job = Invoke-CertificateFixtureRequest DELETE $leaf @{confirmed=$true;expectedRevision=$revision} 202 ([guid]::NewGuid())
                Wait-CertificateFixtureOperation $leafId $job.operationId
            }
        } finally { $http.Dispose() }
        if ($round -eq 1) { Stop-Service RelaxKonOSServer }
    }
    & $uninstall @options -ExpectedInstallationId $original[0] -RemoveData -ConfirmRemoveData
    Assert-Removed
    if (Test-Path -LiteralPath $data) { throw 'Unexpected retained installation.' }
    Remove-Item -LiteralPath $outside
    Write-Output 'PASS WindowsSystem reviewed leaf removed, software and test data purged'
}

function Test-CertificateUninstall {
    $batch = $ExerciseCertificateUninstallOnly -or $ExerciseCertificateRemoteBatchOnly
    function New-Offer($leaf, $after) {
        $route = "certificates/$($leaf.id)"
        $hex = ([guid]$leaf.id).ToString('N')
        $review = Invoke-CertificateFixtureRequest POST "$route/uninstall/review"
        if ($review.planId -cnotmatch '\Auplan-[0-9a-f]{32}\z' -or $review.material.revision -cne $after.revision -or
            $review.primaryDomain -cne $leaf.primaryDomain -or $review.fingerprintSha256 -cne $leaf.fingerprintSha256) {
            throw 'Unexpected certificate review.'
        }
        $endpoint = "$route/uninstall/authorize"
        Invoke-CertificateFixtureRequest POST $endpoint @{review=$review;confirmed=$false} 400
        $body = @{review=$review;confirmed=$true}
        $review.primaryDomain = 'different.example.test'
        Invoke-CertificateFixtureRequest POST $endpoint $body 409
        $review.primaryDomain = $leaf.primaryDomain
        Invoke-CertificateFixtureRequest POST $endpoint $body 403
        Grant-Access CertificateDelete "$route/uninstall/$($review.planId)/$($after.revision)"
        $result = Invoke-CertificateFixtureRequest POST $endpoint $body
        if ($result.planId -cne $review.planId -or $result.certificateId -cne $leaf.id -or
            $result.authorizationId -cnotmatch ("\Acrt-" + $hex + "-[a-f0-9]{64}\z")) { throw 'Incorrect certificate authorization.' }
        Invoke-CertificateFixtureRequest POST $endpoint $body 409
        return $result
    }

    Assert-TestListener
    $url = "https://127.0.0.1:$port/api/v1.0/"
    $http = [CertificateFixtureClient]::Open($url,$script:certificatePin)
    try {
        $null = Connect-CertificateFixture $credential
        if (Invoke-CertificateFixtureRequest GET certificates) { throw 'Expected an empty certificate inventory.' }
        $leaf = New-TestCertificate @('localhost','127.0.0.1')
        $before = $leaf.deletionReview
        $route = "certificates/$($leaf.id)"
        $hex = ([guid]$leaf.id).ToString('N')
        $root = Join-Path $data 'server\managed-certificates'
        $selected = Join-Path $root $leaf.id
        $pin = $leaf.fingerprintSha256.Replace(':','')
        if ($before.registered -or $before.versionCount -ne 1 -or $pin -eq $script:certificatePin) { throw 'Invalid new certificate.' }
        $transition = [CertificateFixtureClient]::Open($url,$script:certificatePin,$pin)
        $transition.DefaultRequestHeaders.Authorization = $http.DefaultRequestHeaders.Authorization
        $http.Dispose()
        $http = $transition
        Grant-Access CertificateReplaceServerHttps "$route/server-https"
        $operation = Invoke-CertificateFixtureRequest POST "$route/deployments/kestrel" $null 202 ([guid]::NewGuid())
        Wait-CertificateFixtureOperation $leaf.id $operation.operationId
        $script:certificatePin = $pin
        Assert-Health
        $after = (Invoke-CertificateFixtureRequest GET $route).deletionReview
        if (!$after.isDefault -or !$after.registered -or $after.revision -ceq $before.revision) { throw 'TLS selection did not change.' }
        $stale = @{confirmed=$true;expectedRevision=$before.revision}
        Invoke-CertificateFixtureRequest DELETE $route $stale 403 ([guid]::NewGuid())
        Grant-Access CertificateDelete "$route/delete/$($before.revision)"
        Invoke-CertificateFixtureRequest DELETE $route @{confirmed=$true} 400 ([guid]::NewGuid())
        $job = Invoke-CertificateFixtureRequest DELETE $route $stale 202 ([guid]::NewGuid())
        Wait-CertificateFixtureOperation $leaf.id $job.operationId 'certificate.removal_changed'
        Assert-Health
        Write-Output "PASS $modeLabel pinned Kestrel replacement, missing grant, missing revision and stale deletion refused"

        $sibling = New-TestCertificate @('retained.example.test')
        $untouched = Join-Path $root $sibling.id
        $saved = @(Get-ChildItem -LiteralPath $untouched -File -Recurse -Force | Get-FileHash | ForEach-Object Hash)
        if (!$saved.Count -or !(Test-Path -LiteralPath $selected)) { throw 'Missing certificate files.' }
        if ($batch) {
            $extra = New-TestCertificate @('another.example.test')
            $extraPath = Join-Path $root $extra.id
            $extraHex = ([guid]$extra.id).ToString('N')
            $keyPath = Join-Path $extraPath 'nginx-private.key'
            $extraHash = (Get-FileHash -LiteralPath $keyPath).Hash
        }
        $first = New-Offer $leaf $after
        $cancel = @{authorizationId=$first.authorizationId}
        Invoke-CertificateFixtureRequest POST certificates/uninstall/revoke $cancel 204
        Invoke-CertificateFixtureRequest POST certificates/uninstall/revoke $cancel 404
        if ($batch) { $extraGrant = New-Offer $extra $extra.deletionReview }
        $accepted = New-Offer $leaf $after
        $receiptRoute = "certificates/uninstall/receipts/$($accepted.planId)"
        Invoke-CertificateFixtureRequest GET $receiptRoute $null 404
        Assert-Blocked @{CertificateAuthorizations=$first.authorizationId} 'Business approval or purge blocked.'
        Assert-Blocked @{CertificateAuthorizations=$accepted.authorizationId;RemoveData=$true;ConfirmRemoveData=$true} 'Invalid certificate approval or uninstall mode.'
        Write-Output "PASS $modeLabel review tamper, purpose, revoke, reuse, premature receipt and purge checks before stop"
    } finally { $http.Dispose() }

    $child = $null
    try {
        if ($ExerciseCertificateDesktopOnly -or $remoteCertificate) {
            if ($remoteCertificate) {
                Assert-TestListener
                $ids = if ($batch) { "$($extra.id),$($leaf.id)" } else { $leaf.id }
                [Console]::WriteLine("MOBILE $port $accountName $pin $ids")
                $raw = [Console]::ReadLine()
                if ($batch) {
                    $pair = "crt-$extraHex-[a-f0-9]{64},crt-$hex-[a-f0-9]{64}"
                    if ($raw -cnotmatch "\Auplan-[a-f0-9]{32},uplan-[a-f0-9]{32} $pair $pair\z" -or
                        @($raw -split '[, ]' | Sort-Object -Unique).Count -ne 6) { throw 'Wrong certificate batch.' }
                    $extraPlan, $lastPlan, $revokedExtra, $revokedLast, $newExtra, $newLast = $raw -split '[, ]'
                    if ($extraPlan -in @($accepted.planId,$extraGrant.planId) -or $lastPlan -in @($accepted.planId,$extraGrant.planId)) {
                        throw 'Reused certificate plan.'
                    }
                    Assert-Blocked @{CertificateAuthorizations=$extraGrant.authorizationId} 'Business approval or purge blocked.'
                    Assert-Blocked @{CertificateAuthorizations=$revokedExtra} 'Business approval or purge blocked.'
                    $extraGrant = @{planId=$extraPlan;authorizationId=$newExtra}
                    $raw = "$lastPlan $revokedLast $newLast"
                    Write-Output "PASS $modeLabel remote certificate batch ordered, both plans fresh"
                }
                if ($raw -cnotmatch '\A(uplan-[a-f0-9]{32}) (crt-[a-f0-9]{32}-[a-f0-9]{64}) (crt-[a-f0-9]{32}-[a-f0-9]{64})\z') {
                    throw 'Invalid Android certificate reply.'
                }
                $choice = @{Plan=$Matches[1]; Revoked=$Matches[2]; Code=$Matches[3]}
            } else {
                $handoff = Start-DesktopHandoff 'certificate' $leaf.id
                $child = $handoff.Child
                $choice = $handoff.Selection
            }
            $pattern = "\Acrt-$hex-[0-9a-f]{64}\z"
            if ($choice.Code -cnotmatch $pattern -or $choice.Revoked -cnotmatch $pattern -or
                $choice.Revoked -ceq $choice.Code -or $choice.Plan -cnotmatch '\Auplan-[0-9a-f]{32}\z' -or
                $choice.Plan -ceq $accepted.planId -or $choice.Code -ceq $accepted.authorizationId) {
                throw 'Invalid client certificate selection.'
            }
            Assert-Blocked @{CertificateAuthorizations=$accepted.authorizationId} 'Business approval or purge blocked.'
            Assert-Blocked @{CertificateAuthorizations=$choice.Revoked} 'Business approval or purge blocked.'
            $accepted = @{authorizationId=$choice.Code; planId=$choice.Plan}
            $receiptRoute = "certificates/uninstall/receipts/$($accepted.planId)"
            if ($ExerciseCertificateRemoteBatchOnly) {
                Write-Output "PASS $modeLabel prior session and client revoked certificates blocked before stop"
            } elseif ($ExerciseCertificateAndroidOnly) {
                Write-Output "PASS $modeLabel Android certificate manager revoked and superseded codes blocked before stop"
            } else {
                Write-Output 'PASS Windows native certificate manager cancelled review, revoked first code, superseded previous selection and handed off displayed code'
            }
        }
        $approvals = $accepted.authorizationId
        $expected = "certificates.leaves.$hex"
        if ($batch) {
            $approvals = "$($extraGrant.authorizationId),$approvals"
            $expected = "certificates.leaves.$extraHex,$expected"
            Assert-Blocked @{CertificateAuthorizations="$($accepted.authorizationId),$($first.authorizationId)"} 'Duplicate certificate.'
            Assert-Blocked @{CertificateAuthorizations="$($extraGrant.authorizationId),$($first.authorizationId)"} 'Business approval or purge blocked.'
            $marker = Join-Path $selected 'unexpected-file'
            [IO.File]::Open($marker, 'CreateNew', 'Write').Dispose()
            try {
                Assert-Blocked @{CertificateAuthorizations=$approvals} 'Business approval or purge blocked.'
                if (!(Test-Path -LiteralPath $marker) -or (Get-FileHash -LiteralPath $keyPath).Hash -cne $extraHash) {
                    throw 'Certificate material changed during denied preflight.'
                }
            } finally { Remove-Item -LiteralPath $marker }
            Write-Output "PASS $modeLabel duplicate certificate, revoked last authorization and final directory drift refused before stop"
        }
        $lines = @(& $uninstall @options -ExpectedInstallationId $original[0] -CertificateAuthorizations $approvals |
            Where-Object { "$_" -clike 'uninstall-execution *' })
        Assert-Removed
        if ($lines.Count -ne 1) { throw 'Missing uninstall result.' }
        $result = $lines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
        if ($personalCertificate) { Assert-PersonalRecordRemoval $result $false ($expected -split ',') }
        $steps = @($result.completed | Where-Object stage -ceq 'ProcessExplicitBusinessData')
        if (!$result.succeeded -or ($steps.targetId -join ',') -cne $expected -or $lines[0] -cmatch 'crt-' -or
            ($batch -and (Test-Path -LiteralPath $extraPath)) -or (Test-Path -LiteralPath $selected) -or
            (Compare-Object $saved @(Get-ChildItem -LiteralPath $untouched -File -Recurse -Force | Get-FileHash | ForEach-Object Hash))) {
            throw 'Unexpected certificate uninstall scope.'
        }
        if ($batch) {
            Write-Output "PASS $modeLabel stage 6 removed two certificates in order, retained leaf and key hashes intact"
        } else {
            Write-Output "PASS $modeLabel stage 6 removed only selected Kestrel leaf, sibling file hashes intact $($result.planId)"
        }
        if ($remoteCertificate) {
            [Console]::WriteLine('MOBILE REMOVED')
            if ([Console]::ReadLine() -cne 'CLOSED') { throw 'Remote certificate dialog did not close.' }
        } elseif ($child) {
            $child.StandardInput.WriteLine('REMOVED')
            if (!$child.WaitForExit(25000) -or $child.ExitCode -ne 0 -or $child.StandardOutput.ReadLine() -cne 'CLOSED') {
                throw 'Certificate dialog did not clear the code after shutdown.'
            }
            Write-Output 'PASS Windows native certificate manager cleared code and reported uncertain revocation after shutdown'
        }
    } finally {
        if ($child) {
            $child.StandardInput.Close()
            if (!$child.WaitForExit(5000)) { $child.Kill() }
            $child.Dispose()
        }
    }
    Install-Candidate
    if (((Read-Identity) -join '|') -cne ($original -join '|')) { throw 'Installation identity changed.' }
    Assert-Blocked @{CertificateAuthorizations=$accepted.authorizationId} 'Business approval or purge blocked.'
    if ($batch) {
        Assert-Blocked @{CertificateAuthorizations=$extraGrant.authorizationId} 'Business approval or purge blocked.'
        Assert-Blocked @{CertificateAuthorizations=$approvals} 'Business approval or purge blocked.'
    }
    Assert-TestListener
    $http = [CertificateFixtureClient]::Open($url,$script:certificatePin)
    try {
        $null = Connect-CertificateFixture $credential
        $remaining = @(Invoke-CertificateFixtureRequest GET certificates)
        if ($remaining.Count -ne 1 -or $remaining[0].id -cne $sibling.id -or
            $remaining[0].fingerprintSha256 -cne $sibling.fingerprintSha256) { throw 'Unexpected retained certificate.' }
        Invoke-CertificateFixtureRequest GET $route $null 404
        $receipt = Invoke-CertificateFixtureRequest GET $receiptRoute
        if ($receipt.certificateId -cne $leaf.id -or $receipt.planId -cne $accepted.planId -or $receipt.removedVersions -ne 1 -or
            (Invoke-CertificateFixtureRequest GET "$route/deployments/kestrel").registered) { throw 'Incorrect certificate receipt or registration.' }
        if ($batch) {
            Invoke-CertificateFixtureRequest GET "certificates/$($extra.id)" $null 404
            $additionalReceipt = Invoke-CertificateFixtureRequest GET "certificates/uninstall/receipts/$($extraGrant.planId)"
            if ($additionalReceipt.planId -cne $extraGrant.planId -or $additionalReceipt.certificateId -cne $extra.id -or
                $additionalReceipt.removedVersions -ne 1 -or $additionalReceipt.planId -ceq $receipt.planId) {
                throw 'Missing independent certificate receipt.'
            }
            Write-Output "PASS $modeLabel both certificate receipts verified, individual and combined replay refused"
        }
        Write-Output "PASS $modeLabel same identity reinstall, bootstrap TLS, replay refused, sibling and receipt verified"
        $other = "certificates/$($sibling.id)"
        $revision = (Invoke-CertificateFixtureRequest GET $other).deletionReview.revision
        Grant-Access CertificateDelete "$other/delete/$revision"
        $job = Invoke-CertificateFixtureRequest DELETE $other @{confirmed=$true;expectedRevision=$revision} 202 ([guid]::NewGuid())
        Wait-CertificateFixtureOperation $sibling.id $job.operationId
        if ((Test-Path -LiteralPath $untouched) -or (Invoke-CertificateFixtureRequest GET certificates)) { throw 'Online deletion incomplete.' }
    } finally { $http.Dispose() }
    $purgeLines = @(& $uninstall @options -ExpectedInstallationId $original[0] -RemoveData -ConfirmRemoveData |
        Where-Object { "$_" -clike 'uninstall-execution *' })
    Assert-Removed
    if ($purgeLines.Count -ne 1) { throw 'Missing certificate purge result.' }
    $purged = $purgeLines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
    if (!$purged.succeeded -or $purged.failed.Count -or $purged.notExecuted.Count -or
        $purged.completed[-1].targetId -cne 'platform.data') { throw 'Incomplete final certificate purge.' }
    if ($personalCertificate) { Assert-PersonalRecordRemoval $purged $true @() }
    if (Test-Path -LiteralPath $data) { throw 'Unexpected retained data.' }
    Remove-Item -LiteralPath $outside
    Write-Output "PASS $modeLabel online deletion by exact review followed by clean purge"
}

if ($personalRecords) {
    if ([Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0) { throw 'Use the personal owner desktop.' }
    $accountName = [Environment]::UserName
    $ownerAccount = [Security.Principal.NTAccount]::new($env:COMPUTERNAME, $accountName)
    if ($ownerAccount.Translate([Security.Principal.SecurityIdentifier]).Value -ne $identity.User.Value) {
        throw 'Use a disposable local Windows account on the isolated desktop.'
    }
    if (($personalCertificate -or $personalNginx) -and !(Get-LocalGroupMember -SID 'S-1-5-32-544' -ErrorAction Stop |
        Where-Object { $_.SID.Value -eq $identity.User.Value })) {
        throw 'Use an existing local administrator with an unelevated desktop for certificate or Nginx grants.'
    }
    if (!$PersonalOwnerPassword) { $PersonalOwnerPassword = Read-Host 'Local test account password' -AsSecureString }
    if (!$PersonalOwnerPassword.Length) { throw 'A nonempty password is required.' }
    $credential = [pscredential]::new($accountName, $PersonalOwnerPassword)
}

if ($ExercisePartialDataOnly -or $ExerciseIdentityScopeOnly) {
    if ((Test-Path -LiteralPath $data) -or (Test-Path -LiteralPath $program)) { throw 'Expected a clean fixture.' }
    $store = Join-Path $data 'server'
    $orphan = Join-Path $store 'event-alerts.db-wal'
    [void][IO.Directory]::CreateDirectory($store)
    [IO.File]::WriteAllText($orphan,'unclaimed')
    foreach ($entry in 'bootstrap','service') {
        try {
            if ($entry -eq 'bootstrap') {
                & $install @options -BundlePath $Bundle -ServerPort $port -NetworkProfile local -CertificateMode none
            } elseif ($personal) {
                & (Join-Path $Bundle 'deployment\windows\Install-RelaxKonOSPersonal.ps1') -InstallRoot $program -DataRoot $data -Version '1.0' -ListenUrl "http://127.0.0.1:$port"
            } else {
                $payload = Join-Path $Bundle 'payload\windows'
                $orphanRequest = @{ InstallRoot=$program; DataRoot=$data; GuardianVersion='1.0'; ServerPort=$port
                    ServerExecutable=(Join-Path $payload 'server\RelaxKonOS.Server.exe')
                    PrivilegedHelperExecutable=(Join-Path $payload 'privileged-helper\RelaxKonOS.PrivilegedHelper.exe')
                    GuardianExecutable=(Join-Path $payload 'guardian\RelaxKonOS.Guardian.Agent.exe') }
                & (Join-Path $Bundle 'deployment\windows\Install-RelaxKonOSServices.ps1') @orphanRequest
            }
            throw 'Orphan alert WAL accepted.'
        } catch { if ($_.Exception.Message -notlike 'Unclaimed server data.*') { throw } }
        Assert-Removed
        if ([IO.File]::ReadAllText($orphan) -cne 'unclaimed' -or (Test-Path -LiteralPath $stateFile)) {
            throw 'Orphan database or installation record changed.'
        }
    }
    [IO.File]::Delete($orphan)
    [IO.Directory]::Delete($store,$false)
    [IO.Directory]::Delete($data,$false)
    Write-Output "PASS $Mode bootstrap and service installer refused orphan alert WAL before identity or program creation"
    if ($ExerciseIdentityScopeOnly) {
        if ($personal -and (Test-Path -LiteralPath (Join-Path $env:ProgramFiles ('RelaxKonOS-Personal\' + $identity.User.Value)))) {
            throw 'Unexpected personal Helper files.'
        }
        Remove-Item -LiteralPath $outside
        Write-Output "PASS $Mode preflight left no program, data, service or startup registration"
        return
    }
}
Install-Candidate
$original = Read-Identity
if ($ExerciseNginxStorageOnly) {
    Test-CustomNginxStorage
    return
}
if ($exerciseRecords) {
    $modeLabel = if ($personalRecords) { 'WindowsUser' } else { 'WindowsSystem' }
    if (!$personalRecords) {
        $accountName = 'rkbook' + [guid]::NewGuid().ToString('N').Substring(0,12)
        $profilePath = Join-Path "$env:SystemDrive\Users" $accountName
        if (Test-Path -LiteralPath $profilePath) { throw 'Unexpected profile.' }
        $secret = 'Aa1!' + [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(30))
        if ($ExerciseNginxAndroidOnly -or $ExerciseInboundAndroidOnly -or $remoteCertificate -or $remoteCompose -or $ExerciseProxyAndroidOnly -or $remoteBackup -or $ExerciseTunnelAndroid) { $secret = $mobileSecret }
        $secure = ConvertTo-SecureString $secret -AsPlainText -Force
        $account = New-LocalUser -Name $accountName -Password $secure -AccountExpires (Get-Date).AddMinutes(15)
    }
    $browserClient = $null
    $headers = @{}
    function Write-RecordHandoff([string]$OwnerId, [string]$TargetIds) {
        Assert-TestListener
        if ($TabletRecords) {
            if ($script:certificatePin -cnotmatch '\A[A-F0-9]{64}\z') { throw 'Missing TLS certificate pin.' }
            [Console]::WriteLine("MOBILE $port $accountName $script:certificatePin $OwnerId $TargetIds")
        } else {
            [Console]::WriteLine("MOBILE $port $accountName $OwnerId $TargetIds")
        }
    }
    function Assert-TestListener {
        if ($personalRecords) {
            $ownerId = (Get-PersonalRecordProcess).Id
        } else {
            $owner = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'"
            if ($owner.State -ne 'Running') { throw 'Expected a running Server service.' }
            $ownerId = $owner.ProcessId
        }
        $listeners = @(Get-NetTCPConnection -State Listen -LocalPort $port)
        if (!$listeners.Count -or @($listeners | Where-Object {
            $_.LocalAddress -notin @('127.0.0.1','::1') -or $_.OwningProcess -ne $ownerId
        }).Count) { throw 'Unexpected local listener.' }
    }
    function Start-DesktopHandoff([string]$scenario, [string]$previous) {
        Assert-TestListener
        $start = [Diagnostics.ProcessStartInfo]::new($desktopFixture)
        $start.WorkingDirectory = Split-Path -Parent $desktopFixture
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardInput = $start.RedirectStandardOutput = $start.RedirectStandardError = $true
        $start.ArgumentList.Add("--$scenario-uninstall-handoff")
        $scheme = if ($scenario -cin 'certificate','inbound','nginx') { 'https' } else { 'http' }
        $start.ArgumentList.Add("$scheme" + "://127.0.0.1:$port/")
        $child = [Diagnostics.Process]::Start($start)
        try {
            $discard = $child.StandardError.ReadToEndAsync()
            $child.StandardInput.WriteLine($accountName)
            $child.StandardInput.WriteLine($secret)
            if ($scenario -ceq 'compose') {
                foreach ($stage in 'LOGIN','INVENTORY','REVOKED','AUTHORIZATIONS') {
                    $line = $child.StandardOutput.ReadLineAsync()
                    if (!$line.Wait(60000)) { throw "Compose desktop timed out at $stage." }
                    if ($stage -eq 'AUTHORIZATIONS') {
                        if ($line.Result -cnotmatch '\A(cps-[a-f0-9]{32}-[a-f0-9]{64}) (cps-[a-f0-9]{32}-[a-f0-9]{64})\z' -or
                            $Matches[1] -ceq $Matches[2]) { throw 'Invalid private Compose response.' }
                        return @{Child=$child; Revoked=$Matches[1]; Code=$Matches[2]}
                    }
                    if ($line.Result -cne $stage) { throw "Compose desktop failed at $stage." }
                }
            }
            if ($scenario -cin 'certificate','inbound','nginx') { $child.StandardInput.WriteLine($script:certificatePin) }
            $child.StandardInput.WriteLine($previous)
            $pipe = $child.StandardOutput.ReadLineAsync()
            if (!$pipe.Wait(60000)) { throw 'Desktop handoff timeout.' }
            if (!$pipe.Result) {
                [void]$child.WaitForExit(5000)
                throw "Desktop handoff failed, exit $($child.ExitCode)."
            }
            try { $selection = $pipe.Result | ConvertFrom-Json }
            catch { throw 'Invalid private desktop response.' }
            return @{Child=$child; Selection=$selection}
        } catch {
            $child.StandardInput.Close()
            if (!$child.WaitForExit(5000)) { $child.Kill() }
            $child.Dispose()
            throw
        }
    }
    function Invoke-BookmarkTest([string]$Route, [string]$Json, [int]$Expected=200, [string]$Method='POST') {
        Assert-TestListener
        if ($ExerciseGitStorageOnly -or $nginxClient -or $TabletRecords -or ($personalRecords -and !$ExerciseBookmarkUninstallOnly)) {
            $http = Open-RecordFixtureClient
            try {
                $payload = if ($Json) { $Json } else { $null }
                return Invoke-CertificateFixtureRequest $Method $Route $payload $Expected -RawJson
            } finally { $http.Dispose() }
        }
        if ($ExerciseBookmarkUninstallOnly) {
            $http = $browserClient
            $payload = if ($Json) { $Json } else { $null }
            return Invoke-CertificateFixtureRequest $Method $Route $payload $Expected -RawJson
        }
        $argsForRequest = @{Uri="http://127.0.0.1:$port/api/v1.0/$Route"; Method=$Method; Headers=$headers
            TimeoutSec=20; MaximumRedirection=0; NoProxy=$true; SkipHttpErrorCheck=$true}
        if ($Json) { $argsForRequest.ContentType = 'application/json'; $argsForRequest.Body = $Json }
        $response = Invoke-WebRequest @argsForRequest
        if ($response.StatusCode -ne $Expected) { throw "Unexpected $Route status $($response.StatusCode)" }
        if (($Route -clike '*/uninstall/*' -or $Route -clike 'browser/history/removal/*') -and $Expected -in 200,204 -and (
                'no-store' -notin $response.Headers['Cache-Control'] -or 'no-referrer' -notin $response.Headers['Referrer-Policy'])) {
            throw 'Missing private uninstall response headers.'
        }
        if ($Expected -eq 200 -or (($exerciseBackup -or $ExerciseDeploymentBatchOnly) -and $Expected -eq 202) -or $Route -cin @('proxy/profiles','tunnels/profiles','tunnels')) { return [Text.Encoding]::UTF8.GetString($response.RawContentStream.ToArray()) }
    }
    function Assert-PrivateRevocation([string]$Root, [string]$Authorize, [string]$Confirmation) {
        $grant = Invoke-BookmarkTest $Authorize $Confirmation | ConvertFrom-Json
        if (!$grant.authorizationId -or $grant.planId -cne ($Confirmation | ConvertFrom-Json).review.planId) {
            throw 'Wrong revocation test plan.'
        }
        $endpoint = "$Root/uninstall/revoke"
        $payload = @{authorizationId=$grant.authorizationId} | ConvertTo-Json -Compress
        $wrongType = 'tpf-' + [guid]::NewGuid().ToString('N') + '-' + ('a' * 64)
        Invoke-BookmarkTest $endpoint '{"authorizationId":"invalid"}' 400
        Invoke-BookmarkTest $endpoint (@{authorizationId=$wrongType} | ConvertTo-Json -Compress) 400
        Invoke-BookmarkTest ($endpoint + '?extra=1') $payload 400
        Invoke-BookmarkTest $endpoint (@{authorizationId=$grant.authorizationId;extra=$true} | ConvertTo-Json -Compress) 400
        Invoke-BookmarkTest $endpoint $payload 204
        Invoke-BookmarkTest $endpoint $payload 404
        Invoke-BookmarkTest $Authorize $Confirmation 409
        Write-Output "PASS $modeLabel $Root protected responses, invalid and wrong type, query, extra field, POST revoke and replay checked"
    }
    try {
        if (!$personalRecords) {
            Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $account
            $credential = [pscredential]::new($accountName, $secure)
            $null = Start-Process -FilePath "$env:SystemRoot\System32\cmd.exe" -ArgumentList '/d','/c','exit 0' `
                -Credential $credential -LoadUserProfile -WorkingDirectory $env:SystemRoot -WindowStyle Hidden -Wait -PassThru
            $profile = Get-CimInstance Win32_UserProfile -Filter "SID='$($account.SID.Value)'"
            if (!$profile -or $profile.Special -or $profile.LocalPath -ne $profilePath) { throw 'Test identity missing.' }
        }
        if ($ExerciseGuardianStream) {
            try {
                Test-GuardianStream
            } finally {
                & $uninstall @options -ExpectedInstallationId $original[0] -RemoveData -ConfirmRemoveData
                Assert-Removed
                if (Test-Path -LiteralPath $data) { throw 'Guardian test data remains.' }
                Remove-Item -LiteralPath $outside
                Write-Output 'PASS WindowsSystem Guardian stream fixture purged'
            }
            return
        }
        if ($ExerciseGitStorageOnly) {
            Test-GitBuildStorage
            return
        }
        if ($exerciseNginx) {
            if (!$personalNginx) { Add-LocalGroupMember -SID 'S-1-5-32-544' -Member $account }
            Test-ManagedNginxUninstall
            if (!$personalNginx) {
                Remove-Item -LiteralPath (Join-Path $receiptRoot 'component-cleanup.json')
                if (!$existingAudit) { [IO.Directory]::Delete($receiptRoot, $false) }
            }
            if ($ExerciseNginxRecoveryOnly -and $existingAudit) {
                if ($launcherSnapshot -cne (Get-NginxLauncherSnapshot $receiptRoot)) { throw 'Launcher history changed.' }
                Write-Output "PASS $modeLabel existing launcher history unchanged after Nginx recovery"
            }
            Remove-Item -LiteralPath $outside
            return
        }
        if ($certificateExercise) {
            if (!$personalCertificate) { Add-LocalGroupMember -SID 'S-1-5-32-544' -Member $account }
            if ($ExerciseCertificateExpiryOnly) { Test-CertificateExpiry }
            elseif ($inboundExercise) { Test-InboundCredentialUninstall }
            else { Test-CertificateUninstall }
            return
        }
        if ($exerciseDeployment) {
            Test-RetainedDeploymentUninstall
            return
        }
        if ($exerciseCompose) {
            Test-ComposeUninstall
            return
        }
        if ($exerciseBackup) {
            $customBackup = $ExerciseBackupCustomOnly -or $backupBatch
            $backupLeaf = if ($customBackup) { 'custom-backups' } else { 'backup-recovery' }
            function Start-BackupFixture([switch]$WithKey) {
                $config = Join-Path $program ('versions\' + (Read-Record).version + '\server\appsettings.host.json')
                $binary = [IO.File]::ReadAllBytes($config)
                $settings = [IO.File]::ReadAllText($config) | ConvertFrom-Json -AsHashtable
                if ($settings.ContainsKey('BackupRecovery')) { throw 'Expected an unconfigured test recovery store.' }
                $settings.BackupRecovery = @{}
                if ($backupBatch) { $settings.BackupRecovery.MaximumVerifiedBackupsPerApplication = 3 }
                if ($WithKey) {
                    $settings.BackupRecovery.KeyEncryptionKeyBase64 = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
                }
                if ($customBackup) { $settings.BackupRecovery.RootDirectory = "data/$backupLeaf" }
                try {
                    if ($personalBackup) {
                        Assert-TestListener
                        . (Join-Path $program 'deployment\windows\RelaxKonOSPersonalRuntime.ps1')
                        Stop-PersonalServer $program $data -Drain
                    } else { Stop-Service RelaxKonOSServer }
                    [IO.File]::WriteAllText($config, ($settings | ConvertTo-Json -Depth 40 -Compress))
                    if ($personalBackup) {
                        Start-PersonalServer $program $data
                    } else { Start-Service RelaxKonOSServer }
                    for ($i=0; $i -lt 60; $i++) {
                        try { Assert-Health; break } catch { Start-Sleep -Milliseconds 500 }
                    }
                    Assert-Health
                } finally {
                    [IO.File]::WriteAllBytes($config, $binary)
                }
            }
            Start-BackupFixture -WithKey
            function Connect-BackupFixture {
                $headers.Clear()
                $body = @{identifier=$accountName; password=$credential.GetNetworkCredential().Password; deviceName='P5 backup'; clientPlatform='windows'; clientVersion='1.0.0'}
                $login = Invoke-BookmarkTest 'auth/login' ($body | ConvertTo-Json -Compress) | ConvertFrom-Json
                if (!$login.tokens.accessToken -or $login.assignedRole -ne 'controller') { throw 'Missing backup controller.' }
                $headers.Authorization = 'Bearer ' + $login.tokens.accessToken
            }
            Connect-BackupFixture
            if (!(Invoke-BookmarkTest 'backup-recovery/availability' '' 200 GET | ConvertFrom-Json).available) {
                throw 'Recovery configuration unavailable.'
            }
            $headers['Idempotency-Key'] = [guid]::NewGuid().ToString('N')
            $source = Invoke-BookmarkTest 'application-deployments/applications' '{"name":"backup-fixture","sourceKind":"image","workloadKind":"worker","readinessLevel":"process","healthCheckPath":null}' | ConvertFrom-Json
            if ($ExerciseBackupUninstallOnly -or $ExerciseBackupBatchOnly) {
                $headers['Idempotency-Key'] = [guid]::NewGuid().ToString('N')
                $online = Invoke-BookmarkTest "backup-recovery/applications/$($source.id)/definition-backups" '' 202 | ConvertFrom-Json
                $headers.Remove('Idempotency-Key')
                $onlineHex = ([guid]$online.backupId).ToString('N')
                $onlinePath = Join-Path $data "server\$backupLeaf\objects\$onlineHex\definition.rkbr"
                $onlineRoute = "backup-recovery/backups/$($online.backupId)/removal"
                if ($online.state -ine 'verified' -or !(Test-Path -LiteralPath $onlinePath -PathType Leaf)) { throw 'Missing online object.' }
                $review = Invoke-BookmarkTest "$onlineRoute/review" '' | ConvertFrom-Json -DateKind String
                $request = @{review=$review; confirmedBackupId=$online.backupId} | ConvertTo-Json -Depth 6 -Compress
                $removed = Invoke-BookmarkTest "$onlineRoute/apply" $request | ConvertFrom-Json
                if ($removed.planId -cne $review.planId -or $removed.backupId -cne $online.backupId -or
                    $removed.cleanupPending -ne $false -or (Test-Path -LiteralPath $onlinePath)) { throw 'Online cleanup incomplete.' }
                Invoke-BookmarkTest "$onlineRoute/apply" $request 409
                Write-Output "PASS $modeLabel separate online backup deletion and replay refusal"
            }
            $headers['Idempotency-Key'] = [guid]::NewGuid().ToString('N')
            $created = Invoke-BookmarkTest "backup-recovery/applications/$($source.id)/definition-backups" '' 202 | ConvertFrom-Json
            $headers.Remove('Idempotency-Key')
            $hex = ([guid]$created.backupId).ToString('N')
            $cipher = Join-Path $data "server\$backupLeaf\objects\$hex\definition.rkbr"
            if ($customBackup -and (Test-Path -LiteralPath "$data\server\backup-recovery\objects\$hex")) {
                throw 'Unexpected default copy.'
            }
            if ($created.state -ine 'verified' -or !(Test-Path -LiteralPath $cipher -PathType Leaf)) { throw 'Backup not verified.' }
            if ($backupBatch) {
                $additional = @(1..2 | ForEach-Object {
                    $headers['Idempotency-Key'] = [guid]::NewGuid().ToString('N')
                    $item = Invoke-BookmarkTest "backup-recovery/applications/$($source.id)/definition-backups" '' 202 | ConvertFrom-Json
                    if ($item.state -ine 'verified') { throw 'Unverified additional backup.' }
                    $item
                })
                $headers.Remove('Idempotency-Key')
                $siblingHex = ([guid]$additional[0].backupId).ToString('N')
                $firstHex = ([guid]$additional[1].backupId).ToString('N')
                if (@(@($siblingHex,$firstHex,$hex) | Sort-Object -Unique).Count -ne 3) { throw 'Repeated backup ID.' }
                $siblingCipher = Join-Path $data "server\$backupLeaf\objects\$siblingHex\definition.rkbr"
                $firstCipher = Join-Path $data "server\$backupLeaf\objects\$firstHex\definition.rkbr"
                $siblingHash = (Get-FileHash -LiteralPath $siblingCipher).Hash
                $firstHash = (Get-FileHash -LiteralPath $firstCipher).Hash
                $firstRoute = "backup-recovery/backups/$($additional[1].backupId)"
                $firstReview = Invoke-BookmarkTest "$firstRoute/uninstall/review" '' | ConvertFrom-Json -DateKind String
                if (!$remoteBackup) {
                    $firstBody = @{review=$firstReview; confirmedBackupId=$additional[1].backupId} | ConvertTo-Json -Depth 6 -Compress
                    $firstGrant = Invoke-BookmarkTest "$firstRoute/uninstall/authorize" $firstBody | ConvertFrom-Json
                    if ($firstGrant.planId -cne $firstReview.planId -or $firstGrant.authorizationId -cnotmatch "\Abdf-$firstHex-[a-f0-9]{64}\z") {
                        throw 'Invalid additional backup grant.'
                    }
                }
                Write-Output "PASS $modeLabel three verified backups under a registered custom root"
            }
            $route = "backup-recovery/backups/$($created.backupId)"
            $review = Invoke-BookmarkTest "$route/uninstall/review" '' | ConvertFrom-Json
            $body = @{review=$review; confirmedBackupId=$created.backupId} | ConvertTo-Json -Depth 6 -Compress
            Invoke-BookmarkTest "$route/removal/apply" $body 409
            $child = $null
            try {
                if ($remoteBackup) {
                    Invoke-BookmarkTest 'auth/logout' '{"refreshToken":null}' 204
                    $headers.Clear()
                    $targets = if ($backupBatch) { "$($additional[1].backupId),$($created.backupId)" } else { $created.backupId }
                    Write-RecordHandoff $source.id $targets
                    $reply = [Console]::ReadLine()
                    if ($backupBatch) {
                        if ($reply -cnotmatch "\A(uplan-[a-f0-9]{32}),(uplan-[a-f0-9]{32}) (bdf-$firstHex-[a-f0-9]{64}),(bdf-$hex-[a-f0-9]{64})\z") {
                            throw 'Missing ordered backup approvals.'
                        }
                        $firstGrant = @{planId=$Matches[1]; authorizationId=$Matches[3]}
                        $plan = $Matches[2]
                        $code = $Matches[4]
                        $previousPlans = @($firstReview.planId, $review.planId)
                        if ($plan -ceq $firstGrant.planId -or $previousPlans -ccontains $plan -or $previousPlans -ccontains $firstGrant.planId) {
                            throw 'Wrong backup review.'
                        }
                        Write-Output "PASS $modeLabel accepted ordered client backup approvals for two fresh plans"
                    } else {
                        if ($reply -cnotmatch "\A(uplan-[a-f0-9]{32}) (bdf-$hex-[a-f0-9]{64})\z" -or $Matches[1] -ceq $review.planId) {
                            throw 'Missing Android backup approval.'
                        }
                        $plan = $Matches[1]
                        $code = $Matches[2]
                        Write-Output "PASS $modeLabel accepted Android selection for the exact verified backup and a fresh plan"
                    }
                    Assert-TestListener
                } elseif ($ExerciseBackupDesktopOnly) {
                    Invoke-BookmarkTest 'auth/logout' '{"refreshToken":null}' 204
                    $headers.Clear()
                    $previous = ConvertTo-Json -InputObject @(@{Id=$created.backupId;Plan='backup'}) -Compress
                    $handoff = Start-DesktopHandoff 'backup' $previous
                    $child = $handoff.Child
                    $selection = $handoff.Selection
                    if ($selection.Rows.Count -ne 1 -or $selection.Rows[0].Id -cne $created.backupId -or
                        $selection.Rows[0].Plan -cnotmatch '\Auplan-[0-9a-f]{32}\z' -or $selection.Rows[0].Plan -ceq $review.planId) {
                        throw 'Wrong desktop backup selection or review.'
                    }
                    $plan = $selection.Rows[0].Plan
                    $code = $selection.Codes
                    Write-Output "PASS $modeLabel desktop SDK selected verified backup, closed and revoked first grant, revealed new grant in masked dialog"
                } else {
                    Assert-PrivateRevocation 'backup-recovery' "$route/uninstall/authorize" $body
                    $review = Invoke-BookmarkTest "$route/uninstall/review" '' | ConvertFrom-Json
                    $body = @{review=$review; confirmedBackupId=$created.backupId} | ConvertTo-Json -Depth 6 -Compress
                    $plan = $review.planId
                    $code = (Invoke-BookmarkTest "$route/uninstall/authorize" $body | ConvertFrom-Json).authorizationId
                }
                if ($code -cnotmatch "^bdf-$hex-[0-9a-f]{64}$") { throw 'Missing exact backup approval.' }
                Assert-Blocked @{BackupAuthorizations=$code; RemoveData=$true; ConfirmRemoveData=$true} 'Invalid definition backup approval or uninstall mode.'
                Assert-Blocked @{BackupAuthorizations=("bdf-$hex-" + ('0' * 64))} 'Business approval or purge blocked.'
                Write-Output "PASS $modeLabel definition backup verified, online proof separation, invalid grant and purge combination refused before stop"
                if ($backupBatch) {
                    $lastCode = $code
                    $code = "$($firstGrant.authorizationId),$lastCode"
                    Assert-Blocked @{BackupAuthorizations="$lastCode,bdf-$hex-$('f'*64)"} 'Duplicate definition backup.'
                    Assert-Blocked @{BackupAuthorizations="$($firstGrant.authorizationId),bdf-$hex-$('f'*64)"} 'Business approval or purge blocked.'
                    $originalBytes = [IO.File]::ReadAllBytes($cipher)
                    try {
                        [IO.File]::WriteAllBytes($cipher, [byte[]]($originalBytes + 1))
                        Assert-Blocked @{BackupAuthorizations=$code} 'Business approval or purge blocked.'
                        if ((Get-FileHash -LiteralPath $firstCipher).Hash -cne $firstHash -or
                            (Get-FileHash -LiteralPath $siblingCipher).Hash -cne $siblingHash) { throw 'Earlier or unselected object changed.' }
                    } finally { [IO.File]::WriteAllBytes($cipher,$originalBytes) }
                    Write-Output "PASS $modeLabel duplicate backup, invalid last grant and changed last ciphertext blocked before stop"
                }
                if ($ExerciseBackupLockedOnly) {
                    $expectedFailure = 'uninstall.system_business_audit_incomplete'
                    if ($personalBackup) {
                        $expectedFailure = 'uninstall.user_business_audit_incomplete'
                        $beforeLock = Get-PersonalRecordProcess
                        $helperId = (Get-CimInstance Win32_Service -Filter "Name='$($services[0])'").ProcessId
                        if (!$helperId) { throw 'Missing personal Helper before backup lock.' }
                    }
                    # The read handle allows comparison with the reviewed ciphertext but denies deletion.
                    $lock = [IO.File]::Open($cipher, 'Open', 'Read', 'ReadWrite')
                    $checkpoints = [Collections.Generic.List[string]]::new()
                    try {
                        & $uninstall @options -ExpectedInstallationId $original[0] -BackupAuthorizations $code | ForEach-Object {
                            if ("$_" -clike 'uninstall-execution *') { $checkpoints.Add($_) }
                        }
                        throw 'Locked object unexpectedly removed.'
                    } catch {
                        if ($_.Exception.Message -cne 'Business removal failed. Check the execution and record receipts.') { throw }
                    } finally { $lock.Dispose() }
                    if ($checkpoints.Count -ne 1) { throw 'Expected a single partial receipt.' }
                    $failure = $checkpoints[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
                    $ledger = Get-Content -Raw -LiteralPath "$data\server\$backupLeaf\manifests.json" | ConvertFrom-Json
                    if ($failure.succeeded -ne $false -or $failure.failed.Count -ne 1 -or
                        $failure.failed[0].targetId -cne "application-deployments.definition-backup.$hex" -or
                        $failure.failed[0].stage -cne 'ProcessExplicitBusinessData' -or
                        $failure.failed[0].errorCode -cne $expectedFailure -or
                        $failure.notExecuted[0].stage -cne 'RemovePrograms' -or $ledger.entries.Count -ne 0 -or
                        $ledger.removals.Count -ne 1 -or $ledger.removals[0].planId -cne $plan -or
                        $ledger.retirements.Count -ne 1 -or $ledger.retirements[0].backupId -cne $created.backupId -or
                        !(Test-Path -LiteralPath $cipher) -or !(Read-Record).installed -or
                        (Test-Path -LiteralPath "$program\uninstall-retry.dpapi")) { throw 'Unexpected pending backup receipt.' }
                    Write-Output "PASS $modeLabel locked ciphertext blocked program removal after one committed retirement"
                    if ($personalBackup) {
                        Assert-PersonalBusinessStop $failure $beforeLock $helperId
                        . (Join-Path $program 'deployment\windows\RelaxKonOSPersonalRuntime.ps1')
                        Start-PersonalServer $program $data
                    } else {
                        foreach ($name in 'RelaxKonOSPrivilegedHelper','RelaxKonOSGuardian','RelaxKonOSProxyExpiry',
                            'RelaxKonOSCertificateRenewal','RelaxKonOSSubscriptionRefresh', 'RelaxKonOSTunnelWatch','RelaxKonOSServer') {
                            Start-Service -Name $name
                        }
                    }
                    for ($i=0; $i -lt 60; $i++) {
                        try { Assert-Health; break } catch { Start-Sleep -Milliseconds 500 }
                    }
                    Assert-Health
                    Connect-BackupFixture
                    $finished = Invoke-BookmarkTest "$route/removal/receipts/$plan" '' 200 GET | ConvertFrom-Json
                    if ($finished.planId -cne $plan -or $finished.backupId -cne $created.backupId -or
                        $finished.cleanupPending -ne $false -or (Test-Path -LiteralPath $cipher) -or
                        (Invoke-BookmarkTest 'backup-recovery/availability' '' 200 GET | ConvertFrom-Json).available) {
                        throw 'Pending object did not reconcile on startup.'
                    }
                    Assert-Blocked @{BackupAuthorizations=$code} 'Business approval or purge blocked.'
                    Write-Output "PASS $modeLabel startup without key completed original backup receipt, removed pending ciphertext and refused replay"
                    if ($personalBackup) {
                        $retained = Invoke-Removal @{}
                        Assert-PersonalRecordRemoval $retained $false @()
                    } else {
                        & $uninstall @options -ExpectedInstallationId $original[0] | Out-Null
                    }
                } else {
                    $lines = @(& $uninstall @options -ExpectedInstallationId $original[0] -BackupAuthorizations $code | Where-Object { "$_" -clike 'uninstall-execution *' })
                }
                if ($remoteBackup) {
                    [Console]::WriteLine('MOBILE REMOVED')
                    if ([Console]::ReadLine() -cne 'CLOSED') { throw 'Remote backup dialog did not finish.' }
                }
                if ($child) {
                    $child.StandardInput.WriteLine('completed')
                    if (!$child.WaitForExit(15000) -or $child.ExitCode -ne 0) { throw 'Desktop backup dialog did not finish.' }
                }
            } finally {
                if ($child) {
                    $child.StandardInput.Close()
                    if (!$child.WaitForExit(5000)) { $child.Kill() }
                    $child.Dispose()
                }
            }
            Assert-Removed
            if (!$ExerciseBackupLockedOnly) {
                $result = $lines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
                $targets = @("application-deployments.definition-backup.$hex")
                if ($backupBatch) {
                    $targets = @("application-deployments.definition-backup.$firstHex") + $targets
                    if ((Test-Path -LiteralPath $firstCipher) -or (Get-FileHash -LiteralPath $siblingCipher).Hash -cne $siblingHash) {
                        throw 'Unexpected backup removal scope.'
                    }
                }
                $business = @($result.completed | Where-Object stage -CEQ 'ProcessExplicitBusinessData')
                if ($lines.Count -ne 1 -or $lines[0] -cmatch 'bdf-' -or !$result.succeeded -or
                    ($business.targetId -join ',') -cne ($targets -join ',') -or
                    $result.completed[3 + $targets.Count].stage -cne 'RemovePrograms' -or (Test-Path -LiteralPath $cipher)) {
                    throw 'Wrong stage or surviving backup.'
                }
                if ($personalBackup) { Assert-PersonalRecordRemoval $result $false $targets }
                Write-Output "PASS $modeLabel sealed backup removed at stage six, platform data retained"
            }
            Install-Candidate
            if ((Read-Identity)[0] -cne $original[0]) { throw 'Installation identity changed.' }
            if ($customBackup) { Start-BackupFixture }
            Connect-BackupFixture
            $receipt = Invoke-BookmarkTest "$route/removal/receipts/$plan" '' 200 GET | ConvertFrom-Json
            $detail = Invoke-BookmarkTest "application-deployments/applications/$($source.id)" '' 200 GET | ConvertFrom-Json
            if ($receipt.planId -cne $plan -or $receipt.backupId -cne $created.backupId -or $receipt.cleanupPending -ne $false -or $detail.application.name -cne 'backup-fixture' -or
                (Invoke-BookmarkTest 'backup-recovery/availability' '' 200 GET | ConvertFrom-Json).available) { throw 'Unexpected recovery state.' }
            if ($ExerciseBackupUninstallOnly -or $ExerciseBackupBatchOnly) {
                $onlineReceipt = Invoke-BookmarkTest "$onlineRoute/receipts/$($removed.planId)" '' 200 GET | ConvertFrom-Json
                if ($onlineReceipt.planId -cne $removed.planId -or $onlineReceipt.backupId -cne $online.backupId -or
                    $onlineReceipt.cleanupPending -ne $false -or $onlineReceipt.planId -ceq $plan) { throw 'Online receipt changed.' }
                if (!$backupBatch) { Assert-Blocked @{BackupAuthorizations=$code} 'Business approval or purge blocked.' }
                Write-Output "PASS $modeLabel separate online receipt retained after reinstall"
            }
            Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} '*application-deployments.state*'
            Write-Output "PASS $modeLabel same identity, receipt and source after reinstall without recovery key, purge still blocked"
            if ($backupBatch) {
                $firstReceipt = Invoke-BookmarkTest "$firstRoute/removal/receipts/$($firstGrant.planId)" '' 200 GET | ConvertFrom-Json
                $remaining = @(Invoke-BookmarkTest "backup-recovery/applications/$($source.id)/backups" '' 200 GET | ConvertFrom-Json)
                if ($firstReceipt.backupId -cne $additional[1].backupId -or $firstReceipt.planId -cne $firstGrant.planId -or
                    $firstReceipt.cleanupPending -ne $false -or $remaining.Count -ne 1 -or $remaining[0].backupId -cne $additional[0].backupId -or
                    (Get-FileHash -LiteralPath $siblingCipher).Hash -cne $siblingHash) { throw 'Missing second receipt or unselected backup.' }
                foreach ($spent in @($code,$firstGrant.authorizationId,$lastCode)) {
                    Assert-Blocked @{BackupAuthorizations=$spent} 'Business approval or purge blocked.'
                }
                Write-Output "PASS $modeLabel two ordered backup receipts, unselected ciphertext unchanged and all replays refused"
            }
            & $uninstall @options -ExpectedInstallationId $original[0] | Out-Null
            Assert-Removed
            $saved = Join-Path $PSScriptRoot 'backup-fixtures'
            if (Test-Path -LiteralPath $saved) { throw 'Unexpected handoff directory.' }
            [void][IO.Directory]::CreateDirectory($saved)
            if ($customBackup) {
                Write-Output "PASS $modeLabel custom backup outside default store, same directory receipt without recovery key"
            }
            foreach ($leaf in 'application-deployments',$backupLeaf) {
                $path = Join-Path $data "server\$leaf"
                if ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Redirected fixture.' }
                [IO.Directory]::Move($path, (Join-Path $saved $leaf))
            }
            Install-Candidate
            $purgeOptions = @{RemoveData=$true; ConfirmRemoveData=$true}
            if (!$personalBackup) { $purgeOptions.RemoveComponents = 'mihomo' }
            $purged = Invoke-Removal $purgeOptions
            if ($personalBackup) { Assert-PersonalRecordRemoval $purged $true @() }
            if ((Test-Path -LiteralPath $data) -or !(Test-Path -LiteralPath "$saved\$backupLeaf\manifests.json")) { throw 'Unexpected purge result.' }
            if ((Get-Item -LiteralPath $saved).FullName -cne (Join-Path $PSScriptRoot 'backup-fixtures')) { throw 'Unexpected fixture path.' }
            Remove-Item -LiteralPath $saved -Recurse -Force
            if (!$personalBackup) {
                Remove-Item -LiteralPath (Join-Path $receiptRoot 'component-cleanup.json')
                if (!$existingAudit) { [IO.Directory]::Delete($receiptRoot, $false) }
            }
            Remove-Item -LiteralPath $outside
            Write-Output "PASS $modeLabel isolated fixture handoff and confirmed purge"
            return
        }
        $receiptId = $null
        $historyReceiptId = $null
        if ($ExerciseProxyUninstallOnly -or $ExerciseProxyAndroidOnly) { Import-AcceptanceSqlite }
        function New-OrphanSubscription {
            $orphan = [guid]::NewGuid().ToString('D')
            $db = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$data\server\relaxkonos.db;Mode=ReadWrite;Pooling=False")
            try {
                $db.Open()
                $insert = $db.CreateCommand()
                $insert.CommandText = @"
INSERT INTO proxy_subscriptions(subscription_id,name,profile_id,protected_url,created_at,updated_at)
VALUES('$orphan','Disposable orphan','$([guid]::NewGuid())','fixture',CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)
"@
                if ($insert.ExecuteNonQuery() -ne 1) { throw 'Subscription fixture missing.' }
            } finally { $db.Dispose() }
            return $orphan
        }

        $previous = '[]'
        foreach ($purge in @($false,$true)) {
            if ($desktopRecords) {
                $scenario = if ($ExerciseHistoryDesktopOnly) { 'history' } elseif ($ExerciseBookmarkDesktopOnly) { 'bookmark' } elseif ($ExerciseTunnelDesktopOnly) { 'tunnel' } else { 'proxy' }
                $profileType = if ($ExerciseTunnelDesktopOnly) { 'tunnels.profiles.' } else { 'proxy.profiles.' }
                $prefix = if ($ExerciseTunnelDesktopOnly) { 'tpf' } else { 'prf' }
                $handoff = Start-DesktopHandoff $scenario $previous
                $child = $handoff.Child
                try {
                    $selection = $handoff.Selection
                    if ($ExerciseHistoryDesktopOnly) {
                        if ($selection.Rows.Count -ne 1 -or $selection.Rows[0].Plan -cnotmatch '\Auplan-[0-9a-f]{32}\z' -or
                            $selection.Codes -cnotmatch '\Ahst-[a-f0-9]{64}\z' -or $selection.Revoked -cnotmatch '\Ahst-[a-f0-9]{64}\z' -or
                            $selection.Revoked -ceq $selection.Codes -or ([guid]$selection.Rows[0].Id -eq [guid]::Empty) -ne $purge) {
                            throw 'Unexpected history approval.'
                        }
                        Assert-Blocked @{HistoryAuthorization=$selection.Revoked} 'Business approval or purge blocked.'
                        if ($purge) {
                            Write-Output 'PASS WindowsSystem native desktop verified history receipt, empty history and preserved bookmark ID after reinstall'
                        } else {
                            Assert-Blocked @{HistoryAuthorization=$selection.Codes; RemoveData=$true; ConfirmRemoveData=$true} 'Business approval or purge blocked.'
                            Write-Output 'PASS WindowsSystem retained bookmark prevented history-only purge before stop'
                        }
                    } elseif ($ExerciseBookmarkDesktopOnly) {
                        if ($selection.Rows.Count -ne 1 -or $selection.Rows[0].Id -cne [guid]::Empty.ToString() -or
                            $selection.Rows[0].Plan -cnotmatch '\Auplan-[0-9a-f]{32}\z' -or
                            $selection.Codes -cnotmatch '\Abkm-[0-9a-f]{64}\z') { throw 'Unexpected bookmark approval.' }
                        if ($purge) { Write-Output 'PASS WindowsSystem desktop SDK verified the account receipt for two bookmarks and an empty list after reinstall' }
                    } elseif ($selection.Rows.Count -ne 2 -or $selection.Rows[0].Id -eq $selection.Rows[1].Id -or
                        $selection.Codes -cnotmatch ("^$prefix-" + '[0-9a-f]{32}-[0-9a-f]{64},' + "$prefix-" + '[0-9a-f]{32}-[0-9a-f]{64}$')) {
                        throw 'Expected two desktop profile approvals.'
                    }
                    if ($purge -and !$browserDesktop) { Write-Output "PASS $scenario desktop SDK verified both profile receipts and empty profile list after reinstall" }
                    $previous = ConvertTo-Json -InputObject $selection.Rows -Compress
                    $request = @{ExpectedInstallationId=$original[0]}
                    if ($ExerciseHistoryDesktopOnly) { $request.HistoryAuthorization = $selection.Codes }
                    elseif ($ExerciseBookmarkDesktopOnly) { $request.BookmarkAuthorization = $selection.Codes }
                    elseif ($ExerciseTunnelDesktopOnly) { $request.TunnelAuthorizations = $selection.Codes }
                    else { $request.ProxyAuthorizations = $selection.Codes }
                    if ($purge) { $request.RemoveData=$true; $request.ConfirmRemoveData=$true; $request.RemoveComponents='mihomo' }
                    $lines = @(& $uninstall @options @request | Where-Object { "$_" -clike 'uninstall-execution *' })
                    $child.StandardInput.WriteLine('completed')
                    if (!$child.WaitForExit(15000) -or $child.ExitCode -ne 0) { throw 'Desktop dialog did not finish.' }
                } finally {
                    $child.StandardInput.Close()
                    if (!$child.WaitForExit(5000)) { $child.Kill() }
                    $child.Dispose()
                }
                Assert-Removed
                if ($lines.Count -ne 1 -or (Test-Path -LiteralPath $data) -eq $purge) { throw 'Desktop uninstall incomplete.' }
                $result = $lines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
                $index = if ($purge) { 5 } else { 3 }
                if (!$result.succeeded) { throw 'Desktop handoff refused.' }
                foreach ($item in $selection.Rows) {
                    $row = $result.completed[$index++]
                    $target = if ($ExerciseHistoryDesktopOnly) { 'browser.history' } elseif ($ExerciseBookmarkDesktopOnly) { 'browser.bookmarks' } else { $profileType + $item.Id.Replace('-','') }
                    if ($row.stage -cne 'ProcessExplicitBusinessData' -or $row.targetId -cne $target) {
                        throw 'Wrong record or uninstall order.'
                    }
                }
                if ($result.completed[$index].stage -cne 'RemovePrograms') { throw 'Unexpected platform order.' }
                if ($ExerciseHistoryDesktopOnly) {
                    if (($purge -and $result.completed[-1].stage -cne 'CleanPlatformData') -or $lines[0] -cmatch 'hst-[a-f0-9]{64}') {
                        throw 'Unexpected history installation receipt.'
                    }
                    Write-Output "PASS WindowsSystem native history same URL drift, cancel, HWND, masked reveal, revoke, fresh handoff and close, purge $purge plan $($result.planId)"
                } elseif ($ExerciseBookmarkDesktopOnly) {
                    Write-Output "PASS WindowsSystem bookmark desktop cancel, masked reveal, revoke, replay denied and fresh handoff, purge $purge steps $($result.completed.Count)"
                } else {
                    Write-Output "PASS WindowsSystem $scenario desktop picker reverse order, hidden codes revealed and transferred by pipe, purge $purge steps $($result.completed.Count)"
                }
                if (!$purge) {
                    Install-Candidate
                    if ((Read-Identity)[0] -cne $original[0]) { throw 'Desktop installation identity changed.' }
                    $replay = $request.Clone()
                    $replay.Remove('ExpectedInstallationId')
                    Assert-Blocked $replay 'Business approval or purge blocked.'
                    Write-Output "PASS WindowsSystem $scenario desktop original identity and replay denied after reinstall"
                }
                continue
            }
            $headers.Clear()
            if ($ExerciseBookmarkUninstallOnly) {
                Assert-TestListener
                $browserClient = [CertificateFixtureClient]::Open("https://127.0.0.1:$port/api/v1.0/", $script:certificatePin)
                $http = $browserClient
                $null = Connect-CertificateFixture $credential
                Write-Output "PASS $modeLabel local browser controller on verified HTTPS listener"
            } else {
                $body = @{identifier=$accountName; password=$credential.GetNetworkCredential().Password; deviceName='P5'; clientPlatform='windows'; clientVersion='1.0.0'}
                $login = Invoke-BookmarkTest 'auth/login' ($body | ConvertTo-Json -Compress) | ConvertFrom-Json
                if (!$login.tokens.accessToken -or $login.assignedRole -ne 'controller') { throw 'Missing record controller.' }
                $headers.Authorization = 'Bearer ' + $login.tokens.accessToken
            }
            if ($ExerciseProxyAndroidOnly) {
                if (!$purge) {
                    $orphan = New-OrphanSubscription
                    $selected = Invoke-BookmarkTest 'proxy/profiles' '{"name":"Selected","engineId":"mihomo"}' 201 | ConvertFrom-Json
                    $other = Invoke-BookmarkTest 'proxy/profiles' '{"name":"Other","engineId":"mihomo"}' 201 | ConvertFrom-Json
                    if ($selected.isActive -or $other.isActive -or !$other.id -or !$selected.id -or $selected.id -ceq $other.id) {
                        throw 'Expected two inactive profiles.'
                    }
                    Invoke-BookmarkTest 'auth/logout' '{"refreshToken":null}' 204
                    $headers.Clear()
                    Write-RecordHandoff $selected.id $orphan
                    $reply = [Console]::ReadLine()
                    $subHex = ([guid]$orphan).ToString('N')
                    $draftHex = ([guid]$selected.id).ToString('N')
                    $pair = "(sub-$subHex-[a-f0-9]{64}) (prf-$draftHex-[a-f0-9]{64})"
                    if ($reply -cnotmatch "\A(uplan-[a-f0-9]{32}) (uplan-[a-f0-9]{32}) $pair $pair\z" -or
                        $Matches[1] -ceq $Matches[2] -or $Matches[3] -ceq $Matches[5] -or $Matches[4] -ceq $Matches[6]) {
                        throw 'Unexpected Android proxy response.'
                    }
                    $plans = @($Matches[1],$Matches[2])
                    $revoked = @($Matches[3],$Matches[4])
                    $codes = $Matches[5] + ',' + $Matches[6]
                    Assert-TestListener
                    foreach ($code in $revoked) { Assert-Blocked @{ProxyAuthorizations=$code} 'Business approval or purge blocked.' }
                    Assert-Blocked @{ProxyAuthorizations=$codes;RemoveData=$true;ConfirmRemoveData=$true} 'Business approval or purge blocked.'
                    Write-Output 'PASS WindowsSystem both revoked Android codes and incomplete purge blocked before stop'
                    $lines = @(& $uninstall @options -ExpectedInstallationId $original[0] -ProxyAuthorizations $codes | Where-Object { "$_" -clike 'uninstall-execution *' })
                    [Console]::WriteLine('MOBILE REMOVED')
                    if ([Console]::ReadLine() -cne 'CLOSED') { throw 'Android proxy dialog did not close.' }
                    Assert-Removed
                    if ($lines.Count -ne 1) { throw 'Missing proxy receipt.' }
                    $result = $lines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
                    if (!$result.succeeded -or $result.completed[3].stage -cne 'ProcessExplicitBusinessData' -or
                        $result.completed[3].targetId -cne "proxy.subscriptions.$subHex" -or
                        $result.completed[4].stage -cne 'ProcessExplicitBusinessData' -or
                        $result.completed[4].targetId -cne "proxy.profiles.$draftHex" -or
                        $result.completed[5].stage -cne 'RemovePrograms') { throw 'Wrong proxy handoff order.' }
                    $audit = @(Get-Content -LiteralPath "$data\Proxy\state\proxy-audit.jsonl" | ConvertFrom-Json |
                        Where-Object { $_.planId -cin $plans })
                    if (($audit.planId -join ',') -cne (@($plans[0],$plans[0],$plans[1],$plans[1]) -join ',') -or
                        ($audit.result -join ',') -cne 'started,succeeded,started,succeeded') { throw 'Unexpected proxy audit.' }
                    Write-Output 'PASS WindowsSystem Android orphan then profile removed at stage six with ordered audits'
                    Install-Candidate
                    if ((Read-Identity)[0] -cne $original[0]) { throw 'Installation identity changed.' }
                    Assert-Blocked @{ProxyAuthorizations=$codes} 'Business approval or purge blocked.'
                    continue
                }
                $subReceipt = Invoke-BookmarkTest "proxy/subscriptions/removal/receipts/$($plans[0])" '' 200 GET | ConvertFrom-Json
                $draftReceipt = Invoke-BookmarkTest "proxy/profiles/removal/receipts/$($plans[1])" '' 200 GET | ConvertFrom-Json
                $left = @(Invoke-BookmarkTest 'proxy/profiles' '' 200 GET | ConvertFrom-Json)
                if ($subReceipt.planId -cne $plans[0] -or $subReceipt.subscriptionId -cne $orphan -or !$subReceipt.profileMissing -or
                    $draftReceipt.planId -cne $plans[1] -or $draftReceipt.profileId -cne $selected.id -or
                    $draftReceipt.revision -ne $selected.revision -or $left.Count -ne 1 -or $left[0].id -cne $other.id -or
                    $left[0].revision -ne $other.revision -or (Invoke-BookmarkTest 'proxy/subscriptions/removal/orphans' '' 200 GET) -cne '[]') {
                    throw 'Unexpected proxy receipt or neighbour.'
                }
                Write-Output 'PASS WindowsSystem same identity, both receipts and neighbour verified after reinstall, replay refused'
                $path = "proxy/profiles/$($other.id)/removal"
                $review = Invoke-BookmarkTest "$path/review" ''
                $body = '{"review":' + $review + ',"confirmedProfileId":"' + $other.id + '"}'
                $removed = Invoke-BookmarkTest "$path/apply" $body | ConvertFrom-Json
                if ($removed.profileId -cne $other.id -or (Invoke-BookmarkTest 'proxy/profiles' '' 200 GET) -cne '[]') {
                    throw 'Remaining profile was not removed.'
                }
                & $uninstall @options -ExpectedInstallationId $original[0] -RemoveComponents mihomo -RemoveData -ConfirmRemoveData | Out-Null
                Assert-Removed
                if (Test-Path -LiteralPath $data) { throw 'Surviving platform data.' }
                Write-Output 'PASS WindowsSystem isolated proxy cleanup and confirmed purge'
                continue
            }
            if ($ExerciseTunnelAndroid) {
                $profileOnly = $ExerciseTunnelAndroid -eq 'profile'
                $targetKind = if ($profileOnly) { 'tunnels.profiles' } else { 'tunnels.definitions' }
                function Add-TestProfile([string]$Name, [int]$Endpoint) {
                    $config = @{name=$Name;host='127.0.0.1';port=$Endpoint;authKind='token';tlsMode='default';runtimeMode='managed'}
                    $entry = Invoke-BookmarkTest 'tunnels/profiles' ($config | ConvertTo-Json -Compress) 201 | ConvertFrom-Json
                    $value = [guid]::NewGuid().ToString('N')
                    $change = @{token=$value;expectedRevision=$entry.revision}
                    Invoke-BookmarkTest "tunnels/profiles/$($entry.id)/secret" ($change | ConvertTo-Json -Compress) 204 PUT
                    return @{Id=$entry.id;Value=$value}
                }
                function Read-TestCipher([guid]$Id) {
                    $key = $Id.ToString('N')
                    return Read-GuardianScalar 'server\relaxkonos.db' "SELECT ProtectedValue FROM tunnel_secrets WHERE lower(replace(ServerProfileId,'-',''))='$key'"
                }
                function Remove-TestRow([string]$Id,[string]$OwnerId,[int]$Revision,[string]$Kind) {
                    $subject = @{recordId=$Id;profileId=$OwnerId;revision=$Revision;dataId=$Kind}
                    $review = Invoke-BookmarkTest 'tunnels/removals/review' ($subject | ConvertTo-Json -Compress)
                    $body = '{"review":' + $review + ',"confirmedDataId":"' + $Kind + '"}'
                    $receipt = Invoke-BookmarkTest 'tunnels/removals/apply' $body | ConvertFrom-Json
                    if ($receipt.recordId -cne $Id -or $receipt.dataId -cne $Kind) { throw 'Wrong online cleanup receipt.' }
                }
                if (!$purge) {
                    Import-AcceptanceSqlite
                    $selectedProfile = Add-TestProfile 'Selected' 17099
                    $profileId = $selectedProfile.Id
                    if ($profileOnly) {
                        $keep = Add-TestProfile 'Other' 17098
                        $recordId = $profileId
                        $revision = 2
                        $prefix = 'tpf'
                    } else {
                        $keep = $selectedProfile
                        $drafts = @(foreach ($index in 1,2) {
                            $definition = @{serverProfileId=$profileId;name="Draft$index";protocol='tcp';localHost='127.0.0.1'
                                localPort=(2020+$index);remotePort=(2200+$index);enabled=$false;encryption=$false;compression=$false}
                            Invoke-BookmarkTest 'tunnels' ($definition | ConvertTo-Json -Compress) 201 | ConvertFrom-Json
                        })
                        $recordId = $drafts[0].id
                        $revision = $drafts[0].revision
                        $prefix = 'tdf'
                    }
                    $cipher = Read-TestCipher $keep.Id
                    if (!$cipher -or !(Read-TestCipher $profileId)) { throw 'Missing encrypted tunnel fixture.' }
                    Invoke-BookmarkTest 'auth/logout' '{"refreshToken":null}' 204
                    $headers.Clear()
                    Write-RecordHandoff $profileId $recordId
                    $reply = [Console]::ReadLine()
                    $hex = ([guid]$recordId).ToString('N')
                    $pattern = "$prefix-$hex-" + '[a-f0-9]{64}'
                    if ($reply -cnotmatch "\A([a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}) ($pattern) ($pattern)\z" -or
                        $Matches[2] -ceq $Matches[3]) { throw 'Unexpected Android tunnel response.' }
                    $operation = $Matches[1]
                    $revoked = $Matches[2]
                    $code = $Matches[3]
                    Assert-TestListener
                    Assert-Blocked @{TunnelAuthorizations=$revoked} 'Business approval or purge blocked.'
                    Assert-Blocked @{TunnelAuthorizations=$code;RemoveData=$true;ConfirmRemoveData=$true} 'Business approval or purge blocked.'
                    Write-Output 'PASS WindowsSystem revoked Android code and incomplete purge blocked before stop'
                    $lines = @(& $uninstall @options -ExpectedInstallationId $original[0] -TunnelAuthorizations $code | Where-Object { "$_" -clike 'uninstall-execution *' })
                    [Console]::WriteLine('MOBILE REMOVED')
                    if ([Console]::ReadLine() -cne 'CLOSED') { throw 'Android tunnel dialog did not close.' }
                    Assert-Removed
                    if ($lines.Count -ne 1) { throw 'Missing tunnel receipt.' }
                    $result = $lines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
                    if (!$result.succeeded -or $result.completed[3].stage -cne 'ProcessExplicitBusinessData' -or
                        $result.completed[3].targetId -cne "$targetKind.$hex" -or $result.completed[4].stage -cne 'RemovePrograms' -or
                        (Read-TestCipher $keep.Id) -cne $cipher -or (Read-GuardianScalar 'server\relaxkonos.db' 'SELECT COUNT(*) FROM tunnel_secrets') -ne 1) {
                        throw 'Unexpected tunnel removal or encryption change.'
                    }
                    Write-Output "PASS WindowsSystem Android $ExerciseTunnelAndroid removed at stage six, retained ciphertext unchanged"
                    Install-Candidate
                    if ((Read-Identity)[0] -cne $original[0]) { throw 'Installation identity changed.' }
                    Assert-Blocked @{TunnelAuthorizations=$code} 'Business approval or purge blocked.'
                    continue
                }
                $receipt = Invoke-BookmarkTest "tunnels/removals/$operation" '' 200 GET | ConvertFrom-Json
                $retained = Invoke-BookmarkTest "tunnels/profiles/$($keep.Id)" '' 200 GET | ConvertFrom-Json
                $profiles = @(Invoke-BookmarkTest 'tunnels/profiles' '' 200 GET | ConvertFrom-Json)
                $remaining = @(Invoke-BookmarkTest 'tunnels' '' 200 GET | ConvertFrom-Json)
                if ($receipt.operationId -cne $operation -or $receipt.dataId -cne $targetKind -or
                    $receipt.recordId -cne $recordId -or $receipt.revision -ne $revision -or $profiles.Count -ne 1 -or
                    $profiles[0].id -cne $keep.Id -or $retained.revision -ne 2 -or $retained.token -cne $keep.Value -or
                    ($profileOnly -and $remaining.Count) -or (!$profileOnly -and ($remaining.Count -ne 1 -or $remaining[0].id -cne $drafts[1].id))) {
                    throw 'Unexpected Android tunnel retention or receipt.'
                }
                Write-Output 'PASS WindowsSystem same identity, receipt and neighbour verified after reinstall, replay refused'
                if (!$profileOnly) { Remove-TestRow $drafts[1].id $profileId $drafts[1].revision 'tunnels.definitions' }
                Remove-TestRow $keep.Id $keep.Id 2 'tunnels.profiles'
                if ((Read-GuardianScalar 'server\relaxkonos.db' 'SELECT COUNT(*) FROM tunnel_secrets') -ne 0) { throw 'Surviving tunnel data.' }
                & $uninstall @options -ExpectedInstallationId $original[0] -RemoveComponents mihomo -RemoveData -ConfirmRemoveData | Out-Null
                Assert-Removed
                if (Test-Path -LiteralPath $data) { throw 'Surviving platform data.' }
                Write-Output 'PASS WindowsSystem isolated tunnel cleanup and confirmed purge'
                continue
            }
            $route = 'browser/bookmarks'
            if ($purge) {
                $receipt = Invoke-BookmarkTest "$route/removal/receipts/$receiptId" '' 200 GET | ConvertFrom-Json
                if ($receipt.planId -cne $receiptId -or $receipt.removed -ne 1 -or $receipt.dataId -cne 'browser.bookmarks' -or
                    (Invoke-BookmarkTest $route '' 200 GET) -cne '[]') { throw 'Bookmark removal not durable.' }
                Write-Output 'PASS reinstalled Windows Core read the account receipt and empty bookmark set'
            }
            if ($ExerciseBookmarkUninstallOnly) {
                $historyPath = 'browser/history'
                if ($purge) {
                    $readback = Invoke-BookmarkTest "$historyPath/removal/receipts/$historyReceiptId" '' 200 GET | ConvertFrom-Json
                    if ($readback.planId -cne $historyReceiptId -or $readback.removed -ne 2 -or
                        $readback.dataId -cne 'browser.history' -or (Invoke-BookmarkTest $historyPath '' 200 GET) -cne '[]') {
                        throw 'History removal not durable.'
                    }
                    Write-Output "PASS $modeLabel reinstalled Core read history receipt and empty history"
                }
                $visit = '{"title":"First","url":"https://first.example/"}'
                Invoke-BookmarkTest $historyPath $visit 201
                if (!$purge) {
                    Invoke-BookmarkTest $historyPath '' 405 DELETE
                    $stale = Invoke-BookmarkTest "$historyPath/removal/review" ''
                    Invoke-BookmarkTest $historyPath $visit 201
                    Invoke-BookmarkTest "$historyPath/removal/apply" ('{"review":' + $stale + ',"confirmedDataId":"browser.history"}') 409
                    $unchanged = Invoke-BookmarkTest $historyPath '' 200 GET | ConvertFrom-Json
                    if ($unchanged.visitCount -ne 2) { throw 'History drift not preserved.' }
                    Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} '*browser.history*'
                    $reviewed = Invoke-BookmarkTest "$historyPath/removal/review" ''
                    $online = '{"review":' + $reviewed + ',"confirmedDataId":"browser.history"}'
                    Invoke-BookmarkTest "$historyPath/uninstall/authorize" $online 409
                    $removed = Invoke-BookmarkTest "$historyPath/removal/apply" $online | ConvertFrom-Json
                    Invoke-BookmarkTest "$historyPath/removal/apply" $online 409
                    $lookup = Invoke-BookmarkTest "$historyPath/removal/receipts/$($removed.planId)" '' 200 GET | ConvertFrom-Json
                    if ($lookup.planId -cne ($reviewed | ConvertFrom-Json).planId -or $lookup.removed -ne 1 -or
                        $lookup.dataId -cne 'browser.history' -or (Invoke-BookmarkTest $historyPath '' 200 GET) -cne '[]') {
                        throw 'Online history removal not committed.'
                    }
                    Write-Output "PASS $modeLabel history blocked purge before stop, retired DELETE, visit drift, wrong purpose, receipt and replay"
                    Invoke-BookmarkTest $historyPath $visit 201
                }
                Invoke-BookmarkTest $historyPath '{"title":"Second","url":"https://second.example/"}' 201
                $preview = Invoke-BookmarkTest "$historyPath/uninstall/review" ''
                $confirmation = '{"review":' + $preview + ',"confirmedDataId":"browser.history"}'
                Invoke-BookmarkTest "$historyPath/removal/apply" $confirmation 409
                Assert-PrivateRevocation $historyPath "$historyPath/uninstall/authorize" $confirmation
            }
            Invoke-BookmarkTest $route '{"title":"Test","url":"https://one.example/"}' 201
            $review = Invoke-BookmarkTest "$route/uninstall/review" ''
            $body = '{"review":' + $review + ',"confirmedDataId":"browser.bookmarks"}'
            Invoke-BookmarkTest "$route/removal/apply" $body 409
            if ($ExerciseProxyUninstallOnly -or $ExerciseBookmarkUninstallOnly) {
                Assert-PrivateRevocation $route "$route/uninstall/authorize" $body
                $review = Invoke-BookmarkTest "$route/uninstall/review" ''
                $body = '{"review":' + $review + ',"confirmedDataId":"browser.bookmarks"}'
            }
            $approval = Invoke-BookmarkTest "$route/uninstall/authorize" $body | ConvertFrom-Json
            $receiptId = $approval.planId
            if ($approval.count -ne 1 -or $approval.authorizationId -cnotmatch '^bkm-[a-f0-9]{64}$') { throw 'Missing approval.' }
            Assert-Blocked @{BookmarkAuthorization=('bkm-' + ('0' * 64))} 'Business approval or purge blocked.'
            Assert-Blocked @{RemoveData=$true; ConfirmRemoveData=$true} '*browser.bookmarks*'
            $request = @{ExpectedInstallationId=(Read-Record).installationId; BookmarkAuthorization=$approval.authorizationId}
            if ($ExerciseBookmarkUninstallOnly) {
                Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true;BookmarkAuthorization=$approval.authorizationId} 'Business approval or purge blocked.'
                $preview = Invoke-BookmarkTest "$historyPath/uninstall/review" ''
                $confirmation = '{"review":' + $preview + ',"confirmedDataId":"browser.history"}'
                $historyGrant = Invoke-BookmarkTest "$historyPath/uninstall/authorize" $confirmation | ConvertFrom-Json
                if ($historyGrant.count -ne 2 -or $historyGrant.planId -cne ($preview | ConvertFrom-Json).planId -or
                    $historyGrant.authorizationId -cnotmatch '^hst-[a-f0-9]{64}$') { throw 'Missing history approval.' }
                $historyReceiptId = $historyGrant.planId
                $request.HistoryAuthorization = $historyGrant.authorizationId
            }
            if ($ExerciseTunnelUninstallOnly) {
                if ($purge) {
                    $previousDraft = Invoke-BookmarkTest "tunnels/removals/$($tunnelGrant.operationId)" '' 200 GET | ConvertFrom-Json
                    $current = Invoke-BookmarkTest "tunnels/profiles/$profileId" '' 200 GET | ConvertFrom-Json
                    if ($previousDraft.operationId -cne $tunnelGrant.operationId -or $previousDraft.dataId -cne 'tunnels.definitions' -or
                        $previousDraft.recordId -cne $draft.id -or $previousDraft.revision -ne $draft.revision -or
                        $current.id -cne $profileId -or !$current.tokenConfigured -or $current.token -cne $testValue) {
                        throw 'Draft receipt or retained profile mismatch.'
                    }
                    Write-Output "PASS $modeLabel draft receipt and original profile token survived reinstall"
                    $target = @{recordId=$profileId;profileId=$profileId;revision=$current.revision;dataId='tunnels.profiles'}
                    $prefix = 'tpf'
                } else {
                    $config = @{name='Fixture';host='127.0.0.1';port=17099;authKind='token';tlsMode='default';runtimeMode='managed'}
                    $entry = Invoke-BookmarkTest 'tunnels/profiles' ($config|ConvertTo-Json -Compress) 201 | ConvertFrom-Json
                    $profileId = $entry.id
                    $testValue = [guid]::NewGuid().ToString('N')
                    $change = @{token=$testValue;expectedRevision=$entry.revision}
                    Invoke-BookmarkTest "tunnels/profiles/$profileId/secret" ($change|ConvertTo-Json -Compress) 204 PUT
                    $definition = @{serverProfileId=$profileId; name='Draft';protocol='tcp';localHost='127.0.0.1'
                        localPort=2021;remotePort=2201;enabled=$false;encryption=$false;compression=$false}
                    $draft = Invoke-BookmarkTest 'tunnels' ($definition|ConvertTo-Json -Compress) 201 | ConvertFrom-Json
                    $target = @{recordId=$draft.id;profileId=$profileId;revision=$draft.revision;dataId='tunnels.definitions'}
                    $prefix = 'tdf'
                }
                $review = Invoke-BookmarkTest 'tunnels/uninstall/review' ($target | ConvertTo-Json -Compress)
                $body = '{"review":' + $review + ',"confirmedDataId":"' + $target.dataId + '"}'
                Invoke-BookmarkTest 'tunnels/removals/apply' $body 409
                $cancelled = Invoke-BookmarkTest 'tunnels/uninstall/authorize' $body | ConvertFrom-Json
                $revoke = @{authorizationId=$cancelled.authorizationId} | ConvertTo-Json -Compress
                Invoke-BookmarkTest 'tunnels/uninstall/revoke?extra=1' $revoke 400
                Invoke-BookmarkTest 'tunnels/uninstall/revoke' $revoke 204
                Invoke-BookmarkTest 'tunnels/uninstall/revoke' $revoke 404
                Invoke-BookmarkTest 'tunnels/uninstall/authorize' $body 409
                Write-Output "PASS $modeLabel protected tunnel replies, POST revocation and replay refused"
                $review = Invoke-BookmarkTest 'tunnels/uninstall/review' ($target | ConvertTo-Json -Compress)
                $body = '{"review":' + $review + ',"confirmedDataId":"' + $target.dataId + '"}'
                $tunnelGrant = Invoke-BookmarkTest 'tunnels/uninstall/authorize' $body | ConvertFrom-Json
                $hex = $target.recordId.Replace('-','')
                if ($tunnelGrant.authorizationId -cnotmatch ("^$prefix-$hex-" + '[0-9a-f]{64}$') -or
                    $tunnelGrant.dataId -cne $target.dataId -or $tunnelGrant.recordId -cne $target.recordId) {
                    throw 'Wrong tunnel authorization.'
                }
                $request.TunnelAuthorizations = $tunnelGrant.authorizationId
                Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true;BookmarkAuthorization=$approval.authorizationId} 'Business approval or purge blocked.'
                if (!$purge) {
                    Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true;BookmarkAuthorization=$approval.authorizationId;
                        TunnelAuthorizations=$tunnelGrant.authorizationId} 'Business approval or purge blocked.'
                }
            }
            if ($ExerciseProxyUninstallOnly) {
                if ($purge) {
                    foreach ($item in $items) {
                        $check = Invoke-BookmarkTest "proxy/$($item.Kind)/removal/receipts/$($item.Plan)" '' 200 GET | ConvertFrom-Json
                        $field = $item.Field
                        if ($check.planId -cne $item.Plan -or $check.$field -cne $item.Id) { throw 'Unexpected proxy receipt.' }
                    }
                    Write-Output 'PASS reinstalled Windows Core verified both proxy receipts'
                }
                $orphan = New-OrphanSubscription
                $inactive = Invoke-BookmarkTest 'proxy/profiles' '{"name":"Uninstall fixture","engineId":"mihomo"}' 201 | ConvertFrom-Json
                if ($inactive.isActive -or !$inactive.id) { throw 'Expected inactive profile.' }
                $items = @(@{Kind='profiles'; Id=$inactive.id; Field='ProfileId'},@{Kind='subscriptions'; Id=$orphan; Field='SubscriptionId'})
                foreach ($item in $items) {
                    $path = "proxy/$($item.Kind)/$($item.Id)/uninstall"
                    $review = Invoke-BookmarkTest "$path/review" ''
                    $body = '{"review":' + $review + ',"confirmed' + $item.Field + '":"' + $item.Id + '"}'
                    Assert-PrivateRevocation 'proxy' "$path/authorize" $body
                    $review = Invoke-BookmarkTest "$path/review" ''
                    $body = '{"review":' + $review + ',"confirmed' + $item.Field + '":"' + $item.Id + '"}'
                    $grant = Invoke-BookmarkTest "$path/authorize" $body | ConvertFrom-Json
                    if (!$grant.authorizationId -or $grant.recordId -cne $item.Id -or
                        $grant.dataId -cne "proxy.$($item.Kind)") { throw 'Missing record approval.' }
                    $item.Plan = $grant.planId
                    $item.Code = $grant.authorizationId
                    $item.Target = $grant.dataId + '.' + $item.Id.Replace('-','')
                }
                Assert-Blocked @{RemoveData=$true; ConfirmRemoveData=$true; BookmarkAuthorization=$approval.authorizationId; ProxyAuthorizations=$items[0].Code} 'Business approval or purge blocked.'
                $request.ProxyAuthorizations = $items.Code -join ','
            }
            if ($ExerciseBookmarkUninstallOnly) {
                $browserClient.Dispose()
                $browserClient = $null
            }
            if ($purge) {
                $request.RemoveData=$true
                $request.ConfirmRemoveData=$true
                if (!$personalRecords) { $request.RemoveComponents='mihomo' }
            }
            $lines = @(& $uninstall @options @request | Where-Object { "$_" -clike 'uninstall-execution *' })
            Assert-Removed
            if ($lines.Count -ne 1 -or (Test-Path -LiteralPath $data) -eq $purge) { throw 'Incomplete uninstall.' }
            $result = $lines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
            if ($personalTunnel) {
                Assert-PersonalRecordRemoval $result $purge @('browser.bookmarks', ($target.dataId + '.' + $hex))
            } elseif ($personalProxy) {
                Assert-PersonalRecordRemoval $result $purge (@('browser.bookmarks') + $items.Target)
            } elseif ($personalRecords) {
                Assert-PersonalRecordRemoval $result $purge @('browser.bookmarks','browser.history')
            }
            $index = if ($purge -and !$personalRecords) { 5 } else { 3 }
            $programIndex = $index+1
            if ($ExerciseBookmarkUninstallOnly) {
                $row = $result.completed[$programIndex++]
                if ($row.stage -cne 'ProcessExplicitBusinessData' -or $row.targetId -cne 'browser.history' -or
                    $lines[0] -cmatch '(hst|bkm)-[0-9a-f]{64}') { throw 'Unexpected browser receipt.' }
                Write-Output "PASS $modeLabel incomplete purge refused, bookmarks then history, purge $purge plan $($result.planId)"
            }
            if ($ExerciseTunnelUninstallOnly) {
                $row = $result.completed[$programIndex++]
                if ($row.stage -cne 'ProcessExplicitBusinessData' -or $row.targetId -cne ($target.dataId + '.' + $hex)) {
                    throw 'Unexpected tunnel receipt.'
                }
                if ($lines[0] -cmatch '(tdf|tpf)-[0-9a-f]{32}-|bkm-[0-9a-f]{64}' -or $lines[0].Contains($testValue)) {
                    throw 'Unexpected tunnel material in receipt.'
                }
                Write-Output "PASS $modeLabel rejected incomplete purge and committed $($target.dataId) after bookmarks"
            }
            if ($ExerciseProxyUninstallOnly) {
                if (!$purge) { $audit = Get-Content -LiteralPath "$data\Proxy\state\proxy-audit.jsonl" | ConvertFrom-Json }
                foreach ($item in $items) {
                    $row = $result.completed[$programIndex++]
                    if ($row.stage -cne 'ProcessExplicitBusinessData' -or $row.targetId -cne $item.Target) { throw 'Wrong proxy stage.' }
                    if (!$purge -and (($audit | Where-Object planId -CEQ $item.Plan).result -join ',') -cne 'started,succeeded') {
                        throw 'Missing proxy audit.'
                    }
                }
                if ($lines[0] -cmatch '(prf|sub)-[0-9a-f]{32}-|bkm-[0-9a-f]{64}') { throw 'Approval leaked in execution response.' }
                Write-Output "PASS $modeLabel blocked incomplete selection, removed profile and orphan in order, purge $purge"
            }
            if (!$result.succeeded -or $result.completed[$index].stage -cne 'ProcessExplicitBusinessData' -or
                $result.completed[$index].targetId -cne 'browser.bookmarks' -or $result.completed[$programIndex].stage -cne 'RemovePrograms' -or
                ($purge -and !$personalRecords -and $result.completed[4].stage -cne 'VerifyComponentReceipts') -or
                ($purge -and $result.completed[-1].stage -cne 'CleanPlatformData')) {
                throw 'Unexpected business removal order.'
            }
            Write-Output "PASS $modeLabel rejected wrong approval and unapproved purge before stop, removed bookmarks once, purge $purge steps $($result.completed.Count)"
            if (!$purge) {
                Install-Candidate
                $reopened = Read-Identity
                if ($ExerciseTunnelUninstallOnly) {
                    if (($original -join '|') -cne ($reopened -join '|')) { throw 'Tunnel installation identity changed.' }
                    Assert-Blocked @{TunnelAuthorizations=$request.TunnelAuthorizations} 'Business approval or purge blocked.'
                    Write-Output "PASS $modeLabel same identity and spent tunnel approval refused before stop"
                }
                if ($ExerciseProxyUninstallOnly) {
                    if (($original -join '|') -cne ($reopened -join '|')) { throw 'Proxy installation identity changed.' }
                    Assert-Blocked @{ProxyAuthorizations=$request.ProxyAuthorizations} 'Business approval or purge blocked.'
                    Write-Output "PASS $modeLabel same identity and spent proxy approvals refused before stop"
                }
                if ($ExerciseBookmarkUninstallOnly) {
                    if (($original -join '|') -cne ($reopened -join '|')) { throw 'Retained identity changed.' }
                    Assert-Blocked @{BookmarkAuthorization=$approval.authorizationId;HistoryAuthorization=$historyGrant.authorizationId} 'Business approval or purge blocked.'
                    Write-Output "PASS $modeLabel same installation and keys after reinstall, spent browser grants denied before stop"
                }
                $original = $reopened
            }
        }
        if (!$personalRecords) {
            Remove-Item -LiteralPath (Join-Path $receiptRoot 'component-cleanup.json')
            if (!$existingAudit) { [IO.Directory]::Delete($receiptRoot, $false) }
        }
        Remove-Item -LiteralPath $outside
    } finally {
        if ($browserClient) { $browserClient.Dispose() }
        if (!$personalRecords) {
            $id = $account.SID
            if ((Get-LocalUser -SID $id).Name -cne $accountName) { throw 'Test account changed.' }
            Disable-LocalUser -SID $id
            try {
                for ($i = 0; $i -lt 60; $i++) {
                    $profile = Get-CimInstance Win32_UserProfile -Filter "SID='$($id.Value)'"
                    if (!$profile.Loaded) { break }
                    Start-Sleep -Milliseconds 250
                }
                if ($profile) {
                    if ($profile.Special -or $profile.Loaded -or $profile.LocalPath -ne $profilePath -or
                        (Get-Item -LiteralPath $profilePath -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                        throw 'Profile ownership uncertain.'
                    }
                    $profile | Remove-CimInstance
                }
            } finally { Remove-LocalUser -SID $id }
            if ((Test-Path -LiteralPath $profilePath) -or (Get-LocalUser -SID $id -ErrorAction SilentlyContinue)) {
                throw 'Temporary identity remains.'
            }
            Write-Output 'PASS removed temporary Windows account and profile'
        }
    }
    return
}
if ($ExercisePartialDataOnly -or $ExercisePartialProgramOnly -or $ExercisePartialDatabaseOnly -or $ExerciseLateJournalOnly) {
    # No delete sharing. Use a published assembly for the program failure
    # and a disposable file beside the retained identity for the data failure.
    $deployment = Join-Path $data 'deployment'
    $partialEngine = $uninstall
    if ($ExercisePartialProgramOnly) {
        $partialEngine = Join-Path $program 'deployment\bootstrap\Uninstall-RelaxKonOS.ps1'
        if ((Get-FileHash -LiteralPath $partialEngine).Hash -cne (Get-FileHash -LiteralPath $uninstall).Hash) {
            throw 'Installed uninstall engine changed.'
        }
        $before = (Get-FileHash -LiteralPath $stateFile).Hash
        $copy = Join-Path $deployment '.purge-sqlite'
        [void][IO.Directory]::CreateDirectory($deployment)
        $handle = [IO.File]::Open($copy,'CreateNew','Write','None')
        try {
            $handle.WriteByte(42)
            $handle.Flush($true)
            foreach ($purge in @($false,$true)) {
                try {
                    & $partialEngine @options -ExpectedInstallationId $original[0] -RemoveData:$purge -ConfirmRemoveData:$purge
                    throw 'Unexpected acceptance of stale database recovery material.'
                } catch { if ($_.Exception.Message -ne 'Unexpected database recovery material.') { throw } }
                Assert-Health
                if ($before -cne (Get-FileHash -LiteralPath $stateFile).Hash) { throw 'State changed on refusal.' }
            }
        } finally { $handle.Dispose() }
        if ([IO.File]::ReadAllBytes($copy)[0] -ne 42) { throw 'Recovery fixture changed.' }
        [IO.File]::Delete($copy)
        Write-Output "PASS $Mode installed engine refused retain and purge with locked recovery copy, health and state preserved"
        $held = Join-Path $program ('versions\' + (Read-Record).version + '\server\RelaxKonOS.Server.dll')
        [IO.File]::WriteAllText($marker,'retained')
        $stream = [IO.File]::Open($held, 'Open', 'Read', 'Read')
    } else {
        Import-AcceptanceSqlite
        $mainFile = Join-Path $data 'server\relaxkonos.db'
        $databases = 'relaxkonos.db','security-audit.db','event-alerts.db'
        $probes = @{}
        foreach ($name in $databases) { $probes[$name] = [guid]::NewGuid().ToString('N') }
        function Test-AcceptanceDatabase([string]$Name, [switch]$Seed) {
            $path = Join-Path $data ('server\' + $Name)
            if (!$probes.ContainsKey($Name) -or ((Test-Path -LiteralPath $path) -and
                (Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw 'Unexpected database fixture path.'
            }
            # Auxiliary stores may be lazy. Never create the main database or a missing restored file.
            $access = if (!$Seed) { 'ReadOnly' } elseif ($Name -ceq 'relaxkonos.db') { 'ReadWrite' } else { 'ReadWriteCreate' }
            $db = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$path;Mode=$access;Pooling=False")
            try {
                $db.Open()
                $command = $db.CreateCommand()
                if ($Seed) {
                    $command.CommandText = 'CREATE TABLE acceptance_purge_marker(value TEXT NOT NULL); INSERT INTO acceptance_purge_marker VALUES ($value);'
                    [void]$command.Parameters.AddWithValue('$value',$probes[$Name])
                    [void]$command.ExecuteNonQuery()
                    $command.Parameters.Clear()
                }
                $command.CommandText = 'PRAGMA quick_check'
                if ($command.ExecuteScalar() -cne 'ok') { throw 'Database integrity check failed.' }
                $command.CommandText = 'SELECT value FROM acceptance_purge_marker'
                if ($command.ExecuteScalar() -cne $probes[$Name]) { throw 'Database marker lost.' }
            } finally { $db.Dispose() }
        }
        foreach ($name in $databases) { Test-AcceptanceDatabase $name -Seed }
        Write-Output "PASS $Mode distinct SQLite markers and quick_check in main, audit and event databases before stop"
        if ($ExerciseLateJournalOnly) {
            # Inject either during registration or after Stage has closed the
            # snapshot, immediately before the ordinary removal path runs.
            $anchor = if ($JournalAtRemoval) {
                'if ($KeepGuardian) { Remove-PlatformChildren $DataRoot'
            } else { '$saved = Read-BoundInstallationRecord $DataRoot $InstallRoot $Mode' }
            $locations = @(Select-String -LiteralPath $partialEngine -SimpleMatch $anchor)
            if ($locations.Count -ne 1 -or (Test-Path variable:global:rkLateJournal)) { throw 'Unexpected injection scope.' }
            $late = @{ Root=$data; Id=$original[0]; AtRemoval=[bool]$JournalAtRemoval; Path=(Join-Path $data 'server\event-alerts.db-journal')
                Value=[guid]::NewGuid().ToString('N'); Created=$false }
            $global:rkLateJournal = $late
            $breakpoint = Set-PSBreakpoint -Script $partialEngine -Line $locations[0].LineNumber -Action {
                $fixture = $global:rkLateJournal
                if ($DataRoot -cne $fixture.Root -or $record.installationId -cne $fixture.Id -or
                    $record.installed -or $fixture.Created) { return }
                if ($fixture.AtRemoval) {
                    if ($registration.Hash -cnotmatch '^[0-9A-F]{64}$' -or
                        (Get-FileHash -LiteralPath $statePath).Hash -cne $registration.Hash -or
                        (Get-FileHash -LiteralPath (Join-Path $DataRoot 'deployment\.purge-sqlite')).Hash -cne $record.purgeDatabaseSha256) { return }
                } elseif ($Digest -cnotmatch '^[0-9A-F]{64}$') { return }
                $journal = [IO.File]::Open($fixture.Path,'CreateNew','Write','None')
                try {
                    $bytes = [Text.Encoding]::ASCII.GetBytes($fixture.Value)
                    $journal.Write($bytes,0,$bytes.Length)
                    $journal.Flush($true)
                    $fixture.Created = $true
                } finally { $journal.Dispose() }
            }
        } elseif ($ExercisePartialDatabaseOnly) {
            # Permit SQLite work and clean shutdown. Deny only Windows delete sharing.
            $held = $mainFile
            $stream = [IO.File]::Open($held, 'Open', 'Read', 'ReadWrite')
        } else {
            [void][IO.Directory]::CreateDirectory($deployment)
            $held = Join-Path $deployment '.held'
            $stream = [IO.File]::Open($held, 'CreateNew', 'Write', 'Read')
        }
    }
    $records = [Collections.Generic.List[string]]::new()
    $expectedFailure = $false
    try {
        if ($ExercisePartialDataOnly) { $stream.WriteByte(42); $stream.Flush($true) }
        & $partialEngine @options -ExpectedInstallationId $original[0] -RemoveData -ConfirmRemoveData | ForEach-Object {
            if ("$_" -clike 'uninstall-execution *') { $records.Add($_) }
        }
    } catch {
        $reason = $_.Exception.GetBaseException()
        $expectedFailure = if ($ExerciseLateJournalOnly) {
            $late.Created -and $reason -is [IO.InvalidDataException] -and $reason.Message -ceq 'Invalid stopped database set.'
        } elseif ($ExercisePartialDatabaseOnly -and $reason -is [ComponentModel.Win32Exception]) {
            $reason.NativeErrorCode -eq 32
        } else { ($reason.HResult -band 0xffff) -eq 32 }
        if (!$expectedFailure) { throw }
    } finally {
        if ($ExerciseLateJournalOnly) {
            Remove-PSBreakpoint $breakpoint
            Remove-Variable -Name rkLateJournal -Scope Global
        } else { $stream.Dispose() }
    }
    if (!$expectedFailure -or $records.Count -ne 1) { throw 'Expected one interrupted purge.' }
    $failed = $records[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
    $record = Read-Record
    if ($failed.succeeded -ne $false -or $failed.failed.Count -ne 1 -or
        $record.installed -ne $false -or $record.installationId -cne $original[0]) {
        throw 'Missing failure or retained installation record.'
    }
    $prefix = if ($personal) { 'uninstall.user_' } else { 'uninstall.system_' }
    if ($ExercisePartialProgramOnly) {
        if ($failed.recoveryMaterialPreserved -ne $true -or $failed.failed[0].stage -cne 'RemovePrograms' -or
            $failed.failed[0].errorCode -cne ($prefix+'programs_failed') -or $failed.failed[0].targetId -cne 'platform.binaries' -or
            $failed.notExecuted.Count -ne 1 -or $failed.notExecuted[0].stage -cne 'CleanPlatformData' -or
            (Test-Path -LiteralPath "$program\current") -or (Test-Path -LiteralPath "$program\uninstall-retry.dpapi") -or
            !(Test-Path -LiteralPath $held) -or !(Test-Path -LiteralPath "$data\server\relaxkonos.db") -or
            [IO.File]::ReadAllText($marker) -cne 'retained' -or (Get-Service -Name $services -ErrorAction SilentlyContinue)) {
            throw 'Unexpected partial program state.'
        }
        Write-Output "PASS $Mode real sharing violation after release detachment, platform services absent, data cleanup skipped $($failed.planId)"
    } else {
        Assert-Removed
        if ($failed.recoveryMaterialPreserved -ne $false -or $failed.completed[-1].targetId -cne 'platform.binaries' -or
            $failed.failed[0].errorCode -cne ($prefix+'data_failed') -or $failed.failed[0].stage -cne 'CleanPlatformData' -or
            $failed.notExecuted.Count) { throw 'Unexpected partial data receipt.' }
        $copy = Join-Path $deployment '.purge-sqlite'
        if ((Get-FileHash -LiteralPath $copy).Hash -cne $record.purgeDatabaseSha256) {
            throw 'Missing or unbound database recovery copy.'
        }
        if ($ExerciseLateJournalOnly) {
            $prior = (Get-FileHash -LiteralPath $stateFile).Hash
            if ([IO.File]::ReadAllText($late.Path) -cne $late.Value) { throw 'Changed test journal.' }
            try {
                & $install @options -BundlePath $Bundle -ServerPort $port -NetworkProfile local -CertificateMode none
                throw 'Unexpected reinstall with conflicting rollback journal.'
            } catch { if ($_.Exception.Message -notlike 'Missing or changed stopped databases.*') { throw } }
            Assert-Removed
            if ((Get-FileHash -LiteralPath $stateFile).Hash -cne $prior -or
                (Get-FileHash -LiteralPath $copy).Hash -cne $record.purgeDatabaseSha256 -or
                [IO.File]::ReadAllText($late.Path) -cne $late.Value) { throw 'Recovery conflict was not preserved.' }
            [IO.File]::Delete($late.Path)
            $point = if ($JournalAtRemoval) { 'after snapshot verification' } else { 'during snapshot registration' }
            Write-Output "PASS $Mode new event journal $point stopped purge and reinstall, record and copy unchanged"
        } elseif ($ExercisePartialDatabaseOnly) {
            Test-AcceptanceDatabase 'relaxkonos.db'
            Write-Output "PASS $Mode database sharing violation at CleanPlatformData, recovery unconfirmed, quick_check and marker intact $($failed.planId)"
        } else {
            if ([IO.File]::ReadAllBytes($held)[0] -ne 42 -or
                (Test-Path -LiteralPath "$data\server\relaxkonos.db")) { throw 'Unexpected partial data state.' }
            [IO.File]::Delete($held)
            Write-Output "PASS $Mode real sharing violation after database deletion, recovery unconfirmed $($failed.planId)"
        }
    }
    $identityFile = Join-Path $deployment 'appsettings.host.json'
    if ((Get-FileHash -LiteralPath $identityFile).Hash -cne $record.retainedIdentitySha256) {
        throw 'Retained identity was not bound to the uninstalled record.'
    }
    if ($ExercisePartialDataOnly) {
        # Simulate the final missing file without discarding the fixture's only keys.
        # Keep the original in the protected directory on the same volume.
        $savedIdentity = Join-Path $deployment ('identity-' + [guid]::NewGuid().ToString('N'))
        $beforeDigest = (Get-FileHash -LiteralPath $stateFile).Hash
        function Assert-ReinstallBlocked([string]$Expected = 'Missing or changed retained identity.*', $Request = $options) {
            try {
                & $install @Request -BundlePath $Bundle -ServerPort $port -NetworkProfile local -CertificateMode none
                throw 'Unexpected reinstall without recovery material.'
            } catch {
                if ($_.Exception.Message -notlike $Expected) { throw }
            }
            Assert-Removed
            if ((Get-FileHash -LiteralPath $stateFile).Hash -cne $beforeDigest -or
                (Test-Path -LiteralPath "$data\server\relaxkonos.db")) { throw 'Refusal changed retained state.' }
        }
        $other = $options.Clone()
        $other.InstallRoot = $program + '-' + [guid]::NewGuid().ToString('N')
        $copyHash = (Get-FileHash -LiteralPath $copy).Hash
        Assert-ReinstallBlocked 'Invalid installation record.*' $other
        if ((Test-Path -LiteralPath $other.InstallRoot) -or (Get-FileHash -LiteralPath $copy).Hash -cne $copyHash) {
            throw 'Changed installation root published a program or modified the database snapshot.'
        }
        Write-Output "PASS $Mode changed program root refused before snapshot recovery, record and copy unchanged"
        [IO.File]::Move($identityFile, $savedIdentity)
        try {
            Assert-ReinstallBlocked
            $changed = [IO.File]::ReadAllText($savedIdentity) | ConvertFrom-Json
            $changed.Observability.InstanceId = [guid]::NewGuid().ToString()
            [IO.File]::WriteAllText($identityFile, ($changed | ConvertTo-Json -Depth 10 -Compress))
            Assert-ReinstallBlocked
        } finally {
            if ([IO.File]::Exists($identityFile)) { [IO.File]::Delete($identityFile) }
            [IO.File]::Move($savedIdentity, $identityFile)
        }
        Write-Output "PASS $Mode missing or substituted retained identity blocked before any new service, program, database or record update"
        $savedCopy = Join-Path $deployment ('copy-' + [guid]::NewGuid().ToString('N'))
        [IO.File]::Move($copy, $savedCopy)
        try {
            Assert-ReinstallBlocked 'Missing or changed stopped databases.*'
            [IO.File]::WriteAllText($copy,'truncated')
            Assert-ReinstallBlocked 'Missing or changed stopped databases.*'
        } finally {
            if ([IO.File]::Exists($copy)) { [IO.File]::Delete($copy) }
            [IO.File]::Move($savedCopy, $copy)
        }
        Write-Output "PASS $Mode missing and truncated database copy blocked before publication, no empty database or record update"
        # Permit hashing the copy, but deny the delete access needed to
        # retire it. Recovery must refuse before linking any missing member.
        $copyReader = [IO.File]::Open($copy, 'Open', 'Read', 'Read')
        try {
            Assert-ReinstallBlocked 'Missing or changed stopped databases.*'
            foreach ($name in $databases) {
                foreach ($suffix in '', '-wal', '-journal') {
                    if (Test-Path -LiteralPath (Join-Path $data "server\$name$suffix")) {
                        throw 'Database member published while recovery copy could not be retired.'
                    }
                }
            }
        } finally { $copyReader.Dispose() }
        if ((Get-FileHash -LiteralPath $copy).Hash -cne $copyHash) { throw 'Locked database copy changed.' }
        Write-Output "PASS $Mode delete-denying reader on snapshot blocked all database publication, registration and copy unchanged"
    }
    $hostSettings = [IO.File]::ReadAllText($identityFile) | ConvertFrom-Json
    if ($hostSettings.Jwt.Secret -cne $original[1] -or $hostSettings.Observability.InstanceId -cne $original[2] -or
        $hostSettings.Observability.AuditHmacKey -cne $original[3]) { throw 'Lost host identity.' }
    Install-Candidate
    $after = Read-Identity
    foreach ($index in 0..3) {
        if ($after[$index] -cne $original[$index]) { throw 'Reinstalled host identity differs.' }
    }
    if ($ExercisePartialDatabaseOnly -or $ExercisePartialDataOnly -or $ExerciseLateJournalOnly) {
        foreach ($name in $databases) { Test-AcceptanceDatabase $name }
        if (Test-Path -LiteralPath $copy) { throw 'Redundant database copy after reinstall.' }
        Write-Output "PASS $Mode same identity after reinstall, original main, audit and event markers and quick_check verified, copy retired"
    }
    if ($ExercisePartialProgramOnly) {
        if ([IO.File]::ReadAllText($marker) -cne 'retained') { throw 'Reinstall changed retained data.' }
        Write-Output "PASS $Mode same version replaced incomplete payload, original identity and marker retained"
        Assert-LatePurgeRefusal operation
    }
    $lines = @(& $uninstall @options -ExpectedInstallationId $original[0] -RemoveData -ConfirmRemoveData |
        Where-Object { "$_" -clike 'uninstall-execution *' })
    Assert-Removed
    if ($lines.Count -ne 1 -or (Test-Path -LiteralPath $data)) { throw 'Missing fresh purge receipt.' }
    $final = $lines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
    if (!$final.succeeded -or $final.recoveryMaterialPreserved -ne $false -or $final.planId -ceq $failed.planId -or
        $final.completed[-1].stage -cne 'CleanPlatformData') { throw 'Expected a new completed data removal.' }
    Remove-Item -LiteralPath $outside
    Write-Output "PASS $Mode healthy same-host reinstall, new confirmed purge removed platform data $($final.planId)"
    return
}
if ($ExerciseComponentRetryOnly) {
    $external = Join-Path $receiptRoot 'component-cleanup.json'
    $grant = Join-Path $program 'uninstall-retry.dpapi'
    $local = Join-Path $data 'server\deployment\component-cleanup.json'
    [void][IO.Directory]::CreateDirectory($external)
    $request = @{ExpectedInstallationId=$original[0]; RemoveComponents='mihomo'; RemoveData=$true; ConfirmRemoveData=$true}
    $records = [Collections.Generic.List[string]]::new()
    $failure = $null
    try { & $uninstall @options @request | ForEach-Object {
        if ("$_" -clike 'uninstall-execution *') { $records.Add($_) }
    } } catch { $failure = $_ }
    if (-not $failure -or $records.Count -ne 1 -or -not [IO.File]::Exists($grant)) {
        if ($failure) { throw $failure }
        throw 'No verified retry grant.'
    }
    $first = $records[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
    if ($first.failed[0].stage -cne 'VerifyComponentReceipts' -or $first.completed[3].stage -cne 'ProcessExplicitComponents' -or
        $first.notExecuted[0].stage -cne 'RemovePrograms' -or $first.notExecuted[-1].stage -cne 'CleanPlatformData') {
        throw 'Unverified cleanup advanced into program removal.'
    }
    $digest = (Get-FileHash -LiteralPath $local).Hash
    if ([IO.Directory]::GetFileSystemEntries($receiptRoot).Length -ne 1) { throw 'Stale archive staging copy.' }
    [IO.Directory]::Delete($external, $false)
    Write-Output "PASS $Mode failed archive left no temporary receipt"
    Write-Output "PASS $Mode failed archive preserved platform and issued grant $($first.planId)"
    # Replace an empty directory just before the first program approval.
    # A fresh grant must be bound to the same plan and original batch.
    $materials = Join-Path $data 'server\managed-certificates'
    $moved = Join-Path $data 'server\original-certificates'
    if ((Test-Path -LiteralPath $moved) -or !(Test-Path -LiteralPath $materials -PathType Container) -or
        (Get-ChildItem -LiteralPath $materials -Force) -or
        ((Get-Item -LiteralPath $materials).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Expected empty certificate storage.'
    }
    $oldGrant = (Get-FileHash -LiteralPath $grant).Hash
    $pause = Set-PSBreakpoint -Script $uninstall -Command Assert-RemovalScope -Action {
        if (![IO.Directory]::Exists($moved)) {
            [IO.Directory]::Move($materials, $moved)
            [void][IO.Directory]::CreateDirectory($materials)
        }
    }
    $records.Clear()
    $failure = $null
    try { & $uninstall @options @request -ResumePlan $first.planId | ForEach-Object {
        if ("$_" -clike 'uninstall-execution *') { $records.Add($_) }
    } } catch { $failure = $_ }
    finally { Remove-PSBreakpoint $pause }
    if (!$failure -or $records.Count -ne 1 -or ![IO.Directory]::Exists($moved) -or
        !(Test-Path -LiteralPath $program) -or ![IO.File]::Exists($grant)) {
        if ($failure) { throw $failure }
        throw 'Missing program refusal evidence.'
    }
    $refusal = $records[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
    $target = if ($personal) { 'platform.binaries' } else { 'executor.guardian' }
    $code = if ($personal) { 'uninstall.user_purge_drift' } else { 'uninstall.system_purge_drift' }
    if ($refusal.planId -cne $first.planId -or $refusal.succeeded -or $refusal.completed.Count -ne 5 -or
        $refusal.completed[3].status -cne 'SkippedAlreadyCompleted' -or $refusal.completed[4].status -cne 'Completed' -or
        $refusal.failed[0].stage -cne 'RemovePrograms' -or $refusal.failed[0].targetId -cne $target -or
        $refusal.failed[0].errorCode -cne $code -or (Get-FileHash -LiteralPath $grant).Hash -ceq $oldGrant -or
        (Get-FileHash -LiteralPath $external).Hash -cne $digest) { throw 'Unexpected program refusal.' }
    [IO.Directory]::Delete($materials, $false)
    [IO.Directory]::Move($moved, $materials)
    Write-Output "PASS $Mode same plan refused before $target, original batch retained and new grant issued"
    $lines = @(& $uninstall @options @request -ResumePlan $first.planId | Where-Object { "$_" -clike 'uninstall-execution *' })
    Assert-Removed
    if ($lines.Count -ne 1 -or (Test-Path -LiteralPath $data) -or [IO.File]::Exists($grant) -or
        (Get-FileHash -LiteralPath $external).Hash -cne $digest) { throw 'Missing original receipt or incomplete cleanup.' }
    $last = $lines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
    if (-not $last.succeeded -or $last.planId -cne $first.planId -or $last.completed[3].status -cne 'SkippedAlreadyCompleted' -or
        $last.completed[4].stage -cne 'VerifyComponentReceipts' -or $last.completed[4].status -cne 'Completed') {
        throw 'Expected the same plan and verified original operation.'
    }
    Remove-Item -LiteralPath $external
    if (-not $existingAudit) { [IO.Directory]::Delete($receiptRoot, $false) }
    Remove-Item -LiteralPath $outside
    Write-Output "PASS $Mode resumed same plan with original component receipt, purge and service cleanup"
    return
}
if ($ExerciseComponentBatchOnly) {
    $external = Join-Path $receiptRoot 'component-cleanup.json'
    $previous = $null
    foreach ($purge in @($false,$true)) {
        $request = @{ExpectedInstallationId=$original[0]; RemoveComponents='mihomo,frp'}
        if ($purge) { $request.RemoveData=$true; $request.ConfirmRemoveData=$true }
        $lines = @(& $uninstall @options @request | Where-Object { "$_" -clike 'uninstall-execution *' })
        Assert-Removed
        if ($lines.Count -ne 1 -or (Test-Path -LiteralPath $data) -eq $purge) { throw 'Incomplete platform removal.' }
        $outer = $lines[0].Substring('uninstall-execution '.Length) | ConvertFrom-Json
        if (-not $outer.succeeded -or $outer.completed[3].stage -cne 'ProcessExplicitComponents' -or
            $outer.completed[4].stage -cne 'VerifyComponentReceipts' -or
            $outer.completed[3].targetId -cne 'batch.frp,mihomo' -or $outer.completed[4].targetId -cne 'batch.frp,mihomo' -or
            $outer.completed[5].stage -cne 'RemovePrograms') { throw 'Missing component batch.' }
        $inner = [IO.File]::ReadAllText($external) | ConvertFrom-Json
        if (-not $inner.Succeeded -or $inner.OperationId -ceq $previous -or $inner.Execution.planId -cne $inner.OperationId -or
            -not $inner.Execution.succeeded -or $inner.Execution.completed.Count -ne 7 -or
            ($inner.Components.Component -join ',') -cne 'frp,mihomo' -or $inner.Components.Succeeded -contains $false) {
            throw 'Missing component evidence.'
        }
        $previous = $inner.OperationId
        Write-Output "PASS $Mode staged batch $($outer.planId) verified FRP and Mihomo receipts purge=$purge"
        if (-not $purge) {
            if ((Get-FileHash -LiteralPath $external).Hash -cne
                (Get-FileHash -LiteralPath (Join-Path $data 'server\deployment\component-cleanup.json')).Hash) {
                throw 'Archived receipt changed.'
            }
            Install-Candidate
            $current = Read-Identity
            for ($i=0; $i -lt $original.Count; $i++) {
                if ($original[$i] -cne $current[$i]) { throw 'Identity changed.' }
            }
            Write-Output "PASS $Mode preserved identity after reinstall"
        }
    }
    Remove-Item -LiteralPath $external
    if (-not $existingAudit) { [IO.Directory]::Delete($receiptRoot, $false) }
    Remove-Item -LiteralPath $outside
    Write-Output "PASS $Mode staged component uninstall and cleanup"
    return
}
if ($ExerciseSqlitePurgeOnly) {
    [IO.File]::WriteAllText($marker,'retained')
    Assert-FirewallResponsibilityRetention
    Assert-TailscalePurgeRefusal
    Assert-LatePurgeRefusal sqlite
    & $uninstall @options -ExpectedInstallationId $original[0] -RemoveData -ConfirmRemoveData
    Assert-Removed
    if (Test-Path -LiteralPath $data) { throw 'SQLite recovery purge incomplete.' }
    Remove-Item -LiteralPath $outside
    Write-Output "PASS $Mode SQLite recovery and cleanup"
    return
}
if ($ExerciseGuardianHandoff) {
    Test-LiveGuardianHandoff
    $current = Read-Record
    if (!$current.installed -or $current.installationId -eq $original[0]) { throw 'Expected a fresh installation.' }
    & $uninstall @options -ExpectedInstallationId $current.installationId -RemoveData -ConfirmRemoveData
    Assert-Removed
    if (Test-Path -LiteralPath $data) { throw 'Handoff cleanup incomplete.' }
    Remove-Item -LiteralPath $outside
    Write-Output "PASS Windows live Guardian handoff cleanup $($current.installationId)"
    return
}
if ($ExerciseGuardianPending) { Assert-GuardianPendingRefusal }
if ($GuardianTreeSha256) {
    $archive = Join-Path $PSScriptRoot 'fixture.zip'
    $treeDir = Join-Path $env:ProgramFiles ('RelaxKonOS-GuardianTree-' + [guid]::NewGuid().ToString('N'))
    $tree = Join-Path $treeDir 'RelaxKonOS.ModuleHost.Windows.Tests.exe'
    if ((Get-FileHash -LiteralPath $archive).Hash -ne $GuardianTreeSha256 -or (Test-Path -LiteralPath $treeDir)) {
        throw 'Expected a verified test fixture and an empty staging path.'
    }
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $treeDir)
    Assert-GuardianOfflineRetirement $tree
    if ((Resolve-Path -LiteralPath $treeDir).ProviderPath -ne $treeDir -or
        (Get-Item -LiteralPath $treeDir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint -or
        (Get-ChildItem -LiteralPath $treeDir -Recurse -Force -Attributes ReparsePoint)) { throw 'Unsafe tree fixture.' }
    Remove-Item -LiteralPath $treeDir -Recurse -Force
}
if ($GuardianTreeSha256 -or $ExerciseGuardianPending) {
    Assert-GuardianWorkloadRestart
    & $uninstall @options -ExpectedInstallationId $original[0] -RemoveData -ConfirmRemoveData
    Assert-Removed
    if (Test-Path -LiteralPath $data) { throw 'Guardian recovery purge incomplete.' }
    Remove-Item -LiteralPath $outside
    Write-Output "PASS Guardian system recovery and cleanup $($original[0])"
    return
}
if (-not $personal) { Assert-GuardianRestart; Assert-ProxyPurgeBlockers }
[IO.File]::WriteAllText($marker,'retained')
Assert-Blocked @{RemoveData=$true} '*ConfirmRemoveData*'
$moduleMarker = Join-Path $data 'server\module-management\package-startup.json'
if (Test-Path -LiteralPath $moduleMarker) { throw 'Unexpected module startup marker.' }
New-Item -ItemType File -Path $moduleMarker -Value 'fixture' -ErrorAction Stop | Out-Null
try {
    Assert-Blocked @{RemoveComponents='mihomo'} '*Module recovery, unreadable state*'
    Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} 'purge-blocked unresolved=platform.modules. Data was preserved.'
    if ([IO.File]::ReadAllText($moduleMarker) -ne 'fixture') { throw 'Module startup marker was consumed.' }
} finally { Remove-Item -LiteralPath $moduleMarker }
if (-not $personal) {
    $shareId = [guid]::NewGuid().ToString('N')
    Invoke-RetainedRowFixture seed -ShareOwnership
    try {
        Assert-Blocked @{RemoveComponents='smb'} 'deployment.smb_references_unknown'
        Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true;RemoveComponents='frp,smb'} 'deployment.smb_references_unknown'
        Invoke-RetainedRowFixture check -ShareOwnership
        Write-Output 'PASS nonempty SMB ownership blocked retain and combined purge before service stop'
    } finally { Invoke-RetainedRowFixture release -ShareOwnership }
}
if (-not $personal) { Assert-Blocked @{KeepGuardian=$true;RemoveComponents='mihomo'} '*Cannot keep Guardian*' }
$journal = Join-Path $data 'server\deployment\pending-transaction.json'
if (Test-Path -LiteralPath $journal) { throw 'Unexpected transaction.' }
New-Item -ItemType Directory -Path (Split-Path -Parent $journal) -Force | Out-Null
New-Item -ItemType File -Path $journal -Value '{}' | Out-Null
Assert-Blocked @{RemoveComponents='mihomo'} '*unresolved component transaction*'
Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} '*unresolved transaction*'
Remove-Item -LiteralPath $journal
foreach ($relative in @('databases','server\databases')) {
    $nested = Join-Path $data $relative
    New-Item -ItemType Directory -Path $nested -ErrorAction Stop | Out-Null
    try {
        Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} '*retained database storage*'
    } finally { [IO.Directory]::Delete($nested, $false) }
}
if (-not $personal) {
    # A disabled service pointing at a nonexistent fixture binary cannot launch anything.
    $fixture = 'RelaxKonOSComponent-SingBox-' + [guid]::NewGuid().ToString('N').Substring(0,12).ToUpperInvariant()
    $fixturePath = Join-Path $PSScriptRoot ($fixture + '.exe')
    if (Test-Path -LiteralPath $fixturePath) { throw 'Unexpected test executable.' }
    New-Service -Name $fixture -BinaryPathName ('"' + $fixturePath + '"') -StartupType Disabled -ErrorAction Stop | Out-Null
    try {
        Assert-Blocked @{} '*sing-box service registration*'
        Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} '*sing-box service registration*'
    } finally {
        & sc.exe delete $fixture | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Cannot remove the disabled registration fixture.' }
    }
    Write-Output 'PASS disabled sing-box registration blocked retain and purge before stop'
}
Write-Output "PASS $Mode health, ownership and pre-stop blockers"
if ($ExerciseBusinessDataRetention) {
    $bookmarkId = [guid]::NewGuid().ToString('D')
    $fixtureUser = [guid]::NewGuid().ToString('D')
    Invoke-RetainedRowFixture seed
    Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} 'purge-blocked retained=browser.bookmarks. Data was preserved.'
    Invoke-RetainedRowFixture check
    $subscriptionId = [guid]::NewGuid().ToString('D')
    Invoke-RetainedRowFixture seed -Subscription
    Write-Output "PASS $Mode synthetic bookmark blocked purge before shutdown"
}
& $uninstall @options -ExpectedInstallationId $original[0]
Assert-Removed
if ((Read-Record).installed -ne $false -or [IO.File]::ReadAllText($marker) -ne 'retained') { throw 'Retained state missing.' }
$kept = [IO.File]::ReadAllText((Join-Path $data 'deployment\appsettings.host.json')) | ConvertFrom-Json
if ($kept.PrivilegedHelper -or $kept.GuardianAgent -or $kept.Kestrel) { throw 'Runtime capabilities were retained.' }
Install-Candidate
$again = Read-Identity
for ($i=0; $i -lt $original.Count; $i++) { if ($original[$i] -cne $again[$i]) { throw "Retained identity mismatch at $i." } }
if ([IO.File]::ReadAllText($marker) -ne 'retained') { throw 'Data lost on reinstall.' }
Write-Output "PASS $Mode retained reinstall, stable installation ID, JWT and audit identity"
if ($ExerciseBusinessDataRetention) {
    Invoke-RetainedRowFixture check
    Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} 'purge-blocked retained=browser.bookmarks retained=proxy.subscriptions. Data was preserved.'
    Invoke-RetainedRowFixture release
    Invoke-RetainedRowFixture check -Subscription
    Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} 'purge-blocked retained=proxy.subscriptions. Data was preserved.'
    Invoke-RetainedRowFixture release -Subscription
    Write-Output "PASS $Mode settled subscription retained across reinstall and blocked purge without bookmarks"
    $profileId = [guid]::NewGuid().ToString('D')
    Invoke-RetainedRowFixture seed -ProxyProfile
    Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} 'purge-blocked retained=proxy.profiles. Data was preserved.'
    Invoke-RetainedRowFixture release -ProxyProfile
    $proxyState = Join-Path $data 'Proxy\state'
    foreach ($part in @((Join-Path $data 'Proxy'),$proxyState)) {
        if (-not (Test-Path -LiteralPath $part)) { New-Item -ItemType Directory -Path $part | Out-Null }
        if ((Get-Item -LiteralPath $part).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe proxy directory.' }
    }
    $operation = @{OperationId=$profileId; Kind='proxy_server.runtime.action.start'; State=1
        Stage='running'; ProblemCode=''; StartedAt=$null; CompletedAt=$null}
    $running = ConvertTo-Json -InputObject @(@{IdempotencyKey=$profileId; Operation=$operation}) -Depth 4 -Compress
    foreach ($name in @('proxy-operations.json','proxy-tun-recovery.json.new','mihomo-publication.protected')) {
        $path = Join-Path $proxyState $name
        $content = if ($name -eq 'proxy-operations.json') { $running } else { $profileId }
        New-Item -ItemType File -Path $path -Value $content -ErrorAction Stop | Out-Null
        Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} 'purge-blocked *=proxy.*. Data was preserved.'
        if ([IO.File]::ReadAllText($path) -cne $content) { throw 'Proxy fixture changed.' }
        [IO.File]::Delete($path)
    }
    Write-Output "PASS $Mode proxy profile, running operation, TUN staging and publication independently blocked purge before shutdown"
    $tunnelId = [guid]::NewGuid().ToString('D')
    Invoke-RetainedRowFixture seed -Tunnel
    Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} 'purge-blocked retained=tunnels.definitions. Data was preserved.'
    Invoke-RetainedRowFixture release -Tunnel
    $recovery = Join-Path $data 'server\tunnels\recovery'
    if (!(Test-Path -LiteralPath $recovery)) { New-Item -ItemType Directory -Path $recovery -ErrorAction Stop | Out-Null }
    if ((Get-Item -LiteralPath $recovery).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe recovery directory.' }
    $probe = Join-Path $recovery $tunnelId
    New-Item -ItemType File -Path $probe -Value $tunnelId -ErrorAction Stop | Out-Null
    Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} 'purge-blocked retained=tunnels.storage. Data was preserved.'
    if ([IO.File]::ReadAllText($probe) -cne $tunnelId) { throw 'FRPC recovery fixture changed.' }
    [IO.File]::Delete($probe)
    Write-Output "PASS $Mode tunnel credential and FRPC recovery file independently blocked purge before shutdown"
    $directory = Join-Path $data 'server\application-deployments'
    New-Item -ItemType Directory -Path $directory -ErrorAction Stop | Out-Null
    $catalog = Join-Path $directory 'catalog.json'
    [IO.File]::WriteAllText($catalog, $subscriptionId)
    Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} 'purge-blocked retained=application-deployments.state. Data was preserved.'
    if ([IO.File]::ReadAllText($catalog) -cne $subscriptionId) { throw 'Catalog fixture changed.' }
    [IO.File]::Delete($catalog)
    [IO.Directory]::Delete($directory, $false)
    Write-Output "PASS $Mode retained deployment catalog alone blocked purge before shutdown"
    $directory = Join-Path $data 'server\backup-recovery'
    New-Item -ItemType Directory -Path $directory -ErrorAction Stop | Out-Null
    $manifest = Join-Path $directory 'manifests.json'
    [IO.File]::WriteAllText($manifest, $subscriptionId)
    Assert-Blocked @{RemoveData=$true;ConfirmRemoveData=$true} 'purge-blocked retained=application-deployments.state. Data was preserved.'
    if ([IO.File]::ReadAllText($manifest) -cne $subscriptionId) { throw 'Backup fixture changed.' }
    [IO.File]::Delete($manifest)
    [IO.Directory]::Delete($directory, $false)
    Write-Output "PASS $Mode retained backup manifest alone blocked purge before shutdown"
    Write-Output "PASS $Mode bookmark survived program removal and reinstall, removed only the verified fixture"
}
if ($ExerciseLatePurgeRefusal) {
    Assert-LatePurgeRefusal operation
    Assert-LatePurgeRefusal directory
    Assert-LatePurgeRefusal content
    Assert-FirewallResponsibilityRetention
    Assert-TailscalePurgeRefusal
    Assert-LatePurgeRefusal sqlite
}
if ($ExerciseCleanupRetry) { Assert-CleanupRetry }
else { & $uninstall @options -ExpectedInstallationId $original[0] -RemoveData -ConfirmRemoveData }
Assert-Removed
if (Test-Path -LiteralPath $data) { throw 'Explicit purge incomplete.' }
Install-Candidate
$fresh = Read-Identity
for ($i=0; $i -lt $original.Count; $i++) { if ($original[$i] -ceq $fresh[$i]) { throw "Fresh identity was reused at $i." } }
if (Test-Path -LiteralPath $marker) { throw 'Old data reappeared.' }
if (-not $personal) {
    Test-LiveGuardianHandoff
    $fresh = Read-Identity
}
& $uninstall @options -ExpectedInstallationId $fresh[0] -RemoveData -ConfirmRemoveData
Assert-Removed
if (Test-Path -LiteralPath $data) { throw 'Final purge incomplete.' }
Remove-Item -LiteralPath $outside
Write-Output "PASS $Mode fresh installation, distinct keys, independent data preserved, test installation removed"
