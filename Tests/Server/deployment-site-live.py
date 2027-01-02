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


tls_mode = Path('/opt/deployment-tls').is_file()
material = Path('/opt/deployment-profile/material')


def provision_tls(api, records):
    """Use actual self-signed certificate operations and distinct SNI leaves in the private network."""
    import ssl
    contexts = {}
    for record in records:
        domain = record['bindings'][0]['domain']
        cert = api('certificates/self-signed', dict(domains=[domain], validityDays=1),
                   expected=202, key=uuid.uuid4().hex)
        until = time.monotonic()+20
        while (receipt := api('certificates/operations/'+cert['operationId']))['state'].lower() in ('queued', 'running'):
            assert time.monotonic() < until
            time.sleep(.1)
        assert receipt['state'].lower() == 'succeeded', receipt.get('problemCode')
        identifier = str(uuid.UUID(receipt['certificateId']))
        root = material/identifier
        chain = root/'nginx-fullchain.pem'
        key = root/'nginx-private.key'
        context = ssl.create_default_context(cafile=chain)
        context.set_alpn_protocols(['http/1.1'])
        fingerprint = hashlib.sha256(ssl.PEM_cert_to_DER_cert(chain.read_text())).hexdigest()
        # Seed the same complete record written by SiteJson. Unlike the HTTP run this mode
        # starts before the first application has published, so no prior write filled defaults.
        record.update(certificateId=identifier, httpsEnabled=True, redirectHttpToHttps=False, ipv6Enabled=False,
                      rootPath=None, spaFallback=False, certificatePath=None, privateKeyPath=None,
                      acmeHttp01=False, updatedAt='2026-01-01T00:00:00+00:00')
        for route in record['routes']:
            route['disableBuffering'] = False
        path = sites/(record['id']+'.conf')
        assert path.read_text().count('    server_name ') == 1
        path.write_text(path.read_text().replace('    server_name ',
            f'    listen 443 ssl http2;\n    ssl_certificate {chain};\n    ssl_certificate_key {key};\n    server_name '))
        contexts[domain] = context, fingerprint, root
        print('PASS issued managed leaf', domain, identifier, fingerprint, flush=True)
    assert len(set(row[1] for row in contexts.values())) == 2
    return contexts


def check_tls(contexts, domain, expected, path='/', body=b'probe-live'):
    import socket
    context, fingerprint, _ = contexts[domain]
    until = time.monotonic()+10
    while time.monotonic() < until:
        client = http.client.HTTPConnection('127.0.0.1', 443, timeout=3)
        try:
            with socket.create_connection(('127.0.0.1', 443), timeout=3) as raw:
                client.sock = context.wrap_socket(raw, server_hostname=domain)
                assert hashlib.sha256(client.sock.getpeercert(binary_form=True)).hexdigest() == fingerprint
                client.request('GET', path, headers={'Host': domain})
                response = client.getresponse()
                content = response.read()
                if response.status == expected:
                    assert expected == 404 or content == body
                    return
        except ConnectionRefusedError:
            pass
        finally:
            client.close()
        time.sleep(.1)
    raise AssertionError(('missing verified HTTPS response', domain, expected))


@contextmanager
def substitute_pair(contexts):
    # Replace both files with a different valid pair. nginx -t must still accept the graph.
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    source, other = contexts['probe.test'][2], contexts['sole.test'][2]
    originals = {source/name: (source/name).read_bytes() for name in ('nginx-fullchain.pem', 'nginx-private.key')}
    try:
        for file in originals:
            file.write_bytes((other/file.name).read_bytes())
        subprocess.run(['nginx', '-t'], check=True, timeout=10)
        yield
    finally:
        for file, original in originals.items():
            file.write_bytes(original)


