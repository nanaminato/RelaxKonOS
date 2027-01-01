"""Run only under run-container-interruption-linux.sh, with a private login and database."""
import base64
from contextlib import contextmanager
import struct
from concurrent.futures import ThreadPoolExecutor
import http.client
import json
import os
from pathlib import Path
import re
import secrets
import socket
import sqlite3
import subprocess
import time
import uuid

assert {name for _, name in socket.if_nameindex()} == {"lo"}
ledgers = os.environ.get('RK_PRIVATE_LEDGERS') == '1'
engine_test = os.environ.get('RK_ENGINE_TEST') == '1'
assert not Path('/etc/shadow').exists()
if engine_test:
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    assert not Path('/run/docker.sock').exists()
    assert Path('/etc/systemd/system/docker.service').read_text().startswith('[Unit]\nDescription=Disposable Docker daemon\n')
else:
    assert os.environ.get('container') == 'systemd-nspawn'
server = Path('/opt/server')
helper = Path('/opt/privileged-helper/RelaxKonOS.PrivilegedHelper')
data = server / 'data'
if Path('/opt/test-catalog-handoff').is_file():
    assert engine_test
    storage = Path('/opt/state/server')
    storage.mkdir(mode=0o700, parents=True)
    data.symlink_to(storage, target_is_directory=True)
else:
    data.mkdir(mode=0o700)
os.chown(data, 1101, 1101)
password = secrets.token_hex(32)
hashed = subprocess.check_output(['openssl', 'passwd', '-6', '-stdin'], input=password + '\n', text=True).strip()
with open('/etc/shadow', 'x') as shadow:
    os.fchmod(shadow.fileno(), 0o600)
    shadow.write('root:!:20000:0:99999:7:::\nrktest:' + hashed + ':20000:0:99999:7:::\n')
config = Path('/etc/relaxkonos/privileged-helper.json')
ipc = Path('/run/relaxkonos/privileged.sock')
ipc.parent.mkdir(mode=0o750)
with config.open('x') as stream:
    os.fchmod(stream.fileno(), 0o600)
    json.dump(dict(socketPath=str(ipc), socketGroupId=1101, allowedUids=[1101], maximumConcurrentRequests=8), stream)
env = dict(PATH='/usr/sbin:/usr/bin:/sbin:/bin', HOME=str(data), DOTNET_ENVIRONMENT='Production',
           Server__Mode='system', Identity__LinuxPamTransport='helper', Privileges__Backend='helper',
           PrivilegedHelper__SocketPath=str(ipc), Storage__Provider='sqlite', Storage__DatabasePath=str(data/'relaxkonos.db'),
           Observability__LogDirectory=str(data/'logs'), Observability__AuditDatabasePath=str(data/'audit.db'),
           Observability__InstanceId=str(uuid.uuid4()), Observability__AuditHmacKey=base64.b64encode(secrets.token_bytes(32)).decode(),
           GuardianAgent__Enabled='false', ASPNETCORE_URLS='http://127.0.0.1:15514', Jwt__Secret=secrets.token_hex(48),
           Jwt__Issuer='RelaxKonOS.Server', Jwt__Audience='RelaxKonOS.Client', Certificate__StorageRoot=str(data/'certificates'))

tablet_tls = None
if Path('/opt/test-recovery-tablet').is_file():
    import runpy
    assert engine_test and Path('/opt/deployment-volume-live.py').is_file()
    tablet_tls, tablet_pin = runpy.run_path('/opt/tablet_fixture_tls.py')['configure'](env)

env['Modules__Docker__Enabled'] = 'true'
for module in ('Terminal', 'Firewall', 'SystemPerformance', 'Git', 'Tailscale', 'WebServer'):
    env[f'Modules__{module}__Enabled'] = 'false'
token = None
route = 'docker/container-changes/'
name = 'rkinterrupt' + uuid.uuid4().hex
log = open('/tmp/service.log', 'wb')


def api(path, payload=None, expected=200, method=None, key=None, disconnect_when=None, expected_problem=None):
    connection = (http.client.HTTPSConnection('127.0.0.1', 15514, timeout=35, context=tablet_tls) if tablet_tls
                  else http.client.HTTPConnection('127.0.0.1', 15514, timeout=35))
    try:
        headers = {'Content-Type': 'application/json'}
        if key:
            headers['Idempotency-Key'] = key
        if token:
            headers['Authorization'] = 'Bearer ' + token
        connection.request(method or ('POST' if payload else 'GET'), '/api/v1.0/' + path,
                           json.dumps(payload) if payload else None, headers)
        if disconnect_when is not None:
            assert disconnect_when.wait(8), 'missing disconnect signal'
            return
        response = connection.getresponse()
        assert response.status == expected, (path, response.status, expected)
        if expected_problem is not None:
            assert expected >= 400 and json.load(response)['problemCode'] == expected_problem
        if (path.startswith('docker/image-exports/') or path.startswith('docker/proxy') or path.startswith('docker/resolutions/')) and expected == 200:
            assert 'no-store' in response.getheader('Cache-Control', '').lower()
        if path.startswith('application-deployments/') and '/catalog-removal/' in path and expected == 200:
            assert 'no-store' in response.getheader('Cache-Control', '').lower()
            assert response.getheader('Referrer-Policy') == 'no-referrer'
        if path.startswith('application-deployments/applications') and payload is None and expected == 200:
            assert 'no-store' in response.getheader('Cache-Control', '').lower()
        if expected in (200, 201, 202):
            return json.load(response)
    finally:
        connection.close()


def docker(*args):
    return subprocess.check_output(['docker', *args], text=True, timeout=25).strip()


def spawn_core(enabled, stream):
    return subprocess.Popen([server/'RelaxKonOS.Server'], env=dict(env, Modules__Docker__Enabled=str(enabled).lower()),
                            user=1101, group=1101, extra_groups=[] if ledgers else [os.stat('/run/docker.sock').st_gid],
                            cwd=server, stdout=stream, stderr=stream)


def check_disabled_blocked(reason=b'Reviewed Docker operations still require receipt verification'):
    with open('/tmp/deactivation.log', 'w+b') as stream:
        process = spawn_core(False, stream)
        try:
            assert process.wait(timeout=18) != 0
            stream.seek(0)
            assert reason in stream.read()
        finally:
            if process.poll() is None:
                process.kill()
                process.wait(timeout=8)


def login_as(device):
    global token
    token = None
    token = api('auth/login', dict(identifier='rktest', password=password, clientPlatform='linux',
                                   deviceName=device, clientVersion='1.0'))['tokens']['accessToken']


def launch(enabled=True):
    global token
    token = None
    process = spawn_core(enabled, log)
    for _ in range(200):
        assert process.poll() is None, ('Core', process.returncode)
        try:
            api('auth/me', expected=401)
            break
        except OSError:
            time.sleep(.15)
    login_as('Container recovery')
    return process


def review(action='stop'):
    return api(route+'review', dict(containerId=cid, name=name, state='running', action=action, force=False))


def signals():
    return docker('logs', cid).splitlines().count('stopping')


def purge_status():
    return subprocess.run([server/'RelaxKonOS.Server', 'check-data-purge', data], user=1101, group=1101,
                          extra_groups=[], cwd=server, env=env, timeout=15, stdout=log, stderr=log).returncode


def check_ledger_schema():
    global core
    assert ledgers and not os.path.lexists('/run/docker.sock') and not private and not engine_test
    marker = data/'module-management/package-startup.json'
    for table, reason in (
            ('docker_container_operations', b'Reviewed Docker operations still require receipt verification'),
            ('firewall_rule_operations', b'Firewall operations still require receipt verification')):
        core.terminate()
        core.wait(timeout=20)
        assert not marker.exists() and purge_status() == 0
        # Only change the disposable database inside the private root, with Core stopped.
        with sqlite3.connect(data/'relaxkonos.db') as db:
            db.executescript(f'BEGIN; ALTER TABLE {table} RENAME TO held; '
                             f'CREATE VIEW {table} AS SELECT * FROM held WHERE 0; COMMIT;')
        db.close()
        assert purge_status() == 66
        check_disabled_blocked(reason)
        with sqlite3.connect(data/'relaxkonos.db') as db:
            db.executescript(f'BEGIN; DROP VIEW {table}; ALTER TABLE held RENAME TO {table}; COMMIT;')
        db.close()
        # The failed start is itself unresolved work, even after repairing the table.
        assert marker.is_file() and purge_status() == 66
        core = launch(False)
        api('docker/inventory', expected=404)
        assert not marker.exists() and purge_status() == 0
        print('PASS deactivation and purge stopped for non-table ledger', table)
        print('PASS startup marker blocked purge until successful login after repair')


def check_pending():
    with sqlite3.connect(data/'relaxkonos.db') as db:
        pending, protected = db.execute('SELECT pending,protected_record FROM docker_container_operations WHERE operation_id=?',
                                        (uuid.UUID(operation).hex,)).fetchone()
        assert pending == 1 and protected and all(value.encode() not in protected for value in
                                                 (name, cid, operation, original['review']['reviewId']))


def network_creation(replace):
    global core
    path = 'docker/network-creations/'
    target = dict(name='interrupted' if replace else 'reviewed', driver='bridge')
    api('docker/networks', dict(target, confirmed=True), expected=404)
    api(path+'review', dict(target, driver='unknown'), expected=400)
    api(path+'review', dict(target, name='relaxkonos-ca-test'), expected=400)
    api(path+'review', dict(target, name='owned'), expected=409)
    first = api(path+'review', target)
    assert first['change'] == target
    other = docker('network', 'create', '--internal', 'new-network')
    api(path+'apply', dict(confirmed=True, review=first), expected=409)
    proof = api(path+'review', target)
    assert proof['revision'] != first['revision']
    query = path+'operations/'+proof['operationId']
    original = dict(confirmed=True, review=proof)
    api(path+'apply', dict(original, confirmed=False), expected=400)
    api(path+'apply', dict(original, review=dict(proof, change=dict(target, name='other'))), expected=409)
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute("""CREATE TRIGGER block_creation BEFORE UPDATE ON docker_network_creation_operations
                      WHEN NEW.pending=0 BEGIN SELECT RAISE(ABORT, 'fixture terminal write fault'); END""")
    db.close()
    api(path+'apply', original, expected=503)
    native = docker('network', 'inspect', target['name'], '--format', '{{.Id}}')
    assert len(native) == 64
    core.kill()
    core.wait(timeout=10)
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute('DROP TRIGGER block_creation')
        pending, blob = db.execute("SELECT pending,protected_record FROM docker_network_creation_operations WHERE operation_id=?",
                                   (uuid.UUID(proof['operationId']).hex,)).fetchone()
        assert pending == 1 and all(value.encode() not in blob for value in (native, target['name'], proof['reviewId']))
    db.close()
    assert purge_status() == 66
    check_disabled_blocked()
    if replace:
        docker('network', 'rm', native)
        replacement = docker('network', 'create', '--internal', target['name'])
        assert replacement != native
    core = launch()
    assert api(path+'apply', original)['phase'] == 'reconcile'
    removal = 'docker/network-removals/'
    if replace:
        assert api(query)['phase'] == 'reconcile' and purge_status() == 66
        assert docker('network', 'inspect', target['name'], '--format', '{{.Id}}') == replacement
        print('PASS creation did not adopt same-name replacement after interruption')
        return
    delete = api(removal+'review', dict(target, networkId=native, scope='local'))
    api(removal+'apply', dict(review=delete, confirmed=True), expected=409)
    result = api(query)
    assert result['phase'] == 'verified' and result['success'] and result['operationId'] == proof['operationId']
    assert api(path+'apply', original) == result and purge_status() == 0
    assert api(removal+'apply', dict(review=delete, confirmed=True))['success']
    assert api(path+'apply', original) == result and target['name'] not in docker('network', 'ls', '--format', '{{.Name}}').splitlines()
    docker('network', 'rm', other)
    print('PASS creation review, inventory drift, protected assigned ID, pending removal guard, readback and replay')


