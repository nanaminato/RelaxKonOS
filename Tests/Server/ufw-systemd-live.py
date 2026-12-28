"""Private systemd-nspawn acceptance only. Zero connections to a host interface."""
if (not ufw or os.readlink('/proc/self/ns/net') == Path('/opt/host-network').read_text().strip()
        or {i[1] for i in socket.if_nameindex()} != {'lo'}
        or Path('/run/systemd/container').read_text().strip() != 'systemd-nspawn'):
    raise RuntimeError('private test network required')


def run(*args):
    return subprocess.check_output(args, text=True, timeout=15, stderr=subprocess.STDOUT)


def firewall(*args):
    result = run('/usr/sbin/ufw', *args)
    assert 'ERROR' not in result, result
    return result


def rules():
    state = api('firewall/rules')
    summary = state['rules']['summary']
    assert summary['outcome'] == 'complete' and state['ruleSetRevision'], summary
    return state


def target(state):
    item, = [r for r in state['rules']['items'] if r['value']['ufw']['port'] == '18181']
    return item


def intent(state):
    row = target(state)
    return dict(kind='remove', expectedRuleSetRevision=state['ruleSetRevision'],
                ruleRef=row['resourceKey'], expectedRevision=row['revision'])


def native():
    return tuple(Path('/etc/ufw', name).read_bytes() for name in ('user.rules','user6.rules'))


def helper_observation(operation, expected, **payload):
    request = dict(operation=operation, operationId=str(uuid.uuid4()),
                   correlation=dict(correlationId=str(uuid.uuid4())), **payload)
    response = subprocess.run([helper], input=json.dumps(request), text=True, capture_output=True, timeout=12)
    result = json.loads(response.stdout)['Result']
    assert response.returncode == result['exitCode'] == expected and result['success'] == (expected == 0), (
        operation, response.returncode, result['problemCode'])
    if expected:
        assert result['problemCode'] == 'InvalidRequest'
    else:
        assert 'Status: inactive' in base64.b64decode(result['outputBase64']).decode()


assert firewall('status').strip() == 'Status: inactive'
api('firewall/status', expected=404)
original = native()
helper_observation('FirewallUfwStatus', 0, firewallNumberedStatus=True)
helper_observation('FirewallUfwStatus', 64, path='/invalid')
helper_observation('FirewallUfwGuard', 64, firewallGuard=dict(phase='apply'))
helper_observation('FirewallUfwGuard', 64, firewallGuard=dict(phase='inspect'), path='/invalid')
helper_observation('FirewallUfwStatus', 64, firewallGuard=dict(phase='inspect'))
for retired in ('FirewallUfwSetEnabled', 'FirewallUfwSetDefaults', 'FirewallUfwCreateRule',
                'FirewallUfwReplaceRule', 'FirewallUfwDeleteRule', 'FirewallWindowsStatus',
                'FirewallWindowsRules', 'FirewallWindowsSetEnabled', 'FirewallWindowsSetDefaults',
                'FirewallWindowsCreateRule', 'FirewallWindowsReplaceRule', 'FirewallWindowsDeleteRule'):
    helper_observation(retired, 64)
assert native() == original and firewall('status').strip() == 'Status: inactive'
check('read-only Helper observation, mixed request rejected, twelve retired verbs and status route absent')
assert api('firewall/rules')['rules']['summary']['outcome'] == 'unavailable'
for action, port in [('allow',18181), ('deny',18182), ('allow',18183)]:
    firewall(action, 'from', '192.0.2.2', 'to', 'any', 'port', str(port), 'proto', 'tcp')
firewall('--force', 'enable')
assert 'Status: active' in firewall('status', 'verbose')
initial = rules()
assert len(initial['rules']['items']) == 3
old = intent(initial)
before = native()
policy = api('firewall/policy')
assert policy['canReview'] and policy['revision'] == initial['ruleSetRevision']
profile, = policy['profiles']
assert profile['enabled'] and profile['incoming'] == 'deny' and profile['outgoing'] == 'allow'
disable = dict(action='setEnabled',expectedRevision=policy['revision'],enabled=False)
defaults = dict(action='setDefaults',expectedRevision=policy['revision'],incoming='allow',outgoing='allow')
for request in (disable, defaults):
    decision = api('firewall/policy/preview', request)
    assert decision['blockers'] and not decision['reviewId']
    api('firewall/policy/apply', dict(operationId=str(uuid.uuid4()),reviewId='fake',change=request),503)
