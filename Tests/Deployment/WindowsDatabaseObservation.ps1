#requires -Version 7.4
#requires -RunAsAdministrator
# The default scenario uses inert service entries. A separate archive enables live SQL.
$ErrorActionPreference = 'Stop'
if (!$ConfirmDatabasePurgeAndReinstall -or !$ConfirmMachineChanges -or !$Credential -or
    !(Get-Command Connect-FixtureUser -CommandType Function -ErrorAction SilentlyContinue) -or
    (Get-Service -Name 'PostgreSQL*','MySQL*','MariaDB*' -ErrorAction SilentlyContinue)) {
    throw 'Run from the authenticated Windows system fixture without existing database services.'
}
function Reset-DatabasePlatform([scriptblock]$VerifyNative) {
    $options = @{ Mode='windowsSystem'; Language='en-US'; NonInteractive=$true; InstallRoot=$record.installRoot
        DataRoot=$record.dataRoot; ExpectedInstallationId=$ExpectedInstallationId }
    $lines = @(& $uninstaller @options -RemoveData -ConfirmRemoveData *>&1 |
        Where-Object { "$_".StartsWith('uninstall-execution ') })
    if ($lines.Count -ne 1) { throw 'Missing purge receipt.' }
    $receipt = "$($lines[0])".Substring('uninstall-execution '.Length) | ConvertFrom-Json
    if (!$receipt.succeeded -or $receipt.failed.Count -or $receipt.completed[-1].targetId -ne 'platform.data' -or
        (Test-Path -LiteralPath $record.installRoot) -or (Test-Path -LiteralPath $record.dataRoot) -or
        (Get-Service -Name 'RelaxKonOS*' -ErrorAction SilentlyContinue)) { throw 'Incomplete purge.' }
    & $VerifyNative
    Write-Output "PASS purge $($receipt.planId) preserved the database fixture."
    & $installer -Mode windowsSystem -Language en-US -NonInteractive -BundlePath $BundlePath -ServerPort $port -NetworkProfile local -CertificateMode none -GuardianEnabled true -AutoStart true *> $null
    $fresh = Get-Content -Raw -LiteralPath "$env:ProgramData\RelaxKonOS\install-state.json" | ConvertFrom-Json
    if (!$fresh.installed -or $fresh.mode -cne 'windowsSystem' -or $fresh.version -cne $record.version -or
        $fresh.installationId -cnotmatch '^rki-[0-9a-f]{32}$' -or $fresh.installationId -eq $ExpectedInstallationId -or
        $fresh.listenUrl -cne $record.listenUrl) { throw 'Unexpected fresh installation.' }
    $null = Assert-FixtureServer
}

if ($PostgreSqlArchive -or $MySqlArchive) {
    $cli = Join-Path $record.installRoot "versions\$($record.version)\server\RelaxKonOS.Server.exe"
    $report = & $cli auth preflight --database (Join-Path $record.dataRoot 'server\relaxkonos.db')
    if ($LASTEXITCODE -ne 0 -or ($report -join '').Trim() -cne '[]') { throw 'Expected a fresh account database.' }
    & "$PSScriptRoot\WindowsDatabaseLive.ps1"
    return
}

$tag = [guid]::NewGuid().ToString('N')
$binary = '"' + "$env:SystemRoot\System32\RK-Inert-$tag.exe" + '"'
$created = [Collections.Generic.List[string]]::new()
$engines = @{ postgresql = @("PostgreSQL-$tag"); mysql = @("MySQL-$tag","MariaDB-$tag") }
$prior = @{}

function Assert-ScmEvidence {
    foreach ($name in $created) {
        $service = Get-CimInstance Win32_Service -Filter "Name='$name'"
        if ($service.State -ne 'Stopped' -or $service.StartMode -ne 'Disabled' -or
            $service.PathName -cne $binary -or $service.DisplayName -cne "Fixture $name") {
            throw 'Fixture SCM entry changed.'
        }
    }
}

function Assert-DatabaseInventory([switch]$AfterPurge) {
    foreach ($engine in $engines.Keys) {
        $root = "databases/$engine"
        $rows = Invoke-FixtureRequest "$root/instances"
        if ($rows.summary.outcome -cne 'complete' -or $rows.items.Count -ne $engines[$engine].Count) {
            throw "Unexpected $engine inventory, outcome $($rows.summary.outcome), count $($rows.items.Count)."
        }
        foreach ($name in $engines[$engine]) {
            $matchesForName = @($rows.items | Where-Object displayName -CEQ "Fixture $name ($name)")
            $row = $matchesForName[0]
            if ($matchesForName.Count -ne 1 -or $row.source -cne 'nativeService' -or $row.serviceState -cne 'stopped' -or
                $row.credentialState -cne 'missing' -or $row.PSObject.Properties.Name -cnotcontains 'credentialRef' -or
                $null -ne $row.credentialRef -or $row.maintenanceEvidence -cne 'none' -or $row.backupState -cne 'none' -or
                $row.testConnection.availability -cne 'denied' -or $row.observeObjects.availability -cne 'denied' -or
                $row.maintenance.availability -cne 'denied' -or $row.instanceRef -cnotmatch '^[0-9A-F]{128}$') {
                throw "Unexpected $engine SCM projection."
            }
            $probe = @{ instanceRef=$row.instanceRef; credentialRef=[guid]::NewGuid().ToString() }
            $reply = Invoke-FixtureRequest "$root/connections/test" $probe
            if ($reply.state -cne 'authRequired' -or $reply.connectionRef -or $reply.identityVerified) {
                throw 'An unavailable service issued a connection.'
            }
            if ($AfterPurge) {
                if ($row.instanceRef -ceq $prior[$name]) { throw 'Instance reference survived purge.' }
                $probe.instanceRef = $prior[$name]
                Invoke-FixtureRequest "$root/connections/test" $probe 409
            } else { $prior[$name] = $row.instanceRef }
        }
    }
    Assert-ScmEvidence
    Write-Output "PASS PostgreSQL, MySQL and MariaDB disabled SCM entries, missing SQL credentials and denied maintenance. Fresh platform $AfterPurge"
}

try {
    $refresh = Connect-FixtureUser 'database discovery'
    try {
        foreach ($engine in $engines.Keys) {
            $empty = Invoke-FixtureRequest "databases/$engine/instances"
            if ($empty.summary.outcome -ne 'complete' -or $null -eq $empty.items -or $empty.items.Count) {
                throw 'Unconfirmed empty database inventory.'
            }
            foreach ($name in $engines[$engine]) {
                New-Service -Name $name -DisplayName "Fixture $name" -StartupType Disabled -BinaryPathName $binary | Out-Null
                $created.Add($name)
            }
        }
        Assert-DatabaseInventory
    } finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }
    if ($initialPid -ne (Assert-FixtureServer)) { throw 'Server changed before purge.' }
    Reset-DatabasePlatform { Assert-ScmEvidence }
    $refresh = Connect-FixtureUser 'database rediscovery'
    try { Assert-DatabaseInventory -AfterPurge }
    finally { Invoke-FixtureRequest 'auth/logout' @{refreshToken=$refresh} 204 }
    Write-Output 'PASS fresh installation identity and three stale database references rejected.'
} finally {
    Assert-ScmEvidence
    foreach ($name in $created) { Remove-Service -Name $name }
    if ($created.Count -and (Get-Service -Name $created.ToArray() -ErrorAction SilentlyContinue)) {
        throw 'Inert service fixture remains.'
    }
}
