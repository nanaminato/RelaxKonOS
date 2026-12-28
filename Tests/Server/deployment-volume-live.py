"""Rebind existing managed local volumes after losing the entire private Core data tree."""
import base64
import hashlib
import json
import os
from pathlib import Path
import secrets
import time
import uuid


def configure(env):
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    key = Path('/opt/volume-recovery.key')
    with key.open('xb') as stream:
        os.fchmod(stream.fileno(), 0o600)
        stream.write(secrets.token_bytes(32))
    os.chown(key, 1101, 1101)
    binding = 'BusinessRecovery__Subjects__Linux__1100__'
    env.update({'BusinessRecovery__HostId': str(uuid.uuid4()), binding+'Username': 'rktest',
                binding+'SubjectId': str(uuid.uuid4()), binding+'KeyFile': str(key)})


def verify(api, docker, restart, data, repository, calls, env, handoff, *, mobile=None):
    assert data.resolve() == Path('/opt/server/data')
    assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
    assert not docker('ps', '-aq') and not docker('volume', 'ls', '-q')
    prefix = 'application-deployments/'
    volumes = [dict(name='state', containerPath='/state', readOnly=False),
               dict(name='assets', containerPath='/assets', readOnly=True)]
    app = api(prefix+'applications', dict(name='probe-volume', workloadKind='worker', sourceKind='image',
              readinessLevel='process', healthCheckPath=None, volumes=volumes), key=uuid.uuid4().hex)
    aid = str(uuid.UUID(app['id']))
    path = prefix+'applications/'+aid
    backup = 'backup-recovery/applications/'+aid+'/'
    print('PASS created application with two managed volumes', aid, flush=True)

    def deploy(target=path):
        request = dict(confirmed=True, source=dict(imageReference=repository+':stable'),
                       expectedUpdatedAt=api(target)['application']['updatedAt'])
        operation = api(target+'/deploy', request, expected=202, key=uuid.uuid4().hex)['operationId']
        return wait(operation)

    def wait(operation):
        until = time.monotonic()+60
        while (result := api(prefix+'operations/'+operation))['state'].lower() in ('queued', 'running'):
            assert time.monotonic() < until, 'deployment timeout'
            time.sleep(.2)
        assert result['state'].lower() == 'succeeded', (result['stage'], result.get('problemCode'))
        return result['targetRevisionId']

    def inspect(cid):
        return json.loads(docker('inspect', '--type', 'container', cid))[0]

    first = deploy()
    initial = inspect(api(path)['application']['containerId'])
    assert len(initial['Mounts']) == 2
    markers = {}
    for mount in initial['Mounts']:
        assert mount['Type'] == 'volume' and mount['Driver'] == 'local'
        root = Path(mount['Source']).resolve(strict=True)
        assert root.parent.parent == Path('/var/lib/rk-docker/volumes') and root.name == '_data'
        marker = root/'rk-probe'
        with marker.open('xb') as stream:
            stream.write(secrets.token_bytes(48))
        markers[marker] = (marker.stat().st_ino, hashlib.sha256(marker.read_bytes()).digest())
    second = deploy()
    current = api(path)
    cid = current['application']['containerId']
    assert first != second and cid != initial['Id']
    assert [r['id'] for r in current['revisions']] == [second, first]
    print('PASS redeployed on original volumes', first, second, cid, flush=True)

    def observed():
        item = inspect(cid)
        assert item['State']['Running'] and item['RestartCount'] == 0
        assert {m['Destination']: m['RW'] for m in item['Mounts']} == {'/state': True, '/assets': False}
        verify_files()
        return (item['Id'], item['State']['Pid'], item['State']['StartedAt'], item['Mounts'], len(calls))

    def verify_files():
        for marker, identity in markers.items():
            assert (marker.stat().st_ino, hashlib.sha256(marker.read_bytes()).digest()) == identity

    original = observed()
    share = next(m['Name'] for m in original[3] if m['Destination'] == '/state')
    extra = docker('create', '--pull=never', '--network=none', '--volume', share+':/shared:ro', inspect(cid)['Image'])
    assert inspect(extra)['State']['Status'] == 'created'
    api(backup+'export-descriptor', method='POST', expected=409)
    docker('rm', extra)
    exported = api(backup+'export-descriptor', method='POST')['data']
    raw = base64.b64decode(exported, validate=True)
    assert len(raw) <= 2097152 and all(value.encode() not in raw for value in [cid, share, '/assets', 'probe-volume'])
    print('PASS stopped reference blocked export, encrypted bytes', len(raw), 'digest',
          hashlib.sha256(raw).hexdigest(), flush=True)
    assert observed() == original

    def fresh():
        assert (data/'application-deployments/catalog.json').is_file()
        data.rename('/opt/source-private-data-'+uuid.uuid4().hex)
        data.mkdir(mode=0o700)
        os.chown(data, 1101, 1101)
        assert not any(data.iterdir())

    restart(fresh)
    api(path, expected=404)
    assert observed() == original
    req = dict(data=exported, confirmed=True)
    route = backup+'restore-descriptor'
    replay = uuid.uuid4().hex
    api(route, dict(req, confirmed=False), expected=400, key=replay)
    key = Path('/opt/volume-recovery.key')
    key.rename('/opt/key-offline')
    try:
        api(route, req, expected=409, key=replay)
    finally:
        Path('/opt/key-offline').rename(key)
    broken = json.loads(raw)
    ciphertext = bytearray(base64.b64decode(broken['Ciphertext']))
    ciphertext[0] ^= 1
    broken['Ciphertext'] = base64.b64encode(ciphertext).decode()
    api(route, dict(req, data=base64.b64encode(json.dumps(broken).encode()).decode()), expected=409, key=replay)
    extra = docker('create', '--pull=never', '--network=none', '--volume', share+':/shared:ro', inspect(cid)['Image'])
    api(route, req, expected=409, key=replay)
    api(path, expected=404)
    assert observed() == original
    print('PASS empty Core, confirmation, missing key, damaged ciphertext and stopped sharer refused, no entry', flush=True)
    docker('rm', extra)
    if mobile:
        import stat
        returned = None

        def receive(stage):
            nonlocal returned
            assert stage == 'android'
            directory = Path('/opt/nginx-clients')
            with open(directory/'exported', 'rb', opener=lambda p, f: os.open(p, f | os.O_NOFOLLOW)) as file:
                info = os.fstat(file.fileno())
                assert stat.S_ISREG(info.st_mode) and info.st_nlink == 1 and info.st_uid == directory.stat().st_uid
                assert 0 < info.st_size <= 2097152
                returned = file.read(info.st_size)

        mobile(exported, receive)
        assert returned and returned != raw and all(s.encode() not in returned for s in [cid, share, '/assets', 'probe-volume'])
        view = api(path)
        assert view['application']['containerId'] == cid and view['application']['currentRevisionId'] == second
        assert [r['id'] for r in view['revisions']] == [second, first] and not view['operations']
        assert observed() == original
        replay = uuid.UUID(json.loads(raw)['Manifest']['BundleId']).hex
        restart()
        assert api(route, req, expected=201, key=replay)['containerId'] == cid
        assert observed() == original
        print('PASS fresh PAM login and restarted Core replayed Android request, volumes and container unchanged', flush=True)
        restart(fresh)
        api(path, expected=404)
        req = dict(data=base64.b64encode(returned).decode(), confirmed=True)
        replay = uuid.UUID(json.loads(returned)['Manifest']['BundleId']).hex

    restored = api(route, req, expected=201, key=replay)
    assert restored['id'] == aid and restored['containerId'] == cid and restored['volumes'] == volumes
    api(route, req, expected=409, key=uuid.uuid4().hex)
    assert observed() == original
    restart()
    assert api(route, req, expected=201, key=replay)['id'] == aid
    view = api(path)
    assert view['application']['containerId'] == cid and view['application']['currentRevisionId'] == second
    assert view['application']['actualState'].lower() == 'running'
    assert [r['id'] for r in view['revisions']] == [second, first] and not view['operations']
    assert all(r['volumes'] == volumes for r in view['revisions'])
    assert observed() == original and docker('ps', '-aq', '--no-trunc') == cid
    print('PASS restored both revisions, no operation history, same-key replay after restart, unchanged files and mounts',
          original[1], original[2], 'requests', len(calls), flush=True)

    if mobile:
        print('PASS Android deployment recovery verified in a second empty catalog', flush=True)

    # Reopen a stopped deployment and an unrelated running application with no volumes together.
    stop = api(path+'/stop', dict(confirmed=True), expected=202, key=uuid.uuid4().hex)
    wait(stop['operationId'])
    halted = inspect(cid)
    assert halted['State']['Status'] == 'exited'
    stopped = api(backup+'export-descriptor', method='POST')['data']
    plain = api(prefix+'applications', dict(name='probe-plain', workloadKind='worker', sourceKind='image',
                readinessLevel='process', healthCheckPath=None), key=uuid.uuid4().hex)
    plain_path = prefix+'applications/'+plain['id']
    plain_revision = deploy(plain_path)
    other = inspect(api(plain_path)['application']['containerId'])
    assert not other['Mounts'] and other['State']['Running']
    plain_backup = 'backup-recovery/applications/'+plain['id']+'/'
    plain_file = api(plain_backup+'export-descriptor', method='POST')['data']
    total = len(calls)
    print('PASS export stopped deployment and live application without volumes', plain['id'], plain_revision, flush=True)
    restart(fresh)
    api(path, expected=404)
    api(plain_path, expected=404)
    api(route, dict(data=plain_file, confirmed=True), expected=409, key=uuid.uuid4().hex)
    api(path, expected=404)
    api(route, dict(data=stopped, confirmed=True), expected=201, key=uuid.uuid4().hex)
    api(plain_backup+'restore-descriptor', dict(data=plain_file, confirmed=True), expected=201, key=uuid.uuid4().hex)
    restart()
    stopped_view = api(path)['application']
    assert stopped_view['desiredState'].lower() == stopped_view['actualState'].lower() == 'stopped'
    assert stopped_view['volumes'] == volumes and stopped_view['containerId'] == cid
    plain_view = api(plain_path)['application']
    assert plain_view['currentRevisionId'] == plain_revision and plain_view['containerId'] == other['Id']
    assert not plain_view['volumes'] and plain_view['actualState'].lower() == 'running'
    assert inspect(cid)['State'] == halted['State'] and inspect(cid)['Mounts'] == halted['Mounts']
    assert inspect(other['Id'])['State'] == other['State'] and len(calls) == total
    verify_files()
    print('PASS wrong application rejected, stopped stayed stopped, no-volume worker unchanged',
          other['Id'], other['State']['Pid'], 'requests', total, flush=True)
