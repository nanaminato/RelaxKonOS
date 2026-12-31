#requires -Version 7.4
#requires -RunAsAdministrator
# Use only on a disposable Windows system install with no ordinary shares.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^rki-[0-9a-f]{32}$')][string]$ExpectedInstallationId,
    [switch]$ExerciseMissingDocker,
    [switch]$ExerciseFirewallObservation,
    [switch]$ExerciseFirewallHandoff,
    [switch]$ExpectFirewallCoreRestart,
    [switch]$ExerciseIdentityRestart,
    [switch]$ExerciseInstallationHandoff,
    [switch]$ConfirmDatabasePurgeAndReinstall,
    [string]$PostgreSqlArchive,
    [string]$MySqlArchive,
    [switch]$ExerciseManagement,
    [switch]$ExerciseFrpcAccess,
    [switch]$ExerciseBookmarkRemoval,
    [switch]$RestartAfterBookmarkRemoval,
    [switch]$ReceiveBookmarkTransfer,
    [switch]$ReceiveSubscriptionTransfer,
    [string]$NativeNginxArchive,
    [switch]$ExerciseNativeNginxWrites,
    [switch]$ExerciseNativeNginxIPv6,
    [switch]$ExerciseNativeNginxPrivateStopped,
    [string]$NativeNginxPrivateAddress,
    [switch]$VerifyNativeNginxPeer,
    [switch]$ExerciseNativeNginxTls,
    [switch]$ExerciseNativeNginxWorkers,
    [switch]$ExerciseNativeNginxCapacity,
    [switch]$ExerciseNativeNginxRecovery,
    [switch]$ExerciseNativeNginxPidReuse,
    [switch]$ExerciseNativeNginxMasterReuse,
    [switch]$ConfirmNativePurgeAndReinstall,
    [switch]$PurgeWithLiveNginx,
    [switch]$ConfirmPurgeAndReinstall,
    [string]$BundlePath,
    [switch]$ConfirmMachineChanges
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$record = Get-Content -Raw -LiteralPath "$env:ProgramData\RelaxKonOS\install-state.json" | ConvertFrom-Json
if ($ExpectFirewallCoreRestart -and !$ExerciseFirewallHandoff) { throw 'Expected direct handoff fixture.' }
if ($ExerciseFirewallHandoff -and (![Console]::IsInputRedirected -or ![Console]::IsOutputRedirected -or
    ($PSBoundParameters.Keys | Where-Object {
        $_ -notin 'ExpectedInstallationId','ConfirmMachineChanges','ExerciseFirewallHandoff','ExpectFirewallCoreRestart'
    }))) { throw 'Use the dedicated SSH handoff driver.' }
$listenPattern = if ($ExerciseFirewallHandoff) { '^https://0\.0\.0\.0:([0-9]{4,5})$' }
    else { '^http://127\.0\.0\.1:([0-9]{4,5})$' }
if (!$ConfirmMachineChanges -or !$record.installed -or $record.mode -cne 'windowsSystem' -or
    $record.installationId -cne $ExpectedInstallationId -or
    $record.dataRoot -ne "$env:ProgramData\RelaxKonOS" -or
    $record.listenUrl -cnotmatch $listenPattern) {
    throw 'Expected the selected system installation.'
}
$port = [int]$Matches[1]
$headers = @{}
$smb = 'file-services/smb'
$base = "http://127.0.0.1:$Port/api/v1.0"
function Assert-FixtureServer {
    $server = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'"
    $helper = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSPrivilegedHelper'"
    $listeners = @(Get-NetTCPConnection -State Listen -LocalPort $Port)
    $expectedHosts = if ($ExerciseFirewallHandoff) { '0.0.0.0','::' } else { '127.0.0.1','::1' }
    if ($server.State -ne 'Running' -or $helper.State -ne 'Running' -or $helper.StartName -ne 'LocalSystem' -or
        $listeners.Count -eq 0 -or @($listeners | Where-Object {
            $_.LocalAddress -notin $expectedHosts -or $_.OwningProcess -ne $server.ProcessId
        }).Count) {
        throw 'Expected an isolated system installation with the intended listener.'
    }
    return $server.ProcessId
}
$initialPid = Assert-FixtureServer
if ($PurgeWithLiveNginx -and (!$ConfirmNativePurgeAndReinstall -or !$ExerciseNativeNginxRecovery)) {
    throw 'Select the administrator Nginx recovery fixture and explicitly confirm purge and reinstall.'
}
if ($ExerciseNativeNginxRecovery -and (!$ExerciseNativeNginxWrites -or !$ExerciseManagement)) {
    throw 'Use a dedicated administrator edit fixture for Helper restarts.'
}
if ($ExerciseNativeNginxMasterReuse -and $ExerciseNativeNginxPidReuse) { throw 'Choose one PID owner.' }
if (($ExerciseNativeNginxPidReuse -or $ExerciseNativeNginxMasterReuse) -and (!$ExerciseNativeNginxRecovery -or $ConfirmNativePurgeAndReinstall)) {
    throw 'Use PID reuse only in a dedicated recovery run without purge.'
}
if ($ExerciseNativeNginxCapacity -and (!$ExerciseNativeNginxWrites -or !$ExerciseManagement -or
    $ExerciseNativeNginxRecovery -or $ExerciseNativeNginxWorkers -or $ExerciseNativeNginxTls)) {
    throw 'Use the dedicated administrator HTTP edit fixture for worker capacity.'
}
if ($ExerciseNativeNginxWorkers -and (!$ExerciseNativeNginxWrites -or !$ExerciseManagement)) { throw 'Multi-worker testing requires the administrator edit fixture.' }
if ($VerifyNativeNginxPeer -and (!$NativeNginxPrivateAddress -or ![Console]::IsInputRedirected -or ![Console]::IsOutputRedirected)) {
    throw 'Use the dedicated private TLS peer driver.'
}
if ($PSBoundParameters.ContainsKey('NativeNginxPrivateAddress')) {
    if (!$ExerciseNativeNginxWrites -or !$ExerciseManagement -or !$ExerciseNativeNginxTls -or
        $ExerciseNativeNginxPrivateStopped -or $ExerciseNativeNginxIPv6 -or $ExerciseNativeNginxRecovery -or
        $ExerciseNativeNginxCapacity -or $ConfirmNativePurgeAndReinstall) {
        throw 'Use a dedicated private TLS fixture, without interruption or purge.'
    }
    $literal = [Net.IPAddress]::Parse($NativeNginxPrivateAddress)
    $bytes = $literal.GetAddressBytes()
    $permitted = if ($bytes.Length -eq 4) {
        $bytes[0] -eq 10 -or ($bytes[0] -eq 172 -and $bytes[1] -in 16..31) -or ($bytes[0] -eq 192 -and $bytes[1] -eq 168)
    } else { $bytes[0] -eq 0xfd -and !$VerifyNativeNginxPeer }
    if (!$permitted -or $literal.ToString() -cne $NativeNginxPrivateAddress -or
        @(Get-NetIPAddress -IPAddress $NativeNginxPrivateAddress -AddressState Preferred -ErrorAction Stop).Count -ne 1) {
        throw 'Expected one assigned, canonical private address.'
    }
}
if ($ExerciseNativeNginxPrivateStopped -and (!$ExerciseNativeNginxWrites -or !$ExerciseManagement -or
    $ExerciseNativeNginxRecovery -or $ExerciseNativeNginxCapacity -or $ExerciseNativeNginxMasterReuse -or $ExerciseNativeNginxPidReuse)) {
    throw 'Private stopped checks require the administrator edit fixture without interruption or capacity checks.'
}
if ($ExerciseNativeNginxIPv6 -and !$ExerciseNativeNginxWrites) { throw 'IPv6 checks require the native write fixture.' }
if ($ExerciseNativeNginxTls -and !$ExerciseNativeNginxWrites) { throw 'TLS checks require the native write fixture.' }
if ($ExerciseNativeNginxWrites -and (!$NativeNginxArchive -or ($PSBoundParameters.Keys | Where-Object {
    $_ -notin 'ExpectedInstallationId','ConfirmMachineChanges','ExerciseNativeNginxWrites','ExerciseNativeNginxIPv6','ExerciseNativeNginxPrivateStopped','NativeNginxPrivateAddress','VerifyNativeNginxPeer','ExerciseNativeNginxTls','ExerciseNativeNginxWorkers','ExerciseNativeNginxCapacity','ExerciseNativeNginxRecovery','ExerciseNativeNginxPidReuse','ExerciseNativeNginxMasterReuse','PurgeWithLiveNginx','NativeNginxArchive','ExerciseManagement','ConfirmNativePurgeAndReinstall','BundlePath'
}))) { throw 'Use a separate system Nginx edit fixture.' }
if ($ExerciseFirewallObservation -and ($PSBoundParameters.Keys | Where-Object {
    $_ -notin 'ExpectedInstallationId','ConfirmMachineChanges','ExerciseFirewallObservation'
})) { throw 'Use an independent firewall observation fixture.' }
if ($ExerciseInstallationHandoff -and ($PSBoundParameters.Keys | Where-Object {
    $_ -notin 'ExpectedInstallationId','ConfirmMachineChanges','ExerciseInstallationHandoff'
})) { throw 'Use the dedicated installation handoff mode.' }
if ($ExerciseIdentityRestart -and ($PSBoundParameters.Keys | Where-Object {
    $_ -notin 'ExpectedInstallationId','ConfirmMachineChanges','ExerciseIdentityRestart'
})) { throw 'Use an independent account restart fixture.' }
if (($PostgreSqlArchive -or $MySqlArchive) -and (!$ConfirmDatabasePurgeAndReinstall -or ($MySqlArchive -and $PostgreSqlArchive))) {
    throw 'Use one database archive per isolated purge and reinstall scenario.'
}
if ($ConfirmDatabasePurgeAndReinstall -and ($ExerciseMissingDocker -or $ExerciseManagement -or $ExerciseFrpcAccess -or
    $ExerciseBookmarkRemoval -or $ReceiveBookmarkTransfer -or $ReceiveSubscriptionTransfer -or $NativeNginxArchive -or
    $ConfirmPurgeAndReinstall -or $ConfirmNativePurgeAndReinstall)) {
    throw 'Use the independent database discovery fixture.'
}
if ($ExerciseMissingDocker -and ($ExerciseManagement -or $ExerciseFrpcAccess -or $ExerciseBookmarkRemoval -or
    $ReceiveBookmarkTransfer -or $ReceiveSubscriptionTransfer -or $NativeNginxArchive -or
    $ConfirmPurgeAndReinstall -or $ConfirmNativePurgeAndReinstall -or
    (Get-Command docker.exe -ErrorAction SilentlyContinue) -or (Get-Service '*docker*' -ErrorAction SilentlyContinue))) {
    throw 'Use the independent missing Engine scenario on a host without Docker.'
}
if ($ReceiveSubscriptionTransfer -and ($ExerciseBookmarkRemoval -or $ExerciseManagement -or $ExerciseFrpcAccess -or
    $NativeNginxArchive -or $ConfirmPurgeAndReinstall -or $ConfirmNativePurgeAndReinstall)) {
    throw 'Use an independent ordinary-account subscription fixture.'
}
if ($RestartAfterBookmarkRemoval -and (!$ExerciseBookmarkRemoval -or $ReceiveBookmarkTransfer)) {
    throw 'Use the isolated bookmark fixture for restart testing.'
}
if ($ReceiveBookmarkTransfer -and !$ExerciseBookmarkRemoval) { throw 'Transfer requires the isolated bookmark fixture.' }
if ($ExerciseBookmarkRemoval -and ($ExerciseManagement -or $ExerciseFrpcAccess -or $NativeNginxArchive -or
    $ConfirmPurgeAndReinstall -or $ConfirmNativePurgeAndReinstall)) { throw 'Use an independent ordinary-account bookmark run.' }
