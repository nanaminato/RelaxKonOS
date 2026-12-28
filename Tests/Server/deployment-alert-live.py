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


def verify(api, docker, restart, data, repository, calls, env, handoff):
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

    # The fixed sleep entry point stays alive but can never answer an HTTP readiness probe.
    web = dict(name='probe-delayed', workloadKind='web', readinessLevel='http',
               healthCheckPath='/', containerPort=8080, hostPort=18081)
    pending = api(prefix+'applications', dict(web, sourceKind='image'), key=uuid.uuid4().hex)
    delayed = prefix+'applications/'+str(uuid.UUID(pending['id']))
    request = dict(confirmed=True, source=dict(imageReference=repository+':stable'),
                   expectedUpdatedAt=pending['updatedAt'])
    key = uuid.uuid4().hex
    operation = api(delayed+'/deploy', request, expected=202, key=key)['operationId']
    receipt = prefix+'operations/'+str(uuid.UUID(operation))
    until = time.monotonic()+55
    while True:
        result = api(receipt)
        if result['stage'].lower() == 'healthchecking':
            break
        assert result['state'].lower() in ('queued', 'running'), (result['stage'], result.get('problemCode'))
        assert time.monotonic() < until, 'HTTP readiness phase not reached'
        time.sleep(.15)
    assert result['state'].lower() == 'running' and result['targetRevisionNumber'] == 1
    assert 'candidateContainerId' not in result
    entry, = (row for row in json.loads(ledger.read_bytes())['entries'] if row['operation']['operationId'] == operation)
    cid = entry['candidateContainerId']
    assert re.fullmatch('[0-9a-f]{64}', cid)

    def inspect(container):
        return json.loads(docker('inspect', '--type', 'container', container))[0]

    def identity(container):
        item = inspect(container)
        assert item['State']['Running'] and item['RestartCount'] == 0
        return item['Id'], item['State']['Pid'], item['State']['StartedAt']

    source = inspect(cid)
    candidate = identity(cid)
    name = source['Name'].lstrip('/')
    labels = source['Config']['Labels']
    assert labels['relaxkonos.application-id'] == pending['id']
    assert labels['relaxkonos.operation-id'] == operation
    assert labels['relaxkonos.revision-id'] == result['targetRevisionId']
    requests = len(calls)
    print('PASS health check in progress', operation, result['targetRevisionId'], 'candidate', cid, flush=True)

    def substitute():
        docker('rename', cid, 'rk-original-away')
        args = ['create', '--name', name, '--network=none', '--pull=never']
        for label, value in labels.items():
            args.extend(['--label', label+'='+value])
        substitute.id = docker(*args, source['Image'])
        docker('start', substitute.id)
        replacement = inspect(name)
        assert replacement['Id'] == substitute.id != cid and replacement['Image'] == source['Image']
        assert replacement['Config']['Labels'] == labels
        substitute.identity = identity(substitute.id)

    def check_recovery(code):
        current = api(receipt)
        assert current['state'].lower() == 'interrupted', (current['state'], current.get('problemCode'))
        assert current['recoveryProblemCode'] == 'application-deployment.'+code, current.get('recoveryProblemCode')
        assert all(current[field] == result[field] for field in ('operationId', 'targetRevisionId', 'targetRevisionNumber'))
        assert api(delayed+'/deploy', request, expected=202, key=key) == current
        assert identity(substitute.id) == substitute.identity and identity(original[0]) == original
        assert len(calls) == requests and projection(succeeded, 2, 'resolved') == (resolved, both)
        return current

    def edit_definition(expected):
        update = dict(web, name='probe-edited', expectedUpdatedAt=api(delayed)['application']['updatedAt'])
        api(delayed, update, expected=expected, method='PUT', key=uuid.uuid4().hex)

    restart(substitute)
    held = check_recovery('candidate_unverified')
    assert identity(cid) == candidate
    api(delayed+'/deploy', request, expected=409, key=uuid.uuid4().hex)
    edit_definition(409)
    print('PASS same name, labels and image held; mutations refused; replacement', substitute.id, flush=True)
    snapshot = ledger.stat().st_ino, hashlib.sha256(ledger.read_bytes()).digest()
    restart(lambda: docker('rename', substitute.id, 'rk-decoy-away'))
    assert check_recovery('candidate_unverified') == held and identity(cid) == candidate
    assert snapshot == (ledger.stat().st_ino, hashlib.sha256(ledger.read_bytes()).digest())
    print('PASS missing name with renamed original still held, ledger unchanged', flush=True)
    restart(lambda: docker('rename', cid, name))
    check_recovery('orphaned_resources')
    assert set(docker('ps', '-aq', '--no-trunc').splitlines()) == {original[0], substitute.id}
    edit_definition(200)
    assert api(delayed)['application']['name'] == 'probe-edited'
    print('PASS only original removed, definition editable, replacement and worker unchanged, requests', requests, flush=True)

    # Hold the real CLI between container creation and returning stdout. Only this private
    # Core uses the gate. The test driver talks directly to /usr/bin/docker throughout.
    gate = Path('/opt/create-gate')
    gate.write_text("""#!/bin/sh
set -eu
if [ "$1" != create ]; then exec /usr/bin/docker "$@"; fi
/usr/bin/docker "$@" >/tmp/rk-create-output
touch /tmp/rk-created
while [ ! -e /tmp/rk-return ]; do sleep 0.05; done
cat /tmp/rk-create-output
""")
    gate.chmod(0o755)
    env['DockerEngine__ExecutablePath'] = str(gate)
    restart()
    third = api(prefix+'applications', dict(name='probe-create', sourceKind='image', workloadKind='worker',
                readinessLevel='process', healthCheckPath=None), key=uuid.uuid4().hex)
    create_path = prefix+'applications/'+str(uuid.UUID(third['id']))+'/deploy'
    body = dict(confirmed=True, source=dict(imageReference=repository+':stable'), expectedUpdatedAt=third['updatedAt'])
    create_key = uuid.uuid4().hex
    create_id = api(create_path, body, expected=202, key=create_key)['operationId']
    check = prefix+'operations/'+str(uuid.UUID(create_id))
    until = time.monotonic()+50
    try:
        while not Path('/tmp/rk-created').exists():
            phase = api(check)
            assert phase['state'].lower() in ('queued', 'running'), (phase['stage'], phase.get('problemCode'))
            assert time.monotonic() < until, 'Docker create not observed'
            time.sleep(.1)
        actual = Path('/tmp/rk-create-output').read_text().strip()
        assert re.fullmatch('[0-9a-f]{64}', actual)
        first_view = inspect(actual)
        first_name = first_view['Name'].lstrip('/')
        first_labels = first_view['Config']['Labels']
        assert first_labels['relaxkonos.operation-id'] == create_id
        docker('rename', actual, 'rk-before-inspect')
        args = ['create', '--name', first_name, '--network=none', '--pull=never']
        for label, value in first_labels.items():
            args.extend(['--label', label+'='+value])
        other = docker(*args, first_view['Image'])
        assert other != actual and inspect(first_name)['Config']['Labels'] == first_labels
        baseline = len(calls)
    finally:
        Path('/tmp/rk-return').touch()

    def never_started(container):
        state = inspect(container)['State']
        assert state['Status'] == 'created' and state['Pid'] == 0 and state['StartedAt'].startswith('0001-')

    until = time.monotonic()+15
    while (before := api(check))['state'].lower() in ('queued', 'running'):
        assert time.monotonic() < until
        time.sleep(.1)
    assert before['state'].lower() == 'interrupted', (before['state'], before.get('problemCode'))
    assert before['recoveryProblemCode'] == 'application-deployment.candidate_unverified'
    row, = (e for e in json.loads(ledger.read_bytes())['entries'] if e['operation']['operationId'] == create_id)
    assert row['candidateContainerId'] == actual
    never_started(actual)
    never_started(other)
    print('PASS replaced before first inspection', create_id, 'original', actual, 'replacement', other, flush=True)
    del env['DockerEngine__ExecutablePath']
    restart()
    assert api(check) == before and api(create_path, body, expected=202, key=create_key) == before
    api(create_path, body, expected=409, key=uuid.uuid4().hex)
    never_started(actual)
    never_started(other)

    def restore_created():
        docker('rename', other, 'rk-before-inspect-decoy')
        docker('rename', actual, first_name)

    restart(restore_created)
    assert api(check)['recoveryProblemCode'] == 'application-deployment.orphaned_resources'
    never_started(other)
    assert set(docker('ps', '-aq', '--no-trunc').splitlines()) == {original[0], substitute.id, other}
    assert identity(substitute.id) == substitute.identity and identity(original[0]) == original
    assert len(calls) == baseline and projection(succeeded, 2, 'resolved') == (resolved, both)
    print('PASS create receipt preserved, neither started, only original removed, requests', baseline, flush=True)
