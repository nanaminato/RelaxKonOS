"""Exercise a deployed HTTP application and a retained, integrated system Nginx in private nspawn."""
import base64
from contextlib import contextmanager
from concurrent.futures import ThreadPoolExecutor
from threading import Event
import secrets
import signal
import hashlib
import http.client
import io
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tarfile
import time
import uuid


include = Path('/etc/nginx/conf.d')
sites = include/'relaxkonos.d'
metadata = sites/'sites.json'
site = sites/'probe.conf'
instance = hashlib.sha256(b'/usr/sbin/nginx').hexdigest()[:32]
entrypoint = ['/usr/bin/python3', '-IS', '-c', '''
import _socket as sock
s = sock.socket()
s.bind(('0.0.0.0', 8080))
s.listen()
while True:
    fd, _ = s._accept()
    c = sock.socket(fileno=fd)
    try:
        if c.recv(8192):
            c.sendall(b'HTTP/1.1 200 OK\\r\\nContent-Length: 10\\r\\nConnection: close\\r\\n\\r\\nprobe-live')
    except OSError:
        pass
    finally:
        c.close()
''']


def worker_layer():
    # Package only the isolated interpreter, its encodings, socket extension and required libraries.
    import _socket
    lib = Path('/usr/lib')/('python%d.%d' % sys.version_info[:2])
    paths = [Path('/usr/bin/python3')]
    if hasattr(_socket, '__file__'):
        paths.append(Path(_socket.__file__))
    for program in paths.copy():
        linked = subprocess.check_output(['ldd', program], text=True, timeout=8)
        assert 'not found' not in linked
        for library in re.findall(r'(?<!\S)(/[^ ]+) +\(0x', linked):
            assert Path(library).resolve(strict=True).is_relative_to('/usr/lib')
            paths.append(Path(library))
    paths.extend((lib/'encodings').glob('*.py'))
    paths.extend(p for p in lib.glob('*.py') if p.is_file() and not p.is_symlink())
    buffer = io.BytesIO()
    with tarfile.open(fileobj=buffer, mode='w', format=tarfile.USTAR_FORMAT) as tar:
        for source in sorted(set(paths)):
            body = source.read_bytes()
            info = tarfile.TarInfo(str(source)[1:])
            info.mode, info.size = 0o755, len(body)
            tar.addfile(info, io.BytesIO(body))
    return buffer.getvalue()


def configure(env):
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    env['Modules__WebServer__Enabled'] = 'true'
    profile = Path('/opt/deployment-profile')
    retained = Path('/opt/retained-deployment-secrets')
    for directory in (profile, retained):
        directory.mkdir(mode=0o700)
        os.chown(directory, 1101, 1101)
    env.update(HOME=str(profile), ApplicationDeployments__SecretDirectory=str(retained),
               BackupRecovery__KeyEncryptionKeyBase64=base64.b64encode(secrets.token_bytes(32)).decode())
    sites.mkdir(parents=True)
    Path('/var/lib/nginx').mkdir()
    Path('/var/log/nginx').mkdir()
    Path('/etc/nginx/nginx.conf').write_text('''user nobody nogroup;
worker_processes 1;
pid /run/nginx.pid;
events {}
http {
    access_log off;
    include /etc/nginx/conf.d/*.conf;
}
''')
    (include/'relaxkonos.conf').write_text('''# Managed by RelaxKonOS. Do not edit.
# RelaxKonOS-owned Nginx integration anchor.
include /etc/nginx/conf.d/relaxkonos.d/*.conf;
''')
    (include/'control.conf').write_text('''server {
    listen 18082;
    server_name control.test;
    location / { return 200 "retained"; }
}
''')
    metadata.write_text(json.dumps([dict(id='probe', serverId=instance, name='probe',
        bindings=[dict(domain='probe.test', port=18080)], updatedAt='2026-01-01T00:00:00Z',
        routes=[dict(path='/prior/', upstream='http://127.0.0.1:18082')])]))
    site.write_text('''# Managed by RelaxKonOS. Site: probe
server {
    listen 18080;
    server_name probe.test;
    location ^~ /prior/ {
        proxy_pass http://127.0.0.1:18082;
        proxy_http_version 1.1;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection "upgrade";
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
    }
    location / { return 404; }
}
''')
    for path in (sites, site, metadata):
        os.chown(path, 1101, 1101)
    subprocess.run(['systemctl', 'start', 'nginx'], check=True, timeout=10)


