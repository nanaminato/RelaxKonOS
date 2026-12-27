#requires -Version 7.4
#requires -RunAsAdministrator
$engine = 'mysql'
$archivePath = $MySqlArchive
$expectedArchive = 'B96B13299BD0E74DEAF543AE77D7AEA5DAC57BFAE24AE30902D8899912A43382'
$distribution = 'mysql-8.4.13.1-winx64'
$catalogName = 'acceptance'
$tableName = 'sample'

function Initialize-LiveDatabase {
    # Bootstrap the random administrator credential offline, before starting the service.
    $bootstrap = "$work\bootstrap.sql"
    "ALTER USER 'root'@'localhost' IDENTIFIED BY '$dbAdmin';" | Set-Content -LiteralPath $bootstrap -Encoding ascii
    try {
        & "$bin\mysqld.exe" --no-defaults --initialize "--basedir=$work\$distribution" "--datadir=$dbData" "--init-file=$bootstrap" *> "$work\init-log"
        if ($LASTEXITCODE) { throw 'MySQL initialization failed.' }
    } finally { Remove-Item -LiteralPath $bootstrap }
    @('[client]','user=root',"password=$dbAdmin") | Set-Content -LiteralPath "$work\client.ini" -Encoding ascii
}

function Get-LiveServiceCommand {
    $ini = "$work\service.ini"
    $root = $work.Replace('\','/')
    @('[mysqld]',"basedir=$root/$distribution","datadir=$root/cluster",
      "port=$dbPort",'bind-address=127.0.0.1','mysqlx=OFF','skip-log-bin','secure-file-priv=NULL',
      'require-secure-transport=ON',"ssl-cert=$root/cluster/server.crt","ssl-key=$root/cluster/server.key") |
        Set-Content -LiteralPath $ini -Encoding ascii
    # The service SID is assigned after creation. Its configuration is made readable before startup.
    return '"' + $bin + '\mysqld.exe" --defaults-file="' + $ini + '" ' + $dbName
}

function Invoke-LiveSql([string]$Query) {
    $value = $Query | & "$bin\mysql.exe" "--defaults-file=$work\client.ini" --no-login-paths --protocol=TCP --host=127.0.0.1 "--port=$dbPort" --ssl-mode=VERIFY_IDENTITY "--ssl-ca=$work\server.crt" --batch --skip-column-names 2>$null
    if ($LASTEXITCODE) { throw 'MySQL verification failed.' }
    return $value
}

function Initialize-LiveCatalog {
    $id = Invoke-LiveSql 'SELECT @@server_uuid;'
    if ($id -cnotmatch '^[0-9a-f-]{36}$' -or [guid]$id -eq [guid]::Empty) { throw 'Unexpected MySQL identity.' }
    $null = Invoke-LiveSql @"
CREATE DATABASE acceptance;
CREATE TABLE acceptance.sample(n INT);
INSERT INTO acceptance.sample VALUES (292);
CREATE TABLE acceptance.hidden(n INT);
CREATE USER 'rkreader'@'127.0.0.1' IDENTIFIED BY '$dbPassword' REQUIRE SSL;
GRANT SELECT ON acceptance.sample TO 'rkreader'@'127.0.0.1';
"@
    return $id
}

function Assert-LiveDatabase {
    $live = Get-CimInstance Win32_Service -Filter "Name='$dbName'"
    # Windows mysqld runs a service monitor. Its child owns the TCP listener.
    $listeners = @(Get-NetTCPConnection -State Listen -OwningProcess $workerPid)
    $worker = Get-CimInstance Win32_Process -Filter "ProcessId=$workerPid"
    if (!$worker -or $worker.ExecutablePath -ine "$bin\mysqld.exe" -or
        ($workerPid -ne $dbPid -and $worker.ParentProcessId -ne $dbPid)) { throw 'MySQL worker changed.' }
    if ($live.ProcessId -ne $dbPid -or $live.State -ne 'Running' -or $live.StartName -ne 'NT AUTHORITY\NetworkService' -or
        $listeners.Count -ne 1 -or $listeners[0].LocalAddress -ne '127.0.0.1' -or $listeners[0].LocalPort -ne $dbPort -or
        (Invoke-LiveSql 'SELECT @@server_uuid;') -cne $dbIdentity -or
        (Invoke-LiveSql 'SELECT n FROM acceptance.sample;') -ne '292') { throw 'External MySQL service changed.' }
}