def plugin_storage_checks(path, remove, events):
    """Mount the reviewed volume in two distinct containers across a private daemon restart."""
    import io, tarfile
    assert private and daemon.poll() is None and not Path('/opt/nginx-clients').exists()
    location = Path('/var/lib/rk-volume-data')
    assert location.is_dir() and not location.is_symlink() and not any(location.iterdir())
    assert docker('volume', 'inspect', '--format', '{{.Mountpoint}}', 'plugin-data') == str(location)
    # A fixed, minimal offline shell with its loader and libc. No host bind mounts.
    buffer = io.BytesIO()
    with tarfile.open(fileobj=buffer, mode='w', format=tarfile.USTAR_FORMAT) as tar:
        for name, source in [('bin/sh', '/usr/bin/dash'), ('lib64/ld-linux-x86-64.so.2', '/lib64/ld-linux-x86-64.so.2'),
                             ('lib/x86_64-linux-gnu/libc.so.6', '/lib/x86_64-linux-gnu/libc.so.6')]:
            body = Path(source).read_bytes()
            item = tarfile.TarInfo(name)
            item.mode, item.size = 0o755, len(body)
            tar.addfile(item, io.BytesIO(body))
    image = subprocess.check_output(['docker', 'import', '-'], input=buffer.getvalue(), timeout=20).decode().strip()
    assert re.fullmatch('sha256:[0-9a-f]{64}', image)
    token = uuid.uuid4().hex
    mount = 'type=volume,source=plugin-data,destination=/data,volume-nocopy,volume-driver=rkfixture'
    before = api(path+'review', remove)
    writer = docker('create', '--pull=never', '--network=none', '--mount', mount,
                    image, '/bin/sh', '-ec', 'echo '+token+' > /data/marker')
    try:
        docker('start', '--attach', writer)
        assert docker('inspect', '--format', '{{.State.ExitCode}}', writer) == '0'
        assert (location / 'marker').read_text().strip() == token
        # Even the stopped writer retains an Engine reference.
        api(path+'review', remove, 409)
        api(path+'apply', dict(confirmed=True, review=before), 409)
        assert ('VolumeDriver.Remove', 'plugin-data') not in events
    finally:
        docker('rm', writer)
    print('PASS private plugin disk write, stopped writer blocks review and stale removal', flush=True)
    def restart_driver():
        global plugin
        old, volumes, history = plugin
        old.shutdown()
        old.server_close()
        Path(old.server_address).unlink()
        plugin = runpy.run_path('/opt/docker_volume_fixture.py')['start_driver'](recover=True)
        assert plugin[1] == volumes and plugin[1] is not volumes and not plugin[2]
        plugin[2].extend(history)
        print('PASS replaced plugin listener and reconstructed volume identity from disk', flush=True)
    replace_private_daemon(before_start=restart_driver)
    assert api(path+'review', remove)['revision'] == before['revision']
    result = docker('run', '--rm', '--pull=never', '--network=none', '--mount', mount+',readonly',
                    image, '/bin/sh', '-ec', 'read value < /data/marker && echo "$value"')
    assert result == token and (location / 'marker').read_text().strip() == token
    assert [action for action, name in plugin[2] if name == 'plugin-data' and action in
            ('VolumeDriver.Mount', 'VolumeDriver.Unmount')] == ['VolumeDriver.Mount', 'VolumeDriver.Unmount'] * 2
    docker('image', 'rm', image)
    print('PASS private plugin persisted bytes across Engine restart and second read-only mount', flush=True)


def plugin_volume_checks():
    global core
    assert private and plugin and daemon.poll() is None
    assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
    _, volumes, events = plugin
    path = 'docker/volume-changes/'
    create = dict(name='plugin-data', driver='rkfixture', action='create', labels=['project=test'])
    remove = dict(name=create['name'], driver=create['driver'], action='remove')

    def apply(proof, status=200):
        return api(path+'apply', dict(review=proof, confirmed=True), status)

    def changes():
        return [event for event in events if event[0] in ('VolumeDriver.Create', 'VolumeDriver.Remove')]

    api(path+'review', create, 400)
    assert not changes()
    core.terminate()
    core.wait(timeout=15)
    env['Docker__StandaloneVolumeDrivers__0'] = 'rkfixture'
    env['Docker__StandaloneVolumeDrivers__1'] = 'rk-missing'
    core = launch()
    api(path+'review', dict(create, driver='rk-missing'), 409)
    for driver in ('RKFIXTURE', 'local:remote', 'a/b', 'rkfixture:latest'):
        api(path+'review', dict(create, driver=driver), 400)
    proof = api(path+'review', create)
    api(path+'apply', dict(review=proof, confirmed=False), 400)
    apply(dict(proof, change=dict(create, driver='local')), 409)
    assert not changes()
    print('PASS external volume host grant, installed driver, exact name and reviewed request')
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute("""CREATE TRIGGER block_terminal BEFORE UPDATE ON docker_volume_operations
                      WHEN NEW.pending=0 BEGIN SELECT RAISE(ABORT, 'fixture terminal write fault'); END""")
    db.close()
    apply(proof, 503)
    assert changes() == [('VolumeDriver.Create', create['name'])]
    core.kill()
    core.wait(timeout=10)
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute('DROP TRIGGER block_terminal')
        pending, blob = db.execute('SELECT pending,protected_record FROM docker_volume_operations WHERE operation_id=?',
                                   (uuid.UUID(proof['operationId']).hex,)).fetchone()
        assert pending and all(value.encode() not in blob for value in ('rkfixture','plugin-data','project=test'))
    db.close()
    assert purge_status() == 66
    check_disabled_blocked()
    core = launch()
    assert api(path+'operations/'+proof['operationId'])['success'] and apply(proof)['success']
    assert purge_status() == 0 and len(changes()) == 1
    row, = json.loads(docker('volume', 'inspect', create['name']))
    assert row['Driver'] == 'rkfixture' and row['Scope'] == 'global' and row['Labels']['project'] == 'test'
    assert len(row['Labels']['io.relaxkonos.volume-instance']) == 32
    print('PASS global plugin native identity, encrypted receipt and Core restart without replay')
    storage = os.environ.get('RK_PLUGIN_STORAGE') == '1'
    if storage:
        plugin_storage_checks(path, remove, events)
        _, volumes, events = plugin
    stale = api(path+'review', remove)
    volumes[create['name']]['CreatedAt'] = '2026-01-02T00:00:00Z'
    apply(stale, 409)
    assert len(changes()) == 1
    api(path+'review', dict(remove, driver='local'), 409)
    release = api(path+'review', remove)
    assert release['revision'] != stale['revision']
    assert apply(release)['success'] and apply(release)['success']
    assert not volumes and changes() == [('VolumeDriver.Create', 'plugin-data'), ('VolumeDriver.Remove', 'plugin-data')]
    assert not docker('volume','ls','-q')
    if storage:
        assert not os.path.lexists('/var/lib/rk-volume-data') and not os.path.lexists('/var/lib/rk-volume-created')
        print('PASS reviewed removal deleted only the private volume and marker', flush=True)
    print('PASS changed global identity rejected, explicit removal once, backend and local engine empty')


def volume_checks(replace=False):
    global core
    prefix = 'docker/volume-changes/'
    def review(target, expected=200):
        return api(prefix+'review', target, expected=expected)
    def apply(proof, expected=200):
        return api(prefix+'apply', dict(review=proof, confirmed=True), expected=expected)
    def query(proof):
        return api(prefix+'operations/'+proof['operationId'])
    def interrupt(proof):
        global core
        with sqlite3.connect(data/'relaxkonos.db') as db:
            db.execute("""CREATE TRIGGER block_volume BEFORE UPDATE ON docker_volume_operations
                          WHEN NEW.pending=0 BEGIN SELECT RAISE(ABORT, 'fixture terminal write fault'); END""")
        db.close()
        apply(proof, 503)
        core.kill()
        core.wait(timeout=10)
        with sqlite3.connect(data/'relaxkonos.db') as db:
            db.execute('DROP TRIGGER block_volume')
            pending, blob = db.execute('SELECT pending,protected_record FROM docker_volume_operations WHERE operation_id=?',
                                       (uuid.UUID(proof['operationId']).hex,)).fetchone()
            assert pending == 1 and all(v.encode() not in blob for v in
                                        (proof['change']['name'], proof['reviewId'], proof['operationId']))
        db.close()
        assert purge_status() == 66
        check_disabled_blocked()
        core = launch()
        assert apply(proof)['phase'] == 'reconcile'

    create = dict(name='standalone-data', driver='local', action='create')
    remove = dict(create, action='remove')
    if replace:
        proof = review(create)
        interrupt(proof)
        docker('volume', 'rm', create['name'])
        docker('volume', 'create', '--label', 'source=replacement', create['name'])
        assert query(proof)['phase'] == 'reconcile' and purge_status() == 66
        apply(review(remove), 409)
        assert docker('volume', 'inspect', '--format', '{{index .Labels "source"}}', create['name']) == 'replacement'
        print('PASS volume creation did not adopt or remove a replacement with the same name')
        return
    for bad in (dict(create, driver='foreign'), dict(create, name='relaxkonos-ca-test'),
                dict(create, action='force'), dict(create, labels=['relaxkonos.owner=app']),
                dict(create, labels=['io.RelaxKonOS.volume-instance=fake']), dict(remove, labels=['env=test'])):
        review(bad, 400)
    review(create, 409)
    old = review(remove)
    holder = docker('create', '--pull=never', '--network=none', '-v', 'standalone-data:/data',
                    'rk-network-fixture:local', '/unused')
    review(remove, 409)
    apply(old, 409)
    docker('rm', holder)
    docker('volume', 'rm', create['name'])
    docker('volume', 'create', '--label', 'instance=replacement', create['name'])
    apply(old, 409)
    delete = review(remove)
    assert delete['revision'] != old['revision']
    api(prefix+'apply', dict(review=delete, confirmed=False), expected=400)
    apply(dict(delete, change=create), 409)
    result = apply(delete)
    assert result['success'] and query(delete) == result
    print('PASS volume name reuse, attachment, owner, action, driver and confirmation guards')
    create['labels'] = ['purpose=test=one', 'role=测试']
    creation = review(create)
    assert creation['change'] == create
    apply(dict(creation, change=dict(create, labels=['purpose=edited'])), 409)
    interrupt(creation)
    assert docker('volume', 'inspect', '--format', '{{index .Labels "purpose"}}', create['name']) == 'test=one'
    instance = docker('volume', 'inspect', '--format', '{{index .Labels "io.relaxkonos.volume-instance"}}', create['name'])
    assert len(instance) == 32
    apply(review(remove), 409)
    assert query(creation)['success'] and apply(creation) == query(creation)
    assert apply(delete) == result and create['name'] in docker('volume', 'ls', '-q').splitlines()
    removal = review(remove)
    interrupt(removal)
    apply(review(create), 409)
    assert query(removal)['success'] and apply(removal) == query(removal)
    assert apply(creation)['success'] and create['name'] not in docker('volume', 'ls', '-q').splitlines()
    print('PASS volume creation and removal acknowledgement recovery, shared reservation and no replay')


def image_removal():
    global core
    path = 'docker/image-removals/'
    reference = 'rk-network-fixture:local'
    image = docker('image', 'inspect', '--format', '{{.Id}}', reference)
    target = dict(imageId=image, reference=reference)
    api('docker/images/'+image, dict(imageReference=image, confirmed=True), method='DELETE', expected=404)
    for invalid in (image[7:], image[7:19], reference, image.upper()):
        api(path+'review', dict(target, imageId=invalid), expected=400)
    api(path+'review', dict(target, force=True), expected=400)
    api(path+'review', dict(target, reference='rk-network-fixture:other'), expected=409)
    proof = api(path+'review', target)
    assert proof['change'] == target
    approved = dict(confirmed=True, review=proof)
    api(path+'apply', dict(approved, confirmed=False), expected=400)
    docker('tag', image, 'rk-network-fixture:second')
    api(path+'review', target, expected=409)
    api(path+'apply', approved, expected=409)
    docker('image', 'rm', 'rk-network-fixture:second')
    holder = docker('create', '--pull=never', '--network=none', reference, '/unused')
    api(path+'review', target, expected=409)
    api(path+'apply', approved, expected=409)
    docker('rm', holder)
    assert docker('image', 'inspect', '--format', '{{.Id}}', reference) == image
    print('PASS image full digest, alias, force, extra tag and unstarted container guards')
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute("""CREATE TRIGGER block_image BEFORE UPDATE ON docker_image_operations
                      WHEN NEW.pending=0 BEGIN SELECT RAISE(ABORT, 'fixture terminal write fault'); END""")
    db.close()
    api(path+'apply', approved, expected=503)
    assert image not in docker('image', 'ls', '-q', '--no-trunc').splitlines()
    core.kill()
    core.wait(timeout=10)
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute('DROP TRIGGER block_image')
        pending, blob = db.execute('SELECT pending,protected_record FROM docker_image_operations WHERE operation_id=?',
                                   (uuid.UUID(proof['operationId']).hex,)).fetchone()
        assert pending == 1 and all(v.encode() not in blob for v in (image, reference, proof['reviewId']))
    db.close()
    assert purge_status() == 66
    check_disabled_blocked()
    subprocess.run(['docker', 'import', '--change', 'LABEL generation=second', '-', reference],
                   input=bytes(10240), stdout=subprocess.DEVNULL, timeout=30, check=True)
    replacement = docker('image', 'inspect', '--format', '{{.Id}}', reference)
    assert image != replacement
    core = launch()
    assert api(path+'apply', approved)['phase'] == 'reconcile'
    receipt = api(path+'operations/'+proof['operationId'])
    assert receipt['success'] and api(path+'apply', approved) == receipt and purge_status() == 0
    assert docker('image', 'inspect', '--format', '{{.Id}}', reference) == replacement
    print('PASS image removal acknowledgement and readback by original ID without deleting retagged replacement')


