"""Use real SQLite recovery journals in a private Windows fixture, without installing services."""
import hashlib
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile

repository = Path(__file__).resolve().parents[2]
engine = repository / 'deployment/windows/RelaxKonOSDatabaseRecovery.ps1'


def seed(server):
    main = sqlite3.connect(server / 'relaxkonos.db')
    main.execute('CREATE TABLE marker(id INTEGER)')
    main.close()
    events = sqlite3.connect(server / 'event-alerts.db')
    assert events.execute('PRAGMA journal_mode=WAL').fetchone() == ('wal',)
    events.execute('CREATE TABLE events(id INTEGER)')
    events.execute('PRAGMA wal_checkpoint(TRUNCATE)')
    events.execute('INSERT INTO events VALUES (17)')
    events.commit()
    audit = sqlite3.connect(server / 'security-audit.db')
    assert audit.execute('PRAGMA journal_mode=DELETE').fetchone() == ('delete',)
    audit.execute('PRAGMA cache_size=5')
    audit.execute('CREATE TABLE audit(v INTEGER, payload BLOB)')
    audit.executemany('INSERT INTO audit VALUES (7, zeroblob(3000))', [()] * 180)
    audit.commit()
    audit.execute('BEGIN IMMEDIATE')
    audit.execute('UPDATE audit SET v=99')
    # Simulate abrupt writer termination. Normal close would remove both journals.
    os._exit(0)


def query(path, sql, immutable=False):
    uri = path.as_uri() + ('?immutable=1' if immutable else '?mode=rw')
    db = sqlite3.connect(uri, uri=True)
    try:
        return db.execute(sql).fetchone()[0]
    finally:
        db.close()


def run(shell):
    with tempfile.TemporaryDirectory(prefix='rk-journal-') as temp:
        root = Path(temp)
        server = root / 'server'
        server.mkdir()
        (root / 'deployment').mkdir()
        subprocess.run([sys.executable, __file__, '--seed', str(server)], check=True)
        events = server / 'event-alerts.db'
        audit = server / 'security-audit.db'
        assert query(events, 'SELECT count(*) FROM events', True) == 0
        assert query(audit, 'SELECT count(*) FROM audit WHERE v=99', True) > 0
        (server / 'event-alerts.db-shm').unlink(missing_ok=True)
        journals = [server / 'event-alerts.db-wal', server / 'security-audit.db-journal']
        assert all(path.stat().st_size > 512 for path in journals)
        before = {p: hashlib.sha256(p.read_bytes()).digest() for p in server.iterdir()}
        command = r"""
$ErrorActionPreference = 'Stop'
. $env:RK_CHECK_ENGINE
$root = $env:RK_CHECK_ROOT
$record = [pscustomobject]@{ installationId='journal-test'; retainedIdentitySha256=('A'*64); purgeDatabaseSha256=$null }
Invoke-StoppedDatabaseRecovery $root windowsUser $record -CommitSnapshot {
    param($Digest)
    $record.purgeDatabaseSha256 = $Digest
    return $true
}
$wal = Join-Path $root 'server\event-alerts.db-wal'
$journal = Join-Path $root 'server\security-audit.db-journal'
[IO.File]::Delete($journal)
[IO.File]::WriteAllText($wal,'conflict')
$blocked = $false
try { Invoke-StoppedDatabaseRecovery $root windowsUser $record } catch { $blocked = $true }
if (!$blocked -or [IO.File]::Exists($journal) -or [IO.File]::ReadAllText($wal) -cne 'conflict') {
    throw 'Journal conflict was not isolated.'
}
[IO.File]::Delete($wal)
Invoke-StoppedDatabaseRecovery $root windowsUser $record
"""
        # Let each host find its own built-in modules, even under a PS7 caller.
        env = {k: v for k, v in os.environ.items() if k.upper() != 'PSMODULEPATH'}
        subprocess.run([shell, '-NoProfile', '-NonInteractive', '-Command', command], check=True,
                       env={**env, 'RK_CHECK_ROOT': temp, 'RK_CHECK_ENGINE': str(engine)})
        assert not (root / 'deployment/.purge-sqlite').exists()
        assert before == {p: hashlib.sha256(p.read_bytes()).digest() for p in server.iterdir()}
        assert query(events, 'SELECT id FROM events') == 17
        assert query(audit, 'SELECT count(*) FROM audit WHERE v=7') == 180
        assert all(query(p, 'PRAGMA quick_check') == 'ok' for p in [events, audit, server / 'relaxkonos.db'])
    print(f'PASS {shell} real SQLite WAL commit and 180-row hot journal rollback, conflict, hashes and quick_check')


if __name__ == '__main__':
    if len(sys.argv) == 3 and sys.argv[1] == '--seed':
        seed(Path(sys.argv[2]))
    if sys.platform != 'win32':
        raise SystemExit('Requires Windows NTFS and both PowerShell hosts.')
    for host in ['powershell.exe', 'pwsh.exe']:
        run(host)
