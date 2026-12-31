"""Exercise the production FRP helper and local maintenance in the private boot only."""
import hashlib
import re

assert {i[1] for i in socket.if_nameindex()} == {'lo'}
parent = Path('/var/lib/relaxkonos-components')
assert not parent.exists()
frp = parent/'frp'
intent = parent/'frp-removal.json'
runner = ['/usr/bin/dotnet', '/opt/frp/IndependentServices.Acceptance.dll']
units = Path('/etc/systemd/system')


def invoke(action):
    result = subprocess.run([*runner, action, '--confirm-isolated-host'], stdout=log, stderr=subprocess.PIPE,
                            timeout=45, text=True)
    assert result.returncode == 0, (action, result.returncode, re.findall(r'ManagedRuntime/\w+/\w+: \w+', result.stderr))


def service(key):
    return 'relaxkonos-' + key + '.service'


def state(key, field):
    return subprocess.check_output(['systemctl', 'show', service(key), '-p', field, '--value'], text=True).strip()


def maintenance(expected):
    command = [server/'RelaxKonOS.Server', '--contentRoot', server, '--maintenance=remove-managed-components',
               '--maintenanceDataRoot', '/opt/installation', '--maintenanceComponents', 'frp']
    result = subprocess.run(command, env=env, cwd=server, timeout=45, stdout=log, stderr=log)
    if result.returncode != expected:
        stack = Path('/opt/private.log').read_text(errors='replace')
        print('problem', json.loads(Path('/opt/installation/server/deployment/component-cleanup.json').read_bytes())['Components'][0]['ProblemCode'])
        print('units', [(state(k,'LoadState'), state(k,'ActiveState')) for k in keys])
        print('intent', intent.exists(), 'root', frp.exists())
        print(re.findall(r'[A-Za-z.]+Exception\b', stack)[-8:])
        print(re.findall(r'at (RelaxKonOS\.[\w.+<>]+)\(', stack)[-10:])
    assert result.returncode == expected, (result.returncode, expected)
    receipt = json.loads(Path('/opt/installation/server/deployment/component-cleanup.json').read_bytes())
    assert receipt['Succeeded'] == (expected == 0)
    item, = receipt['Components']
    assert item['Component'] == 'frp' and item['Succeeded'] == receipt['Succeeded']


def flow(timeout=6):
    for port in [19090, 19091]:
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            try:
                with socket.create_connection(('127.0.0.1', port), 1) as stream:
                    token = secrets.token_bytes(24)
                    stream.sendall(token)
                    with echo.accept()[0] as back:
                        back.settimeout(1)
                        assert back.recv(24, socket.MSG_WAITALL) == token
                        back.sendall(token[::-1])
                    assert stream.recv(24, socket.MSG_WAITALL) == token[::-1]
                    break
            except OSError:
                time.sleep(.15)
        else:
            raise AssertionError(('tunnel unavailable', port))


echo = socket.socket()
echo.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
echo.bind(('127.0.0.1', 19999))
echo.settimeout(1)
echo.listen()
monitor = Path('/opt/frp-monitor').is_file()
if monitor:
    subprocess.run(['systemctl', 'start', 'systemd-journald.service'], check=True, timeout=20)
invoke('setup-frp')
keys = sorted(p.name for p in (frp/'instances').iterdir())
assert len(keys) == 3 and keys[-1] == 'frps'
pids = [state(k, 'MainPID') for k in keys]
assert '0' not in pids
configs = {k: hashlib.sha256((frp/'instances'/k/'active.toml').read_bytes()).digest() for k in keys}
flow()