def image_pull(deployment=None):
    """Use a loopback registry in the private namespace. Only the deployment test runs its image."""
    global core
    import gzip
    import hashlib
    from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
    from threading import Thread
    assert (engine_test if deployment else private) and docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
    assert {name for _, name in socket.if_nameindex()} == ({'lo', 'docker0'} if deployment else {'lo'})

    def digest(content):
        return 'sha256:' + hashlib.sha256(content).hexdigest()

    def descriptor(content, media):
        return dict(mediaType=media, digest=digest(content), size=len(content))

    media = 'application/vnd.docker.distribution.manifest.v2+json'
    raw = deployment['worker_layer']() if deployment else bytes(10240)
    layer = gzip.compress(raw, mtime=0)
    settings = dict(Labels={'fixture': 'rk-pull'})
    if deployment:
        settings['Entrypoint'] = deployment.get('entrypoint', ['/bin/sleep', '600'])
    config = json.dumps(dict(architecture='amd64', os='linux', config=settings,
                             rootfs=dict(type='layers', diff_ids=[digest(raw)]),
                             history=[dict(created_by='rk-fixture')])).encode()
    manifest = json.dumps(dict(schemaVersion=2, mediaType=media,
        config=descriptor(config, 'application/vnd.docker.container.image.v1+json'),
        layers=[descriptor(layer, 'application/vnd.docker.image.rootfs.diff.tar.gzip')])).encode()
    calls = []
    missing_layer = True

    class Registry(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_GET(self):
            path = self.path.split('?', 1)[0]
            calls.append(path)
            body, kind = {
                '/v2/': (b'{}', 'application/json'),
                '/v2/demo/manifests/stable': (manifest, media),
                '/v2/demo/manifests/' + digest(manifest): (manifest, media),
                '/v2/demo/blobs/' + digest(layer): (layer, 'application/octet-stream'),
                '/v2/demo/blobs/' + digest(config): (config, 'application/octet-stream')
            }.get(path, (None, None))
            if body is None or missing_layer and path.endswith('/blobs/' + digest(layer)):
                self.send_error(404)
                return
            self.send_response(200)
            self.send_header('Docker-Distribution-API-Version', 'registry/2.0')
            self.send_header('Content-Type', kind)
            self.send_header('Content-Length', str(len(body)))
            self.send_header('Docker-Content-Digest', digest(body))
            self.end_headers()
            if self.command == 'GET':
                self.wfile.write(body)

        do_HEAD = do_GET

    with ThreadingHTTPServer(('127.0.0.1', 0), Registry) as registry:
        Thread(target=registry.serve_forever, daemon=True).start()
        path = 'docker/image-pulls/'
        repository = '127.0.0.1:' + str(registry.server_port) + '/demo'
        if deployment:
            missing_layer = False

            def restart(offline=None, *, stop_only=False, current_pid=False, graceful=False):
                global core
                if current_pid:
                    assert core.poll() is None
                    return core.pid
                if core.poll() is None:
                    if graceful:
                        core.terminate()
                        assert core.wait(timeout=25) == 0
                    else:
                        core.kill()
                        core.wait(timeout=10)
                if stop_only:
                    assert core.returncode == (0 if graceful else -9)
                    return
                if offline:
                    offline()
                core = launch()
                return core.pid

            def handoff(check):
                global token
                old = token
                login_as("Recovery "+uuid.uuid4().hex)
                active = token
                try:
                    token = old
                    check(False)
                finally:
                    token = active
                check(True)

            try:
                if deployment.get('catalog_fixture'):
                    deployment['verification_args'] = dict(digest=digest(manifest))
                deployment['verify'](api, docker, restart, data, repository, calls, env, handoff,
                                     **deployment.get('verification_args', {}))
            finally:
                registry.shutdown()
            return
        reference = repository + ':stable'
        target = dict(imageReference=reference)
        api('docker/images/pull', target, 404)
        api(path+'review', dict(target, endpoint='client'), 400)
        api(path+'review', dict(imageReference=repository+':'), 400)
        proof = api(path+'review', target)
        assert proof['change'] == target
        approved = dict(confirmed=True, review=proof)
        api(path+'apply', dict(approved, confirmed=False), 400)
        api(path+'apply', dict(approved, review=dict(proof, change=dict(imageReference=repository+':other'))), 409)
        assert not calls
        # A missing manifest fails before progress, a missing layer fails after HTTP 200.
        # Neither may leave an outstanding write, and neither may be retried on replay.
        for tag in ('absent', 'stable'):
            change = dict(imageReference=repository+':'+tag)
            proposal = api(path+'review', change)
            attempt = dict(confirmed=True, review=proposal)
            assert '/v2/demo/manifests/'+tag not in calls
            rejection = api(path+'apply', attempt)
            assert '/v2/demo/manifests/'+tag in calls
            if tag == 'stable':
                assert '/v2/demo/blobs/'+digest(layer) in calls
            assert rejection == dict(operationId=proposal['operationId'], phase='refused', success=False,
                                     problemCode='docker.image_pull_refused'), (tag, rejection.get('phase'))
            count = len(calls)
            assert api(path+'operations/'+proposal['operationId']) == rejection
            assert api(path+'apply', attempt) == rejection and len(calls) == count
            assert not docker('image', 'ls', '-q', change['imageReference']) and purge_status() == 0
        print('PASS absent manifest and missing layer refused, no replay, no target and no purge blocker')
        missing_layer = False
        calls.clear()
        proof = api(path+'review', target)
        assert proof['operationId'] != proposal['operationId']
        approved = dict(confirmed=True, review=proof)
        with sqlite3.connect(data/'relaxkonos.db') as db:
            db.execute("""CREATE TRIGGER block_pull BEFORE UPDATE ON docker_image_pull_operations
                          WHEN NEW.pending=0 BEGIN SELECT RAISE(ABORT, 'fixture terminal write fault'); END""")
        db.close()
        api(path+'apply', approved, 503)
        assert '/v2/demo/manifests/stable' in calls and '/v2/demo/blobs/'+digest(config) in calls
        count = len(calls)
        image = json.loads(docker('image', 'inspect', reference))[0]
        assert repository + '@' + digest(manifest) in image['RepoDigests']
        core.kill()
        core.wait(timeout=10)
        with sqlite3.connect(data/'relaxkonos.db') as db:
            db.execute('DROP TRIGGER block_pull')
            pending, blob = db.execute('SELECT pending,protected_record FROM docker_image_pull_operations WHERE operation_id=?',
                                       (uuid.UUID(proof['operationId']).hex,)).fetchone()
            assert pending and all(value.encode() not in blob for value in (reference, digest(manifest), proof['reviewId']))
        db.close()
        assert purge_status() == 66
        check_disabled_blocked()
        core = launch()
        assert api(path+'apply', approved)['phase'] == 'reconcile'
        remove = 'docker/image-removals/'
        drop = api(remove+'review', dict(imageId=image['Id'], reference=reference))
        api(remove+'apply', dict(confirmed=True, review=drop), 409)
        receipt = api(path+'operations/'+proof['operationId'])
        assert receipt['success'] and receipt['phase'] == 'verified' and api(path+'apply', approved) == receipt
        assert count == len(calls) and purge_status() == 0
        print('PASS private registry pull, sealed digest, pending removal guard, Core restart and no second download')
        stale = api(path+'review', target)
        docker('image', 'rm', reference)
        api(path+'apply', dict(confirmed=True, review=stale), 409)
        assert count == len(calls)
        pinned = dict(imageReference=repository+'@'+digest(manifest))
        fresh = api(path+'review', pinned)
        result = api(path+'apply', dict(confirmed=True, review=fresh))
        assert result['success'] and result['operationId'] == fresh['operationId']
        assert api(path+'operations/'+fresh['operationId']) == result and purge_status() == 0
        manual = api(path+'review', target)
        observed = accept_current('image_pull', path, manual)
        assert observed['observedId'] == image['Id']
        registry.shutdown()
        print('PASS removed tag invalidated review, digest-only pull confirmed against native repository identity')



def image_build():
    global core
    import hashlib, io, tarfile
    assert private and daemon.poll() is None
    assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
    path = 'docker/image-builds/'

    def context(source, filename='demo'):
        buf = io.BytesIO()
        with tarfile.open(fileobj=buf, mode='w', format=tarfile.USTAR_FORMAT) as tar:
            for name, body in [('Dockerfile', source.encode()), (filename, b'private-build-payload')]:
                item = tarfile.TarInfo(name)
                item.size = len(body)
                tar.addfile(item, io.BytesIO(body))
        raw = buf.getvalue()
        return dict(contextDigest=hashlib.sha256(raw).hexdigest(), contentBase64=base64.b64encode(raw).decode())

    def review(draft, base, files=2, runs=False):
        proof = api(path+'review', draft)
        assert proof.pop('stageBases') == (base if isinstance(base, list) else [base]) and proof.pop('fileCount') == files and proof.pop('runsCommands') is runs
        assert proof.pop('contextDigest') == draft['contextDigest']
        assert proof.pop('reference') == 'rk-build:'+draft['contextDigest']
        assert 'contentBase64' not in json.dumps(proof) and 'private-build-payload' not in json.dumps(proof)
        return dict(proof, change=draft)

    # Independent stream shape check on a distinct, throwaway context in the private daemon.
    class EngineConnection(http.client.HTTPConnection):
        def connect(self):
            self.sock = socket.socket(socket.AF_UNIX)
            self.sock.settimeout(20)
            self.sock.connect('/run/docker.sock')
    sample = context('FROM scratch AS src\nCOPY demo /source\nFROM src AS next\nENV SAMPLE=1\n'
                     'FROM scratch\nCOPY --from=1 /source /final\nLABEL io.relaxkonos.sample=yes\n')
    engine = EngineConnection('localhost')
    engine.request('POST', '/build?networkmode=none&pull=0&forcerm=1&t=rk-test:stream',
                   base64.b64decode(sample['contentBase64']), {'Content-Type':'application/x-tar'})
    response = engine.getresponse()
    frames = [json.loads(line) for line in response.read().splitlines()]
    engine.close()
    stages = [frame['aux']['ID'] for frame in frames if 'aux' in frame]
    assert response.status == 200 and not any('error' in f or 'errorDetail' in f for f in frames)
    assert len(stages) == 3 and all(re.fullmatch('sha256:[0-9a-f]{64}', s) for s in stages), len(stages)
    assert docker('image','inspect','--format','{{.Id}}','rk-test:stream') == stages[-1]
    docker('image','rm','rk-test:stream')
    print('PASS private daemon emitted three ordered full stage confirmations and tagged the last', flush=True)
    source = 'FROM scratch\nCOPY demo /demo\nENTRYPOINT ["/demo"]\n'
    draft = context(source)
    tag = 'rk-build:'+draft['contextDigest']
    api('docker/images/build', dict(contextDirectory='/tmp'), 404)
    for bad in [context('FROM remote:latest'), context(source, '../demo'), context(source+'ADD https://example.invalid /x'),
                context(source+'COPY --from=remote /x /y'), dict(draft, contextDigest='0'*64), dict(draft, contextDirectory='/')]:
        api(path+'review', bad, 400)
    api(path+'review', context('FROM sha256:'+'5'*64+'\nCOPY demo /demo'), 409)
    proof = review(draft, 'scratch')
    original = dict(review=proof, confirmed=True)
    query = path+'operations/'+proof['operationId']
    api(path+'apply', dict(original, confirmed=False), 400)
    api(path+'apply', dict(confirmed=True, review=dict(proof, change=context(source+'CMD ["other"]'))), 409)
    api(query, expected=404)
    print('PASS build archive, pinned base, missing confirmation, substitution and retired path rejection', flush=True)
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute("""CREATE TRIGGER block_build BEFORE UPDATE ON docker_image_build_operations
                      WHEN NEW.pending=0 BEGIN SELECT RAISE(ABORT, 'fixture terminal write fault'); END""")
    db.close()
    api(path+'apply', original, 503)
    row, = json.loads(docker('image', 'inspect', tag))
    image = row['Id']
    assert row['Config']['Labels']['io.relaxkonos.build-context'] == draft['contextDigest']
    assert row['Config']['Entrypoint'] == ['/demo'] and row['RepoTags'] == [tag]
    core.kill()
    core.wait(timeout=10)
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute('DROP TRIGGER block_build')
        pending, blob = db.execute('SELECT pending,protected_record FROM docker_image_build_operations WHERE operation_id=?',
                                   (uuid.UUID(proof['operationId']).hex,)).fetchone()
        assert pending and len(blob) < 4096 and all(x.encode() not in blob for x in (tag, image, 'private-build-payload'))
    db.close()
    assert purge_status() == 66
    check_disabled_blocked()
    core = launch()
    remove = 'docker/image-removals/'
    drop = api(remove+'review', dict(imageId=image, reference=tag))
    api(remove+'apply', dict(confirmed=True, review=drop), 409)
    result = api(query)
    assert result['success'] and api(path+'apply', original) == result and purge_status() == 0
    api(path+'review', draft, 409)
    print('PASS real image build, encrypted pending, removal and purge guards, readback after Core kill', flush=True)
    # Every FROM must be available and unmanaged even when the final stage is scratch.
    api(path+'review', context('FROM scratch AS first\nFROM sha256:'+'6'*64+'\nFROM scratch'), 409)
    api(path+'review', context('FROM scratch AS src\nFROM scratch\nCOPY --from=other /in /out'), 400)
    api(path+'review', context('FROM scratch AS src\nFROM scratch\nCOPY --from=src --from=remote /in /out'), 400)
    inherited = subprocess.check_output(['docker', 'import', '-c', 'ONBUILD ENV INJECTED=yes', '-', 'rk-test:onbuild'],
                                        input=bytes(10240), timeout=20).decode().strip()
    assert docker('image', 'inspect', inherited, '--format', '{{json .Config.OnBuild}}') != 'null'
    api(path+'review', context('FROM scratch\nFROM '+inherited+' AS unsafe\nFROM scratch'), 409)
    docker('image', 'rm', 'rk-test:onbuild')
    print('PASS missing intermediate base, unknown copy source, repeated flags and intermediate ONBUILD refused', flush=True)
    multi = context('FROM '+image+' AS seed\nENV RK_BUILD_ONLY=true\nFROM seed AS prepared\n'
                    'COPY demo /private-stage\nFROM scratch\nCOPY --from=prepared /private-stage /final\n'
                    'COPY --from=0 /demo /original\nCMD ["/final"]\n')
    staged = review(multi, [image, image, 'scratch'])
    approved = dict(review=staged, confirmed=True)
    built = api(path+'apply', approved)
    tag_multi = 'rk-build:'+multi['contextDigest']
    assert built['success'] and api(path+'apply', approved) == built, built['phase']
    output, = json.loads(docker('image', 'inspect', tag_multi))
    assert output['RepoTags'] == [tag_multi] and output['Id'] != image and output['Config']['Cmd'] == ['/final']
    assert 'RK_BUILD_ONLY=true' not in (output['Config']['Env'] or [])
    assert output['Config']['Labels']['io.relaxkonos.build-context'] == multi['contextDigest']
    cid = docker('create', '--network=none', '--pull=never', tag_multi)
    try:
        exported = subprocess.check_output(['docker', 'export', cid], timeout=20)
        with tarfile.open(fileobj=io.BytesIO(exported), mode='r:') as archive:
            for filename in ('final', 'original'):
                assert archive.extractfile(filename).read() == b'private-build-payload'
            assert 'private-stage' not in archive.getnames() and 'demo' not in archive.getnames()
    finally:
        docker('rm', cid)
    docker('image', 'rm', tag_multi)
    print('PASS three-stage build, inherited pinned base, named and numeric COPY, final layer isolation and replay', flush=True)
    second = context('FROM '+image+'\nCOPY demo /second\n')
    observed = accept_current('image_build', path, review(second, image))
    assert observed['observedId'] == docker('image', 'inspect', 'rk-build:'+second['contextDigest'], '--format', '{{.Id}}')
    assert api(query) == result and purge_status() == 0
    docker('image', 'rm', 'rk-build:'+second['contextDigest'])
    docker('image', 'rm', tag)
    print('PASS exact local base, lost build acknowledgement and original receipt with no re-dispatch', flush=True)
    # A successful HTTP stream is not a successful build.
    failed = context('FROM scratch AS first\nCOPY demo /ok\nFROM scratch\nCOPY missing /demo\n')
    rejected = dict(confirmed=True, review=review(failed, ['scratch', 'scratch']))
    refusal = api(path+'apply', rejected)
    assert refusal['phase'] == 'refused' and not refusal['success'] and api(path+'apply', rejected) == refusal
    assert purge_status() == 0
    print('PASS Engine stream error refused, repeated request returns one closed receipt', flush=True)
    if os.environ.get('RK_PRIVATE_BUILDS') != '1':
        return
    # Exercise a networkless RUN using only Ubuntu x64 files in this private root.
    buf = io.BytesIO()
    recipe = (b'FROM scratch\nCOPY true /bin/true\nCOPY ld /lib64/ld-linux-x86-64.so.2\n'
              b'COPY libc /lib/x86_64-linux-gnu/libc.so.6\nRUN ["/bin/true"]\nCMD ["/bin/true"]\n')
    with tarfile.open(fileobj=buf, mode='w', format=tarfile.USTAR_FORMAT) as tar:
        for name, body in [('Dockerfile', recipe), ('true', Path('/usr/bin/true').read_bytes()),
                           ('ld', Path('/lib64/ld-linux-x86-64.so.2').read_bytes()),
                           ('libc', Path('/lib/x86_64-linux-gnu/libc.so.6').read_bytes())]:
            item = tarfile.TarInfo(name)
            item.size = len(body)
            item.mode = 0o755
            tar.addfile(item, io.BytesIO(body))
    raw = buf.getvalue()
    executable = dict(contextDigest=hashlib.sha256(raw).hexdigest(), contentBase64=base64.b64encode(raw).decode())
    command = review(executable, 'scratch', files=4, runs=True)
    built = api(path+'apply', dict(confirmed=True, review=command))
    assert built['success'], built['phase']
    run_tag = 'rk-build:'+executable['contextDigest']
    assert json.loads(docker('image', 'inspect', run_tag))[0]['Config']['Cmd'] == ['/bin/true']
    docker('image', 'rm', run_tag)
    assert purge_status() == 0
    print('PASS real networkless RUN and final native command readback', flush=True)


def image_import():
    global core
    import hashlib
    assert private and docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
    path = 'docker/image-imports/'
    api('docker/images/build', dict(contextDirectory="", imageReference="--invalid"), expected=404)
    tag = 'rk-archive:fixture'

    def make(label):
        return subprocess.check_output(['docker', 'import', '-c', 'LABEL test='+label, '-', tag],
                                       input=bytes(10240), timeout=20).decode().strip()

    image = make('original')
    export = 'docker/image-exports/'
    api('docker/images/'+image+'/export', expected=404)
    for invalid in (image[7:19], image[7:], image.upper(), tag):
        api(export+invalid, expected=400)
    api(export+image+'?format=raw', expected=400)
    safe = api(export+image)
    assert set(safe) == {'imageId', 'contentBase64'} and safe['imageId'] == image
    import io, tarfile
    with tarfile.open(fileobj=io.BytesIO(base64.b64decode(safe['contentBase64'], validate=True)), mode='r:') as tar:
        assert tar.getnames() == ['layer-0.tar', 'config.json', 'manifest.json']
        assert not json.load(tar.extractfile('manifest.json'))[0]['RepoTags']
        assert 'sha256:'+hashlib.sha256(tar.extractfile('config.json').read()).hexdigest() == image
    archive = subprocess.check_output(['docker', 'image', 'save', tag], timeout=20)
    draft = dict(imageId=image, contentBase64=base64.b64encode(archive).decode())
    api('docker/images/import', draft, 404)
    api(path+'review', dict(draft, contentBase64='malformed'), 400)
    docker('image', 'rm', tag)
    replacement = make('replacement')
    assert image != replacement
    proof = api(path+'review', draft)
    assert proof.pop('imageId') == image and proof.pop('layerCount') == 1
    assert proof.pop('archiveDigest') == 'sha256:' + hashlib.sha256(archive).hexdigest()
    assert 'change' not in proof and 'contentBase64' not in json.dumps(proof)
    original = dict(confirmed=True, review=dict(proof, change=draft))
    query = path+'operations/'+proof['operationId']
    api(path+'apply', dict(original, confirmed=False), 400)
    api(path+'apply', dict(confirmed=True, review=dict(proof, change=dict(draft, contentBase64='AA=='))), 409)
    api(query, expected=404)
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute("""CREATE TRIGGER block_import BEFORE UPDATE ON docker_image_import_operations
                      WHEN NEW.pending=0 BEGIN SELECT RAISE(ABORT, 'fixture terminal write fault'); END""")
    db.close()
    api(path+'apply', original, 503)
    row, = json.loads(docker('image', 'inspect', image))
    assert row['Id'] == image and not row['RepoTags'] and not row['RepoDigests']
    assert docker('image', 'inspect', tag, '--format', '{{.Id}}') == replacement
    core.kill()
    core.wait(timeout=10)
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute('DROP TRIGGER block_import')
        pending, blob = db.execute('SELECT pending,protected_record FROM docker_image_import_operations WHERE operation_id=?',
                                   (uuid.UUID(proof['operationId']).hex,)).fetchone()
        assert pending and len(blob) < 4096 and all(v.encode() not in blob for v in (image, proof['reviewId']))
    db.close()
    assert purge_status() == 66
    check_disabled_blocked()
    core = launch()
    assert api(path+'apply', original)['phase'] == 'reconcile'
    remove = 'docker/image-removals/'
    drop = api(remove+'review', dict(imageId=image, reference='<none>:<none>'))
    api(remove+'apply', dict(confirmed=True, review=drop), 409)
    receipt = api(query)
    assert receipt['success'] and purge_status() == 0
    api(path+'review', draft, 409)
    assert api(remove+'apply', dict(confirmed=True, review=drop))['success']
    assert api(path+'apply', original) == receipt and api(query) == receipt
    assert image not in docker('image', 'ls', '-aq', '--no-trunc').splitlines()
    assert docker('image', 'inspect', tag, '--format', '{{.Id}}') == replacement
    docker('image', 'rm', tag)
    api(export+image, expected=404)
    reopened = api(path+'review', safe)
    assert reopened.pop('imageId') == image and reopened.pop('layerCount') == 1
    assert reopened.pop('archiveDigest') == 'sha256:'+hashlib.sha256(base64.b64decode(safe['contentBase64'])).hexdigest()
    assert api(path+'apply', dict(confirmed=True, review=dict(reopened, change=safe)))['success']
    assert api(export+image) == safe
    docker('image', 'rm', image)
    manual = api(path+'review', safe)
    for field in ('imageId', 'layerCount', 'archiveDigest'):
        manual.pop(field)
    observed = accept_current('image_import', path, dict(manual, change=safe))
    assert observed['observedId'] == image
    delete = api(remove+'review', dict(imageId=image, reference='<none>:<none>'))
    assert accept_current('image', remove, delete)['observedState'] == 'absent'
    managed = subprocess.check_output(['docker', 'import', '-c', 'LABEL com.docker.compose.project=fixture', '-', tag],
                                      input=bytes(10240), timeout=20).decode().strip()
    api(export+managed, expected=409)
    docker('image', 'rm', tag)
    print('PASS reviewed import of native export, canonical tar, identical bytes and digest-only lookup')
    print('PASS private Docker save, untagged import, existing tag preserved, pending removal blocked, recovery without replay')


def container_creation(network):
    global core
    path = 'docker/container-creations/'
    secret = secrets.token_hex(20)
    target = dict(name='reviewed-create', image='rk-network-fixture:local', arguments=['/unused', secret],
                  environment=['FIXTURE='+secret], labels=['example=value'], network='standalone',
                  ports=['127.0.0.1:8080:80'], mounts=['standalone-data:/data:ro'], restartPolicy='unless-stopped')
    api('docker/containers', target, 404)
    for fields in (dict(network='owned'), dict(mounts=['external-data:/data']), dict(mounts=['missing:/data'])):
        api(path+'review', dict(target, **fields), 409)
    for fields in (dict(labels=['RELAXKONOS.owner=app']), dict(environment=['HOME']), dict(mounts=['/host:/data'])):
        api(path+'review', dict(target, **fields), 400)
    api(path+'review', dict(target, image='missing:1'), 404)
    image = docker('image', 'inspect', target['image'], '--format', '{{.Id}}')

    def proposal():
        proof = api(path+'review', target)
        assert proof.pop('imageId') == image and proof.pop('networkId') == network
        assert 'change' not in proof and secret not in json.dumps(proof)
        return dict(confirmed=True, review=dict(proof, change=target))

    stale = proposal()
    docker('tag', image, 'rk-network-fixture:saved')
    subprocess.run(['docker', 'import', '-c', 'LABEL test=replaced', '-', target['image']], input=bytes(10240),
                   stdout=subprocess.DEVNULL, timeout=30, check=True)
    api(path+'apply', stale, 409)
    docker('tag', image, target['image'])
    docker('image', 'rm', 'rk-network-fixture:saved')
    original = proposal()
    proof = original['review']
    query = path+'operations/'+proof['operationId']
    api(path+'apply', dict(original, confirmed=False), 400)
    api(path+'apply', dict(original, review=dict(proof, change=dict(target, environment=['FIXTURE=other']))), 409)
    assert not docker('ps', '-aq') and purge_status() == 0
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute("""CREATE TRIGGER block_container_creation BEFORE UPDATE ON docker_container_creation_operations
                      WHEN NEW.pending=0 BEGIN SELECT RAISE(ABORT, 'fixture terminal write fault'); END""")
    db.close()
    api(path+'apply', original, 503)
    row = json.loads(docker('inspect', target['name']))[0]
    cid = row['Id']
    assert row['State']['Status'] == 'created' and row['Image'] == image
    assert 'FIXTURE='+secret in row['Config']['Env'] and row['Config']['Cmd'] == target['arguments']
    assert row['HostConfig']['PortBindings']['80/tcp'][0]['HostIp'] == '127.0.0.1'
    assert row['Mounts'][0]['Name'] == 'standalone-data' and not row['Mounts'][0]['RW']
    core.kill()
    core.wait(timeout=10)
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute('DROP TRIGGER block_container_creation')
        pending, blob = db.execute('SELECT pending,protected_record FROM docker_container_creation_operations WHERE operation_id=?',
                                   (uuid.UUID(proof['operationId']).hex,)).fetchone()
        assert pending and all(v.encode() not in blob for v in (secret, target['name'], cid, proof['reviewId']))
    db.close()
    assert purge_status() == 66
    check_disabled_blocked()
    core = launch()
    assert api(path+'apply', original)['phase'] == 'reconcile'
    removal = api(route+'review', dict(containerId=cid, name=target['name'], state='created', action='delete'))
    api(route+'apply', dict(confirmed=True, review=removal), 409)
    docker('rename', cid, 'held-create')
    replacement = docker('create', '--name', target['name'], '--network='+network, target['image'], '/unused')
    assert api(query)['phase'] == 'reconcile' and purge_status() == 66
    docker('rm', replacement)
    docker('rename', cid, target['name'])
    receipt = api(query)
    assert receipt['success'] and receipt['phase'] == 'verified' and purge_status() == 0
    assert api(route+'apply', dict(confirmed=True, review=removal))['success']
    assert api(path+'apply', original) == receipt and not docker('ps', '-aq')
    created = accept_current('container_creation', path, proposal()['review'])
    assert created['observedId'] == docker('inspect', '--format', '{{.Id}}', target['name'])
    docker('rm', created['observedId'])
    print('PASS container creation retirement, ownership, tag drift, secret binding, native ID, guarded recovery and no replay')


def accept_current(resource, path, proof):
    assert private and resource in {'image_build', 'image_import', 'image_pull', 'image', 'container_creation',
                                   'network_creation', 'network', 'volume'}
    base = 'docker/resolutions/'
    original = dict(confirmed=True, review=proof)
    target = dict(resource=resource, operationId=proof['operationId'])
    query = path+'operations/'+target['operationId']
    # Fail the acknowledgement checkpoint, not the Engine operation itself.
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute(f"""CREATE TRIGGER lose_ack BEFORE UPDATE ON docker_{resource}_operations
                       BEGIN SELECT RAISE(ABORT, 'fixture lost acknowledgement'); END""")
    db.close()
    try:
        api(path+'apply', original, 503)
    finally:
        with sqlite3.connect(data/'relaxkonos.db') as db:
            db.execute('DROP TRIGGER lose_ack')
        db.close()
    assert api(query)['phase'] == 'dispatching' and api(base+'pending') == [target]
    review = api(base+'review', target)
    assert review['change']['target'] == target and review['change']['effect'] == 'expected'
    assert not any(key in json.dumps(review) for key in ('contentBase64', 'environment', 'arguments', 'labels'))
    result = api(base+'apply', dict(review=review, confirmed=True))
    assert result == dict(operationId=target['operationId'], phase='resolved', success=False,
                          problemCode='docker.current_state_accepted')
    assert api(query) == api(path+'apply', original) == result and not api(base+'pending')
    print('PASS unconfirmed', resource, review['change']['action'], 'resolved without asserting success', target['operationId'])
    return review['change']


def manual_resolution():
    global core
    assert private and daemon.poll() is None
    base = 'docker/resolutions/'
    assert not api(base + 'pending')
    api(base + 'review', dict(resource='engine', operationId=str(uuid.uuid4())), 400)
    subject = docker('create', '--pull=never', '--network=none', '--name', 'before-rename',
                     'rk-network-fixture:local', '/unused')
    change = dict(containerId=subject, name='before-rename', state='created', action='rename', newName='after-rename')
    original = dict(review=api(route + 'review', change), confirmed=True)
    operation = original['review']['operationId']
    query = route + 'operations/' + operation
    target = dict(resource='container', operationId=operation)
    # Keep the reservation but reject even the first checkpoint after dispatch.
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute("""CREATE TRIGGER lose_ack BEFORE UPDATE ON docker_container_operations
                      BEGIN SELECT RAISE(ABORT, 'fixture acknowledgement fault'); END""")
    db.close()
    api(route + 'apply', original, 503)
    assert docker('inspect', '--format', '{{.Id}}', 'after-rename') == subject
    core.kill()
    core.wait(timeout=10)
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute('DROP TRIGGER lose_ack')
    db.close()
    assert purge_status() == 66
    check_disabled_blocked()
    core = launch()
    assert api(query)['phase'] == 'dispatching' and api(base + 'pending') == [target]
    stale = api(base + 'review', target)
    assert stale['operationId'] == operation and stale['change']['target'] == target
    assert stale['change']['observedId'] == subject and stale['change']['observedName'] == 'after-rename'
    assert stale['change']['observedState'] == 'created' and stale['change']['identity'] == subject
    api(base + 'apply', dict(review=stale, confirmed=False), 400)
    api(base + 'apply', dict(review=dict(stale, change=dict(stale['change'], identity='other')), confirmed=True), 409)
    docker('rename', subject, 'external-rename')
    api(base + 'apply', dict(review=stale, confirmed=True), 409)
    api(base + 'review', target, 409)
    assert api(base + 'pending') == [target] and purge_status() == 66
    docker('rename', subject, 'after-rename')
    login_as('Other device')
    assert not api(base + 'pending')
    api(base + 'review', target, 403)
    login_as('Container recovery')
    api(base + 'apply', dict(review=stale, confirmed=True), 409)
    review = api(base + 'review', target)
    accepted = dict(review=review, confirmed=True)
    result = api(base + 'apply', accepted)
    assert result == dict(operationId=operation, phase='resolved', success=False, problemCode='docker.current_state_accepted')
    assert not api(base + 'pending') and purge_status() == 0
    api(base + 'apply', accepted, 409)
    docker('rename', subject, 'after-acceptance')
    assert api(query) == api(route + 'apply', original) == result
    assert docker('inspect', '--format', '{{.Id}}', 'after-acceptance') == subject
    core.terminate()
    core.wait(timeout=15)
    with sqlite3.connect(data/'relaxkonos.db') as db:
        pending, blob = db.execute('SELECT pending,protected_record FROM docker_container_operations WHERE operation_id=?',
                                   (uuid.UUID(operation).hex,)).fetchone()
        assert pending == 0 and all(value.encode() not in blob for value in (subject, 'after-rename', review['reviewId']))
    db.close()
    core = launch(False)
    api(base + 'pending', expected=404)
    core.terminate()
    core.wait(timeout=15)
    core = launch()
    assert api(query) == result and purge_status() == 0
    docker('rm', subject)
    path = 'docker/network-creations/'
    manual = api(path+'review', dict(name='rk-manual', driver='bridge'))
    network = accept_current('network_creation', path, manual)['observedId']
    assert docker('network', 'inspect', 'rk-manual', '--format', '{{.Id}}') == network
    path = 'docker/network-removals/'
    manual = api(path+'review', dict(networkId=network, name='rk-manual', driver='bridge', scope='local'))
    assert accept_current('network', path, manual)['observedState'] == 'absent'
    path = 'docker/volume-changes/'
    for action, state in (('create', 'present'), ('remove', 'absent')):
        manual = api(path+'review', dict(name='rk-manual-data', driver='local', action=action))
        assert accept_current('volume', path, manual)['observedState'] == state
    assert purge_status() == 0
    print('PASS missing Engine acknowledgement, Core kill, owner and session checks, drift, resolution, encrypted receipt, no replay', operation)


def replace_private_daemon(*, before_start=None, keep_waitable=False):
    global daemon
    if engine_test:
        assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
        previous = Path('/run/docker.pid').read_text().strip()
        subprocess.run(['systemctl', 'restart', 'docker.service'], check=True, timeout=35)
        current = Path('/run/docker.pid').read_text().strip()
        assert current != previous
        print('PASS replacement socket-activated dockerd', previous, current)
        return
    assert private and daemon.poll() is None
    assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
    previous = daemon.pid
    argv = daemon.args
    daemon.terminate()
    if keep_waitable:
        # Leave the group leader waitable. The OS still recognizes the old
        # PID, even though Docker has shut down and released its data root.
        deadline = time.monotonic() + 30
        while not exited_waitable(daemon):
            assert time.monotonic() < deadline, 'private dockerd shutdown timeout'
            time.sleep(.1)
    else:
        assert daemon.wait(timeout=30) == 0
    if before_start:
        before_start()
    daemon = subprocess.Popen(argv, stdout=log, stderr=log)
    assert daemon.pid != previous
    for _ in range(200):
        assert daemon.poll() is None, 'Replacement daemon startup failed'
        if Path('/run/docker.sock').is_socket() and subprocess.run(
                ['docker', 'info'], stdout=log, stderr=log, timeout=10).returncode == 0:
            print('PASS replacement private dockerd process', previous, daemon.pid)
            return
        time.sleep(.1)
    raise TimeoutError('Replacement private Docker daemon')


def exited_waitable(process):
    status = os.waitid(os.P_PID, process.pid, os.WEXITED | os.WNOHANG | os.WNOWAIT)
    if status is None:
        return False
    assert status.si_code == os.CLD_EXITED and status.si_status == 0 and status.si_pid == process.pid
    os.kill(process.pid, 0)
    return True


@contextmanager
def activation_pid_file(mode):
    """Test only the disposable systemd-activated daemon. Restore the same file on every exit."""
    if not engine_test:
        yield
        return
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as probe:
        probe.connect('/run/docker.sock')
        peer = struct.unpack('3i', probe.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))
        assert peer[:2] == (1, 0)
    path = Path('/run/docker.pid')
    saved = path.with_name('rk-saved.pid')
    assert not os.path.lexists(saved) and path.is_file() and not path.is_symlink()
    stat = path.stat()
    pid = int(path.read_text())
    assert pid > 1 and stat.st_uid == 0
    assert pid in map(int, Path('/sys/fs/cgroup/system.slice/docker.service/cgroup.procs').read_text().split())
    assert mode in ('private', 'absent', 'conflict', 'link')
    if mode != 'private':
        path.rename(saved)
    try:
        if mode == 'private':
            path.chmod(0o600)
        elif mode == 'conflict':
            path.write_text('1\n')
            path.chmod(0o644)
        elif mode == 'link':
            path.symlink_to(saved)
        code = subprocess.run(['/usr/bin/test', '-r', path], user=1101, group=1101,
                              extra_groups=[os.stat('/run/docker.sock').st_gid], timeout=5).returncode
        assert code == (1 if mode in ('private', 'absent') else 0)
        yield
    finally:
        if mode == 'private':
            path.chmod(stat.st_mode & 0o777)
        else:
            saved.replace(path)
        assert path.stat().st_ino == stat.st_ino and int(path.read_text()) == pid


