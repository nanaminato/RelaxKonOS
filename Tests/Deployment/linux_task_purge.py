"""Exercise a fresh disposable installation with TaskOrchestration --purge-fixtures snapshots."""
import os
from pathlib import Path
import sqlite3
import subprocess
import sys


def verify(fixtures, server, cli, refuse):
    ledger = server/'task-plans.db'
    wal = Path(str(ledger) + '-wal')
    shm = Path(str(ledger) + '-shm')
    for state in ('Queued', 'Running', 'Cancelling', 'NeedsRecovery', 'Cancelled'):
        assert all(not os.path.lexists(path) for path in (ledger, wal, shm, Path(str(ledger) + '-journal')))
        source = fixtures/(state + '.db')
        allowed = state == 'Cancelled'
        db = sqlite3.connect(source.as_uri() + '?immutable=1', uri=True)
        try:
            assert db.execute('PRAGMA user_version').fetchone() == (8,)
            assert db.execute('SELECT sum(pending) FROM task_runs').fetchone() == (int(not allowed),)
        finally:
            db.close()
        payload = source.read_bytes()
        with ledger.open('xb') as stream:
            if os.getuid() == 0:
                os.fchown(stream.fileno(), server.stat().st_uid, server.stat().st_gid)
            os.fchmod(stream.fileno(), 0o600)
            stream.write(payload)
        if not allowed:
            refuse()
        result = subprocess.run([cli, 'check-data-purge', server], capture_output=True, timeout=20)
        assert result.returncode == (0 if allowed else 66), (state, result.returncode)
        assert result.stdout == (b'purge-check-ok\n' if allowed else b'purge-blocked unresolved=tasks.runs\n')
        assert ledger.read_bytes() == payload
        if allowed:
            print('PASS task', state, 'allowed, retained for final purge', flush=True)
            return
        assert not wal.exists() or wal.stat().st_size == 0
        for path in (wal, shm, ledger):
            path.unlink(missing_ok=True)
        print('PASS task', state, 'refused before shutdown with unchanged ledger', flush=True)


if __name__ == '__main__':
    assert os.getuid() != 0
    fixtures, engine, data, state = map(Path, sys.argv[1:])
    pid = (state/'run/server.pid').read_bytes()

    def refuse_user():
        result = subprocess.run([engine, 'uninstall', '--delete-data', '--confirm-delete-data'],
                                capture_output=True, timeout=45)
        assert result.returncode == 66
        assert b'purge-blocked unresolved=tasks.runs. Data was preserved.' in result.stderr.splitlines()
        assert (state/'run/server.pid').read_bytes() == pid
        subprocess.run([engine, 'status'], check=True, timeout=15)

    verify(fixtures, state/'server', data/'server/current/server/RelaxKonOS.Server', refuse_user)
