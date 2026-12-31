"""Recovery clients in a temporary XDG journal. No installation or engine."""
import fcntl
import hashlib
import json
import os
from pathlib import Path
import stat
import subprocess
import sys
import tempfile
import uuid


def exercise(launcher):
    assert os.geteuid() != 0
    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        env = dict(os.environ, XDG_STATE_HOME=temp, HOME=temp)
        journal = root / 'relaxkonos-deployment'
        operations = journal / 'operations'
        operations.mkdir(parents=True)
        lock = journal / 'deploy.lock'
        operation = str(uuid.uuid4())
        path = operations / (operation + '.json')
        payload = json.dumps(dict(schemaVersion=1, operationId=operation, kind='uninstall',
                                  options=dict(source='officialStable', mode='linuxUser', network='loopback',
                                               retention='retain', confirmed=True))).encode()
        for folder in ('original', 'reconnect'):
            stage = root / folder
            stage.mkdir(mode=0o700)
            (stage / 'launcher.sh').write_bytes(launcher.read_bytes().replace(b'\r\n', b'\n'))
            (stage / 'request.json').write_bytes(payload)
        digest = path.with_suffix('.digest')
        digest.write_text(hashlib.sha256(payload).hexdigest() + '\n')
        receipt = dict(schemaVersion=1, operationId=operation, installationId=None, kind='uninstall',
                       phase='stopping', state='running', sequence=5, timestampUtc='2026-01-01T00:00:00Z',
                       progress=None, problemCode=None, safeMessage='busy', cancellable=False,
                       startedAtUtc='2026-01-01T00:00:00Z', completedAtUtc=None, result=None, snapshot=None, probe=None)

        def seed(**changes):
            raw = (json.dumps({**receipt, **changes}) + '\n').encode()
            path.write_bytes(raw)
            path.chmod(0o600)
            return raw

        def start(replay=False):
            args = ['original/launcher.sh', '--run'] if replay else ['reconnect/launcher.sh', '--query', operation]
            return subprocess.Popen(['bash', *args], cwd=root, env=env,
                                    stdout=subprocess.PIPE, stderr=subprocess.PIPE, stdin=subprocess.DEVNULL)

        def read(proc, code=0):
            data, error = proc.communicate(timeout=30)
            assert proc.returncode == code, (proc.returncode, error[-160:])
            return data

        def recovered(data):
            item = json.loads(data)
            assert item['phase'] == item['state'] == 'interrupted', 'abandoned uninstall was still running'
            assert item['operationId'] == operation and item['kind'] == 'uninstall'
            assert item['sequence'] == 7 and item['completedAtUtc'] == item['timestampUtc']
            assert item['problemCode'] == 'server-deployment.interrupted'
            assert not item['cancellable'] and item['result'] is None and item['progress'] is None
            assert path.read_bytes() == data and stat.S_IMODE(path.stat().st_mode) == 0o600
            ino = path.stat().st_ino
            assert read(start()) == data == read(start(True)) and ino == path.stat().st_ino

        before = seed()
        assert read(start()) == before and not lock.exists()
        with lock.open('xb') as handle:
            fcntl.flock(handle, fcntl.LOCK_EX)
            assert read(start()) == before == read(start(True)) == path.read_bytes()
        print('PASS missing and busy deployment locks preserved running receipt')
        for i, phase in enumerate(('preflight', 'snapshotting', 'stopping', 'finalizing')):
            seed(phase=phase, cancellable=i < 2)
            recovered(read(start(i % 2 == 0)))
        print('PASS abandoned uninstall in four locked phases, independent query and exact replay')
        for change in (dict(phase='validatingRequest'), dict(phase='acquiringLock'), dict(kind='repair'),
                       dict(phase='completed', state='succeeded'), dict(phase='failed', state='failed')):
            original = seed(**change)
            assert read(start()) == original == path.read_bytes()
        print('PASS pre-lock phases, unrelated actions and recorded terminal states unchanged')
        seed()
        clients = [start() for _ in range(8)]
        replies = [read(client) for client in clients]
        recovered(path.read_bytes())
        for data in replies:
            assert data == path.read_bytes() or json.loads(data) == receipt
        assert not list(operations.glob('*.new'))
        print('PASS eight concurrent readers, one stable interruption, no leftover temporary files')
        before = seed()
        lock.rename(journal / 'real.lock')
        lock.symlink_to(journal / 'real.lock')
        assert not read(start(), 65) and path.read_bytes() == before
        lock.unlink()
        (journal / 'real.lock').rename(lock)
        for data in (b'{}', before.replace(b'{', b'{"sequence":13,', 1), seed(operationId=str(uuid.uuid4())),
                     seed(result={'dataRetained': True}), seed(sequence=2**63 - 2)):
            path.write_bytes(data)
            assert not read(start(), 65) and path.read_bytes() == data
        other = path.with_suffix('.original')
        path.rename(other)
        path.symlink_to(other)
        assert not read(start(), 65) and path.is_symlink()
        print('PASS invalid, duplicate, wrong operation and linked receipts rejected without replacement')


if __name__ == '__main__':
    exercise(Path(sys.argv[1]) if len(sys.argv) == 2 else Path(__file__).resolve().parents[2] / 'deployment/launcher/relaxkonos-deploy.sh')