def divergent_resolution(keep_waitable=False):
    global core
    assert engine_test or (private and daemon.poll() is None)
    base = 'docker/resolutions/'
    def lose(resource, path, change):
        proof = api(path + 'review', change)
        with sqlite3.connect(data/'relaxkonos.db') as db:
            db.execute(f"""CREATE TRIGGER lose_ack BEFORE UPDATE ON docker_{resource}_operations
                           BEGIN SELECT RAISE(ABORT, 'missing engine response'); END""")
        db.close()
        try:
            with activation_pid_file('private' if resource == 'container' else 'absent'):
                api(path + 'apply', dict(review=proof, confirmed=True), 503)
        finally:
            with sqlite3.connect(data/'relaxkonos.db') as db:
                db.execute('DROP TRIGGER lose_ack')
            db.close()
        return dict(resource=resource, operationId=proof['operationId']), proof

    subject = docker('create', '--pull=never', '--network=none', '--name', 'rk-turnover',
                     'rk-network-fixture:local', '/unused')
    target, proof = lose('container', route, dict(containerId=subject, name='rk-turnover', state='created',
                                                  action='rename', newName='rk-intended'))
    assert docker('inspect', '--format', '{{.Id}}', 'rk-intended') == subject
    docker('rename', subject, 'rk-external')
    volumes = 'docker/volume-changes/'
    volume, creation = lose('volume', volumes, dict(name='rk-removed', driver='local', action='create'))
    docker('volume', 'rm', 'rk-removed')
    for row in (target, volume):
        api(base + 'review', row, 409)
    assert purge_status() == 66
    retained = None
    if keep_waitable:
        assert private and not engine_test
        core.kill()
        core.wait(timeout=15)
        core = launch()
        assert purge_status() == 66
        for row in (target, volume):
            api(base + 'review', row, 409)
        print('PASS Core restart with original daemon alive retains both review and purge barriers')
        retained = daemon
    replace_private_daemon(keep_waitable=keep_waitable)
    if retained:
        assert exited_waitable(retained)
        core.kill()
        core.wait(timeout=15)
        core = launch()
        assert purge_status() == 66
        print('PASS original dockerd clean exit remains waitable and visible across Core restart')
    if engine_test:
        core.kill()
        core.wait(timeout=15)
        core = launch()
        for mode in ('conflict', 'link'):
            with activation_pid_file(mode):
                api(base + 'review', target, 409)
        assert purge_status() == 66
        print('PASS systemd activation conflicting readable PID and symlink block review after Core restart')
    with activation_pid_file('absent'):
        stale = api(base + 'review', target)
    assert stale['change']['effect'] == 'diverged' and stale['change']['observedName'] == 'rk-external'
    with activation_pid_file('private'):
        unchanged = api(base + 'review', volume)
    if engine_test:
        print('PASS root-only and absent PID at dispatch and review, socket peer PID 1 and dedicated service cgroup')
    assert unchanged['change']['effect'] == 'unchanged' and unchanged['change']['observedState'] == 'absent'
    assert unchanged['change']['currentRevision'] == unchanged['change']['beforeRevision']
    assert not unchanged['change'].get('observedId')
    replace_private_daemon()
    api(base + 'apply', dict(review=unchanged, confirmed=True), 409)
    review = api(base + 'review', target)
    api(base + 'apply', dict(review=dict(review, change=dict(review['change'], effect='expected')), confirmed=True), 409)
    docker('rename', subject, 'rk-external-again')
    api(base + 'apply', dict(review=review, confirmed=True), 409)
    assert purge_status() == 66
    for row, path, original, effect in ((target, route, proof, 'diverged'), (volume, volumes, creation, 'unchanged')):
        review = api(base + 'review', row)
        assert review['change']['effect'] == effect
        api(base + 'apply', dict(review=review, confirmed=False), 400)
        receipt = api(base + 'apply', dict(review=review, confirmed=True))
        assert receipt == dict(operationId=row['operationId'], phase='resolved', success=False,
                               problemCode='docker.current_state_accepted')
        assert api(path + 'operations/' + row['operationId']) == receipt
        assert api(path + 'apply', dict(review=original, confirmed=True)) == receipt
        if row == target:
            assert api(base + 'pending') == [volume] and purge_status() == 66
        print('PASS', row['resource'], effect, 'accepted without retry', row['operationId'])
    assert api(base + 'pending') == []
    assert docker('inspect', '--format', '{{.Id}}', 'rk-external-again') == subject
    assert 'rk-removed' not in docker('volume', 'ls', '-q').splitlines()
    assert purge_status() == 0
    if retained:
        assert exited_waitable(retained)
        assert retained.wait(timeout=2) == 0
        print('PASS container and volume accepted with old PID still present, no replay, purge released only after both receipts')
    docker('rm', subject)
    print('PASS daemon change required, second turnover, forged effect and changed facts invalidate review')