def probe(path, body):
    connection = http.client.HTTPConnection('127.0.0.1', 18080, timeout=3)
    try:
        connection.request('GET', path, headers={'Host': 'probe.test'})
        response = connection.getresponse()
        assert response.status == 200 and response.read() == body, (path, response.status)
    finally:
        connection.close()


def interrupt_inspection(handoff, request, disconnect=None):
    """Wait for a real Server Docker read, then transfer control or close the connection."""
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    pid = int(subprocess.check_output(['systemctl', 'show', '-p', 'MainPID', '--value', 'docker.service'], timeout=5))
    assert pid > 1
    handle = os.pidfd_open(pid)
    try:
        daemon = Path('/proc')/str(pid)
        assert (daemon/'exe').resolve() == Path('/usr/bin/dockerd')
        assert b'--data-root=/var/lib/rk-docker' in (daemon/'cmdline').read_bytes().split(b'\0')

        def observations():
            found = set()
            for proc in Path('/proc').glob('[0-9]*'):
                try:
                    if proc.stat().st_uid != 1101 or (proc/'comm').read_text().strip() != 'docker':
                        continue
                    args = (proc/'cmdline').read_bytes().split(b'\0')
                    if b'ps' in args and b'--no-trunc' in args and b'-a' in args:
                        found.add(proc.name)
                except (FileNotFoundError, ProcessLookupError):
                    continue
            return found

        with ThreadPoolExecutor(max_workers=1) as pool:
            signal.pidfd_send_signal(handle, signal.SIGSTOP)
            try:
                before = observations()
                pending = pool.submit(request)
                until = time.monotonic()+5
                while not observations()-before:
                    assert not pending.done() and time.monotonic() < until, 'missing in-flight Engine inspection'
                    time.sleep(.01)
                if disconnect is not None:
                    disconnect(pending)
                else:
                    handoff(lambda _: None)
                    assert not pending.done()
                probe('/', b'probe-live')
                probe('/prior/', b'retained')
            finally:
                signal.pidfd_send_signal(handle, signal.SIGCONT)
            pending.result(timeout=25)
    finally:
        os.close(handle)


def crash_after_commit(api, restart, data, path, payload, method, key, kind, name, version=None):
    """Kill the isolated Core during its post-commit Docker observation, before any response."""
    catalog = data/'application-deployments/catalog.json'
    count = len(json.loads(catalog.read_bytes())['receipts'])

    def send():
        try:
            api(path, payload, method=method, key=key, expected=201 if kind == 'restore' else 200)
        except (http.client.RemoteDisconnected, ConnectionResetError):
            return
        raise AssertionError('mutation returned before the interruption')

    def stop(pending):
        assert not pending.done()
        state = json.loads(catalog.read_bytes())
        assert len(state['receipts']) == count+1
        row = state['receipts'][0]
        assert row['write']['kind'] == kind
        saved = row['application']
        assert saved['name'] == name and saved['actualState'].lower() == 'unknown'
        record, = [app for app in state['applications'] if app['id'] == saved['id']]
        assert record['name'] == name and record['updatedAt'] == saved['updatedAt']
        if version:
            assert saved['configuration'][0]['secretVersion'] == version
            assert saved['configuration'][0].get('value') is None
            assert payload['configuration'][0]['value'].encode() not in catalog.read_bytes()
        restart(stop_only=True)
        pending.result(timeout=5)
        assert json.loads(catalog.read_bytes()) == state

    interrupt_inspection(None, send, stop)
    original = json.loads(catalog.read_bytes())['receipts'][0]['application']
    restart()
    replay = api(path, payload, method=method, key=key, expected=201 if kind == 'restore' else 200)
    assert replay['id'] == original['id'] and replay['updatedAt'] == original['updatedAt']
    assert replay['actualState'].lower() == 'unknown'
    if version:
        entry, = replay['configuration']
        assert entry['secretVersion'] == version and entry['value'] == payload['configuration'][0]['value']
    state = json.loads(catalog.read_bytes())
    assert len(state['receipts']) == count+1 and state['receipts'][0]['application'] == original
    assert [a['id'] for a in state['applications'] if a['name'] == name] == [replay['id']]
    print('PASS killed Core before Docker observation completed, one atomic receipt, exact replay', kind,
          replay['id'], version, flush=True)
    return replay


