#requires -Version 7.4
#requires -RunAsAdministrator
# Live SQL only inside the independent, authenticated Windows system fixture.
if (!$ConfirmDatabasePurgeAndReinstall -or !$ConfirmMachineChanges -or !$Credential -or
    !(Get-Command Reset-DatabasePlatform -CommandType Function -ErrorAction SilentlyContinue) -or
    ([bool]$PostgreSqlArchive -eq [bool]$MySqlArchive)) {
    throw 'Select exactly one verified database archive.'
}
$tag = [guid]::NewGuid().ToString('N')
$work = Join-Path $env:ProgramData "rksql-$tag"
$dbData = "$work\cluster"
$key = 'HKLM:\SYSTEM\CurrentControlSet\Services\RelaxKonOSServer'
$svc = Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSServer'"
if ($svc.StartName -ne 'NT AUTHORITY\LocalService' -or $svc.PathName -notmatch '^"([^"]+\\RelaxKonOS.Server.exe)" --urls ' -or
    (Get-Item -LiteralPath $key).GetValueNames() -contains 'Environment') { throw 'Unexpected Core configuration.' }
$exe = $Matches[1]
if (!$exe.StartsWith($record.installRoot + '\versions\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected executable.' }
$dbAdmin = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$dbPassword = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$dbCreated = $false
$envChanged = $false
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
$listener.Start()
$dbPort = $listener.LocalEndpoint.Port
$listener.Stop()

if ($MySqlArchive) {
    . "$PSScriptRoot\WindowsMySqlLive.ps1"
} else {
    . "$PSScriptRoot\WindowsPostgreSqlLive.ps1"
}
$apiRoot = "databases/$engine"
$bin = "$work\$distribution\bin"
$dbName = if ($MySqlArchive) { "MySQL-$tag" } else { "PostgreSQL-$tag" }
$trustSettings = @()

function Write-SealedProfile($Binding) {
    # Run the shipped stdin command in the service account's key ring. Only the encrypted result enters configuration.
    $inputFile = "$work\seal.json"
    $item = @{ Binding=$Binding; Login=@{ Host='127.0.0.1'; Port=$dbPort; Database=$catalogName
        Username='rkreader'; Password=$dbPassword; ServerIdentity=$dbIdentity } }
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
    $task = "rksql-seal-$tag"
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
        if (!$raw -or $raw.Contains($dbPassword)) { throw 'Invalid sealed output.' }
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
    if ($rows.items.Count -ne 1 -or $row.displayName -cne "Fixture $dbName ($dbName)" -or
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
        $catalog.items[0].name -cne $tableName -or $catalog.items[0].kind -ne 'table') { throw 'Unexpected catalog.' }
    return $body
}

$null = New-Item -ItemType Directory -Path $work
try {
    $operator = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    & icacls.exe $work /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' '*S-1-5-19:RX' "*${operator}:(OI)(CI)F" | Out-Null
    if ($LASTEXITCODE) { throw 'Private root ACL.' }
    $archive = [IO.File]::OpenRead((Get-Item -LiteralPath $archivePath).FullName)
    try {
        if ((Get-FileHash -InputStream $archive).Hash -ne $expectedArchive) { throw 'Database archive changed.' }
        $archive.Position = 0
        $zip = [IO.Compression.ZipArchive]::new($archive, [IO.Compression.ZipArchiveMode]::Read)
    } catch { $archive.Dispose(); throw }
    try {
        foreach ($entry in $zip.Entries) {
            if (!$entry.Name -or $entry.FullName -cnotmatch "^$([regex]::Escape($distribution))/(bin|share|lib)/") { continue }
            $target = [IO.Path]::GetFullPath((Join-Path $work $entry.FullName))
            if (!$target.StartsWith("$work\$distribution\", [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid tool path.' }
            $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$target)
        }
    } finally { $zip.Dispose() }
    Initialize-LiveDatabase
    $rsa = [Security.Cryptography.RSA]::Create(2048)
    $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new("CN=$tag",$rsa,'SHA256',[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $san = [Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
    $san.AddIpAddress([Net.IPAddress]::Loopback)
    $request.CertificateExtensions.Add($san.Build())
    $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($false,$false,0,$true))
    $purposes = [Security.Cryptography.OidCollection]::new()
    $null = $purposes.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.1'))
    $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($purposes,$true))
    $cert = $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-1),[DateTimeOffset]::UtcNow.AddHours(1))
    $cert.ExportCertificatePem() | Set-Content -LiteralPath "$work\server.crt" -Encoding ascii
    Copy-Item -LiteralPath "$work\server.crt" -Destination "$dbData\server.crt"
    $rsa.ExportRSAPrivateKeyPem() | Set-Content -LiteralPath "$dbData\server.key" -Encoding ascii
    $rsa.Dispose()
    $cert.Dispose()
    & icacls.exe "$work\server.crt" /grant '*S-1-5-19:R' | Out-Null
    if ($LASTEXITCODE) { throw 'Certificate ACL.' }
    $command = Get-LiveServiceCommand
    $null = New-Service -Name $dbName -DisplayName "Fixture $dbName" -StartupType Manual -BinaryPathName $command
    $dbCreated = $true
    & sc.exe config $dbName obj= 'NT AUTHORITY\NetworkService' | Out-Null
    if ($LASTEXITCODE) { throw 'Service account.' }
    & sc.exe sidtype $dbName unrestricted | Out-Null
    if ($LASTEXITCODE) { throw 'Service SID.' }
    foreach ($pair in @(@($work,'RX'),@("$work\$distribution",'(OI)(CI)RX'),@($dbData,'(OI)(CI)M'))) {
        & icacls.exe $pair[0] /grant "NT SERVICE\$($dbName):$($pair[1])" | Out-Null
        if ($LASTEXITCODE) { throw 'Service ACL.' }
    }
    if ($MySqlArchive) {
        & icacls.exe "$work\service.ini" /grant "NT SERVICE\$($dbName):R" | Out-Null
        if ($LASTEXITCODE) { throw 'Configuration ACL.' }
    }
    Start-Service $dbName
    $dbPid = (Get-CimInstance Win32_Service -Filter "Name='$dbName'").ProcessId
    if ($PostgreSqlArchive) {
        $postmaster = Get-Content -LiteralPath "$dbData\postmaster.pid" -First 1
    } else {
        $listener = @(Get-NetTCPConnection -State Listen -LocalPort $dbPort)
        if ($listener.Count -ne 1) { throw 'Expected one SQL listener.' }
        $workerPid = $listener[0].OwningProcess
    }
    $dbIdentity = Initialize-LiveCatalog
    Assert-LiveDatabase
    Write-Output "PASS external Windows $engine service and native SQL marker"
    $scope = $null
    $refresh = Connect-FixtureUser 'Windows native SQL' ([ref]$scope)
    try {
        if ((Get-LiveRow).credentialRef) { throw 'Unexpected automatic grant.' }
        $binding = $scope + @{ Name='fixture'; Engine=$engine; NativeIdentity="windows/$engine/$dbName" }
        $profile = Write-SealedProfile $binding
    } finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }
    $settings = foreach ($field in $profile.Keys) { "DatabaseObservation__Profiles__0__$field=$($profile[$field])" }
    $envChanged = $true
    Restart-DatabaseServer $settings
    $refresh = Connect-FixtureUser 'Windows SQL untrusted'
    try { Test-LiveCatalog -Untrusted }
    finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }
    Write-Output 'PASS LocalService sealed profile, untrusted TLS denied'
    if ($MySqlArchive) {
        $trustSettings = @("DatabaseObservation__Profiles__0__MySqlCaFile=$work\server.crt")
    } else {
        $trustSettings = @("PGSSLROOTCERT=$work\server.crt")
    }
    Restart-DatabaseServer ($settings + $trustSettings)
    $refresh = Connect-FixtureUser 'Windows SQL trusted'
    try {
        $previous = Test-LiveCatalog
        if ($MySqlArchive) {
            $certPath = "$work\server.crt"
            $original = [IO.File]::ReadAllBytes($certPath)
            try {
                Add-Content -LiteralPath $certPath -Value '' -Encoding ascii
                $revised = Get-LiveRow
                if (!$revised.credentialRef -or $revised.credentialRef -eq $previous.credentialRef) { throw 'Stale trust revision.' }
                Invoke-FixtureRequest "$apiRoot/objects" $previous 409
                Set-Content -LiteralPath $certPath -Value 'invalid' -Encoding ascii
                if ((Get-LiveRow).credentialRef) { throw 'Unexpected invalid CA grant.' }
            } finally { [IO.File]::WriteAllBytes($certPath, $original) }
            $previous = Test-LiveCatalog
            Write-Output 'PASS changed trust file invalidated old reference and malformed trust blocked credentials'
        }
    }
    finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }
    Assert-LiveDatabase
    Write-Output 'PASS trusted native SQL returned only the granted table'
    Restart-DatabaseServer @()
    $envChanged = $false
    Reset-DatabasePlatform { Assert-LiveDatabase }
    # Re-supply the old ciphertext to distinguish scope isolation from an absent setting.
    $envChanged = $true
    Restart-DatabaseServer ($settings + $trustSettings)
    $freshScope = $null
    $refresh = Connect-FixtureUser 'Windows SQL fresh' ([ref]$freshScope)
    try {
        if ($freshScope.SubjectId -eq $scope.SubjectId -and $freshScope.WorkspaceId -eq $scope.WorkspaceId) {
            throw 'Unexpected scope reuse.'
        }
        if ((Get-LiveRow).credentialRef) { throw 'Grant carried over.' }
        Invoke-FixtureRequest "$apiRoot/objects" $previous 409
        Assert-LiveDatabase
        Write-Output 'PASS fresh Core ignored old sealed settings and rejected old connection, same SQL PID and marker'
        $profile = Write-SealedProfile ($freshScope + @{ Name='fixture'; Engine=$engine; NativeIdentity="windows/$engine/$dbName" })
    } finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }
    $settings = foreach ($field in $profile.Keys) { "DatabaseObservation__Profiles__0__$field=$($profile[$field])" }
    Restart-DatabaseServer ($settings + $trustSettings)
    $refresh = Connect-FixtureUser 'Windows SQL reauthorized'
    try {
        $null = Test-LiveCatalog
        Assert-LiveDatabase
        Write-Output 'PASS explicit authorization restored only the granted table on the fresh installation'
    } finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }
} finally {
    $configFailure = $null
    try {
        if ($envChanged -and (Get-Item -LiteralPath $key).GetValueNames() -contains 'Environment') {
            Restart-DatabaseServer @()
        }
    } catch { $configFailure = $_ }
    if ($dbCreated) {
        Stop-Service -Name $dbName
        Remove-Service -Name $dbName
    }
    $expected = Join-Path $env:ProgramData "rksql-$tag"
    if ((Resolve-Path -LiteralPath $work).Path -ne $expected -or (Get-Service $dbName -ErrorAction SilentlyContinue) -or
        ((Get-Item -LiteralPath $work).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Uncertain fixture ownership.' }
    Remove-Item -LiteralPath $work -Recurse -Force
    Write-Output 'PASS removed private Windows SQL fixture'
    if ($configFailure) { throw $configFailure }
}
