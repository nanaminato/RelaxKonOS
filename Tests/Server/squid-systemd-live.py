"""Private boot only. Exercise released Core, PAM, Helper IPC, Squid and systemd together."""
import base64
import http.client
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import time
import uuid

isolated_docker_vm = ('rkpower=isolated' in Path('/proc/cmdline').read_text().split()
                      and Path('/mnt/docker.tar').is_file() and Path('/opt/docker-target-systemd-live.py').is_file())
assert isolated_docker_vm or Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert Path('/proc/1/comm').read_text().strip() == 'systemd'
assert {i[1] for i in socket.if_nameindex()} == {'lo'}
database_fixture = Path('/opt/database-systemd-live.py').is_file()
assert isolated_docker_vm or database_fixture or Path('/etc/squid/squid.conf').read_text().startswith('http_port 127.0.0.1:12345\n')
server = Path('/opt/server')
helper = Path('/opt/privileged-helper/RelaxKonOS.PrivilegedHelper')
data = server / 'data'
data.mkdir(mode=0o700)
os.chown(data, 1101, 1101)
password = secrets.token_hex(32)
hashed = subprocess.check_output(['openssl', 'passwd', '-6', '-stdin'], input=password + '\n', text=True).strip()
if database_fixture or isolated_docker_vm:
    subprocess.run(['chpasswd', '-e'], input='rktest:' + hashed + '\n', text=True, check=True, timeout=10)
else:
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
           PrivilegedHelper__SocketPath=str(ipc), Storage__Provider='sqlite', Storage__DatabasePath=str(data/'identity.db'),
           Observability__LogDirectory=str(data/'logs'), Observability__AuditDatabasePath=str(data/'audit.db'),
           Observability__InstanceId=str(uuid.uuid4()), Observability__AuditHmacKey=base64.b64encode(secrets.token_bytes(32)).decode(),
           GuardianAgent__Enabled='false', ASPNETCORE_URLS='http://127.0.0.1:15514', Jwt__Secret=secrets.token_hex(48),
           Jwt__Issuer='RelaxKonOS.Server', Jwt__Audience='RelaxKonOS.Client', Certificate__StorageRoot=str(data/'certificates'))
tablet_tls = None
if Path('/opt/tablet_fixture_tls.py').is_file():
    import runpy
    assert Path('/opt/docker-watch-api-live.py').is_file() or Path('/opt/frp-monitor').is_file()
    tablet_tls, tablet_pin = runpy.run_path('/opt/tablet_fixture_tls.py')['configure'](env)
if Path('/opt/identity-systemd-live.py').is_file() or Path('/opt/tunnel-removal-live.py').is_file():
    env['Storage__DatabasePath'] = str(data/'relaxkonos.db')
transfer = Path('/opt/transfer-systemd-live.py').is_file()
if transfer:
    fixture = json.loads(Path('/opt/transfer.json').read_bytes())
    binding = 'BusinessRecovery__Subjects__Linux__1100__'
    destination_key = Path('/opt/receiver.key')
    with destination_key.open('xb') as handle:
        os.fchmod(handle.fileno(), 0o600)
        handle.write(secrets.token_bytes(32))
    os.chown(destination_key, 1101, 1101)
    env.update({'BusinessRecovery__HostId':str(uuid.UUID(fixture['destination'])),
                binding+'Username':'rktest', binding+'SubjectId':str(uuid.UUID(fixture['recipient'])),
                binding+'KeyFile':str(destination_key)})
subscription = Path('/opt/subscription-systemd-live.py').exists()
if subscription:
    env['SSL_CERT_FILE'] = '/opt/feed.crt'
ufw = Path('/opt/ufw-systemd-live.py').exists()
samba = Path('/opt/samba-systemd-live.py').exists()
nginx = not samba and Path('/opt/nginx-fixture').exists()
docker_api = Path('/opt/docker-api-systemd-live.py').is_file()
docker_alert = docker_api or Path('/opt/docker-alert-systemd-live.py').is_file()
terminal_alert = Path('/opt/terminal-alert-systemd-live.py').is_file()
if terminal_alert:
    env.update(DockerCompose__DataDirectory=str(data/'docker-compose'), EventAlerts__DatabasePath='data/event-alerts.db')
if docker_alert:
    env.update(EventAlerts__DockerSampleSeconds='5', EventAlerts__DockerStoppedSamples='3',
               EventAlerts__DatabasePath='data/event-alerts.db')
for module in ('Terminal', 'Firewall', 'SystemPerformance', 'Git', 'Tailscale', 'Docker', 'WebServer'):
    if (module == 'Docker' and (docker_alert or terminal_alert)) or (module == 'WebServer' and nginx) or (module == 'Firewall' and ufw):
        continue
    env[f'Modules__{module}__Enabled'] = 'false'
route = 'webservers/native' if nginx else 'gateway-proxy/squid/native/'
if subscription or transfer:
    route = 'proxy/'
if ufw:
    route = 'firewall/'
if samba:
    route = 'file-services/smb/'
    with open('/etc/shadow', 'a') as shadow:
        shadow.write('rkserver:!:20000:0:99999:7:::\n')
    env['PrivilegedHelper__HelperPath'] = str(helper)
    env['PrivilegedHelper__SudoPath'] = '/usr/bin/sudo'
token = None


def check(message):
    with open('/opt/result', 'a') as out:
        print('PASS', message, file=out)


def api(path, payload=None, expected=200, method=None, *, key=None):
    client = (http.client.HTTPSConnection('127.0.0.1', 15514, timeout=40, context=tablet_tls) if tablet_tls
              else http.client.HTTPConnection('127.0.0.1', 15514, timeout=40))
    try:
        headers = {'Content-Type': 'application/json'}
        if key:
            headers['Idempotency-Key'] = key
        if token:
            headers['Authorization'] = 'Bearer ' + token
        client.request(method or ('POST' if payload is not None else 'GET'), '/api/v1.0/' + path,
                       json.dumps(payload) if payload is not None else None, headers)
        response = client.getresponse()
        if response.status == 500:
            import re
            stack = Path('/opt/private.log').read_text(errors='replace')
            print('exceptions', re.findall(r'[A-Za-z.]+Exception\b',stack)[-8:])
            print('frames',re.findall(r'at (RelaxKonOS\.[\w.+<>]+)\(',stack)[-14:])
        if transfer and expected == 503 and response.status == 503:
            assert json.load(response)['problemCode'] == 'proxy.subscription_audit_unavailable'
        if subscription and response.status == 400 and expected != 400:
            print('subscription problem', json.load(response).get('title'))
        assert response.status == expected, (path, response.status, expected)
        if expected == 403 and path.startswith('webservers/') and not path.startswith('webservers/native'):
            # A missing per-instance elevation returns problem details. Only accept policy refusal.
            assert response.read() == b'', path
        if expected == 403 and path.startswith('webservers/native/') and payload and 'operationId' in payload:
            result = json.load(response)
            assert result['operationId'] == payload['operationId'] and result['outcome'] == 'rejected'
        if expected in (200,201) or (expected == 202 and key):
            if (path.startswith('tunnels/removals/') or path.startswith('proxy/profiles/') and '/removal/' in path or
                    path.startswith(route) and not samba and not subscription and not transfer):
                assert 'no-store' in response.getheader('Cache-Control', '').lower()
            return json.load(response)
    finally:
        client.close()


def start(*, login=True, docker_access=True):
    global token
    token = None
    daemon = subprocess.Popen([helper, '--linux-service', '--config', config], stdout=log, stderr=log)
    for _ in range(100):
        if ipc.is_socket():
            break
        assert daemon.poll() is None, ('Helper', daemon.returncode)
        time.sleep(.1)
    core = subprocess.Popen([server/'RelaxKonOS.Server'], env=env, user=1101, group=1101, extra_groups=[1102] if docker_api and docker_access else [],
                            cwd=server, stdout=log, stderr=log)
    for _ in range(180):
        assert core.poll() is None, ('Core', core.returncode)
        try:
            probe = 'proxy/subscriptions' if subscription or transfer else route if nginx else route + ('policy' if ufw else 'status')
            api('databases/mysql/instances' if database_fixture else probe, expected=401)
            break
        except OSError:
            time.sleep(.15)
    if login:
        token = api('auth/login', dict(identifier='rktest', password=password, clientPlatform='linux',
                                      deviceName='Native acceptance', clientVersion='1.0'))['tokens']['accessToken']
    return core, daemon


def stop():
    for process in processes:
        process.terminate()
        process.wait(timeout=15)


def controller(*args):
    return subprocess.check_output(['systemctl', *args, 'squid.service'], text=True, timeout=25).strip()


def prepare(before, after, running):
    config = api(route + 'configuration')
    if config['service'] == 'unknown':
        print(controller('show', '--all', '--property=Id,LoadState,ActiveState,MainPID,InvocationID,NeedDaemonReload,RootDirectory,RootImage,ExecStart'))
    assert config['service'] == ('running' if running else 'stopped'), config['service']
    assert config['directives']['summary']['outcome'] == 'complete'
    value = config['directives']['items'][0]
    assert value['value']['port'] == before
    review = api(route + 'listener/preview', dict(instanceRef=config['instanceRef'], resourceKey=value['resourceKey'],
                 expectedRevision=config['revision'], desiredPort=after))
    assert review['previousPort'] == before and review['running'] == running
    report = api(route + 'listener/validate', review)
    assert report['outcome'] == 'accepted', report['outcome']
    return dict(report=report, confirmed=True)


def apply(submission, expected):
    result = api(route + 'listener/apply', submission)
    assert result['result']['outcome'] == expected, result['result']
    assert result['operationId'] == str(uuid.UUID(submission['report']['validationId'][:32]))
    return result