def disconnect_checks(api, restart, data):
    """Drop the HTTP connection with the catalog committed and Docker still waiting."""
    prefix = 'application-deployments/applications'
    receipts = data/'application-deployments/catalog.json'
    protected = Path('/opt/retained-deployment-secrets/secrets.json')
    values = [secrets.token_hex(28) for _ in range(2)]

    def config(version):
        return [dict(name='RK_TRIAL', isSecret=True, value=values[version-1])]

    create = dict(name='probe-abort', sourceKind='image', workloadKind='worker',
                  readinessLevel='process', configuration=config(1))
    before = protected.read_bytes()
    api(prefix, dict(create, containerPort=0), expected=400, key=uuid.uuid4().hex)
    api(prefix, dict(create, name='probe-site'), expected=409, key=uuid.uuid4().hex)
    assert protected.read_bytes() == before
    print('PASS invalid and duplicate creates retain no provisional entries', flush=True)

    def lose(path, payload, method, kind, version):
        key = uuid.uuid4().hex
        drop = Event()
        count = len(json.loads(receipts.read_bytes())['receipts'])

        def close(pending):
            drop.set()
            pending.result(timeout=3)
            until = time.monotonic()+8
            while len(json.loads(receipts.read_bytes())['receipts']) == count:
                assert time.monotonic() < until, 'missing receipt after client disconnect'
                time.sleep(.05)
            rows = json.loads(receipts.read_bytes())['receipts']
            assert len(rows) == count+1 and rows[0]['write']['kind'] == kind
            body = rows[0]['application']
            assert body['name'] == payload['name'] and body['actualState'].lower() == 'unknown'
            assert body['configuration'][0].get('value') is None
            assert body['configuration'][0]['secretVersion'] == version
            assert all(v.encode() not in receipts.read_bytes()+protected.read_bytes() for v in values)

        interrupt_inspection(None, lambda: api(path, payload, method=method, key=key, disconnect_when=drop), close)
        receipt = json.loads(receipts.read_bytes())['receipts'][0]['application']
        restart()
        replay = api(path, payload, method=method, key=key)
        assert replay['id'] == receipt['id'] and replay['updatedAt'] == receipt['updatedAt']
        saved, = replay['configuration']
        assert saved['secretVersion'] == version and saved['value'] == values[version-1]
        view, = [item for item in api(prefix) if item['name'] == payload['name']]
        assert view['id'] == replay['id'] and view['configuration'] == replay['configuration']
        assert len(json.loads(receipts.read_bytes())['receipts']) == count+1
        print('PASS disconnect, durable masked receipt, Core restart and exact replay', kind, replay['id'], version, flush=True)
        return replay

    app = lose(prefix, create, 'POST', 'create', 1)
    update = dict(name='probe-abort-saved', workloadKind='worker', readinessLevel='process',
                  configuration=config(2), expectedUpdatedAt=app['updatedAt'])
    saved = lose(prefix+'/'+app['id'], update, 'PUT', 'update', 2)
    assert saved['id'] == app['id'] and saved['updatedAt'] != app['updatedAt']

    draft = dict(create, name='probe-crash', configuration=config(1))
    initial = crash_after_commit(api, restart, data, prefix, draft, 'POST', uuid.uuid4().hex,
                                 'create', draft['name'], 1)
    change = dict(update, name='probe-crash-saved', expectedUpdatedAt=initial['updatedAt'])
    latest = crash_after_commit(api, restart, data, prefix+'/'+initial['id'], change, 'PUT', uuid.uuid4().hex,
                                'update', change['name'], 2)
    assert latest['id'] == initial['id'] and latest['updatedAt'] != initial['updatedAt']


