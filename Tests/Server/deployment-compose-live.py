"""Two-service managed catalog lifecycle, only in a disposable nspawn Docker engine."""
import http.client
import io
import json
import os
from pathlib import Path
import re
import runpy
import secrets
import subprocess
import tarfile
import time
import uuid

worker = runpy.run_path('/opt/template-worker.py')
entrypoint = ['/usr/bin/python3', '-IS', '-c', r'''
import _socket as sock
import os
database = 'DB_KEY' in os.environ
if database:
    import _sqlite3
    db = _sqlite3.connect('/state/marker.db')
    db.execute("CREATE TABLE IF NOT EXISTS state (id INTEGER PRIMARY KEY, marker TEXT)")
    db.commit()
listener = sock.socket()
listener.setsockopt(sock.SOL_SOCKET, sock.SO_REUSEADDR, 1)
listener.bind(('0.0.0.0', 5432 if database else 8080))
listener.listen()
while True:
    fd, _ = listener._accept()
    client = sock.socket(fileno=fd)
    client.settimeout(3)
    try:
        data = client.recv(8192)
        if database:
            key, marker = data.decode().split(' ', 1)
            if key != os.environ['DB_KEY']:
                continue
            if marker:
                assert len(marker) == 64 and marker.isalnum()
                db.execute("INSERT OR REPLACE INTO state VALUES(1,?)", (marker,))
                db.commit()
            row = db.execute("SELECT marker FROM state WHERE id=1").fetchone()
            client.sendall(row[0].encode() if row else b'empty')
        else:
            path = data.split(b' ')[1]
            marker = path[7:] if path.startswith(b'/write/') else b''
            peer = sock.socket()
            peer.settimeout(2)
            try:
                peer.connect(('db', 5432))
                peer.sendall(os.environ['WEB_KEY'].encode() + b' ' + marker)
                result = peer.recv(100)
                if result:
                    client.sendall(b'HTTP/1.1 200 OK\r\nConnection: close\r\n\r\n' + result)
            finally:
                peer.close()
    except (ValueError, IndexError, OSError):
        pass
    finally:
        client.close()
''']


def worker_layer():
    import _sqlite3
    buffer = io.BytesIO(worker['worker_layer']())
    ext = Path(_sqlite3.__file__)
    linked = subprocess.check_output(['ldd', str(ext)], text=True, timeout=8)
    assert 'not found' not in linked
    paths = [ext, *(ext.parent.parent/'collections').glob('*.py')] + [Path(p) for p in re.findall(r'(?<!\S)(/[^ ]+) +\(0x', linked)]
    with tarfile.open(fileobj=buffer, mode='a', format=tarfile.USTAR_FORMAT) as archive:
        for source in paths:
            assert source.resolve(strict=True).is_relative_to('/usr/lib')
            name = str(source)[1:]
            if name in archive.getnames():
                continue
            data = source.read_bytes()
            info = tarfile.TarInfo(name)
            info.mode, info.size = 0o755, len(data)
            archive.addfile(info, io.BytesIO(data))
    return buffer.getvalue()


def configure(env):
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    profile = Path('/opt/compose-profile')
    profile.mkdir(mode=0o700)
    os.chown(profile, 1101, 1101)
    compose = Path('/var/lib/relaxkonos/docker-compose')
    compose.mkdir(mode=0o700, parents=True, exist_ok=True)
    os.chown(compose, 1101, 1101)
    env.update(HOME=str(profile), ApplicationDeployments__EnableManagedComposePreview='true',
               ApplicationDeployments__HealthCheckIntervalSeconds='1', ApplicationDeployments__HealthCheckTimeoutSeconds='15')