if (!$ExerciseMissingDocker -and !$ExerciseBookmarkRemoval -and !$ReceiveSubscriptionTransfer -and (Get-SmbShare | Where-Object { -not $_.Special })) { throw 'Expected no ordinary shares.' }
if ($ExerciseFrpcAccess -and ($ExerciseManagement -or $NativeNginxArchive -or $ConfirmPurgeAndReinstall -or $ConfirmNativePurgeAndReinstall)) {
    throw 'Use the dedicated FRPC access scenario on an empty host.'
}
if ($ConfirmNativePurgeAndReinstall -and (!$NativeNginxArchive -or $ConfirmPurgeAndReinstall -or
    (($ExerciseManagement -or $ExerciseNativeNginxWrites) -and !$ExerciseNativeNginxRecovery))) {
    throw 'Use an ordinary Nginx inventory or dedicated administrator recovery fixture for purge.'
}
if ($ConfirmPurgeAndReinstall -or $ConfirmNativePurgeAndReinstall -or $ConfirmDatabasePurgeAndReinstall) {
    if (($ConfirmPurgeAndReinstall -and !$ExerciseManagement) -or !$BundlePath -or $record.installRoot -ne "$env:ProgramFiles\RelaxKonOS") {
        throw 'Purge requires the default system roots and matching extracted bundle.'
    }
    $BundlePath = (Get-Item -LiteralPath $BundlePath).FullName
    $installer = Join-Path $BundlePath 'deployment\bootstrap\Install-RelaxKonOS.ps1'
    $uninstaller = Join-Path $BundlePath 'deployment\bootstrap\Uninstall-RelaxKonOS.ps1'
    if (!(Test-Path -LiteralPath $installer -PathType Leaf) -or !(Test-Path -LiteralPath $uninstaller -PathType Leaf)) {
        throw 'Bootstrap scripts missing.'
    }
}

function Invoke-FixtureRequest([string]$Route, $Body = $null, [int]$Expected = 200, [string]$Problem = '', [switch]$Delete, [switch]$Put) {
    $options = @{ Uri="$base/$Route"; Headers=$headers; TimeoutSec=30; NoProxy=$true
        SkipHttpErrorCheck=$true; MaximumRedirection=0 }
    if ($null -ne $Body) {
        $options.Method = if ($Delete) { 'Delete' } elseif ($Put) { 'Put' } else { 'Post' }
        $options.ContentType = 'application/json'
        $options.Body = ConvertTo-Json $Body -Depth 14 -Compress
    }
    $response = Invoke-WebRequest @options
    $json = [Text.Encoding]::UTF8.GetString($response.RawContentStream.ToArray())
    if ($response.StatusCode -ne $Expected) {
        $code = ''
        try { $code = ($json | ConvertFrom-Json).problemCode } catch {}
        if ($code -cnotmatch '^[a-z0-9._-]{1,90}$') { $code = '' }
        throw "Unexpected HTTP status at $($Route.Split('/')[-1]) $($response.StatusCode) expected $Expected $code"
    }
    if ($Problem) {
        $reason = ($json | ConvertFrom-Json).problemCode
        if ($reason -cnotmatch '^[a-z0-9._-]{1,90}$') { throw "Missing denial reason at HTTP $Expected." }
        if ($reason -cne $Problem) { throw "Unexpected denial reason $reason." }
    }
    if ($Expected -eq 200 -and ($Route.StartsWith("$smb/") -or $Route.StartsWith("firewall/") -or $Route.StartsWith("databases/") -or $Route.StartsWith("webservers/native") -or $Route.StartsWith("tunnels/") -or $Route.StartsWith("browser/bookmarks/removal/") -or
        $Route.StartsWith("proxy/profiles/") -and $Route.Contains("/removal/")) -and
        ($response.Headers['Cache-Control'] -join ',') -notmatch 'no-store') { throw 'Missing cache protection.' }
    if ($Expected -in 200,201) { return ConvertFrom-Json -InputObject $json }
}

function Connect-FixtureUser([string]$Device = 'SMB acceptance', [ref]$Scope) {
    $headers.Clear()
    if ($ExerciseMissingDocker) {
        Invoke-FixtureRequest 'docker/resolutions/pending' $null 401
        Invoke-FixtureRequest ('docker/image-builds/operations/'+[guid]::NewGuid().ToString('D')) $null 401
    }
    elseif ($ExerciseFirewallObservation) {
        Invoke-FixtureRequest 'firewall/rules' $null 401
        Invoke-FixtureRequest 'firewall/policy' $null 401
    }
    elseif ($ConfirmDatabasePurgeAndReinstall) { Invoke-FixtureRequest 'databases/mysql/instances' $null 401 }
    elseif ($ReceiveSubscriptionTransfer) { Invoke-FixtureRequest 'proxy/subscriptions' $null 401 }
    elseif ($ExerciseBookmarkRemoval) { Invoke-FixtureRequest 'browser/bookmarks' $null 401 }
    else { Invoke-FixtureRequest "$smb/shares" $null 401 }
    $login = Invoke-FixtureRequest 'auth/login' @{ identifier=$Credential.UserName
        password=$Credential.GetNetworkCredential().Password; clientPlatform='windows'
        deviceName=$Device; clientVersion='1.0.0' }
    if (!$login.tokens.accessToken) { throw 'Login did not issue a token.' }
    if (!$login.executionEligibility.available -or $login.assignedRole -ne 'controller') { throw 'Expected controller with user execution.' }
    if ($Scope) {
        $Scope.Value = @{ SubjectId=[guid]$login.user.id; WorkspaceId=[guid]$login.workspace.id }
    }
    $headers.Authorization = 'Bearer ' + $login.tokens.accessToken
    return $login.tokens.refreshToken
}

function Get-FixtureShare {
    $inventory = Invoke-FixtureRequest "$smb/shares"
    if ($inventory.summary.outcome -ne 'complete' -or $inventory.items.Count -ne 1) { throw 'Incomplete inventory.' }
    $item = $inventory.items[0]
    if ($item.ownership -ne 'recorded' -or !$item.resource.value.managed -or
        $item.resource.value.drifted -or $item.resource.value.name -cne $name -or
        $item.resource.value.path -cne $directory) { throw 'Unexpected managed share evidence.' }
    return $item.resource
}