@contextmanager
def freeze_publication(restart, active, published, send):
    import ctypes
    import select
    import struct

    libc = ctypes.CDLL(None, use_errno=True)
    with ThreadPoolExecutor(max_workers=1) as pool:
        pid = os.pidfd_open(restart(current_pid=True))
        fd = libc.inotify_init1(os.O_CLOEXEC)
        stopped = False
        try:
            assert fd >= 0
            # Watch the stage in its own directory, even when the catalog is on another mount.
            # After close the prepared copy is opened twice (identity and digest). Its next
            # open starts reconciliation after publication. The on-disk decision below is authoritative.
            close_write, close_read, opened = 8, 16, 32
            if libc.inotify_add_watch(fd, os.fsencode(active.parent), close_write | close_read | opened) < 0:
                raise OSError(ctypes.get_errno(), 'cannot watch the retained directory')
            pending = pool.submit(send)
            remaining = 4 if published else 1
            deadline = time.monotonic()+10
            while remaining:
                assert select.select([fd], [], [], max(0, deadline-time.monotonic()))[0], 'missing publication event'
                events = os.read(fd, 16384)
                offset = 0
                while offset < len(events) and remaining:
                    _, mask, _, size = struct.unpack_from('iIII', events, offset)
                    offset += 16
                    filename = events[offset:offset+size].rstrip(b'\0')
                    offset += size
                    if not filename.endswith(b'.stage'):
                        continue
                    if mask & close_write or (published and remaining < 4 and mask & opened):
                        remaining -= 1
            signal.pidfd_send_signal(pid, signal.SIGSTOP)
            stopped = True
            yield pending
            restart(stop_only=True)
            stopped = False
            pending.result(timeout=5)
        finally:
            if stopped:
                signal.pidfd_send_signal(pid, signal.SIGCONT)
            if fd >= 0:
                os.close(fd)
            os.close(pid)


def publication_checks(api, restart, data):
    """Observe real file events, freeze only the private Core and verify the exact cut before killing it."""
    catalog = data/'application-deployments/catalog.json'
    active = Path('/opt/retained-deployment-secrets/secrets.json')
    route = 'application-deployments/applications'
    app = None
    for published in (False, True):
        path = route+'/'+app['id'] if app else route
        method = 'PUT' if app else 'POST'
        kind = 'update' if app else 'create'
        key = uuid.uuid4().hex
        name = 'batch-'+kind
        entries = [dict(name='RK_BATCH_%02d' % i, isSecret=True, value=secrets.token_hex(1800)) for i in range(24)]
        payload = dict(name=name, workloadKind='worker', readinessLevel='process', configuration=entries)
        if app:
            payload['expectedUpdatedAt'] = app['updatedAt']
        else:
            payload['sourceKind'] = 'image'
        before = active.read_bytes()
        previous = json.loads(catalog.read_bytes())
        count = len(previous['receipts'])
        assert not list(active.parent.glob('*.stage')) and 'secretPublication' not in previous

        def send():
            try:
                api(path, payload, method=method, key=key)
            except (http.client.RemoteDisconnected, ConnectionResetError):
                return
            raise AssertionError('request completed before credential interruption')

        with freeze_publication(restart, active, published, send) as pending:
            state = json.loads(catalog.read_bytes())
            assert state.get('secretPublication') and len(state['receipts']) == count+int(published)
            stage, = active.parent.glob('secrets.*.stage')
            staged = stage.read_bytes()
            assert active.read_bytes() == before and staged != before
            assert all(item['value'].encode() not in staged+catalog.read_bytes() for item in entries)
            if published:
                receipt = state['receipts'][0]['application']
                assert receipt['id'] == app['id'] and receipt['name'] == name
                assert len(receipt['configuration']) == len(entries)
                assert all(v.get('value') is None and v['secretVersion'] == 2 for v in receipt['configuration'])
            else:
                assert {k: v for k, v in state.items() if k != 'secretPublication'} == previous
            assert not pending.done()
        assert json.loads(catalog.read_bytes()) == state and active.read_bytes() == before

        restart()
        assert not list(active.parent.glob('*.stage'))
        settled = json.loads(catalog.read_bytes())
        assert settled == {k: v for k, v in state.items() if k != 'secretPublication'}
        assert active.read_bytes() == (staged if published else before)
        stored = [item for item in api(route) if item['name'] == name]
        assert len(stored) == int(published)
        app = api(path, payload, method=method, key=key)
        if published:
            assert app['updatedAt'] == receipt['updatedAt'] and app['id'] == receipt['id']
            assert active.read_bytes() == staged
        assert [(v['name'], v['value'], v['secretVersion']) for v in app['configuration']] == [
            (v['name'], v['value'], 1+int(published)) for v in entries]
        final = json.loads(catalog.read_bytes())
        assert 'secretPublication' not in final and len(final['receipts']) == count+1
        assert not list(active.parent.glob('*.stage'))
        assert [x['id'] for x in final['applications'] if x['name'] == name] == [app['id']]
        print('PASS killed private Core', 'after' if published else 'before', 'catalog decision,',
              'promoted' if published else 'discarded', 'one encrypted batch, exact retry', kind,
              app['id'], len(entries), 1+int(published), flush=True)