def configure(env):
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    env['Modules__WebServer__Enabled'] = 'true'
    if tls_mode:
        env.update(Modules__Certificates__Enabled='true', Certificate__StorageRoot=str(material))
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
def freeze_publication(restart, catalog, active, published, send):
    """Observe the two atomic catalog renames without consuming host inotify watches."""
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    assert not list(active.parent.glob('secrets.*.stage'))
    with ThreadPoolExecutor(max_workers=1) as pool:
        pid = os.pidfd_open(restart(current_pid=True))
        stopped = False
        try:
            deadline = time.monotonic()+12
            initial = catalog.stat().st_ino
            pending = pool.submit(send)
            while (prepared := catalog.stat().st_ino) == initial:
                assert time.monotonic() < deadline, 'missing prepare rename'
                time.sleep(.0002)
            if published:
                # The next catalog rename makes the decision durable. Hashing the full stage
                # and the previous ledger still precedes promotion.
                while catalog.stat().st_ino == prepared:
                    assert time.monotonic() < deadline, 'missing commit rename'
            else:
                # The writer holds an exclusive share lock until the entire stage has been
                # flushed. Read only the JSON terminator here; verify all bytes after stopping.
                import fcntl
                while True:
                    assert time.monotonic() < deadline, 'missing completed stage'
                    stage = next(active.parent.glob('secrets.*.stage'), None)
                    if stage is None or stage.stat().st_size < 2:
                        continue
                    with stage.open('rb') as stream:
                        try:
                            fcntl.flock(stream, fcntl.LOCK_SH | fcntl.LOCK_NB)
                        except BlockingIOError:
                            continue
                        if stream.seek(0, os.SEEK_END) < 2:
                            continue
                        stream.seek(-2, os.SEEK_END)
                        if stream.read() == b']}':
                            break
            signal.pidfd_send_signal(pid, signal.SIGSTOP)
            stopped = True
            yield pending
            restart(stop_only=True)
            stopped = False
            pending.result(timeout=5)
        finally:
            if stopped:
                signal.pidfd_send_signal(pid, signal.SIGCONT)
            os.close(pid)


def publication_checks(api, restart, data):
    """Observe real file events, freeze only the private Core and verify the exact cut before killing it."""
    catalog = data/'application-deployments/catalog.json'
    active = Path('/opt/retained-deployment-secrets/secrets.json')
    route = 'application-deployments/applications'
    # Keep the second on-disk digest observable under VM scheduling jitter. These are
    # ordinary protected entries and must survive the batch changes and both deletions.
    for index in range(12):
        fields = [dict(name='RK_KEEP_%02d' % i, isSecret=True, value=secrets.token_hex(1800)) for i in range(24)]
        kept = api(route, dict(name='keep-inputs-%02d' % index, sourceKind='image', workloadKind='worker',
                   readinessLevel='process', configuration=fields), key=uuid.uuid4().hex)
        assert len(kept['configuration']) == len(fields)
    assert active.stat().st_size > 1024 * 1024
    print('PASS populated protected ledger before interruption checks', active.stat().st_size, flush=True)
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

        with freeze_publication(restart, catalog, active, published, send) as pending:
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
    reviewed = api(path)['application']
    body = dict(confirmed=True, expectedUpdatedAt=reviewed['updatedAt'])
    cid = reviewed['containerId']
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
        with freeze_publication(restart, catalog, active, published, lambda: delete(key)) as pending:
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