function Test-StaleCreation($Intent) {
    $review = Invoke-FixtureRequest "$shares/preview" $Intent
    if (!$review.reviewId -or $review.apply.availability -ne 'requiresConfirmation' -or
        (Invoke-FixtureRequest "$shares/preview" $Intent).reviewId -cne $review.reviewId) {
        throw 'Expected stable creation review.'
    }
    if ($directory -cnotmatch '^C:\\RKApi[a-f0-9]{32}$' -or $directory -cne "C:\$name" -or
        (Get-Item -LiteralPath $directory).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
        (Get-ChildItem -LiteralPath $directory -Force)) { throw 'Unexpected creation fixture.' }
    $temporary = New-SmbShare -Name $name -Path $directory -ReadAccess $account.Name -Description 'RK intervening'
    $current = Get-SmbShare -Name $name
    if ($current.Path -cne $directory -or $current.Special -or $current.Description -cne 'RK intervening' -or
        $current.SecurityDescriptor -cne $temporary.SecurityDescriptor) { throw 'Intervening share changed.' }
    Remove-SmbShare -InputObject $current -Force -Confirm:$false
    if (Get-SmbShare | Where-Object Name -eq $name) { throw 'Share removal not observed.' }
    $id = [guid]::NewGuid().ToString('D')
    Invoke-FixtureRequest "$shares/apply" @{operationId=$id;reviewId=$review.reviewId;intent=$Intent} 409
    Invoke-FixtureRequest "$smb/operations/$id" $null 404
    Assert-NoPending
    Write-Output "PASS empty inventory restored after intervening creation, stale creation $id denied before reservation."
}

function Test-ShareReplacement($Original, [switch]$Recreate) {
    $saved = "$directory-original"
    if ($directory -cnotmatch '^C:\\RKApi[a-f0-9]{32}$' -or (Test-Path -LiteralPath $saved) -or
        (Get-Item -LiteralPath $directory).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
        (Get-ChildItem -LiteralPath $directory -Force)) { throw 'Unexpected test directory.' }
    $native = Get-SmbShare -Name $name
    $intent = @{kind='patch';shareRef=$Original.resourceKey;expectedRevision=$Original.revision
        patch=@{description='RK stale'}}
    $review = Invoke-FixtureRequest "$shares/preview" $intent
    if (!$review.reviewId -or $review.apply.availability -ne 'requiresConfirmation') { throw 'Missing initial remark review.' }
    $request = @{operationId=[guid]::NewGuid().ToString('D');reviewId=$review.reviewId;intent=$intent}
    $route = "$shares/$($Original.resourceKey)/permissions"
    $details = Invoke-FixtureRequest $route
    $delta = @{expectedRevision=$Original.revision;permissionRevision=$details.permissionRevision
        changes=@(@{sid=$sid;before='read';after='readWrite'})}
    $permission = Invoke-FixtureRequest "$route/preview" $delta
    if (!$permission.reviewId -or $permission.apply.availability -ne 'requiresConfirmation') { throw 'Missing initial permission review.' }
    $grant = @{operationId=[guid]::NewGuid().ToString('D');reviewId=$permission.reviewId;intent=$delta}
    if ($Recreate) {
        # Preserve the exact directory and share settings. Only the disposable
        # share originally created in this run may be removed.
        if ($native.Name -cne $name -or $native.Special -or $native.Temporary -or $native.Path -cne $directory -or
            $directory -cne "C:\$name" -or $native.Description -cne 'RK managed' -or
            $before -cne (Get-Acl -LiteralPath $directory).Sddl) { throw 'Unexpected share before recreation.' }
        if ($native.CurrentUsers) { throw 'Active fixture connection before recreation.' }
        $dacl = [Security.AccessControl.RawSecurityDescriptor]::new($native.SecurityDescriptor).DiscretionaryAcl
        if ($dacl.Count -ne 1 -or $dacl[0].SecurityIdentifier -ne $account.SID -or
            $dacl[0].AceQualifier -ne 'AccessAllowed' -or $dacl[0].AccessMask -ne 0x00120089) {
            throw 'Unexpected fixture access before recreation.'
        }
        if ((Invoke-FixtureRequest "$shares/preview" $intent).reviewId -cne $review.reviewId -or
            (Invoke-FixtureRequest "$route/preview" $delta).reviewId -cne $permission.reviewId) {
            throw 'Unchanged reviews were not stable.'
        }
        $description = $native.Description
        $security = $native.SecurityDescriptor
        Remove-SmbShare -InputObject $native -Force -Confirm:$false
        if (Get-SmbShare | Where-Object Name -eq $name) { throw 'Fixture still present.' }
        $null = New-SmbShare -Name $name -Path $directory -Description $description -SecurityDescriptor $security
        if ((Get-FixtureShare).revision -cne $Original.revision -or
            (Invoke-FixtureRequest $route).permissionRevision -cne $details.permissionRevision) {
            throw 'Recreated definition or permissions differ.'
        }
        Invoke-FixtureRequest "$shares/apply" $request 409
        Invoke-FixtureRequest "$route/apply" $grant 409
        foreach ($id in $request.operationId,$grant.operationId) { Invoke-FixtureRequest "$smb/operations/$id" $null 404 }
        Assert-NoPending
        $current = Get-SmbShare -Name $name
        if ($current.SecurityDescriptor -cne $security -or $current.Description -cne $description -or
            $current.Path -cne $directory -or $before -cne (Get-Acl -LiteralPath $directory).Sddl -or
            (Assert-FixtureServer) -ne $initialPid) { throw 'Recreated fixture changed.' }
        Write-Output "PASS recreated identical share on original directory, stable revisions, old remark $($request.operationId) and ACL $($grant.operationId) refused without receipts."
        return
    }
    $replacement = $null
    [IO.Directory]::Move($directory, $saved)
    try {
        $missing = Invoke-FixtureRequest $shares
        if ($missing.summary.outcome -ne 'partial' -or $missing.items.Count -ne 1 -or
            $missing.items[0].resource.value.name -cne $name -or $missing.items[0].resource.revision -or
            'directory_identity_unavailable' -notin $missing.summary.sources.issues.code) {
            throw 'Missing directory was hidden or writable.'
        }
        Write-Output 'PASS missing directory retained native row with partial coverage and no revision.'
        $replacement = New-Item -ItemType Directory -Path $directory
        Set-Acl -LiteralPath $directory -AclObject $acl
        if ($before -cne (Get-Acl -LiteralPath $directory).Sddl) { throw 'Replacement ACL differs.' }
        $inventory = Invoke-FixtureRequest $shares
        $row = $inventory.items[0]
        if ($inventory.summary.outcome -ne 'complete' -or $inventory.items.Count -ne 1 -or
            $row.ownership -ne 'recorded' -or !$row.resource.value.drifted -or
            $row.resource.value.name -cne $name -or $row.resource.value.path -cne $directory -or
            !$row.resource.revision -or $row.resource.revision -ceq $Original.revision) { throw 'Directory replacement not detected.' }
        Invoke-FixtureRequest "$shares/apply" $request 409
        Invoke-FixtureRequest "$route/apply" $grant 409
        foreach ($id in $request.operationId,$grant.operationId) { Invoke-FixtureRequest "$smb/operations/$id" $null 404 }
        $fresh = Invoke-FixtureRequest "$shares/preview" @{kind='patch';shareRef=$row.resource.resourceKey
            expectedRevision=$row.resource.revision;patch=$intent.patch}
        if ($fresh.apply.availability -ne 'denied' -or 'reconciliation_required' -notin $fresh.blockers) {
            throw 'Fresh review adopted a different directory.'
        }
        Assert-NoPending
        $current = Get-SmbShare -Name $name
        if ($current.SecurityDescriptor -cne $native.SecurityDescriptor -or $current.Description -cne $native.Description -or
            $current.Path -cne $native.Path -or $before -cne (Get-Acl -LiteralPath $directory).Sddl) { throw 'Stale review affected share.' }
        Write-Output "PASS same path and ACL, different directory, stale remark $($request.operationId) and grant $($grant.operationId) refused, no receipt or adoption."
    } finally {
        if ($replacement) {
            if ($replacement.FullName -cne $directory -or (Get-Item -LiteralPath $directory).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
                throw 'Fixture replacement changed.'
            }
            [IO.Directory]::Delete($directory, $false)
        }
        if ((Get-Item -LiteralPath $saved).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
            (Get-Acl -LiteralPath $saved).Sddl -cne $before) { throw 'Saved fixture changed.' }
        [IO.Directory]::Move($saved, $directory)
    }
    if ((Get-FixtureShare).revision -cne $Original.revision -or (Assert-FixtureServer) -ne $initialPid) {
        throw 'Directory restoration lost the original revision.'
    }
    Write-Output 'PASS original directory restored exact native revision without Core restart.'
}

