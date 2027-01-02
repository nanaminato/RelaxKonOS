"""Retained protected secrets and read-only mounts in the private deployment fixture."""
import base64
import json
import os
from pathlib import Path
import secrets
import time
import uuid


root = Path('/opt/retained-deployment-secrets')
profile = Path('/opt/retained-service-profile')
destination = '/run/relaxkonos/secrets'


def configure(env):
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    for directory in (profile, root):
        directory.mkdir(mode=0o700)
        os.chown(directory, 1101, 1101)
    env.update(HOME=str(profile), ApplicationDeployments__SecretDirectory=str(root))


def verify_purge(api, launch, purge_status, data, env):
    """Check the real purge command with Core stopped. Use only the disposable private data tree."""
    import sqlite3
    assert data.resolve() == Path('/opt/server/data')
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    managed = data/'retained-config'
    managed.mkdir(mode=0o700)
    os.chown(managed, 1101, 1101)
    setting = 'ApplicationDeployments__SecretDirectory'
    previous = env[setting]
    env[setting] = str(managed)
    process = launch()
    try:
        value = secrets.token_hex(24)
        app = api('application-deployments/applications', dict(name='probe-clear', workloadKind='worker',
                  sourceKind='image', readinessLevel='process', healthCheckPath=None,
                  configuration=[dict(name='RK_PRIVATE', isSecret=True, value=value)]), key=uuid.uuid4().hex)
        assert app['configuration'][0]['secretVersion'] == 1
    finally:
        process.terminate()
        process.wait(timeout=25)
    ledger = managed/'secrets.json'
    assert list(managed.iterdir()) == [ledger]
    before = ledger.stat().st_ino, ledger.read_bytes()
    assert before[1] and value.encode() not in before[1]
    (data/'application-deployments').rename('/opt/isolated-purge-catalog')
    env[setting] = previous
    env['Modules__ApplicationDeployments__Enabled'] = 'false'
    process = launch()
    try:
        api('application-deployments/applications', expected=404)
    finally:
        process.terminate()
        process.wait(timeout=25)
    with sqlite3.connect(data/'relaxkonos.db') as db:
        rows = db.execute('SELECT relative_path FROM application_deployment_roots').fetchall()
        assert ('data/retained-config',) in rows and not any(str(root) in row for row in rows)
    db.close()
    print('PASS retired configuration directory recorded with module disabled', flush=True)
    assert purge_status() == 66, 'retained directory did not block purge'
    held = Path('/opt/isolated-configuration')
    managed.rename(held)
    assert purge_status() == 0, 'empty platform should admit preview'
    managed.symlink_to(held, target_is_directory=True)
    assert purge_status() == 66, 'link must block purge'
    managed.unlink()
    held.rename(managed)
    assert purge_status() == 66
    assert (ledger.stat().st_ino, ledger.read_bytes()) == before
    managed.rename(held)
    assert purge_status() == 0
    del env['Modules__ApplicationDeployments__Enabled']
    print('PASS offline purge gate 66/0/66/66/0, retained ledger unchanged, symlink refused', flush=True)
    verify_certificate_purge(api, launch, purge_status, data, env)


def verify_certificate_purge(api, launch, purge_status, data, env):
    """Keep the material while replacing the private Core directory and retiring the certificate module."""
    import hashlib
    import sqlite3
    assert data.resolve() == Path('/opt/server/data')
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    old = env['Certificate__StorageRoot']
    managed = data/'custom-material'
    env.update(Modules__Certificates__Enabled='true', Certificate__StorageRoot=str(managed))
    process = launch()
    try:
        order = api('certificates/self-signed', dict(domains=['retained.test'], validityDays=1),
                    expected=202, key=uuid.uuid4().hex)
        until = time.monotonic()+20
        while (receipt := api('certificates/operations/'+order['operationId']))['state'].lower() in ('queued', 'running'):
            assert time.monotonic() < until
            time.sleep(.1)
        assert receipt['state'].lower() == 'succeeded', receipt.get('problemCode')
    finally:
        process.terminate()
        process.wait(timeout=25)
    identifier = str(uuid.UUID(receipt['certificateId']))
    leaf = managed/identifier
    assert (leaf/'current.json').is_file() and (leaf/'nginx-private.key').stat().st_size > 0

    def snapshot():
        return {p.relative_to(managed): (p.stat().st_ino, hashlib.sha256(p.read_bytes()).digest())
                for p in managed.rglob('*') if p.is_file()}

    before = snapshot()
    held = Path('/opt/isolated-material')
    managed.rename(held)
    data.rename('/opt/isolated-certificate-catalog')
    data.mkdir(mode=0o700)
    os.chown(data, 1101, 1101)
    held.rename(managed)
    env['Modules__Certificates__Enabled'] = 'false'
    for location in (str(managed), old):
        env['Certificate__StorageRoot'] = location
        process = launch()
        try:
            api('certificates', expected=404)
        finally:
            process.terminate()
            process.wait(timeout=25)
    with sqlite3.connect(data/'relaxkonos.db') as db:
        assert db.execute('SELECT version FROM relaxkonos_host_schema_migrations WHERE version >= 42 ORDER BY version'
                          ).fetchall() == [(42,), (43,), (44,), (45,)]
        assert db.execute('SELECT COUNT(*) FROM docker_compose_roots').fetchone() == (0,)
        for table in ('certificate_records', 'certificate_deployment_records', 'acme_account_records'):
            assert db.execute('SELECT COUNT(*) FROM '+table).fetchone() == (0,)
        assert db.execute('SELECT relative_path FROM certificate_material_roots ORDER BY relative_path').fetchall() == [
            ('data/certificates',), ('data/custom-material',)]
    db.close()
    print('PASS issued managed leaf', identifier, 'schema 44, empty certificate metadata, retired root registered with module off',
          flush=True)
    assert purge_status() == 66
    managed.rename(held)
    assert purge_status() == 0
    managed.symlink_to(held, target_is_directory=True)
    assert purge_status() == 66
    managed.unlink()
    held.rename(managed)
    assert purge_status() == 66
    assert snapshot() == before
    managed.rename(held)
    assert purge_status() == 0
    del env['Modules__Certificates__Enabled']
    print('PASS offline certificate purge gate 66/0/66/66/0, linked directory refused, all', len(before),
          'files unchanged', flush=True)