def resolution_clients():
    import runpy
    names = ('desktop', 'android')
    containers = {name: docker('create', '--pull=never', '--network=none', '--name', name + '-before',
                               'rk-network-fixture:local', '/unused') for name in names}
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute("""CREATE TRIGGER lose_client_ack BEFORE UPDATE ON docker_container_operations
                      WHEN NEW.pending = 1 BEGIN SELECT RAISE(ABORT, 'fixture acknowledgement fault'); END""")
        prior = db.execute('SELECT count(*) FROM docker_container_operations').fetchone()[0]
    db.close()

    def verify(stage):
        completed = 1 if stage == 'desktop' else 2
        _, volumes, events = plugin
        expected = [('VolumeDriver.Create', 'rk-shared'), ('VolumeDriver.Remove', 'rk-shared')]
        assert [event for event in events if event in expected] == expected[:completed]
        if stage == 'desktop':
            assert list(volumes) == ['rk-shared']
            assert docker('volume', 'inspect', '--format', '{{.Driver}}/{{.Scope}}', 'rk-shared') == 'rkfixture/global'
        else:
            assert not volumes and not docker('volume', 'ls', '-q')
        print('PASS cross-client plugin volume', stage, flush=True)
        tags = docker('image', 'ls', '--format', '{{.Repository}}:{{.Tag}}', 'rk-build').splitlines()
        assert len(tags) == completed
        built = json.loads(docker('image', 'inspect', *tags))
        for image in built:
            assert 'RK_DESKTOP=present' in image['Config']['Env']
            assert image['RepoTags'] == ['rk-build:'+image['Config']['Labels']['io.relaxkonos.build-context']]
        assert sum('RK_ANDROID=present' in image['Config']['Env'] for image in built) == completed - 1
        with sqlite3.connect(data/'relaxkonos.db') as ledger:
            assert ledger.execute('SELECT count(*), sum(pending) FROM docker_image_build_operations').fetchone() == (completed, 0)
        ledger.close()
        print('PASS cross-client image build, inherited desktop base and closed receipts', stage, flush=True)
        for index, name in enumerate(names):
            current = name + ('-external' if index < completed else '-before')
            assert docker('inspect', '--format', '{{.Id}}', current) == containers[name]
        with sqlite3.connect(data/'relaxkonos.db') as check:
            assert check.execute('SELECT count(*) FROM docker_container_operations').fetchone()[0] == prior + completed
            assert not check.execute('SELECT 1 FROM docker_container_operations WHERE pending=1').fetchone()
        check.close()
        print('PASS independent Docker identity, rename and closed reservation', stage, flush=True)

    from threading import Event
    stop = Event()

    def change_after_dispatch():
        for name in names:
            while not stop.wait(.4):
                if docker('inspect', '--format', '{{.Name}}', containers[name]) == '/' + name + '-after':
                    # Leave the Engine reachable during the client's initial receipt lookup.
                    docker('rename', containers[name], name + '-external')
                    if stop.wait(2): return
                    replace_private_daemon()
                    break
            else:
                return

    try:
        with ThreadPoolExecutor(max_workers=1) as worker:
            changes = worker.submit(change_after_dispatch)
            try:
                runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](password, verify, by_stage=True)
            finally:
                stop.set()
                changes.result(timeout=45)
    finally:
        with sqlite3.connect(data/'relaxkonos.db') as db:
            db.execute('DROP TRIGGER lose_client_ack')
        db.close()
        for subject in containers.values():
            docker('rm', subject)
    login_as('Container recovery')