function Submit-FixtureIntent([string]$Route, $Intent, [string]$Stage) {
    $review = Invoke-FixtureRequest "$Route/preview" $Intent
    if ($review.apply.availability -ne 'requiresConfirmation' -or $review.apply.reasonCode -ne 'host_elevation' -or
        !$review.reviewId -or $review.blockers.Count) { throw 'Review was blocked.' }
    $request = @{operationId=[guid]::NewGuid().ToString('D');reviewId=$review.reviewId;intent=$Intent}
    if (!$ExerciseManagement) {
        Invoke-FixtureRequest "$Route/apply" $request 403 'file-services.smb.elevation_required'
        Invoke-FixtureRequest "$smb/operations/$($request.operationId)" $null 404
        return
    }
    $result = Invoke-FixtureRequest "$Route/apply" $request
    if ($result.operationId -ne $request.operationId -or !$result.nativeCommitted -or $result.stage -ne $Stage -or
        $result.verificationState -ne $Stage -or $result.ledgerState -ne 'recorded' -or $result.auditState -ne 'recorded') {
        $exists = [bool](Get-SmbShare | Where-Object Name -eq $name)
        throw "Native row $exists for $($request.operationId). Unverified write $($result.stage) $($result.verificationState) $($result.ledgerState) $($result.auditState)"
    }
    $again = Invoke-FixtureRequest "$Route/apply" $request
    if ($again.operationId -ne $result.operationId -or $again.stage -ne $result.stage) { throw 'Replay mismatch.' }
    $receipts.Add($result)
    Write-Output "PASS operation $($result.operationId) $($result.stage), recorded ledger and audit, replay matched"
}

function New-CreationIntent {
    $context = Invoke-FixtureRequest "$shares/creation-context" @{ name=$name; path=$directory }
    return @{kind='create';parentRef=$context.parentRef;expectedRevision=$context.expectedRevision
        creation=@{directoryRef=$context.directoryRef;name=$name;description='RK original';readOnly=$true
            enabled=$true;guestAllowed=$false;permissions=@(@{principal=$sid;access='read'})}}
}

function Assert-NoPending {
    if (@(Invoke-FixtureRequest "$smb/operations/pending").Count) { throw "Unexpected pending operation." }
}

function Assert-FixtureAccess([bool]$Writable, [string]$MarkerHash = '') {
    $drive = 'SMB' + [guid]::NewGuid().ToString('N')
    $root = "\\localhost\$name"
    $probe = Join-Path $directory "$drive.bin"
    $remote = "$root\$drive.bin"
    $sample = [Security.Cryptography.RandomNumberGenerator]::GetBytes(64)
    $replacement = [Security.Cryptography.RandomNumberGenerator]::GetBytes(64)
    $localUser = [pscredential]::new("$env:COMPUTERNAME\$($Credential.UserName)", $Credential.Password)
    if (Test-Path -LiteralPath $probe) { throw 'Fixture file already present.' }
    [IO.File]::WriteAllBytes($probe, $sample)
    try {
        $null = New-PSDrive -Name $drive -PSProvider FileSystem -Root $root -Credential $localUser -Scope Local
        try {
            if ((Get-FileHash -LiteralPath $remote).Hash -ne (Get-FileHash -LiteralPath $probe).Hash) {
                throw 'SMB read mismatch.'
            }
            if ($MarkerHash -and (Get-FileHash -LiteralPath "$root\marker.bin").Hash -cne $MarkerHash) {
                throw 'Existing SMB data changed.'
            }
            $denied = $false
            try { [IO.File]::WriteAllBytes($remote, $replacement) }
            catch [UnauthorizedAccessException] { $denied = $true }
            $expected = if ($Writable) { $replacement } else { $sample }
            $expectedHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([byte[]]$expected))
            if ($denied -eq $Writable -or (Get-FileHash -LiteralPath $probe).Hash -ne $expectedHash) {
                throw "Unexpected effective SMB access. Expected writable $Writable."
            }
            Write-Output "PASS loopback SMB read and verified writable=$Writable."
        } finally { Remove-PSDrive -Name $drive -Scope Local }
    } finally {
        if ((Get-Item -LiteralPath $probe).Attributes -band [IO.FileAttributes]::ReparsePoint -or
            (Get-FileHash -LiteralPath $probe).Hash -notin @(
                [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($sample))
                [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($replacement))
            )) { throw 'Probe changed externally.' }
        Remove-Item -LiteralPath $probe
    }
}

function Invoke-InstallationHandoff([pscredential]$Credential) {
    $active = 'installations/active?service=PostgreSql'
    $cancel = 'installations/' + [guid]::NewGuid().ToString('D') + '/cancel'
    $firstRefresh = Connect-FixtureUser 'Installation first'
    $previous = $headers.Authorization
    try {
        Invoke-FixtureRequest $active $null 404
        # No idempotency key. The active controller reaches validation without creating an operation.
        Invoke-FixtureRequest $cancel @{} 400
        $secondRefresh = Connect-FixtureUser 'Installation successor'
        $next = $headers.Authorization
        try {
            $headers.Authorization = $previous
            Invoke-FixtureRequest $active $null 404
            foreach ($path in @('installations/PostgreSql/Configure', $cancel, 'installations/Mihomo/package',
                'installations/Frp/file-reference', 'databases/postgresql/credentials', 'databases/mysql/credentials')) {
                Invoke-FixtureRequest $path @{} 403
            }
            Write-Output 'PASS prior controller retained active query, six installation and credential writes denied.'
        } finally {
            $headers.Authorization = $next
            Invoke-FixtureRequest $cancel @{} 400
            Invoke-FixtureRequest $active $null 404
            Write-Output 'PASS successor reached cancel validation, no PostgreSQL operation started.'
            Invoke-FixtureRequest 'auth/logout' @{refreshToken=$secondRefresh} 204
        }
    } finally {
        $headers.Authorization = $previous
        Invoke-FixtureRequest 'auth/logout' @{refreshToken=$firstRefresh} 204
        Invoke-FixtureRequest $active $null 401
        Write-Output 'PASS expired original session denied active operation lookup.'
    }
}

function Assert-ControllerHandoff {
    $first = $headers.Authorization
    try {
        $nextRefresh = Connect-FixtureUser 'SMB second session'
        $next = $headers.Authorization
        try {
            $latest = Get-FixtureShare
            if ($latest.resourceKey -eq $original.resourceKey -or $latest.revision -ne $original.revision) {
                throw 'Session binding or cross-session revision mismatch.'
            }
            Invoke-FixtureRequest "$shares/$($original.resourceKey)/permissions" $null 404
            $permissions = Invoke-FixtureRequest "$shares/$($latest.resourceKey)/permissions"
            if (!$permissions.permissionRevision) { throw 'New session has no permission evidence.' }
            $headers.Authorization = $first
            $null = Get-FixtureShare
            Invoke-FixtureRequest "$shares/creation-context" @{name=$name;path=$directory} 403
            Invoke-FixtureRequest "$smb/operations/$($receipts[0].operationId)" $null 403
            Write-Output 'PASS new controller sees same revision, old references rejected, old session read only.'
        } finally {
            $headers.Authorization = $next
            Invoke-FixtureRequest 'auth/logout' @{refreshToken=$nextRefresh} 204
        }
    } finally { $headers.Authorization = $first }
}