def deletion_checks(api, docker, restart, data, repository, calls):
    """Remove a live worker. Crash before and after the catalog decision, keeping its named volume."""
    catalog = data/'application-deployments/catalog.json'
    history = catalog.with_name('operations.json')
    active = Path('/opt/retained-deployment-secrets/secrets.json')
    prefix = 'application-deployments/'
    route = prefix+'applications'
    value = secrets.token_hex(32)
    before = json.loads(active.read_bytes())['entries']
    app = api(route, dict(name='delete-worker', workloadKind='worker', readinessLevel='process',
              sourceKind='image', volumes=[dict(name='state', containerPath='/state', readOnly=False)],
              configuration=[dict(name='RK_INPUT', value=value, isSecret=True)]), key=uuid.uuid4().hex)
    aid = app['id']
    path = route+'/'+aid
    body = dict(confirmed=True, deleteVolumes=False)

    def await_result(operation):
        until = time.monotonic()+55
        while (result := api(prefix+'operations/'+operation['operationId']))['state'].lower() in ('queued', 'running'):
            assert time.monotonic() < until
            time.sleep(.15)
        return result

    def delete(key, expected=202, purge=False):
        return api(path, dict(body, deleteVolumes=purge), method='DELETE', key=key, expected=expected)

    result = await_result(api(path+'/deploy', dict(source=dict(imageReference=repository+':stable'),
                          confirmed=True, expectedUpdatedAt=app['updatedAt']), expected=202, key=uuid.uuid4().hex))
    assert result['state'].lower() == 'succeeded', (result['stage'], result.get('problemCode'))
    cid = api(path)['application']['containerId']
    item, = json.loads(docker('inspect', '--type', 'container', cid))
    bind, = [m for m in item['Mounts'] if m['Type'] == 'bind']
    volume, = [m for m in item['Mounts'] if m['Type'] == 'volume']
    directory = Path(bind['Source'])
    assert directory.resolve().is_relative_to(active.parent/'mounts') and not bind['RW']
    assert Path(volume['Source']).resolve().is_relative_to('/var/lib/rk-docker/volumes')
    marker = Path(volume['Source'])/'keep'
    marker.write_bytes(secrets.token_bytes(32))
    retained = marker.stat().st_ino, marker.read_bytes()
    extra = directory/'unknown'
    extra.write_bytes(secrets.token_bytes(32))
    checked = extra.read_bytes()
    original = active.read_bytes()
    requests = len(calls)
    denied = await_result(delete(uuid.uuid4().hex))
    assert denied['state'].lower() == 'failed' and denied['problemCode'].endswith('resource_conflict')
    assert extra.read_bytes() == checked and (directory/'RK_INPUT').read_text() == value
    assert active.read_bytes() == original
    assert docker('inspect', '--type', 'container', '--format', '{{.State.Pid}}', cid) == str(item['State']['Pid'])
    extra.unlink()
    print('PASS unrelated mount file blocks ordinary deletion before stopping worker', aid, cid, flush=True)

    for published in (False, True):
        key = uuid.uuid4().hex
        count = len(json.loads(history.read_bytes())['entries'])
        with freeze_publication(restart, active, published, lambda: delete(key)) as pending:
            accepted = pending.result(timeout=3)
            op = accepted['operationId']
            state = json.loads(catalog.read_bytes())
            assert state.get('secretPublication') and active.read_bytes() == original
            assert not directory.exists()
            stage, = active.parent.glob('secrets.*.stage')
            assert json.loads(stage.read_bytes())['entries'] == before
            assert bool([a for a in state['applications'] if a['id'] == aid]) != published
            assert bool([r for r in state['revisions'] if r['applicationId'] == aid]) != published
            if published:
                witness, = state['deletions']
                assert witness['applicationId'] == aid and witness['operationId'] == op and witness['proof']
            else:
                assert 'deletions' not in state
            frozen = json.loads(history.read_bytes())['entries']
            row, = [r['operation'] for r in frozen if r['operation']['operationId'] == op]
            assert len(frozen) == count+1 and not row.get('completedAt')
        assert json.loads(catalog.read_bytes()) == state and active.read_bytes() == original
        restart()
        terminal = api(prefix+'operations/'+op)
        assert terminal['state'].lower() == ('succeeded' if published else 'interrupted'), (
            terminal['state'], terminal.get('problemCode'), terminal.get('recoveryProblemCode'))
        assert terminal['completedAt'] and terminal['applicationId'] == aid
        assert delete(key) == terminal
        delete(key, expected=409, purge=True)
        assert len(json.loads(history.read_bytes())['entries']) == count+1
        settled = json.loads(catalog.read_bytes())
        assert 'secretPublication' not in settled and 'deletions' not in settled
        assert not list(active.parent.glob('secrets.*.stage'))
        assert cid not in docker('ps', '-aq', '--no-trunc').splitlines()
        assert retained == (marker.stat().st_ino, marker.read_bytes()) and len(calls) == requests
        if published:
            api(path, expected=404)
            delete(uuid.uuid4().hex, expected=404)
            assert json.loads(active.read_bytes())['entries'] == before
        else:
            view = api(path)
            assert active.read_bytes() == original and len(view['revisions']) == 1
            assert view['application']['configuration'][0]['value'] == value
            assert view['revisions'][0]['configuration'][0]['value'] == value
        print('PASS ordinary deletion', 'committed' if published else 'interrupted',
              'exact operation replay, volume retained, other protected entries unchanged', op, flush=True)