def private_resources():
    global core
    assert daemon is not None and daemon.poll() is None
    assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
    assert not docker('volume', 'ls', '-q') and not docker('ps', '-aq')
    image_build()
    image_import()
    image_pull()
    network = docker('network', 'create', '--internal', '--label', 'com.docker.compose.project=external', 'owned')
    free = docker('network', 'create', '--internal', 'standalone')
    docker('volume', 'create', '--label', 'Com.Docker.Compose.Volume=data', 'external-data')
    docker('volume', 'create', 'standalone-data')
    listed = {n['name']: n['id'] for n in api("docker/inventory/catalog")["networks"]}
    assert listed['owned'] == network and listed['standalone'] == free and len(free) == 64

    path = 'docker/network-removals/'
    target = dict(networkId=free, name='standalone', driver='bridge', scope='local')
    api('docker/networks/'+free+'?confirmed=true', expected=405, method='DELETE')
    api(path+'review', dict(target, name='owned', networkId=network), expected=409)
    api('docker/volumes/external-data?confirmed=true', expected=405, method='DELETE')
    api('docker/volume-changes/review', dict(name='external-data', driver='local', action='remove'), expected=409)
    subprocess.run(['docker', 'import', '-', 'rk-network-fixture:local'], input=bytes(10240),
                   stdout=subprocess.DEVNULL, timeout=30, check=True)
    manual_resolution()
    divergent_resolution()
    container_creation(free)
    api('docker/volumes', dict(name='claim', driver='local', confirmed=True), expected=404)
    for key in (free[:12], 'standalone'):
        api(path+'review', dict(target, networkId=key), expected=400)
    api(path+'review', dict(target, networkId=listed['none'], name='none'), expected=400)
    api(path+'review', dict(target, name='other'), expected=409)
    proof = api(path+'review', target)
    assert proof['change'] == target and len(proof['revision']) == len(proof['reviewId']) == 64
    original = dict(review=proof, confirmed=True)
    api(path+'apply', dict(original, confirmed=False), expected=400)
    api(path+'apply', dict(original, review=dict(proof, revision='F'*64)), expected=409)
    api(path+'apply', dict(original, review=dict(proof, change=dict(target, networkId=network))), expected=409)
    assert docker('network', 'inspect', 'standalone', '--format', '{{.Id}}') == free
    # An unstarted container retains its selected network without a live network endpoint.
    for selector in ('standalone', free):
        holder = docker('create', '--pull=never', '--network='+selector, 'rk-network-fixture:local', '/unused')
        assert docker('inspect', '--format', '{{.State.Status}}', holder) == 'created'
        assert docker('network', 'inspect', free, '--format', '{{len .Containers}}') == '0'
        api(path+'review', target, expected=409)
        api(path+'apply', original, expected=409)
        assert docker('network', 'inspect', free, '--format', '{{.Id}}') == free
        docker('rm', holder)
    unrelated = docker('create', '--pull=never', '--network=none', 'rk-network-fixture:local', '/unused')
    assert api(path+'review', target)['change'] == target
    docker('rm', unrelated)
    print('PASS empty endpoint map, created container by name and ID, late attachment and unrelated container')
    # A new network with the same name must never become the target of a prior approval.
    docker('network', 'rm', free)
    replacement = docker('network', 'create', '--internal', 'standalone')
    assert replacement != free
    api(path+'apply', original, expected=404)
    proof = api(path+'review', dict(target, networkId=replacement))
    original = dict(review=proof, confirmed=True)
    query = path+'operations/'+proof['operationId']
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute("""CREATE TRIGGER block_terminal BEFORE UPDATE ON docker_network_operations
                      WHEN NEW.pending=0 BEGIN SELECT RAISE(ABORT, 'fixture terminal write fault'); END""")
    db.close()
    api(path+'apply', original, expected=503)
    assert 'standalone' not in docker('network', 'ls', '--format', '{{.Name}}').splitlines()
    core.kill()
    core.wait(timeout=10)
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute('DROP TRIGGER block_terminal')
        pending, blob = db.execute("SELECT pending,protected_record FROM docker_network_operations WHERE operation_id=?",
                                   (uuid.UUID(proof['operationId']).hex,)).fetchone()
        assert pending == 1 and all(value.encode() not in blob for value in (replacement, 'standalone', proof['reviewId']))
    db.close()
    assert purge_status() == 66
    check_disabled_blocked()
    recreated = docker('network', 'create', '--internal', 'standalone')
    core = launch()
    assert api(path+'apply', original)['phase'] == 'reconcile'
    result = api(query)
    assert result['phase'] == 'verified' and result['success'] and result['operationId'] == proof['operationId']
    assert api(path+'apply', original) == result and purge_status() == 0
    api(path+'apply', dict(original, review=dict(proof, revision='F'*64)), expected=409)
    assert docker('network', 'inspect', 'standalone', '--format', '{{.Id}}') == recreated
    clean = api(path+'review', dict(target, networkId=recreated))
    direct = api(path+'apply', dict(review=clean, confirmed=True))
    assert direct['phase'] == 'verified' and direct['success']
    assert api(path+'operations/'+clean['operationId']) == direct
    print('PASS network retirement, review, stale replacement, sealed acknowledgement, restart, readback and replay')
    volume_checks()
    image_removal()
    assert docker('network', 'inspect', 'owned', '--format', '{{.Id}}') == network
    assert 'standalone' not in docker('network', 'ls', '--format', '{{.Name}}').splitlines()
    assert docker('volume', 'ls', '-q') == 'external-data' and not docker('ps', '-aq')
    creations = 'docker/network-creations/'
    valid = api(creations+'review', dict(name='confirmed', driver='bridge'))
    approved = dict(confirmed=True, review=valid)
    complete = api(creations+'apply', approved)
    assert complete['success'] and complete['phase'] == 'verified'
    assert api(creations+'apply', approved) == api(creations+'operations/'+valid['operationId']) == complete
    assert docker('network', 'ls', '--format', '{{.Name}}').splitlines().count('confirmed') == 1
    docker('network', 'rm', 'confirmed')
    print('PASS normal network creation and duplicate delivery')
    network_creation(False)
    network_creation(True)
    volume_checks(replace=True)
    print('PASS standalone deletion, short ID, alias, built-in network, protected volume/network, attachment and label guards')