def verify(api, docker, restart, data, repository, calls, env, handoff, *, digest):
    assert data.resolve() == Path('/opt/server/data')
    assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
    assert not docker('ps', '-aq') and not docker('volume', 'ls', '-q')
    assert re.fullmatch(r'127\.0\.0\.1:\d+/demo', repository)
    prefix = 'application-deployments/'
    template = 'retention-duo'
    image = repository+'@'+digest

    def setup():
        web = dict(id='web', imageReference=image, containerPort=8080, volumes=[], dependsOn=['db'])
        db = dict(id='db', imageReference=image, containerPort=5432, dependsOn=[],
                  volumes=[dict(name='storage', containerPath='/state', readOnly=False)])
        field = dict(id='password', type='secret', required=True,
                     bindings=[dict(service='web', environmentName='WEB_KEY'), dict(service='db', environmentName='DB_KEY')],
                     labels=dict(en='Input', zh='输入', ja='入力'))
        release = dict(id=template, version='1.0.0', purpose='Test', description='Managed database retention',
                       webService='web', healthPath='/healthz', services=[web, db], fields=[field])
        directory = data.parent/'Assets'/'ApplicationCatalog'
        assert directory.resolve(strict=True) == Path('/opt/server/Assets/ApplicationCatalog')
        with (directory/(template+'.json')).open('x') as stream:
            json.dump(dict(schemaVersion='3', release=release), stream)

    def wait(operation, expected='succeeded'):
        until = time.monotonic()+90
        while (result := api(prefix+'operations/'+operation['operationId']))['state'].lower() in ('queued', 'running'):
            assert time.monotonic() < until
            time.sleep(.3)
        if result['state'].lower() != expected:
            print('fixture outcome', result['stage'], result.get('problemCode'), result.get('recoveryProblemCode'), flush=True)
            raise AssertionError('unexpected managed operation state')
        return result

    def visit(port, path='/'):
        client = http.client.HTTPConnection('127.0.0.1', port, timeout=5)
        try:
            client.request('GET', path)
            response = client.getresponse()
            assert response.status == 200
            return response.read().decode()
        finally:
            client.close()

    def install(name, port):
        password = secrets.token_hex(32)
        request = dict(templateId=template, templateVersion='1.0.0', name=name, hostPort=port,
                       fields=[dict(id='password', value=password)], confirmed=True)
        key = uuid.uuid4().hex
        start = api(prefix+'catalog/install', request, expected=202, key=key)
        application = start['application']['id']
        revision = wait(start['operation'])['targetRevisionId']
        path = prefix+'applications/'+application
        assert api(path)['application']['currentRevisionId'] == revision
        assert visit(port) == 'empty'
        marker = secrets.token_hex(32)
        assert visit(port, '/write/'+marker) == visit(port) == marker
        ids = docker('ps', '-aq', '--no-trunc', '--filter', 'label=relaxkonos.application-id='+application).splitlines()
        assert len(ids) == 2
        rows = json.loads(docker('inspect', *ids))
        db, = (r for r in rows if r['Config']['Labels']['com.docker.compose.service'] == 'db')
        assert not db['HostConfig']['PortBindings'] and not any((db['NetworkSettings']['Ports'] or {}).values())
        volume, = (v['Name'] for v in db['Mounts'] if v['Type'] == 'volume' and v['Destination'] == '/state')
        assert password not in (data/'application-deployments/secrets.json').read_text()
        return path, revision, volume, marker, ids, start['operation']

    restart(offline=setup)
    print('PASS private managed engine', docker('version', '--format', '{{.Server.Version}}'),
          'Compose', docker('compose', 'version', '--short'), 'image', digest, flush=True)
    path, revision, volume, marker, ids, operation = install('managed-duo', 18089)
    print('PASS managed two-service template stored a marker through HTTP in an unpublished database', flush=True)
    restart()
    assert api(path)['application']['currentRevisionId'] == revision
    assert visit(18089) == marker and docker('volume', 'ls', '-q') == volume
    assert sorted(ids) == sorted(docker('ps', '-q', '--no-trunc').splitlines())
    print('PASS managed database marker and original revision recovered after Core restart', flush=True)

    root = data/'application-deployments'

    def proof():
        rows = json.loads((root/'catalog.json').read_bytes())['applications']
        row, = (row for row in rows if row['id'] == operation['applicationId'])
        value = row['managedComposeProof']
        assert len(value) > 64 and value not in json.dumps(api(path))
        return value

    def before_completion():
        # Reopen only the application ledger just before completion. The Docker
        # receipt, verified catalog and actual resources remain as installed.
        ledger = root/'operations.json'
        state = json.loads(ledger.read_bytes())
        item, = (entry for entry in state['entries'] if entry['operation']['operationId'] == operation['operationId'])
        op = item['operation']
        assert op['state'].lower() == 'succeeded' and item['compose']['receiptId']
        op.update(state='running', stage='deactivating' if op['kind'].lower() == 'delete' else 'activating')
        if 'completedAt' in op:
            op['completedAt'] = None
        ledger.write_text(json.dumps(state))

    original = proof()
    restart(offline=before_completion)
    assert wait(operation)['targetRevisionId'] == revision and proof() == original
    assert sorted(ids) == sorted(docker('ps', '-q', '--no-trunc').splitlines()) and visit(18089) == marker
    print('PASS managed activation replay confirmed original engine resources and kept encrypted proof', flush=True)

    def retain(key, expected='succeeded'):
        return wait(api(path, dict(confirmed=True, deleteVolumes=False), method='DELETE',
                        key=key, expected=202), expected)

    def reinstall(expected='succeeded'):
        return wait(api(path+'/catalog-reinstall', dict(revisionId=revision, confirmed=True),
                        expected=202, key=uuid.uuid4().hex), expected)

    network, = docker('network', 'ls', '-q', '--no-trunc', '--filter',
                      'label=relaxkonos.application-id='+operation['applicationId']).splitlines()
    db, = (row for row in json.loads(docker('inspect', *ids)) if row['Config']['Labels']['com.docker.compose.service'] == 'db')
    location = db['Mounts'][0]['Source']
    assert Path(location) == Path('/var/lib/rk-docker/volumes')/volume/'_data'
    assert (Path(location)/'marker.db').is_file()
    secrets_file = root/'secrets.json'
    before = secrets_file.read_bytes()
    other = docker('create', '--network', 'none', '--volume', volume+':/test:ro', image)
    assert retain(uuid.uuid4().hex, 'failed')['problemCode'] == 'application-deployment.resource_conflict'
    assert sorted(ids) == sorted(docker('ps', '-q', '--no-trunc').splitlines()) and visit(18089) == marker
    assert docker('rm', other) == other
    print('PASS stopped third container referencing the volume prevented any service shutdown', flush=True)

    key = uuid.uuid4().hex
    operation = retain(key)
    assert not docker('ps', '-aq') and network not in docker('network', 'ls', '-q', '--no-trunc').splitlines()
    assert docker('volume', 'ls', '-q') == volume and (Path(location)/'marker.db').is_file()
    assert api(path)['application']['desiredState'].lower() == 'retained'
    assert proof() == original and secrets_file.read_bytes() == before
    restart(offline=before_completion)
    assert retain(key)['operationId'] == operation['operationId'] and proof() == original
    assert api(path)['application']['currentRevisionId'] == revision and not docker('ps', '-aq')
    print('PASS managed retention removed only original services and network and recovered its receipt with volume and secrets intact', flush=True)

    other = docker('create', '--network', 'none', '--volume', location+':/test:ro', image)
    assert reinstall('failed')['problemCode'] == 'application-deployment.resource_conflict'
    assert docker('rm', other) == other and not docker('ps', '-aq') and proof() == original
    operation = reinstall()
    assert operation['targetRevisionId'] == revision and visit(18089) == marker and secrets_file.read_bytes() == before
    fresh = docker('ps', '-q', '--no-trunc').splitlines()
    assert len(fresh) == 2 and not set(fresh).intersection(ids)
    assert docker('volume', 'ls', '-q') == volume and proof() != original
    ids, original = fresh, proof()
    restart(offline=before_completion)
    assert wait(operation)['targetRevisionId'] == revision and proof() == original and visit(18089) == marker
    print('PASS managed reinstall refused a bind consumer then restored the original revision and business marker with new containers', flush=True)

    def replace_database():
        before_completion()
        rows = json.loads(docker('inspect', *ids))
        db, = (r for r in rows if r['Config']['Labels']['com.docker.compose.service'] == 'db')
        network, = db['NetworkSettings']['Networks']
        name = db['Name'].lstrip('/')
        key, = (v.split('=', 1)[1] for v in db['Config']['Env'] if v.startswith('DB_KEY='))
        assert db['Id'] in ids and db['Mounts'][0]['Name'] == volume and db['Config']['Image'] == image
        assert docker('stop', '-t', '2', db['Id']) == db['Id']
        assert docker('rm', db['Id']) == db['Id']
        args = ['docker', 'run', '--detach', '--name', name, '--network', network, '--network-alias', 'db',
                '--volume', volume+':/state', '--env', 'DB_KEY']
        for label, value in db['Config']['Labels'].items():
            args += ['--label', label+'='+value]
        replacement = subprocess.check_output([*args, image], env=dict(os.environ, DB_KEY=key), timeout=25, text=True).strip()
        assert replacement not in ids and docker('inspect', '-f', '{{.Id}}', name) == replacement
        for _ in range(20):
            try:
                if visit(18089) == marker:
                    return
            except (OSError, http.client.HTTPException):
                pass
            time.sleep(.25)
        raise AssertionError('replacement must serve the original marker before recovery')

    restart(offline=replace_database)
    outcome = wait(operation, 'interrupted')
    assert outcome['recoveryProblemCode'] == 'application-deployment.managed_compose_outcome_unknown'
    assert proof() == original and visit(18089) == marker
    assert len(set(ids) & set(docker('ps', '-q', '--no-trunc').splitlines())) == 1
    print('PASS healthy same-name database replacement left the original Compose receipt fenced and marker intact', flush=True)
