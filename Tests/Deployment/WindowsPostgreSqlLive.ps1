#requires -Version 7.4
#requires -RunAsAdministrator
# Only from the disposable Windows system fixture, using the pinned PostgreSQL 18.7 Windows ZIP.
$expectedArchive = 'EAD0BBC27FB678FA24DCF86B738981323042ABD073C744103BF7F3AED23F9A33'
if (!$ConfirmDatabasePurgeAndReinstall -or !$ConfirmMachineChanges -or !$Credential -or
    !(Get-Command Reset-DatabasePlatform -CommandType Function -ErrorAction SilentlyContinue) -or
    !$PostgreSqlArchive) {
    throw 'Expected the authenticated system test and verified PostgreSQL tools.'
}
$tag = [guid]::NewGuid().ToString('N')
$pgName = "PostgreSQL-$tag"
$work = Join-Path $env:ProgramData "rkpg-$tag"
$bin = "$work\pgsql\bin"
$pgData = "$work\cluster"
$key = 'HKLM:\SYSTEM\CurrentControlSet\Services\RelaxKonOSServer'
$svc = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'"
if ($svc.StartName -ne 'NT AUTHORITY\LocalService' -or $svc.PathName -notmatch '^"([^"]+\\RelaxKonOS.Server.exe)" --urls ' -or
    (Get-Item -LiteralPath $key).GetValueNames() -contains 'Environment') { throw 'Unexpected Core configuration.' }
$exe = $Matches[1]
if (!$exe.StartsWith($record.installRoot + '\versions\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected executable.' }
$pgAdmin = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$pgPassword = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$pgCreated = $false
$envChanged = $false
$apiRoot = 'databases/postgresql'
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
$listener.Start()
$pgPort = $listener.LocalEndpoint.Port
$listener.Stop()

function Invoke-LiveSql([string]$Query) {
    $old = $env:PGPASSFILE
    try {
        $env:PGPASSFILE = "$work\pgpass"
        $value = $Query | & "$bin\psql.exe" -qXAtw -h 127.0.0.1 -p $pgPort -d postgres -U postgres -v ON_ERROR_STOP=1 2>$null
        if ($LASTEXITCODE) { throw 'Native verification failed.' }
        return $value
    } finally { $env:PGPASSFILE = $old }
}

function Assert-LivePostgreSql {
    $live = Get-CimInstance Win32_Service -Filter "Name='$pgName'"
    if ($live.ProcessId -ne $pgPid -or $live.State -ne 'Running' -or $live.StartName -ne 'NT AUTHORITY\NetworkService' -or
        (Get-Content -LiteralPath "$pgData\postmaster.pid" -First 1) -ne $postmaster -or
        (Invoke-LiveSql 'SELECT n FROM public.acceptance;') -ne '288') { throw 'External database changed.' }
}

function Write-SealedProfile($Binding) {
    # Run the shipped stdin command in the service account's key ring. Only the encrypted result enters configuration.
    $inputFile = "$work\seal.json"
    $item = @{ Binding=$Binding; Login=@{ Host='127.0.0.1'; Port=$pgPort; Database='postgres'
        Username='rkreader'; Password=$pgPassword; ServerIdentity=$pgIdentity } }
    $item | ConvertTo-Json -Depth 4 -Compress | Set-Content -LiteralPath $inputFile -Encoding utf8NoBOM
    & icacls.exe $inputFile /grant '*S-1-5-19:R' | Out-Null
    if ($LASTEXITCODE) { throw 'Input ACL.' }
    $resultFile = "$work\sealed.json"
    $null = New-Item -ItemType File -Path $resultFile
    $errorFile = "$work\seal-error"
    $null = New-Item -ItemType File -Path $errorFile
    & icacls.exe $errorFile /grant '*S-1-5-19:M' | Out-Null
    if ($LASTEXITCODE) { throw 'Diagnostics ACL.' }
    & icacls.exe $resultFile /grant '*S-1-5-19:M' | Out-Null
    if ($LASTEXITCODE) { throw 'Output ACL.' }
    $task = "rkpg-seal-$tag"
    $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\cmd.exe" -WorkingDirectory $work -Argument (
        '/d /s /c ""' + $exe + '" database-observation-seal 2> seal-error < seal.json > sealed.json"')
    $principal = New-ScheduledTaskPrincipal -UserId 'S-1-5-19' -LogonType ServiceAccount
    $null = Register-ScheduledTask -TaskName $task -Principal $principal -Action $action
    try {
        Start-ScheduledTask -TaskName $task
        for ($i=0; $i -lt 100; $i++) {
            Start-Sleep -Milliseconds 250
            $info = Get-ScheduledTaskInfo -TaskName $task
            if ($info.LastRunTime.Year -gt 2000 -and (Get-ScheduledTask -TaskName $task).State -eq 'Ready') { break }
        }
        if ($i -eq 100 -or $info.LastTaskResult) {
            throw "Seal exit $($info.LastTaskResult)"
        }
        $raw = Get-Content -LiteralPath $resultFile -Raw
        if (!$raw -or $raw.Contains($pgPassword)) { throw 'Invalid sealed output.' }
        $profile = $raw | ConvertFrom-Json -AsHashtable
        if (!$profile.Protected -or $profile.SubjectId -ne $Binding.SubjectId) { throw 'Incorrect profile.' }
        return $profile
    } finally {
        if ((Get-ScheduledTask -TaskName $task).State -eq 'Running') { Stop-ScheduledTask -TaskName $task }
        Unregister-ScheduledTask -TaskName $task -Confirm:$false
        Remove-Item -LiteralPath $inputFile,$resultFile,$errorFile
    }
}

