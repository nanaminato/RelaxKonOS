#Requires -Version 7.6
#Requires -RunAsAdministrator
# Disposable loopback VM only. Requires a fresh VM, protected staging directory and verified fixture archives.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^rki-[a-f0-9]{32}$')][string]$ExpectedInstallationId,
    [Parameter(Mandatory)][string]$Bundle,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$FixtureSha256,
    [switch]$VerifyNginx,
    [guid]$TransferTarget,
    [pscredential]$RevocationCredential,
    [pscredential]$AlertCredential,
    [pscredential]$ExpiryCredential,
    [switch]$InterruptAttempt,
    [switch]$ConfirmMachineChanges
)
$ErrorActionPreference = 'Stop'
$worker = 'RelaxKonOSCertificateRenewal'
$core = 'RelaxKonOSServer'
$data = Join-Path $env:ProgramData 'RelaxKonOS'
$record = Get-Content -Raw -LiteralPath "$data\install-state.json" | ConvertFrom-Json
$module = "$data\server\module-management\state.json"
$policyPath = 'HKLM:\SOFTWARE\Policies\RelaxKonOS'
$dbFile = "$data\server\relaxkonos.db"
$transferring = $PSBoundParameters.ContainsKey("TransferTarget")
if (($ExpiryCredential -and ($transferring -or $VerifyNginx -or $AlertCredential -or !$record.listenUrl.StartsWith('https://'))) -or
    ($InterruptAttempt -and !$AlertCredential) -or
    ($AlertCredential -and ($transferring -or $VerifyNginx -or !$record.listenUrl.StartsWith('https://'))) -or
    ($RevocationCredential -and (!$transferring -or !$record.listenUrl.StartsWith('https://'))) -or
    ($transferring -and ($VerifyNginx -or ![Console]::IsInputRedirected -or $TransferTarget -eq [guid]::Empty)) -or
    !$ConfirmMachineChanges -or ![Environment]::Is64BitProcess -or $record.installationId -cne $ExpectedInstallationId -or
    !$record.installed -or $record.mode -ne 'windowsSystem' -or $record.guardianEnabled -ne $false -or
    $record.dataRoot -ne $data -or $record.listenUrl -notmatch '^https?://127\.0\.0\.1:[0-9]+$' -or
    $record.version -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$' -or
    (Get-Content -Raw -LiteralPath $module | ConvertFrom-Json).enabledIds -notcontains 'relaxkonos.certificates' -or
    (Test-Path -LiteralPath $policyPath) -or ([IO.File]::GetAttributes($dbFile) -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Expected a fresh system installation with bundled certificates and no machine policy or Guardian.'
}
$server = Join-Path $env:ProgramFiles "RelaxKonOS\versions\$($record.version)\server"
$exe = Join-Path $server 'RelaxKonOS.Server.exe'
if ((Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath "$Bundle\payload\windows\server\RelaxKonOS.Server.exe").Hash) {
    throw 'Wrong bundle.'
}
foreach ($name in 'SQLitePCLRaw.core','SQLitePCLRaw.provider.e_sqlite3','SQLitePCLRaw.batteries_v2','Microsoft.Data.Sqlite') {
    [void][Reflection.Assembly]::LoadFrom("$server\$name.dll")
}
[SQLitePCL.Batteries_V2]::Init()
function Sql([string]$sql) {
    $connection = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$dbFile;Mode=ReadWrite;Pooling=False")
    try {
        $connection.Open()
        $cmd = $connection.CreateCommand()
        $cmd.CommandText = $sql
        $cmd.ExecuteScalar()
    } finally { $connection.Dispose() }
}
$https = ([uri]$record.listenUrl).Scheme -eq 'https'
function Assert-ManagedListener {
    $index = Get-Content -LiteralPath "$storage\$certificate\current.json" -Raw | ConvertFrom-Json
    if ($index.version -cnotmatch '^[0-9a-f]{32}$' -or
        (Sql "SELECT count(*) FROM certificate_deployment_records WHERE target_type IN ('kestrel','kestrel-default') AND target_name='relaxkonos' AND certificate_id='$certificate' AND current_version='$($index.version)' AND last_successful_version=current_version") -ne 2) {
        throw 'Deployment did not follow the current version.'
    }
    & "$tools\RelaxKonOS.ModuleHost.Windows.Tests.exe" --acme-handshake ([uri]$record.listenUrl).Port ($index.fingerprintSha256.Replace(':',''))
    if ($LASTEXITCODE) { throw 'SNI or default listener presented the wrong certificate.' }
    Write-Output "PASS SNI and default HTTPS listeners served version $($index.version)"
}
function Export-ReviewedEnvelope([string]$Action, [long]$Watermark) {
    $start = [Diagnostics.ProcessStartInfo]::new($exe)
    $start.WorkingDirectory = $server
    $start.CreateNoWindow = $true
    $start.UseShellExecute = $false
    $start.RedirectStandardInput = $start.RedirectStandardOutput = $start.RedirectStandardError = $true
    foreach ($item in (@('certificate-transfer',$Action) + $pins)) { $start.ArgumentList.Add($item) }
    $export = [Diagnostics.Process]::Start($start)
    try {
        $read = $export.StandardOutput.ReadToEndAsync()
        $export.StandardInput.BaseStream.Write($encryptionKey, 0, 32)
        $export.StandardInput.Close()
        if (!$export.WaitForExit(25000)) { $export.Kill(); throw 'Export timed out.' }
        if ($export.ExitCode) { throw "Transfer failed with $($export.ExitCode)." }
        $sealed = $read.GetAwaiter().GetResult()
        $manifest = ($sealed | ConvertFrom-Json).Manifest
        if ($manifest.RevocationWatermark -ne $Watermark -or $manifest.KeyFingerprint -cne $pins[7] -or
            $sealed -match 'PRIVATE KEY|BEGIN CERTIFICATE') { throw 'Invalid transfer envelope.' }
        return $sealed
    } finally { $export.Dispose() }
}

function Wait-RenewalAlerts([string]$RecoveredBy) {
    $types = 'certificate.renewal_failed','certificate.renewal_exhausted'
    $status = if ($RecoveredBy) { 'resolved' } else { 'open' }
    $expected = if ($RecoveredBy) { 4 } else { 2 }
    $until = [datetime]::UtcNow.AddSeconds(20)
    do {
        $events = @((Invoke-CertificateFixtureRequest GET 'event-alerts/events').items | Where-Object type -in $types)
        $alerts = @((Invoke-CertificateFixtureRequest GET 'event-alerts/alerts').items | Where-Object type -in $types)
        if ($events.Count -ge $expected -and $alerts.Count -ge 2) { break }
        if ([datetime]::UtcNow -ge $until) { throw "Missing $status renewal events or alerts." }
        Start-Sleep -Milliseconds 250
    } while ($true)
    if ($events.Count -ne $expected -or $alerts.Count -ne 2 -or
        (($events + $alerts | ConvertTo-Json -Depth 16) -match 'renewal\.mb05\.test|BEGIN PRIVATE KEY')) {
        throw 'Unexpected renewal event count or disclosure.'
    }
    $snapshot = @{}
    foreach ($type in $types) {
        $alert = @($alerts | Where-Object type -eq $type)
        $failed = @($events | Where-Object { $_.type -eq $type -and $_.operationId -eq $entry.operationId })
        if ($alert.Count -ne 1 -or !$alert[0].alertId -or $alert[0].status -ne $status -or
            $alert[0].occurrenceCount -ne 1 -or $alert[0].remediationTarget.resourceId -ne $certificate -or
            $failed.Count -ne 1 -or $failed[0].outcome -ne 'failed' -or $failed[0].evidence) {
            throw "Unexpected $type projection."
        }
        $latest = $failed[0].eventId
        if ($RecoveredBy) {
            $success = @($events | Where-Object { $_.type -eq $type -and $_.operationId -eq $RecoveredBy })
            if ($success.Count -ne 1 -or $success[0].outcome -ne 'recovered' -or $success[0].evidence -or
                $alert[0].resolutionReason -ne 'source-recovered') { throw "Unexpected $type recovery." }
            $latest = $success[0].eventId
        }
        if (!$latest -or $alert[0].lastEventId -ne $latest) { throw 'Wrong last event.' }
        $snapshot[$type] = $alert[0]
    }
    return $snapshot
}

function Assert-ExpiryProjection($Leaf, [int]$Round) {
    . "$PSScriptRoot\WindowsCertificateFixtureClient.ps1"
    $http = [CertificateFixtureClient]::Open("$($record.listenUrl)/api/v1.0/", $Leaf.fingerprintSha256.Replace(':',''))
    try {
        $refreshToken = Connect-CertificateFixture $ExpiryCredential
        try {
            $until = [datetime]::UtcNow.AddSeconds(20)
            do {
                $events = @((Invoke-CertificateFixtureRequest GET 'event-alerts/events?type=certificate.expiring_soon').items)
                $alerts = @((Invoke-CertificateFixtureRequest GET 'event-alerts/alerts').items | Where-Object type -eq 'certificate.expiring_soon')
                if (!$Round -or ($events.Count -ge 2 -and $alerts.Count)) { break }
                if ([datetime]::UtcNow -ge $until) { throw 'Missing expiry projection.' }
                Start-Sleep -Milliseconds 300
            } while ($true)
            if ([datetimeoffset]$Leaf.notAfter -le [datetimeoffset]::UtcNow.AddDays(1)) { throw 'Leaf already within warning window.' }
            if (!$Round) {
                if ($events.Count -or $alerts.Count) { throw 'Premature expiry warning.' }
                return
            }
            Wait-CertificateFixtureOperation $certificate $entry.operationId
            if ($events.Count -ne 2 -or $events[1].problemCode -cne 'certificate.expiring_soon' -or
                [guid]$events[1].correlationId -ne [guid]$scans[0].Id -or $events[0].problemCode -cne 'certificate.expiry_cleared' -or
                $alerts.Count -ne 1 -or $alerts[0].status -cne 'resolved' -or $alerts[0].occurrenceCount -ne 1 -or
                $alerts[0].remediationTarget.resourceId -ne $certificate -or
                (($events + $alerts | ConvertTo-Json -Depth 16) -match 'renewal\.mb05\.test|BEGIN PRIVATE KEY') -or
                $original.HasExited -or (Get-FileHash $schedule).Hash -cne $before -or
                (Sql 'SELECT COUNT(*) FROM certificate_renewal_attempts') -ne 1) {
                throw 'Unexpected expiry replay, extra attempt or changed offline owner.'
            }
            $ids = @($events[0].eventId, $events[1].eventId, $alerts[0].alertId)
            if ($ids -contains $null -or ($ids | Select-Object -Unique).Count -ne 3) { throw 'Missing event identity.' }
            return ($ids -join ',')
        } finally { Invoke-CertificateFixtureRequest POST 'auth/logout' @{refreshToken=$refreshToken} 204 }
    } finally { $http.Dispose() }
}

function Invoke-RenewalAlertCheck {
    . "$PSScriptRoot\WindowsCertificateFixtureClient.ps1"
    $before = (Get-FileHash $schedule).Hash
    $url = "$($record.listenUrl)/api/v1.0/"
    $current = "$storage\$certificate\current.json"
    $initial = Get-Content -Raw -LiteralPath $current | ConvertFrom-Json
    Remove-Item -LiteralPath "$run\reject-renewal"
    Start-Service $core
    Wait-CoreReady
    Assert-ManagedListener
    $http = [CertificateFixtureClient]::Open($url, $initial.fingerprintSha256.Replace(':',''))
    try {
        $refreshToken = Connect-CertificateFixture $AlertCredential
        try {
            $opened = Wait-RenewalAlerts
            if ($InterruptAttempt) {
                $saved = @(Get-Content -Raw -LiteralPath $ledger | ConvertFrom-Json)
                if ($saved.Count -ne 1 -or $saved[0].operationId -ne $entry.operationId -or $saved[0].pendingAttempt -or
                    (Sql 'SELECT COUNT(*) FROM certificate_renewal_attempts') -ne 1 -or
                    (Sql "SELECT operation_id FROM certificate_renewal_attempts WHERE $condition") -ne $entry.operationId) {
                    throw 'Core did not complete the interrupted attempt.'
                }
                Write-Output 'PASS Core committed the original failure once and cleared its checkpoint'
            }
            Write-Output 'PASS both renewal alerts open for the failed operation after Core restart'
            $route = "certificates/$certificate/renew"
            $key = [guid]::NewGuid().ToString('D')
            $renewed = (Invoke-CertificateFixtureRequest POST $route @{} 202 $key).operationId
            if (!$renewed -or !$fixture.WaitForExit(30000) -or $fixture.ExitCode) { throw 'Manual renewal failed.' }
            $next = Get-Content -Raw -LiteralPath $current | ConvertFrom-Json
            if ($initial.version -eq $next.version -or
                !(Select-String -Quiet -Path "$run\fixture.out" -Pattern "^RENEWED $($next.version)$")) {
                throw 'Missing HTTP-01 replacement.'
            }
            $pin = $next.fingerprintSha256.Replace(':','')
            $authorization = $http.DefaultRequestHeaders.Authorization
            $http.Dispose()
            $http = [CertificateFixtureClient]::Open($url, $pin)
            $http.DefaultRequestHeaders.Authorization = $authorization
            Wait-CertificateFixtureOperation $certificate $renewed
            Assert-ManagedListener
            if ((Invoke-CertificateFixtureRequest POST $route @{} 202 $key).operationId -ne $renewed) {
                throw 'Renewal replay changed operation.'
            }
            $resolved = Wait-RenewalAlerts $renewed
            foreach ($type in $opened.Keys) {
                if ($resolved[$type].alertId -ne $opened[$type].alertId) { throw 'Recovery changed incident.' }
            }
            Write-Output "PASS manual operation $renewed resolved both incidents with source-recovered"
        } finally {
            Invoke-CertificateFixtureRequest POST 'auth/logout' @{refreshToken=$refreshToken} 204
        }
    } finally { $http.Dispose() }
    Restart-Service $core
    Wait-CoreReady
    Assert-ManagedListener
    $http = [CertificateFixtureClient]::Open($url, $pin)
    try {
        $refreshToken = Connect-CertificateFixture $AlertCredential
        try {
            $repeat = Wait-RenewalAlerts $renewed
            foreach ($type in $resolved.Keys) {
                if ($repeat[$type].alertId -ne $resolved[$type].alertId -or
                    $repeat[$type].lastEventId -ne $resolved[$type].lastEventId) { throw 'Unexpected replay.' }
            }
        } finally {
            Invoke-CertificateFixtureRequest POST 'auth/logout' @{refreshToken=$refreshToken} 204
        }
    } finally { $http.Dispose() }
    if ($original.HasExited -or (Get-FileHash $schedule).Hash -ne $before -or (Get-ChildItem $challenge -Force) -or
        (Sql 'SELECT COUNT(*) FROM certificate_renewal_attempts') -ne 2 -or
        (Sql 'SELECT operation_id FROM certificate_renewal_attempts WHERE problem_code IS NULL') -ne $renewed) {
        throw 'Unexpected worker transition or additional renewal.'
    }
    Write-Output 'PASS unchanged worker, one scan, two attempts, four events and two resolved alerts after restart'
}

function Invoke-SourceRevocation {
    $policy = (Get-Content -LiteralPath $path -Raw | ConvertFrom-Json).Certificate
    if ($policy.DirectoryUrl -cne $uri -or $policy.DirectoryRootDer -cne $anchor -or
        $processes[1].HasExited) { throw 'Disposable CA is unavailable.' }
    . "$PSScriptRoot\WindowsCertificateFixtureClient.ps1"
    $pfx = [Security.Cryptography.X509Certificates.X509CertificateLoader]::LoadPkcs12FromFile(
        $bootstrap.Path, $bootstrap.Password, [Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet)
    try { $fallback = $pfx.GetCertHashString('SHA256') } finally { $pfx.Dispose() }
    # A new connection may return to the bootstrap during revocation.
    $http = [CertificateFixtureClient]::Open("$($record.listenUrl)/api/v1.0/", $pins[5], $fallback)
    try {
        $route = "certificates/$certificate"
        Invoke-CertificateFixtureRequest GET $route $null 401
        $refreshToken = Connect-CertificateFixture $RevocationCredential
        try {
            $cert = Invoke-CertificateFixtureRequest GET $route
            if ($cert.id -ne $certificate -or $cert.kind -ne 'acme' -or $cert.status -ne 'active' -or
                $cert.primaryDomain -cne 'renewal.mb05.test' -or $cert.fingerprintSha256.Replace(':','') -cne $pins[5]) {
                throw 'The selected leaf is not the renewed test certificate.'
            }
            $grant = Invoke-CertificateFixtureRequest POST 'privileged/elevation' @{capability='CertificateRevoke'
                target="$route/revoke"; password=$RevocationCredential.GetNetworkCredential().Password}
            if (!$grant.elevated) { throw 'Missing operation elevation.' }
            $key = [guid]::NewGuid().ToString('D')
            $started = Invoke-CertificateFixtureRequest POST "$route/revoke" @{confirmed=$true} 202 $key
            $id = [guid]::Parse($started.operationId)
            Wait-CertificateFixtureOperation $certificate $id
            $again = Invoke-CertificateFixtureRequest POST "$route/revoke" @{confirmed=$true} 202 $key
            if ($again.operationId -ne $id -or (Invoke-CertificateFixtureRequest GET $route).status -ne 'revoked') {
                throw 'Source revocation was not stable.'
            }
            Write-Output "PASS authorized ACME revoke and same-key receipt $id"
        } finally {
            Invoke-CertificateFixtureRequest POST 'auth/logout' @{refreshToken=$refreshToken} 204
        }
    } finally { $http.Dispose() }
}

$webLedger = "$data\server\webserver-operations.json"
$nginxPort = 0
$nginxRoot = "$data\webserver\nginx"
if ($VerifyNginx) {
    if (!$https -or (Get-Content -Raw -LiteralPath $module | ConvertFrom-Json).enabledIds -notcontains 'relaxkonos.webserver' -or
        (Test-Path -LiteralPath $nginxRoot) -or (Test-Path "$env:ProgramData\RelaxKonOS-Components") -or
        ((Test-Path $webLedger) -and (Get-Content -LiteralPath $webLedger -Raw | ConvertFrom-Json)) -or
        (Get-Process nginx -ErrorAction SilentlyContinue) -or (Sql 'SELECT count(*) FROM nginx_certificate_bindings') -or
        (Get-FileHash -LiteralPath "$PSScriptRoot\nginx-1.30.6.zip").Hash -ne 'c6ee35edb0a861063323f709192ae50d1eefaf2ea7d00678bd2b22d8542dc61e') {
        throw 'Expected a new HTTPS installation, webserver module and pinned archive without existing Nginx state.'
    }
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
    try { $listener.Start(); $nginxPort = $listener.LocalEndpoint.Port } finally { $listener.Stop() }
}
function Assert-NginxListener($index) {
    $service = @(Get-CimInstance Win32_Service -Filter "Name LIKE 'RelaxKonOSComponent-Nginx-%'")
    $child = Get-CimInstance Win32_Process -Filter "ProcessId=$($nginxMaster.Id)"
    if ($service.Count -ne 1 -or $service[0].State -ne 'Running' -or $service[0].StartName -ne 'LocalSystem' -or
        $service[0].ProcessId -ne $child.ParentProcessId -or
        (Get-FileHash -LiteralPath (Get-Process -Id $child.ParentProcessId).Path).Hash -ne (Get-FileHash -LiteralPath "$tools\RelaxKonOS.PrivilegedHelper.exe").Hash) {
        throw 'Unexpected component service.'
    }
    $master = Get-Process -Id ([int](Get-Content -LiteralPath "$nginxRoot\logs\nginx.pid"))
    if ($master.Path -ne "$nginxRoot\nginx.exe" -or $master.Id -ne $nginxMaster.Id -or $nginxMaster.HasExited) {
        throw 'Nginx master was replaced.'
    }
    & "$tools\RelaxKonOS.ModuleHost.Windows.Tests.exe" --acme-handshake $nginxPort ($index.fingerprintSha256.Replace(':',''))
    if ($LASTEXITCODE) { throw 'Unexpected Nginx handshake.' }
    Write-Output "PASS Nginx PID $($master.Id) served version $($index.version)"
}
$storage = "$data\server\managed-certificates"
$challenge = "$data\acme-challenge"
$schedule = "$data\server\certificate-renewal-runs.json"
$ledger = "$data\server\certificate-operations.json"
foreach ($folder in @($PSScriptRoot, $data, "$data\server", $storage, $server)) {
    $item = Get-Item -Force -LiteralPath $folder
    if (!$item.PSIsContainer -or $item.LinkType) { throw 'Unsafe fixture directory.' }
}
if ((Get-Service $core).Status -ne 'Stopped' -or (Get-Service $worker).Status -ne 'Stopped' -or
    (Test-Path $schedule) -or (Test-Path $challenge) -or (Get-ChildItem -LiteralPath $storage -Force) -or
    ((Test-Path $ledger) -and (Get-Content -Raw $ledger | ConvertFrom-Json)) -or
    (Sql 'SELECT COUNT(*) FROM certificate_records') -or (Sql 'SELECT COUNT(*) FROM acme_account_records') -or
    (Sql 'SELECT COUNT(*) FROM certificate_deployment_records') -or (Sql 'SELECT COUNT(*) FROM certificate_renewal_attempts')) {
    throw 'Expected stopped services and no existing certificate state.'
}
$run = Join-Path $PSScriptRoot ('acme-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run -ErrorAction Stop | Out-Null
& icacls $run /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
if ($LASTEXITCODE) { throw 'Cannot protect fixture.' }
$archives = @{
    'pebble-windows-amd64' = '1c1daa3fc386cef5e37ad25e8fbb08d0b5d90a39d07aa23543a2d713fc2a2f1a'
    'pebble-challtestsrv-windows-amd64' = '93897b6358008957733603dda67add163c9e02414ddfab6128d56bc6d8507850'
    'stateless-cert' = $FixtureSha256
}
# The component service snapshots the helper's application directory. Keep keys, test
# receipts and Pebble processes outside it. Only the verified fixture zip belongs here.
$tools = Join-Path $run 'tools'
foreach ($name in $archives.Keys) {
    $zip = Join-Path $PSScriptRoot "$name.zip"
    if ((Get-FileHash $zip).Hash -ne $archives[$name]) { throw "Unexpected $name digest." }
    $destination = if ($name -eq 'stateless-cert') { $tools } else { $run }
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $destination)
}
$processes = @()
$fixtureKey = "$run\server.key"
$certificate = [guid]::NewGuid().ToString('D')
Set-Content "$run\certificate.id" $certificate
$uri = 'https://127.0.0.1:14000/dir'
$caKey = [Security.Cryptography.RSA]::Create(2048)
$tlsKey = [Security.Cryptography.RSA]::Create(2048)
try {
    $now = [DateTimeOffset]::UtcNow
    $issuer = [Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=Disposable ACME Fixture', $caKey, 'SHA256', [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $issuer.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($true,$true,0,$true))
    $ca = $issuer.CreateSelfSigned($now.AddMinutes(-1), $now.AddHours(1))
    $anchor = [Convert]::ToBase64String($ca.RawData)
    if ($transferring) { [IO.File]::WriteAllText("$run\directory.pem", $ca.ExportCertificatePem()) }
    $tls = [Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=localhost', $tlsKey, 'SHA256', [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $san = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
    $san.AddIpAddress([Net.IPAddress]::Loopback)
    $tls.CertificateExtensions.Add($san.Build())
    $leaf = $tls.Create($ca, $now.AddSeconds(-20), $now.AddMinutes(30), [Security.Cryptography.RandomNumberGenerator]::GetBytes(16))
    [IO.File]::WriteAllText("$run\server.pem", $leaf.ExportCertificatePem())
    [IO.File]::WriteAllText($fixtureKey, $tlsKey.ExportPkcs8PrivateKeyPem())
    $leaf.Dispose()
    $ca.Dispose()
    $caKey.Dispose()
    $tlsKey.Dispose()
    $settings = @{ pebble = @{
        listenAddress = '127.0.0.1:14000'; managementListenAddress = '127.0.0.1:15000'
        certificate = 'server.pem'; privateKey = 'server.key'; httpPort = 5002; tlsPort = 5001
        retryAfter = @{authz=1; order=1}
        profiles = @{default=@{description='Short-lived test certificate'; validityPeriod=$(if ($transferring) { 360 } elseif ($VerifyNginx) { 190 } elseif ($InterruptAttempt) { 174 } elseif ($https) { 160 } else { 110 })}}
    }}
    if ($ExpiryCredential) {
        $settings.pebble.listenAddress = '127.0.0.1:14002'
        $settings.pebble.profiles.default.validityPeriod = 86580
        New-Item -ItemType File -Path "$run\expiry-without-ari" | Out-Null
    }
    $settings | ConvertTo-Json -Depth 6 | Set-Content "$run\pebble.json"
    $processes += Start-Process "$run\pebble-challtestsrv-windows-amd64\windows\amd64\pebble-challtestsrv.exe" -WindowStyle Hidden -PassThru -WorkingDirectory $run -RedirectStandardError "$run\dns.err" -RedirectStandardOutput "$run\dns.out" -ArgumentList '-dnsserver 127.0.0.1:8053 -defaultIPv4 127.0.0.1 -defaultIPv6= -http01= -https01= -tlsalpn01= -doh= -management 127.0.0.1:8055'
    $processes += Start-Process "$run\pebble-windows-amd64\windows\amd64\pebble.exe" -WindowStyle Hidden -PassThru -WorkingDirectory $run -RedirectStandardError "$run\ca.err" -RedirectStandardOutput "$run\ca.out" -ArgumentList '-config pebble.json -dnsserver 127.0.0.1:8053 -strict=false' -Environment @{PEBBLE_VA_NOSLEEP='1';PEBBLE_WFE_NONCEREJECT='0';PEBBLE_AUTHZREUSE='0'}
    Start-Sleep -Seconds 2
    if ($processes.HasExited -contains $true) { throw 'Private CA or test DNS exited.' }

    $path = "$server\appsettings.host.json"
    $config = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable
    $config.Certificate = @{StorageRoot=$storage; DirectoryUrl=$uri; DirectoryRootDer=$anchor; ChallengeRoot=$challenge}
    if ($ExpiryCredential) { $config.Certificate.RenewalFallbackDays = 1 }
    if ($AlertCredential) { $config.Certificate.RenewalRetryMaxAttempts = 1 }
    [IO.File]::WriteAllText($path, ($config | ConvertTo-Json -Depth 32))
    $versionRoot = Split-Path -Parent $server
    $options = @{}
    if ($https) {
        $bootstrap = $config.Kestrel.Certificates.Default
        if ($bootstrap.Path -ne "$data\server\certificates\bootstrap.pfx") { throw 'Unknown bootstrap.' }
        $options = @{CertificateMode='custom'; CertificatePath=$bootstrap.Path; CertificatePassword=$bootstrap.Password}
    }
    & "$Bundle\deployment\windows\Install-RelaxKonOSServices.ps1" @options -ServerExecutable $exe -GuardianEnabled $false -GuardianVersion $record.version -PrivilegedHelperExecutable "$versionRoot\privileged-helper\RelaxKonOS.PrivilegedHelper.exe" -ServerListenUrl $record.listenUrl -ServerPort ([uri]$record.listenUrl).Port -EnableWindowsUserExecution *> "$run\activate.log"
    function Wait-CoreReady {
        $until = [datetime]::UtcNow.AddSeconds(40)
        do {
            try {
                if ((Invoke-RestMethod -NoProxy -SkipCertificateCheck:$https -Uri ($record.listenUrl + '/healthz') -TimeoutSec 3).status -eq 'healthy' -and
                    !(Test-Path "$data\server\module-management\package-startup.json")) { break }
            } catch { }
            if ([datetime]::UtcNow -ge $until) { throw 'Core did not finish startup.' }
            Start-Sleep -Seconds 1
        } while ($true)
    }
    Wait-CoreReady
    Stop-Service $worker,$core,RelaxKonOSSubscriptionRefresh,RelaxKonOSTunnelWatch
    foreach ($file in @($path, "$server\appsettings.renewal.json")) {
        $policy = (Get-Content -Raw $file | ConvertFrom-Json).Certificate
        if ($policy.DirectoryUrl -cne $uri -or $policy.DirectoryRootDer -cne $anchor -or
            ($ExpiryCredential -and $policy.RenewalFallbackDays -ne 1) -or
            ($AlertCredential -and $policy.RenewalRetryMaxAttempts -ne 1) -or
            $policy.StorageRoot -ne $storage -or $policy.ChallengeRoot -ne $challenge) { throw 'CA policy changed.' }
    }
    if (Test-Path $schedule) { throw 'Premature initial scan.' }
    Write-Output 'PASS installer retained ACME settings for both owners'
    New-Item -ItemType Directory -Path $challenge | Out-Null
    & icacls $challenge /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' "NT SERVICE\${core}:(OI)(CI)M" "NT SERVICE\${worker}:(OI)(CI)M" | Out-Null
    if ($LASTEXITCODE) { throw 'Cannot protect challenge directory.' }
    $fixture = Start-Process "$tools\RelaxKonOS.ModuleHost.Windows.Tests.exe" -WindowStyle Hidden -WorkingDirectory $run -PassThru -RedirectStandardError "$run\fixture.err" -RedirectStandardOutput "$run\fixture.out" -ArgumentList @('--acme-fixture',$ExpectedInstallationId,$certificate,$anchor,$nginxPort)
    $processes += $fixture
    $until = [datetime]::UtcNow.AddMinutes(1)
    while (!(Select-String -Quiet -Path "$run\fixture.out" -Pattern '^READY [a-f0-9]{32}$')) {
        if ($fixture.HasExited -or [datetime]::UtcNow -ge $until) { throw 'Initial issuance failed.' }
        Start-Sleep -Seconds 1
    }
    $account = Sql 'SELECT key_reference FROM acme_account_records'
    $modulesBefore = (Get-FileHash $module).Hash
    Write-Output "PASS first HTTP-01 issuance for $certificate"
    if ($VerifyNginx) {
        $nginxMaster = Get-Process -Id ([int](Get-Content -LiteralPath "$nginxRoot\logs\nginx.pid"))
        $initial = Get-Content -Raw -LiteralPath "$storage\$certificate\current.json" | ConvertFrom-Json
        Assert-NginxListener $initial
    }
    if ($https) {
        Start-Service $core
        Wait-CoreReady
        Assert-ManagedListener
        if ($ExpiryCredential) {
            $initial = Get-Content -Raw -LiteralPath "$storage\$certificate\current.json" | ConvertFrom-Json
            Assert-ExpiryProjection $initial 0
        }
        Stop-Service $core
        if (Test-Path $schedule) { throw 'Core already scanned.' }
    }
    if ($AlertCredential) { New-Item -ItemType File -Path "$run\reject-renewal" | Out-Null }
    $outcomes = 'certificate_renewal_attempts'
    if ($InterruptAttempt) {
        $outcomes = 'interrupted_attempt'
        $null = Sql @'
CREATE TABLE interrupted_attempt(operation_id TEXT);
CREATE TRIGGER interrupt BEFORE INSERT ON certificate_renewal_attempts
BEGIN
    INSERT INTO interrupted_attempt VALUES (NEW.operation_id);
    SELECT RAISE(IGNORE);
END;
'@
    }
    if ($ExpiryCredential) {
        $boundary = ([datetimeoffset]$initial.notAfter).AddDays(-1)
        $seconds = ($boundary - [datetimeoffset]::UtcNow).TotalSeconds
        if ($seconds -le 0 -or $seconds -gt 185) { throw 'Unexpected warning boundary.' }
        Write-Output "PASS first managed HTTPS leaf outside warning window, Core stopped $([int]$seconds) seconds before threshold"
        # The SCM service waits two minutes for Core at startup. Allow its
        # first pass to fall just after the original leaf enters the window.
        while ([datetimeoffset]::UtcNow -lt $boundary.AddSeconds(-110)) {
            if ((Get-Service $core).Status -ne 'Stopped') { throw 'Core resumed early.' }
            Start-Sleep -Seconds 1
        }
    }
    Start-Service $worker
    $service = Get-CimInstance Win32_Service -Filter "Name='$worker'"
    if (!$service.ProcessId -or $service.StartName -ne 'NT AUTHORITY\LocalService' -or
        $service.PathName -cne ('"' + $exe + '" certificate-renewal-worker')) { throw 'Wrong worker.' }
    $original = Get-Process -Id $service.ProcessId
    $until = [datetime]::UtcNow.AddMinutes(4)
    do {
        Start-Sleep -Seconds 2
        if ($original.HasExited -or (Get-Service $core).Status -ne 'Stopped') { throw 'Unexpected service transition.' }
        if (Test-Path $schedule) {
            $scans = @(Get-Content $schedule -Raw | ConvertFrom-Json)
            if ($scans[0].CompletedAt -and !$scans[0].Operations) { throw 'Empty scan.' }
        }
        if ([datetime]::UtcNow -ge $until) { throw 'No offline outcome.' }
    } until ((Sql "SELECT COUNT(*) FROM $outcomes") -eq 1)
    $entries = @(Get-Content $ledger -Raw | ConvertFrom-Json)
    $entry = $entries[0]
    $expectedState = if ($AlertCredential) { 'failed' } else { 'succeeded' }
    $condition = if ($AlertCredential) { 'problem_code IS NOT NULL AND reached_retry_limit=1' } else { 'problem_code IS NULL' }
    if ($entries.Count -ne 1 -or $entry.state -ne $expectedState -or $entry.kind -ne 'renew' -or $entry.certificateId -ne $certificate -or
        $scans.Count -ne 1 -or !$scans[0].CompletedAt -or !$scans[0].Scheduled -or $scans[0].Rejected -or
        $scans[0].Operations.Count -ne 1 -or $scans[0].Operations[0] -ne $entry.operationId -or
        (!$InterruptAttempt -and (Sql "SELECT operation_id FROM certificate_renewal_attempts WHERE $condition") -ne $entry.operationId) -or
        !$account -or (Sql 'SELECT key_reference FROM acme_account_records WHERE revision=1') -cne $account -or
        (Get-ChildItem $challenge -Force) -or (Get-FileHash $module).Hash -ne $modulesBefore) { throw 'Inconsistent receipt.' }
    if ($AlertCredential) {
        if ($scans[0].ExecutorId -ne 'certificate.offline' -or $processes.HasExited -contains $true -or
            !(Test-Path -LiteralPath "$run\rejected-http01")) { throw 'Missing independent challenge failure.' }
        Write-Output "PASS offline failure scan $($scans[0].Id) operation $($entry.operationId) PID $($service.ProcessId)"
        if ($InterruptAttempt) {
            Stop-Service $worker
            if (!$original.WaitForExit(10000) -or (Get-Service $core).Status -ne 'Stopped' -or
                (Sql 'SELECT COUNT(*) FROM certificate_renewal_attempts') -or
                (Sql 'SELECT operation_id FROM interrupted_attempt') -ne $entry.operationId -or
                $entry.pendingAttempt.maximumAttempts -ne 1) { throw 'Missing attempt checkpoint.' }
            $null = Sql 'DROP TRIGGER interrupt; DROP TABLE interrupted_attempt;'
            Start-Service $worker
            $replacementService = Get-CimInstance Win32_Service -Filter "Name='$worker'"
            if (!$replacementService.ProcessId -or $service.PathName -cne $replacementService.PathName -or
                $service.StartName -ne $replacementService.StartName) { throw 'Wrong replacement worker.' }
            $original = Get-Process -Id $replacementService.ProcessId
            Write-Output "PASS pending attempt, empty history and replacement worker PID $($original.Id)"
        }
        Invoke-RenewalAlertCheck
        return
    }
    if ($VerifyNginx) {
        $replacement = Get-Content -Raw -LiteralPath "$storage\$certificate\current.json" | ConvertFrom-Json
        if ($replacement.version -ceq $initial.version -or $replacement.version -cne $entry.nginxRenewal.version -or
            $entry.nginxRenewal.targets -or ((Test-Path $webLedger) -and (Get-Content -LiteralPath $webLedger -Raw | ConvertFrom-Json)) -or
            (Sql "SELECT count(*) FROM certificate_deployment_records WHERE target_type='nginx'")) {
            throw 'Missing or premature Nginx checkpoint.'
        }
        Assert-NginxListener $initial
    } elseif (!$fixture.WaitForExit(15000) -or $fixture.ExitCode -ne 0 -or !(Select-String -Quiet -Path "$run\fixture.out" -Pattern '^RENEWED [a-f0-9]{32}$')) { throw 'Replacement not verified.' }
    Write-Output "PASS offline renewal scan $($scans[0].Id) operation $($entry.operationId) PID $($service.ProcessId)"
    if ($transferring) {
        Stop-Service $worker
        $encryptionKey = [byte[]]::new(32)
        try {
            $inputStream = [Console]::OpenStandardInput()
            $inputStream.ReadExactly($encryptionKey)
            if (!$RevocationCredential -and $inputStream.ReadByte() -ne -1) { throw 'Expected one binary transfer key.' }
            $index = Get-Content -LiteralPath "$storage\$certificate\current.json" -Raw | ConvertFrom-Json
            if ($index.version -cnotmatch '^[0-9a-f]{32}$' -or $index.lastRenewalAt -eq $null) {
                throw 'No renewed version to export.'
            }
            $chain = "$storage\$certificate\versions\$($index.version)\fullchain.pem"
            $revision = Sql "SELECT revision FROM certificate_records WHERE certificate_id='$certificate' AND status='Active'"
            $pins = @($config.Observability.InstanceId, $TransferTarget.ToString('D'), $certificate,
                $index.version, [string]$revision, $index.fingerprintSha256.Replace(':',''),
                (Get-FileHash -LiteralPath $chain).Hash,
                [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($encryptionKey)))
            $sealed = Export-ReviewedEnvelope 'export' $revision
            # Pebble has no online revocation service. Keep CA and IP validation on this test endpoint.
            $issuingRoot = & curl.exe -fsS --ssl-revoke-best-effort --noproxy '*' --cacert "$run\directory.pem" https://127.0.0.1:15000/roots/0
            if ($LASTEXITCODE -or !$issuingRoot) { throw 'Private CA root unavailable.' }
            $result = @{pins=$pins; bundle=$sealed; trust=($issuingRoot -join "`n")}
            Write-Output ('TRANSFER ' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($result | ConvertTo-Json -Compress))))
            if ($RevocationCredential) {
                # The recipient releases this second key only after verifying the restarted listener.
                [Console]::Out.Flush()
                [Array]::Clear($encryptionKey)
                $inputStream.ReadExactly($encryptionKey)
                $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($encryptionKey))
                if ($inputStream.ReadByte() -ne -1 -or $digest -ceq $pins[7]) { throw 'Expected an independent notice key.' }
                Start-Service $core
                try {
                    Wait-CoreReady
                    Assert-ManagedListener
                    Invoke-SourceRevocation
                } finally { Stop-Service $core }
                $watermark = Sql "SELECT revision FROM certificate_records WHERE certificate_id='$certificate' AND status='Revoked'"
                if ($watermark -le $revision) { throw 'No new revocation revision.' }
                $pins[7] = $digest
                $notice = @{pins=$pins; bundle=(Export-ReviewedEnvelope 'export-revocation' $watermark)}
                Write-Output ('REVOCATION ' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($notice | ConvertTo-Json -Compress))))
            }
        } finally { [Array]::Clear($encryptionKey) }
        return
    }
    if ($ExpiryCredential) {
        $sample = $scans[0].OfflineExpiry
        $replacement = Get-Content -Raw -LiteralPath "$storage\$certificate\current.json" | ConvertFrom-Json
        if ($scans[0].ExecutorId -cne 'certificate.offline' -or $sample.Warning.Count -ne 1 -or
            $sample.Warning[0] -ne $certificate -or $sample.Expired.Count -or
            [datetimeoffset]$sample.At -lt $boundary -or [datetimeoffset]$sample.At -ge [datetimeoffset]$initial.notAfter -or
            $replacement.version -ceq $initial.version -or $replacement.fingerprintSha256 -ceq $initial.fingerprintSha256 -or
            [datetimeoffset]$replacement.notAfter -le [datetimeoffset]::UtcNow.AddDays(1) -or
            !(Select-String -Quiet -Path "$run\fixture.out" -Pattern '^DIRECTORY no ARI$')) {
            throw 'Unexpected offline sample or replacement.'
        }
        Write-Output 'PASS LocalService crossed the one-day threshold, one warning and successful HTTP-01 replacement during Core outage'
    }
    $before = (Get-FileHash $schedule).Hash
    Start-Service $core,RelaxKonOSSubscriptionRefresh,RelaxKonOSTunnelWatch
    Start-Sleep -Seconds 75
    if ($original.HasExited -or (Get-FileHash $schedule).Hash -ne $before -or
        (Sql 'SELECT COUNT(*) FROM certificate_renewal_attempts') -ne 1 -or
        (Invoke-RestMethod -NoProxy -SkipCertificateCheck:$https -Uri ($record.listenUrl + '/healthz') -TimeoutSec 5).status -ne 'healthy') {
        throw 'Failed handback.'
    }
    if ($https) { Assert-ManagedListener }
    if ($ExpiryCredential) {
        $firstProjection = Assert-ExpiryProjection $replacement 1
        Write-Output 'PASS renewed HTTPS leaf, scan-linked warning and recovery after Core handback'
        Restart-Service $core
        Wait-CoreReady
        Assert-ManagedListener
        if ((Assert-ExpiryProjection $replacement 2) -cne $firstProjection) { throw 'Expiry event identity changed.' }
        Write-Output 'PASS same two events and resolved alert after second startup, no duplicate renewal'
    }
    if ($VerifyNginx) {
        Assert-NginxListener $replacement
        $reload = Sql "SELECT d.webserver_operation_id FROM certificate_deployment_records d JOIN nginx_certificate_bindings b ON b.certificate_id=d.certificate_id AND b.instance_id=d.target_name WHERE d.target_type='nginx' AND d.certificate_id='$certificate' AND d.current_version='$($replacement.version)' AND d.last_successful_version=d.current_version AND d.problem_code IS NULL AND d.renewal_operation_id='$($entry.operationId)'"
        $after = @(Get-Content $ledger -Raw | ConvertFrom-Json)
        $operations = @(Get-Content -LiteralPath $webLedger -Raw | ConvertFrom-Json)
        $operation = $operations[0]
        if ($operations.Count -ne 1 -or $operation.state -ne 'succeeded' -or $operation.kind -ne 'reload' -or
            $operation.operationId -ne $reload -or $operation.instanceId -cnotmatch '^[a-f0-9]{32}$' -or
            $operation.idempotencyKey -cne "reload:$($operation.instanceId):certificate-renew:$($certificate):$($replacement.version)" -or
            !$reload -or $after.Count -ne 1 -or $after[0].operationId -ne $entry.operationId -or $after[0].nginxRenewal -or
            !(Select-String -Quiet -Path "$run\fixture.out" -Pattern "^RENEWED $($replacement.version)$")) {
            throw 'Missing Nginx handback receipt.'
        }
        Write-Output "PASS Nginx reload operation $reload"
    }
    Write-Output 'PASS healthy Core without duplicate renewal'
} finally {
    if ($VerifyNginx -and $fixture) {
        New-Item -ItemType File -Path "$run\finish-nginx" | Out-Null
        $finished = $fixture.WaitForExit(25000) -and $fixture.ExitCode -eq 0
    }
    foreach ($process in $processes) {
        if (!$process.HasExited) { $process.Kill(); $process.WaitForExit(10000) | Out-Null }
        $process.Dispose()
    }
    $caKey.Dispose()
    $tlsKey.Dispose()
    if ($VerifyNginx -and $fixture -and (!$finished -or (Test-Path $nginxRoot) -or
        (Get-Service 'RelaxKonOSComponent-Nginx-*' -ErrorAction SilentlyContinue) -or (Sql 'SELECT count(*) FROM nginx_certificate_bindings'))) {
        Write-Warning 'Check fixture exit and Nginx cleanup.'
        $cleanupFailed = $true
    }
    if (Test-Path -LiteralPath $fixtureKey) { Remove-Item -LiteralPath $fixtureKey -Force }
}

if ($cleanupFailed) { throw 'Nginx cleanup failed.' }
