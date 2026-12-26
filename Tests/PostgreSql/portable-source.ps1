# Run under pwsh in a fresh, private fixture directory with pgsql/ and server/.
param([Parameter(Mandatory)][string]$Target, [int]$Port = 54198)
$ErrorActionPreference = 'Stop'
if ($Target -notmatch '^[1-9][0-9]*/[1-9][0-9]*/[1-9][0-9]*/postgres/rktarget$') { throw 'target' }
if (Test-Path -LiteralPath 'source') { throw 'Use a fresh fixture directory.' }
$root = (New-Item -ItemType Directory -Path 'source').FullName
$bin = (Resolve-Path -LiteralPath 'pgsql/bin').Path
$server = (Resolve-Path -LiteralPath 'server/RelaxKonOS.Server.exe').Path
$admin = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$password = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$key = [Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
$batch = [Guid]::NewGuid().ToString('D')
$fingerprint = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($key))
$env:PGPASSFILE = Join-Path $root 'pgpass'
$env:PGCLIENTENCODING = 'UTF8'
$env:PGREQUIREAUTH = 'scram-sha-256'
$OutputEncoding = [Text.UTF8Encoding]::new($false)
$admin | Set-Content -LiteralPath "$root/admin" -Encoding ascii
"127.0.0.1:$($Port):postgres:postgres:$admin" | Set-Content -LiteralPath $env:PGPASSFILE -Encoding ascii
function Invoke-FixtureSql([string]$Sql) {
    $value = $Sql | & "$bin/psql.exe" -qXAtw -h 127.0.0.1 -p $Port -d postgres -U postgres -v ON_ERROR_STOP=1 2> "$root/psql-error"
    if ($LASTEXITCODE) { throw 'fixture SQL failed' }
    return $value
}
& "$bin/initdb.exe" -D "$root/data" --no-locale --encoding=UTF8 -U postgres --auth=scram-sha-256 --pwfile="$root/admin" *> "$root/init-log"
if ($LASTEXITCODE) { throw 'initdb failed' }
& "$bin/pg_ctl.exe" -D "$root/data" -l "$root/pg-log" -o "-h 127.0.0.1 -p $Port" -w start
if ($LASTEXITCODE) { throw 'pg_ctl start failed' }
try {
    Invoke-FixtureSql @"
CREATE ROLE rksource LOGIN PASSWORD '$password';
GRANT EXECUTE ON FUNCTION pg_catalog.pg_control_system() TO rksource;
GRANT CREATE ON SCHEMA public TO rksource;
SET ROLE rksource;
CREATE TABLE public.items (id integer PRIMARY KEY, note text, raw bytea, price numeric(10,2));
CREATE TABLE public.notes (stamp timestamptz, detail jsonb, live boolean);
INSERT INTO public.items SELECT i, 'transfer-proof-' || i || chr(9) || chr(10) || chr(92) || '測試',
    decode('00ff','hex'), i / 10.0 FROM generate_series(1, 1024) i;
INSERT INTO public.items VALUES (2000, NULL, NULL, NULL);
INSERT INTO public.notes SELECT '2026-01-02 03:04:05+08', '{"n":13}', true FROM generate_series(1, 2);
"@
    $origin = Invoke-FixtureSql @'
SELECT concat_ws('/', system_identifier, d.oid, r.oid, datname, rolname)
FROM pg_control_system(), pg_database d, pg_roles r WHERE datname='postgres' AND rolname='rksource';
'@
    $start = [Diagnostics.ProcessStartInfo]::new($server)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.Environment.Remove('PGPASSFILE') | Out-Null
    foreach ($arg in @('postgresql-transfer','send',$origin,$Target,$batch,$Port,$fingerprint)) {
        $start.ArgumentList.Add($arg)
    }
    $process = [Diagnostics.Process]::Start($start)
    $stream = [IO.File]::Create("$root/bundle.json")
    try {
        $copy = $process.StandardOutput.BaseStream.CopyToAsync($stream)
        $process.StandardInput.BaseStream.Write($key)
        $process.StandardInput.BaseStream.WriteByte($password.Length)
        $process.StandardInput.BaseStream.Write([Text.Encoding]::ASCII.GetBytes($password))
        $process.StandardInput.Close()
        if (!$process.WaitForExit(60000)) { $process.Kill($true); throw 'export timed out' }
        $copy.GetAwaiter().GetResult() | Out-Null
        if ($process.ExitCode -ne 0 -or $stream.Length -lt 1000) { throw 'export failed' }
    } finally { $stream.Dispose(); $process.Dispose() }
    if ([IO.File]::ReadAllText("$root/bundle.json").Contains('transfer-proof-')) { throw 'unsealed data' }
    Invoke-FixtureSql 'DELETE FROM public.items WHERE id=1;'
    if ((Invoke-FixtureSql 'SELECT count(*) FROM public.items;') -ne '1024') { throw 'source drift' }
    [IO.File]::WriteAllBytes("$root/key", $key)
    "$origin $Target $batch $fingerprint" | Set-Content -LiteralPath "$root/args" -Encoding ascii
    "export passed, source changed after snapshot, bundle SHA256 $((Get-FileHash -LiteralPath "$root/bundle.json").Hash)"
} finally {
    & "$bin/pg_ctl.exe" -D "$root/data" -m fast -w stop | Out-Null
    if ($LASTEXITCODE) { throw 'pg_ctl stop failed' }
}