function Restart-DatabaseServer([string[]]$Settings) {
    Stop-Service RelaxKonOSServer
    if ($Settings) {
        $null = New-ItemProperty -LiteralPath $key -Name Environment -PropertyType MultiString -Value $Settings -Force
    } else {
        Remove-ItemProperty -LiteralPath $key -Name Environment
    }
    Start-Service RelaxKonOSServer
    for ($i=0; $i -lt 80; $i++) {
        Start-Sleep -Milliseconds 250
        try { $null = Assert-FixtureServer; return } catch {}
    }
    throw 'Core unavailable after configuration.'
}

function Get-LiveRow {
    $rows = Invoke-FixtureRequest "$apiRoot/instances"
    $row = $rows.items[0]
    if ($rows.items.Count -ne 1 -or $row.displayName -cne "Fixture $pgName ($pgName)" -or
        $row.serviceState -ne 'running' -or $row.maintenance.availability -ne 'denied' -or
        $row.source -ne 'nativeService') { throw 'Unexpected running inventory.' }
    return $row
}

function Test-LiveCatalog([switch]$Untrusted) {
    $row = Get-LiveRow
    if (!$row.credentialRef) { throw "Credential state $($row.credentialState)" }
    $body = @{instanceRef=$row.instanceRef; credentialRef=$row.credentialRef}
    $probe = Invoke-FixtureRequest "$apiRoot/connections/test" $body
    if ($Untrusted) {
        if ($probe.state -ne 'failed' -or $probe.connectionRef -or $probe.identityVerified) { throw 'Expected TLS refusal.' }
        return
    }
    if (!$probe.connectionRef -or !$probe.identityVerified) { throw "Connection state $($probe.state)" }
    $body.connectionRef = $probe.connectionRef
    $catalog = (Invoke-FixtureRequest "$apiRoot/objects" $body).objects
    if ($catalog.summary.outcome -ne 'complete' -or $catalog.items.Count -ne 1 -or
        $catalog.items[0].name -cne 'public.acceptance' -or $catalog.items[0].kind -ne 'table') { throw 'Unexpected catalog.' }
    return $body
}