function Assert-DetachedShare {
    $options = @{ Mode='windowsSystem'; Language='en-US'; NonInteractive=$true; InstallRoot=$record.installRoot
        DataRoot=$record.dataRoot; ExpectedInstallationId=$ExpectedInstallationId }
    $snapshot = Get-SmbShare -Name $name
    $servicePid = (Get-CimInstance Win32_Service -Filter "Name='LanmanServer'").ProcessId
    if (!$servicePid -or $snapshot.Path -cne $directory -or $initialPid -ne (Assert-FixtureServer)) {
        throw 'Installation or share changed.'
    }
    try {
        & $uninstaller @options -RemoveComponents 'smb' *> $null
        throw 'Unexpected SMB removal.'
    } catch {
        if ($_.Exception.Message -cne 'deployment.smb_references_unknown') { throw }
    }
    if ($initialPid -ne (Assert-FixtureServer)) { throw 'Unexpected restart after rejected SMB removal.' }
    Write-Output 'PASS explicit SMB removal refused before stopping Server.'
    $marker = Join-Path $directory 'marker.bin'
    if (Test-Path -LiteralPath $marker) { throw 'Unexpected existing marker.' }
    [IO.File]::WriteAllBytes($marker, [Security.Cryptography.RandomNumberGenerator]::GetBytes(128))
    $hash = (Get-FileHash -LiteralPath $marker).Hash
    try {
        Assert-FixtureAccess $false $hash
        $lines = @(& $uninstaller @options -RemoveData -ConfirmRemoveData *>&1 |
            Where-Object { "$_".StartsWith('uninstall-execution ') })
        if ($lines.Count -ne 1) { throw 'Missing purge receipt.' }
        $receipt = "$($lines[0])".Substring('uninstall-execution '.Length) | ConvertFrom-Json
        if (!$receipt.succeeded -or $receipt.failed.Count -or $receipt.completed[-1].targetId -ne 'platform.data' -or
            (Test-Path -LiteralPath $record.installRoot) -or (Test-Path -LiteralPath $record.dataRoot) -or
            (Get-Service -Name 'RelaxKonOS*' -ErrorAction SilentlyContinue)) { throw 'Incomplete purge.' }
        Write-Output "PASS purge $($receipt.planId) completed $($receipt.completed.Count) steps."
        $live = Get-SmbShare -Name $name
        if ((Get-CimInstance Win32_Service -Filter "Name='LanmanServer'").ProcessId -ne $servicePid -or
            $live.Path -cne $directory -or $live.SecurityDescriptor -cne $snapshot.SecurityDescriptor -or
            $live.Description -cne $snapshot.Description -or $before -cne (Get-Acl -LiteralPath $directory).Sddl) {
            throw 'Native share, service or directory changed.'
        }
        Assert-FixtureAccess $false $hash
        Write-Output 'PASS unchanged LanmanServer, share descriptor, directory ACL and marker over SMB after purge.'
        & $installer -Mode windowsSystem -Language en-US -NonInteractive -BundlePath $BundlePath -ServerPort $port -NetworkProfile local -CertificateMode none -GuardianEnabled true -AutoStart true *> $null
        $fresh = Get-Content -Raw -LiteralPath "$env:ProgramData\RelaxKonOS\install-state.json" | ConvertFrom-Json
        if (!$fresh.installed -or $fresh.mode -cne 'windowsSystem' -or $fresh.version -cne $record.version -or
            $fresh.installationId -cnotmatch '^rki-[0-9a-f]{32}$' -or $fresh.installationId -eq $ExpectedInstallationId -or
            $fresh.listenUrl -cne $record.listenUrl) { throw 'Unexpected fresh installation.' }
        $null = Assert-FixtureServer
        Write-Output "PASS new installation $($fresh.installationId)."
        $newRefresh = Connect-FixtureUser 'SMB after purge'
        try {
            $inventory = Invoke-FixtureRequest "$smb/shares"
            $item = $inventory.items[0]
            if ($inventory.summary.outcome -ne 'complete' -or $inventory.items.Count -ne 1 -or
                $item.ownership -cne 'noRecord' -or $item.resource.value.managed -or $item.resource.value.drifted -or
                $item.resource.value.name -cne $name -or $item.resource.value.path -cne $directory -or
                $item.resource.revision -cne $original.revision) { throw 'Fresh installation adopted or lost the share.' }
            Invoke-FixtureRequest "$smb/operations/$($receipts[0].operationId)" $null 404
            Assert-NoPending
            Assert-FixtureAccess $false $hash
            Write-Output 'PASS external share rediscovered unchanged without ownership or old receipt, original bytes readable.'
        } finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$newRefresh} 204 }
    } finally {
        if ((Get-FileHash -LiteralPath $marker).Hash -cne $hash -or
            (Get-Item -LiteralPath $marker).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Marker changed.' }
        Remove-Item -LiteralPath $marker
    }
}

function Assert-FixturePurge([int]$Expected, [string]$Retained = '') {
    if ($record.installRoot -ne "$env:ProgramFiles\RelaxKonOS" -or $record.version -cnotmatch '^[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}$') {
        throw 'Expected a standard Windows system fixture.'
    }
    $cli = Join-Path $record.installRoot "versions\$($record.version)\server\RelaxKonOS.Server.exe"
    $result = & $cli check-data-purge (Join-Path $record.dataRoot 'server')
    $blocked = if ($Retained) { $Retained } elseif ($ExerciseBookmarkRemoval) { 'retained=browser.bookmarks' } else { 'retained=tunnels.definitions' }
    if ($LASTEXITCODE -ne $Expected -or @($result).Count -ne 1 -or
        ($Expected -eq 0 -and $result -cne 'purge-check-ok') -or
        ($Expected -eq 66 -and $result -cne "purge-blocked $blocked")) {
        throw "Unexpected fixture purge result $LASTEXITCODE, expected $Expected."
    }
    if ((Assert-FixtureServer) -ne $initialPid) { throw 'Server changed during purge check.' }
}

function Invoke-MissingDockerChecks([pscredential]$Credential) {
    $refresh = Connect-FixtureUser 'Missing Docker Engine'
    try {
        $target = @{resource='container'; operationId=[guid]::NewGuid().ToString('D')}
        $facts = @{target=$target; action='rename'; identity='a'*64; observedState='created'; observedName='fixture'
            observedId='a'*64; effect='diverged'; beforeRevision='b'*64; currentRevision='c'*64}
        $review = @{operationId=$target.operationId; change=$facts; revision='d'*64; expiresAt=1; reviewId='e'*64}
        $denied = 'docker.operation_unavailable'
        $draft = @{contextDigest='d'*64; contentBase64='AA=='}
        $build = $review.Clone()
        $build.change = $draft
        # Native changes acquire an inventory grant before reaching the operation journal.
        Invoke-FixtureRequest 'docker/image-builds/review' $draft 503 'docker.inventory_unavailable'
        Invoke-FixtureRequest 'docker/image-builds/apply' @{review=$build; confirmed=$true} 503 'docker.inventory_unavailable'
        Invoke-FixtureRequest ('docker/image-builds/operations/'+$target.operationId) $null 503 'docker.inventory_unavailable'
        Write-Output 'PASS WindowsSystem missing Engine refused image build review, apply and receipt.'
        Invoke-FixtureRequest 'docker/resolutions/pending' $null 503 $denied
        Invoke-FixtureRequest 'docker/resolutions/review' $target 503 $denied
        Invoke-FixtureRequest 'docker/resolutions/apply' @{review=$review; confirmed=$true} 503 $denied
        $facts.Remove('effect')
        Invoke-FixtureRequest 'docker/resolutions/apply' @{review=$review; confirmed=$true} 400
        Write-Output 'PASS WindowsSystem rejected resolution without effect.'
        if ($initialPid -ne (Assert-FixtureServer)) { throw 'Unexpected Core restart.' }
        Write-Output 'PASS WindowsSystem missing Engine returned 503 for pending, review and apply with Core and Helper still running.'
    } finally {
        Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204
    }
}