def definition_checks(api, handoff, restart, data):
    prefix = 'application-deployments/applications'
    key = uuid.uuid4().hex
    create = dict(name='probe-committed', sourceKind='image', workloadKind='worker', readinessLevel='process')
    interrupt_inspection(handoff, lambda: api(prefix, create, expected=403, key=key))
    committed, = (a for a in api(prefix) if a['name'] == create['name'])
    assert api(prefix, create, key=key)['id'] == committed['id']
    print('PASS committed create withheld during transfer, same-key replay', committed['id'], flush=True)

    path = prefix+'/'+committed['id']
    update = dict(name='probe-updated', workloadKind='worker', readinessLevel='process', expectedUpdatedAt=committed['updatedAt'])
    change = uuid.uuid4().hex
    saved = api(path, update, method='PUT', key=change)
    api(path, dict(update, name='different'), expected=409, method='PUT', key=change)
    api(prefix+'/'+str(uuid.uuid4()), update, expected=409, method='PUT', key=change)
    assert api(path, update, method='PUT', key=change)['updatedAt'] == saved['updatedAt']

    backup = 'backup-recovery/applications/'+committed['id']+'/definition-backups'
    ids = [api(backup, expected=202, method='POST', key=uuid.uuid4().hex)['backupId'] for _ in range(2)]
    assert ids[0] != ids[1]
    first, second = ['backup-recovery/backups/'+bid+'/restore-definition' for bid in ids]
    restore = dict(newApplicationName='probe-restored', confirmed=True)
    replay = uuid.uuid4().hex
    restored = crash_after_commit(api, restart, data, first, restore, 'POST', replay, 'restore',
                                  restore['newApplicationName'])
    api(second, restore, expected=409, key=replay)
    api(first, dict(restore, newApplicationName='different'), expected=409, key=replay)
    assert api(first, restore, expected=201, key=replay)['id'] == restored['id']
    assert restored['desiredState'].lower() == 'stopped' and restored['id'] != committed['id']
    assert not any(a['name'] == 'different' for a in api(prefix))
    print('PASS different target and body denied for update and restore, exact replay, stopped copy', restored['id'], flush=True)