api('firewall/rules/apply', dict(operationId=str(uuid.uuid4()),reviewId='fake',change=old),503)
for prefix in ('firewall/operations/', 'firewall/policy/operations/'):
    api(prefix + str(uuid.uuid4()), expected=404)
assert native() == before and api('firewall/policy')['revision'] == policy['revision']
check('active policy, missing rule and policy execution authority blocks forged requests without mutation')
api('firewall/rules/preview', {k:v for k,v in old.items() if k != 'expectedRuleSetRevision'}, 428)
review = api('firewall/rules/preview', old)
assert not review['reviewId'] and 'evidence_unavailable' in review['blockers'], review['blockers']
assert before == native()
collision = dict(kind='create', expectedRuleSetRevision=initial['ruleSetRevision'],
                 desired=dict(action='deny',direction='in',protocol='tcp',source='192.0.2.2',destination='any',port='18183'))
blocked = api('firewall/rules/preview',collision)
assert 'rule_collision' in blocked['blockers'] and not blocked['reviewId'], blocked['blockers']
assert before == native()
check('UFW same selector and opposite action blocked before dispatch')
check('real UFW inactive and active observations, missing revision refused, no fictitious write authority')

firewall('insert','1','allow','from','192.0.2.2','to','any','port','18184','proto','tcp')
changed = rules()
assert changed['ruleSetRevision'] != initial['ruleSetRevision']
assert target(initial)['resourceKey'] == target(changed)['resourceKey']
assert target(initial)['value']['displayNumber'] != target(changed)['value']['displayNumber']
before = native()
api('firewall/rules/preview', old, 409)
api('firewall/policy/preview', disable, 409)
assert before == native() and '18181/tcp' in firewall('status','numbered')
check('external rule insertion changed display position, retained semantic identity and invalidated the stale intent')