def verify_publications(root, marker):
    global token, processes
    folder = root/'conf.d/relaxkonos.d'
    folder.mkdir()
    anchor = root/'conf.d/relaxkonos.conf'
    anchor.write_text('# Managed by RelaxKonOS. Do not edit.\n# RelaxKonOS-owned Nginx integration anchor.\n'
                      'include /etc/nginx/conf.d/relaxkonos.d/*.conf;\n')
    subprocess.run(['systemctl', 'start', 'nginx.service'], check=True, timeout=25)
    server, = api('webservers/discover', {})
    base = 'webservers/' + server['id']
    api(base + '/sites', expected=404)
    api(base + '/sites', dict(name='retired'), 404)
    endpoint = base + '/publication-records'
    empty = api(endpoint)
    assert empty['records'] == [] and len(empty['revision']) == 64 and empty['pendingOperationId'] is None
    site = dict(id='published', name='Managed', bindings=[dict(domain='published.example.test', port=18085)],
                rootPath='/var/www/site')
    intent = dict(expectedRevision=empty['revision'], definition=site)
    api(endpoint + '/preview', dict(definition=site), 428)
    def plan(change):
        reviewed = api(endpoint + '/preview', change)
        assert reviewed['expectedRevision'] == change['expectedRevision'] and reviewed['siteId'] == 'published'
        assert str(uuid.UUID(reviewed['operationId'])) == reviewed['operationId']
        return dict(confirmed=True, intent=change, review=reviewed)

    def proof(change):
        return endpoint + '/operations/' + change['review']['operationId']

    def committed(change):
        result = api(commit, change)
        assert result['operationId'] == change['review']['operationId']
        receipt = api(proof(change))
        assert receipt == dict(operationId=result['operationId'], outcome='committed', withdrawn=result['withdrawn'],
                               updatedAt=None if result['withdrawn'] else result['record']['updatedAt'])
        api('webservers/operations/' + result['operationId'], expected=404)
        assert api(endpoint)['pendingOperationId'] is None
        return result

    change = plan(intent)
    commit = endpoint + '/commit'
    previous, token = token, None
    successor = api('auth/login', dict(identifier='rktest', password=password, clientPlatform='linux',
                                       deviceName='Managed successor', clientVersion='1.0'))['tokens']['accessToken']
    token = previous
    current = 'webservers/current-nginx'
    assert api(current)['serverId'] == server['id']
    assert api(endpoint) == empty
    assert api(base)['id'] == server['id']
    assert api('webservers/discover', {})[0]['id'] == server['id']
    api(endpoint + '/preview', intent, 403)
    api(commit, change, 403)
    api(current, dict(serverId=server['id']), 403, 'PUT')
    api(base + '/config/test', {}, 403)
    api(base + '/lifecycle/stop', {}, 403)
    api(base + '/reload', {}, 403)
    api('webservers/integration-candidates/fixture/integrate', dict(confirmed=True), 403)
    operation = 'webservers/operations/' + str(uuid.uuid4())
    api(operation, expected=404)
    for suffix in ('cancel', 'compensate-integration', 'compensate-webroot'):
        api(operation + '/' + suffix, dict(confirmed=True), 403)
    assert not (folder/'published.conf').exists() and api(endpoint) == empty
    token = successor
    assert api(current, dict(serverId=server['id']), method='PUT')['serverId'] == server['id']
    assert api(base + '/config/test', {})['valid']
    api(operation + '/cancel', {}, 404)
    api(commit, change, 409)
    change = plan(intent)
    check('managed handoff: reads retained, eight management actions and publication preview/commit refused, new controller accepted')
    api(commit, dict(change, confirmed=False), 400)
    api(commit, dict(change, intent=dict(intent, definition=dict(site, grantNginxReadAccess=True))), 409)
    config = folder/'published.conf'
    assert not config.exists()
    api(commit, dict(change, review=dict(change['review'], operationId=str(uuid.uuid4()))), 409)
    api(commit, dict(change, review={k:v for k,v in change['review'].items() if k != 'operationId'}), 400)
    api(proof(change), expected=404)
    result = committed(change)
    receipt = api(proof(change))
    token = previous
    assert api(proof(change)) == receipt
    token = successor
    assert result['record']['id'] == 'published' and result['withdrawn'] is False
    api(commit, change, 409)
    for _ in range(60):
        try:
            client = http.client.HTTPConnection('127.0.0.1', 18085, timeout=2)
            client.request('GET', '/probe', headers={'Host':'published.example.test'})
            response = client.getresponse()
            if response.status == 200 and response.read() == marker:
                break
        except OSError:
            pass
        finally:
            client.close()
        time.sleep(.1)
    else:
        raise AssertionError('published virtual host unavailable')
    check('managed publication review, ACL tamper rejection, retired routes, HTTP probe and replay refusal')
    snapshot = api(endpoint)
    interrupt = Path('/opt/nginx-publication-interrupt').exists()
    if interrupt:
        stop()
        processes = start()
        assert api(proof(change)) == receipt and api(endpoint) == snapshot
        ledger = data/'webserver-operations.json'
        text = ledger.read_text()
        assert all(value not in text for value in (site['rootPath'], 'published.example.test', change['review']['reviewId']))
        check('managed publication: scoped receipt survived Core and Helper restart, fresh PAM login, no command in ledger')
    record, = snapshot['records']
    assert record == result['record'] and snapshot['revision'] != empty['revision']
    update = dict(expectedRevision=snapshot['revision'], definition=dict(site, expectedUpdatedAt=record['updatedAt'], name='Updated'))
    change = plan(update)
    pristine = config.read_bytes()
    edited = pristine + b'# preserve this external edit\n'
    config.write_bytes(edited)
    drift = api(endpoint)
    assert drift['records'] == [record] and drift['revision'] is None
    api(commit, change, 409)
    api(endpoint + '/preview', update, 409)
    assert config.read_bytes() == edited
    config.write_bytes(pristine)
    update['expectedRevision'] = api(endpoint)['revision']
    if interrupt:
        import threading
        crash = plan(update)
        lost = []
        def dispatch():
            try:
                api(commit, crash)
            except (OSError, http.client.HTTPException):
                lost.append(True)
        thread = threading.Thread(target=dispatch)
        thread.start()
        core, daemon = processes
        deadline = time.monotonic() + 25
        while time.monotonic() < deadline and thread.is_alive():
            if any(row['operationId'] == crash['review']['operationId'] and row['stage'] == 'inProgress'
                   for row in json.loads(ledger.read_text())):
                core.kill()
                break
            time.sleep(.001)
        else:
            raise AssertionError('missed durable admission window')
        assert core.wait(timeout=10) == -9
        thread.join(timeout=10)
        assert lost == [True]
        daemon.terminate()
        daemon.wait(timeout=15)
        processes = start()
        interrupted = api(proof(crash))
        assert interrupted == dict(operationId=crash['review']['operationId'], outcome='unconfirmed',
                                   withdrawn=False, updatedAt=None)
        blocked = api(endpoint)
        assert blocked['pendingOperationId'] == interrupted['operationId'] and len(blocked['revision']) == 64
        assert blocked['records'] == [record] and config.read_bytes() == pristine
        update['expectedRevision'] = blocked['revision']
        api(endpoint + '/preview', update, 409)
        api(commit, crash, 409)
        acknowledge = proof(crash) + '/acknowledge'
        approval = dict(confirmed=True, expectedRevision=blocked['revision'])
        api(acknowledge, dict(approval, confirmed=False), 400)
        api(acknowledge, dict(approval, expectedRevision='0'*64), 409)
        assert api(proof(crash)) == interrupted
        accepted = dict(interrupted, outcome='acknowledged')
        assert api(acknowledge, approval) == accepted and api(proof(crash)) == accepted
        assert api(endpoint) == dict(blocked, pendingOperationId=None)
        check('managed publication: SIGKILL after admission, no replay, disk unchanged, exact revision acknowledgement releases barrier')
    if interrupt:
        import ctypes
        import select
        import signal
        receipts = Path("/var/lib/relaxkonos-nginx-reloads")

        def native_receipt(operation):
            return receipts / (uuid.UUID(operation).hex + ".json")

        def retired(operation):
            for _ in range(100):
                row, = [row for row in json.loads(ledger.read_bytes()) if row["operationId"] == operation]
                if not row.get("nativeReceiptRetirementPending") and native_receipt(operation).read_bytes() == b"":
                    assert row["stage"] == "committed" and not row.get("publicationCheckpoint")
                    return
                time.sleep(.05)
            raise AssertionError("missing durable native receipt retirement")

        def interrupt_before_reload(kind):
            global processes
            operation = crash["review"]["operationId"]
            target = "published.conf.rollback" if kind == "withdraw" else "published.conf"
            native = native_receipt(operation)
            stage = folder / ("sites." + uuid.UUID(operation).hex + ".stage")
            parked = folder / "published.conf.rollback"
            metadata = folder / "sites.json"
            expected = api(endpoint)
            before = None if not config.exists() else (config.stat().st_ino, config.read_bytes())
            records = None if not metadata.exists() else (metadata.stat().st_ino, metadata.read_bytes())
            master = int(Path("/run/nginx.pid").read_text())
            children = Path(f"/proc/{master}/task/{master}/children")
            workers = set(children.read_text().split())
            assert workers and not native.exists()
            core, daemon = processes
            libc = ctypes.CDLL(None)
            watch = libc.inotify_init1(os.O_CLOEXEC | os.O_NONBLOCK)
            assert watch >= 0 and libc.inotify_add_watch(watch, os.fsencode(folder), 0x80) >= 0
            lost.clear()
            thread = threading.Thread(target=dispatch)
            thread.start()
            try:
                deadline = time.monotonic() + 30
                while time.monotonic() < deadline and thread.is_alive():
                    if not select.select([watch], [], [], .2)[0]:
                        continue
                    if target.encode() + bytes(1) in os.read(watch, 65536):
                        core.send_signal(signal.SIGSTOP)
                        break
                else:
                    raise AssertionError("missed pre-reload configuration move")
            finally:
                os.close(watch)
                core.kill()
                core.wait(timeout=12)
            thread.join(timeout=10)
            daemon.terminate()
            daemon.wait(timeout=15)
            assert lost == [True] and not native.exists() and stage.is_file()
            assert any(row["operationId"] == operation and row.get("publicationCheckpoint")
                       for row in json.loads(ledger.read_bytes()))
            if before:
                assert (parked.stat().st_ino, parked.read_bytes()) == before
            assert config.exists() == (kind != "withdraw")
            if kind == "update":
                assert b"updated.example.test" in config.read_bytes()
                # Neither a change elsewhere in the include graph nor a
                # replacement of the live candidate may be rolled back.
                old_anchor = anchor.read_bytes()
                anchor.write_bytes(old_anchor + b"# unrelated\n")
                current = config.stat().st_ino
                processes = start()
                assert api(proof(crash))["outcome"] == "unconfirmed"
                assert parked.exists() and stage.exists() and config.stat().st_ino == current
                stop()
                anchor.write_bytes(old_anchor)
                held = folder / "new.held"
                config.rename(held)
                config.write_bytes(held.read_bytes())
                processes = start()
                assert api(proof(crash))["outcome"] == "unconfirmed"
                assert parked.exists() and stage.exists() and config.stat().st_ino != current
                stop()
                config.unlink()
                held.rename(config)
                check("pre-reload rollback refused foreign graph and same-byte config replacement")
            processes = start()
            pending = api(endpoint)
            assert pending == dict(expected, pendingOperationId=operation)
            assert api(proof(crash))["outcome"] == "unconfirmed"
            assert before == (None if not config.exists() else (config.stat().st_ino, config.read_bytes()))
            assert records == (None if not metadata.exists() else (metadata.stat().st_ino, metadata.read_bytes()))
            assert not parked.exists() and not stage.exists() and not native.exists()
            assert not (folder / ("relaxkonos." + uuid.UUID(operation).hex + ".stage")).exists()
            assert set(children.read_text().split()) == workers
            api(commit, crash, 409)
            approval = dict(confirmed=True, expectedRevision=pending["revision"])
            assert api(proof(crash) + "/acknowledge", approval)["outcome"] == "acknowledged"
            assert api(endpoint) == expected
            check(f"pre-reload {kind}: original config and revision restored, no reload, manual acknowledgement required")

        def interrupt_metadata():
            # Pause Core at Helper admission, wait for systemctl and the
            # root-owned terminal record, then kill Core before it can
            # consume the reply. No production failpoint or mocked reload.
            operation = crash["review"]["operationId"]
            native = native_receipt(operation)
            assert not native.exists()
            stage = folder / ("sites." + uuid.UUID(operation).hex + ".stage")
            destination = folder / "sites.json"
            original = destination.read_bytes() if destination.exists() else None
            core, daemon = processes
            libc = ctypes.CDLL(None)
            watch = libc.inotify_init1(os.O_CLOEXEC | os.O_NONBLOCK)
            assert watch >= 0 and libc.inotify_add_watch(watch, os.fsencode(receipts), 0x80) >= 0
            lost.clear()
            thread = threading.Thread(target=dispatch)
            thread.start()
            try:
                deadline = time.monotonic() + 30
                while time.monotonic() < deadline and thread.is_alive():
                    if not select.select([watch], [], [], .2)[0]:
                        continue
                    if native.name.encode() not in os.read(watch, 65536):
                        continue
                    core.send_signal(signal.SIGSTOP)
                    assert any(row["operationId"] == operation and row.get("publicationCheckpoint")
                               for row in json.loads(ledger.read_bytes()))
                    assert stage.is_file() and native.stat().st_uid == 0
                    while time.monotonic() < deadline:
                        proof_row = json.loads(native.read_bytes())
                        assert proof_row["OperationId"] == operation and proof_row["Action"] is None
                        if proof_row["Completed"]:
                            assert not proof_row["Failed"]
                            break
                        time.sleep(.01)
                    else:
                        raise AssertionError("reload receipt not terminal")
                    break
                else:
                    raise AssertionError("missed tracked reload")
            finally:
                os.close(watch)
                core.kill()
                core.wait(timeout=12)
            thread.join(timeout=10)
            daemon.terminate()
            daemon.wait(timeout=15)
            assert lost == [True] and stage.is_file()
            assert (destination.read_bytes() if destination.exists() else None) == original
            return operation, stage, original

        retired(receipt["operationId"])
        update["definition"]["bindings"] = [dict(domain="updated.example.test", port=18085)]
        crash = plan(update)
        interrupt_before_reload("update")
        crash = plan(update)
        operation, stage, original = interrupt_metadata()
        proposed = stage.read_bytes()
        assert b"updated.example.test" in proposed and b"updated.example.test" not in ledger.read_bytes()
        live = config.read_bytes()
        assert b"updated.example.test" in live
        identity = config.stat().st_ino
        check("managed publication: killed Core after successful reload before metadata commit")
        previous = folder / "sites.json"
        rollback = folder / "published.conf.rollback"
        assert rollback.read_bytes() == pristine
        native = native_receipt(operation)
        saved = native.with_suffix(".held")
        native.rename(saved)
        processes = start()
        assert api(proof(crash))["outcome"] == "unconfirmed" and api(endpoint)["pendingOperationId"] == operation
        assert previous.read_bytes() == original and stage.read_bytes() == proposed
        assert rollback.read_bytes() == pristine and not native.exists()
        stop()
        saved.rename(native)
        check("managed update: missing Helper receipt prevented commit, reload not replayed")
        # A same-content replacement must not authorize rollback deletion.
        parked = folder / "before.held"
        rollback.rename(parked)
        rollback.write_bytes(pristine)
        processes = start()
        assert api(proof(crash))["outcome"] == "unconfirmed" and rollback.read_bytes() == pristine
        assert previous.read_bytes() == original and stage.read_bytes() == proposed
        stop()
        rollback.unlink()
        parked.rename(rollback)
        check("managed update: replacement rollback file refused before cleanup")
        # Same bytes on a replacement inode must not authorize recovery.
        held = folder / "original.held"
        previous.rename(held)
        previous.write_bytes(original)
        processes = start()
        assert api(proof(crash))["outcome"] == "unconfirmed" and stage.read_bytes() == proposed
        assert previous.read_bytes() == original and api(endpoint)["pendingOperationId"] == operation
        stop()
        previous.unlink()
        held.rename(previous)
        config.write_bytes(live + b"# external change\n")
        processes = start()
        assert api(proof(crash))["outcome"] == "unconfirmed" and stage.read_bytes() == proposed
        assert previous.read_bytes() == original and config.read_bytes().endswith(b"# external change\n")
        stop()
        check("managed publication: identical metadata replacement and external graph edit preserved pending recovery")
        config.write_bytes(live)
        master = int(Path("/run/nginx.pid").read_text())
        children = Path(f"/proc/{master}/task/{master}/children")
        workers = set(children.read_text().split())
        assert workers
        processes = start()
        snapshot = api(endpoint)
        assert snapshot["pendingOperationId"] is None and snapshot["revision"]
        assert previous.read_bytes() == proposed and not stage.exists()
        assert not list(folder.glob("*.rollback"))
        restored, = snapshot["records"]
        receipt = api(proof(crash))
        assert receipt == dict(operationId=operation, outcome="committed", withdrawn=False,
                               updatedAt=restored["updatedAt"]) and restored["name"] == "Updated"
        stop()
        processes = start()
        assert api(proof(crash)) == receipt and api(endpoint) == snapshot
        assert config.stat().st_ino == identity and config.read_bytes() == live
        assert set(children.read_text().split()) == workers
        retired(operation)
        assert not rollback.exists()
        check("managed publication: exact staged metadata recovered once, original receipt, no config rewrite or reload")
    else:
        result = committed(plan(update))
        assert result['record']['name'] == 'Updated'
        snapshot = api(endpoint)
    record, = snapshot['records']
    withdrawal = dict(expectedRevision=snapshot['revision'], withdrawId='published', withdrawUpdatedAt=record['updatedAt'])
    change = plan(withdrawal)
    if interrupt:
        crash = change
        interrupt_before_reload("withdraw")
        crash = change = plan(withdrawal)
        operation, stage, original = interrupt_metadata()
        assert not config.exists() and json.loads(stage.read_bytes()) == []
        held = folder / "candidate.held"
        stage.rename(held)
        stage.write_bytes(held.read_bytes())
        processes = start()
        assert api(proof(change))["outcome"] == "unconfirmed"
        assert api(endpoint)["pendingOperationId"] == operation and previous.read_bytes() == original
        stop()
        stage.unlink()
        held.rename(stage)
        # Model another stop after parking the old metadata in the recovery
        # path, then require the original withdrawal receipt after restart.
        backup = stage.with_suffix(".rollback")
        previous.rename(backup)
        workers = set(children.read_text().split())
        assert workers
        processes = start()
        receipt = api(proof(change))
        assert receipt == dict(operationId=operation, outcome="committed", withdrawn=True, updatedAt=None)
        assert not backup.exists() and not stage.exists() and json.loads(previous.read_bytes()) == []
        assert set(children.read_text().split()) == workers
        assert api(endpoint)["pendingOperationId"] is None
        retired(operation)
        assert not rollback.exists()
        check("managed withdrawal: killed before metadata commit, refused replacement stage, resumed parked metadata without reload")
    else:
        assert committed(change)['withdrawn'] is True
    assert api(endpoint)['records'] == [] and not config.exists() and Path('/var/www/site/probe').read_bytes() == marker
    check('external edit retained, no writable revision on drift, updated publication withdrawn without removing site data')
    if Path("/opt/nginx-publication-state").exists():
        def state():
            return api(base + "/status")["runtimeState"]

        def no_reload(change):
            oid = change["review"]["operationId"]
            assert not (Path("/var/lib/relaxkonos-nginx-reloads") / (uuid.UUID(oid).hex + ".json")).exists()

        initial = api(endpoint)
        attempt = plan(dict(expectedRevision=initial["revision"], definition=site))
        assert state() == "running"
        pidfile = Path("/run/nginx.pid")
        original_pid = pidfile.read_bytes()
        try:
            pidfile.write_bytes(b"invalid")
            assert state() == "unknown"
            api(commit, attempt, 422)
            assert api(proof(attempt))["outcome"] == "unconfirmed"
            assert not config.exists() and not list(folder.glob("*.stage"))
            no_reload(attempt)
        finally:
            pidfile.write_bytes(original_pid)
        pending = api(endpoint)
        assert state() == "running" and pending == dict(initial, pendingOperationId=attempt["review"]["operationId"])
        approval = dict(confirmed=True, expectedRevision=pending["revision"])
        assert api(proof(attempt) + "/acknowledge", approval)["outcome"] == "acknowledged"
        check("contradictory master PID reported unknown, no reload or metadata commit, original files restored")

        subprocess.run(["systemctl", "stop", "nginx.service"], check=True, timeout=25)
        assert state() == "stopped"
        pidfile.write_text("invalid")
        try:
            assert state() == "unknown"
        finally:
            pidfile.unlink()
        assert state() == "stopped"
        check("stale invalid PID prevented stopped classification even with inactive systemd unit")

        created = plan(dict(expectedRevision=api(endpoint)["revision"], definition=site))
        saved = committed(created)["record"]
        no_reload(created)
        assert state() == "stopped"
        updated = plan(dict(expectedRevision=api(endpoint)["revision"],
                            definition=dict(site, name="Offline", expectedUpdatedAt=saved["updatedAt"])))
        saved = committed(updated)["record"]
        no_reload(updated)
        assert saved["name"] == "Offline" and state() == "stopped"
        stop()
        processes = start()
        assert api(endpoint)["records"] == [saved] and state() == "stopped"
        removed = plan(dict(expectedRevision=api(endpoint)["revision"], withdrawId="published",
                            withdrawUpdatedAt=saved["updatedAt"]))
        assert committed(removed)["withdrawn"] and state() == "stopped"
        no_reload(removed)
        assert not config.exists() and not list(folder.glob("*.rollback")) and not list(folder.glob("*.stage"))
        assert Path("/var/www/site/probe").read_bytes() == marker
        check("stopped publication created, updated, survived Core restart and withdrew without start or reload")
        import threading
        drop = Path("/etc/systemd/system/nginx.service.d/hold.conf")
        entered = Path("/run/fixture-reload-entered")
        release = Path("/run/fixture-reload-release")
        Path("/opt/fixture-hold.py").write_text("""from pathlib import Path
import time
Path('/run/fixture-reload-entered').touch()
for _ in range(300):
    if Path('/run/fixture-reload-release').exists():
        break
    time.sleep(.1)
else:
    raise RuntimeError()
""")
        # Append after the packaged reload command. Interrupt the actual
        # Helper while the systemd job is still running, before its terminal write.
        for missing in (False, True):
            entered.unlink(missing_ok=True)
            release.unlink(missing_ok=True)
            drop.write_text("[Service]\nExecReload=/usr/bin/python3 -I /opt/fixture-hold.py\n")
            subprocess.run(["systemctl", "daemon-reload"], check=True, timeout=25)
            subprocess.run(["systemctl", "start", "nginx.service"], check=True, timeout=25)
            assert state() == "running"
            before = api(endpoint)
            attempt = plan(dict(expectedRevision=before["revision"], definition=site))
            oid = attempt["review"]["operationId"]
            native = Path("/var/lib/relaxkonos-nginx-reloads") / (uuid.UUID(oid).hex + ".json")
            stage = folder / ("sites." + uuid.UUID(oid).hex + ".stage")
            lost = []
            def dispatch_unknown():
                try:
                    api(commit, attempt)
                except (OSError, http.client.HTTPException):
                    lost.append(True)
            thread = threading.Thread(target=dispatch_unknown)
            thread.start()
            core, daemon = processes
            for _ in range(250):
                if entered.exists():
                    break
                time.sleep(.05)
            else:
                raise AssertionError("systemd did not enter second reload command")
            core.kill()
            daemon.kill()
            assert core.wait(timeout=12) == daemon.wait(timeout=12) == -9
            thread.join(timeout=10)
            assert lost == [True] and config.exists() and stage.exists()
            admission = native.read_bytes()
            assert json.loads(admission) == dict(OperationId=oid, Completed=False, Failed=False, Action=None)
            release.touch()
            for _ in range(100):
                if not subprocess.check_output(["systemctl", "list-jobs", "--no-legend", "--no-pager", "nginx.service"]):
                    break
                time.sleep(.1)
            else:
                raise AssertionError("reload did not drain")
            if missing:
                native.rename(native.with_suffix(".held"))
            processes = start()
            assert api(proof(attempt))["outcome"] == "unconfirmed" and api(endpoint)["revision"] is None
            path = proof(attempt) + "/acknowledge"
            approval = dict(confirmed=True, expectedRevision=before["revision"])
            api(path, approval, 409)
            assert config.exists() and stage.exists()
            # The administrator independently restores the original disk
            # state. Acknowledgement cannot publish the staged site for them.
            config.rename(folder / "published.held")
            stage.rename(folder / "metadata.held")
            assert api(endpoint) == dict(before, pendingOperationId=oid)
            api(path, approval, 409)
            assert state() == "running" and api(proof(attempt))["outcome"] == "unconfirmed"
            subprocess.run(["systemctl", "stop", "nginx.service"], check=True, timeout=25)
            assert state() == "stopped"
            api(path, dict(approval, expectedRevision="0"*64), 409)
            if missing:
                assert not native.exists()
            else:
                assert native.read_bytes() == admission
                for changed in (dict(Action=1), dict(OperationId=str(uuid.uuid4()))):
                    altered = json.dumps(dict(json.loads(admission), **changed)).encode()
                    native.write_bytes(altered)
                    api(path, approval, 409)
                    assert native.read_bytes() == altered and api(proof(attempt))["outcome"] == "unconfirmed"
                native.write_bytes(admission)
                check("mismatched Helper operation and lifecycle receipt preserved, acknowledgement blocked")
            acknowledged = api(path, approval)
            assert acknowledged == dict(operationId=oid, outcome="acknowledged", withdrawn=False, updatedAt=None)
            assert native.read_bytes() == (b"" if missing else admission)
            api(commit, attempt, 409)
            stop()
            processes = start()
            assert api(proof(attempt)) == api(path, approval) == acknowledged
            assert api(endpoint) == before and state() == "stopped"
            # Invoke the packaged executor in a fresh process. Neither a
            # missing in-memory replay cache nor late delivery can rerun it.
            for kind, extra, problem in (
                ("NginxSealPublicationReload", dict(path="/invalid"), "InvalidRequest"),
                ("NginxTrackedReload", {}, "RecoveryRequired"),
                ("NginxReloadReceipt", {}, "RecoveryRequired")):
                request = dict(operation=kind, operationId=oid, correlation=dict(
                    operationId=oid, correlationId=str(uuid.uuid4()), action="privileged.operation"), **extra)
                run = subprocess.run([helper], input=json.dumps(request), text=True, capture_output=True, timeout=12)
                reply = json.loads(run.stdout)["Result"]
                assert not reply["success"] and reply["problemCode"] == problem, (kind, reply["problemCode"])
                assert not reply.get("nginxReloadReceipt")
            assert state() == "stopped" and native.read_bytes() == (b"" if missing else admission)
            check("packaged Helper refused delayed reload, false receipt and mixed seal request after restart")
            assert not config.exists() and Path("/var/www/site/probe").read_bytes() == marker
            (folder / "published.held").unlink()
            (folder / "metadata.held").unlink()
            check("refused drift, running service and stale approval, stopped acknowledgement " +
                  ("sealed missing ID" if missing else "retained incomplete marker") + " across restart")
        drop.unlink()
        subprocess.run(["systemctl", "daemon-reload"], check=True, timeout=25)
    if interrupt:
        # Return this private fixture to an installation without a metadata
        # file. Exercise both sides of the first no-overwrite promotion.
        for promoted in (False, True):
            assert json.loads(previous.read_bytes()) == []
            previous.unlink()
            initial = api(endpoint)
            assert initial["revision"] and not initial["records"] and not initial["pendingOperationId"]
            if not promoted:
                crash = plan(dict(expectedRevision=initial["revision"], definition=site))
                interrupt_before_reload("create")
            crash = plan(dict(expectedRevision=initial["revision"], definition=site))
            operation, stage, original = interrupt_metadata()
            assert original is None and not previous.exists()
            candidate = stage.read_bytes()
            candidate_inode = stage.stat().st_ino
            identity = config.stat().st_ino
            assert b"published.example.test" in candidate
            held = folder / "stage.held"
            if promoted:
                # Model a second interruption after the move but before the
                # receipt is durable. A replacement at the final name cannot
                # stand in for the approved candidate.
                stage.rename(previous)
                previous.rename(held)
            previous.write_bytes(candidate)
            foreign_inode = previous.stat().st_ino
            assert foreign_inode != candidate_inode
            processes = start()
            assert api(proof(crash))["outcome"] == "unconfirmed"
            assert api(endpoint)["pendingOperationId"] == operation
            assert previous.stat().st_ino == foreign_inode and previous.read_bytes() == candidate
            assert (held if promoted else stage).stat().st_ino == candidate_inode
            stop()
            previous.unlink()
            if promoted:
                held.rename(previous)
            workers = set(children.read_text().split())
            assert workers
            processes = start()
            snapshot = api(endpoint)
            created, = snapshot["records"]
            assert created["id"] == "published" and snapshot["revision"] and not snapshot["pendingOperationId"]
            receipt = api(proof(crash))
            assert receipt == dict(operationId=operation, outcome="committed", withdrawn=False,
                                   updatedAt=created["updatedAt"])
            api(commit, crash, 409)
            stop()
            processes = start()
            assert api(proof(crash)) == receipt and api(endpoint) == snapshot
            assert previous.stat().st_ino == candidate_inode and previous.read_bytes() == candidate
            assert config.stat().st_ino == identity and set(children.read_text().split()) == workers
            assert not stage.exists() and not held.exists() and not list(folder.glob("*.rollback"))
            retired(operation)
            change = plan(dict(expectedRevision=snapshot["revision"], withdrawId=created["id"],
                               withdrawUpdatedAt=created["updatedAt"]))
            assert committed(change)["withdrawn"] and not config.exists()
            retired(change["review"]["operationId"])
            assert api(endpoint)["records"] == [] and Path("/var/www/site/probe").read_bytes() == marker
            check("managed creation: refused foreign destination, recovered " +
                  ("promoted" if promoted else "staged") + " metadata once, no reload or replay")
        # A malformed publication receipt must not prevent independent
        # Core login, leak in-memory success, or rewrite the damaged ledger.
        final = api(proof(change))
        assert final["outcome"] == "committed"
        stop()
        healthy = ledger.read_bytes()
        rows = json.loads(healthy)
        last, = [row for row in rows if row["operationId"] == final["operationId"]]
        last["publication"]["outcome"] = "unconfirmed"
        inconsistent = json.dumps(rows).encode()
        ledger.write_bytes(inconsistent)
        processes = start()
        api(proof(change), expected=503)
        api(endpoint, expected=503)
        assert token and processes[0].poll() is None and ledger.read_bytes() == inconsistent
        # A quarantined work lease is retained for recovery. The residency
        # coordinator waits up to 30 seconds for its drain on shutdown.
        core, daemon = processes
        began = time.monotonic()
        core.terminate()
        status = core.wait(timeout=50)
        elapsed = round(time.monotonic() - began)
        daemon.terminate()
        daemon.wait(timeout=15)
        assert ledger.read_bytes() == inconsistent
        assert status == 0, ("damaged ledger shutdown", status, elapsed)
        check(f"damaged ledger unchanged through shutdown (Core exit {status}, {elapsed}s)")
        ledger.write_bytes(healthy)
        processes = start()
        assert api(proof(change)) == final and not api(endpoint)["pendingOperationId"]
        check("managed publication: damaged receipt isolated, PAM login available, HTTP 503 until original ledger restored")
    if Path('/opt/nginx-publication-clients').exists():
        import runpy
        def verify_client(port):
            present = port == 18085
            facts = api(endpoint)
            assert facts['revision'] and facts['pendingOperationId'] is None
            assert [row['id'] for row in facts['records']] == (['handoff'] if present else [])
            assert (folder/'handoff.conf').exists() == present
            assert Path('/var/www/site/probe').read_bytes() == marker
            for _ in range(80):
                if not present:
                    with socket.socket() as probe:
                        if probe.connect_ex(('127.0.0.1', 18085)) != 0:
                            break
                else:
                    client = http.client.HTTPConnection('127.0.0.1', 18085, timeout=2)
                    try:
                        client.request('GET', '/probe', headers={'Host':'handoff.example.test'})
                        response = client.getresponse()
                        if response.status == 200 and response.read() == marker:
                            break
                    except OSError:
                        pass
                    finally:
                        client.close()
                time.sleep(.1)
            else:
                raise AssertionError('unexpected managed listener state')
            check('managed handoff: site bytes and HTTP body verified' if present else
                  'managed handoff: withdrawal, listener closed, site content preserved')
        runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](password, verify_client)
    subprocess.run(['systemctl', 'stop', 'nginx.service'], check=True, timeout=25)
    anchor.unlink()
    (folder/'sites.json').unlink()
    folder.rmdir()


