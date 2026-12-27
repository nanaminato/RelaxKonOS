#requires -Version 7.4
#requires -RunAsAdministrator
# Isolated Windows System Mode only. The parent owns the surviving test account.
if (!$ExerciseIdentityRestart -or !$ConfirmMachineChanges -or !$credential -or
    !(Get-Command Initialize-FixtureIdentity -CommandType Function -ErrorAction SilentlyContinue) -or
    $record.installRoot -ne "$env:ProgramFiles\RelaxKonOS" -or $record.version -cnotmatch '^[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}$') {
    throw 'Run through the system service fixture on a disposable installation.'
}
$serverDir = Join-Path $record.installRoot "versions\$($record.version)\server"
$exe = Join-Path $serverDir 'RelaxKonOS.Server.exe'
$database = Join-Path $record.dataRoot 'server\relaxkonos.db'
$report = & $exe auth preflight --database $database
if ($LASTEXITCODE -ne 0 -or ($report -join '').Trim() -cne '[]') { throw 'Expected fresh user database.' }
foreach ($library in 'SQLitePCLRaw.core','SQLitePCLRaw.provider.e_sqlite3','SQLitePCLRaw.batteries_v2','Microsoft.Data.Sqlite') {
    [void][Reflection.Assembly]::LoadFrom("$serverDir\$library.dll")
}
[SQLitePCL.Batteries_V2]::Init()
$helperPid = (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSPrivilegedHelper'").ProcessId
function Restart-IdentityFixture {
    $before = Assert-FixtureServer
    Restart-Service -Name RelaxKonOSServer
    for ($i = 0; $i -lt 100; $i++) {
        Start-Sleep -Milliseconds 300
        try { $current = Assert-FixtureServer } catch { continue }
        if ($current -ne $before -and
            (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSPrivilegedHelper'").ProcessId -eq $helperPid) { return }
    }
    throw 'Core did not recover independently.'
}

function Read-IdentityState([guid]$UserId) {
    $db = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$database;Mode=ReadOnly;Pooling=False")
    try {
        $db.Open()
        $cmd = $db.CreateCommand()
        $cmd.CommandText = @'
SELECT u.PlatformIdentity, u.SecurityVersion, u.IdentityReviewRequired, w.Id, c.Revision,
       (SELECT count(*) FROM authentication_security_events e WHERE e.CanonicalUserId=u.Id
        AND e.ActorKind='ServerStartup' AND e.EventType='CanonicalIdentityMismatch' AND e.ReasonCode='identity-notfound')
  FROM users u JOIN workspaces w ON w.UserId=u.Id JOIN user_login_credentials c ON c.UserId=u.Id
 WHERE u.Id=$id AND c.Alias=$alias AND c.PasswordHash IS NOT NULL
'@
        $null = $cmd.Parameters.AddWithValue('$id',$UserId)
        $null = $cmd.Parameters.AddWithValue('$alias',$aliasName)
        $reader = $cmd.ExecuteReader()
        if (!$reader.Read()) { throw 'Original user, workspace or alias missing.' }
        $result = @{ Sid=$reader.GetString(0); Version=$reader.GetInt64(1); Review=$reader.GetBoolean(2)
            Workspace=$reader.GetGuid(3); Revision=$reader.GetInt64(4); Events=$reader.GetInt32(5) }
        if ($reader.Read()) { throw 'Ambiguous workspace.' }
        return $result
    } finally { $db.Dispose() }
}

function Assert-Review {
    $snapshot = Read-IdentityState $original.user.id
    if (!$snapshot.Review -or $snapshot.Events -ne 1 -or $snapshot.Sid -ne $oldSid -or
        $snapshot.Workspace -ne $prior.Workspace -or $snapshot.Revision -ne $prior.Revision -or
        $snapshot.Version -ne ($prior.Version + 1)) { throw 'Incorrect isolation or repeated revocation.' }
}

function Invoke-AccountLogin([string]$Name, [string]$Password, [int]$Status = 200) {
    $headers.Clear()
    $login = Invoke-FixtureRequest 'auth/login' @{identifier=$Name; password=$Password; clientPlatform='windows'
        deviceName='Identity restart'; clientVersion='1.0.0'} $Status
    if ($Status -eq 200) {
        if (!$login.tokens.accessToken -or !$login.workspace.id -or !$login.user.id) { throw 'Incomplete login.' }
        $headers.Authorization = 'Bearer ' + $login.tokens.accessToken
        return $login
    }
}

$accountName = 'rksmb' + [guid]::NewGuid().ToString('N').Substring(0,12)
$aliasName = 'rkalias' + [guid]::NewGuid().ToString('N').Substring(0,10)
if (Test-Path -LiteralPath "$env:SystemDrive\Users\$accountName") { throw 'Unexpected profile path.' }
function New-IdentityPassword { 'Aa1!' + [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(30)) }
$aliasPassword = New-IdentityPassword
$survivor = Invoke-AccountLogin $credential.UserName $credential.GetNetworkCredential().Password
$account = $null
try {
    $first = ConvertTo-SecureString (New-IdentityPassword) -AsPlainText -Force
    $account = New-LocalUser -Name $accountName -Password $first -AccountExpires (Get-Date).AddMinutes(15)
    $oldSid = $account.SID.Value
    $old = Initialize-FixtureIdentity $account $first
    $original = Invoke-AccountLogin $accountName $old.GetNetworkCredential().Password
    $null = Invoke-FixtureRequest 'auth/me/login-alias' @{ alias=$aliasName; aliasPassword=$aliasPassword
        currentSystemPassword=$old.GetNetworkCredential().Password; expectedRevision=0 } 201
    $viaAlias = Invoke-AccountLogin $aliasName $aliasPassword
    $prior = Read-IdentityState $original.user.id
    if ($prior.Sid -ne $oldSid -or $prior.Workspace -ne $original.workspace.id -or $prior.Events -or $prior.Review -or
        $original.user.id -ne $viaAlias.user.id -or $viaAlias.workspace.id -ne $original.workspace.id) { throw 'Invalid initial binding.' }
    Write-Output 'PASS system and alias logins shared the original Windows SID and workspace'
    Remove-TestIdentity $account
    $account = $null
    Restart-IdentityFixture
    Assert-Review
    Invoke-FixtureRequest 'auth/me' $null 401
    $headers.Clear()
    Invoke-FixtureRequest 'auth/refresh' @{refreshToken=$viaAlias.tokens.refreshToken} 401
    Invoke-AccountLogin $aliasName $aliasPassword 401
    $current = Invoke-AccountLogin $credential.UserName $credential.GetNetworkCredential().Password
    if ($current.user.id -ne $survivor.user.id -or $current.workspace.id -ne $survivor.workspace.id) { throw 'Surviving account changed.' }
    Write-Output 'PASS deleted SID isolated, one audit and version increase, old session and alias denied, other user unchanged'

    $second = ConvertTo-SecureString (New-IdentityPassword) -AsPlainText -Force
    $account = New-LocalUser -Name $accountName -Password $second -AccountExpires (Get-Date).AddMinutes(15)
    if ($account.SID.Value -eq $oldSid) { throw 'Expected a distinct SID.' }
    $replacement = Initialize-FixtureIdentity $account $second
    $newLogin = Invoke-AccountLogin $accountName $replacement.GetNetworkCredential().Password
    if ($newLogin.user.id -eq $original.user.id -or $newLogin.workspace.id -eq $original.workspace.id -or
        (Invoke-FixtureRequest 'auth/me/login-alias').alias) { throw 'Old account data transferred.' }
    Stop-Service -Name RelaxKonOSServer
    try {
        $audit = & $exe auth preflight --database $database | ConvertFrom-Json
        $flagged = @($audit | Where-Object Problem)
        if ($LASTEXITCODE -ne 2 -or $audit.Count -ne 3 -or $flagged.Count -ne 1 -or
            $flagged[0].Problem -cne 'identity-mismatch' -or $flagged[0].UserId -ne $original.user.id) {
            throw 'Offline preflight mixed up the old and new identities.'
        }
        $refusal = '' | & $exe auth recover --database $database --user-id $original.user.id --enable-system-login --remove-alias 2>&1
        if ($LASTEXITCODE -ne 1 -or ($refusal -join '') -notmatch 'Repair and verify the OS account') {
            throw 'Old SID must be rejected before the recovery prompt.'
        }
        Write-Output 'PASS local recovery refused name reuse before confirmation, only old binding flagged by preflight'
    } finally { Start-Service -Name RelaxKonOSServer }
    for ($i = 0; $i -lt 100; $i++) {
        Start-Sleep -Milliseconds 300
        try { $null = Assert-FixtureServer; break } catch {}
    }
    if ($i -eq 100 -or (Get-CimInstance Win32_Service -Filter "Name='RelaxKonOSPrivilegedHelper'").ProcessId -ne $helperPid) {
        throw 'Core unavailable after offline maintenance.'
    }
    $again = Invoke-AccountLogin $accountName $replacement.GetNetworkCredential().Password
    if ($again.user.id -ne $newLogin.user.id -or $again.workspace.id -ne $newLogin.workspace.id) { throw 'New binding changed.' }
    Invoke-AccountLogin $aliasName $aliasPassword 401
    Assert-Review
    Write-Output 'PASS same name, new SID and workspace; second Core restart left old alias isolated and audit unchanged'
} finally {
    $headers.Clear()
    if ($account) { Remove-TestIdentity $account }
    if ($first) { $first.Dispose() }
    if ($second) { $second.Dispose() }
}