$null = New-Item -ItemType Directory -Path $work
try {
    $operator = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    & icacls.exe $work /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' '*S-1-5-19:RX' "*${operator}:(OI)(CI)F" | Out-Null
    if ($LASTEXITCODE) { throw 'Private root ACL.' }
    $archive = [IO.File]::OpenRead((Get-Item -LiteralPath $PostgreSqlArchive).FullName)
    try {
        if ((Get-FileHash -InputStream $archive).Hash -ne $expectedArchive) { throw 'PostgreSQL archive changed.' }
        $archive.Position = 0
        $zip = [IO.Compression.ZipArchive]::new($archive, [IO.Compression.ZipArchiveMode]::Read)
    } catch { $archive.Dispose(); throw }
    try {
        foreach ($entry in $zip.Entries) {
            if (!$entry.Name -or $entry.FullName -cnotmatch '^pgsql/(bin|share|lib)/') { continue }
            $target = [IO.Path]::GetFullPath((Join-Path $work $entry.FullName))
            if (!$target.StartsWith("$work\pgsql\", [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid tool path.' }
            $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$target)
        }
    } finally { $zip.Dispose() }
    $pgAdmin | Set-Content -LiteralPath "$work\admin" -Encoding ascii
    "127.0.0.1:$($pgPort):postgres:postgres:$pgAdmin" | Set-Content -LiteralPath "$work\pgpass" -Encoding ascii
    & "$bin\initdb.exe" -D $pgData --no-locale --encoding=UTF8 -U postgres --auth=scram-sha-256 --pwfile="$work\admin" *> "$work\init-log"
    if ($LASTEXITCODE) {
        Write-Output "initdb exit $LASTEXITCODE"
        throw 'initdb failed.'
    }
    Remove-Item -LiteralPath "$work\admin"
    $rsa = [Security.Cryptography.RSA]::Create(2048)
    $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new("CN=$tag",$rsa,'SHA256',[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $san = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
    $san.AddIpAddress([Net.IPAddress]::Loopback)
    $request.CertificateExtensions.Add($san.Build())
    $cert = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-1),[DateTimeOffset]::UtcNow.AddHours(1))
    $cert.ExportCertificatePem() | Set-Content -LiteralPath "$work\server.crt" -Encoding ascii
    Copy-Item -LiteralPath "$work\server.crt" -Destination "$pgData\server.crt"
    $rsa.ExportRSAPrivateKeyPem() | Set-Content -LiteralPath "$pgData\server.key" -Encoding ascii
    $rsa.Dispose()
    $cert.Dispose()
    & icacls.exe "$work\server.crt" /grant '*S-1-5-19:R' | Out-Null
    if ($LASTEXITCODE) { throw 'Certificate ACL.' }
    @("listen_addresses='127.0.0.1'", "port=$pgPort", 'ssl=on') | Add-Content -LiteralPath "$pgData\postgresql.conf" -Encoding ascii
    $null = New-Service -Name $pgName -DisplayName "Fixture $pgName" -StartupType Manual -BinaryPathName (
        '"' + $bin + '\pg_ctl.exe" runservice -N "' + $pgName + '" -D "' + $pgData + '" -w')
    $pgCreated = $true
    & sc.exe config $pgName obj= 'NT AUTHORITY\NetworkService' | Out-Null
    if ($LASTEXITCODE) { throw 'Service account.' }
    & sc.exe sidtype $pgName unrestricted | Out-Null
    if ($LASTEXITCODE) { throw 'Service SID.' }
    foreach ($pair in @(@($work,'RX'),@("$work\pgsql",'(OI)(CI)RX'),@($pgData,'(OI)(CI)M'))) {
        & icacls.exe $pair[0] /grant "NT SERVICE\$($pgName):$($pair[1])" | Out-Null
        if ($LASTEXITCODE) { throw 'Service ACL.' }
    }
    Start-Service $pgName
    $pgPid = (Get-CimInstance Win32_Service -Filter "Name='$pgName'").ProcessId
    $postmaster = Get-Content -LiteralPath "$pgData\postmaster.pid" -First 1
    $pgIdentity = Invoke-LiveSql 'SELECT system_identifier FROM pg_catalog.pg_control_system();'
    if ($pgIdentity -notmatch '^[1-9][0-9]+$') { throw 'Unexpected server identity.' }
    $null = Invoke-LiveSql @"
CREATE ROLE rkreader LOGIN PASSWORD '$pgPassword';
GRANT EXECUTE ON FUNCTION pg_catalog.pg_control_system() TO rkreader;
CREATE TABLE public.acceptance(n integer);
INSERT INTO public.acceptance VALUES (288);
CREATE TABLE public.hidden(n integer);
GRANT SELECT ON public.acceptance TO rkreader;
"@
    Assert-LivePostgreSql
    Write-Output 'PASS external Windows PostgreSQL service and native SQL marker'
    $scope = $null
    $refresh = Connect-FixtureUser 'Windows native SQL' ([ref]$scope)
    try {
        if ((Get-LiveRow).credentialRef) { throw 'Unexpected automatic grant.' }
        $binding = $scope + @{ Name='fixture'; Engine='postgresql'; NativeIdentity="windows/postgresql/$pgName" }
        $profile = Write-SealedProfile $binding
    } finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }
    $settings = foreach ($field in $profile.Keys) { "DatabaseObservation__Profiles__0__$field=$($profile[$field])" }
    $envChanged = $true
    Restart-DatabaseServer $settings
    $refresh = Connect-FixtureUser 'Windows SQL untrusted'
    try { Test-LiveCatalog -Untrusted }
    finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }
    Write-Output 'PASS LocalService sealed profile, untrusted TLS denied'
    Restart-DatabaseServer ($settings + "PGSSLROOTCERT=$work\server.crt")
    $refresh = Connect-FixtureUser 'Windows SQL trusted'
    try { $previous = Test-LiveCatalog }
    finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }
    Assert-LivePostgreSql
    Write-Output 'PASS trusted native SQL returned only the granted table'
    Restart-DatabaseServer @()
    $envChanged = $false
    Reset-DatabasePlatform { Assert-LivePostgreSql }
    # Re-supply the old ciphertext to distinguish scope isolation from an absent setting.
    $envChanged = $true
    Restart-DatabaseServer ($settings + "PGSSLROOTCERT=$work\server.crt")
    $freshScope = $null
    $refresh = Connect-FixtureUser 'Windows SQL fresh' ([ref]$freshScope)
    try {
        if ($freshScope.SubjectId -eq $scope.SubjectId -and $freshScope.WorkspaceId -eq $scope.WorkspaceId) {
            throw 'Unexpected scope reuse.'
        }
        if ((Get-LiveRow).credentialRef) { throw 'Grant carried over.' }
        Invoke-FixtureRequest "$apiRoot/objects" $previous 409
        Assert-LivePostgreSql
        Write-Output 'PASS fresh Core ignored old sealed settings and rejected old connection, same PostgreSQL PID and marker'
        $profile = Write-SealedProfile ($freshScope + @{ Name='fixture'; Engine='postgresql'; NativeIdentity="windows/postgresql/$pgName" })
    } finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }
    $settings = foreach ($field in $profile.Keys) { "DatabaseObservation__Profiles__0__$field=$($profile[$field])" }
    Restart-DatabaseServer ($settings + "PGSSLROOTCERT=$work\server.crt")
    $refresh = Connect-FixtureUser 'Windows SQL reauthorized'
    try {
        $null = Test-LiveCatalog
        Assert-LivePostgreSql
        Write-Output 'PASS explicit authorization restored only the granted table on the fresh installation'
    } finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }
} finally {
    $configFailure = $null
    try {
        if ($envChanged -and (Get-Item -LiteralPath $key).GetValueNames() -contains 'Environment') {
            Restart-DatabaseServer @()
        }
    } catch { $configFailure = $_ }
    if ($pgCreated) {
        Stop-Service -Name $pgName
        Remove-Service -Name $pgName
    }
    $expected = Join-Path $env:ProgramData "rkpg-$tag"
    if ((Resolve-Path -LiteralPath $work).Path -ne $expected -or (Get-Service $pgName -ErrorAction SilentlyContinue) -or
        ((Get-Item -LiteralPath $work).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Uncertain fixture ownership.' }
    Remove-Item -LiteralPath $work -Recurse -Force
    Write-Output 'PASS removed private Windows PostgreSQL fixture'
    if ($configFailure) { throw $configFailure }
}