def verify_nginx():
    global processes, token
    def service(*args):
        return subprocess.check_output(['systemctl', *args, 'nginx.service'], text=True, timeout=25).strip()

    bind_address = '127.0.0.1'
    def fetch(host, expected, port=18084):
        client = http.client.HTTPConnection(bind_address, port, timeout=4)
        try:
            client.request('GET', '/probe', headers={'Host': host})
            response = client.getresponse()
            body = response.read()
            assert response.status == 200 and body == expected, (host, port, response.status, body == site, body == control)
        finally:
            client.close()

    def discover(state):
        inventory = api(route)
        assert inventory['summary']['outcome'] == 'complete', inventory['summary']
        item, = inventory['items']
        assert item['processState'] == state
        return route + '/' + item['instanceRef'] + '/sites'

    Path('/etc/hosts').write_text('127.0.0.1 localhost ' + socket.gethostname() + '\n')
    subprocess.run(['/usr/bin/sudo', '-n', '-l', '-U', 'rktest', '-u', 'root', '--', helper], check=True)
    root = Path('/etc/nginx')
    (root/'nginx.conf').write_text('''user www-data;
worker_processes 2;
pid /run/nginx.pid;
events {}
http {
  access_log off;
  include /etc/nginx/conf.d/*.conf;
  include /etc/nginx/sites-enabled/*;
}
''')
    (root/'conf.d/default.conf').write_text('''server {
  listen 127.0.0.1:18084;
  server_name control.example.test;
  root /var/www/control;
}
''')
    path = root/'sites-available/site'
    path.write_text('''# preserved comment
server {
  listen 127.0.0.1:18084;
  server_name original.example.test;
  root /var/www/site;
}
''')
    link = root/'sites-enabled/site'
    link.symlink_to('../sites-available/site')
    original = path.read_bytes()
    control = secrets.token_hex(24).encode()
    site = secrets.token_hex(24).encode()
    Path('/var/www/control/probe').write_bytes(control)
    Path('/var/www/site/probe').write_bytes(site)
    stopped = discover('stopped')
    assert len(api(stopped)['items']) == 2
    service('start')
    pid = service('show', '-p', 'MainPID', '--value')
    assert int(pid) > 1
    api(stopped, expected=404)
    current = discover('running')
    graph = api(current)
    assert graph['summary']['outcome'] == 'complete' and len(graph['items']) == 2
    assert [item['names'][0]['value'] for item in graph['items']] == ['control.example.test','original.example.test']
    assert all(item['roots'][0]['value'] is None for item in graph['items'])
    assert '/var/www' not in json.dumps(graph)
    fetch('original.example.test', site)
    fetch('other.example.test', control)
    check('stopped and running discovery, two unregistered sites, real virtual host routing')
    link.unlink()
    link.symlink_to('/etc/passwd')
    partial = api(current)
    assert partial['summary']['outcome'] == 'partial' and partial['revision'] is None
    assert len(partial['items']) == 1 and 'rktest' not in json.dumps(partial)
    fetch('original.example.test', site)
    link.unlink()
    link.symlink_to(path)
    assert api(current)['revision'] != graph['revision']
    path.write_bytes(original.replace(b'original.example.test', b'changed.example.test'))
    changed = api(current)
    assert changed['items'][1]['names'][0]['value'] == 'changed.example.test'
    fetch('changed.example.test', control)
    fetch('original.example.test', site)
    check('link escape refused, partial coverage, external edits seen before runtime reload')
    service('reload')
    for _ in range(40):
        try:
            fetch('changed.example.test', site)
            fetch('original.example.test', control)
            break
        except AssertionError:
            time.sleep(.1)
    else:
        raise AssertionError('new configuration not serving')
    stop()
    processes = start()
    api(current, expected=404)
    after = discover('running')
    assert api(after)['items'][1]['names'][0]['value'] == 'changed.example.test'
    assert service('show', '-p', 'MainPID', '--value') == pid
    fetch('changed.example.test', site)
    check('external systemd reload, same master, new login rejects previous reference and discovers sites')
    import hashlib
    service('stop')
    link.unlink()
    (root/'nginx.conf').write_text((root/'nginx.conf').read_text().replace('  include /etc/nginx/sites-enabled/*;\n',''))
    verify_publications(root, site)
    if any(Path('/opt/nginx-publication-' + name).exists() for name in ('interrupt', 'clients', 'state')):
        return
    ipv6 = Path('/opt/nginx-ipv6').exists()
    private_network = Path('/opt/nginx-private').exists()
    if private_network:
        # Both ends live inside this disposable boot. The client has no route to the host.
        import atexit
        net = os.readlink('/proc/self/ns/net')
        assert net != Path('/opt/host-network').read_text().strip()
        assert {i[1] for i in socket.if_nameindex()} == {'lo'}
        peer = subprocess.Popen(['unshare', '--net', 'sleep', '260'])
        atexit.register(peer.terminate)
        for _ in range(100):
            if peer.poll() is not None:
                raise AssertionError('network namespace unavailable')
            if os.readlink(f'/proc/{peer.pid}/ns/net') != net:
                break
            time.sleep(.01)
        else:
            raise AssertionError('no independent client network')
        enter = ['nsenter', '-t', str(peer.pid), '-n']
        def ip(*args, client=False):
            subprocess.run((enter if client else []) + ['ip', *args], check=True, timeout=5)
        bind_address = 'fd87:3::1' if ipv6 else '10.87.3.1'
        peer_address = 'fd87:3::2' if ipv6 else '10.87.3.2'
        prefix = '/64' if ipv6 else '/30'
        subnet = bind_address + prefix
        # Do not wait for duplicate-address detection on this two-node private link.
        options = ['nodad'] if ipv6 else []
        ip('link', 'add', 'rksite', 'type', 'veth', 'peer', 'name', 'rkclient')
        ip('link', 'set', 'rkclient', 'netns', str(peer.pid))
        ip('address', 'add', subnet, 'dev', 'rksite', *options)
        ip('link', 'set', 'rksite', 'up')
        ip('address', 'add', peer_address + prefix, 'dev', 'rkclient', *options, client=True)
        ip('link', 'set', 'rkclient', 'up', client=True)
        check('private veth pair and separate client network, no host interface')
    elif ipv6:
        bind_address = '::1'
    listen_host = f'[{bind_address}]' if ipv6 else bind_address
    if private_network or ipv6:
        literal = (listen_host + ':').encode()
        original = original.replace(b'127.0.0.1:', literal)
        default = root/'conf.d/default.conf'
        default.write_bytes(default.read_bytes().replace(b'127.0.0.1:', literal))
    target = root/'conf.d/site.conf'
    target.write_bytes(original)
    target.chmod(0o640)
    rules = root/'relaxkonos-publish.json'
    policy = dict(Target='site.conf', Control='default.conf', ListenAddress=bind_address, Port=18084, AlternatePort=None, AllowNamePort=False, Tls=None,
                  First='original.example.test', Second='changed.example.test', DefaultHost='control.example.test',
                  Path='/probe', SiteSha256=hashlib.sha256(site).hexdigest(), ControlSha256=hashlib.sha256(control).hexdigest())
    def review(state, name, enabled=True):
        endpoint = discover(state)
        snapshot = api(endpoint)
        assert snapshot['summary']['outcome'] == 'complete'
        row = snapshot['items'][1]
        assert any(action['action'] == 'previewName' and action['availability'] == 'allowed'
                   for action in row['actions']) == enabled, row['actions']
        change = dict(kind='update', expectedRevision=snapshot['revision'], siteRef=row['siteRef'],
                      changes=[dict(kind='serverName', fieldRef=row['names'][0]['fieldRef'], name=name)])
        api(endpoint + '/preview', dict(change, expectedRevision=None), 428)
        if not enabled:
            api(endpoint + '/preview', change, 409)
            return
        preview = api(endpoint + '/preview', change)
        assert preview['requiresReload'] == (state == 'running') and preview['expectedRevision'] == snapshot['revision']
        assert preview['differences'][0]['after'] == name
        return endpoint, dict(operationId=str(uuid.uuid4()), reviewId=preview['reviewId'], intent=change)
    review('stopped', policy['Second'], False)
    rules.write_text(json.dumps({k:v for k,v in policy.items() if k != 'AlternatePort'}))
    rules.chmod(0o600)
    review('stopped', policy['Second'], False)
    for value in (None, '*', '0.0.0.0', '::', '[::1]', '::ffff:127.0.0.1', '127.0.0.1' if ipv6 else '::1'):
        negative = dict(policy, ListenAddress=value)
        if value is None:
            del negative['ListenAddress']
        rules.write_text(json.dumps(negative))
        review('stopped', policy['Second'], False)
    rules.write_text(json.dumps(policy))
    check('missing, wildcard, mapped and mismatched listener policies refused')
    if private_network:
        ip('address', 'del', subnet, 'dev', 'rksite')
        review('stopped', policy['Second'], False)
        ip('address', 'add', subnet, 'dev', 'rksite', *options)
        check('unassigned private address rejected even with matching stopped configuration')
        if ipv6:
            ip('address', 'change', subnet, 'dev', 'rksite', 'preferred_lft', '0', 'valid_lft', 'forever')
            review('stopped', policy['Second'], False)
            ip('address', 'del', subnet, 'dev', 'rksite')
            ip('address', 'add', subnet, 'dev', 'rksite', *options)
            check('deprecated private IPv6 address rejected with matching policy and listener')
    endpoint, stale = review('stopped', policy['Second'])
    target.write_bytes(original + b'# external edit\n')
    api(endpoint, stale, 409)
    assert target.read_bytes() == original + b'# external edit\n'
    target.write_bytes(original)
    check('no host policy and stale reviewed revision both refuse writes')
    def publish(state, name):
        url, request = review(state, name)
        api(url, dict(request, reviewId='nr_' + '0'*80, operationId=str(uuid.uuid4())), 409)
        response = api(url, request)
        assert response['outcome'] == ('verified' if state == 'running' else 'diskVerified'), response
        assert response['operationId'] == request['operationId']
        assert target.stat().st_mode & 0o777 == 0o640
        assert target.read_bytes() == original.replace(policy['First'].encode(), name.encode())
        inode = target.stat().st_ino
        assert api(url, request) == response and target.stat().st_ino == inode
        assert api(route + '/operations/' + request['operationId']) == response
        api(url, dict(request, reviewId='nr_' + '0'*80), 409)
        assert target.stat().st_ino == inode
        return response
    def port_review(state, port, offered=True):
        endpoint = discover(state)
        snapshot = api(endpoint)
        fallback, row = snapshot['items']
        def allows(item):
            return any(a['action'] == 'previewPort' and a['availability'] == 'allowed' for a in item['actions'])
        assert allows(row) == offered and not allows(fallback)
        field, = row['listeners']
        update = dict(kind='listenPort', fieldRef=field['fieldRef'], port=port)
        change = dict(kind='update', expectedRevision=snapshot['revision'], siteRef=row['siteRef'], changes=[update])
        def refuse(part):
            api(endpoint + '/preview', dict(change, changes=[part]), 409)
        if not offered:
            refuse(update)
            return
        refuse(dict(update, port=18086))
        refuse(dict(update, fieldRef=row['names'][0]['fieldRef']))
        refuse(dict(update, fieldRef=fallback['listeners'][0]['fieldRef']))
        api(endpoint + '/preview', dict(change, changes=[update, dict(kind='serverName',
            fieldRef=row['names'][0]['fieldRef'], name=policy['Second'])]), 400)
        preview = api(endpoint + '/preview', change)
        assert preview['requiresReload'] == (state == 'running')
        diff, = preview['differences']
        assert diff['field'] == 'ListenPort' and not diff['redacted']
        assert diff['before'] == field['value'] and diff['after'] == f'{listen_host}:{port}', diff
        return endpoint, dict(operationId=str(uuid.uuid4()), reviewId=preview['reviewId'], intent=change)
    port_review('stopped', 18085, False)
    first = publish('stopped', policy['Second'])
    assert service('show','-p','ActiveState','--value') == 'inactive'
    check('stopped atomic publication, mode 0640, exact diff, idempotent replay')
    service('start')
    pid = service('show', '-p', 'MainPID', '--value')
    fetch(policy['Second'],site)
    fetch(policy['First'],control)
    endpoint, failed = review('running',policy['First'])
    Path('/var/www/site/probe').write_bytes(b'wrong')
    api(endpoint, failed, 422)
    assert policy['Second'].encode() in target.read_bytes()
    Path('/var/www/site/probe').write_bytes(site)
    second = publish('running',policy['First'])
    fetch(policy['First'],site)
    fetch(policy['Second'],control)
    fetch(policy['DefaultHost'],control)
    assert target.read_bytes() == original
    check('failed control evidence prevents exchange, live reboot-free reload verifies three Host routes')
    # Both authorized sockets must be present on the fixed control server.
    policy['AlternatePort'] = 18085
    rules.write_text(json.dumps(policy))
    port_review('running', 18085, False)
    default = root/'conf.d/default.conf'
    default.write_bytes(default.read_bytes().replace(b'  server_name', f'  listen {listen_host}:18085;\n  server_name'.encode()))
    service('reload')
    for _ in range(40):
        try:
            fetch(policy['DefaultHost'], control, 18085)
            break
        except (AssertionError, OSError):
            time.sleep(.1)
    else:
        raise AssertionError('second control port unavailable')
    url, stale = port_review('running', 18085)
    rules.write_text(json.dumps(dict(policy, AlternatePort=policy['Port'])))
    api(url, stale, 403)
    assert target.read_bytes() == original
    rules.write_text(json.dumps(policy))
    check('port permission requires both listeners, disallows unrelated hosts, fields and third ports, rechecks policy')
    def reviewed_move(state, port, joint=None):
        url, request = port_review(state, port)
        if joint:
            row = api(url)['items'][1]
            change = request['intent']
            assert change['siteRef'] == row['siteRef']
            change['changes'].insert(0, dict(kind='serverName', fieldRef=row['names'][0]['fieldRef'], name=joint))
            offered = any(a['action'] == 'previewNamePort' and a['availability'] == 'allowed' for a in row['actions'])
            assert offered == policy['AllowNamePort']
            if not offered:
                api(url + '/preview', change, 409)
                assert target.read_bytes() == original
                return
            review = api(url + '/preview', change)
            assert review['requiresReload'] == (state == 'running')
            host_diff, port_diff = review['differences']
            assert host_diff['field'] == 'ServerName' and host_diff['after'] == joint
            assert port_diff['field'] == 'ListenPort' and port_diff['after'] == f'{listen_host}:{port}'
            request['reviewId'] = review['reviewId']
        return url, request

    def expected_move(port, name):
        expected = original.replace(f'{listen_host}:18084'.encode(), f'{listen_host}:{port}'.encode())
        return expected.replace(policy['First'].encode(), name.encode())

    def stopped_round_trip():
        for port, name in [(18085, policy['Second']), (18084, policy['First'])]:
            url, request = reviewed_move('stopped', port, name)
            response = api(url, request)
            assert response['outcome'] == 'diskVerified' and response['switched'] and response['validationPassed']
            assert response['reloadConfirmed'] is None and response['probePassed'] is None
            assert target.read_bytes() == expected_move(port, name) and target.stat().st_mode & 0o777 == 0o640
            inode = target.stat().st_ino
            assert api(url, request) == response and target.stat().st_ino == inode
            assert api(route + '/operations/' + request['operationId']) == response
            assert service('show','-p','ActiveState','--value') == 'inactive'
            check(f"joint stopped diskVerified {response['operationId']}, exact bytes, mode, replay, no reload or probe")

    def peer_routes(port, name, active_pair="Site"):
        if not private_network:
            return
        # Use a separate client stack for every combination, including the two partial moves.
        secure = policy['Tls'] is not None
        routes = []
        for listener in (18084, 18085):
            for host in (policy['First'], policy['Second'], policy['DefaultHost']):
                active = listener == port and host == name
                leaf = policy['Tls'][active_pair if active else 'Control'] if secure else None
                routes.append((host, listener, policy['SiteSha256' if active else 'ControlSha256'], leaf))
        subprocess.run([*enter, 'python3', '-I', '-c', """
import socket, ssl, json, sys, hashlib, http.client
server, peer, routes = json.load(sys.stdin)
for host, port, digest, leaf in routes:
    with socket.create_connection((server, port), timeout=3) as raw:
        assert raw.getsockname()[0] == peer
        if leaf:
            context = ssl.create_default_context(cafile='/etc/nginx/tls/' + leaf['Chain'])
            conn = context.wrap_socket(raw, server_hostname=host)
            assert hashlib.sha256(conn.getpeercert(True)).hexdigest() == leaf['LeafSha256']
        else:
            conn = raw
        with conn:
            conn.sendall(f'GET /probe HTTP/1.1\\r\\nHost: {host}\\r\\nConnection: close\\r\\n\\r\\n'.encode())
            response = http.client.HTTPResponse(conn)
            response.begin()
            assert response.status == 200 and hashlib.sha256(response.read()).hexdigest() == digest
"""], input=json.dumps([bind_address, peer_address, routes]), text=True, check=True, timeout=24)
        check(f"peer {'HTTPS' if secure else 'HTTP'} {name}:{port}, six independent routes and payload digests")

    def switch_port(port, fetch=fetch, joint=None):
        url, request = reviewed_move('running', port, joint)
        name = joint or policy['First']
        children = Path(f'/proc/{pid}/task/{pid}/children')
        before = set(children.read_text().split())
        assert len(before) == 2
        response = api(url, request)
        assert response['outcome'] == 'verified', response
        assert target.read_bytes() == expected_move(port, name)
        assert target.stat().st_mode & 0o777 == 0o640
        assert service('show','-p','MainPID','--value') == pid
        after = set(children.read_text().split())
        assert len(after) == 2 and before.isdisjoint(after), (before, after)
        for _ in range(3):
            for listener in (18084,18085):
                for host in (policy['First'], policy['Second']):
                    fetch(host, site if port == listener and host == name else control, listener)
                fetch(policy['DefaultHost'], control, listener)
        inode = target.stat().st_ino
        assert api(url, request) == response and target.stat().st_ino == inode
        if joint:
            peer_routes(port, name)
        return response
    if private_network:
        url, stale_address = port_review('running', 18085)
        ip('address', 'del', subnet, 'dev', 'rksite')
        api(url, stale_address, 403)
        ip('address', 'add', subnet, 'dev', 'rksite', *options)
        api(url, stale_address, 403)
        assert target.read_bytes() == original
        peer_routes(18084, policy['First'])
        check('live address loss denied, same operation still denied after address restored')
    if ipv6 or private_network:
        # An extra loopback listener must not be mistaken for the approved socket.
        with socket.socket(socket.AF_INET) as other:
            other.bind(('127.0.0.1', 18085))
            other.listen(1)
            url, rejected = port_review('running', 18085)
            api(url, rejected, 403)
            assert target.read_bytes() == original
        api(url, rejected, 403)
        result = api(route + '/operations/' + rejected['operationId'])
        assert result['outcome'] == 'rejected' and result['switched'] is False and target.read_bytes() == original
        check('extra loopback listener and replay rejected for ' + listen_host)
    moved = switch_port(18085)
    restored = switch_port(18084)
    assert reviewed_move('running', 18085, policy['Second']) is None
    policy['AllowNamePort'] = True
    rules.write_text(json.dumps(policy))
    combined = switch_port(18085, joint=policy['Second'])
    returned = switch_port(18084, joint=policy['First'])
    check('joint name and port opt-in, both directions, six routes and exact configuration')
    check('live listener changed and returned, exact bytes, stable master, six routes and replay checked')
    stop()
    processes = start()
    for response in (first,second,moved,restored,combined,returned):
        assert api(route + '/operations/' + response['operationId']) == response
    assert service('show','-p','MainPID','--value') == pid
    ledger = Path('/var/lib/relaxkonos-nginx-recovery')
    assert ledger.stat().st_mode & 0o777 == 0o700 and not (ledger/'pending').exists()
    assert all(p.stat().st_mode & 0o777 == 0o600 and b'original.example.test' not in p.read_bytes()
               for p in ledger.iterdir())
    check('PAM relogin, Core and Helper restart, encrypted receipt replay and unchanged master')
    key = ledger/'.journal.key'
    key.rename(ledger/'held.key')
    try:
        unknown = api(route + '/operations/' + second['operationId'])
        assert unknown['outcome'] == 'unconfirmed' and not key.exists(), unknown
    finally:
        (ledger/'held.key').rename(key)
    assert api(route + '/operations/' + second['operationId']) == second
    check('missing key reports unconfirmed without silently creating a replacement')

    # Run after the packaged reload command in the private systemd boot. Change
    # the test response only while the candidate listener is on disk.
    drop = Path('/etc/systemd/system/nginx.service.d/interrupt.conf')
    Path('/opt/good-probe').write_bytes(site)
    Path('/opt/response.py').write_text("""from pathlib import Path
candidate = b':18085' in Path('/etc/nginx/conf.d/site.conf').read_bytes()
Path('/var/www/site/probe').write_bytes(b'wrong' if candidate else Path('/opt/good-probe').read_bytes())
with open('/opt/reload-phases', 'a') as f:
    print('candidate' if candidate else 'original', file=f)
""")
    drop.write_text('[Service]\nExecReload=/usr/bin/python3 -I /opt/response.py\n')
    subprocess.run(['systemctl','daemon-reload'], check=True)
    def wrong_body_rollback(fetch, joint=None):
        phases = Path('/opt/reload-phases')
        phases.unlink(missing_ok=True)
        url, rejected = reviewed_move('running', 18085, joint)
        recovery = api(url, rejected)
        assert recovery['outcome'] == 'restored' and recovery['switched'] and recovery['reloadConfirmed']
        assert recovery['probePassed'] is False and recovery['validationPassed'] is True
        assert service('show','-p','MainPID','--value') == pid
        assert target.read_bytes() == original and target.stat().st_mode & 0o777 == 0o640
        for listener in (18084,18085):
            fetch(policy['First'], site if listener == 18084 else control, listener)
            fetch(policy['Second'], control, listener)
            fetch(policy['DefaultHost'], control, listener)
        assert api(url, rejected) == recovery
        assert api(route + '/operations/' + rejected['operationId']) == recovery
        assert phases.read_text().splitlines() == ['candidate','original']
        if joint:
            peer_routes(18084, policy['First'])
        assert not (ledger/'pending').exists()
    wrong_body_rollback(fetch)
    wrong_body_rollback(fetch, policy['Second'])
    check('HTTP joint response failure restored both fields, six routes and exact replay')
    check('incorrect response after live port change caused exact restoration, verified traffic and no duplicate reload')

    # Same fixture with explicit TLS. The two different leaf certificates cover
    # all SNI names, so a valid handshake and the expected body alone are insufficient.
    import ssl
    service('stop')
    stopped_round_trip()
    entry = root/'nginx.conf'
    initial = entry.read_bytes()
    entry.write_bytes(initial.replace(b'access_log off;',
        b"log_format probe '$ssl_session_reused';\n  access_log /var/log/nginx/probe.log probe;"))
    material = root/'tls'
    def pair(name):
        leaf = ssl.PEM_cert_to_DER_cert((material/f'{name}.pem').read_text())
        return dict(Chain=f'{name}.pem', Key=f'{name}.key', LeafSha256=hashlib.sha256(leaf).hexdigest())
    def secure(data, name):
        directives = (f'  ssl_certificate /etc/nginx/tls/{name}.pem;\n'
                      f'  ssl_certificate_key /etc/nginx/tls/{name}.key;\n').encode()
        return data.replace(b':18084;', b':18084 ssl;').replace(b':18085;', b':18085 ssl;').replace(
            b'  root ', directives + b'  root ')
    selected_pair = 'Site'
    def https(host, body, port):
        expected = policy['Tls'][selected_pair if body == site else 'Control']
        context = ssl.create_default_context(cafile=str(material/expected['Chain']))
        with socket.create_connection((bind_address,port),timeout=4) as raw, \
                context.wrap_socket(raw,server_hostname=host) as connection:
            assert hashlib.sha256(connection.getpeercert(True)).hexdigest() == expected['LeafSha256']
            connection.sendall(f'GET /probe HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n\r\n'.encode())
            result = http.client.HTTPResponse(connection)
            result.begin()
            assert result.status == 200 and result.read() == body
    plain, fallback = original, default.read_bytes()
    original = secure(plain, 'site')
    target.write_bytes(original)
    default.write_bytes(secure(fallback, 'control'))
    review('stopped', policy['Second'], False)
    rules.write_text(json.dumps({k:v for k,v in policy.items() if k != 'Tls'}))
    review('stopped', policy['Second'], False)
    for name, invalid in [('unrelated',pair('unrelated')), ('site',dict(pair('site'),LeafSha256='0'*64))]:
        target.write_bytes(secure(plain, name))
        policy['Tls'] = dict(Site=invalid, Control=pair('control'), Alternate=None)
        rules.write_text(json.dumps(policy))
        review('stopped', policy['Second'], False)
    policy['Tls']['Site'] = pair('site')
    rules.write_text(json.dumps(policy))
    private = material/'site.key'
    private.chmod(0o640)
    review('stopped', policy['Second'], False)
    private.chmod(0o600)
    held = private.rename(material/'held.key')
    private.symlink_to(held)
    review('stopped', policy['Second'], False)
    private.unlink()
    private.write_bytes((material/'control.key').read_bytes())
    private.chmod(0o600)
    review('stopped', policy['Second'], False)
    held.replace(private)
    endpoint, stale = review('stopped', policy['Second'])
    snapshot = api(endpoint)
    assert all(row['explicitTls'] for row in snapshot['items'])
    for sensitive in ('/etc/nginx/tls', 'site.key', 'PRIVATE KEY', pair('site')['LeafSha256']):
        assert sensitive not in json.dumps([snapshot, stale])
    held.write_bytes(private.read_bytes())
    held.chmod(0o600)
    held.replace(private)
    api(endpoint, stale, 409)
    assert target.read_bytes() == original
    check('TLS requires explicit policy, matching SAN, leaf, protected key and original file identity')
    stopped_round_trip()
    publish('stopped', policy['Second'])
    assert service('show','-p','ActiveState','--value') == 'inactive'
    service('start')
    pid = service('show','-p','MainPID','--value')
    https(policy['Second'], site, 18084)
    # Disk now points at a different valid pair. Serving the old leaf must block the write.
    saved = target.read_bytes()
    target.write_bytes(saved.replace(b'/tls/site.', b'/tls/control.'))
    policy['Tls']['Site'] = pair('control')
    rules.write_text(json.dumps(policy))
    endpoint, rejected = review('running', policy['First'])
    api(endpoint, rejected, 422)
    assert target.read_bytes() == saved.replace(b'/tls/site.', b'/tls/control.')
    target.write_bytes(saved)
    policy['Tls']['Site'] = pair('site')
    rules.write_text(json.dumps(policy))
    publish('running', policy['First'])
    https(policy['First'], site, 18084)
    https(policy['Second'], control, 18084)
    check('TLS stopped and running rename, same-body wrong live certificate blocked before exchange')
    wrong_body_rollback(https)
    wrong_body_rollback(https, policy['Second'])
    check('HTTPS joint response failure restored both fields, six SNI routes and exact replay')
    check('TLS response mismatch after reload restored the original listener and six SNI routes')
    # Remove fault injection before verifying the successful round trip.
    drop.unlink()
    subprocess.run(['systemctl','daemon-reload'], check=True)
    switch_port(18085, https)
    switch_port(18084, https)
    for port, name in [(18085, policy['Second']), (18084, policy['First'])]:
        result = switch_port(port, https, name)
        assert result['reloadConfirmed'] and result['probePassed']
        check(f"HTTPS joint {result['operationId']}, six SNI fingerprints and bodies, exact bytes and replay")
    handshakes = Path('/var/log/nginx/probe.log').read_text().splitlines()
    assert len(handshakes) >= 36 and set(handshakes) == {'.'}, 'expected fresh TLS handshakes'
    assert not any(Path('/run').glob('nginx-check-*'))
    check('HTTPS both port changes preserved TLS directives, same master, six SNI leaf and body checks, replay')
    def certificate_review(slot, offered=True, state='running'):
        endpoint = discover(state)
        snapshot = api(endpoint)
        fallback, row = snapshot['items']
        def allows(item):
            return any(a['action'] == 'previewCertificate' and a['availability'] == 'allowed' for a in item['actions'])
        assert not allows(fallback) and fallback['certificate'] is None
        assert allows(row) == offered and (row['certificate'] is not None) == offered
        if not offered:
            return
        field = row['certificate']
        assert not field['isIncluded'] and not field['isInherited']
        assert field['value'] == ('primary' if slot == 'alternate' else 'alternate')
        patch = dict(kind='certificate', fieldRef=field['fieldRef'], certificateSlot=slot)
        change = dict(kind='update', siteRef=row['siteRef'], expectedRevision=snapshot['revision'], changes=[patch])
        preview_url = endpoint + '/preview'
        for bad in (dict(patch, certificateSlot='/etc/nginx/tls/site.pem'), dict(patch, name=policy['First'])):
            api(preview_url, dict(change, changes=[bad]), 400)
        for bad in (dict(patch, fieldRef=row['listeners'][0]['fieldRef']), dict(patch, certificateSlot=field['value'])):
            api(preview_url, dict(change, changes=[bad]), 409)
        api(preview_url, dict(change, siteRef=fallback['siteRef']), 409)
        review = api(preview_url, change)
        assert review['requiresReload'] == (state == 'running') and review['differences'] == [
            dict(field='Certificate', before=field['value'], after=slot, redacted=False)]
        wire = json.dumps([snapshot, review])
        for x in ('/etc/nginx/tls/', 'PRIVATE KEY', 'alternate.key', pair('alternate')['LeafSha256'], pair('site')['LeafSha256']):
            assert x not in wire
        return endpoint, dict(operationId=str(uuid.uuid4()), reviewId=review['reviewId'], intent=change)

    def switch_certificate(slot):
        nonlocal selected_pair
        url, request = certificate_review(slot)
        result = api(url, request)
        assert result['outcome'] == 'verified' and result['probePassed'] and result['reloadConfirmed'], result
        selected_pair = 'Alternate' if slot == 'alternate' else 'Site'
        expected_config = original if slot == 'primary' else original.replace(b'/tls/site.', b'/tls/alternate.')
        assert target.read_bytes() == expected_config and target.stat().st_mode & 0o777 == 0o640
        assert service('show','-p','MainPID','--value') == pid
        for listener in (18084,18085):
            https(policy['First'], site if listener == 18084 else control, listener)
            https(policy['Second'], control, listener)
            https(policy['DefaultHost'], control, listener)
        inode = target.stat().st_ino
        assert api(url, request) == result and target.stat().st_ino == inode
        assert api(route + '/operations/' + request['operationId']) == result
        check('TLS certificate ' + slot + ' and six SNI routes verified, receipt ' + request['operationId'])

    certificate_interrupt = Path('/opt/nginx-certificate-interrupt').is_file()
    if certificate_interrupt:
        certificate_review('alternate', False)
        for invalid in (pair('site'), pair('control'), pair('unrelated'), dict(pair('alternate'), Key='site.key')):
            policy['Tls']['Alternate'] = invalid
            rules.write_text(json.dumps(policy))
            certificate_review('alternate', False)
        policy['Tls']['Alternate'] = pair('alternate')
        rules.write_text(json.dumps(policy))
        url, stale = certificate_review('alternate')
        inactive_key = material/'alternate.key'
        held.write_bytes(inactive_key.read_bytes())
        held.chmod(0o600)
        held.replace(inactive_key)
        # The field reference binds both slots. Replacing the inactive key revokes the grant.
        api(url, stale, 403)
        assert target.read_bytes() == original
        check('TLS replacement refused unapproved pairs and stale inactive key before exchange')
        protected = {p: (p.stat().st_ino, hashlib.sha256(p.read_bytes()).digest()) for p in material.iterdir()}
        switch_certificate('alternate')
        switch_certificate('primary')
        assert protected == {p: (p.stat().st_ino, hashlib.sha256(p.read_bytes()).digest()) for p in material.iterdir()}
        assert set(Path('/var/log/nginx/probe.log').read_text().splitlines()) == {'.'}
        check('TLS replacement preserved all key and chain files, fresh handshakes only')
    if Path('/opt/nginx-clients').is_dir():
        import runpy
        policy['Tls']['Alternate'] = pair('alternate')
        rules.write_text(json.dumps(policy))
        def verify_client(port):
            nonlocal selected_pair
            selected_pair = 'Alternate' if port == 18085 else 'Site'
            assert service('show','-p','MainPID','--value') == pid
            expected = original.replace(f'{listen_host}:18084'.encode(), f'{listen_host}:{port}'.encode())
            if port == 18085:
                expected = expected.replace(b'/tls/site.', b'/tls/alternate.')
            name = policy['Second'] if private_network and port == 18085 else policy['First']
            expected = expected.replace(policy['First'].encode(), name.encode())
            assert target.read_bytes() == expected
            for listener in (18084, 18085):
                for host in (policy['First'], policy['Second'], policy['DefaultHost']):
                    https(host, site if port == listener and host == name else control, listener)
            peer_routes(port, name, selected_pair)
            check(f'client handoff: exact bytes, stable master and six TLS routes, {name} on {listen_host}:{port}')
        runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](password, verify_client)
        return
    # Exercise both interrupted publication and interrupted compensation on the selected transport.
    secure_interrupt = Path('/opt/nginx-https-interrupt').exists()
    if secure_interrupt:
        probe = https
        tls_files = {p: (p.stat().st_ino, hashlib.sha256(p.read_bytes()).digest()) for p in material.iterdir()}
    else:
        probe = fetch
        service('stop')
        entry.write_bytes(initial)
        original = plain
        target.write_bytes(original)
        default.write_bytes(fallback)
        policy['Tls'] = None
        rules.write_text(json.dumps(policy))
        service('start')
        pid = service('show','-p','MainPID','--value')

    import threading
    import fcntl
    response_codes = []

    def begin_publish(url, request):
        def publish_in_background():
            client = http.client.HTTPConnection('127.0.0.1',15514,timeout=40)
            try:
                client.request('POST','/api/v1.0/' + url, json.dumps(request),
                               {'Authorization':'Bearer ' + token, 'Content-Type':'application/json'})
                response = client.getresponse()
                response.read()
                response_codes.append(response.status)
            finally:
                client.close()
        response_codes.clear()
        thread = threading.Thread(target=publish_in_background)
        thread.start()
        return thread

    def interrupt(thread):
        global processes
        core,daemon = processes
        daemon.kill()
        daemon.wait(timeout=8)
        thread.join(timeout=45)
        assert not thread.is_alive() and response_codes == [502], response_codes
        assert (ledger/'pending').is_file()
        assert b'original.example.test' not in (ledger/'pending').read_bytes()
        core.terminate()
        core.wait(timeout=15)
        ipc.unlink(missing_ok=True)
        processes = start()

    def reconcile(*args, code=0):
        run = subprocess.run([helper,'--nginx-reconcile',*args], capture_output=True, text=True, timeout=50)
        assert run.returncode == code and not run.stderr, (args[-1], run.returncode, code)
        return run.stdout.strip()

    for reverting in (False, True):
        # Leave a deterministic window between the distribution reload and systemctl returning.
        if reverting:
            Path('/opt/fail-candidate.py').write_text('''from pathlib import Path
import time
needle = b'/tls/alternate.' if Path('/opt/nginx-certificate-interrupt').exists() else b'changed.example.test'
changed = needle in Path('/etc/nginx/conf.d/site.conf').read_bytes()
Path('/var/www/site/probe').write_bytes(b'wrong' if changed else Path('/opt/good-probe').read_bytes())
if not changed:
    time.sleep(5)
''')
            drop.write_text('[Service]\nExecReload=/usr/bin/python3 -I /opt/fail-candidate.py\n')
        else:
            drop.write_text('[Service]\nExecReload=/usr/bin/sleep 5\n')
        subprocess.run(['systemctl','daemon-reload'], check=True)
        url, request = certificate_review('alternate') if certificate_interrupt else review('running',policy['Second'])
        operation = request['operationId']
        expected = 'original' if reverting else 'candidate'
        active, inactive = (policy['First'],policy['Second']) if reverting or certificate_interrupt else (policy['Second'],policy['First'])
        if certificate_interrupt:
            selected_pair = 'Site' if reverting else 'Alternate'
        evidence = ledger/(uuid.UUID(operation).hex + ('.restored' if reverting else '.candidate'))
        thread = begin_publish(url, request)
        for _ in range(500):
            if (ledger/'pending').is_file() and evidence.is_file():
                try:
                    probe(active, site, 18084)
                    probe(inactive, control, 18084)
                    break
                except (AssertionError, ssl.SSLCertVerificationError):
                    pass
            time.sleep(.05)
        else:
            raise AssertionError('no reload window')
        children = Path(f'/proc/{pid}/task/{pid}/children')
        daemon_workers = set(children.read_text().split())
        interrupt(thread)
        for _ in range(100):
            if service('show','-p','ActiveState','--value') == 'active':
                break
            time.sleep(.1)
        uncertain = api(route + '/operations/' + request['operationId'])
        assert uncertain['outcome'] == 'recoveryRequired' and uncertain['switched'] is None
        inode = target.stat().st_ino
        again, replacement = review('running',inactive)
        assert api(url, request) == uncertain
        api(url, dict(request, reviewId='nr_' + '0'*80), 409)
        api(again, replacement, 409)
        blocked_url = route + '/operations/' + replacement['operationId']
        blocked = api(blocked_url)
        assert blocked['outcome'] == 'conflict' and blocked['switched'] is False
        assert blocked['operationId'] == replacement['operationId']
        assert api(route + '/operations/' + operation) == uncertain
        assert target.stat().st_ino == inode and (ledger/'pending').is_file()
        for port in (18084, 18085):
            probe(inactive, control, port)
            probe(active, site if port == 18084 else control, port)
            probe(policy['DefaultHost'], control, port)
        assert service('show','-p','MainPID','--value') == pid
        workers = set(children.read_text().split())
        assert len(workers) == 2 and workers.issubset(daemon_workers)
        assert api(route + '/operations/' + request['operationId']) == uncertain
        if secure_interrupt:
            pending = (ledger/'pending').read_bytes()
            assert b'/etc/nginx/tls/' not in pending and b'PRIVATE KEY' not in pending
            assert all(pair['LeafSha256'].encode() not in pending for pair in policy['Tls'].values() if pair)
            assert tls_files == {p: (p.stat().st_ino, hashlib.sha256(p.read_bytes()).digest()) for p in material.iterdir()}
            check('HTTPS Helper SIGKILL: pending encrypted, six SNI routes and key files intact, new change blocked')
        else:
            check('HTTP Helper SIGKILL: pending encrypted, six routes intact, new change blocked')

        assert reconcile('pending') == operation
        reconcile(operation, 'unexpected', code=64)
        reconcile(str(uuid.uuid4()), expected, code=78)
        reconcile(operation, 'candidate' if reverting else 'original', code=78)
        key.rename(ledger/'held.key')
        try:
            reconcile(operation, expected, code=78)
            assert not key.exists()
        finally:
            (ledger/'held.key').rename(key)
        witness = ledger/(uuid.UUID(operation).hex + ('.restored' if reverting else '.candidate'))
        witness.rename(ledger/'held')
        try:
            reconcile(operation, expected, code=78)
        finally:
            (ledger/'held').rename(witness)
        # A correct disk image without live traffic proof must not retire the pending record.
        Path('/var/www/site/probe').write_bytes(b'wrong')
        reconcile(operation, expected, code=78)
        Path('/var/www/site/probe').write_bytes(site)
        assert api(route + '/operations/' + operation) == uncertain
        assert (ledger/'pending').exists() and target.stat().st_ino == inode
        reconcile(operation, expected)
        result = api(route + '/operations/' + operation)
        assert result['outcome'] == 'reconciled' + expected.title() and result['validationPassed'] is True
        assert result['switched'] is None and result['reloadConfirmed'] is None and result['probePassed'] is True
        assert result['operationId'] == operation and result['refreshRequired'] is True
        assert not (ledger/'pending').exists() and not (ledger/(uuid.UUID(operation).hex + '.restored')).exists()
        assert not (ledger/(uuid.UUID(operation).hex + '.candidate')).exists()
        reconcile('pending', code=66)
        reconcile(operation, expected)
        reconcile(operation, 'candidate' if reverting else 'original', code=78)
        assert api(route + '/operations/' + operation) == result
        # The previously refused intent is still within its review window. Replaying
        # it after the barrier clears must never create an exchange or a new reload.
        assert api(url, request) == result
        api(again, replacement, 409)
        assert api(blocked_url) == blocked
        assert target.stat().st_ino == inode and set(children.read_text().split()) == workers
        assert service('show','-p','MainPID','--value') == pid
        drop.unlink()
        subprocess.run(['systemctl','daemon-reload'], check=True)
        if certificate_interrupt:
            assert target.read_bytes() == (original if reverting else original.replace(b'/tls/site.', b'/tls/alternate.'))
            if reverting:
                switch_certificate('alternate')
            switch_certificate('primary')
        else:
            publish('running', inactive)
            if reverting:
                publish('running', policy['First'])
        assert api(route + '/operations/' + operation) == result
        assert api(blocked_url) == blocked
        check(f'{expected} confirmed only with durable evidence and matching routes, no redispatch, fresh publication allowed, operation {operation}')
        check('blocked operation retained its separate conflict receipt across reconciliation and fresh publication')

    # The exchange record is closed before a second sandbox validation. Kill the
    # disposable daemon in this window, with the actual service still stopped.
    service('stop')
    for drift in (False, True):
        if certificate_interrupt:
            url, request = certificate_review('alternate', state='stopped')
            stopped_candidate = original.replace(b'/tls/site.', b'/tls/alternate.')
        else:
            url, request = review('stopped', policy['Second'])
            stopped_candidate = original.replace(policy['First'].encode(), policy['Second'].encode())
        operation = request['operationId']
        evidence = ledger/(uuid.UUID(operation).hex + '.candidate')
        thread = begin_publish(url, request)
        for _ in range(10000):
            if evidence.exists():
                with evidence.open('rb') as proof:
                    try:
                        fcntl.flock(proof, fcntl.LOCK_SH | fcntl.LOCK_NB)
                        if len(proof.read(29)) == 29:
                            break
                    except BlockingIOError:
                        pass
            time.sleep(.001)
        else:
            raise AssertionError('no stopped exchange window')
        interrupt(thread)
        assert reconcile('pending') == operation
        assert api(route + '/operations/' + operation)['outcome'] == 'recoveryRequired'
        assert service('show','-p','ActiveState','--value') == 'inactive'
        assert target.read_bytes() == stopped_candidate
        if drift:
            # Substitute a byte-identical, mode-identical file. The proof of the old inode cannot authorize this one.
            old = target.stat().st_ino
            other = target.with_suffix('.new')
            other.write_bytes(target.read_bytes())
            other.chmod(0o640)
            other.replace(target)
            assert target.stat().st_ino != old
            reconcile(operation, 'candidate', code=78)
            assert reconcile('pending') == operation
            assert api(route + '/operations/' + operation)['outcome'] == 'recoveryRequired'
            check('byte-identical target replacement retained pending evidence and blocked reconciliation')
        else:
            reconcile(operation, 'candidate')
            result = api(route + '/operations/' + operation)
            assert result['outcome'] == 'reconciledCandidate' and result['validationPassed'] is True
            assert all(result[key] is None for key in ('switched','reloadConfirmed','probePassed'))
            assert not (ledger/'pending').exists() and not evidence.exists()
            assert service('show','-p','ActiveState','--value') == 'inactive'
            if certificate_interrupt:
                url, restore = certificate_review('primary', state='stopped')
                restored = api(url, restore)
                assert restored['outcome'] == 'diskVerified' and restored['validationPassed'] is True
                assert restored['probePassed'] is None and restored['reloadConfirmed'] is None
                assert api(route + '/operations/' + restore['operationId']) == restored
                assert api(route + '/operations/' + operation) == result and target.read_bytes() == original
                assert service('show','-p','ActiveState','--value') == 'inactive'
                check('stopped certificate reconciled and primary restored without reload, pending operation ' + operation)
            else:
                publish('stopped', policy['First'])
            check('stopped exchange confirmed from disk, no traffic or reload claim, subsequent edit allowed')