function Invoke-BookmarkChecks([pscredential]$Credential) {
    $route = 'browser/bookmarks'
    $review = "$route/removal/review"
    $apply = "$route/removal/apply"
    $url = 'https://example.test/bookmark'
    function Assert-Bookmark([string]$Title) {
        $rows = @(Invoke-FixtureRequest $route)
        if ($rows.Count -ne 1 -or $rows[0].title -cne $Title -or $rows[0].url -cne $url) {
            throw 'Expected only the selected bookmark.'
        }
    }
    function New-Confirmation {
        $plan = Invoke-FixtureRequest $review @{}
        if ($plan.count -ne 1 -or $plan.dataId -cne 'browser.bookmarks' -or !$plan.planId -or !$plan.proof) {
            throw 'Unexpected bookmark plan.'
        }
        return @{review=$plan;confirmedDataId='browser.bookmarks'}
    }
    $refresh = Connect-FixtureUser 'Bookmark first'
    $first = $headers.Authorization
    try {
        Assert-FixturePurge 0
        if (@(Invoke-FixtureRequest $route).Count) { throw 'Expected an empty fixture account.' }
        $null = Invoke-FixtureRequest $route @{url=$url;title='Initial'} 201
        Assert-Bookmark 'Initial'
        Assert-FixturePurge 66
        Invoke-FixtureRequest $route @{} 405 -Delete
        $pending = New-Confirmation
        $nextRefresh = Connect-FixtureUser 'Bookmark successor'
        $second = $headers.Authorization
        try {
            $headers.Authorization = $first
            Assert-Bookmark 'Initial'
            Invoke-FixtureRequest $review @{} 403
            Invoke-FixtureRequest $apply $pending 403
            $headers.Authorization = $second
            Invoke-FixtureRequest $apply $pending 409
            Assert-Bookmark 'Initial'
            Write-Output 'PASS old collection DELETE retired, observer read only, other session refused.'
            $pending = New-Confirmation
            $null = Invoke-FixtureRequest $route @{url=$url;title='Updated'} 201
            Invoke-FixtureRequest $apply $pending 409
            Assert-Bookmark 'Updated'
            $approved = New-Confirmation
            Invoke-FixtureRequest $apply @{review=$approved.review;confirmedDataId='proxy.subscriptions'} 409
            Assert-Bookmark 'Updated'
            Assert-FixturePurge 66
            $receiptRoute = "$route/removal/receipts/$($approved.review.planId)"
            Invoke-FixtureRequest $receiptRoute $null 404
            $receipt = Invoke-FixtureRequest $apply $approved
            if ($receipt.planId -cne $approved.review.planId -or $receipt.dataId -cne 'browser.bookmarks' -or
                $receipt.removed -ne 1) { throw 'Wrong removal receipt.' }
            Invoke-FixtureRequest $apply $approved 409
            if (@(Invoke-FixtureRequest $route).Count) { throw 'Bookmark remains.' }
            Assert-FixturePurge 0
            $headers.Authorization = $first
            Invoke-FixtureRequest $receiptRoute $null 403
            $headers.Authorization = $second
            if (((Invoke-FixtureRequest $receiptRoute) | ConvertTo-Json) -cne ($receipt | ConvertTo-Json)) {
                throw 'Unexpected receipt lookup.'
            }
            Write-Output 'PASS title drift, wrong target and replay rejected. Reviewed removal released Windows purge.'
            if ($RestartAfterBookmarkRemoval) {
                $profiles = 'proxy/profiles'
                if (@(Invoke-FixtureRequest $profiles).Count) { throw 'Expected an empty profile store.' }
                $draft = Invoke-FixtureRequest $profiles @{name='Draft';engineId='mihomo'} 201
                $profile = "$profiles/$($draft.id)"
                $reviewProfile = "$profile/removal/review"
                $applyProfile = "$profile/removal/apply"
                Invoke-FixtureRequest $profile @{} 405 -Delete
                $old = Invoke-FixtureRequest $reviewProfile @{}
                $change = @{name='Changed';engineId='mihomo';expectedRevision=$draft.revision}
                $edited = Invoke-FixtureRequest $profile $change -Put
                Invoke-FixtureRequest $applyProfile @{review=$old;confirmedProfileId=$draft.id} 409
                $plan = Invoke-FixtureRequest $reviewProfile @{}
                if ($plan.profileId -cne $draft.id -or $plan.name -cne 'Changed' -or
                    $plan.revision -ne 2 -or $edited.revision -ne 2) { throw 'Wrong profile review.' }
                $profileResult = "$profiles/removal/receipts/$($plan.planId)"
                $decision = @{review=$plan;confirmedProfileId=$draft.id}
                $headers.Authorization = $first
                Invoke-FixtureRequest $reviewProfile @{} 403
                Invoke-FixtureRequest $applyProfile $decision 403
                $headers.Authorization = $second
                Invoke-FixtureRequest $profileResult $null 404
                Invoke-FixtureRequest $applyProfile @{review=$plan;confirmedProfileId=[Guid]::NewGuid()} 409
                Assert-FixturePurge 66 'retained=proxy.profiles'
                $profileReceipt = Invoke-FixtureRequest $applyProfile $decision
                if ($profileReceipt.profileId -cne $draft.id -or $profileReceipt.revision -ne 2 -or
                    $profileReceipt.planId -cne $plan.planId -or !$profileReceipt.removedAt) { throw 'Wrong profile receipt.' }
                Invoke-FixtureRequest $applyProfile $decision 409
                $change.expectedRevision = 2
                Invoke-FixtureRequest $profile $change 400 -Put
                $headers.Authorization = $first
                Invoke-FixtureRequest $profileResult $null 403
                $headers.Authorization = $second
                Assert-FixturePurge 0
                Write-Output 'PASS profile DELETE retired, observer denied, stale edit, wrong ID, replay and stale PUT refused. Purge released.'
            }
        } finally {
            $headers.Authorization = $second
            Invoke-FixtureRequest 'auth/logout' @{refreshToken=$nextRefresh} 204
        }
    } finally {
        $headers.Authorization = $first
        Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204
    }
    if ($RestartAfterBookmarkRemoval) {
        $helper = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSPrivilegedHelper'").ProcessId
        if (!$helper -or (Assert-FixtureServer) -ne $initialPid) { throw 'Unexpected Core or Helper.' }
        Restart-Service -Name RelaxKonOSServer -ErrorAction Stop
        $until = [DateTime]::UtcNow.AddSeconds(60)
        do {
            try { $current = Assert-FixtureServer; break }
            catch { if ([DateTime]::UtcNow -gt $until) { throw } }
            Start-Sleep -Milliseconds 400
        } while ($true)
        if ($current -eq $initialPid -or $helper -ne (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSPrivilegedHelper'").ProcessId) {
            throw 'Unexpected restart boundary.'
        }
        $renewed = Connect-FixtureUser 'Bookmark receipt after restart'
        try {
            if (((Invoke-FixtureRequest $receiptRoute) | ConvertTo-Json) -cne ($receipt | ConvertTo-Json) -or
                @(Invoke-FixtureRequest $route).Count) { throw 'Lost durable receipt.' }
            if (((Invoke-FixtureRequest $profileResult) | ConvertTo-Json) -cne ($profileReceipt | ConvertTo-Json) -or
                @(Invoke-FixtureRequest $profiles).Count) { throw 'Missing profile receipt after restart.' }
            Write-Output "PASS profile receipt $($profileReceipt.planId) survived Core restart"
            $null = Invoke-FixtureRequest $route @{url=$url;title='New bookmark'} 201
            Invoke-FixtureRequest $apply $approved 409
            Assert-Bookmark 'New bookmark'
            Write-Output "PASS Core $initialPid to $current, Helper $helper unchanged, receipt $($receipt.planId), old review refused and new bookmark preserved"
            $null = Invoke-FixtureRequest $apply (New-Confirmation)
        } finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$renewed} 204 }
    }
}