# A new private peer network creates a real INPUT path without using the management LAN.
peer = subprocess.Popen(['unshare','--net','sleep','450'], stdout=log, stderr=log)
try:
    for _ in range(30):
        if peer.poll() is not None:
            raise RuntimeError('no private peer')
        if os.readlink('/proc/%d/ns/net' % peer.pid) != os.readlink('/proc/self/ns/net'):
            break
        time.sleep(.05)
    else:
        raise RuntimeError('peer not isolated')
    def other(*args):
        return run('nsenter','-t',str(peer.pid),'-n', *args)
    run('ip','link','add','service0','type','veth','peer','name','client0')
    run('ip','link','set','client0','netns',str(peer.pid))
    run('ip','address','add','192.0.2.1/30','dev','service0')
    run('ip','link','set','service0','up')
    other('ip','address','add','192.0.2.2/30','dev','client0')
    other('ip','link','set','client0','up')
    import contextlib
    import socketserver
    import threading

    @contextlib.contextmanager
    def probe_listener(port):
        # A listening socket alone eventually fills its accept queue. Keep
        # consuming real connections throughout repeated guard challenges.
        class Accept(socketserver.BaseRequestHandler):
            def handle(self):
                self.server.accepted += 1

        with socketserver.TCPServer(('192.0.2.1', port), Accept) as service:
            service.accepted = 0
            worker = threading.Thread(target=service.serve_forever, args=(.05,), daemon=True)
            worker.start()
            try:
                yield service
            finally:
                service.shutdown()
                worker.join(timeout=2)
                assert not worker.is_alive()

    with contextlib.ExitStack() as stack:
        allowed_service = stack.enter_context(probe_listener(18181))
        denied_service = stack.enter_context(probe_listener(18182))
        synthetic = stack.enter_context(socket.create_server(('192.0.2.1', 18183)))
        def probe():
            return other('python3','-I','-c', """
import socket
for port in (18181,18182,18183):
    with socket.socket() as s:
        s.settimeout(.65)
        print(int(s.connect_ex(('192.0.2.1',port)) == 0),end='')
""")
        assert probe() == '101'
        # A duplicate tuple can be skipped by UFW even with exit code 0. Constrain
        # this negative probe to the exact synthetic service address.
        command = ('deny','from','192.0.2.2','to','192.0.2.1','port','18183','proto','tcp')
        firewall('insert','1',*command)
        assert native() != before and len(rules()['rules']['items']) == 5
        disconnect = probe()
        if disconnect != '100':
            print('sample',disconnect,firewall('status','numbered'),run('iptables','-L','ufw-user-input','-vn'))
        assert disconnect == '100', disconnect
        rules()
        firewall('delete', *command)
        assert probe() == '101'
        assert native() == before
        import hashlib
        program = str(helper.with_name('ufw_guard.py'))
        assert Path(program).is_file()

        @contextlib.contextmanager
        def approval(port, previous, desired, *profile):
            prefix = 'defaults-' if profile else ''
            args = ['192.0.2.2', '192.0.2.1', '18181', '18182', '18183', str(port), previous, desired, *profile]
            cmd = ['/usr/bin/python3', '-I', '-u', program]
            endpoint = Path('/run/relaxkonos-ufw/guard.sock')
            old_socket = endpoint.stat().st_ctime_ns if endpoint.exists() else None
            a, b = socket.socketpair()
            with a, b:
                witness = subprocess.Popen(['nsenter', '-t', str(peer.pid), '-n', *cmd, prefix + 'peer', *args],
                                           stdin=b, stdout=b, stderr=log)
                guard = subprocess.Popen([*cmd, prefix + 'guard', *args], stdin=a, stdout=a, stderr=log)
            try:
                for _ in range(80):
                    assert guard.poll() is None and witness.poll() is None
                    if endpoint.is_socket() and endpoint.stat().st_ctime_ns != old_socket:
                        break
                    time.sleep(.05)
                else:
                    raise RuntimeError('missing guard')
                yield guard
            finally:
                for child in (guard, witness):
                    child.terminate()
                    child.wait(timeout=4)

        def approve(change):
            preview = api('firewall/rules/preview', change)
            assert preview['reviewId'] and not preview['blockers'], preview['blockers']
            op = uuid.uuid4()
            request = dict(operationId=str(op), reviewId=preview['reviewId'], change=change)
            api('firewall/rules/apply', request, 403)
            key = 'firewall:rule:' + hashlib.sha256((op.hex + '\n' + request['reviewId']).encode()).hexdigest().upper()
            assert api('privileged/elevation', dict(capability='FirewallRuleApply', target=key))['elevated']
            return request

        def execute(change, phase):
            request = approve(change)
            receipt = api('firewall/rules/apply', request)
            assert receipt['phase'] == phase and all(receipt['checks'].values()), receipt
            assert api('firewall/operations/' + request['operationId']) == receipt
            assert api('firewall/rules/apply', request) == receipt
            return receipt

        def edit_port(port, action):
            state = rules()
            found = [r for r in state['rules']['items'] if r['value']['ufw']['port'] == str(port)]
            request = dict(kind='remove' if action is None else 'update' if found else 'create',
                           expectedRuleSetRevision=state['ruleSetRevision'])
            if found:
                row, = found
                request.update(ruleRef=row['resourceKey'], expectedRevision=row['revision'])
            if action:
                request.update(desired=dict(action=action, direction='in', protocol='tcp',
                                            source='192.0.2.2', destination='any', port=str(port)))
            return request

        def check_core():
            result = other('python3', '-I', '-c', """
import http.client
client = http.client.HTTPConnection('192.0.2.1', 18183, timeout=2)
client.request('GET', '/api/v1.0/firewall/rules')
print(client.getresponse().status)
""")
            assert result.strip() == '401', result

        stop()
        synthetic.close()
        env['ASPNETCORE_URLS'] += ';http://192.0.2.1:18183'
        env['Firewall__UfwGuard__Enabled'] = 'true'
        env['Firewall__UfwDefaultsGuard__Enabled'] = 'true'
        processes = start()
        check_core()
        assert not api('firewall/rules/preview', intent(rules()))['reviewId']
        target_service = stack.enter_context(probe_listener(18185))
        def approve_defaults(change):
            preview = api('firewall/policy/preview', change)
            assert preview['reviewId'] and not preview['blockers'], preview['blockers']
            op = uuid.uuid4()
            request = dict(operationId=str(op), reviewId=preview['reviewId'], change=change)
            api('firewall/policy/apply', request, 403)
            key = 'firewall:defaults:' + hashlib.sha256((op.hex + '\n' + request['reviewId']).encode()).hexdigest().upper()
            assert api('privileged/elevation', dict(capability='FirewallSetDefaults', target=key))['elevated']
            return request

        def change_defaults(direction, previous, desired, other_action, phase='verified'):
            incoming = direction == 'incoming'
            port = 18185 if incoming else 18186
            observed = api('firewall/policy')
            change = dict(action='setDefaults', expectedRevision=observed['revision'],
                          incoming=desired if incoming else other_action,
                          outgoing=other_action if incoming else desired)
            with approval(port, previous, desired, direction, other_action):
                if incoming and previous == 'deny':
                    assert not api('firewall/rules/preview', edit_port(18185, 'allow'))['reviewId']
                    assert not api('firewall/policy/preview', dict(change, outgoing='deny'))['reviewId']
                    assert not api('firewall/policy/preview', dict(disable, expectedRevision=observed['revision']))['reviewId']
                request = approve_defaults(change)
                op = request['operationId']
                result = api('firewall/policy/apply', request)
                assert result['phase'] == phase and all(result['checks'].values()), result
                assert api('firewall/policy/operations/' + str(op)) == result
                assert api('firewall/policy/apply', request) == result
            updated = api('firewall/policy')
            row, = updated['profiles']
            assert row[direction] == (previous if phase == 'restored' else desired)
            assert row['outgoing' if incoming else 'incoming'] == other_action
            assert probe() == '101'
            check_core()
            check(f'UFW {direction} {previous} to {desired} {phase}, scope, peer, receipt and no replay {op}')
            return result

        def policy_snapshot():
            return native(), Path('/etc/default/ufw').read_bytes(), run('iptables', '-S'), run('ip6tables', '-S')

        installation = Path('/etc/relaxkonos/ufw-server.json')
        baseline = policy_snapshot()
        # Stop at the first atomic rename, before either filter table changes.
        # The supervisor can reverse this exact prefix only with the live receipt.
        import concurrent.futures
        import ctypes
        import select
        import signal
        libc = ctypes.CDLL(None)
        with approval(18185, 'deny', 'allow', 'incoming', 'allow') as actor:
            change = dict(defaults, expectedRevision=api('firewall/policy')['revision'])
            with installation.open('x') as stream:
                os.fchmod(stream.fileno(), 0o600)
                json.dump({'18184': dict(phase='held')}, stream)
            assert not api('firewall/policy/preview', change)['reviewId']
            installation.unlink()
            lost = approve_defaults(change)
            checkpoint = Path('/var/lib/relaxkonos-ufw') / lost['operationId']
            with concurrent.futures.ThreadPoolExecutor(1) as pool:
                fd = libc.inotify_init1(os.O_CLOEXEC)
                assert fd >= 0
                try:
                    assert libc.inotify_add_watch(fd, b'/etc/default', 0x80) >= 0  # IN_MOVED_TO
                    pending = pool.submit(api, 'firewall/policy/apply', lost)
                    assert select.select([fd], [], [], 30)[0]
                    actor.send_signal(signal.SIGSTOP)
                    assert os.read(fd, 4096)[16:].split(b'\0')[0] == b'ufw'
                    assert json.loads(checkpoint.read_bytes())['outcome'] == 'Unknown'
                    partial = policy_snapshot()
                    assert partial[1] == baseline[1].replace(b'INPUT_POLICY="DROP"', b'INPUT_POLICY="ACCEPT"')
                    assert partial[1] != baseline[1] and partial[0] == baseline[0] and partial[2:] == baseline[2:]
                finally:
                    os.close(fd)
                    actor.kill()
                    actor.wait(timeout=4)
                assert pending.result(timeout=10)['phase'] == 'unconfirmed'
            for _ in range(160):
                if json.loads(checkpoint.read_bytes())['outcome'] == 'Restored':
                    break
                time.sleep(.05)
            else:
                raise AssertionError('interrupted defaults not restored')
        assert policy_snapshot() == baseline
        lookup = 'firewall/policy/operations/' + lost['operationId']
        assert api(lookup)['phase'] == 'unconfirmed'
        with approval(18185, 'deny', 'allow', 'incoming', 'allow'):
            confirmed = api(lookup)
            assert confirmed['phase'] == 'restored' and all(confirmed['checks'].values())
            assert api('firewall/policy/apply', lost) == confirmed
        assert policy_snapshot() == baseline and probe() == '101'
        check('UFW defaults SIGKILL after first file, exact prefix reversal, fresh checks and no replay ' +
              lost['operationId'])
        change_defaults('incoming', 'deny', 'allow', 'allow')
        allowed_policy = policy_snapshot()
        management = ('allow', 'from', '192.0.2.2', 'to', 'any', 'port', '18183', 'proto', 'tcp')
        firewall('delete', *management)
        check_core()
        open_policy = policy_snapshot()
        compensated = change_defaults('incoming', 'allow', 'deny', 'allow', 'restored')
        assert policy_snapshot() == open_policy
        rejected_management = change_defaults('incoming', 'allow', 'reject', 'allow', 'restored')
        assert policy_snapshot() == open_policy
        firewall(*management)
        change_defaults('incoming', 'allow', 'deny', 'allow')
        assert baseline == policy_snapshot()
        def defaults_handoff(scenario):
            import runpy
            direction = scenario.removesuffix('-reject')
            assert direction in ('incoming', 'outgoing')
            incoming = direction == 'incoming'
            port = 18185 if incoming else 18186
            original, other_action = ('deny', 'allow') if incoming else ('allow', 'deny')
            changed = other_action
            expected_policy = allowed_policy if incoming else restricted
            if scenario.endswith('-reject'):
                # Record the package's own UFW output as an independent oracle.
                changed = 'reject'
                firewall('default', changed, direction)
                firewall('reload')
                expected_policy = policy_snapshot()
                firewall('default', original, direction)
                firewall('reload')
                assert baseline == policy_snapshot()
            with contextlib.ExitStack() as guards:
                guards.enter_context(approval(port, original, changed, direction, other_action))

                def verified(stage):
                    expected = changed if stage == 'desktop' else original
                    if stage == 'desktop':
                        assert policy_snapshot() == expected_policy
                    else:
                        assert policy_snapshot() == baseline
                    if incoming:
                        observed = other('python3', '-I', '-c', """
import socket
try:
    with socket.create_connection(('192.0.2.1', 18185), timeout=.9):
        print('allow')
except TimeoutError:
    print('deny')
except ConnectionRefusedError:
    print('reject')
""").strip()
                    else:
                        try:
                            with socket.create_connection(('192.0.2.2', port), timeout=.9):
                                observed = 'allow'
                        except TimeoutError:
                            observed = 'deny'
                        except ConnectionRefusedError:
                            observed = 'reject'
                    assert observed == expected
                    assert probe() == '101'
                    check_core()
                    guards.close()
                    if stage == 'desktop':
                        guards.enter_context(approval(port, changed, original, direction, other_action))
                    check(f'UFW {direction} {stage} native files, both filter tables, TCP {observed}, controls 101')

                runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](password, verified, by_stage=True)

        listener = subprocess.Popen(['nsenter', '-t', str(peer.pid), '-n', 'python3', '-I', '-u', '-c', """
import socket
with socket.create_server(('192.0.2.2', 18186)) as s:
    print('ready')
    while True:
        s.accept()[0].close()
"""], stdout=subprocess.PIPE, stderr=log)
        try:
            assert listener.stdout.readline() == b'ready\n'
            change_defaults('outgoing', 'allow', 'deny', 'deny')
            restricted = policy_snapshot()
            firewall('reload')
            assert restricted == policy_snapshot()
            change_defaults('outgoing', 'deny', 'allow', 'deny')
            if not Path('/opt/nginx-clients').is_dir():
                # Exercise both DROP-backed actions and each direction while
                # the other direction also uses the reject chain.
                change_defaults('incoming', 'deny', 'reject', 'allow')
                change_defaults('outgoing', 'allow', 'reject', 'reject')
                rejecting = policy_snapshot()
                for ruleset, prefix, protocol in [(rejecting[2], 'ufw', 'icmp'), (rejecting[3], 'ufw6', 'icmp6')]:
                    for chain in ('input', 'output'):
                        assert f'-P {chain.upper()} DROP\n' in ruleset
                        for stage in ('reject', 'skip-to-policy'):
                            assert f'-A {prefix}-{stage}-{chain} -j REJECT --reject-with {protocol}-port-unreachable\n' in ruleset
                firewall('reload')
                assert rejecting == policy_snapshot()
                # A matching earlier reject returns the same socket error. The
                # default chain counter must prove the reviewed path was hit.
                shadow = ('reject', 'from', '192.0.2.2', 'to', 'any', 'port', '18185', 'proto', 'tcp')
                firewall(*shadow)
                try:
                    with approval(18185, 'reject', 'allow', 'incoming', 'reject'):
                        change = dict(defaults, outgoing='reject', expectedRevision=api('firewall/policy')['revision'])
                        assert not api('firewall/policy/preview', change)['reviewId']
                finally:
                    firewall('delete', *shadow)
                assert rejecting == policy_snapshot()
                check('UFW default reject dual-stack reload, explicit reject shadow refused')
                change_defaults('outgoing', 'reject', 'deny', 'reject')
                change_defaults('outgoing', 'deny', 'allow', 'reject')
                change_defaults('incoming', 'reject', 'deny', 'allow')
            defaults_marker = Path('/opt/ufw-defaults')
            if defaults_marker.is_file():
                defaults_handoff(defaults_marker.read_text())
        finally:
            listener.terminate()
            listener.wait(timeout=3)
        assert baseline == policy_snapshot()
        stop()
        processes = start()
        assert api('firewall/policy/operations/' + compensated['operationId']) == compensated
        assert api('firewall/policy/operations/' + rejected_management['operationId']) == rejected_management
        check('UFW dual-stack defaults persisted through reload, exact baseline and restored receipt across Core restart')
        if Path('/opt/nginx-clients').is_dir() and not defaults_marker.is_file():
            import runpy

            action = 'reject' if Path('/opt/ufw-reject').is_file() else 'deny'

            def check_target(stage):
                matches = [line for line in firewall('status').splitlines() if '18185/tcp' in line]
                if stage == 'handoff':
                    assert not matches
                else:
                    assert len(matches) == 1 and ('ALLOW' if stage == 'desktop' else action.upper()) in matches[0]
                observed = other('python3', '-I', '-c', """
import socket
with socket.socket() as s:
    s.settimeout(.9)
    try:
        s.connect(('192.0.2.1',18185))
        print('open')
    except ConnectionRefusedError:
        print('refused')
    except TimeoutError:
        print('timeout')
""")
                expected = {'desktop': 'open', 'android': 'refused' if action == 'reject' else 'timeout',
                            'handoff': 'timeout'}
                assert observed.strip() == expected[stage]
                check_core()
                assert probe() == '101'

            with contextlib.ExitStack() as guards:
                guards.enter_context(approval(18185, 'absent', 'allow'))

                def verified(stage):
                    check_target(stage)
                    if stage == 'desktop':
                        guards.close()
                        guards.enter_context(approval(18185, 'allow', action))
                    elif stage == 'android':
                        guards.close()
                        guards.enter_context(approval(18185, action, 'absent'))
                    else:
                        assert native() == before
                    check(f'firewall {stage} independent UFW and peer checks for {action} handoff')

                runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](password, verified, by_stage=True)
            # The last client now holds control. Resume the fixture with a new login.
            stop()
            processes = start()
        with approval(18185, 'absent', 'allow'):
            with installation.open('x') as stream:
                os.fchmod(stream.fileno(), 0o600)
                json.dump({'18185': dict(creator=None, witness=None, dual=True, revision='a' * 64,
                                         references=['rki-' + uuid.uuid4().hex], phase='held')}, stream)
            assert not api('firewall/rules/preview', edit_port(18185, 'allow'))['reviewId']
            installation.unlink()
            assert not api('firewall/rules/preview', edit_port(18185, 'deny'))['reviewId']
            execute(edit_port(18185, 'allow'), 'verified')
        assert '18185/tcp' in firewall('status')
        with approval(18185, 'allow', 'deny'):
            execute(edit_port(18185, 'deny'), 'verified')
        with approval(18185, 'deny', 'absent'):
            execute(edit_port(18185, None), 'verified')
        assert before == native() and probe() == '101'
        check('production reviews, exact elevation, UFW create, action change, delete and idempotent receipts')
        # Verify TCP reset separately from packet loss, including a masked rule.
        def expect_reject():
            assert other('python3', '-I', '-c', """
import errno, socket
with socket.socket() as s:
    s.settimeout(.9)
    assert s.connect_ex(('192.0.2.1',18185)) == errno.ECONNREFUSED
    print('refused')
""").strip() == 'refused'
            assert 'REJECT' in next(l for l in firewall('status').splitlines() if '18185/tcp' in l)
            assert probe() == '101'

        with approval(18185, 'absent', 'reject'):
            assert not api('firewall/rules/preview', edit_port(18185, 'deny'))['reviewId']
            created = execute(edit_port(18185, 'reject'), 'verified')
        expect_reject()
        shadow = ('ufw-user-input', '-d', '192.0.2.1', '-p', 'tcp', '--dport', '18185',
                  '-j', 'REJECT', '--reject-with', 'tcp-reset')
        run('iptables', '-I', *shadow)
        try:
            expect_reject()
            with approval(18185, 'reject', 'absent'):
                assert not api('firewall/rules/preview', edit_port(18185, None))['reviewId']
        finally:
            run('iptables', '-D', *shadow)
        check('UFW reject TCP reset and prior matching reset without target counter increment refused')
        with approval(18185, 'reject', 'deny'):
            execute(edit_port(18185, 'deny'), 'verified')
        with approval(18185, 'deny', 'reject'):
            execute(edit_port(18185, 'reject'), 'verified')
        expect_reject()
        stop()
        processes = start()
        assert api('firewall/operations/' + created['operationId']) == created
        with approval(18185, 'reject', 'absent'):
            execute(edit_port(18185, None), 'verified')
        assert before == native() and probe() == '101'
        check('UFW reject create, deny transition, reset restored, restart and delete ' + created['operationId'])
        with approval(18183, 'allow', 'reject'):
            reverted = execute(edit_port(18183, 'reject'), 'restored')
        assert before == native() and probe() == '101'
        check_core()
        check('UFW reject management path lost, exact allow restored ' + reverted['operationId'])
        with approval(18183, 'allow', 'absent'):
            restored = execute(edit_port(18183, None), 'restored')
        assert before == native() and probe() == '101'
        stop()
        processes = start()
        assert api('firewall/operations/' + restored['operationId']) == restored
        check_core()
        check('independent Core listener probe failed, guarded rollback restored rule order and three checks across restart')
        # The guard remains on an out-of-band channel when the caller, Core and Helper vanish.
        with approval(18183, 'allow', 'absent'):
            api('firewall/rules/preview', edit_port(18181, None), 409)
            interrupted = approve(edit_port(18183, None))
            receipt_path = Path('/var/lib/relaxkonos-ufw') / interrupted['operationId']
            with concurrent.futures.ThreadPoolExecutor(1) as pool:
                response = pool.submit(api, 'firewall/rules/apply', interrupted)
                for _ in range(1200):
                    if response.done():
                        raise AssertionError(('missed disconnect', response.result()['phase']))
                    if receipt_path.exists() and b'18183' not in native()[0]:
                        break
                    time.sleep(.015)
                else:
                    raise RuntimeError('did not see a native edit')
                assert json.loads(receipt_path.read_bytes())['outcome'] == 'Unknown'
                for child in processes:
                    child.kill()
                    child.wait(timeout=6)
                try:
                    response.result(timeout=6)
                    raise AssertionError('caller received an acknowledgement')
                except (http.client.RemoteDisconnected, ConnectionResetError):
                    pass
            for _ in range(160):
                durable = json.loads(receipt_path.read_bytes())
                if durable['outcome'] == 'Restored':
                    break
                time.sleep(.05)
            assert durable['outcome'] == 'Restored' and durable['operationId'] == interrupted['operationId']
            assert native() == before and probe() == '100'
        # With the guard down, the GET must preserve uncertainty. Reopening the console
        # with the same approved profile permits readback from the durable guard receipt.
        processes = start()
        check_core()
        lookup = 'firewall/operations/' + interrupted['operationId']
        assert api(lookup)['phase'] == 'unconfirmed'
        with approval(18183, 'allow', 'absent'):
            resolved = api(lookup)
            assert resolved['phase'] == 'restored' and all(resolved['checks'].values()), resolved
            assert api('firewall/rules/apply', interrupted) == resolved
        assert native() == before and probe() == '101'
        check_core()
        check('killed Core and Helper after native removal, independent restore, missing guard kept uncertainty, durable receipt resolved GET')
        # Lose the independent console itself after kernel removal. Hold it
        # still long enough to prove the TCP outage before terminating it.
        for simultaneous in (False, True):
            with approval(18183, 'allow', 'absent') as actor:
                lost = approve(edit_port(18183, None))
                checkpoint = Path('/var/lib/relaxkonos-ufw') / lost['operationId']
                with concurrent.futures.ThreadPoolExecutor(1) as pool:
                    result = pool.submit(api, 'firewall/rules/apply', lost)
                    try:
                        for _ in range(1200):
                            if result.done():
                                raise AssertionError(('missed console loss', result.result()['phase']))
                            if checkpoint.exists() and b'18183' not in native()[0] and '18183' not in run(
                                    'iptables', '-S', 'ufw-user-input'):
                                actor.send_signal(signal.SIGSTOP)
                                break
                            time.sleep(.015)
                        else:
                            raise RuntimeError('kernel rule unchanged')
                        assert json.loads(checkpoint.read_bytes())['outcome'] == 'Unknown'
                        assert probe() == '100'
                        assert all(child.poll() is None for child in processes)
                        if simultaneous:
                            for process in processes:
                                process.kill()
                                assert process.wait(timeout=6) == -signal.SIGKILL
                    finally:
                        actor.kill()
                        actor.wait(timeout=4)
                    assert actor.returncode == -signal.SIGKILL
                    if simultaneous:
                        try:
                            result.result(timeout=10)
                            raise AssertionError('unexpected acknowledgement after loss of all three processes')
                        except (http.client.RemoteDisconnected, ConnectionResetError):
                            pass
                    else:
                        assert result.result(timeout=10)['phase'] == 'unconfirmed'
                for _ in range(160):
                    durable = json.loads(checkpoint.read_bytes())
                    if durable['outcome'] == 'Restored':
                        break
                    time.sleep(.05)
                assert durable['outcome'] == 'Restored' and durable['operationId'] == lost['operationId']
                assert native() == before
                if simultaneous:
                    assert probe() == '100'
                    processes = start()
                check_core()
                assert probe() == '101'
            lookup = 'firewall/operations/' + lost['operationId']
            assert api(lookup)['phase'] == 'unconfirmed'
            with approval(18183, 'allow', 'absent'):
                resolved = api(lookup)
                assert resolved['phase'] == 'restored' and all(resolved['checks'].values()), resolved
                assert api('firewall/rules/apply', lost) == resolved
            assert native() == before and probe() == '101'
            check_core()
            victims = 'guard, Core and Helper' if simultaneous else 'guard'
            check(f'killed {victims} after kernel edit, TCP 100 to 101, exact rollback, fresh checks and no replay ' +
                  lost['operationId'])
    assert allowed_service.accepted > 0 and denied_service.accepted == 0 and target_service.accepted > 0
    check(f'TCP accepted allowed={allowed_service.accepted} denied={denied_service.accepted} target={target_service.accepted}')
    env['ASPNETCORE_URLS'] = 'http://127.0.0.1:15514'
    check('separate peer allowed and denied TCP probes, synthetic control disconnect, external restoration and rule file identity')