def site_removal_checks(api, docker, restart, data, path, cid, original, observed, snapshot, marker, proof, materialized, grant):
    catalog = data/'application-deployments/catalog.json'
    history = catalog.with_name('operations.json')
    ledger = Path('/opt/retained-deployment-secrets/secrets.json')
    prior = ledger.read_bytes()
    published = metadata.read_bytes()
    configured = site.read_bytes()
    control = include/'control.conf'
    control_file = control.read_bytes()
    aid = path.rsplit('/', 1)[-1]

    reviewed_deletions = {}

    def delete(key):
        if key not in reviewed_deletions:
            reviewed_deletions[key] = api(path)['application']['updatedAt']
        return api(path, dict(confirmed=True, expectedUpdatedAt=reviewed_deletions[key]), method='DELETE', expected=202, key=key)

    def terminal(op):
        until = time.monotonic()+45
        while (result := api('application-deployments/operations/'+op))['state'].lower() in ('queued', 'running'):
            assert time.monotonic() < until
            time.sleep(.1)
        return result

    def refuse(reason):
        files = snapshot()
        result = terminal(delete(uuid.uuid4().hex)['operationId'])
        assert result['state'].lower() == 'failed', (reason, result.get('problemCode'))
        assert snapshot() == files and observed()[:-1] == original[:-1]
        assert ledger.read_bytes() == prior and api(path)['application']['containerId'] == cid
        print('PASS site deletion refused, worker, volume, protected values and routes unchanged', reason,
              result['problemCode'], flush=True)

    # Both out-of-band edits and an actual failed Nginx configuration test must leave the worker live.
    grant(instance)
    website = 'website-publications'
    publish_key = uuid.uuid4().hex
    request = dict(applicationId=aid, webServerId=instance, domain='probe.test',
                   certificateId=str(uuid.uuid4()), confirmed=True)
    changed = json.loads(published)
    changed[0]['updatedAt'] = '2026-01-01T00:00:00Z'
    for file, content, reason in ((site, configured.replace(b':18081;', b':18083;'), 'upstream'),
                                  (metadata, json.dumps(changed).encode(), 'site version'),
                                  (control, control_file+b'unknown_test_directive on;\n', 'invalid include')):
        saved = file.read_bytes()
        assert saved != content
        file.write_bytes(content)
        try:
            refuse(reason)
            if file == metadata:
                files = snapshot()
                operation = api(website, request, expected=202, key=publish_key)['operationId']
                deadline = time.monotonic()+25
                while (receipt := api(website+'/operations/'+operation))['state'].lower() in ('queued', 'running'):
                    assert time.monotonic() < deadline
                    time.sleep(.1)
                assert receipt['state'].lower() == 'failed' and receipt['problemCode'] == 'website.recheck_required', receipt.get('problemCode')
                assert snapshot() == files and observed()[:-1] == original[:-1]
                print('PASS publication refused on registered site version drift before certificate lookup', operation, flush=True)
        finally:
            file.write_bytes(saved)

    # A pending draft may point elsewhere. Only the stored route from the original publication is owned.
    app = api(path)['application']
    update = dict(name=app['name'], workloadKind='web', readinessLevel='process', expectedUpdatedAt=app['updatedAt'],
                  hostPort=18089, siteId='pending', volumes=app['volumes'], configuration=app['configuration'])
    saved = api(path, update, method='PUT', key=uuid.uuid4().hex)
    assert saved['siteId'] == 'pending' and saved['hostPort'] == 18089
    assert ledger.read_bytes() == prior and observed()[:-1] == original[:-1]

    files = snapshot()
    api(website, request, expected=409, key=uuid.uuid4().hex, expected_problem='website.recheck_required')
    assert api(website, request, expected=202, key=publish_key) == receipt
    assert api(website+'/applications/'+aid) == [receipt]
    assert observed()[:-1] == original[:-1] and snapshot() == files and ledger.read_bytes() == prior
    print('PASS changed draft rejected before website receipt, original operation replayed, worker and routes unchanged', operation, flush=True)

    # Stop the isolated Core after Nginx has committed the metadata, before Docker removal.
    pid = os.pidfd_open(restart(current_pid=True))
    frozen = False
    try:
        key = uuid.uuid4().hex
        op = delete(key)['operationId']
        until = time.monotonic()+25
        while metadata.read_bytes() == published:
            if time.monotonic() >= until:
                status = api('application-deployments/operations/'+op)
                raise AssertionError(('missing site withdrawal', status['state'], status.get('problemCode')))
            time.sleep(.002)
        signal.pidfd_send_signal(pid, signal.SIGSTOP)
        frozen = True
        saved_site, = json.loads(metadata.read_bytes())
        assert [r['path'] for r in saved_site['routes']] == ['/prior/']
        item, = [a for a in json.loads(catalog.read_bytes())['applications'] if a['id'] == aid]
        binding = item['publishedRoute']
        assert binding['siteId'] == 'probe' and binding['port'] == 18081 and binding['instanceId'] == instance
        assert binding['detachVersion'] == saved_site['updatedAt'] and item['siteId'] == 'pending'
        row, = [r['operation'] for r in json.loads(history.read_bytes())['entries'] if r['operation']['operationId'] == op]
        assert not row.get('completedAt') and ledger.read_bytes() == prior
        assert docker('inspect', '--type', 'container', '--format', '{{.State.Pid}}', cid) == str(original[2])
        restart(stop_only=True)
        frozen = False
    finally:
        if frozen:
            signal.pidfd_send_signal(pid, signal.SIGCONT)
        os.close(pid)

    def detached():
        probe('/prior/', b'retained')
        client = http.client.HTTPConnection('127.0.0.1', 18080, timeout=3)
        try:
            client.request('GET', '/', headers={'Host': 'probe.test'})
            response = client.getresponse()
            assert response.status == 404, response.status
            response.read()
        finally:
            client.close()
        assert (marker.stat().st_ino, marker.read_bytes()) == proof[:2]
        master = int(Path('/run/nginx.pid').read_text())
        assert master == original[0]
        return Path(f'/proc/{master}/task/{master}/children').read_text().strip()

    restart()
    interrupted = terminal(op)
    assert interrupted['state'].lower() == 'interrupted' and delete(key) == interrupted
    assert api(path)['application']['containerId'] == cid and materialized.exists() and ledger.read_bytes() == prior
    workers = detached()
    assert workers and workers != original[1]
    print('PASS confirmed site withdrawal, Core killed before worker removal, original operation interrupted',
          op, original[1], workers, flush=True)

    # Same contents with a different version cannot authorize final cleanup.
    detached_metadata = metadata.read_bytes()
    edited, = json.loads(detached_metadata)
    edited['updatedAt'] = '2026-01-01T00:00:00Z'
    metadata.write_text(json.dumps([edited]))
    try:
        reject = terminal(delete(uuid.uuid4().hex)['operationId'])
        assert reject['state'].lower() == 'failed' and detached() == workers
        assert materialized.exists() and ledger.read_bytes() == prior
        assert docker('inspect', '--type', 'container', '--format', '{{.State.Pid}}', cid) == str(original[2])
    finally:
        metadata.write_bytes(detached_metadata)
    files = snapshot()
    key = uuid.uuid4().hex
    done = terminal(delete(key)['operationId'])
    assert done['state'].lower() == 'succeeded', (done['state'], done.get('problemCode'))
    assert delete(key) == done and not materialized.exists() and snapshot() == files
    assert cid not in docker('ps', '-aq', '--no-trunc').splitlines()
    api(path, expected=404)
    assert detached() == workers and control.read_bytes() == control_file
    assert json.loads(ledger.read_bytes())['entries'] == [
        e for e in json.loads(prior)['entries'] if e['applicationId'] != aid]
    print('PASS detached version drift blocked, original site kept, no second reload, root 404, prior 200, volume retained',
          done['operationId'], workers, flush=True)