def verify(api, docker, restart, data, repository, calls, env, handoff):
    assert data.resolve() == Path('/opt/server/data')
    assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
    assert not docker('ps', '-aq') and not docker('volume', 'ls', '-q')
    prefix = 'application-deployments/'
    values = [secrets.token_hex(32) for _ in range(3)]
    variable = 'RK_FIXTURE'
    definition = dict(name='probe-secret', workloadKind='worker', readinessLevel='process',
                      healthCheckPath=None, volumes=[dict(name='state', containerPath='/state', readOnly=False)])

    def config(index):
        return [dict(name=variable, isSecret=True, value=values[index])]

    def private(raw):
        assert all(value.encode() not in raw for value in values), 'secret present outside protected data'

    app = api(prefix+'applications', dict(definition, sourceKind='image', configuration=config(0)), key=uuid.uuid4().hex)
    aid = str(uuid.UUID(app['id']))
    path = prefix+'applications/'+aid
    backup = 'backup-recovery/applications/'+aid+'/'
    print('PASS created versioned configuration and volume application', aid, flush=True)

    def rotate(index):
        update = dict(definition, configuration=config(index), expectedUpdatedAt=api(path)['application']['updatedAt'])
        response = api(path, update, method='PUT', key=uuid.uuid4().hex)
        assert response['configuration'][0]['secretVersion'] == index+1

    def run(revision=None):
        if revision:
            action, body = 'rollback', dict(revisionId=revision, expectedUpdatedAt=api(path)['application']['updatedAt'], confirmed=True)
        else:
            action = 'deploy'
            body = dict(confirmed=True, source=dict(imageReference=repository+':stable'),
                        expectedUpdatedAt=api(path)['application']['updatedAt'])
        operation = api(path+'/'+action, body, expected=202, key=uuid.uuid4().hex)['operationId']
        until = time.monotonic()+75
        while (result := api(prefix+'operations/'+operation))['state'].lower() in ('queued', 'running'):
            assert time.monotonic() < until
            time.sleep(.2)
        assert result['state'].lower() == 'succeeded', (action, result['stage'], result.get('problemCode'))
        return result['targetRevisionId']

    def check_mount(index, revision):
        view = api(path)['application']
        assert view['currentRevisionId'] == revision
        cid = view['containerId']
        raw = docker('inspect', '--type', 'container', cid)
        private(raw.encode())
        item, = json.loads(raw)
        assert item['Id'] == cid and item['State']['Running'] and item['RestartCount'] == 0
        assert variable+'_FILE='+destination+'/'+variable in item['Config']['Env']
        bind, = (mount for mount in item['Mounts'] if mount['Type'] == 'bind')
        volume, = (mount for mount in item['Mounts'] if mount['Type'] == 'volume')
        directory = root/'mounts'/uuid.UUID(aid).hex/uuid.UUID(revision).hex
        assert Path(bind['Source']) == directory and bind['Destination'] == destination and not bind['RW']
        file = directory/variable
        assert file.read_text() == values[index] and file.stat().st_mode & 0o777 == 0o600
        return cid, item['State']['Pid'], item['State']['StartedAt'], file, file.stat().st_ino, volume['Name']

    def export():
        payload = api(backup+'export-descriptor', method='POST')['data']
        private(base64.b64decode(payload, validate=True))
        return dict(confirmed=True, data=payload)

    first = run()
    initial = check_mount(0, first)
    rotate(1)
    second = run()
    current = check_mount(1, second)
    assert first != second and initial[0] != current[0] and initial[-1] == current[-1]
    old = export()
    rotate(2)
    latest = export()
    assert check_mount(1, second) == current
    requests = len(calls)
    print('PASS revisions', first, second, 'mounted version 2, definition version 3, worker', current[0], current[1], flush=True)

    def check_disk():
        for file in (data/'application-deployments').glob('*.json'):
            private(file.read_bytes())
        private((root/'secrets.json').read_bytes())
        assert not (data/'application-deployments/secrets.json').exists()

    check_disk()

    def fresh():
        assert (data/'application-deployments/catalog.json').is_file()
        data.rename('/opt/old-secret-data')
        data.mkdir(mode=0o700)
        os.chown(data, 1101, 1101)

    restart(fresh)
    api(path, expected=404)
    route = backup+'restore-descriptor'
    replay = uuid.uuid4().hex

    def reject():
        api(route, latest, expected=409, key=replay)
        api(path, expected=404)

    api(route, old, expected=409, key=uuid.uuid4().hex)
    api(path, expected=404)
    material = current[3]
    saved = root/'saved-material'
    material.rename(saved)
    reject()
    material.symlink_to(saved)
    reject()
    material.unlink()
    saved.rename(material)
    material.write_text('changed')
    reject()
    material.write_text(values[1])
    material.chmod(0o644)
    reject()
    material.chmod(0o600)
    ledger = root/'secrets.json'
    ledger.rename(root/'saved-ledger')
    reject()
    (root/'saved-ledger').rename(ledger)
    print('PASS pre-rotation descriptor, absent file, link, changed value, open permissions and missing ledger refused', flush=True)

    def restore():
        response = api(route, latest, expected=201, key=replay)
        private(json.dumps(response).encode())
        entry, = response['configuration']
        assert entry['isSecret'] and entry['secretVersion'] == 3 and entry.get('value') is None
        assert response['id'] == aid and response['containerId'] == current[0]

    restore()
    assert check_mount(1, second) == current
    restart()
    restore()
    assert check_mount(1, second) == current and len(calls) == requests
    snapshot = api(path)
    assert not snapshot['operations'] and [row['id'] for row in snapshot['revisions']] == [second, first]
    assert [row['configuration'][0]['secretVersion'] for row in snapshot['revisions']] == [2, 1]
    check_disk()
    print('PASS rebind and replay masked values, worker and file unchanged, requests', requests, flush=True)
    def access(control):
        listing = api(prefix+'applications')
        detail = api(path)
        history = api(path+'/revisions')
        assert [row['id'] for row in listing] == [aid]
        assert [row['id'] for row in history] == [second, first]
        for row, version in [(listing[0], 3), (detail['application'], 3), (history[0], 2), (history[1], 1),
                             (detail['revisions'][0], 2), (detail['revisions'][1], 1)]:
            entry, = row['configuration']
            assert entry['isSecret'] and entry['name'] == variable and entry['secretVersion'] == version
            assert entry.get('value') == (values[version-1] if control else None)
        if not control:
            private(json.dumps([listing, detail, history]).encode())
            api(backup+'export-descriptor', method='POST', expected=403)
            api(route, latest, expected=403, key=replay)
            api(path+'/stop', dict(confirmed=True), expected=403, key=uuid.uuid4().hex)

    access(True)
    handoff(access)
    assert current == check_mount(1, second) and len(calls) == requests
    print('PASS old session masked all deployment reads and denied export, restore and stop; new controller verified 3 versions', flush=True)
    assert run(first) == first
    rolled = check_mount(0, first)
    assert rolled[0] != current[0] and rolled[-1] == current[-1] and not material.exists()
    assert docker('ps', '-aq', '--no-trunc') == rolled[0]
    check_disk()
    print('PASS real rollback to original version 1, same volume, replacement', rolled[0], flush=True)

    # The disposable worker and volume are isolated from the host engine.
    reviewed_deletions = {}

    def remove(key):
        if key not in reviewed_deletions:
            reviewed_deletions[key] = api(path)['application']['updatedAt']
        response = api(path, dict(confirmed=True, deleteVolumes=False, expectedUpdatedAt=reviewed_deletions[key]), method='DELETE', key=key, expected=202)
        until = time.monotonic() + 60
        while True:
            result = api(prefix+'operations/'+response['operationId'])
            if result['state'].lower() not in ('queued', 'running'):
                return result
            assert time.monotonic() < until
            time.sleep(.2)

    unknown = rolled[3].parent/'not-a-deployment-input'
    marker = secrets.token_bytes(32)
    with unknown.open('xb') as stream:
        stream.write(marker)
    rejected = remove(uuid.uuid4().hex)
    assert rejected['state'].lower() == 'failed' and rejected['problemCode'].endswith('resource_conflict')
    assert unknown.read_bytes() == marker and check_mount(0, first) == rolled
    unknown.unlink()
    print('PASS unrelated file blocked deletion before stop, existing worker and secret remained intact', flush=True)
    key = uuid.uuid4().hex
    removed = remove(key)
    assert removed['state'].lower() == 'succeeded'
    assert not rolled[3].parent.exists() and not docker('ps', '-aq')
    assert docker('volume', 'ls', '-q') == rolled[-1]
    api(path, expected=404)
    assert remove(key)['operationId'] == removed['operationId']
    print('PASS verified mount removed after rollback, named volume retained and deletion replayed', flush=True)