with open('/opt/private.log', 'xb') as log:
    os.fchmod(log.fileno(), 0o600)
    processes = start()
    check('private system boot, non-root Core, PAM and Helper socket')
    expiry = Path('/opt/certificate-expiry-systemd-live.py')
    if expiry.is_file():
        exec(compile(expiry.read_bytes(), expiry.name, 'exec'))
        stop()
        check('systemd expiry acceptance')
        raise SystemExit(0)
    if terminal_alert:
        exec(compile(Path('/opt/terminal-alert-systemd-live.py').read_bytes(), 'terminal-alert-systemd-live.py', 'exec'))
        stop()
        check('systemd terminal acceptance')
        raise SystemExit(0)
    if docker_alert:
        test = Path('/opt/docker-api-systemd-live.py' if docker_api else '/opt/docker-alert-systemd-live.py')
        exec(compile(test.read_bytes(), test.name, 'exec'))
        stop()
        check('systemd docker acceptance')
        raise SystemExit(0)
    if Path('/opt/identity-systemd-live.py').is_file():
        exec(compile(Path('/opt/identity-systemd-live.py').read_bytes(), 'identity-systemd-live.py', 'exec'))
        stop()
        check('systemd identity acceptance')
        raise SystemExit(0)
    if database_fixture:
        exec(compile(Path('/opt/database-systemd-live.py').read_bytes(), 'database-systemd-live.py', 'exec'))
        stop()
        check('systemd database acceptance')
        raise SystemExit(0)
    if Path('/opt/tunnel-removal-live.py').exists():
        exec(compile(Path('/opt/tunnel-removal-live.py').read_bytes(), 'tunnel-removal-live.py', 'exec'))
        check('systemd tunnel-removal acceptance')
        raise SystemExit(0)
    if Path('/opt/tunnel-clients').exists():
        import runpy
        import sqlite3
        # Save only the configuration. No FRP software is installed or launched.
        saved = api('tunnels/frps', dict(confirmed=True, bindAddress='127.0.0.1', bindPort=17000,
            allowPorts=[dict(start=18084, end=18085)], forceTls=True, token=secrets.token_hex(16),
            dashboardEnabled=True, dashboardAddress='127.0.0.1', dashboardPort=17500, dashboardUser='fixture',
            dashboardPassword=secrets.token_hex(24), expectedRevision=0), method='PUT')
        assert saved['revision'] == 1 and saved['tokenConfigured'] and saved['dashboardPasswordConfigured']
        stored = (data/'runtimes/frp/frps/config.json').read_bytes()
        assert saved['token'].encode() not in stored and saved['dashboardPassword'].encode() not in stored
        snapshots = []
        def verify_profile(port):
            # The fixture login lost control to the desktop before this first check.
            overview = api('tunnels/frps')
            assert overview['tokenConfigured'] and overview['dashboardPasswordConfigured']
            assert overview.get('token') is None and overview.get('dashboardPassword') is None
            api('tunnels/frps/editor', expected=403)
            with sqlite3.connect('file:' + str(data/'identity.db') + '?mode=ro', uri=True) as db:
                (identity, current, revision, protected), = db.execute(
                    "SELECT p.Id,p.Port,p.Revision,s.ProtectedValue FROM tunnel_server_profiles p "
                    "JOIN tunnel_secrets s ON s.ServerProfileId=p.Id WHERE p.Name='handoff' AND s.Purpose='token'")
                writes, = db.execute("SELECT COUNT(*) FROM tunnel_audit_entries WHERE TargetId=? "
                                     "AND Action='profile.token.write' AND Result='succeeded'", (identity,)).fetchone()
                edits, = db.execute("SELECT COUNT(*) FROM tunnel_audit_entries WHERE Action='frps.token.read' "
                                    "AND Result='succeeded'").fetchone()
                removals, = db.execute("SELECT COUNT(DISTINCT r.DefinitionId) FROM tunnel_removal_receipts r "
                                        "JOIN tunnel_audit_entries a ON a.TargetId=r.DefinitionId "
                                        "WHERE a.Action='tunnel.delete' AND a.Result='succeeded' AND r.Revision=1").fetchone()
                assert removals == (1 if not snapshots else 2)
                assert db.execute("SELECT COUNT(*) FROM tunnel_removal_receipts").fetchone() == (removals,)
                assert db.execute("SELECT COUNT(*) FROM tunnel_definitions").fetchone() == (2-removals,)
                assert db.execute("SELECT COUNT(*) FROM tunnel_profile_removal_receipts").fetchone() == (removals,)
                assert db.execute("SELECT COUNT(DISTINCT r.ProfileId) FROM tunnel_profile_removal_receipts r "
                                  "JOIN tunnel_audit_entries a ON a.TargetId=r.ProfileId "
                                  "WHERE a.Action='profile.delete' AND a.Result='succeeded' "
                                  "AND NOT EXISTS(SELECT 1 FROM tunnel_secrets s WHERE s.ServerProfileId=r.ProfileId) "
                                  "AND NOT EXISTS(SELECT 1 FROM tunnel_server_profiles p WHERE p.Id=r.ProfileId)").fetchone() == (removals,)
            check(f'{removals} audited profile removals without retained encrypted values')
            check(f'{removals} distinct audited tunnel removals, {2-removals} drafts remain')
            assert edits == (1 if snapshots else 0)
            check(f'FRPS observer saw only credential flags, {edits} authorized editor reads')
            assert current == port and writes == (1 if not snapshots else 2)
            assert revision == (2 if not snapshots else 4)
            check(f'profile revision {revision}, audited rotations {writes}')
            assert len(protected) > 36
            if snapshots:
                assert snapshots[0][0] == identity and protected != snapshots[0][1]
            if len(snapshots) == 2:
                assert snapshots[1][1] == protected
            snapshots.append((identity, protected))
            check(f'tunnel draft revision {revision}, port {port}, {writes} audited credential writes')
        runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](password, verify_profile)
        assert len(snapshots) == 3
        stop()
        check('systemd tunnels acceptance')
        raise SystemExit(0)
    if transfer:
        exec(compile(Path('/opt/transfer-systemd-live.py').read_bytes(), 'transfer-systemd-live.py', 'exec'))
        stop()
        check('systemd transfer acceptance')
        raise SystemExit(0)
    if Path('/opt/frp-systemd-live.py').is_file():
        exec(compile(Path('/opt/frp-systemd-live.py').read_bytes(), '/opt/frp-systemd-live.py', 'exec'))
        stop()
        check('systemd frp acceptance')
        raise SystemExit(0)
    if subscription:
        exec(compile(Path('/opt/subscription-systemd-live.py').read_bytes(), '/opt/subscription-systemd-live.py', 'exec'))
        stop()
        check('systemd subscription acceptance')
        raise SystemExit(0)
    if ufw:
        exec(compile(Path('/opt/ufw-systemd-live.py').read_bytes(), '/opt/ufw-systemd-live.py', 'exec'))
        stop()
        check('systemd ufw acceptance')
        raise SystemExit(0)
    if samba:
        exec(compile(Path('/opt/samba-systemd-live.py').read_bytes(), 'samba-systemd-live.py', 'exec'))
        stop()
        check('systemd samba acceptance')
        raise SystemExit(0)
    if nginx:
        verify_nginx()
        stop()
        check('systemd nginx acceptance')
        raise SystemExit(0)
    change = prepare(12345, 12346, False)
    api(route + 'listener/apply', dict(change, confirmed=False), 400)
    stopped = apply(change, 'configurationOnly')
    assert controller('show', '-p', 'ActiveState', '--value') == 'inactive'
    api(route + 'listener/apply', change, 409)
    check('stopped conditional publication, explicit confirmation and stale rejection')
    controller('start')
    pid = controller('show', '-p', 'MainPID', '--value')
    assert int(pid) > 1
    blocked = prepare(12346, 12347, True)
    refusal = apply(blocked, 'invalid')
    assert Path('/etc/squid/squid.conf').read_text().startswith('http_port 127.0.0.1:12346\n')
    check('missing probe consent prevents online write')
    Path('/etc/squid/relaxkonos-probe.enabled').write_text('loopback 18081 18082 18083\n')
    assert apply(blocked, 'invalid') == refusal
    change = prepare(12346, 12345, True)
    receipt = apply(change, 'verified')
    assert controller('show', '-p', 'MainPID', '--value') == pid
    with socket.create_connection(('127.0.0.1', 12345), 2):
        pass
    with socket.socket() as old:
        assert old.connect_ex(('127.0.0.1', 12346)) != 0
    check('systemctl reload, new listener, old port closed, same master and witnessed 200/403')
    stop()
    processes = start()
    for item in (stopped, refusal, receipt):
        assert api(route + 'listener/receipt', dict(operationId=item['operationId'])) == item
    assert controller('show', '-p', 'MainPID', '--value') == pid
    assert api(route + 'status')['recovery']['listener'] == 'missing'
    ledger = Path('/var/lib/relaxkonos-squid-recovery')
    assert ledger.stat().st_mode & 0o777 == 0o700
    assert all(p.stat().st_mode & 0o777 == 0o600 for p in ledger.iterdir())
    key = ledger / '.journal.key'
    key.rename(ledger / 'held.key')
    try:
        assert api(route + 'status')['recovery']['listener'] == 'unknown'
        assert api(route + 'listener/receipt',dict(operationId=receipt['operationId']))['result']['outcome'] == 'reconcile'
        assert not key.exists()
    finally:
        (ledger / 'held.key').rename(key)
    assert api(route + 'listener/receipt',dict(operationId=receipt['operationId'])) == receipt
    check('missing key prevents positive receipt or silent reinitialization')
    check('receipt lookup across Core and Helper restart and new login')

    if Path('/opt/nginx-clients').is_dir():
        import runpy
        def verify_listener(port):
            assert Path('/etc/squid/squid.conf').read_text().startswith(f'http_port 127.0.0.1:{port}\n')
            assert controller('show', '-p', 'MainPID', '--value') == pid
            with socket.create_connection(('127.0.0.1', port), 2):
                pass
            for unused in {12345, 18084, 18085, 18086} - {port}:
                with socket.socket() as old:
                    assert old.connect_ex(('127.0.0.1', unused)) != 0
            check(f'Squid client port {port}, prior ports closed, same master')
        runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](password, verify_listener)
        stop()
        check('systemd squid acceptance')
        raise SystemExit(0)

    # Stop the isolated writer only after the new configuration is visible,
    # before validation/reload. A fresh session must never infer a successful
    # publication from the on-disk candidate alone.
    from concurrent.futures import ThreadPoolExecutor
    entry = Path('/etc/squid/squid.conf')
    pending = ledger/'pending'
    def reconcile(*args, code=0, user=0):
        run = subprocess.run([helper, '--squid-reconcile', *args], capture_output=True, text=True,
                             user=user, group=user, extra_groups=[], timeout=70)
        assert run.returncode == code and not run.stderr, (args[-1], run.returncode, code)
        return run.stdout.strip()

    for decision in ('original', 'candidate'):
        assert not pending.exists()
        next_change = prepare(12345, 12347, True)
        interrupted_id = str(uuid.UUID(next_change['report']['validationId'][:32]))
        original = entry.read_bytes()
        candidate = original.replace(b':12345\n', b':12347\n', 1)
        assert candidate != original
        core, daemon = processes
        with ThreadPoolExecutor(max_workers=1) as worker:
            reply = worker.submit(api, route + 'listener/apply', next_change, 503)
            until = time.monotonic() + 25
            while not reply.done() and time.monotonic() < until and entry.read_bytes() != candidate:
                time.sleep(.001)
            assert not reply.done() and entry.read_bytes() == candidate
            daemon.kill()
            daemon.wait(timeout=8)
            reply.result(timeout=42)
        image = pending.read_bytes()
        assert image and b'http_port' not in image and b'squid.conf' not in image
        assert pending.stat().st_mode & 0o777 == 0o600
        core.terminate()
        core.wait(timeout=15)
        ipc.unlink(missing_ok=True)
        processes = start()
        assert api(route + 'status')['recovery']['listener'] == 'present'
        uncertain = api(route + 'listener/receipt', dict(operationId=interrupted_id))
        assert uncertain['result']['outcome'] == 'reconcile' and uncertain['operationId'] == interrupted_id
        assert controller('show', '-p', 'MainPID', '--value') == pid
        with socket.create_connection(('127.0.0.1', 12345), 2):
            pass
        with socket.socket() as inactive:
            assert inactive.connect_ex(('127.0.0.1', 12347)) != 0
        check('Squid Helper SIGKILL after switch: protected pending image, old listener alive, no false receipt')
        other = prepare(12347, 12348, True)
        apply(other, 'reconcile')
        assert pending.read_bytes() == image and entry.read_bytes() == candidate
        assert api(route + 'listener/receipt', dict(operationId=interrupted_id)) == uncertain
        assert api(route + 'listener/receipt', dict(operationId=receipt['operationId'])) == receipt
        check('Squid restart: pending listener blocks another publication and preserves both receipts')
        assert reconcile('pending') == interrupted_id
        reconcile('pending', user=1101, code=77)
        reconcile(str(uuid.uuid4()), decision, code=66)
        reconcile(interrupted_id, 'original', code=66)
        reconcile(interrupted_id, 'candidate', code=66)
        assert pending.read_bytes() == image and entry.read_bytes() == candidate
        if decision == 'original':
            entry.write_bytes(original)
            expected = dict(commit='restored', outcome='reconciledOriginal')
        else:
            # The administrator reloads Squid. The recovery command itself
            # must never do so, including when the candidate matches on disk.
            controller('reload')
            # systemctl returns after signalling the master. Wait for the
            # worker to switch listeners before asking for traffic evidence.
            until = time.monotonic() + 15
            while True:
                try:
                    with socket.create_connection(('127.0.0.1', 12347), 1):
                        break
                except ConnectionRefusedError:
                    if time.monotonic() >= until:
                        raise
                    time.sleep(.1)
            with socket.socket() as old:
                assert old.connect_ex(('127.0.0.1', 12345)) != 0
            expected = dict(commit='published', outcome='reconciledCandidate')
        before = entry.stat()
        reconcile(interrupted_id, decision)
        assert not pending.exists()
        reconcile('pending', code=66)
        reconcile(interrupted_id, decision)
        reconcile(interrupted_id, 'original' if decision == 'candidate' else 'candidate', code=66)
        assert entry.stat().st_mtime_ns == before.st_mtime_ns and entry.stat().st_ino == before.st_ino
        assert controller('show', '-p', 'MainPID', '--value') == pid
        assert api(route + 'status')['recovery']['listener'] == 'missing'
        assert api(route + 'listener/receipt', dict(operationId=interrupted_id))['result'] == expected
        check('Squid ' + decision + ': root-only reconciliation, wrong state refused, exact receipt and idempotent retry')
    followup = apply(prepare(12347, 12345, True), 'verified')
    assert controller('show', '-p', 'MainPID', '--value') == pid
    stop()
    processes = start()
    for prior in (receipt, followup):
        assert api(route + 'listener/receipt', dict(operationId=prior['operationId'])) == prior
    assert api(route + 'listener/receipt', dict(operationId=interrupted_id))['result'] == expected
    check('Squid fresh publication verified after reconciliation, candidate receipt survives another restart')
    stop()
    check('systemd squid acceptance')