def sole_route_checks(api, docker, repository, restart, data):
    """Exercise the native 404 fallback on a dedicated site with no sibling route."""
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    original, = json.loads(metadata.read_bytes())
    blank = sites/'sole.conf'
    with blank.open('x') as stream:
        stream.write('''# Managed by RelaxKonOS. Site: sole
server {
    listen 18086;
    server_name sole.test;
    location / { return 404; }
}
''')
    os.chown(blank, 1101, 1101)
    records = [original, dict(id='sole', serverId=instance, name='sole', routes=[],
               bindings=[dict(domain='sole.test', port=18086)], updatedAt='2026-01-01T00:00:00Z')]
    contexts = provision_tls(api, records) if tls_mode else {}
    empty, before = blank.read_bytes(), site.read_bytes()
    metadata.write_text(json.dumps(records))
    subprocess.run(['nginx', '-t'], check=True, timeout=10)
    subprocess.run(['systemctl', 'reload', 'nginx'], check=True, timeout=10)

    def status(expected, port=18086, domain='sole.test'):
        if tls_mode:
            check_tls(contexts, domain, expected)
            check_tls(contexts, 'probe.test', 200, '/prior/', b'retained')
        until = time.monotonic()+10
        while time.monotonic() < until:
            client = http.client.HTTPConnection('127.0.0.1', port, timeout=2)
            try:
                client.request('GET', '/', headers={'Host': domain})
                response = client.getresponse()
                body = response.read()
                if response.status == expected:
                    assert expected == 404 or body == b'probe-live'
                    return
            except ConnectionRefusedError:
                pass
            finally:
                client.close()
            time.sleep(.1)
        raise AssertionError(('unverified sole site', expected))

    def finish(operation):
        until = time.monotonic()+55
        while (result := api('application-deployments/operations/'+operation['operationId']))['state'].lower() in ('queued', 'running'):
            assert time.monotonic() < until
            time.sleep(.1)
        assert result['state'].lower() == 'succeeded', (result['stage'], result.get('problemCode'))

    status(404)
    route = 'application-deployments/applications'
    app = api(route, dict(name='sole-site', sourceKind='image', hostPort=18087, siteId='sole'), key=uuid.uuid4().hex)
    path = route+'/'+app['id']
    finish(api(path+'/deploy', dict(confirmed=True, source=dict(imageReference=repository+':stable'),
           expectedUpdatedAt=app['updatedAt']), expected=202, key=uuid.uuid4().hex))
    status(200)
    cid = api(path)['application']['containerId']
    finish(api(path, dict(confirmed=True, expectedUpdatedAt=api(path)['application']['updatedAt']), method='DELETE', expected=202, key=uuid.uuid4().hex))
    status(404)
    assert cid not in docker('ps', '-aq', '--no-trunc').splitlines()
    prior, sole = json.loads(metadata.read_bytes())
    assert prior == original, sorted(k for k in set(prior) | set(original)
                                     if k not in prior or k not in original or prior[k] != original[k])
    assert site.read_bytes() == before and sole['routes'] == []
    assert blank.read_bytes() == empty and sole['bindings'] == [dict(domain='sole.test', port=18086)]
    probe('/prior/', b'retained')
    print('PASS sole registered root 404 to 200 to 404, binding preserved and sibling site unchanged', app['id'], flush=True)

    reload_log = Path('/run/route-reloads')
    reject = Path('/run/reject-route-reload')
    def count():
        return len(reload_log.read_text().splitlines())

    def change(target, port):
        current = api(path)['application']
        return api(path, dict(name=current['name'], expectedUpdatedAt=current['updatedAt'], workloadKind='web',
                   readinessLevel='process', hostPort=port, siteId=target), method='PUT', key=uuid.uuid4().hex)

    def action(revision=None, error=None):
        request = (dict(confirmed=True, revisionId=revision, expectedUpdatedAt=api(path)['application']['updatedAt']) if revision else
                   dict(confirmed=True, source=dict(imageReference=repository+':stable'),
                        expectedUpdatedAt=api(path)['application']['updatedAt']))
        endpoint = path+('/rollback' if revision else '/deploy')
        key = uuid.uuid4().hex
        def send():
            return api(endpoint, request, expected=202, key=key)
        operation = send()['operationId']
        until = time.monotonic()+55
        while (result := api('application-deployments/operations/'+operation))['state'].lower() in ('queued', 'running'):
            assert time.monotonic() < until
            time.sleep(.1)
        outcome = (result['state'].lower(), result.get('problemCode'), result.get('recoveryProblemCode'))
        print('checking switch', operation, outcome, flush=True)
        if error:
            assert outcome[:2] == ('failed', 'application-deployment.'+error), outcome
        else:
            assert outcome[0] == 'succeeded', outcome
        return result, send

    def verify_binding(target, port):
        current = api(path)['application']
        records = json.loads((data/'application-deployments/catalog.json').read_bytes())['applications']
        saved, = [row for row in records if row['id'] == current['id']]
        binding = saved.get('publishedRoute')
        if target:
            assert binding['siteId'] == target and binding['port'] == port and binding['instanceId'] == instance
        else:
            assert binding is None
        for item in json.loads(metadata.read_bytes()):
            roots = [r['upstream'] for r in item['routes'] if r['path'] == '/']
            assert roots == (['http://127.0.0.1:'+str(port)] if item['id'] == target else [])
        assert not list(sites.glob('*.rollback'))
        status(200 if target == 'sole' else 404)
        status(200 if target == 'probe' else 404, 18080, 'probe.test')
        probe('/prior/', b'retained')
        assert docker('ps', '-aq', '--no-trunc').splitlines() == [current['containerId']]
        return current

    app = api(route, dict(name='move-site', sourceKind='image', hostPort=18088, siteId='probe'), key=uuid.uuid4().hex)
    path = route+'/'+app['id']
    initial, _ = action()
    first = verify_binding('probe', 18088)
    old = first['containerId']
    original_pid = docker('inspect', '--format', '{{.State.Pid}}', old)
    files = lambda: (site.read_bytes(), blank.read_bytes(), metadata.read_bytes())
    before = files()
    n = count()
    if tls_mode:
        with substitute_pair(contexts):
            api('backup-recovery/applications/'+app['id']+'/export-descriptor', method='POST', expected=409,
                expected_problem='application-deployment.drift_unowned_resource')
            action(error='drift_unowned_resource')
            assert count() == n and files() == before and verify_binding('probe', 18088)['containerId'] == old
            assert docker('inspect', '--format', '{{.State.Pid}}', old) == original_pid
        print('PASS mismatched valid TLS pair denied before export and worker stop, original verified SNI retained', flush=True)
    change('missing', 18089)
    action(error='proxy_unavailable')
    assert count() == n and files() == before and verify_binding('probe', 18088)['containerId'] == old
    assert docker('inspect', '--format', '{{.State.Pid}}', old) == original_pid
    print('PASS unknown destination refused before worker stop, original backend PID', original_pid, flush=True)

    change('sole', 18089)
    reject.touch(exist_ok=False)
    failure, _ = action(error='activation_failed')
    assert failure['recoveryProblemCode'] == 'application-deployment.previous_instance_restored'
    assert not reject.exists() and count() == n+2 and files() == before
    assert verify_binding('probe', 18088)['containerId'] == old
    print('PASS failed systemd reload compensated, two exact files, original metadata and container restored',
          failure['operationId'], flush=True)

    moved, replay = action()
    assert count() == n+3
    active = verify_binding('sole', 18089)
    assert active['containerId'] != old and active['currentRevisionId'] == moved['targetRevisionId']
    restart()
    assert replay() == moved and count() == n+3
    assert verify_binding('sole', 18089)['containerId'] == active['containerId']
    print('PASS moved probe to sole with one reload, original traffic retained, exact replay after Core restart',
          app['id'], moved['operationId'], flush=True)

    rolled, _ = action(initial['targetRevisionId'])
    assert count() == n+4
    restored = verify_binding('probe', 18088)
    assert restored['siteId'] == 'sole' and restored['currentRevisionId'] == initial['targetRevisionId']
    # Export while the draft still points to sole. The rollback made probe authoritative.
    descriptor = 'backup-recovery/applications/'+app['id']+'/'
    encoded = api(descriptor+'export-descriptor', method='POST')['data']
    envelope = base64.b64decode(encoded, validate=True)
    assert all(value not in envelope for value in (b'probe.test', b'sole.test', restored['containerId'].encode()))
    retained = api(path)['revisions']
    assert {'missing', 'probe', 'sole'} <= {r['siteId'] for r in retained}
    pinned = files()
    pinned_pid = docker('inspect', '--format', '{{.State.Pid}}', restored['containerId'])

    def fresh_catalog():
        assert (data/'application-deployments/catalog.json').is_file()
        data.rename('/opt/switch-private-data-'+uuid.uuid4().hex)
        data.mkdir(mode=0o700)
        os.chown(data, 1101, 1101)

    restart(fresh_catalog)
    api(path, expected=404)
    restore = descriptor+'restore-descriptor'
    body = dict(data=encoded, confirmed=True)
    key = uuid.uuid4().hex
    # This unrelated draft only collides with the active port, never with the exported draft.
    api(route, dict(name='other-port', sourceKind='image', hostPort=18088), key=uuid.uuid4().hex)
    api(restore, body, expected=409, key=key, expected_problem='application-deployment.definition_conflict')
    api(path, expected=404)
    assert count() == n+4 and files() == pinned
    restart(fresh_catalog)
    baseline = metadata.read_bytes()
    changed = json.loads(baseline)
    next(r for r in changed if r['id'] == 'probe')['updatedAt'] = '2026-01-01T00:00:00Z'
    metadata.write_text(json.dumps(changed))
    try:
        api(restore, body, expected=409, key=key, expected_problem='application-deployment.drift_unowned_resource')
        api(path, expected=404)
    finally:
        metadata.write_bytes(baseline)
    if tls_mode:
        with substitute_pair(contexts):
            api(restore, body, expected=409, key=key, expected_problem='application-deployment.drift_unowned_resource')
            api(path, expected=404)
            status(200, 18080, 'probe.test')
        print('PASS valid replacement pair denied on restore with unchanged live SNI', flush=True)
    reconnected = api(restore, body, expected=201, key=key)
    assert reconnected['siteId'] == 'sole' and reconnected['hostPort'] == 18089
    assert reconnected['containerId'] == restored['containerId']
    assert reconnected['currentRevisionId'] == initial['targetRevisionId']
    restart()
    assert api(restore, body, expected=201, key=key) == reconnected and api(path)['revisions'] == retained
    assert verify_binding('probe', 18088)['containerId'] == restored['containerId']
    assert count() == n+4 and files() == pinned and docker('inspect', '--format', '{{.State.Pid}}', restored['containerId']) == pinned_pid
    print('PASS independent descriptor restored active probe and pending sole, active port conflict and version drift denied, exact replay',
          hashlib.sha256(envelope).hexdigest(), pinned_pid, len(retained), flush=True)
    change(None, 18089)
    withdrawn, _ = action()
    assert count() == n+5 and verify_binding(None, 18089)['currentRevisionId'] == withdrawn['targetRevisionId']
    finish(api(path, dict(confirmed=True, expectedUpdatedAt=api(path)['application']['updatedAt']), method='DELETE', expected=202, key=uuid.uuid4().hex))
    assert count() == n+5 and not docker('ps', '-aq')
    print('PASS rollback restored original route and port without replacing draft, explicit withdrawal and no reload on delete',
          rolled['operationId'], withdrawn['operationId'], flush=True)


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
    review = api('backup-recovery/backups/'+ids[0]+'/restore-preflight')
    assert review['canRestore'] and review['restoreProof']
    restore = dict(newApplicationName='probe-restored', confirmed=True, restoreProof=review['restoreProof'])
    replay = uuid.uuid4().hex
    restored = crash_after_commit(api, restart, data, first, restore, 'POST', replay, 'restore',
                                  restore['newApplicationName'])
    api(second, restore, expected=409, key=replay)
    api(first, dict(restore, newApplicationName='different'), expected=409, key=replay)
    assert api(first, restore, expected=201, key=replay)['id'] == restored['id']
    assert restored['desiredState'].lower() == 'stopped' and restored['id'] != committed['id']
    assert not any(a['name'] == 'different' for a in api(prefix))
    print('PASS different target and body denied for update and restore, exact replay, stopped copy', restored['id'], flush=True)


