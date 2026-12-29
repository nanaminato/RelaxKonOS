"""Single-service catalog retention, only inside the private nspawn Docker fixture."""
import json
import os
from pathlib import Path
import re
import runpy
import secrets
import time
import uuid


worker = runpy.run_path('/opt/template-worker.py')
worker_layer = worker['worker_layer']
entrypoint = worker['entrypoint']
root = Path('/opt/template-secrets')
variable = 'RK_FIXTURE'


def configure(env):
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    profile = Path('/opt/template-profile')
    for directory in (profile, root):
        directory.mkdir(mode=0o700)
        os.chown(directory, 1101, 1101)
    env.update(HOME=str(profile), ApplicationDeployments__SecretDirectory=str(root))


def verify(api, docker, restart, data, repository, calls, env, handoff, *, digest):
    assert data.resolve() == Path('/opt/server/data')
    assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
    assert not docker('ps', '-aq') and not docker('volume', 'ls', '-q')
    assert re.fullmatch(r'127\.0\.0\.1:\d+/demo', repository)
    prefix = 'application-deployments/'
    template = 'retention-probe'
    value = secrets.token_hex(32)

    def setup():
        # Add one release to the disposable copy, without replacing any built-in entry.
        web = dict(id='web', imageReference=repository+'@'+digest, containerPort=8080, dependsOn=[],
                   volumes=[dict(name='content', containerPath='/state', readOnly=False)])
        field = dict(id=variable, type='secret', required=True,
                     bindings=[dict(service='web', environmentName=variable)],
                     labels=dict(en='Input', zh='输入', ja='入力'))
        release = dict(id=template, version='1.0.0', purpose='Test', description='Retention test',
                       webService='web', healthPath='/', services=[web], fields=[field])
        directory = data.parent/'Assets'/'ApplicationCatalog'
        assert directory.resolve(strict=True) == Path('/opt/server/Assets/ApplicationCatalog')
        with (directory/(template+'.json')).open('x') as stream:
            json.dump(dict(schemaVersion='3', release=release), stream)

    def wait(operation, expected='succeeded'):
        until = time.monotonic()+75
        while (result := api(prefix+'operations/'+operation['operationId']))['state'].lower() in ('queued', 'running'):
            assert time.monotonic() < until
            time.sleep(.2)
        assert result['state'].lower() == expected, (result['stage'], result.get('problemCode'))
        return result

    restart(offline=setup)
    request = dict(templateId=template, templateVersion='1.0.0', name='probe-template', hostPort=18089,
                   fields=[dict(id=variable, value=value)], confirmed=True)
    installed = api(prefix+'catalog/install', request, expected=202, key=uuid.uuid4().hex)
    aid = installed['application']['id']
    path = prefix+'applications/'+aid
    revision = wait(installed['operation'])['targetRevisionId']
    directory = root/'mounts'/uuid.UUID(aid).hex/uuid.UUID(revision).hex
    secret = directory/variable

    def running(expected):
        view = api(path)['application']
        assert view['currentRevisionId'] == revision
        raw = docker('inspect', '--type', 'container', view['containerId'])
        # The managing session can read the configured value. Docker must only see the file path.
        field, = view['configuration']
        assert field['isSecret'] and field['secretVersion'] == 1 and field['value'] == value
        assert value not in raw and expected not in raw
        item, = json.loads(raw)
        assert item['State']['Running'] and not item['RestartCount']
        bind, = (m for m in item['Mounts'] if m['Type'] == 'bind')
        volume, = (m for m in item['Mounts'] if m['Type'] == 'volume')
        assert volume['Destination'] == '/state'
        assert Path(bind['Source']) == directory and not bind['RW']
        assert variable+'_FILE='+bind['Destination']+'/'+variable in item['Config']['Env']
        assert secret.read_text() == expected and secret.stat().st_mode & 0o777 == 0o600
        return item['Id'], item['State']['Pid'], item['State']['StartedAt'], volume['Name'], secret.stat().st_ino

    def remove(key, expected='succeeded'):
        return wait(api(path, dict(confirmed=True, deleteVolumes=False), method='DELETE',
                        key=key, expected=202), expected)

    initial = running(value)
    volume = initial[3]
    location = Path(docker('volume', 'inspect', '--format', '{{.Mountpoint}}', volume)).resolve(strict=True)
    assert location == Path('/var/lib/rk-docker/volumes')/volume/'_data'
    marker = location/'retained'
    content = secrets.token_bytes(32)
    with marker.open('xb') as stream:
        stream.write(content)
    print('PASS pinned private template installed with read-only secret and a named volume', flush=True)

    unknown = directory/'unrelated'
    with unknown.open('xb') as stream:
        stream.write(content)
    assert remove(uuid.uuid4().hex, 'failed')['problemCode'].endswith('resource_conflict')
    assert unknown.read_bytes() == content and running(value) == initial
    unknown.unlink()
    changed = ('a' if value[0] != 'a' else 'b') + value[1:]
    secret.write_text(changed)
    assert remove(uuid.uuid4().hex, 'failed')['problemCode'].endswith('resource_conflict')
    assert running(changed) == initial
    secret.write_text(value)
    print('PASS foreign file and same-size secret drift independently blocked removal before stop', flush=True)

    key = uuid.uuid4().hex
    removed = remove(key)
    assert not directory.exists() and not docker('ps', '-aq')
    assert docker('volume', 'ls', '-q') == volume and marker.read_bytes() == content
    assert value not in (root/'secrets.json').read_text()
    restart()
    assert remove(key)['operationId'] == removed['operationId']
    retained = api(path)['application']
    assert retained['desiredState'].lower() == 'retained' and retained['currentRevisionId'] == revision
    assert not directory.exists() and not docker('ps', '-aq')
    print('PASS retained template replayed after Core restart without recreating the secret mount', flush=True)

    def reinstall(expected='succeeded'):
        return wait(api(path+'/catalog-reinstall', dict(revisionId=revision, confirmed=True),
                        expected=202, key=uuid.uuid4().hex), expected)

    def still_retained():
        assert reinstall('failed')['problemCode'].endswith('resource_conflict')
        assert not docker('ps', '-aq') and marker.read_bytes() == content
        view = api(path)['application']
        assert view['desiredState'].lower() == 'retained' and view['currentRevisionId'] == revision

    # Materialization must never write through a substituted directory or overwrite a stale file.
    directory.symlink_to(location, target_is_directory=True)
    still_retained()
    assert directory.is_symlink() and not (location/variable).exists()
    directory.unlink()
    directory.mkdir(mode=0o700)
    os.chown(directory, 1101, 1101)
    with secret.open('x') as stream:
        stream.write(changed)
    os.chown(secret, 1101, 1101)
    secret.chmod(0o600)
    identity = secret.stat()
    still_retained()
    assert secret.read_text() == changed and secret.stat().st_ino == identity.st_ino
    assert secret.stat().st_mtime_ns == identity.st_mtime_ns
    secret.unlink()
    directory.rmdir()
    print('PASS substituted directory and conflicting input blocked reinstall without changing retained data', flush=True)
    reinstall()
    restored = running(value)
    assert restored[0] != initial[0] and restored[3] == volume and marker.read_bytes() == content
    print('PASS template reinstalled with original secret, revision and named volume data', flush=True)
