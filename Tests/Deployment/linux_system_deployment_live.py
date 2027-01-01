"""LinuxSystem uninstall test. Run only inside linux_system_guardian_boot.sh."""
from contextlib import contextmanager
import gzip
import hashlib
import http.client
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import re
import runpy
import secrets
import ssl
import shutil
import sqlite3
import subprocess
import sys
from threading import Thread
import time
import uuid


template = 'installed-retention-probe'
variable = 'RK_FIXTURE'
managed = Path('/opt/test-deployment-managed').is_file()
batch = Path('/opt/test-deployment-batch').is_file()
prefix = 'application-deployments/'


def docker(*args):
    return subprocess.check_output(['docker', *args], text=True, timeout=20).strip()


def release():
    """Private registry and digest-pinned service images for the installed Core."""
    worker = runpy.run_path('/opt/managed-worker.py' if managed else '/opt/template-worker.py')
    return isolated_release(worker, managed)


@contextmanager
def isolated_release(worker, managed):
    raw = worker['worker_layer']()
    layer = gzip.compress(raw, mtime=0)

    def digest(blob):
        return 'sha256:' + hashlib.sha256(blob).hexdigest()

    def descriptor(blob, kind):
        return dict(mediaType=kind, digest=digest(blob), size=len(blob))

    config = json.dumps(dict(architecture='amd64', os='linux', config=dict(Entrypoint=worker['entrypoint']),
                             rootfs=dict(type='layers', diff_ids=[digest(raw)]),
                             history=[dict(created_by='rk-fixture')])).encode()
    media = 'application/vnd.docker.distribution.manifest.v2+json'
    manifest = json.dumps(dict(schemaVersion=2, mediaType=media,
        config=descriptor(config, 'application/vnd.docker.container.image.v1+json'),
        layers=[descriptor(layer, 'application/vnd.docker.image.rootfs.diff.tar.gzip')])).encode()
    resources = {'/v2/': (b'{}', 'application/json'),
                 '/v2/demo/manifests/'+digest(manifest): (manifest, media),
                 **{'/v2/demo/blobs/'+digest(b): (b, 'application/octet-stream') for b in (config, layer)}}

    class Registry(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_GET(self):
            item = resources.get(self.path.split('?', 1)[0])
            if item is None:
                self.send_error(404)
                return
            body, kind = item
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
        try:
            image = f'127.0.0.1:{registry.server_port}/demo@'+digest(manifest)
            web = dict(id='web', imageReference=image, containerPort=8080, dependsOn=[],
                       volumes=[dict(name='content', containerPath='/state', readOnly=False)])
            field = dict(id=variable, type='secret', required=True,
                         bindings=[dict(service='web', environmentName=variable)],
                         labels=dict(en='Input', zh='输入', ja='入力'))
            services = [web]
            if managed:
                services.append(dict(id='db', imageReference=image, containerPort=5432, dependsOn=[], volumes=web['volumes']))
                web.update(dependsOn=['db'], volumes=[])
                field['bindings'] = [dict(service='web', environmentName='WEB_KEY'), dict(service='db', environmentName='DB_KEY')]
            yield dict(schemaVersion='3', release=dict(id=template, version='1.0.0', purpose='Test',
                       description='Retention test', webService='web', healthPath='/', services=services, fields=[field]))
        finally:
            registry.shutdown()


def exercise(api, params):
    def wait(operation):
        end = time.monotonic()+60
        while (op := api(prefix+'operations/'+operation['operationId']))['state'].lower() in ('queued', 'running'):
            assert time.monotonic() < end
            time.sleep(.25)
        assert op['state'].lower() == 'succeeded', (op['stage'], op.get('problemCode'))

    if not params:
        request = dict(templateId=template, templateVersion='1.0.0', name='probe-template', hostPort=18089,
                       fields=[dict(id=variable, value=secrets.token_hex(32))], confirmed=True)
        installed = api(prefix+'catalog/install', request, expected=202)
        wait(installed['operation'])
        aid = installed['application']['id']
        path = prefix+'applications/'+aid
        cid = api(path)['application']['containerId']
        details, = json.loads(docker('inspect', '--type', 'container', cid))
        if managed:
            assert details['Config']['Labels']['com.docker.compose.service'] == 'web'
            db, = docker('ps', '--no-trunc', '-q', '--filter', 'label=relaxkonos.application-id='+aid,
                         '--filter', 'label=com.docker.compose.service=db').splitlines()
            details, = json.loads(docker('inspect', '--type', 'container', db))
            assert not details['HostConfig']['PortBindings']
            value = secrets.token_hex(32)
            with_payload = http.client.HTTPConnection('127.0.0.1', 18089, timeout=5)
            try:
                with_payload.request('GET', '/write/'+value)
                reply = with_payload.getresponse()
                assert reply.status == 200 and reply.read().decode() == value
            finally:
                with_payload.close()
        volume, = [v['Name'] for v in details['Mounts'] if v['Type'] == 'volume' and v['Destination'] == '/state']
        wait(api(path, dict(confirmed=True, deleteVolumes=False, expectedUpdatedAt=api(path)['application']['updatedAt']), method='DELETE', expected=202))
        assert not docker('ps', '-aq')
        if managed:
            assert volume == 'relaxkonos-ca-'+uuid.UUID(aid).hex+'_content'
            return dict(aid=aid, volume=volume, value=value)
        return dict(aid=aid, volume=volume)

    aid = params['aid']
    path = prefix+'applications/'+aid
    route = path+'/catalog-removal/'
    if 'volume_plan' in params:
        volumes = prefix+'catalog-removal/volumes'
        row, = api(volumes)
        assert row['applicationId'] == aid and row['instanceRemovalPlanId'] == params['plan']
        receipt = api(volumes+'/'+aid+'/content/receipts/'+params['volume_plan'])
        assert row['lastAttempt'] == receipt and receipt['outcome'].lower() == 'removed'
        assert receipt['planId'] == params['volume_plan'] and receipt['key'] == 'content'
        return dict(verified=True)
    # Earlier business stages commit independently. Check them even while
    # the template cannot expose its own receipt or volume inventory.
    if batch and ('pending' in params or 'plan' in params):
        for kind in ('bookmarks', 'history'):
            browser = 'browser/'+kind
            plan = params['browser_plans'][kind]
            assert api(browser) == []
            assert api(browser+'/removal/receipts/'+plan) == dict(
                planId=plan, dataId='browser.'+kind, removed=1)
    if 'pending' in params:
        api(route+'receipts/'+params['pending'], expected=503)
        api(prefix+'catalog-removal/volumes', expected=503)
        return dict(blocked=True)
    if 'plan' in params:
        api(path, expected=404)
        receipt = api(route+'receipts/'+params['plan'])
        assert receipt['applicationId'] == aid and receipt['planId'] == params['plan']
        if 'retained_volume' in params:
            row, = api(prefix+'catalog-removal/volumes')
            assert row['applicationId'] == aid and row['instanceRemovalPlanId'] == receipt['planId']
            assert row['key'] == 'content' and row['name'] == params['retained_volume']
            assert row['retiredAt'] == receipt['committedAt'] and row.get('lastAttempt') is None
            return dict(receipt=receipt, volume=row)
        return dict(recovered=True)

    assert api(path)['application']['desiredState'].lower() == 'retained'
    review = api(route+'uninstall/review', method='POST')
    assert review['applicationId'] == aid and review['secretVersionCount'] == 1 and review['preservedVolumeCount'] == 1
    confirmation = dict(review=review, confirmedApplicationId=aid, confirmedName='probe-template')
    if params.get('mounted'):
        api(route+'uninstall/authorize', confirmation, expected=409)
        return dict(refused=True)
    result = api(route+'uninstall/authorize', confirmation)
    assert result['planId'] == review['planId'] and result['applicationId'] == aid
    handoff = dict(code=result['authorizationId'], plan=result['planId'])
    if batch:
        for kind, tag in [('bookmarks', 'bkm'), ('history', 'hst')]:
            browser = 'browser/'+kind
            assert api(browser) == []
            api(browser, dict(title=kind, url='https://'+kind+'.example.test/'), expected=201)
            selection = api(browser+'/uninstall/review', method='POST')
            approved = api(browser+'/uninstall/authorize', dict(review=selection, confirmedDataId='browser.'+kind))
            assert approved['count'] == 1 and selection['planId'] == approved['planId']
            assert re.fullmatch(tag+'-[a-f0-9]{64}', approved['authorizationId'])
            handoff[kind] = approved
    return handoff


def verify(program, data, identity, pid, remove, install, receive_approval, confirm_client_closed, bootstrap, tablet_pin):
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
    assert not docker('ps', '-aq') and not docker('volume', 'ls', '-q')
    password = secrets.token_urlsafe(32)
    subprocess.run(['chpasswd'], input='rktest:'+password+'\n', text=True, check=True, timeout=15)

    def session(**params):
        current = Path(f'/proc/{pid("server")}/exe').resolve(strict=True)
        assert (program/'current/server/RelaxKonOS.Server').samefile(current)
        assert json.loads((data/'install-state.json').read_bytes())['dockerAccess'] is True
        reader, writer = os.pipe()
        with os.fdopen(reader) as response:
            with os.fdopen(writer, 'w'):
                subprocess.run([sys.executable, '/opt/recovery-roles.py', current.parent.parent.name,
                                'rktest', '--deployment-uninstall'], input=json.dumps(dict(params, password=password)),
                               env=dict(os.environ, RK_PRIVATE_DEPLOYMENT_FD=str(writer)), pass_fds=[writer],
                               check=True, text=True, timeout=140)
            return json.load(response)

    def restart():
        subprocess.run(['systemctl', 'daemon-reload'], check=True, timeout=15)
        subprocess.run(['systemctl', 'restart', 'relaxkonos-server'], check=True, timeout=40)
        tls = ssl.create_default_context(cadata=bootstrap()) if bootstrap else None
        for _ in range(200):
            client = (http.client.HTTPSConnection('127.0.0.1', 5000, timeout=2, context=tls) if tls
                      else http.client.HTTPConnection('127.0.0.1', 5000, timeout=2))
            try:
                client.request('GET', '/healthz')
                if client.getresponse().status == 200:
                    return
            except OSError:
                pass
            finally:
                client.close()
            time.sleep(.15)
        raise AssertionError('Core startup timeout')

    # Expose the fixture only in the test service's mount namespace. Restore the
    # unmodified installed service and catalog before reviewing the uninstall.
    original = (program/'current/server/Assets/ApplicationCatalog').resolve(strict=True)
    catalog = Path('/opt/fixture-catalog')
    shutil.copytree(original, catalog)
    drop = Path('/run/systemd/system/relaxkonos-server.service.d')
    drop.mkdir(parents=True, exist_ok=True)
    custom = Path('/opt/test-deployment-custom').is_file()
    default = data/'server/application-deployments'
    root = data/'server/custom/retained-apps' if custom else default
    separate = Path('/opt/test-deployment-split').is_file()
    inputs = data/'server/retained-inputs' if separate else root
    mounted = Path('/opt/test-deployment-mounted-uninstall').is_file()
    settle_failure = Path('/opt/test-deployment-settle-failure').is_file()
    write_failure = settle_failure or Path('/opt/test-deployment-write-failure').is_file()
    if settle_failure:
        assert managed and custom
    if mounted:
        assert separate and not custom and not batch and not managed and not write_failure
    if write_failure:
        assert separate and custom == managed and (not batch or managed)
    if separate:
        owner = Path(f'/proc/{pid("server")}').stat()
        assert owner.st_uid > 0
        inputs.mkdir(mode=0o700)
        os.chown(inputs, owner.st_uid, owner.st_gid)
        inputs.chmod(0o700)
        if mounted:
            # A registered directory must still be on the Server storage mount.
            assert inputs.resolve(strict=True) == inputs and not os.path.ismount(inputs)
            subprocess.run(['mount', '-t', 'tmpfs', '-o',
                            f'size=4m,mode=0700,uid={owner.st_uid},gid={owner.st_gid},nosuid,nodev,noexec',
                            'rk-retirement', inputs], check=True, timeout=10)
            assert os.path.ismount(inputs)
    storage = drop/'storage.conf'

    def configure_storage():
        with storage.open('x') as stream:
            stream.write('[Service]\n')
            if custom:
                stream.write('Environment=ApplicationDeployments__RootDirectory=data/custom/retained-apps\n')
            if separate:
                stream.write(f'Environment=ApplicationDeployments__SecretDirectory={inputs}\n')

    def detach_storage():
        storage.unlink()
        subprocess.run(['systemctl', 'daemon-reload'], check=True, timeout=15)

    if custom or separate:
        configure_storage()
    override = drop/'fixture.conf'
    with release() as test_release:
        with (catalog/(template+'.json')).open('x') as stream:
            json.dump(test_release, stream)
        with override.open('x') as stream:
            stream.write(f'[Service]\nBindReadOnlyPaths={catalog}:{original}\n')
            if managed:
                stream.write('Environment=ApplicationDeployments__EnableManagedComposePreview=true\n')
        restart()
        result = session()
    override.unlink()
    restart()
    if custom or separate:
        # The running Core keeps its configured root. Require the installer to
        # verify the original unit, with no drop-in or dependency on its config.
        detach_storage()
    aid, volume = result['aid'], result['volume']
    assert docker('volume', 'ls', '-q') == volume
    location = Path(docker('volume', 'inspect', '--format', '{{.Mountpoint}}', volume)).resolve(strict=True)
    assert location == Path('/var/lib/rk-docker/volumes')/volume/'_data'
    marker = location/'retained'
    content = secrets.token_bytes(32)
    with marker.open('xb') as stream:
        stream.write(content)
    def verify_database():
        assert not docker('ps', '-aq') and docker('volume', 'ls', '-q') == volume
        assert marker.read_bytes() == content
        database = location/'marker.db'
        assert database.is_file() and not database.is_symlink()
        connection = sqlite3.connect(database.as_uri()+'?mode=ro&immutable=1', uri=True)
        try:
            assert connection.execute('SELECT marker FROM state WHERE id=1').fetchone() == (result['value'],)
        finally:
            connection.close()

    if managed:
        verify_database()
        print('PASS installed managed services retained the unpublished database and HTTP marker after the preview was disabled', flush=True)
    else:
        print('PASS installed service retained a real single-service template and named volume', flush=True)

    def login():
        # The volume review happens after reinstall, so resolve the current certificate here.
        return password + ' ' + (tablet_pin() + ' ' if bootstrap else '') + aid

    flag = Path('/opt/test-deployment-client')
    volume_test = Path('/opt/test-deployment-volume').is_file()
    if mounted:
        before = pid('server')
        records = [root/'catalog.json', root/'operations.json', inputs/'secrets.json']
        snapshot = [p.read_bytes() for p in records]
        assert session(aid=aid, mounted=True) == {'refused': True}
        assert before and pid('server') == before and marker.read_bytes() == content
        assert [p.read_bytes() for p in records] == snapshot and docker('volume', 'ls', '-q') == volume
        print('PASS LinuxSystem mounted deployment refused authorization with HTTP 409 before stop', flush=True)
        return
    if flag.is_file() and not volume_test:
        plan, code = receive_approval(flag.read_text(), login(), 140)
        assert re.fullmatch('uplan-[a-f0-9]{32}', plan)
    else:
        grant = session(aid=aid)
        code, plan = grant['code'], grant['plan']
    assert re.fullmatch('dpl-'+uuid.UUID(aid).hex+'-[0-9a-f]{64}', code)
    approvals = ['--deployment-authorization', code]
    browser_plans = {}
    if batch:
        assert managed and separate and custom and not flag.is_file()
        # Supply them in reverse order. The receipt must still follow coordinator order.
        for kind, option in [('history', '--history-authorization'), ('bookmarks', '--bookmark-authorization')]:
            approvals.extend([option, grant[kind]['authorizationId']])
            browser_plans[kind] = grant[kind]['planId']
        assert len({plan, *browser_plans.values()}) == 3
    before = pid('server')
    for extra in (['--remove-data'], ['--deployment-authorization', code], ['--deployment-authorization', code.upper()]):
        remove('--deployment-authorization', code, *extra, expect=64)
        assert pid('server') == before
    print('PASS production bootstrap rejected purge and duplicate deployment approvals before stop', flush=True)
    def blocked():
        denied = remove(*approvals, expect=66)
        assert 'Business approval or purge blocked.' in denied.splitlines()
        assert pid('server') == before

    if separate:
        secret_file = inputs/'secrets.json'
        assert not (root/'secrets.json').exists() and not secret_file.is_symlink()
        encrypted = secret_file.read_bytes()
        assert len(json.loads(encrypted)['entries']) == 1
        definition = (root/'catalog.json').read_bytes()
        registration = inputs.relative_to(data).as_posix()
        db = sqlite3.connect((data/'server/relaxkonos.db').as_uri()+'?mode=rw', uri=True)
        try:
            with db:
                assert db.execute('DELETE FROM application_deployment_roots WHERE relative_path=?',
                                  (registration,)).rowcount == 1
            blocked()
            with db:
                db.execute('INSERT INTO application_deployment_roots(relative_path) VALUES (?)', (registration,))
        finally:
            db.close()
        inputs.chmod(0o750)
        blocked()
        inputs.chmod(0o700)
        saved = inputs/'original'
        secret_file.rename(saved)
        with secret_file.open('xb') as stream:
            os.fchmod(stream.fileno(), saved.stat().st_mode & 0o777)
            os.fchown(stream.fileno(), saved.stat().st_uid, saved.stat().st_gid)
            stream.write(encrypted)
        blocked()
        assert secret_file.read_bytes() == saved.read_bytes() == encrypted
        saved.replace(secret_file)
        assert (root/'catalog.json').read_bytes() == definition
        print('PASS separate secret registration loss, directory mode change and identical ciphertext replacement blocked before stop', flush=True)
    if custom:
        # Give the default location exactly the same ledgers. Only the registered
        # service root can receive a removal, even when the registration disappears.
        assert root.is_dir() and not root.is_symlink() and not default.is_symlink()
        default.mkdir(exist_ok=True)
        copies = {}
        for name in ('catalog.json', 'secrets.json', 'operations.json'):
            copies[name] = ((inputs if name == 'secrets.json' else root)/name).read_bytes()
            with (default/name).open('xb') as stream:
                stream.write(copies[name])
        db = sqlite3.connect((data/'server/relaxkonos.db').as_uri()+'?mode=rw', uri=True)
        try:
            registration = root.relative_to(data).as_posix()
            with db:
                assert db.execute('DELETE FROM application_deployment_roots WHERE relative_path=?',
                                  (registration,)).rowcount == 1
            blocked()
            assert all(((inputs if k == 'secrets.json' else root)/k).read_bytes() == v == (default/k).read_bytes()
                       for k, v in copies.items())
            with db:
                db.execute('INSERT INTO application_deployment_roots(relative_path) VALUES (?)', (registration,))
        finally:
            db.close()
        print('PASS missing registration blocked before stop and left both identical catalogs untouched', flush=True)
    if write_failure:
        operations = root/'operations.json'
        initial = operations.read_bytes()
        original = operations.stat()
        units = ['relaxkonos-'+name for name in (
            'privileged-helper.service', 'guardian.service', 'proxy-expiry.service',
            'docker-watch.service', 'guardian-watch.service', 'tunnel-watch.service', 'certificate-renewal.timer',
            'postgresql-backup.timer', 'subscription-refresh.timer')]
        active = [unit for unit in units if subprocess.run(
            ['systemctl', 'is-active', '--quiet', unit]).returncode == 0]

        # Deny only the next publication. Both files live under separate
        # disposable directories and the installer runs with normal privileges.
        observed, restricted = (inputs, root) if settle_failure else (root, inputs)
        staging = rb'secrets' if settle_failure else rb'catalog'
        import ctypes
        import select
        import struct
        import threading
        libc = ctypes.CDLL(None, use_errno=True)
        watch = libc.inotify_init1(os.O_CLOEXEC | os.O_NONBLOCK)
        assert watch >= 0 and not os.path.ismount(restricted)
        stop = threading.Event()
        changed = threading.Event()

        def deny_write():
            while not stop.is_set():
                if not select.select([watch], [], [], .1)[0]:
                    continue
                events = os.read(watch, 65536)
                offset = 0
                while offset < len(events):
                    _, mask, _, length = struct.unpack_from('iIII', events, offset)
                    offset += 16
                    name = events[offset:offset+length].rstrip(b'\0')
                    offset += length
                    if mask & 0x100 and re.fullmatch(staging + rb'\.json\.[a-f0-9]{32}\.tmp', name):
                        os.fchmod(directory, 0o500)
                        changed.set()
                        return

        directory = os.open(restricted, os.O_DIRECTORY | os.O_NOFOLLOW | os.O_RDONLY)
        try:
            assert os.fstat(directory).st_uid == owner.st_uid and owner.st_uid != 0
            mode = os.fstat(directory).st_mode & 0o7777
            assert mode & 0o200
            assert libc.inotify_add_watch(watch, os.fsencode(observed), 0x100) >= 0  # IN_CREATE
            watcher = Thread(target=deny_write)
            watcher.start()
            try:
                denied = remove(*approvals, expect=66)
            finally:
                stop.set()
                watcher.join()
            assert changed.is_set() and os.fstat(directory).st_mode & 0o777 == 0o500
        finally:
            if changed.is_set():
                os.fchmod(directory, mode)
            os.close(directory)
            os.close(watch)
        receipt, = [json.loads(line.removeprefix('uninstall-execution ')) for line in denied.splitlines()
                    if line.startswith('uninstall-execution ')]
        failure, = receipt['failed']
        assert not receipt['succeeded'] and failure['stage'] == 'ProcessExplicitBusinessData'
        assert failure['targetId'] == 'application-deployments.instances.'+uuid.UUID(aid).hex
        assert failure['errorCode'] == 'uninstall.system_deployment_removal_uncertain'
        assert receipt['notExecuted'][-1]['stage'] == 'RemovePrograms' and not pid('server') and program.is_dir()
        if batch:
            assert [row['targetId'] for row in receipt['completed'][3:]] == ['browser.bookmarks', 'browser.history']
            assert all(row['status'] == 'Completed' and row['stage'] == 'ProcessExplicitBusinessData'
                       for row in receipt['completed'][3:])
            assert [row['targetId'] for row in receipt['notExecuted']] == ['executor.guardian', 'platform.binaries']
            assert all(code not in denied for code in approvals[1::2])
            print('PASS bookmark and history commits preceded interrupted template, program removal withheld', flush=True)
        decision = (root/'catalog.json').read_bytes()
        record = json.loads(decision)
        assert record['secretPublication'] and record['removals'][0]['receipt']['planId'] == plan
        assert operations.read_bytes() == initial
        pending = secret_file.read_bytes()
        published = secret_file.stat()
        if settle_failure:
            assert pending != encrypted and not json.loads(pending)['entries']
            print('PASS catalog write failed after ciphertext replacement with decision pending, program retained', flush=True)
        else:
            assert pending == encrypted
            print('PASS restricted secret write interrupted stage six after decision, before program removal', flush=True)

        def verify_pending_file():
            assert secret_file.read_bytes() == pending and os.path.samestat(published, secret_file.stat())
            assert secret_file.stat().st_mtime_ns == published.st_mtime_ns

        saved = root/'operations.original'
        assert not saved.exists() and not operations.is_symlink()
        operations.rename(saved)
        with operations.open('xb') as output:
            os.fchown(output.fileno(), original.st_uid, original.st_gid)
            os.fchmod(output.fileno(), original.st_mode & 0o777)
            output.write(initial)
        assert not operations.samefile(saved) and operations.read_bytes() == initial
        configure_storage()
        subprocess.run(['systemctl', 'daemon-reload'], check=True, timeout=15)
        subprocess.run(['systemctl', 'start', *active], check=True, timeout=50)
        restart()
        assert session(aid=aid, pending=plan, browser_plans=browser_plans) == {'blocked': True}
        if batch:
            print('PASS both original browser receipts available with empty collections while template recovery blocked', flush=True)
        subprocess.run(['systemctl', 'stop', 'relaxkonos-server'], check=True, timeout=40)
        assert (root/'catalog.json').read_bytes() == decision
        verify_pending_file()
        assert operations.read_bytes() == saved.read_bytes() == initial and os.path.samestat(original, saved.stat())
        saved.replace(operations)
        if managed:
            verify_database()
            assert all((default/k).read_bytes() == v for k, v in copies.items())
        print('PASS replacement operation ledger withheld receipt and volume list with HTTP 503 and preserved pending file', flush=True)
        restart()
        if managed:
            recovered = session(aid=aid, plan=plan, retained_volume=volume, browser_plans=browser_plans)
            verify_database()
            print('PASS recovered database marker, volume ownership and retirement receipt without a volume deletion attempt', flush=True)
        else:
            assert session(aid=aid, plan=plan) == {'recovered': True}
        assert operations.read_bytes() == initial and os.path.samestat(original, operations.stat())
        assert not json.loads((root/'catalog.json').read_bytes()).get('secretPublication')
        assert not json.loads(secret_file.read_bytes())['entries']
        if settle_failure:
            verify_pending_file()
        detach_storage()
        restored_pid = pid('server')
        assert restored_pid
        for index in range(0, len(approvals), 2):
            remove(*approvals[index:index+2], expect=66)
            assert pid('server') == restored_pid
        assert marker.read_bytes() == content and docker('volume', 'ls', '-q') == volume
        print('PASS original operation ledger restored same receipt and protected the named volume, replay refused', flush=True)
        remove()
    else:
        remove(*approvals)
    assert not program.exists() and data.is_dir() and marker.read_bytes() == content
    current = json.loads((root/'catalog.json').read_bytes())
    assert not current['applications'] and not current['revisions'] and not current['receipts']
    assert not json.loads((inputs/'secrets.json').read_bytes())['entries']
    if separate:
        assert not (root/'secrets.json').exists() and (inputs/'secrets.json').stat().st_mode & 0o777 == 0o600
        print('PASS stage six retired selected ciphertext in the registered separate secret store', flush=True)
    assert (root/'operations.json').is_file()
    if flag.is_file() and not volume_test:
        confirm_client_closed()
    if custom:
        assert all((default/k).read_bytes() == v for k, v in copies.items())
        # Never boot a second copy of the fixture during reinstall.
        for name in copies:
            (default/name).unlink()
        print('PASS custom deployment root retired only the selected instance and preserved default ledgers', flush=True)
    assert install(tls=bool(bootstrap)) == identity
    if custom or separate:
        configure_storage()
        restart()
        detach_storage()
    if managed and write_failure:
        assert session(aid=aid, plan=plan, retained_volume=volume, browser_plans=browser_plans) == recovered
        assert operations.read_bytes() == initial and os.path.samestat(original, operations.stat())
        if settle_failure:
            verify_pending_file()
            print('PASS settled ciphertext bytes, inode and mtime unchanged through recovery and reinstall', flush=True)
        print('PASS identical managed receipt and volume record after reinstall, original operation inode and bytes intact', flush=True)
    else:
        assert session(aid=aid, plan=plan, browser_plans=browser_plans) == {'recovered': True}
    if batch:
        print('PASS combined stage six order and three scoped receipts for bookmarks, history and retained deployment after reinstall', flush=True)
    if separate:
        assert not (root/'secrets.json').exists() and not json.loads((inputs/'secrets.json').read_bytes())['entries']
        print('PASS receipt recovered using original separate secret store and deployment root after reinstall', flush=True)
    if managed:
        verify_database()
        print('PASS managed database marker survived full LinuxSystem removal and original identity reinstall', flush=True)
    assert marker.read_bytes() == content and docker('volume', 'ls', '-q') == volume
    before = pid('server')
    for index in range(0, len(approvals), 2):
        remove(*approvals[index:index+2], expect=66)
        assert pid('server') == before
    if batch:
        print('PASS all three grants individually refused replay before shutdown', flush=True)
    print('PASS restored original installation identity, scoped removal receipt, retained volume and refused replay', flush=True)
    if volume_test:
        removed, = receive_approval(flag.read_text(), login(), 38, count=1)
        assert re.fullmatch('uplan-[a-f0-9]{32}', removed) and removed != plan
        assert not location.exists() and not docker('volume', 'ls', '-q')
        restart()
        assert session(aid=aid, plan=plan, volume_plan=removed) == {'verified': True}
        print('PASS LinuxSystem retained volume deleted independently after reinstall and matched scoped receipt after restart', flush=True)
    print('PASS LinuxSystem retained deployment uninstall and reinstall', flush=True)