finally:
    peer.terminate()
    peer.wait(timeout=3)

# Production startup with a synthetic pending row in this private boot only.
# Leave the same privileged Helper and UFW instance running throughout.
core, daemon = processes
core.terminate()
core.wait(timeout=15)
assert data == Path('/opt/server/data') and (data/'identity.db').is_file()
assert daemon.poll() is None and native() == before
disabled = dict(env, Modules__Firewall__Enabled='false')
as_server = dict(user=1101, group=1101, extra_groups=[], cwd=server, env=disabled)
marker = uuid.uuid4().hex


def journal_fixture(pending):
    subprocess.run(['python3', '-I', '-c', """
import sqlite3, sys
with sqlite3.connect('file:/opt/server/data/identity.db?mode=rw', uri=True) as db:
    op = sys.argv[1]
    if sys.argv[2] == '1':
        assert not db.execute('SELECT 1 FROM firewall_rule_operations WHERE pending=1').fetchone()
        db.execute('INSERT INTO firewall_rule_operations VALUES (?, ?, ?, 1, 0, zeroblob(32))', (op, op, op))
    else:
        assert db.execute('UPDATE firewall_rule_operations SET pending=0 WHERE operation_id=? AND pending=1 AND generation=0 AND protected_record=zeroblob(32)', (op,)).rowcount == 1
""", marker, str(pending)], check=True, timeout=10, **as_server)


journal_fixture(1)
refusal = subprocess.run([server/'RelaxKonOS.Server'], stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                         timeout=30, **as_server)
assert refusal.returncode != 0 and b'Firewall operations still require receipt verification' in refusal.stdout
assert native() == before and daemon.poll() is None
journal_fixture(0)
token = None
processes = subprocess.Popen([server/'RelaxKonOS.Server'], stdout=log, stderr=log, **as_server), daemon
for _ in range(180):
    assert processes[0].poll() is None
    try:
        api('gateway-proxy/squid/native/status', expected=401)
        break
    except ConnectionError:
        time.sleep(.15)
else:
    raise RuntimeError('disabled startup timed out')
api('firewall/policy', expected=404)
api('firewall/rules', expected=404)
assert daemon.poll() is None and native() == before
check('pending firewall journal blocked disabled startup, settled fixture allowed Core without routes, Helper and UFW unchanged')