function Invoke-FrpcAccessChecks([pscredential]$Credential) {
    $route = 'tunnels/instance-access'
    function Assert-Inventory([bool]$Missing) {
        $view = Invoke-FixtureRequest 'tunnels/instances'
        $issues = @($view.summary.sources | ForEach-Object { $_.issues } | Where-Object code -eq 'frpc.instanceUnavailable')
        if ($view.items.Count -ne 0 -or $issues.Count -ne [int]$Missing -or
            (($view.summary.outcome -eq 'complete') -eq $Missing)) {
            throw "Unexpected FRPC inventory $($view.summary.outcome) issues $($issues.Count) for missing=$Missing"
        }
    }
    function Get-ExactGrant([string]$Target) {
        $result = Invoke-FixtureRequest 'privileged/elevation' @{capability='FrpcInstanceAccess';target=$Target}
        if (!$result.elevated) { throw 'Expected exact elevation.' }
    }
    function Assert-TunnelProfile([bool]$Controller) {
        $rows = @(Invoke-FixtureRequest 'tunnels/profiles')
        if ($rows.Count -ne 1 -or $rows[0].id -ne $profileId -or !$rows[0].tokenConfigured -or $rows[0].revision -ne 2) {
            throw 'Unexpected FRPC profile inventory.'
        }
        if ($Controller) {
            if ($rows[0].token -cne $value -or (Invoke-FixtureRequest $profileRoute).token -cne $value) {
                throw 'Controller did not receive its saved credential.'
            }
        } else {
            if ($null -ne $rows[0].token) { throw 'Observer received the saved credential.' }
            Invoke-FixtureRequest $profileRoute $null 403
            Invoke-FixtureRequest "$profileRoute/secret" @{token=[guid]::NewGuid().ToString('N');expectedRevision=2} 403 -Put
            Invoke-FixtureRequest 'tunnels/frps/editor' $null 403
        }
    }
    if (Get-Service -Name '*frpc*','*frps*') { throw 'Expected no FRP service.' }
    $refresh = Connect-FixtureUser 'FRPC access'
    try {
        Assert-Inventory $false
        $service = [guid]::NewGuid()
        $request = [guid]::NewGuid()
        $expires = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() + 300
        $grant = @{serviceId=$service;requestId=$request;access='bind';expires=$expires;confirmed=$true}
        Invoke-FixtureRequest "$route/grant" $grant 403
        $changed = $grant.Clone()
        $changed.access = 'publish'
        Invoke-FixtureRequest "$route/grant" $changed 400
        Get-ExactGrant "frpc/grant/$($service.ToString('N'))/$($request.ToString('N'))/bind/$expires"
        $changed.access = 'read'
        Invoke-FixtureRequest "$route/grant" $changed 403
        $changed = $grant.Clone()
        $changed.serviceId = [guid]::NewGuid()
        Invoke-FixtureRequest "$route/grant" $changed 403
        $issued = Invoke-FixtureRequest "$route/grant" $grant
        if (!$issued.generation -or $issued.revoked -or (Invoke-FixtureRequest "$route/grant" $grant).generation -ne $issued.generation) {
            throw 'Grant generation mismatch.'
        }
        Assert-Inventory $true
        Write-Output "PASS Windows FRPC grant $($issued.generation), no publication, exact service and rights, missing instance withheld."
        $revoke = @{serviceId=$service;generation=$issued.generation;confirmed=$true}
        Invoke-FixtureRequest "$route/revoke" $revoke 403
        Get-ExactGrant "frpc/revoke/$($service.ToString('N'))/$(([guid]$issued.generation).ToString('N'))"
        if (!(Invoke-FixtureRequest "$route/revoke" $revoke).revoked) { throw 'Expected revocation.' }
        Invoke-FixtureRequest "$route/grant" $grant 409
        Assert-Inventory $false
        Write-Output 'PASS Windows FRPC revocation removed pending observation and refused grant replay.'
        Assert-FixturePurge 0
        $fixtureName = 'Check-' + [guid]::NewGuid().ToString('N').Substring(0,12)
        $created = Invoke-FixtureRequest 'tunnels/profiles' @{ name=$fixtureName;host='127.0.0.1';port=17099
            authKind='token';tlsMode='default';runtimeMode='managed';externalExecutablePath=$null } 201
        $profileId = ([guid]$created.id).ToString('D')
        $profileRoute = "tunnels/profiles/$profileId"
        $value = [guid]::NewGuid().ToString('N')
        Invoke-FixtureRequest "$profileRoute/secret" @{token=$value} 400 -Put
        Invoke-FixtureRequest "$profileRoute/secret" @{token=$value;expectedRevision=$created.revision} 204 -Put
        Invoke-FixtureRequest "$profileRoute/secret" @{token=[guid]::NewGuid().ToString('N');expectedRevision=$created.revision} 409 -Put
        Write-Output "PASS Windows FRPC rejected unversioned and stale token writes."
        Assert-TunnelProfile $true
        Assert-FixturePurge 66
        $first = $headers.Authorization
        $secondRefresh = Connect-FixtureUser 'FRPC successor'
        $second = $headers.Authorization
        try {
            Assert-Inventory $false
            $headers.Authorization = $first
            Assert-Inventory $false
            Invoke-FixtureRequest "$route/grant" $grant 403
            Invoke-FixtureRequest "$route/revoke" $revoke 403
            Write-Output 'PASS prior Windows controller can still observe but cannot grant or revoke.'
            Assert-TunnelProfile $false
            $headers.Authorization = $second
            Assert-TunnelProfile $true
            if ((Invoke-FixtureRequest $profileRoute).name -cne $fixtureName) { throw 'Unexpected draft.' }
            Invoke-FixtureRequest $profileRoute @{} 405 -Delete
            $target = @{recordId=$profileId;profileId=$profileId;revision=2;dataId='tunnels.profiles'}
            $draft = Invoke-FixtureRequest 'tunnels' @{serverProfileId=$profileId;name='ssh';protocol='tcp'
                localHost='127.0.0.1';localPort=22;remotePort=18081;domain=$null;enabled=$true;encryption=$true;compression=$false} 201
            $draftRoute = "tunnels/$($draft.id)"
            Invoke-FixtureRequest $draftRoute @{} 405 -Delete
            Invoke-FixtureRequest 'tunnels/removals/review' $target 409 'tunnel.removal_blocked'
            $selection = @{recordId=$draft.id;profileId=$profileId;revision=$draft.revision;dataId='tunnels.definitions'}
            $approval = Invoke-FixtureRequest 'tunnels/removals/review' $selection
            if ($approval.recordId -ne $draft.id -or $approval.dataId -cne $selection.dataId -or
                $approval.profileId -ne $profileId -or $approval.revision -ne $draft.revision) { throw 'Wrong FRPC draft review.' }
            $submission = @{review=$approval;confirmedDataId=$selection.dataId}
            $confirmation = Invoke-FixtureRequest 'tunnels/removals/apply' $submission
            if ($confirmation.operationId -ne $approval.operationId -or $confirmation.recordId -ne $draft.id -or
                $confirmation.dataId -cne $selection.dataId -or $confirmation.revision -ne $draft.revision) { throw 'Wrong FRPC draft receipt.' }
            Invoke-FixtureRequest 'tunnels/removals/apply' $submission 409 'tunnel.removal_blocked'
            Invoke-FixtureRequest $draftRoute $null 404
            Assert-TunnelProfile $true
            Assert-FixturePurge 66
            Write-Output 'PASS Windows FRPC retired DELETE, linked profile blocked, reviewed definition removed, replay refused and remaining profile retained.'
            $review = Invoke-FixtureRequest 'tunnels/removals/review' $target
            if ($review.dataId -cne $target.dataId -or $review.recordId -ne $profileId -or
                $review.profileId -ne $profileId -or $review.revision -ne 2) { throw 'Wrong FRPC profile review.' }
            $removed = Invoke-FixtureRequest 'tunnels/removals/apply' @{review=$review;confirmedDataId=$target.dataId}
            $found = Invoke-FixtureRequest "tunnels/removals/$($review.operationId)"
            foreach ($row in @($removed,$found)) {
                if ($row.operationId -ne $review.operationId -or $row.dataId -cne $target.dataId -or
                    $row.recordId -ne $profileId -or $row.revision -ne 2) { throw 'Wrong FRPC profile receipt.' }
            }
            Assert-FixturePurge 0
            Write-Output "PASS Windows FRPC $profileId credential isolation across handover, purge blocked then released after deletion."
        } finally {
            $headers.Authorization = $second
            Invoke-FixtureRequest 'auth/logout' @{refreshToken=$secondRefresh} 204
            $headers.Authorization = $first
        }
    } finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }
}

