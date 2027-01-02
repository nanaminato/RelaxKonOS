"""Single-service catalog retention, only inside the private nspawn Docker fixture."""
import errno
import json
import os
from pathlib import Path
import re
import runpy
import secrets
import socket
import subprocess
import time
import uuid


worker = runpy.run_path('/opt/template-worker.py')
worker_layer = worker['worker_layer']
entrypoint = worker['entrypoint'].copy()
entrypoint[-1] = '''import os, time
while os.path.exists('/state/hold-readiness'):
    time.sleep(1)
''' + entrypoint[-1]
offline_test = Path('/opt/test-catalog-handoff').is_file()
root = Path('/opt/state/server/application-deployments') if offline_test else Path('/opt/template-secrets')
variable = 'RK_FIXTURE'


def configure(env):
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    profile = Path('/opt/template-profile')
    for directory in (profile, root):
        directory.mkdir(mode=0o700)
        os.chown(directory, 1101, 1101)
    env.update(HOME=str(profile), ApplicationDeployments__HealthCheckIntervalSeconds='10')
    if offline_test:
        env.update(Storage__DatabasePath='/opt/state/server/relaxkonos.db')
    else:
        env.update(ApplicationDeployments__SecretDirectory=str(root))


def verify(api, docker, restart, data, repository, calls, env, handoff, *, digest):
    assert data.resolve() == Path('/opt/state/server' if offline_test else '/opt/server/data')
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
    install_key = uuid.uuid4().hex
    installed = api(prefix+'catalog/install', request, expected=202, key=install_key)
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

    reviewed_deletions = {}

    def remove(key, expected='succeeded'):
        if key not in reviewed_deletions:
            reviewed_deletions[key] = api(path)['application']['updatedAt']
        return wait(api(path, dict(confirmed=True, deleteVolumes=False, expectedUpdatedAt=reviewed_deletions[key]), method='DELETE',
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

    if Path('/opt/test-catalog-removal').is_file():
        # A second live instance shares both ledgers, but never this target's identity or volume.
        other_value = secrets.token_hex(32)
        other_request = dict(request, name='neighbor', hostPort=18090, fields=[dict(id=variable, value=other_value)])
        other = api(prefix+'catalog/install', other_request, expected=202, key=uuid.uuid4().hex)
        wait(other['operation'])
        neighbor = prefix+'applications/'+other['application']['id']
        other_cid = api(neighbor)['application']['containerId']
        other_pid = docker('inspect', '--format', '{{.State.Pid}}', other_cid)
        assert int(other_pid) > 0
        api(neighbor+'/catalog-removal/review', method='POST', expected=409)
        route = path+'/catalog-removal/'

        def review_removal():
            review = api(route+'review', method='POST')
            assert review['applicationId'] == aid and review['revisionId'] == revision
            assert review['name'] == request['name'] and review['revisionCount'] == 1
            assert review['secretVersionCount'] == 1 and review['preservedVolumeCount'] == 1
            assert value not in json.dumps(review) and other_value not in json.dumps(review)
            return dict(review=review, confirmedName=request['name'], confirmedApplicationId=aid)

        inventory = prefix+'catalog-removal/volumes'
        single = inventory+'/'+aid+'/content/'
        if not offline_test:
            assert api(inventory) == []
            api(single+'review', method='POST', expected=409)
        old = review_removal()
        api(route+'apply', dict(old, confirmedName='neighbor'), expected=409)
        api(route+'apply', dict(old, review=dict(old['review'], revisionCount=2)), expected=409)

        def check_access(control):
            api(route+'apply', old, expected=409 if control else 403)
        handoff(check_access)
        print('PASS active instance, altered confirmation, former controller and transferred proof refused', flush=True)

        approved = review_removal()
        detached = docker('create', '--pull=never', '--name=another-name', '--network=none',
                          '--label', 'relaxkonos.application-id='+aid, repository+'@'+digest)
        api(route+'apply', approved, expected=409)
        assert docker('rm', detached) == detached
        assert api(path)['application']['currentRevisionId'] == revision
        print('PASS stopped container under another name blocked retained instance removal', flush=True)

        if offline_test:
            receipt = verify_handoff(api, docker, restart, route, approved, aid, repository+'@'+digest)
        else:
            receipt = api(route+'apply', approved)
            assert receipt['applicationId'] == aid and receipt['planId'] == approved['review']['planId']
            assert api(route+'apply', approved) == receipt
        query = route+'receipts/'+receipt['planId']
        assert api(query) == receipt
        api(path, expected=404)
        restart()
        assert api(query) == receipt
        api(path, expected=404)
        api(prefix+'catalog/install', request, key=install_key, expected=409)
        assert api(neighbor)['application']['configuration'][0]['value'] == other_value
        assert docker('inspect', '--format', '{{.State.Pid}}', other_cid) == other_pid
        assert docker('ps', '-aq', '--no-trunc') == other_cid
        assert volume in docker('volume', 'ls', '-q').splitlines() and marker.read_bytes() == content
        ledger = json.loads((root/'secrets.json').read_text())
        assert all(e['applicationId'] != aid for e in ledger['entries'])
        catalog = json.loads((data/'application-deployments/catalog.json').read_text())
        assert not any(r['applicationId'] == aid for r in catalog['revisions'])
        assert not any(r['application']['id'] == aid for r in catalog['receipts'])
        print('PASS instance, revisions and encrypted versions retired, replay fenced after restart, neighbor and volume unchanged', flush=True)
        if offline_test:
            return

        row, = api(inventory)
        assert row['name'] == volume and row['key'] == 'content' and row['applicationId'] == aid
        assert row['instanceRemovalPlanId'] == receipt['planId'] and not row.get('lastAttempt')

        def select_volume():
            review = api(single+'review', method='POST')
            assert review['name'] == volume and review['key'] == 'content' and review['applicationId'] == aid
            assert review['instanceRemovalPlanId'] == receipt['planId'] and '/var/lib/' not in json.dumps(review)
            return dict(review=review, confirmedApplicationId=aid, confirmedVolumeName=volume)

        stale = select_volume()
        handoff(lambda active: api(single+'apply', stale, expected=409 if active else 403))
        body = select_volume()
        api(single+'apply', dict(body, confirmedVolumeName=volume+'-other'), expected=409)
        api(single+'apply', dict(body, review=dict(body['review'], instanceRemovalPlanId=uuid.uuid4().hex)), expected=409)
        for source in (volume, str(location)):
            holder = docker('create', '--pull=never', '--network=none', '-v', source+':/hold:ro', repository+'@'+digest)
            api(single+'review', method='POST', expected=409)
            api(single+'apply', body, expected=409)
            assert docker('rm', holder) == holder
            assert marker.read_bytes() == content and not api(inventory)[0].get('lastAttempt')
        print('PASS retained volume blocked before retirement, after control transfer, on proof tampering and stopped volume or bind references', flush=True)

        labels = json.loads(docker('volume', 'inspect', volume))[0]['Labels']
        names = set(docker('volume', 'ls', '-q').splitlines())
        assert volume in names and len(names) == 2
        done = api(single+'apply', body)
        assert done['outcome'].lower() == 'removed' and done['planId'] == body['review']['planId']
        assert done['applicationId'] == aid and done['key'] == 'content'
        assert not location.exists() and set(docker('volume', 'ls', '-q').splitlines()) == names-{volume}
        assert api(single+'apply', body) == done
        assert docker('volume', 'create', *(f'--label={k}={v}' for k, v in labels.items()), volume) == volume
        with marker.open('xb') as stream:
            stream.write(content)
        assert api(single+'apply', body) == done
        restart()
        assert api(single+'receipts/'+done['planId']) == api(inventory)[0]['lastAttempt'] == done
        api(single+'apply', body, expected=409)
        api(single+'review', method='POST', expected=409)
        assert marker.read_bytes() == content
        assert docker('inspect', '--format', '{{.State.Pid}}', other_cid) == other_pid
        assert api(neighbor)['application']['configuration'][0]['value'] == other_value
        print('PASS detached volume removed alone, receipt recovered after restart, cloned replacement and running neighbor preserved', flush=True)

        # Replace the other test volume *before* the first dispatch. No previous
        # volume receipt can mask failure to compare the original native identity.
        second_id = other['application']['id']
        second, = names-{volume}
        metadata, = json.loads(docker('volume', 'inspect', second))
        assert metadata['Labels']['relaxkonos.application-id'] == second_id
        second_location = Path(metadata['Mountpoint']).resolve(strict=True)
        assert second_location == Path('/var/lib/rk-docker/volumes')/second/'_data'
        wait(api(neighbor, dict(confirmed=True, deleteVolumes=False, expectedUpdatedAt=api(neighbor)['application']['updatedAt']), method='DELETE', key=uuid.uuid4().hex, expected=202))
        plan = api(neighbor+'/catalog-removal/review', method='POST')
        api(neighbor+'/catalog-removal/apply', dict(review=plan, confirmedApplicationId=second_id, confirmedName='neighbor'))
        second_route = inventory+'/'+second_id+'/content/'
        review = api(second_route+'review', method='POST')
        assert review['name'] == second
        assert docker('volume', 'rm', second) == second
        assert docker('volume', 'create', *(f'--label={k}={v}' for k, v in metadata['Labels'].items()), second) == second
        clone, = json.loads(docker('volume', 'inspect', second))
        assert clone['CreatedAt'] != metadata['CreatedAt'] and clone['Labels'] == metadata['Labels']
        with (second_location/'new-owner').open('xb') as stream:
            stream.write(content)
        api(second_route+'apply', dict(review=review, confirmedApplicationId=second_id, confirmedVolumeName=second), expected=409)
        api(second_route+'review', method='POST', expected=409)
        api(second_route+'receipts/'+review['planId'], expected=404)
        assert (second_location/'new-owner').read_bytes() == marker.read_bytes() == content
        print('PASS same-name and same-label replacement before first dispatch denied both fresh and previously approved deletion', flush=True)
        return

    def reinstall(expected='succeeded'):
        return wait(api(path+'/catalog-reinstall', dict(revisionId=revision, expectedUpdatedAt=api(path)['application']['updatedAt'], confirmed=True),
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

    remove(uuid.uuid4().hex)
    assert not directory.exists() and not docker('ps', '-aq')
    # Keep the next HTTP worker alive but not ready until the fixture ends.
    (location/'hold-readiness').touch(exist_ok=False)

    def awaiting_health(query):
        until = time.monotonic()+50
        while (receipt := api(query))['stage'].lower() != 'healthchecking':
            assert receipt['state'].lower() in ('queued', 'running') and time.monotonic() < until
            time.sleep(.2)
        assert receipt['cancellable']
        time.sleep(2)  # Between readiness probes, while the worker is waiting on the volume marker.
        return receipt

    def cancel(operation, query, deny_engine):
        endpoint = Path('/run/docker.sock')
        assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
        assert endpoint.is_socket() and not endpoint.is_symlink() and endpoint.stat().st_mode & 0o777 == 0o660
        assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
        try:
            if deny_engine:
                # Only the test system's root may reach its disposable engine during compensation.
                endpoint.chmod(0o600)
            api(query+'/cancel', method='POST', key=uuid.uuid4().hex)
            terminal = wait(operation, 'interrupted' if deny_engine else 'cancelled')
        finally:
            if deny_engine:
                endpoint.chmod(0o660)
        return terminal

    def cancel_reinstall(deny_engine):
        body = dict(revisionId=revision, expectedUpdatedAt=api(path)['application']['updatedAt'], confirmed=True)
        operation = api(path+'/catalog-reinstall', body, expected=202, key=uuid.uuid4().hex)
        query = prefix+'operations/'+operation['operationId']
        awaiting_health(query)
        cid, = docker('ps', '-q', '--no-trunc').splitlines()
        assert secret.read_text() == value
        inode = secret.stat().st_ino
        terminal = cancel(operation, query, deny_engine)
        assert marker.read_bytes() == content
        if not deny_engine:
            assert not docker('ps', '-aq') and not directory.exists()
            assert api(path)['application']['desiredState'].lower() == 'retained'
            print('PASS cancellation removed the candidate and its mount while retaining revision data', flush=True)
            return
        assert terminal['recoveryProblemCode'] == 'application-deployment.retained_outcome_unknown'
        assert docker('ps', '-q', '--no-trunc') == cid
        assert secret.stat().st_ino == inode and secret.read_text() == value
        restart()
        persisted = api(query)
        assert persisted['state'].lower() == 'interrupted'
        assert persisted['recoveryProblemCode'] == terminal['recoveryProblemCode']
        api(path+'/catalog-reinstall', body, expected=409, key=uuid.uuid4().hex,
            expected_problem='application-deployment.resource_conflict')
        assert docker('ps', '-q', '--no-trunc') == cid and marker.read_bytes() == content
        assert secret.stat().st_ino == inode and secret.read_text() == value
        print('PASS denied candidate cleanup preserved the worker and secret, restart kept the interrupted receipt and write fence', flush=True)

    cancel_reinstall(False)
    cancel_reinstall(True)

    # Test normal image deployments separately. Keep the interrupted template untouched.
    port = 18087
    config = secrets.token_hex(32)
    app = api(prefix+'applications', dict(name='recovery-http', sourceKind='image', hostPort=port,
              volumes=[dict(name='state', containerPath='/state', readOnly=False)],
              configuration=[dict(name=variable, value=config, isSecret=True)]), key=uuid.uuid4().hex)
    route = prefix+'applications/'+app['id']

    def deploy():
        body = dict(confirmed=True, source=dict(imageReference=repository+':stable'),
                    expectedUpdatedAt=api(route)['application']['updatedAt'])
        return api(route+'/deploy', body, expected=202, key=uuid.uuid4().hex)

    first = wait(deploy())['targetRevisionId']
    second = wait(deploy())['targetRevisionId']
    assert first != second
    original = api(route)['application']['containerId']
    item, = json.loads(docker('inspect', '--type', 'container', original))
    state, = (m for m in item['Mounts'] if m['Type'] == 'volume')
    volume_root = Path(state['Source']).resolve(strict=True)
    assert volume_root == Path('/var/lib/rk-docker/volumes')/state['Name']/'_data'
    inputs = root/'mounts'/uuid.UUID(app['id']).hex
    original_input = inputs/uuid.UUID(second).hex/variable
    identity = original_input.stat().st_ino
    hold = volume_root/'hold-readiness'
    assert original_input.read_text() == config

    def rollback(expected=202):
        return api(route+'/rollback', dict(revisionId=first, expectedUpdatedAt=api(route)['application']['updatedAt'], confirmed=True), expected=expected,
                   key=uuid.uuid4().hex, expected_problem='application-deployment.resource_conflict' if expected == 409 else None)

    def running_id():
        return docker('ps', '-q', '--no-trunc', '--filter', 'volume='+state['Name'])

    def recovered(query):
        receipt = api(query)
        assert receipt['state'].lower() == 'interrupted'
        assert receipt['recoveryProblemCode'] == 'application-deployment.previous_instance_restored'
        assert running_id() == original and original_input.stat().st_ino == identity
        assert original_input.read_text() == config and api(route)['application']['currentRevisionId'] == second

    for action in (deploy, rollback):
        hold.touch(exist_ok=False)
        operation = action()
        query = prefix+'operations/'+operation['operationId']
        ready = awaiting_health(query)
        candidate = running_id()
        assert len(candidate) == 64 and candidate != original
        pending = inputs/uuid.UUID(ready['targetRevisionId']).hex
        assert (pending/variable).read_text() == config and original_input.read_text() == config
        terminal = cancel(operation, query, True)
        assert terminal['recoveryProblemCode'] == 'application-deployment.candidate_unverified'
        assert running_id() == candidate and (pending/variable).read_text() == config
        rollback(409)
        hold.unlink()
        if action is rollback:
            # The verified worker is stopped. Occupy its port after stopping only this candidate.
            assert docker('stop', '-t', '1', candidate) == candidate
            with socket.socket() as block:
                # Allow TIME_WAIT from the prior HTTP checks, never share an active listener.
                block.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
                until = time.monotonic()+12
                while True:
                    try:
                        block.bind(('127.0.0.1', port))
                        break
                    except OSError as error:
                        if error.errno != errno.EADDRINUSE or time.monotonic() >= until:
                            raise
                        time.sleep(.2)
                block.listen()
                restart()
                assert not running_id() and not pending.exists()
                assert api(query)['recoveryProblemCode'] == 'application-deployment.candidate_unverified'
                rollback(409)
                assert original_input.read_text() == config
            print('PASS blocked port kept original worker fenced after candidate removal', flush=True)
        restart()
        recovered(query)
        assert not pending.exists()
        print('PASS cancelled '+action.__name__+' reconciled only its candidate and restarted the original worker', flush=True)
    assert marker.read_bytes() == content and secret.read_text() == value


def verify_handoff(api, docker, restart, route, immediate, aid, image, check_detached=None):
    assert offline_test and root.parent == Path('/opt/state/server')
    authorize = route+'uninstall/authorize'
    revoke = 'application-deployments/catalog-removal/uninstall/revoke'
    api(authorize, immediate, expected=409)

    def grant():
        body = dict(immediate, review=api(route+'uninstall/review', method='POST'))
        api(route+'apply', body, expected=409)
        result = api(authorize, body)
        assert result['applicationId'] == aid and result['planId'] == body['review']['planId']
        code = result['authorizationId']
        assert re.fullmatch('dpl-'+uuid.UUID(aid).hex+'-[0-9a-f]{64}', code)
        return code, result['planId']

    server = Path('/opt/server/RelaxKonOS.Server')
    settings = dict(user=1101, group=1101, extra_groups=[os.stat('/run/docker.sock').st_gid],
                    cwd='/', env={'PATH': '/usr/bin:/bin'}, capture_output=True, text=True)

    def check(code, allowed, retention='retain'):
        result = subprocess.run([server, 'check-business-uninstall', root.parent, code, retention, 'linuxSystem'], timeout=20, **settings)
        assert result.returncode == (0 if allowed else 66)
        assert result.stdout.strip() == ('business-check-ok' if allowed else 'business-check-blocked')

    prior, _ = grant()
    check(prior, True)
    api(revoke, dict(authorizationId=prior), expected=204)
    check(prior, False)
    code, plan = grant()
    check(code, False, 'delete')
    check(code, True)
    restart(stop_only=True)
    restart()
    check(code, False)
    print('PASS uninstall proofs isolated from online apply, revocation, purge refusal and crash restart invalidation', flush=True)

    code, plan = grant()
    restart(stop_only=True, graceful=True)
    check(code, True)
    drift = docker('create', '--name=worker-renamed', '--network=none', '--pull=never',
                   '--label', 'relaxkonos.application-id='+aid, image)
    check(code, False)
    assert docker('rm', drift) == drift
    if check_detached:
        check_detached(lambda expected: check(code, expected))
    ledger = root/'operations.json'
    original = ledger.read_bytes()
    ledger.write_bytes(original+b' ')
    check(code, False)
    ledger.write_bytes(original)
    check(code, True)
    print('PASS stopped Core rejected a renamed labeled container and mutation of the operation ledger', flush=True)

    target = 'application-deployments.instances.'+uuid.UUID(aid).hex
    revision = secrets.token_hex(32)
    # Exercise the production coordinator. The fixture deliberately refuses program
    # removal so we can restart this exact package and verify its committed receipt.
    result = subprocess.run([server, 'coordinate-system-uninstall', revision, 'retain', 'absent',
                             '/opt/server', '/opt/state', 'none', code], timeout=45, **settings,
                            input=f'freeze ok\nrevision {revision}\nindependence ok\n{target} ok\nprograms denied\n')
    lines = result.stdout.splitlines()
    assert result.returncode == 66 and len(lines) == 7, (result.returncode, len(lines))
    assert lines[0].startswith('plan ') and json.loads(lines[0][5:])['businessTargets'] == [target]
    assert lines[1:6] == ['freeze', 'revision', 'independence', target, 'programs']
    assert lines[6].startswith('receipt ') and code not in result.stdout
    receipt = json.loads(lines[6][8:])
    assert not receipt['succeeded'] and [r['targetId'] for r in receipt['failed']] == ['platform.binaries']
    assert [(r['targetId'], r['status']) for r in receipt['completed']
            if r['stage'] == 'ProcessExplicitBusinessData'] == [(target, 'Completed')]
    check(code, False)
    restart()
    receipt = api(route+'receipts/'+plan)
    assert receipt['applicationId'] == aid and receipt['planId'] == plan
    print('PASS sealed stage six committed once before deliberate program refusal, receipt recovered after restart', flush=True)
    return receipt
