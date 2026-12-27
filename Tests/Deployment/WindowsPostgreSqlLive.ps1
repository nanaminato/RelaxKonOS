#requires -Version 7.4
#requires -RunAsAdministrator
$expectedArchive = 'EAD0BBC27FB678FA24DCF86B738981323042ABD073C744103BF7F3AED23F9A33'
$engine = 'postgresql'
$archivePath = $PostgreSqlArchive
$distribution = 'pgsql'
$catalogName = 'postgres'
$tableName = 'public.acceptance'

function Invoke-LiveSql([string]$Query) {
    $old = $env:PGPASSFILE
    try {
        $env:PGPASSFILE = "$work\pgpass"
        $value = $Query | & "$bin\psql.exe" -qXAtw -h 127.0.0.1 -p $dbPort -d postgres -U postgres -v ON_ERROR_STOP=1 2>$null
        if ($LASTEXITCODE) { throw 'Native verification failed.' }
        return $value
    } finally { $env:PGPASSFILE = $old }
}

function Assert-LiveDatabase {
    $live = Get-CimInstance Win32_Service -Filter "Name='$dbName'"
    if ($live.ProcessId -ne $dbPid -or $live.State -ne 'Running' -or $live.StartName -ne 'NT AUTHORITY\NetworkService' -or
        (Get-Content -LiteralPath "$dbData\postmaster.pid" -First 1) -ne $postmaster -or
        (Invoke-LiveSql 'SELECT n FROM public.acceptance;') -ne '288') { throw 'External database changed.' }
}

function Initialize-LiveDatabase {
    $dbAdmin | Set-Content -LiteralPath "$work\admin" -Encoding ascii
    "127.0.0.1:$($dbPort):postgres:postgres:$dbAdmin" | Set-Content -LiteralPath "$work\pgpass" -Encoding ascii
    & "$bin\initdb.exe" -D $dbData --no-locale --encoding=UTF8 -U postgres --auth=scram-sha-256 --pwfile="$work\admin" *> "$work\init-log"
    if ($LASTEXITCODE) {
        Write-Output "initdb exit $LASTEXITCODE"
        throw 'initdb failed.'
    }
    Remove-Item -LiteralPath "$work\admin"
}

function Get-LiveServiceCommand {
    @("listen_addresses='127.0.0.1'", "port=$dbPort", 'ssl=on') | Add-Content -LiteralPath "$dbData\postgresql.conf" -Encoding ascii
    return (
        '"' + $bin + '\pg_ctl.exe" runservice -N "' + $dbName + '" -D "' + $dbData + '" -w')
}

function Initialize-LiveCatalog {
    $dbIdentity = Invoke-LiveSql 'SELECT system_identifier FROM pg_catalog.pg_control_system();'
    if ($dbIdentity -notmatch '^[1-9][0-9]+$') { throw 'Unexpected server identity.' }
    $null = Invoke-LiveSql @"
CREATE ROLE rkreader LOGIN PASSWORD '$dbPassword';
GRANT EXECUTE ON FUNCTION pg_catalog.pg_control_system() TO rkreader;
CREATE TABLE public.acceptance(n integer);
INSERT INTO public.acceptance VALUES (288);
CREATE TABLE public.hidden(n integer);
GRANT SELECT ON public.acceptance TO rkreader;
"@
    return $dbIdentity
}
