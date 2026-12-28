"""Real deployment through released Core with an isolated registry, Engine and alert store."""
import datetime
import hashlib
import io
import json
import re
import subprocess
from pathlib import Path
import sqlite3
import tarfile
import time
import uuid


def worker_layer():
    # Ubuntu amd64, fixed entry point. The worker needs no writable host mounts or external network.
    buffer = io.BytesIO()
    with tarfile.open(fileobj=buffer, mode='w', format=tarfile.USTAR_FORMAT) as tar:
        # Ubuntu may supply the Rust implementation with more dependencies than libc.
        linked = subprocess.check_output(['ldd', '/usr/bin/sleep'], text=True, timeout=8)
        assert 'not found' not in linked
        libraries = sorted(set(re.findall(r'(?<!\S)(/[^ ]+) +\(0x', linked)))
        assert '/lib64/ld-linux-x86-64.so.2' in libraries
        for library in libraries:
            assert Path(library).resolve(strict=True).is_relative_to('/usr/lib')
        for source, target in [('/usr/bin/sleep', 'bin/sleep'), *((lib, lib[1:]) for lib in libraries)]:
            body = Path(source).read_bytes()
            info = tarfile.TarInfo(target)
            info.mode, info.size = 0o755, len(body)
            tar.addfile(info, io.BytesIO(body))
    return buffer.getvalue()


def verify(api, docker, restart, data, repository, calls):
    assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
    assert not docker('ps', '-aq') and not docker('image', 'ls', '-q')
    kind = 'deployment.operation_failed'
    prefix = 'application-deployments/'
    database = data/'event-alerts.db'
    ledger = data/'application-deployments/operations.json'

    def events():
        rows = api('event-alerts/events?type=' + kind)['items']
        assert all(r['type'] == kind and not r.get('evidence') for r in rows)
        assert repository not in json.dumps(rows) and 'probe-worker' not in json.dumps(rows)
        return rows

    assert not events() and database.is_file()
    app = api(prefix+'applications', dict(name='probe-worker', sourceKind='image', workloadKind='worker',
              readinessLevel='process', healthCheckPath=None), key=uuid.uuid4().hex)
    aid = str(uuid.UUID(app['id']))
    path = prefix+'applications/'+aid
    print('PASS created image worker via PAM', aid, flush=True)

    def barrier(enable):
        with sqlite3.connect(database) as db:
            if enable:
                db.execute("""CREATE TRIGGER block_deployment_event BEFORE INSERT ON operational_events
                    WHEN NEW.type='deployment.operation_failed'
                    BEGIN SELECT RAISE(ABORT, 'fixture'); END""")
            else:
                db.execute('DROP TRIGGER block_deployment_event')

    def deploy(tag, expected_state):
        barrier(True)
        log = Path('/tmp/service.log')
        offset = log.stat().st_size
        request = dict(confirmed=True, source=dict(imageReference=repository+':'+tag),
                       expectedUpdatedAt=api(path)['application']['updatedAt'])
        key = uuid.uuid4().hex

        def submit():
            return api(path+'/deploy', request, expected=202, key=key)

        operation = str(uuid.UUID(submit()['operationId']))
        until = time.monotonic()+65
        while True:
            result = api(prefix+'operations/'+operation)
            if result['state'].lower() not in ('queued', 'running'):
                break
            assert time.monotonic() < until, 'operation timeout'
            time.sleep(.2)
        print('PASS persisted deployment', operation, result['state'], result.get('problemCode'), flush=True)
        assert result['applicationId'] == aid and result['state'].lower() == expected_state
        assert '/v2/demo/manifests/'+tag in calls
        for _ in range(120):
            messages = log.read_bytes()[offset:]
            if (b'Terminal alert publication failed for DeploymentOperationDto' in messages
                    and b'Terminal alert replay for DeploymentOperationDto' in messages):
                break
            time.sleep(.1)
        else:
            raise AssertionError('missing failed direct and background attempts')
        assert operation not in [row['operationId'] for row in events()]
        snapshot = ledger.stat().st_ino, hashlib.sha256(ledger.read_bytes()).digest(), len(calls)

        def unchanged():
            assert submit() == result and api(prefix+'operations/'+operation) == result
            assert snapshot == (ledger.stat().st_ino, hashlib.sha256(ledger.read_bytes()).digest(), len(calls))
        unchanged()
        return result, unchanged

    def projection(result, count, status):
        until = time.monotonic()+55
        while len(rows := events()) < count:
            assert time.monotonic() < until, 'alert replay timeout'
            time.sleep(.3)
        assert len(rows) == count and rows[0]['operationId'] == result['operationId']
        assert datetime.datetime.fromisoformat(rows[0]['occurredAt']) == datetime.datetime.fromisoformat(result['completedAt'])
        assert rows[0]['outcome'].lower() == ('failed' if status == 'open' else 'recovered')
        alerts = [row for row in api('event-alerts/alerts')['items'] if row['type'] == kind]
        assert len(alerts) == 1 and alerts[0]['occurrenceCount'] == 1 and alerts[0]['status'].lower() == status
        return alerts[0]['alertId'], [r['eventId'] for r in rows]

    failed, unchanged = deploy('absent', 'failed')
    assert not failed['targetRevisionId'] and not failed['targetRevisionNumber']
    assert not docker('ps', '-aq') and not api(path)['revisions']
    pid = restart(lambda: barrier(False))
    incident, first = projection(failed, 1, 'open')
    unchanged()
    print('PASS Core SIGKILL, failed operation replayed once, no registry retry, alert', incident, flush=True)
    succeeded, unchanged = deploy('stable', 'succeeded')
    revision = succeeded['targetRevisionId']
    assert revision and succeeded['targetRevisionNumber'] == 1

    def running():
        view = api(path)
        assert [(r['id'], r['number']) for r in view['revisions']] == [(revision, 1)]
        current_app = view['application']
        assert (current_app['currentRevisionId'], current_app['currentRevisionNumber']) == (revision, 1)
        containers = docker('ps', '-aq', '--no-trunc').splitlines()
        assert len(containers) == 1 and current_app['containerId'] == containers[0]
        current = json.loads(docker('inspect', containers[0]))[0]
        labels = current['Config']['Labels']
        assert labels['relaxkonos.application-id'] == aid and labels['relaxkonos.revision-id'] == revision
        assert labels['relaxkonos.operation-id'] == succeeded['operationId']
        assert current['State']['Running'] and current['RestartCount'] == 0
        assert current['Image'] == docker('image', 'inspect', '--format', '{{.Id}}', repository+':stable')
        return current['Id'], current['State']['Pid'], current['State']['StartedAt']

    original = running()
    barrier(False)
    resolved, both = projection(succeeded, 2, 'resolved')
    assert resolved == incident and both[1:] == first and running() == original
    unchanged()
    print('PASS Core', pid, 'recovered in process, stable revision', revision, 'container', original[0], flush=True)
    assert restart() != pid
    assert projection(succeeded, 2, 'resolved') == (resolved, both)
    assert running() == original
    unchanged()
    print('PASS second Core SIGKILL, unchanged ledger, events', *both, 'requests', len(calls),
          'worker', original[1], original[2], flush=True)