def exercise_access():
    assert not api('tunnels/instances')['items']
    sid = uuid.UUID(keys[0].removeprefix('frpc-'))
    rid = uuid.uuid4()
    expiry = int(time.time()) + 300
    access = 'tunnels/instance-access/'
    grant = dict(serviceId=str(sid), requestId=str(rid), access='bind', expires=expiry, confirmed=True)

    def elevate(target, status=200):
        return api('privileged/elevation', dict(capability='FrpcInstanceAccess', target=target), status)

    api(access + 'grant', grant, 403)
    api(access + 'grant', dict(grant, confirmed=False), 400)
    api(access + 'grant', dict(grant, access='stop'), 400)
    api(access + 'grant', dict(grant, expires=expiry + 86400), 400)
    elevate(f'frpc/grant/{sid.hex}/{rid.hex}/stop/{expiry}', 400)
    assert elevate(f'frpc/grant/{sid.hex}/{rid.hex}/bind/{expiry}')['elevated']
    api(access + 'grant', dict(grant, expires=expiry + 1), 403)
    api(access + 'grant', dict(grant, serviceId=str(uuid.UUID(keys[1].removeprefix('frpc-')))), 403)
    issued = api(access + 'grant', grant)
    assert not issued['revoked'] and issued == api(access + 'grant', grant)
    inventory = api('tunnels/instances')
    assert len(inventory['items']) == 1, (len(inventory['items']), inventory['summary'])
    item, = inventory['items']
    assert item.get('binding') is None and not item['configurationGap']
    ref = item['instanceRef']
    detail_path = f'tunnels/instances/{ref}/proxies'
    detail = api(detail_path)
    assert detail['tokenDeclared'] and detail['proxies'][0]['remotePort'] == 19090
    assert 'isolated-acceptance-token' not in json.dumps(detail)
    check('PAM exact elevation, expiry, one of two FRPC instances visible, idempotent grant and redacted proxies')
    api('tunnels/profiles', dict(name='Private-draft', host='127.0.0.1', port=17099, authKind='token',
                                 tlsMode='default', runtimeMode='managed', externalExecutablePath=None), 201)
    draft, = api('tunnels/drafts')
    bind = dict(instanceRef=ref, revision=item['revision'], profileId=draft['id'], profileRevision=draft['revision'])
    api('tunnels/bindings', dict(bind, revision='F' * 64), 409)
    linked = api('tunnels/bindings', bind)
    assert api('tunnels/instances')['items'][0]['binding']['id'] == linked['bindingId']
    preview = dict(instanceRef=ref, revision=item['revision'], bindingId=linked['bindingId'],
                   profileRevision=draft['revision'])
    api('tunnels/publications/preview', preview, 403)
    removed = api('tunnels/bindings/remove', dict(instanceRef=ref, bindingId=linked['bindingId']))
    assert removed['removed']
    flow()
    linked = api('tunnels/bindings', bind)
    generation = uuid.UUID(issued['generation'])
    revoke = dict(serviceId=str(sid), generation=str(generation), confirmed=True)
    api(access + 'revoke', revoke, 403)
    assert elevate(f'frpc/revoke/{sid.hex}/{generation.hex}')['elevated']
    assert api(access + 'revoke', revoke)['revoked']
    api(access + 'grant', grant, 409)
    api(detail_path, expected=403)
    assert not api('tunnels/instances')['items'] and api('tunnels/drafts') == [draft]
    assert [state(k, 'MainPID') for k in keys] == pids
    flow()
    check('stale bind rejected, no publish right, unbind and revoke preserve drafts, service PIDs and traffic, replay refused')


def login_after_restart(core):
    global token
    token = None
    for _ in range(180):
        assert core.poll() is None
        try:
            api('tunnels', expected=401)
            break
        except OSError:
            time.sleep(.15)
    token = api('auth/login', dict(identifier='rktest', password=password, clientPlatform='linux',
                                   deviceName='Native acceptance', clientVersion='1.0'))['tokens']['accessToken']