def verify(api, docker, restart, data, repository, calls, env, handoff, grant):
    assert data.resolve() == Path('/opt/server/data')
    assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
    probe('/prior/', b'retained')
    if tls_mode:
        sole_route_checks(api, docker, repository, restart, data)
        print('PASS verified two HTTPS sites through failed and successful switch, rollback, recovery and withdrawal', flush=True)
        return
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
    other = api(prefix+'applications', dict(name='other-site', sourceKind='image', hostPort=18081,
                siteId='probe'), key=uuid.uuid4().hex)
    api(route, req, expected=409, key=replay)
    api(path, expected=404)
    assert api(prefix+'applications/'+other['id'])['application']['siteId'] == 'probe'
    other_path = prefix+'applications/'+other['id']
    remove = api(other_path, dict(confirmed=True, expectedUpdatedAt=api(other_path)['application']['updatedAt']), method='DELETE', expected=202, key=uuid.uuid4().hex)
    until = time.monotonic()+25
    while (result := api(prefix+'operations/'+remove['operationId']))['state'].lower() in ('queued', 'running'):
        assert time.monotonic() < until
        time.sleep(.1)
    assert result['state'].lower() == 'succeeded' and observed() == original and snapshot() == files
    print('PASS unpublished draft with same site and port removed without touching running site', other['id'], flush=True)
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
    focused = Path('/opt/site-removal-only').exists()
    if not focused:
        definition_checks(api, handoff, restart, data)
        disconnect_checks(api, restart, data)
        publication_checks(api, restart, data)
        assert observed() == original and snapshot() == files
        print('PASS exact route, original worker and backend, prior traffic, same-key replay and no registry calls added',
              original, flush=True)
        deletion_checks(api, docker, restart, data, repository, calls)
        assert observed()[:-1] == original[:-1] and snapshot() == files
        print('PASS original site, worker, mounts and routes survived both deletion cuts', aid, flush=True)
    site_removal_checks(api, docker, restart, data, path, cid, original, observed, snapshot, marker, proof, materialized, grant)
    if focused:
        sole_route_checks(api, docker, repository, restart, data)