def engine_lifecycle():
    def unit(name):
        fields = 'ActiveState,MainPID,InvocationID,UnitFileState' if name == 'docker.service' else 'ActiveState,UnitFileState'
        output = subprocess.check_output(['systemctl', 'show', name, '--all', '-p', fields], text=True)
        return dict(line.split('=', 1) for line in output.splitlines())

    global core, token
    path = 'docker/engine-changes/'

    def prepare(action, expected=200):
        return api(path+'review', dict(action=action, stopActivationSocket=action == 'stop'), expected=expected)

    def control(action):
        proof = prepare(action)
        result = api(path+'apply', dict(review=proof, confirmed=True))
        if not result['success']:
            print("action phase", action, result['phase'], result['problemCode'], api(path+'operations/'+proof['operationId'])['phase'])
            print(unit('docker.service'), unit('docker.socket'))
        assert result['operationId'] == proof['operationId'] and result['phase'] == 'verified' and result['success']
        assert api(path+'operations/'+proof['operationId']) == result
        return result

    def running():
        assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
        assert not docker('ps', '-aq')
        current = unit('docker.service')
        assert current['ActiveState'] == 'active' and int(current['MainPID']) > 1 and current['InvocationID']
        return current

    first, activation = running(), unit('docker.socket')
    assert activation['ActiveState'] == 'active'
    api('docker/installation/plan', expected=404)
    api('docker/installation/plan', dict(confirmed=False), expected=404)
    api('docker/installation/execute', dict(confirmed=False), expected=404)
    api('docker/engine/stop', dict(confirmed=True, stopActivationSocket=True), expected=404)
    api(path+'review', dict(action='stop'), expected=400)
    api(path+'review', dict(action='stop', stopActivationSocket=False), expected=400)
    api(path+'review', dict(action='restart', stopActivationSocket=True), expected=400)
    prepare('start', expected=409)
    # Exercise confirmed submissions only against the isolated service. Control transfer
    # must revoke the previous session without transferring its unused authorization.
    previous = token
    offered = prepare('restart')
    submission = dict(review=offered, confirmed=True)
    query = path+'operations/'+offered['operationId']
    login_as('Engine handover')
    next_controller = token
    token = previous
    prepare('restart', expected=403)
    api(path+'apply', submission, expected=403)
    api(query, expected=403)
    token = next_controller
    assert prepare('restart')['revision'] == offered['revision']
    api(path+'apply', submission, expected=409)
    api(query, expected=404)
    assert running() == first and unit('docker.socket') == activation
    print('PASS control transfer denied former controller and rejected inherited review without restart or receipt')
    stale = prepare('stop')
    api(path+'apply', dict(review=stale, confirmed=False), expected=400)
    api(path+'apply', dict(review=dict(stale, change=dict(action='restart', stopActivationSocket=False)), confirmed=True), expected=409)
    assert running() == first and unit('docker.socket') == activation
    subprocess.run(['systemctl', 'restart', 'docker.service'], check=True, timeout=35)
    first = running()
    api(path+'apply', dict(review=stale, confirmed=True), expected=409)
    api(path+'operations/'+stale['operationId'], expected=404)
    assert running() == first
    print('PASS retired route, scope mismatch, missing confirmation, tampering and stale service refused')
    proof = prepare('restart')
    original = dict(review=proof, confirmed=True)
    query = path+'operations/'+proof['operationId']
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute("INSERT INTO docker_network_operations VALUES ('fixture','test','test',1,randomblob(32))")
        db.commit()
        api(path+'apply', original, expected=409)
        assert running() == first
        db.execute("DELETE FROM docker_network_operations WHERE operation_id='fixture'")
        db.execute("""CREATE TRIGGER block_engine BEFORE UPDATE ON docker_engine_operations
                      WHEN NEW.pending=0 BEGIN SELECT RAISE(ABORT, 'fixture terminal write fault'); END""")
    db.close()
    api(path+'apply', original, expected=503)
    second = running()
    assert second['InvocationID'] != first['InvocationID'] and second['MainPID'] != first['MainPID']
    assert second['UnitFileState'] == first['UnitFileState']
    assert purge_status() != 0
    api(path+'apply', dict(review=prepare('stop'), confirmed=True), expected=409)
    volume = api('docker/volume-changes/review', dict(name='engine-block', action='create', driver='local'))
    api('docker/volume-changes/apply', dict(review=volume, confirmed=True), expected=409)
    core.kill()
    core.wait(timeout=10)
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute('DROP TRIGGER block_engine')
        pending, blob = db.execute("SELECT pending,protected_record FROM docker_engine_operations WHERE operation_id=?",
                                   (uuid.UUID(proof['operationId']).hex,)).fetchone()
        assert pending == 1 and all(item.encode() not in blob for item in (proof['revision'], proof['reviewId'], 'restart'))
    db.close()
    check_disabled_blocked()
    core = launch()
    api(query, expected=403)
    api(path+'apply', original, expected=403)
    assert running() == second and purge_status() != 0
    login_as('Engine handover')
    receipt = api(query)
    assert receipt['success'] and receipt['phase'] == 'verified' and receipt['operationId'] == proof['operationId']
    assert api(path+'apply', original) == receipt and running() == second and purge_status() == 0
    print('PASS private restart, encrypted reservation, reciprocal exclusion, purge and deactivation guard, readback without replay')
    core.terminate()
    core.wait(timeout=15)
    core = launch(False)
    api('docker/inventory', expected=404)
    assert running() == second
    core.terminate()
    core.wait(timeout=15)
    core = launch()
    login_as('Engine handover')
    assert api(query) == receipt and running() == second and purge_status() == 0
    print('PASS settled engine receipt allowed Docker deactivation, route absent, same receipt and daemon after reactivation')
    stop = control('stop')
    assert stop['success'], stop['problemCode']
    for status in (api('docker/status'), api('docker/status')):
        assert not status['isAvailable'] and status['problemCode'] == 'docker.unavailable', status['problemCode']
    stopped = unit('docker.service')
    assert stopped['ActiveState'] == 'inactive' and stopped['MainPID'] == '0'
    assert unit('docker.socket')['ActiveState'] == 'inactive'
    assert not Path('/run/docker.sock').exists()
    print('PASS status reads did not reactivate the daemon')
    start = control('start')
    assert start['success'] and api('docker/status')['isAvailable'], start['problemCode']
    third = running()
    assert third['InvocationID'] != second['InvocationID'] and third['UnitFileState'] == first['UnitFileState']
    assert unit('docker.socket') == activation
    # A different listen path or extra triggers are not part of the confirmed action.
    socket_unit = Path('/etc/systemd/system/docker.socket')
    text = socket_unit.read_text()
    assert 'ListenStream=/run/docker.sock' in text
    try:
        socket_unit.write_text(text + 'ListenStream=/run/another.sock\n')
        subprocess.run(['systemctl', 'daemon-reload'], check=True, timeout=20)
        prepare('stop', expected=503)
        assert running() == third and unit('docker.socket') == activation
    finally:
        socket_unit.write_text(text)
        subprocess.run(['systemctl', 'daemon-reload'], check=True, timeout=20)
    print('PASS nonexclusive activation socket was not stopped')
    proxy_drop_in(running)
    print('PASS private Docker engine lifecycle')


def proxy_drop_in(running):
    assert engine_test and Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    parent = Path('/etc/systemd/system/docker.service.d')
    target = parent / 'http-proxy.conf'
    parent.mkdir()
    route = 'docker/proxy'
    one = 'http://127.0.0.1:38172'
    two = 'http://127.0.0.1:38173'

    def reload_units():
        subprocess.run(['systemctl', 'daemon-reload'], check=True, timeout=20)

    def change(url):
        draft = None if url is None else dict(enabled=True, source='custom', httpProxy=url, httpsProxy=url,
            noProxy='localhost', applyToBuild=False, applyToEngine=True, applyToImageTags=False, applyToRuntimeDownloads=False)
        return dict(action='clear' if draft is None else 'save', expectedRevision=api(route)['revision'], settings=draft)

    def save(url, expected=200, interrupt=False):
        global core
        request = change(url)
        proof = api(route+'/review', request, expected=expected)
        if expected != 200:
            return
        assert set(proof) == {'operationId', 'revision', 'expiresAt', 'reviewId'}
        proposal = dict(proof, change=request)
        query = route+'/operations/'+proof['operationId']
        apply = route+'/apply'
        commit = dict(review=proposal, confirmed=True)
        api(apply, dict(commit, confirmed=False), expected=400)
        api(apply, dict(commit, review=dict(proposal, change=change(one if url != one else two))), expected=409)
        api(query, expected=404)
        if interrupt:
            with sqlite3.connect(data/'relaxkonos.db') as db:
                db.execute("""CREATE TRIGGER block_proxy BEFORE UPDATE ON docker_proxy_operations
                              WHEN NEW.pending=0 BEGIN SELECT RAISE(ABORT, 'fixture terminal write fault'); END""")
            db.close()
            api(apply, commit, expected=503)
            now = running()
            core.kill()
            core.wait(timeout=10)
            with sqlite3.connect(data/'relaxkonos.db') as db:
                db.execute('DROP TRIGGER block_proxy')
                pending, blob = db.execute("SELECT pending,protected_record FROM docker_proxy_operations WHERE operation_id=?",
                                           (uuid.UUID(proof['operationId']).hex,)).fetchone()
                assert pending == 1 and all(item.encode() not in blob for item in (proof['revision'], proof['reviewId'], url))
            db.close()
            assert purge_status() != 0
            core = launch()
            api(query, expected=403)
            login_as('Engine handover')
            receipt = api(query)
            assert running() == now and purge_status() == 0
        else:
            receipt = api(apply, commit)
        assert receipt['success'] and receipt['phase'] == 'verified' and receipt['operationId'] == proof['operationId'], receipt
        now = running()
        assert api(query) == receipt and api(apply, commit) == receipt and running() == now
        api(route+'/review', request, expected=409)
        return api(route)

    def verify(url):
        assert target.stat().st_mode & 0o777 == 0o600 and target.stat().st_uid == 0
        assert len(os.getxattr(target, 'user.relaxkonos.docker-proxy')) == 32
        assert json.loads(docker('info', '--format', '{{json .}}'))['HttpProxy'] == url
        assert api(route)['effectiveHttpProxy'] == url

    first = running()
    api(route, method='PUT', expected=405)
    api(route, method='DELETE', expected=405)
    api(route+'/review', dict(action='clear', expectedRevision=api(route)['revision']), expected=400)
    save(None, expected=409)
    save('http://example:fixture@127.0.0.1:38172', expected=400)
    assert not target.exists() and not api(route)['settings']['enabled']
    foreign = b'[Service]\nEnvironment="NO_PROXY=localhost"\n'
    target.write_bytes(foreign)
    target.chmod(0o600)
    reload_units()
    save(one, expected=409)
    assert target.read_bytes() == foreign and running() == first
    target.unlink()
    outside = Path('/tmp/never-create')
    target.symlink_to(outside)
    reload_units()
    # The dangling override can itself mark UnitFileState bad during daemon-reload.
    linked = running()
    assert linked['MainPID'] == first['MainPID'] and linked['InvocationID'] == first['InvocationID']
    save(one, expected=409)
    assert target.is_symlink() and not outside.exists()
    assert running() == linked
    target.unlink()
    reload_units()
    assert running() == first
    result = save(one, interrupt=True)
    assert result['settings']['enabled'] and target.exists()
    verify(one)
    second = running()
    assert second != first
    original = target.read_bytes()
    written = target.stat().st_ino
    link = parent.parent / '.rk-proxy-hardlink'
    os.link(target, link)
    save(two, expected=409)
    assert target.samefile(link) and running() == second
    link.unlink()
    target.write_bytes(original.replace(b'38172', b'38174'))
    reload_units()
    save(None, expected=409)
    assert target.read_bytes() == original.replace(b'38172', b'38174') and running() == second
    assert api(route)['settings']['enabled']
    target.write_bytes(original)
    reload_units()
    assert save(two)['settings']['httpProxy'] == two and target.stat().st_ino != written
    verify(two)
    third = running()
    assert third != second
    cleared = save(None)
    assert not cleared['settings']['enabled'] and not target.exists() and running() != third
    assert not json.loads(docker('info', '--format', '{{json .}}'))['HttpProxy'] and not list(parent.iterdir())
    print('PASS reviewed proxy interruption, readback, no replay, private creation, replacement, retirement, credential rejection, foreign file, links and drift')