def exercise_publication():
    import hmac
    import http.server
    import threading
    global echo, pids, processes
    sid = uuid.UUID(keys[0][5:])
    rid = uuid.uuid4()
    expiry = int(time.time()) + 1200
    assert api('privileged/elevation', dict(capability='FrpcInstanceAccess',
        target=f'frpc/grant/{sid.hex}/{rid.hex}/publish/{expiry}'))['elevated']
    api('tunnels/instance-access/grant', dict(serviceId=str(sid), requestId=str(rid),
                                              expires=expiry, access='publish', confirmed=True))
    draft, = api('tunnels/drafts')
    profile = draft['id']
    api(f'tunnels/profiles/{profile}/secret', dict(token='isolated-acceptance-token', expectedRevision=draft['revision']), 204, 'PUT')
    draft, = api('tunnels/drafts')
    definition = dict(serverProfileId=profile, name='acceptance0', protocol='tcp', localHost='127.0.0.1',
                      localPort=19998, remotePort=19090, domain=None, enabled=True, encryption=False, compression=False)
    proxy = api('tunnels', definition, 201)
    item, = api('tunnels/instances')['items']
    link = api('tunnels/bindings', dict(instanceRef=item['instanceRef'], revision=item['revision'],
                                      profileId=profile, profileRevision=draft['revision']))
    base = 'tunnels/publications/'

    def review(status=200):
        current, = api('tunnels/instances')['items']
        return api(base + 'preview', dict(instanceRef=current['instanceRef'], revision=current['revision'],
            bindingId=link['bindingId'], profileRevision=draft['revision']), status)

    def apply(plan, expected):
        req = dict(review=plan, confirmed=True)
        receipt = api(base + 'apply', req)
        if receipt['outcome'].lower() != expected:
            time.sleep(3)
            print('recheck', api(base + plan['operationId'])['outcome'], 'pending', (folder/'pending').exists(),
                  'stage', (frp/'instances'/('.publish-' + sid.hex)).exists(), 'receipts', len(list(folder.glob('*.receipt'))),
                  'probes', [x[0] for x in observed], 'active', state(keys[0], 'ActiveState'),
                  'original', hashlib.sha256(original.read_bytes()).digest() == configs[keys[0]])
        assert receipt['outcome'].lower() == expected, (receipt['commit'], receipt['outcome'])
        assert api(base + plan['operationId']) == receipt
        pid = state(keys[0], 'MainPID')
        assert api(base + 'apply', req) == receipt and state(keys[0], 'MainPID') == pid

    review(409)
    folder = parent/'frpc-publications'/sid.hex
    folder.mkdir(mode=0o700, parents=True)
    probe = secrets.token_bytes(32)
    settings = dict(ServerPort=17099, RemotePort=19090, First=19999, Second=19998)
    for name, value in [('probe.key', probe), ('journal.key', secrets.token_bytes(32)),
                        ('policy.json', json.dumps(settings).encode())]:
        with (folder/name).open('xb') as stream:
            os.fchmod(stream.fileno(), 0o600)
            stream.write(value)
    echo.close()
    fail = True
    observed = []
    interrupt = threading.Event()

    class Origin(http.server.BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_GET(self):
            nonce = self.path.split('/')[-1]
            assert self.path == '/.well-known/relaxkonos-frpc/' + nonce and re.fullmatch('[A-F0-9]{64}', nonce)
            port = self.server.server_port
            observed.append((port, nonce))
            result = hmac.digest(probe, f'frpc/v1/{port}/{nonce}'.encode(), 'sha256')
            if interrupt.is_set() and port == 19998:
                assert (folder/'pending').is_file()
                processes[0].kill()
                processes[0].wait(timeout=3)
                interrupt.clear()
            self.send_response(200)
            self.end_headers()
            self.wfile.write(bytes(32) if fail and port == 19998 else result)

    origins = [http.server.HTTPServer(('127.0.0.1', port), Origin) for port in (19999, 19998)]
    for origin in origins:
        threading.Thread(target=origin.serve_forever, daemon=True).start()
    original = frp/'instances'/keys[0]/'active.toml'
    failed = review()
    api(base + 'apply', dict(review=failed, confirmed=False), 400)
    api(base + 'apply', dict(review=dict(failed, proof='F' * 64), confirmed=True), 403)
    apply(failed, 'compensated')
    assert hashlib.sha256(original.read_bytes()).digest() == configs[keys[0]]
    assert [x[0] for x in observed] == [19999, 19998, 19999], [x[0] for x in observed]
    fail = False
    check('FRPC missing policy and forged review refused, invalid signed origin response triggers verified rollback')
    lost = review()
    interrupt.set()
    try:
        api(base + 'apply', dict(review=lost, confirmed=True))
        raise AssertionError('Core should have stopped before returning the receipt')
    except (ConnectionError, http.client.RemoteDisconnected):
        pass
    for _ in range(60):
        if not interrupt.is_set():
            break
        time.sleep(.05)
    assert processes[0].returncode == -9 and not interrupt.is_set()
    final = folder/(uuid.UUID(lost['operationId']).hex + '.receipt')
    for _ in range(120):
        if final.exists() and not (folder/'pending').exists():
            break
        time.sleep(.1)
    assert final.exists() and not (folder/'pending').exists() and processes[1].poll() is None
    saved_pid = state(keys[0], 'MainPID')
    restarted = subprocess.Popen([server/'RelaxKonOS.Server'], env=env, user=1101, group=1101, extra_groups=[],
                                 cwd=server, stdout=log, stderr=log)
    processes = (restarted, processes[1])
    login_after_restart(restarted)
    result = api(base + lost['operationId'])
    assert result['outcome'].lower() == 'verified'
    assert api(base + 'apply', dict(review=lost, confirmed=True)) == result
    assert saved_pid == state(keys[0], 'MainPID')
    check('Core killed during target probe, Helper independently verified and persisted, restarted Core reconciled without replay')
    assert b'localPort = 19998\n' in original.read_bytes()
    changed = dict(definition, localPort=19999, expectedRevision=proxy['revision'])
    api('tunnels/' + proxy['id'], changed, method='PUT')
    apply(review(), 'verified')
    assert hashlib.sha256(original.read_bytes()).digest() == configs[keys[0]]
    assert len(observed) == len(set(x[1] for x in observed)) == 7
    assert not (folder/'pending').exists()
    receipts = list(folder.glob('*.receipt'))
    assert len(receipts) == 3 and all(p.stat().st_mode & 0o777 == 0o600 for p in receipts)
    assert all(b'isolated-acceptance-token' not in p.read_bytes() for p in receipts)
    for origin in origins:
        origin.shutdown()
        origin.server_close()
    echo = socket.socket()
    echo.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    echo.bind(('127.0.0.1', 19999))
    echo.settimeout(1)
    echo.listen()
    flow()
    assert [state(k, 'MainPID') for k in keys[1:]] == pids[1:]
    pids[0] = state(keys[0], 'MainPID')
    assert pids[0] != '0'
    check('HTTP FRPC review and two switches, distinct signed traffic proofs, original bytes, stable siblings and receipt replay')
    if monitor:
        exercise_login_monitor(sid, proxy['id'])


def exercise_login_monitor(sid, definition):
    import sqlite3
    global processes
    env.update(EventAlerts__TunnelServiceId=str(sid), EventAlerts__TunnelDefinitionId=definition,
               EventAlerts__TunnelSampleSeconds='5', EventAlerts__DatabasePath='data/event-alerts.db')

    def restart_core():
        global processes
        old, daemon = processes
        if old.poll() is None:
            old.terminate()
            old.wait(timeout=15)
        core = subprocess.Popen([server/'RelaxKonOS.Server'], env=env, user=1101, group=1101,
                                extra_groups=[], cwd=server, stdout=log, stderr=log)
        processes = (core, daemon)
        assert daemon.poll() is None
        login_after_restart(core)
        api('event-alerts/alerts')

    def expect(sequence, timeout=40):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            with sqlite3.connect('file:' + str(server/'data/event-alerts.db') + '?mode=ro', uri=True) as db:
                row = db.execute('SELECT sequence FROM event_source_checkpoints WHERE source_name=? AND source_instance_id=?',
                                 ('tunnel', uuid.UUID(definition).hex)).fetchone()
                if row == (sequence,):
                    return
            time.sleep(.3)
        messages = subprocess.check_output(['journalctl', '-u', service(keys[0]), '--lines=200', '-o', 'cat'],
                                           text=True, errors='replace').lower()
        counts = [messages.count(marker) for marker in ('login to server success', 'login to server failed',
                  'authentication failed', 'connect to server error:', 'connection refused')]
        raise AssertionError(('tunnel checkpoint', sequence, row, counts, state(keys[0], 'MainPID') == pids[0]))

    watch = 'tunnel-watch'
    offline = (units/service(watch)).is_file()

    def worker(action):
        subprocess.run(['systemctl', action, service(watch)], check=True, timeout=20)
        pid = int(state(watch, 'MainPID'))
        if action != 'stop':
            assert pid > 0 and os.stat(f'/proc/{pid}').st_uid == 1101
            assert Path(f'/proc/{pid}/exe').samefile(server/'RelaxKonOS.Server')
            assert Path(f'/proc/{pid}/cmdline').read_bytes().split(b'\0')[1:] == [b'tunnel-watch-worker', b'']
        return pid

    if offline:
        with Path('/etc/relaxkonos/server.env').open('a') as file:
            for key, value in env.items():
                if key.startswith(('Storage__', 'EventAlerts__', 'PrivilegedHelper__SocketPath',
                                   'Observability__InstanceId', 'Server__Mode')):
                    assert '\n' not in value
                    file.write(key + '=' + value + '\n')
        first = worker('start')
        time.sleep(12)
        with sqlite3.connect('file:' + str(server/'data/event-alerts.db') + '?mode=ro', uri=True) as db:
            assert not db.execute("SELECT 1 FROM event_source_checkpoints WHERE source_name='tunnel'").fetchone()
        assert int(state(watch, 'MainPID')) == first
        processes[0].terminate()
        processes[0].wait(timeout=15)
        check('non-root FRPC standby stays idle while unconfigured Core holds host ownership')
    else:
        restart_core()
    expect(0)
    check('bound FRPC login baseline after publication with protected profile match')

    def replace_test_expiry(previous, replacement):
        # Only the isolated fixture's service account writes its own database.
        # Match the original binding and expiry on restore, never renew a different grant.
        script = '''
import sqlite3, sys
with sqlite3.connect('file:/opt/server/data/identity.db?mode=rw', uri=True) as db:
    service, generation, before, after = sys.argv[1:]
    changed = db.execute("UPDATE frpc_grants SET Expires=? WHERE Service=? AND Generation=? AND Expires=? "
                         "AND Generation IN (SELECT Generation FROM frpc_bindings)",
                         (int(after), service, generation, int(before)))
    assert changed.rowcount == 1
'''
        subprocess.run(['/usr/bin/python3', '-I', '-', sid.hex, generation, str(previous), str(replacement)],
                       input=script, text=True, check=True, timeout=10, user=1101, group=1101, extra_groups=[])

    if offline:
        assert processes[0].poll() is not None and Path(env['Storage__DatabasePath']) == server/'data/identity.db'
        with sqlite3.connect('file:' + env['Storage__DatabasePath'] + '?mode=ro', uri=True) as db:
            (generation, expiry), = db.execute(
                'SELECT g.Generation, g.Expires FROM frpc_grants g JOIN frpc_bindings b ON g.Generation=b.Generation '
                'WHERE g.Service=?', (sid.hex,))
        expired = int(time.time())
        assert expiry > expired + 90
        replace_test_expiry(expiry, expired)
    def verify_tablet(incident):
        from concurrent.futures import ThreadPoolExecutor
        import runpy
        verify_clients = runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients']
        assert offline and tablet_tls is not None

        def incident_state():
            with sqlite3.connect('file:' + str(server/'data/event-alerts.db') + '?mode=ro', uri=True) as db:
                row, = db.execute("SELECT alert_id,occurrence_count,status FROM operational_alerts "
                                  "WHERE type='tunnel.disconnected'")
                assert uuid.UUID(row[0]) == uuid.UUID(incident) and row[1] == 1
                actions = db.execute("SELECT kind FROM alert_actions WHERE alert_id=?", (row[0],)).fetchall()
                return row[2], actions

        def final_check(_):
            assert incident_state() == (2, [('acknowledged',)])
            expect(2, 3)

        assert incident_state() == (0, [])
        with ThreadPoolExecutor(max_workers=1) as pool:
            pending = pool.submit(verify_clients, password + '\n' + tablet_pin, final_check, android_only=True)
            until = time.monotonic() + 90
            while incident_state()[0] == 0:
                if pending.done():
                    pending.result()
                    raise AssertionError('missing tablet acknowledgement')
                assert time.monotonic() < until
                time.sleep(.2)
            assert incident_state() == (1, [('acknowledged',)])
            expect(1, 3)
            assert state('frps', 'MainPID') == '0'
            check('one tablet acknowledgement before FRPS restart ' + incident)
            subprocess.run(['systemctl', 'start', service('frps')], check=True, timeout=20)
            pending.result(timeout=85)
        check('one persisted acknowledgement after automatic FRPC recovery ' + incident)

    subprocess.run(['systemctl', 'stop', service('frps')], check=True, timeout=20)
    try:
        if offline:
            # Wait beyond three sample periods while the same FRPC is failing.
            deadline = time.monotonic() + 30
            while True:
                journal = subprocess.check_output(['journalctl', '-u', service(keys[0]), '--since', '@' + str(expired),
                                                    '-o', 'cat'], text=True, errors='replace').lower()
                if 'connection refused' in journal:
                    break
                assert time.monotonic() < deadline, 'Missing FRPC refusal during expired binding'
                time.sleep(.5)
            time.sleep(20)
            assert processes[0].poll() is not None and int(state(watch, 'MainPID')) == first
            assert state(keys[0], 'MainPID') == pids[0]
            expect(0, 2)
            check('expired FRPC binding suppressed offline connection failures across four sample periods')
            replace_test_expiry(expired, expiry)
            if tablet_tls is None:
                import fcntl
                # Hold the event writer until this exact worker is projecting a real
                # disconnect. Keep the identity database independently writable.
                def blocked_transition(expire_during_write):
                    writer = sqlite3.connect((server/'data/event-alerts.db').as_uri() + '?mode=rw', uri=True)
                    try:
                        writer.execute('BEGIN IMMEDIATE')
                        with (server/'data/module-management/host.lock').open('r+b') as lease:
                            inode = os.fstat(lease.fileno())
                            key = f'{os.major(inode.st_dev):02x}:{os.minor(inode.st_dev):02x}:{inode.st_ino}'
                            deadline = time.monotonic() + 35
                            started = None
                            released = False
                            while True:
                                now = time.monotonic()
                                assert now < deadline, 'no blocked FRPC projection'
                                held = any(row.split()[1:6] == ['FLOCK', 'ADVISORY', 'WRITE', str(first), key]
                                           for row in Path('/proc/locks').read_text().splitlines())
                                if held:
                                    if started is None:
                                        started = now
                                    assert now - started < 2, 'FRPC standby held ownership past deadline'
                                    if expire_during_write and not released and now - started > .3:
                                        replace_test_expiry(expiry, expired)
                                        writer.rollback()
                                        released = True
                                        assert time.monotonic() - started < .85
                                elif started is not None:
                                    if released or now - started > .65:
                                        fcntl.flock(lease, fcntl.LOCK_EX | fcntl.LOCK_NB)
                                        elapsed = time.monotonic() - started
                                        assert elapsed < 2 and released == expire_during_write
                                        assert writer.in_transaction != released
                                        assert processes[0].poll() is not None and int(state(watch, 'MainPID')) == first
                                        expect(0, 2)
                                        return elapsed
                                    started = None
                                time.sleep(.025)
                    finally:
                        writer.rollback()
                        writer.close()

                duration = blocked_transition(False)
                check(f'FRPC standby released host lock after {duration:.3f}s with event writer still active, no alert')
                duration = blocked_transition(True)
                check(f'FRPC grant expired during event writer wait, standby returned after {duration:.3f}s without alert')
                replace_test_expiry(expired, expiry)
        expect(1)
        if offline:
            assert processes[0].poll() is not None and processes[1].poll() is None
            second = worker('restart')
            assert second != first
            time.sleep(16)
            expect(1)
            restart_core()
            check('Core offline, FRPC standby recorded failure and restarted without duplicate')
        alert, = [a for a in api('event-alerts/alerts')['items'] if a['type'] == 'tunnel.disconnected']
        assert alert['occurrenceCount'] == 1 and alert['status'].lower() == 'open'
        restart_core()
        time.sleep(16)
        expect(1)
        check('FRPS stopped, FRPC login failure persisted across Core restart')
        if Path('/opt/nginx-clients').is_dir():
            verify_tablet(alert['alertId'])
    finally:
        if state('frps', 'MainPID') == '0':
            subprocess.run(['systemctl', 'start', service('frps')], check=True, timeout=20)
    expect(2, 70)
    restored, = [a for a in api('event-alerts/alerts')['items'] if a['type'] == 'tunnel.disconnected']
    history = api('event-alerts/events?type=tunnel.disconnected')['items']
    assert [e['problemCode'] for e in history] == ['tunnel.reconnected', 'tunnel.disconnected']
    assert restored['alertId'] == alert['alertId'] and restored['status'].lower() == 'resolved'
    assert restored['occurrenceCount'] == 1 and all(not e.get('evidence') for e in history)
    assert all(value not in json.dumps([restored, history]) for value in
               ['isolated-acceptance-token', '127.0.0.1', 'Private-draft', str(sid)])
    assert [state(k, 'MainPID') for k in keys[:2]] == pids[:2]
    check('single FRPC incident resolved after two good samples, one failure and one recovery')
    # The unmonitored sibling has its own reconnect backoff.
    flow(timeout=65)
    assert [state(k, 'MainPID') for k in keys[:2]] == pids[:2]
    check('same FRPC processes reconnected, one alert and recovery, two live flows and no private details')
    if offline:
        assert int(state(watch, 'MainPID')) == second
        assert worker('stop') == 0
        check('Core took over FRPC recovery, standby retained its PID until explicitly stopped')
    stop()
    check('systemd frp acceptance')
    raise SystemExit(0)


exercise_access()
exercise_publication()
core, daemon = processes
core.terminate()
core.wait(timeout=12)
processes = (daemon,)
flow()
check('pinned FRP installation, two tunnels and FRPS survive Core stop with correlated traffic')
unknown = frp/'external'
unknown.write_text('operator file')
maintenance(70)
assert unknown.read_text() == 'operator file' and not intent.exists()
unknown.unlink()
last = units/service('frps')
original = last.read_bytes()
last.write_bytes(original + b'# changed externally\n')
subprocess.run(['systemctl', 'daemon-reload'], check=True)
maintenance(70)
assert not intent.exists() and [state(k, 'MainPID') for k in keys] == pids
flow()
last.write_bytes(original)
subprocess.run(['systemctl', 'daemon-reload'], check=True)
check('unknown file and final unit drift refuse the entire selection without stopping any instance')
# Interrupt a real helper after its first unit is unlinked. Only terminate
# the child directly launched by this fixture's isolated cleanup process.
test = subprocess.Popen([*runner, 'cleanup-frp', '--confirm-isolated-host'], stdout=log, stderr=log)
deadline = time.monotonic() + 30
while time.monotonic() < deadline and test.poll() is None:
    if intent.exists() and not (units/service(keys[0])).exists():
        children = Path(f'/proc/{test.pid}/task')
        for task in children.iterdir():
            for child in (task/'children').read_text().split():
                if Path('/proc', child, 'exe').resolve() == helper:
                    os.kill(int(child), 9)
                    break
            else:
                continue
            break
        break
    time.sleep(.005)
assert test.wait(timeout=15) != 0 and intent.is_file() and last.exists()
assert not (units/service(keys[0])).exists()
saved = intent.read_bytes()
drift = frp/'instances'/keys[1]/'active.toml'
valid = drift.read_bytes()
drift.write_bytes(valid + b'# drift\n')
maintenance(70)
assert intent.read_bytes() == saved and last.exists()
drift.write_bytes(valid)
check('helper killed after first unit removal, retry blocked on changed configuration')
maintenance(0)
assert not frp.exists() and not intent.exists()
archive, = parent.glob('frp-retained-*')
assert archive.stat().st_mode & 0o777 == 0o700 and (archive/'completed.json').read_bytes() == saved
for key in keys:
    assert not (units/service(key)).exists() and state(key, 'MainPID') == '0'
    assert hashlib.sha256((archive/'payload/instances'/key/'active.toml').read_bytes()).digest() == configs[key]
for binary in ['frpc', 'frps']:
    assert not (archive/'payload/versions/v0.71.0'/binary).exists()
maintenance(0)
assert list(parent.glob('frp-retained-*')) == [archive] and (archive/'completed.json').read_bytes() == saved
check('explicit production maintenance retry completed, private data retained and repeated cleanup idempotent')

# Now run the release uninstaller in the same private boot. Use a fresh
# installation record, local service identities and the installed job units.
import shutil
assert Path('/usr/local').samefile('/opt/local') and not list(Path('/usr/local').iterdir())
assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert not Path('/opt/relaxkonos').exists() and not Path('/var/lib/relaxkonos/install-state.json').exists()
# A fresh independent installation reuses the fixture GUID. Explicitly withdraw the
# retained host policy first, leaving all encrypted receipts and their key untouched.
prior_policy = parent/'frpc-publications'/keys[0][5:]/'policy.json'
assert prior_policy.is_file() and len(list(prior_policy.parent.glob('*.receipt'))) == 3
prior_policy.rename(prior_policy.with_suffix('.withdrawn'))
invoke('setup-frp')
flow()
echo.close()
stop()
processes = ()
program = Path('/opt/relaxkonos')
release = Path(Path('/opt/release').read_text().strip())
assert release.parent == program/'versions'
release.mkdir(parents=True)
(program/'current').symlink_to('versions/' + release.name)
data.rename('/opt/previous-data')
server.rename(release/'server')
server = release/'server'
root = Path('/var/lib/relaxkonos')
root.mkdir(exist_ok=True)
data = root/'server'
data.mkdir(mode=0o700)
os.chown(data, 1101, 1101)
(server/'data').symlink_to(data)
record = dict(schemaVersion=2, installed=True, mode='linuxSystem', installRoot=str(program), dataRoot=str(root),
              installationId='rki-' + uuid.uuid4().hex, version=release.name, guardianEnabled=False)
(root/'install-state.json').write_text(json.dumps(record))
private = Path('/usr/local/lib/relaxkonos/privileged-helper')
shutil.copytree(helper.parent, private)
helper = private/helper.name
env.update(HOME=str(data), PrivilegedHelper__HelperPath=str(helper), Storage__DatabasePath=str(data/'relaxkonos.db'),
           Observability__LogDirectory=str(data/'logs'), Observability__AuditDatabasePath=str(data/'audit.db'),
           Certificate__StorageRoot=str(data/'certificates'), Jwt__Secret=base64.b64encode(secrets.token_bytes(48)).decode())
with open('/etc/relaxkonos/server.env', 'w') as stream:
    os.fchmod(stream.fileno(), 0o600)
    for name, value in env.items():
        assert '\n' not in value
        print(name + '=' + value, file=stream)
for which, command, user in [('server', str(server/'RelaxKonOS.Server'), 'rkserver'),
                            ('proxy-expiry', str(server/'RelaxKonOS.Server') + ' proxy-expiry-worker', 'rkserver'),
                            ('privileged-helper', str(helper) + ' --linux-service --config ' + str(config), 'root')]:
    (units/('relaxkonos-' + which + '.service')).write_text(
        '[Unit]\nDefaultDependencies=no\n[Service]\nType=simple\nUser=' + user + '\nGroup=' + user +
        '\nWorkingDirectory=' + str(server) + '\nEnvironmentFile=/etc/relaxkonos/server.env\nExecStart=' +
        command + '\n[Install]\nWantedBy=multi-user.target\n')
subprocess.run(['systemctl', 'daemon-reload'], check=True)
subprocess.run(['systemctl', 'start', 'relaxkonos-privileged-helper', 'relaxkonos-server'], check=True)
token = None
for _ in range(120):
    try:
        api('tunnels/instances', expected=401)
        break
    except OSError:
        time.sleep(.15)
else:
    raise AssertionError('private systemd Core failed to start')
remove = ['bash', '/opt/remove.sh', '--non-interactive', '--expected-installation-id', record['installationId'],
          '--remove-components', 'frp']
unknown = frp/'external'
unknown.write_text('keep')
failed = subprocess.run(remove, stdout=log, stderr=log, timeout=40)
assert failed.returncode == 70, failed.returncode
assert (data/'deployment/component-cleanup.json').is_file() and (program/'current').exists() and helper.is_file()
assert unknown.read_text() == 'keep' and all(state(key, 'ActiveState') == 'active' for key in keys)
unknown.unlink()
completed = subprocess.run(remove, stdout=log, stderr=log, timeout=40)
assert completed.returncode == 0, completed.returncode
assert not program.exists() and not helper.exists() and not frp.exists()
assert json.loads((root/'install-state.json').read_bytes())['installed'] is False and (data/'relaxkonos.db').is_file()
audit = Path('/var/lib/relaxkonos-deployment/component-cleanup.json')
receipt = json.loads(audit.read_bytes())
assert audit.stat().st_mode & 0o777 == 0o600
assert receipt['Succeeded'] and [(r['Component'], r['Succeeded']) for r in receipt['Components']] == [('frp', True)]
assert len(list(parent.glob('frp-retained-*'))) == 2
check('release uninstaller, explicit FRP failure preserves Helper and services, retry retains database and scoped receipt')
