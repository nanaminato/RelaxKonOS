"""Check the standalone launcher as a normal user with private XDG state. No engine."""
import fcntl
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import uuid


def check(launcher, mode):
    assert os.geteuid() != 0
    with tempfile.TemporaryDirectory() as temp:
        home = Path(temp)
        env = dict(os.environ, XDG_STATE_HOME=temp, HOME=temp)
        ops = home / 'relaxkonos-deployment' / 'operations'
        ops.mkdir(parents=True)
        script = home / 'launch.sh'
        script.write_bytes(launcher.read_bytes().replace(b'\r\n', b'\n'))
        operation = str(uuid.uuid4())
        receipt = ops / (operation + '.json')
        digest = receipt.with_suffix('.digest')
        events = receipt.with_suffix('.jsonl')

        def request(policy):
            data = dict(schemaVersion=1, operationId=operation, kind='uninstall',
                        options=dict(source='officialStable', network='loopback', mode=mode,
                                     retention=policy, confirmed=True))
            payload = json.dumps(data, separators=(',', ':')).encode()
            (home / 'request.json').write_bytes(payload)
            return hashlib.sha256(payload).hexdigest()

        def start(*args):
            return subprocess.Popen(['bash', str(script), *args], env=env,
                                    stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE)

        def result(proc, *codes):
            stdout, stderr = proc.communicate(timeout=45)
            assert proc.returncode in codes, (proc.returncode, stderr[-160:])
            return json.loads(stdout.splitlines()[-1]) if stdout else {}

        def problem(code):
            reply = result(start(), 2)
            assert reply['problemCode'] == 'server-deployment.' + code, (code, reply['problemCode'], reply['safeMessage'])

        # Block all actions before preflight. Only release for the explicit clear call.
        with (ops.parent / 'deploy.lock').open('xb') as lock:
            fcntl.flock(lock, fcntl.LOCK_EX)
            expected = request('retain')
            problem('write_lock_held')
            before = [p.read_bytes() for p in (receipt, digest, events)]
            assert digest.read_text().strip() == expected
            request('bogus')
            problem('invalid_request')
            request('delete')
            problem('idempotency_conflict')
            assert [p.read_bytes() for p in (receipt, digest, events)] == before, 'Rejected request changed prior evidence'
            print('PASS', mode, 'invalid policy and conflicting retention preserved original receipt and events')
            request('retain')
            assert result(start(), 0) == json.loads(before[0])
            digest.unlink()
            problem('recovery_unknown')
            assert not digest.exists() and receipt.read_bytes() == before[0]
            fcntl.flock(lock, fcntl.LOCK_UN)
            result(start('--clear-operation', operation), 65)
            assert [p.read_bytes() for p in (receipt, events)] == [before[0], before[2]]
            digest.write_bytes(before[1])
            result(start('--clear-operation', operation), 0)
            fcntl.flock(lock, fcntl.LOCK_EX)
            problem('recovery_unknown')
            assert not receipt.exists() and not events.exists() and digest.read_bytes() == before[1]
            print('PASS', mode, 'original replay, lost digest and cleared receipt kept separate')
            operation = str(uuid.uuid4())
            receipt = ops / (operation + '.json')
            digest = receipt.with_suffix('.digest')
            events = receipt.with_suffix('.jsonl')
            expected = request('retain')
            clients = [start() for _ in range(6)]
            try:
                for proc in clients:
                    reply = result(proc, 0, 2)
                    assert reply['operationId'] == operation
                    if reply['state'] == 'running':
                        assert proc.returncode == 0 and reply['phase'] in ('validatingRequest', 'acquiringLock')
                    else:
                        assert reply['problemCode'] in (
                            'server-deployment.write_lock_held', 'server-deployment.recovery_unknown')
            finally:
                for proc in clients:
                    proc.wait(timeout=45)
            assert [json.loads(line)['phase'] for line in events.read_bytes().splitlines()] == [
                'validatingRequest', 'acquiringLock']
            assert json.loads(receipt.read_bytes())['problemCode'] == 'server-deployment.write_lock_held'
            assert digest.read_text().strip() == expected and digest.stat().st_mode & 0o777 == 0o600
            assert not list(ops.glob('*.new'))
            print('PASS', mode, 'six launcher processes, one removal attempt, no engine execution')


if __name__ == '__main__':
    source = Path(sys.argv[1]) if len(sys.argv) == 2 else Path(__file__).resolve().parents[2] / 'deployment/launcher/relaxkonos-deploy.sh'
    for scope in ('linuxUser', 'linuxSystem'):
        check(source, scope)