private = os.environ.get('RK_PRIVATE_RESOURCES') == '1'
daemon = None
plugin = None
if ledgers:
    assert not private and not engine_test and not os.path.lexists("/run/docker.sock")
elif not private and not engine_test:
    assert docker('image', 'inspect', 'redis:8-alpine', '--format', '{{len .Config.Volumes}}') == '0'
helper_process = subprocess.Popen([helper, '--linux-service', '--config', config], stdout=log, stderr=log)
core = None
cid = None
try:
    if engine_test:
        subprocess.run(['systemctl', 'start', 'docker.service'], check=True, timeout=40)
    if private:
        assert not os.path.lexists('/run/docker.sock') and not Path('/var/lib/rk-docker').exists()
        if os.environ.get('RK_PLUGIN_VOLUMES') == '1':
            import runpy
            plugin = runpy.run_path('/opt/docker_volume_fixture.py')['start_driver']()
        daemon = subprocess.Popen(['/usr/bin/dockerd', '--host=unix:///run/docker.sock', '--group=rkserver',
            '--data-root=/var/lib/rk-docker', '--storage-driver=vfs', '--bridge=none',
            '--iptables=false', '--ip6tables=false', '--ip-forward=false', '--ip-masq=false'],
            stdout=log, stderr=log)
        for _ in range(200):
            assert daemon.poll() is None, 'Private Docker daemon startup failed'
            if Path('/run/docker.sock').is_socket() and subprocess.run(
                    ['docker', 'info'], stdout=log, stderr=log, timeout=10).returncode == 0:
                break
            time.sleep(.1)
        else:
            raise TimeoutError('Private Docker daemon')
    for _ in range(120):
        if ipc.is_socket():
            break
        assert helper_process.poll() is None, ('Helper', helper_process.returncode)
        time.sleep(.1)
    if Path('/opt/deployment-alert-live.py').is_file():
        import runpy
        assert engine_test and not private and not plugin
        env['EventAlerts__DatabasePath'] = 'data/event-alerts.db'
        fixture = runpy.run_path('/opt/deployment-alert-live.py')
        volumes = Path('/opt/deployment-volume-live.py')
        success = 'PASS private deployment alert recovery'
        for script, feature in ((volumes, 'volume'), (Path('/opt/deployment-secret-live.py'), 'secret'),
                                (Path('/opt/deployment-template-live.py'), 'template'),
                                (Path('/opt/deployment-compose-live.py'), 'compose'),
                                (Path('/opt/deployment-site-live.py'), 'site')):
            if script.is_file():
                recovery = runpy.run_path(str(script))
                recovery['configure'](env)
                if feature == 'volume' and Path('/opt/nginx-clients').is_dir():
                    def mobile(descriptor, verify):
                        def stage(name):
                            if name == 'takeover':
                                login_as('Volume verification')
                            else:
                                verify(name)
                        login = password + '\n' + descriptor
                        if tablet_tls:
                            login += '\n' + tablet_pin
                        runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](
                            login, stage, by_stage=True, android_only=True, android_takeover=True)
                    fixture['verification_args'] = dict(mobile=mobile)
                if feature in ('template', 'compose'):
                    fixture['catalog_fixture'] = True
                if feature == 'site':
                    def grant(instance):
                        result = api('privileged/elevation', dict(capability='NginxConfigurationWrite',
                                     target=instance, password=password))
                        assert result['elevated']
                    fixture['verification_args'] = dict(grant=grant)
                if 'verify_purge' in recovery:
                    recovery['verify_purge'](api, launch, purge_status, data, env)
                for name in ('verify', 'worker_layer', 'entrypoint'):
                    if name in recovery:
                        fixture[name] = recovery[name]
                success = 'PASS private deployment ' + feature + ' recovery'
        core = launch()
        image_pull(fixture)
        print(success)
        raise SystemExit(0)
    core = launch()
    assert purge_status() == 0
    if ledgers:
        check_ledger_schema()
        raise SystemExit(0)
    if engine_test:
        assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
        subprocess.run(['docker', 'import', '-', 'rk-network-fixture:local'], input=bytes(10240),
                       stdout=subprocess.DEVNULL, timeout=30, check=True)
        divergent_resolution()
        engine_lifecycle()
        raise SystemExit(0)
    if plugin:
        plugin_volume_checks()
        if Path('/opt/nginx-clients').is_dir():
            subprocess.run(['docker', 'import', '-', 'rk-network-fixture:local'], input=bytes(10240),
                           stdout=subprocess.DEVNULL, timeout=30, check=True)
            resolution_clients()
        raise SystemExit(0)
    if private and os.environ.get('RK_PRIVATE_EXIT') == '1':
        assert not engine_test and not plugin and daemon.poll() is None
        assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
        subprocess.run(['docker', 'import', '-', 'rk-network-fixture:local'], input=bytes(10240),
                       stdout=subprocess.DEVNULL, timeout=30, check=True)
        divergent_resolution(keep_waitable=True)
        raise SystemExit(0)
    if private and os.environ.get('RK_PRIVATE_BUILDS') == '1':
        image_build()
        raise SystemExit(0)
    if private:
        private_resources()
        raise SystemExit(0)
    cid = docker('run', '--pull=never', '--network=none', '--name', name, '--label', 'rkfixture='+name,
                 '--detach', 'redis:8-alpine', 'sh', '-c',
                 "trap 'echo stopping; sleep 5; exit 0' TERM; echo ready; while :; do sleep .1; done")
    assert re.fullmatch('[0-9a-f]{64}', cid)
    assert docker('logs', cid) == 'ready'
    # Interrupt only the terminal SQLite transition. The Engine acknowledgement must survive.
    original = dict(confirmed=True, review=review('pause'))
    operation = original['review']['operationId']
    query = route+'operations/'+operation
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute("""CREATE TRIGGER block_terminal BEFORE UPDATE ON docker_container_operations
                      WHEN NEW.pending=0 BEGIN SELECT RAISE(ABORT, 'fixture terminal write fault'); END""")
    db.close()
    api(route+'apply', original, expected=503)
    assert docker('inspect', '--format', '{{.State.Status}}', cid) == 'paused'
    check_pending()
    core.kill()
    core.wait(timeout=10)
    with sqlite3.connect(data/'relaxkonos.db') as db:
        db.execute('DROP TRIGGER block_terminal')
    db.close()
    assert purge_status() == 66
    check_disabled_blocked()
    docker('rename', cid, name+'drift')
    core = launch()
    pending = api(query)
    assert pending['operationId'] == operation and pending['phase'] == 'reconcile' and not pending['success']
    assert api(route+'apply', original) == pending and purge_status() == 66
    check_pending()
    docker('rename', cid, name)
    assert api(route+'apply', original) == pending
    verified = api(query)
    assert verified['operationId'] == operation and verified['phase'] == 'verified' and verified['success']
    assert api(route+'apply', original) == verified and purge_status() == 0
    assert docker('unpause', cid) == cid
    assert api(query) == api(route+'apply', original) == verified
    assert docker('inspect', '--format', '{{.State.Status}}', cid) == 'running'
    print('PASS Engine acknowledgement survived final write failure, drift held lock, readback verified, no re-pause')
    core.terminate()
    core.wait(timeout=15)
    core = launch(False)
    api('docker/inventory', expected=404)
    core.terminate()
    core.wait(timeout=15)
    core = launch()
    assert api(query) == verified
    print('PASS Docker deactivation blocked while pending, accepted after readback, receipt retained after re-enabling')
    original = dict(confirmed=True, review=review())
    operation = original['review']['operationId']
    with ThreadPoolExecutor(max_workers=1) as pool:
        response = pool.submit(api, route+'apply', original)
        for _ in range(100):
            if signals() == 1:
                break
            if response.done():
                response.result()
                raise AssertionError('Command ended before the interruption point')
            time.sleep(.05)
        assert signals() == 1 and not response.done()
        check_pending()
        core.kill()
        core.wait(timeout=10)
        try:
            response.result(timeout=8)
        except (OSError, http.client.HTTPException):
            pass
        else:
            raise AssertionError('Core returned an unexpected completion')
    assert docker('wait', cid) == '0'
    check_disabled_blocked()
    assert purge_status() == 66
    core = launch()
    assert purge_status() == 66
    print('PASS pending reservation blocked purge while offline and after restart')
    assert helper_process.poll() is None and signals() == 1
    receipt = api(route+'operations/'+operation)
    assert receipt['operationId'] == operation and receipt['phase'] in ('dispatching', 'reconcile') and not receipt['success']
    check_pending()
    # A separate operator starts the same container. Neither a retry nor a new review may stop it.
    assert docker('start', cid) == cid
    assert api(route+'apply', original) == receipt
    api(route+'apply', dict(confirmed=True, review=review()), expected=409)
    assert signals() == 1 and docker('inspect', '--format', '{{.State.Status}}', cid) == 'running'
    print('PASS real TERM, Core SIGKILL before receipt, protected pending record, restart, replay and duplicate blocked')
except Exception:
    log.flush()
    trace = Path('/tmp/service.log').read_text(errors='ignore')
    if private:
        print([line[:160] for line in trace.splitlines() if 'failed to start daemon' in line][:2])
    print('FAIL exception types', sorted(set(re.findall(r'\b[\w.]+Exception\b', trace)))[:12])
    print('FAIL service frames', re.findall(r' at (RelaxKonOS[\w.]+)\(', trace)[-10:])
    raise
finally:
    for process in (core, helper_process, daemon):
        if process is not None and process.poll() is None:
            process.terminate()
            try:
                process.wait(timeout=15)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait(timeout=5)
    if cid and re.fullmatch('[0-9a-f]{64}', cid):
        assert docker('ps', '-aq', '--no-trunc', '--filter', 'label=rkfixture='+name) == cid
        docker('rm', '--force', cid)
        assert not docker('ps', '-aq', '--filter', 'label=rkfixture='+name)