function Invoke-ShareChecks([pscredential]$Credential) {
    if ($NativeNginxArchive) { Invoke-FixtureRequest 'webservers/native' $null 401 }
    $refresh = Connect-FixtureUser
    if ($ConfirmNativePurgeAndReinstall -or $ExerciseNativeNginxWrites) {
        try {
            & "$PSScriptRoot\WindowsNativeNginxAcceptance.ps1" -Archive $NativeNginxArchive
        } finally {
            if ($headers.Authorization -and (Test-Path -LiteralPath "$env:ProgramData\RelaxKonOS\install-state.json") -and
                (Get-Content -Raw -LiteralPath "$env:ProgramData\RelaxKonOS\install-state.json" | ConvertFrom-Json).installationId -ceq $ExpectedInstallationId) {
                Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204
            }
        }
        return
    }
    $initial = Invoke-FixtureRequest "$smb/shares"
    if ($initial.summary.outcome -ne 'complete' -or $initial.items.Count -ne 0) {
        throw "Expected a complete empty inventory $($initial.summary.outcome)"
    }
    Write-Output 'PASS authenticated Windows SMB inventory, empty native and ownership sources.'

    $account = Get-LocalUser -Name $Credential.UserName
    $sid = $account.SID.Value
    $name = 'RKApi' + [guid]::NewGuid().ToString('N')
    $directory = Join-Path 'C:\' $name
    $receipts = [Collections.Generic.List[object]]::new()
    $fixture = New-Item -ItemType Directory -Path $directory
    try {
        if ($NativeNginxArchive) {
            & "$PSScriptRoot\WindowsNativeNginxAcceptance.ps1" -Archive $NativeNginxArchive
        }
        $acl = Get-Acl -LiteralPath $directory
        $acl.SetAccessRuleProtection($true, $false)
        foreach ($id in @($account.SID, [Security.Principal.WindowsIdentity]::GetCurrent().User) | Select-Object -Unique) {
            $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
                $id, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
        }
        Set-Acl -LiteralPath $directory -AclObject $acl
        $shares = "$smb/shares"
        $denied = New-CreationIntent
        $blocked = Invoke-FixtureRequest "$shares/preview" $denied
        if ($blocked.apply.availability -ne 'denied' -or
            'creation_publication_unverified' -notin $blocked.blockers -or (Get-SmbShare | Where-Object Name -eq $name)) {
            throw "Inaccessible service path was not blocked at preview ($($blocked.apply.availability))."
        }
        Assert-NoPending
        Write-Output 'PASS service directory access denied before reservation.'
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            [Security.Principal.SecurityIdentifier]::new('S-1-5-18'), 'ReadAndExecute', 'None', 'None', 'Allow'))
        Set-Acl -LiteralPath $directory -AclObject $acl
        $before = (Get-Acl -LiteralPath $directory).Sddl
        $intent = New-CreationIntent
        if ($ExerciseManagement) { Test-StaleCreation $intent }
        Submit-FixtureIntent $shares $intent 'configurationOnly'
        if (!$ExerciseManagement) {
            if (Get-SmbShare | Where-Object { !$_.Special }) { throw 'Unauthorized creation.' }
            Assert-NoPending
            Write-Output 'PASS ordinary account reviewed creation but elevation denial left no share or receipt'
            return
        }
        Write-Output 'PASS reviewed creation, audit, ownership and replay.'
        $created = Get-FixtureShare
        $patch = @{kind='patch';shareRef=$created.resourceKey;expectedRevision=$created.revision
            patch=@{description='RK managed'}}
        Submit-FixtureIntent $shares $patch 'verified'
        $patched = Get-FixtureShare
        if ($patched.value.description -cne 'RK managed' -or $created.revision -eq $patched.revision) {
            throw 'Remark change was not observed.'
        }
        Write-Output 'PASS managed remark publication.'
        Test-ShareReplacement $patched
        # Recreate before loopback clients can retain a session on this share.
        Test-ShareReplacement $patched -Recreate
        Assert-FixtureAccess $false
        foreach ($from in 'read', 'readWrite') {
            $to = if ($from -eq 'read') { 'readWrite' } else { 'read' }
            $current = Get-FixtureShare
            $route = "$shares/$($current.resourceKey)/permissions"
            $details = Invoke-FixtureRequest $route
            $delta = @{expectedRevision=$current.revision;permissionRevision=$details.permissionRevision
                changes=@(@{sid=$sid;before=$from;after=$to})}
            Submit-FixtureIntent $route $delta 'configurationOnly'
            $live = Get-FixtureShare
            $dacl = [Security.AccessControl.RawSecurityDescriptor]::new((Get-SmbShare -Name $name).SecurityDescriptor).DiscretionaryAcl
            $mask = if ($to -eq 'read') { 0x00120089 } else { 0x001301bf }
            if ($live.value.description -cne 'RK managed' -or $dacl.Count -ne 1 -or
                $dacl[0].SecurityIdentifier -ne $account.SID -or $dacl[0].AceQualifier -ne 'AccessAllowed' -or
                $dacl[0].AccessMask -ne $mask -or $before -cne (Get-Acl -LiteralPath $directory).Sddl) {
                throw 'Share or directory security mismatch.'
            }
            Assert-FixtureAccess ($to -eq 'readWrite')
            Write-Output "PASS reviewed permission $from to $to and preserved directory ACL."
        }
        if ((Get-FixtureShare).revision -ne $patched.revision) { throw 'Share restoration mismatch.' }
        foreach ($result in $receipts) {
            $saved = Invoke-FixtureRequest "$smb/operations/$($result.operationId)"
            if ($saved.stage -ne $result.stage -or $saved.operationId -ne $result.operationId) { throw 'Receipt mismatch.' }
        }
        Write-Output 'PASS original receipt lookup.'
        $original = Get-FixtureShare
        $remove = @{kind='removeDefinition';shareRef=$original.resourceKey;expectedRevision=$original.revision}
        $review = Invoke-FixtureRequest "$shares/preview" $remove
        if (!$review.directoryPreserved -or $review.apply.availability -ne 'denied' -or
            'creation_continuity_unverified' -notin $review.blockers) { throw 'Removal was not blocked.' }
        $operation = [guid]::NewGuid().ToString('D')
        Invoke-FixtureRequest "$shares/apply" @{operationId=$operation;reviewId=$review.reviewId;intent=$remove} 409
        Invoke-FixtureRequest "$smb/operations/$operation" $null 404
        Assert-NoPending
        if ((Get-FixtureShare).revision -ne $original.revision -or $before -cne (Get-Acl -LiteralPath $directory).Sddl) {
            throw 'Blocked removal changed the share or directory.'
        }
        Write-Output 'PASS removal blocked, no new receipt, unchanged share and directory.'
        Assert-ControllerHandoff
        if ($ConfirmPurgeAndReinstall) {
            Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204
            $refresh = $null
            $headers.Clear()
            Assert-DetachedShare
        }
    }
    finally {
        $actual = Get-SmbShare | Where-Object Name -eq $name
        if ($actual) {
            $dacl = [Security.AccessControl.RawSecurityDescriptor]::new($actual.SecurityDescriptor).DiscretionaryAcl
            if (!$ExerciseManagement -or $actual.Path -cne $directory -or $actual.Description -notin 'RK original','RK managed' -or
                $dacl.Count -ne 1 -or $dacl[0].SecurityIdentifier -ne $account.SID -or
                $dacl[0].AceQualifier -ne 'AccessAllowed' -or $dacl[0].AccessMask -notin 0x00120089,0x001301bf -or
                $before -cne (Get-Acl -LiteralPath $directory).Sddl -or (Get-ChildItem -LiteralPath $directory -Force)) {
                throw 'Unexpected external change. Inspect test share manually.'
            }
            Remove-SmbShare -InputObject $actual -Force -Confirm:$false
        }
        if ($fixture.FullName -cne $directory -or $directory -cnotmatch '^C:\\RKApi[a-f0-9]{32}$' -or
            (Get-Item -LiteralPath $directory).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Path changed.' }
        [IO.Directory]::Delete($directory, $false)
        Write-Output 'PASS test share and empty directory removed.'
        if ($refresh) { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }
        $headers.Clear()
    }
}
function Remove-TestIdentity($Account) {
    $id = $Account.SID
    $actual = Get-LocalUser -SID $id
    if ($actual.Name -cne $Account.Name -or $actual.Name -cnotmatch '^rksmb[a-f0-9]{12}$') { throw 'Account changed.' }
    Disable-LocalUser -SID $id
    try {
        $profile = Get-CimInstance Win32_UserProfile -Filter "SID='$($id.Value)'"
        # The host can still be releasing the last logon handle after logout.
        for ($i = 0; $profile.Loaded -and $i -lt 60; $i++) {
            Start-Sleep -Milliseconds 250
            $profile = Get-CimInstance Win32_UserProfile -Filter "SID='$($id.Value)'"
        }
        if ($profile) {
            $expected = Join-Path "$env:SystemDrive\Users" $Account.Name
            if ($profile.Special -or $profile.Loaded -or $profile.LocalPath -ne $expected -or
                (Get-Item -LiteralPath $expected -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Profile ownership uncertain.'
            }
            $profile | Remove-CimInstance
            if ((Test-Path -LiteralPath $expected) -or (Get-CimInstance Win32_UserProfile -Filter "SID='$($id.Value)'")) {
                throw 'Test profile remains.'
            }
        }
    } finally { Remove-LocalUser -SID $id }
    if (Get-LocalUser -SID $id -ErrorAction SilentlyContinue) { throw 'Test account remains.' }
    Write-Output 'PASS removed temporary Windows account and profile'
}

function Initialize-FixtureIdentity($testUser, [securestring]$secure) {
    Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $testUser
    $credential = [pscredential]::new($testUser.Name, $secure)
    $process = Start-Process -FilePath "$env:SystemRoot\System32\cmd.exe" -ArgumentList '/d','/c','exit 0' `
        -Credential $credential -LoadUserProfile -WorkingDirectory $env:SystemRoot -WindowStyle Hidden -Wait -PassThru
    $profile = Get-CimInstance Win32_UserProfile -Filter "SID='$($testUser.SID.Value)'"
    if ($process.ExitCode -notin @(0, -1073741502) -or !$profile -or $profile.Special -or
        $profile.LocalPath -ne "$env:SystemDrive\Users\$($testUser.Name)") { throw 'Profile registration failed.' }
    return $credential
}

$testName = 'rksmb' + [guid]::NewGuid().ToString('N').Substring(0,12)
if (Test-Path -LiteralPath "$env:SystemDrive\Users\$testName") { throw 'Unexpected profile path.' }
$random = 'Aa1!' + [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(42))
if ($ExerciseFirewallHandoff) {
    # The driver sends the ephemeral secret via the SSH input pipe, never as a command argument.
    $random = [Console]::ReadLine()
    if ($random -cnotmatch '^Aa1![A-Za-z0-9+/]{56}$') { throw 'Missing test input.' }
}
$secure = ConvertTo-SecureString $random -AsPlainText -Force
$random = $null
$testUser = New-LocalUser -Name $testName -Password $secure -AccountExpires (Get-Date).AddMinutes(15)
try {
    $credential = Initialize-FixtureIdentity $testUser $secure
    if ($ExerciseManagement -or $ExerciseFrpcAccess -or $ExerciseFirewallObservation -or $ExerciseFirewallHandoff -or $ExerciseInstallationHandoff) { Add-LocalGroupMember -SID 'S-1-5-32-544' -Member $testUser }
    if ($ReceiveBookmarkTransfer -or $ReceiveSubscriptionTransfer) { & "$PSScriptRoot\WindowsBusinessTransfer.ps1" -Account $testUser -Credential $credential }
    elseif ($ExerciseFirewallHandoff) {
        [Console]::WriteLine("READY $testName")
        [Console]::Out.Flush()
        if ([Console]::ReadLine() -cne 'done') { throw 'Firewall handoff interrupted.' }
        $restarted = (Assert-FixtureServer) -ne $initialPid
        if ($restarted -ne [bool]$ExpectFirewallCoreRestart) { throw 'Unexpected server lifetime.' }
        if ($restarted) { Write-Output 'PASS new Core process after listener interruption' }
        else { Write-Output 'PASS same Core process after direct TLS handoff' }
    }
    elseif ($ExerciseFirewallObservation) { & "$PSScriptRoot\WindowsFirewallObservation.ps1" }
    elseif ($ExerciseInstallationHandoff) { Invoke-InstallationHandoff $credential }
    elseif ($ExerciseIdentityRestart) { & "$PSScriptRoot\WindowsIdentityRestart.ps1" }
    elseif ($ConfirmDatabasePurgeAndReinstall) { & "$PSScriptRoot\WindowsDatabaseObservation.ps1" }
    elseif ($ExerciseMissingDocker) { Invoke-MissingDockerChecks $credential }
    elseif ($ExerciseBookmarkRemoval) { Invoke-BookmarkChecks $credential }
    elseif ($ExerciseFrpcAccess) { Invoke-FrpcAccessChecks $credential }
    else { Invoke-ShareChecks $credential }
} finally {
    $headers.Clear()
    $secure.Dispose()
    Remove-TestIdentity $testUser
}
