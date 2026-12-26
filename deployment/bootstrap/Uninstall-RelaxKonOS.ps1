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

# The install-state file is the only authority for what this engine may remove. It must record this
# exact install root and, when the caller supplied one, the same managed installation id.
$state = $null
if (Test-Path -LiteralPath $statePath -PathType Leaf) {
    try { $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json } catch { $state = $null }
    if ($state) {
        $recordedRoot = [string]$state.installRoot
        if ([string]::IsNullOrWhiteSpace($recordedRoot) -or [IO.Path]::GetFullPath($recordedRoot) -ne $InstallRoot) {
            throw "$($Text.foreign) $DataRoot"
        }
        if ($ExpectedInstallationId) {
            if ([string]$state.installationId -ne $ExpectedInstallationId) { throw $Text.idMismatch }
        }
    }
}
if (-not $state -or $state.schemaVersion -ne 1 -or $state.installed -ne $true -or
    $state.mode -ne $Mode -or $state.installationId -cnotmatch '^rki-[0-9a-f]{32}$' -or
    $state.version -notmatch '^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$' -or
    -not $state.dataRoot -or [IO.Path]::GetFullPath([string]$state.dataRoot) -ne $DataRoot) {
    throw 'Refusing to remove an installation without a matching active record.'
}
$activePayload = Join-Path $InstallRoot ('versions\' + $state.version)
if (-not (Test-Path -LiteralPath (Join-Path $activePayload 'server\RelaxKonOS.Server.exe') -PathType Leaf)) {
    throw 'Active Server payload cannot be verified.'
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

function Remove-PlatformEntry([string] $Path, [string] $Parent) {
    $full = [IO.Path]::GetFullPath($Path)
    if ([IO.Path]::GetDirectoryName($full) -ne $Parent) { throw 'Unexpected platform child.' }
    $attributes = [IO.File]::GetAttributes($full)
    if ($attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected platform link.' }
    if ($attributes -band [IO.FileAttributes]::Directory) {
        foreach ($entry in [IO.Directory]::GetFileSystemEntries($full)) { Remove-PlatformEntry $entry $full }
        [IO.Directory]::Delete($full, $false)
    } else {
        if ($attributes -band [IO.FileAttributes]::ReadOnly) {
            [IO.File]::SetAttributes($full, ($attributes -band (-bnot [IO.FileAttributes]::ReadOnly)))
        }
        [IO.File]::Delete($full)
    }
}
function Remove-PlatformChildren([string] $Root, [string] $Keep) {
    $exact = [IO.Path]::GetFullPath($Root).TrimEnd('\')
    if ($exact -notin @($InstallRoot.TrimEnd('\'),$DataRoot.TrimEnd('\')) -or $exact.Length -lt 4 -or
        [IO.File]::GetAttributes($exact) -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe platform root.' }
    foreach ($child in [IO.Directory]::GetFileSystemEntries($exact)) {
        $path = [IO.Path]::GetFullPath($child)
        if ([IO.Path]::GetDirectoryName($path) -ne $exact) { throw 'Unexpected platform child.' }
        if ([IO.Path]::GetFileName($path) -eq $Keep) { continue }
        Remove-PlatformEntry $path $exact
    }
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
    if ($hash -cne 'A7FAB57D5036D621E0DBE256859BE4DE8C96C425E576D5886E28F30869C9D5A6') { throw 'Guardian verifier mismatch.' }
    . ([scriptblock]::Create($verification))
    $listen = [Uri]$state.listenUrl
    $healthUrl = $listen.Scheme + '://127.0.0.1:' + $listen.Port + '/healthz'
    $retainedAgent = Get-GuardianHandoff $InstallRoot $DataRoot $state.version $healthUrl -CheckHost
}
if ($Mode -eq 'windowsSystem') {
    $ownedServices = @{
        RelaxKonOSCertificateRenewal = 'server\RelaxKonOS.Server.exe'
        RelaxKonOSSubscriptionRefresh = 'server\RelaxKonOS.Server.exe'
        RelaxKonOSProxyExpiry = 'server\RelaxKonOS.Server.exe'
        RelaxKonOSServer = 'server\RelaxKonOS.Server.exe'
        RelaxKonOSGuardian = $null
        RelaxKonOSPrivilegedHelper = 'privileged-helper\RelaxKonOS.PrivilegedHelper.exe'
    }
    foreach ($name in $ownedServices.Keys) {
        $service = Get-CimInstance Win32_Service -Filter "Name='$name'" -ErrorAction Stop
        if (-not $service) { continue }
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
        if ($name -eq 'RelaxKonOSProxyExpiry' -and $service.PathName -ne ('"' + $binary + '" proxy-expiry-worker')) {
            throw 'Proxy expiry service arguments do not match the installed worker.'
        }
    }
    Assert-GuardianTasks
}
$selectedComponents = @($RemoveComponents -split ',' | Where-Object { $_ })
if (($selectedComponents -join ',') -ne $RemoveComponents -or
    $selectedComponents.Count -ne @($selectedComponents | Select-Object -Unique).Count -or
    @($selectedComponents | Where-Object { $_ -notin @('smb','nginx','frp','mihomo') }).Count) { throw 'Invalid component selection.' }
$RemoveComponents = (@('smb','nginx','frp','mihomo') | Where-Object { $_ -in $selectedComponents }) -join ','
if ($RemoveData -and -not $ConfirmRemoveData) { throw $Text.dataConfirm }
# System SMB cleanup requires a complete ownership and physical reference provider.
# Personal installations skip this component and cannot act on system shares.
if ($Mode -eq 'windowsSystem' -and 'smb' -in $selectedComponents) {
    throw 'deployment.smb_references_unknown'
}
if ($RemoveData -and (Test-Path -LiteralPath $DataRoot) -and -not $state) {
    throw "Refusing to remove data without an install-state.json file: $DataRoot"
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
function New-RetainedHostIdentity($Settings, [string] $InstallMode) {
    $identity = @{ Jwt = @{ Secret = $Settings.Jwt.Secret }
        Observability = @{ InstanceId = $Settings.Observability.InstanceId; AuditHmacKey = $Settings.Observability.AuditHmacKey } }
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

function Assert-PurgeSafety {
    if (-not $RemoveData) { return }
    Assert-PurgePaths
    $server = Join-Path $activePayload 'server\RelaxKonOS.Server.exe'
    $result = & $server 'check-data-purge' (Join-Path $DataRoot 'server')
    if ($LASTEXITCODE -ne 0 -or @($result).Count -ne 1 -or "$result" -cne 'purge-check-ok') {
        throw 'Pending operations or unreadable host database. Data was preserved.'
    }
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
        if ($LASTEXITCODE -ne 0 -or @($result).Count -ne 1 -or "$result" -cne 'component-check-ok') {
            throw 'Module recovery, unreadable state or retained runtime files prevent component cleanup.'
        }
    } finally {
        $env:DOTNET_ENVIRONMENT = $originalDotnetEnvironment
        $env:ASPNETCORE_ENVIRONMENT = $originalAspnetEnvironment
    }
}
if ($RemoveComponents) { Assert-ComponentState }
if ($RemoveData) { Assert-PurgeSafety }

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
    $receipt = Join-Path $DataRoot 'server\deployment\component-cleanup.json'
    if (-not (Test-Path -LiteralPath $receipt -PathType Leaf)) { throw 'Managed component cleanup produced no receipt; data was preserved.' }
    $confirmation = @($maintenanceOutput | Where-Object { $_ -cmatch '^cleanup-ok ' })
    $file = Get-Item -LiteralPath $receipt -Force
    if ($file.Length -gt 65536 -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe cleanup receipt.' }
    $content = [IO.File]::ReadAllBytes($receipt)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $digest = [BitConverter]::ToString($sha.ComputeHash($content)).Replace('-', '') } finally { $sha.Dispose() }
    if ($confirmation.Count -ne 1 -or $confirmation[0] -cne "cleanup-ok $digest") {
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
    try { $stream.Write($content, 0, $content.Length); $stream.Flush($true) } finally { $stream.Dispose() }
    if ([IO.File]::Exists($destination)) { [IO.File]::Replace($temporary, $destination, [System.Management.Automation.Language.NullString]::Value) }
    else { [IO.File]::Move($temporary, $destination) }
}
if ($RemoveComponents -and $Mode -eq 'windowsSystem') {
    if (-not ($NonInteractive -or $PSCmdlet.ShouldProcess($DataRoot, 'Clean up managed components before removing data'))) { return }
    foreach ($name in @('RelaxKonOSCertificateRenewal', 'RelaxKonOSSubscriptionRefresh', 'RelaxKonOSGuardian', 'RelaxKonOSServer')) {
        if (Get-Service -Name $name -ErrorAction SilentlyContinue) { Stop-Service -Name $name -Force -ErrorAction Stop }
    }
    Assert-ProxyServerIndependent
    Assert-PurgeSafety
    Invoke-ManagedComponentCleanup
    Assert-PurgeSafety
}
if ($Mode -eq 'windowsUser') {
    if (Test-Administrator) { throw 'Personal uninstall must run without elevation.' }
    $prefix = [IO.Path]::GetFullPath($env:LOCALAPPDATA).TrimEnd('\') + '\RelaxKonOS-Personal\'
    foreach ($root in @($InstallRoot, $DataRoot)) { if (-not [IO.Path]::GetFullPath($root).StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe personal root.' } }
    if (-not $state -or $state.mode -ne 'windowsUser') { throw 'No recognized personal installation.' }
    . (Join-Path $InstallRoot 'deployment\windows\RelaxKonOSPersonalRuntime.ps1')
    . (Join-Path $InstallRoot 'deployment\windows\RelaxKonOSPersonalPrivileges.ps1')
    Stop-PersonalServer $InstallRoot $DataRoot
    Assert-PurgeSafety
    if ($RemoveComponents) { Invoke-ManagedComponentCleanup; Assert-PurgeSafety }
    Set-PersonalPrivileges $InstallRoot $DataRoot ([string]$state.version) -Action 'uninstall'
    Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'RelaxKonOSPersonal' -ErrorAction SilentlyContinue
}
if ($KeepGuardian) {
    if (-not ($NonInteractive -or $PSCmdlet.ShouldProcess($InstallRoot, 'Detach Guardian and remove the platform'))) { return }
    $NonInteractive = $true
    $guardianDirectory = Join-Path $DataRoot 'guardian'
    if (Get-Service -Name RelaxKonOSSubscriptionRefresh -ErrorAction SilentlyContinue) {
        Stop-Service -Name RelaxKonOSSubscriptionRefresh -Force -ErrorAction Stop
    }
    if (Get-Service -Name RelaxKonOSCertificateRenewal -ErrorAction SilentlyContinue) {
        Stop-Service -Name RelaxKonOSCertificateRenewal -Force -ErrorAction Stop
    }
    Disable-GuardianServerMonitor $guardianDirectory
    if (Get-Service -Name RelaxKonOSServer -ErrorAction SilentlyContinue) {
        Stop-Service -Name RelaxKonOSServer -Force -ErrorAction Stop
    }
    Assert-GuardianTasks
    Assert-PurgeSafety
    $confirmed = Get-GuardianHandoff $InstallRoot $DataRoot $state.version $healthUrl -CheckHost
    if ($confirmed.ProcessId -ne $retainedAgent.ProcessId -or $confirmed.ConfigHash -cne $retainedAgent.ConfigHash) {
        throw 'Guardian changed before detach.'
    }
    $marker = Join-Path $guardianDirectory 'handoff.json'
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
$serviceNames = if ($Mode -eq 'windowsUser') { @() } elseif ($KeepGuardian) { @('RelaxKonOSCertificateRenewal', 'RelaxKonOSSubscriptionRefresh', 'RelaxKonOSServer', 'RelaxKonOSProxyExpiry', 'RelaxKonOSPrivilegedHelper') } else { @('RelaxKonOSCertificateRenewal', 'RelaxKonOSSubscriptionRefresh', 'RelaxKonOSGuardian', 'RelaxKonOSServer', 'RelaxKonOSProxyExpiry', 'RelaxKonOSPrivilegedHelper') }
foreach ($serviceName in $serviceNames) {
    $service = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
    if (-not $service) { continue }
    if ($NonInteractive -or $PSCmdlet.ShouldProcess($serviceName, 'Stop and delete service')) {
        Stop-Service -Name $serviceName -Force -ErrorAction Stop
        $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
        $service.Dispose()
        Assert-ProxyServerIndependent
        Assert-PurgeSafety
        & sc.exe delete $serviceName | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Service removal failed: $serviceName" }
    }
}

# Only a recognised RelaxKonOS installation may be removed. The versioned payload directory or the
# current junction is the ownership marker, so an arbitrary directory at this path is preserved.
$versionsRoot = Join-Path $InstallRoot 'versions'
$currentLink = Join-Path $InstallRoot 'current'
$ownedFiles = @(
    'server\RelaxKonOS.Server.exe',
    'guardian\RelaxKonOS.Guardian.Agent.exe',
    'privileged-helper\RelaxKonOS.PrivilegedHelper.exe'
)
$hasOwnedPayload = (Test-Path -LiteralPath $versionsRoot -PathType Container) -or (Test-Path -LiteralPath $currentLink) -or
    [bool]($ownedFiles | Where-Object { Test-Path -LiteralPath (Join-Path $InstallRoot $_) -PathType Leaf })
if ($hasOwnedPayload -and ($NonInteractive -or $PSCmdlet.ShouldProcess($InstallRoot, 'Remove RelaxKonOS program files'))) {
    Assert-PurgeSafety
    if (-not $RemoveData) {
        $hostConfigurations = @(
            (Join-Path $activePayload 'server\appsettings.host.json'),
            (Join-Path $InstallRoot 'current\server\appsettings.host.json'),
            (Join-Path $InstallRoot 'runtime\server\appsettings.host.json'),
            (Join-Path $InstallRoot 'server\appsettings.host.json')
        )
        $hostConfiguration = $hostConfigurations | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
        if ($hostConfiguration) {
            $retainedDeployment = Join-Path $DataRoot 'deployment'
            New-Item -ItemType Directory -Path $retainedDeployment -Force | Out-Null
            if ($Mode -eq 'windowsUser') {
                $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
                & icacls $retainedDeployment /inheritance:r /grant:r ("*$sid" + ':(OI)(CI)F') '*S-1-5-18:(OI)(CI)F' | Out-Null
            } else {
                & icacls $retainedDeployment /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
            }
            if ($LASTEXITCODE -ne 0) { throw 'Could not protect retained deployment settings.' }
            $settings = [IO.File]::ReadAllText($hostConfiguration) | ConvertFrom-Json
            $identity = New-RetainedHostIdentity $settings $Mode
            [IO.File]::WriteAllText((Join-Path $retainedDeployment 'appsettings.host.json'), ($identity | ConvertTo-Json -Depth 4), [Text.UTF8Encoding]::new($false))
        }
    }
    # Detach persistent data junctions before deleting payloads on any PowerShell version.
    $payloadRoots = @($InstallRoot, (Join-Path $InstallRoot 'runtime'), (Join-Path $InstallRoot 'current'))
    if (Test-Path -LiteralPath $versionsRoot -PathType Container) {
        $payloadRoots += @(Get-ChildItem -LiteralPath $versionsRoot -Directory -Force | ForEach-Object { $_.FullName })
    }
    foreach ($payloadRoot in $payloadRoots) {
        $dataLink = Join-Path $payloadRoot 'server\data'
        if (-not (Test-Path -LiteralPath $dataLink)) { continue }
        $link = Get-Item -LiteralPath $dataLink -Force
        if (($link.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) { continue }
        $expectedTarget = [IO.Path]::GetFullPath((Join-Path $DataRoot 'server')).TrimEnd('\')
        if ([IO.Path]::GetFullPath([string]$link.Target).TrimEnd('\') -ne $expectedTarget) {
            throw 'Refusing to remove a payload with a foreign Server data junction.'
        }
        [IO.Directory]::Delete($dataLink, $false)
    }
    if ($KeepGuardian) {
        $confirmed = Get-GuardianHandoff $InstallRoot $DataRoot $state.version $healthUrl -Reattach -CheckHost
        if ($confirmed.ProcessId -ne $retainedAgent.ProcessId) { throw 'Guardian changed before platform removal.' }
        if (Test-Path -LiteralPath $currentLink) {
            $current = Get-Item -LiteralPath $currentLink -Force
            if (-not ($current.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                [IO.Path]::GetFullPath([string]$current.Target).TrimEnd('\') -ne $activePayload.TrimEnd('\')) {
                throw 'Foreign current release junction.'
            }
            [IO.Directory]::Delete($currentLink, $false)
        }
        Remove-PlatformChildren $InstallRoot 'guardian-service'
    } else { Remove-Item -LiteralPath $InstallRoot -Recurse -Force }
}
elseif (Test-Path -LiteralPath $InstallRoot) {
    Write-Warning "$($Text.unrecognized)$InstallRoot"
}

if ($RemoveData -and (Test-Path -LiteralPath $DataRoot)) {
    if ($NonInteractive -or $PSCmdlet.ShouldProcess($DataRoot, 'Remove RelaxKonOS data')) {
        Assert-PurgePaths
        if ($KeepGuardian) { Remove-PlatformChildren $DataRoot 'guardian' }
        else { Remove-Item -LiteralPath $DataRoot -Recurse -Force }
        Write-Host $Text.dataRemoved -ForegroundColor Green
    }
}
elseif (-not $RemoveData) {
    # Retained data must no longer look like an active managed installation, so a reinstall is
    # recognised as a fresh install and the installation id can be reused.
    if ($state) {
        $retained = [ordered]@{
            schemaVersion   = 1
            installed       = $false
            mode            = if ($state.mode) { [string]$state.mode } else { 'windowsSystem' }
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
            guardianEnabled = if ($null -ne $state.guardianEnabled) { [bool]$state.guardianEnabled } else { $Mode -ne 'windowsUser' }
            autoStart       = if ($null -ne $state.autoStart) { [bool]$state.autoStart } else { $true }
        }
        $temporary = "$statePath.new"
        [IO.File]::WriteAllText($temporary, ($retained | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))
        Move-Item -LiteralPath $temporary -Destination $statePath -Force
        if ($Mode -eq 'windowsUser') {
            $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
            & icacls $statePath /inheritance:r /grant:r ("*$sid" + ':F') '*S-1-5-18:F' | Out-Null
        } else { & icacls $statePath /inheritance:r /grant:r 'SYSTEM:F' 'Administrators:F' | Out-Null }
    }
    Write-Host $Text.dataKept -ForegroundColor Yellow
}

if ($KeepGuardian) {
    $service = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSGuardian'" -ErrorAction Stop
    if ($service.State -ne 'Running' -or $service.ProcessId -ne $retainedAgent.ProcessId -or
        -not [IO.File]::Exists($marker)) { throw 'Independent Guardian continuity check failed.' }
    Write-Host 'Independent Guardian and its state were retained.'
}
Write-Host $Text.removed -ForegroundColor Green
} finally { $deploymentLease.Dispose() }