def verify(api, docker, restart, data, repository, calls, env, handoff):
    assert data.resolve() == Path('/opt/server/data')
    assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
    probe('/prior/', b'retained')
    prefix = 'application-deployments/'
    value = secrets.token_hex(32)
    app = api(prefix+'applications', dict(name='probe-site', sourceKind='image', hostPort=18081,
              siteId='probe', volumes=[dict(name='state', containerPath='/state', readOnly=False)],
              configuration=[dict(name='RK_SITE', value=value, isSecret=True)]), key=uuid.uuid4().hex)
    aid = str(uuid.UUID(app['id']))
    path = prefix+'applications/'+aid
    backup = 'backup-recovery/applications/'+aid+'/'
    request = dict(confirmed=True, source=dict(imageReference=repository+':stable'), expectedUpdatedAt=app['updatedAt'])
    operation = api(path+'/deploy', request, expected=202, key=uuid.uuid4().hex)['operationId']
    until = time.monotonic()+75
    next_check = time.monotonic()+10
    while (result := api(prefix+'operations/'+operation))['state'].lower() in ('queued', 'running'):
        if time.monotonic() >= next_check:
            next_check = time.monotonic()+20
            print('deployment progress', result['stage'], docker('ps', '-a', '--format', '{{.Status}} {{.Ports}}'), flush=True)
            for candidate in docker('ps', '-aq').splitlines():
                logs = subprocess.run(['docker', 'logs', '--tail', '5', candidate], capture_output=True, timeout=5)
                errors = re.findall(rb"(?:Error|Exception): [a-zA-Z0-9 '.:/_-]+", logs.stderr)
                print('fixture diagnostics', errors[-2:], flush=True)
            try:
                client = http.client.HTTPConnection('127.0.0.1', 18081, timeout=2)
                client.request('GET', '/')
                print('backend status', client.getresponse().status, flush=True)
                client.close()
            except (OSError, http.client.HTTPException) as error:
                print('backend status', type(error).__name__, flush=True)
        assert time.monotonic() < until, 'deployment timeout'
        time.sleep(.2)
    assert result['state'].lower() == 'succeeded', (result['stage'], result.get('problemCode'))
    current = api(path)['application']
    cid = current['containerId']
    assert current['domain'] == 'probe.test:18080' and current['siteId'] == 'probe'
    print('PASS deployed HTTP site', aid, cid, current['currentRevisionId'], flush=True)

    original_mounts = json.loads(docker('inspect', '--type', 'container', cid))[0]['Mounts']
    bind, = [m for m in original_mounts if m['Type'] == 'bind']
    volume, = [m for m in original_mounts if m['Type'] == 'volume']
    assert len(original_mounts) == 2 and not bind['RW'] and volume['RW']
    assert Path(bind['Source']).resolve().is_relative_to('/opt/retained-deployment-secrets/mounts')
    assert Path(volume['Source']).resolve().is_relative_to('/var/lib/rk-docker/volumes')
    materialized = Path(bind['Source'])/'RK_SITE'
    marker = Path(volume['Source'])/'marker'
    marker.write_bytes(secrets.token_bytes(32))
    proof = marker.stat().st_ino, marker.read_bytes(), materialized.stat().st_ino

    def observed():
        probe('/', b'probe-live')
        probe('/prior/', b'retained')
        item = json.loads(docker('inspect', '--type', 'container', cid))[0]
        assert item['Mounts'] == original_mounts and materialized.read_text() == value
        assert (marker.stat().st_ino, marker.read_bytes(), materialized.stat().st_ino) == proof
        assert item['State']['Running'] and item['RestartCount'] == 0
        master = int(Path('/run/nginx.pid').read_text())
        workers = Path(f'/proc/{master}/task/{master}/children').read_text().strip()
        assert workers and item['NetworkSettings']['Ports']['8080/tcp'] == [dict(HostIp='127.0.0.1', HostPort='18081')]
        return master, workers, item['State']['Pid'], item['State']['StartedAt'], len(calls)

    def snapshot():
        return {p: (p.stat().st_ino, p.stat().st_mtime_ns, p.read_bytes())
                for p in Path('/etc/nginx').rglob('*') if p.is_file()}

    time.sleep(1)
    original = observed()
    files = snapshot()
    interrupt_inspection(handoff, lambda: api(backup+'export-descriptor', method='POST', expected=403))
    print('PASS transfer during export denied after real Engine inspection', flush=True)
    exported = api(backup+'export-descriptor', method='POST')['data']
    raw = base64.b64decode(exported, validate=True)
    assert b'probe.test' not in raw and b'probe-site' not in raw and value.encode() not in raw
    print('PASS protected descriptor', hashlib.sha256(raw).hexdigest(), 'PIDs and requests', original, flush=True)

    def fresh():
        assert (data/'application-deployments/catalog.json').is_file()
        data.rename('/opt/source-private-data-'+uuid.uuid4().hex)
        data.mkdir(mode=0o700)
        os.chown(data, 1101, 1101)
        assert observed() == original and snapshot() == files

    restart(fresh)
    api(path, expected=404)
    req = dict(data=exported, confirmed=True)
    route = backup+'restore-descriptor'
    replay = uuid.uuid4().hex
    # A second application's pending definition can claim the site even without a live container.
    other = api(prefix+'applications', dict(name='other-site', sourceKind='image', hostPort=18084,
                siteId='probe'), key=uuid.uuid4().hex)
    api(route, req, expected=409, key=replay)
    api(path, expected=404)
    assert api(prefix+'applications/'+other['id'])['application']['siteId'] == 'probe'
    restart(fresh)
    api(path, expected=404)
    print('PASS existing application association blocks restore', flush=True)
    for file, change in ((metadata, lambda body: body.replace(instance.encode(), b'f'*32)),
                         (site, lambda body: body.replace(b':18081;', b':18083;')),
                         (include/'control.conf', lambda body: body+b'# changed\n')):
        before = file.read_bytes()
        changed = change(before)
        assert changed != before
        file.write_bytes(changed)
        try:
            drift = snapshot()
            api(route, req, expected=409, key=replay)
            api(path, expected=404)
            assert observed() == original and snapshot() == drift
        finally:
            file.write_bytes(before)
            os.utime(file, ns=(file.stat().st_atime_ns, files[file][1]))
        print('PASS drift refused with unchanged traffic', file.name, flush=True)
    assert snapshot() == files
    interrupt_inspection(handoff, lambda: api(route, req, expected=403, key=replay))
    api(path, expected=404)
    assert not (data/'application-deployments/catalog.json').exists()
    assert observed() == original and snapshot() == files
    print('PASS transfer during restore denied, no application or receipt, live routes and both mounts retained', flush=True)
    restored = api(route, req, expected=201, key=replay)
    assert restored['configuration'][0].get('value') is None
    assert restored['id'] == aid and restored['containerId'] == cid and restored['domain'] == current['domain']
    api(route, req, expected=409, key=uuid.uuid4().hex)
    restart()
    assert api(route, req, expected=201, key=replay)['id'] == aid
    view = api(path)
    assert not view['operations'] and view['application']['siteId'] == 'probe'
    assert view['application']['currentRevisionId'] == current['currentRevisionId']

    def check_session(control):
        record = api(path)['application']
        assert record['configuration'][0].get('value') == (value if control else None)
        assert record['containerId'] == cid and record['domain'] == 'probe.test:18080'
        api(route, req, expected=201 if control else 403, key=replay)
        api(backup+'export-descriptor', expected=200 if control else 403, method='POST')

    handoff(check_session)
    print('PASS both sessions read original site and only new controller can export and replay', flush=True)
    definition_checks(api, handoff, restart, data)
    disconnect_checks(api, restart, data)
    publication_checks(api, restart, data)
    assert observed() == original and snapshot() == files
    print('PASS exact route, original worker and backend, prior traffic, same-key replay and no registry calls added',
          original, flush=True)
    deletion_checks(api, docker, restart, data, repository, calls)
    assert observed()[:-1] == original[:-1] and snapshot() == files
    print('PASS original site, worker, mounts and routes survived both deletion cuts', aid, flush=True)
