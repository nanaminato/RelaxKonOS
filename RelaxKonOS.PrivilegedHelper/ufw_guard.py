"""One independently supervised UFW edit. Use /usr/bin/python3 -I -u.
Guard and peer have matching, operator-supplied profiles and private duplex stdio.
The Helper socket never accepts rules, probe endpoints, paths or programs.
"""
import argparse
import concurrent.futures
import contextlib
import datetime
import gettext
import hashlib
import ipaddress
import json
import os
from pathlib import Path
import secrets
import signal
import socket
import stat
import struct
import subprocess
import sys
import tempfile
import time
import uuid

RUN = Path('/run/relaxkonos-ufw')
STORE = Path('/var/lib/relaxkonos-ufw')


def require(ok):
    if not ok:
        raise ValueError('guard precondition failed')


def encode(value):
    return json.dumps(value, sort_keys=True, separators=(',', ':')).encode()


def digest(value):
    return hashlib.sha256(encode(value)).hexdigest()


def exchange(value):
    sys.stdout.buffer.write(encode(value) + b'\n')
    sys.stdout.buffer.flush()


def probe(source, server, port):
    try:
        with socket.socket() as client:
            client.settimeout(.85)
            client.bind((source, 0))
            client.connect((server, port))
            return 'open'
    except ConnectionRefusedError:
        return 'refused'
    except TimeoutError:
        return 'timeout'
    except OSError:
        return 'error'


def peer(p):
    ports = [p.allowed, p.denied, p.management]
    if getattr(p, 'direction', None) != 'outgoing':
        ports.append(p.port)
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        while line := sys.stdin.buffer.readline(512):
            nonce, profile = json.loads(line)
            require(profile == digest(vars(p)))
            exchange([nonce, list(pool.map(lambda port: probe(p.source, p.server, port), ports))])


def reject_packets(p):
    # A closed listener also returns ECONNREFUSED. Require a new hit on
    # the reviewed IPv4 chain, without clearing any counters.
    saved = subprocess.check_output(['/usr/sbin/iptables-save', '-c', '-t', 'filter'], text=True, timeout=1)
    if hasattr(p, 'direction'):
        chain = 'input' if p.direction == 'incoming' else 'output'
        expected = f'-A ufw-reject-{chain} {reject_jump("ufw")}'
    else:
        expected = kernel(p, 'reject')
    rows = (line.partition(' ') for line in saved.splitlines())
    counter, = [prefix for prefix, _, rule_text in rows if rule_text == expected]
    packets, size = counter[1:-1].split(':')
    require(counter.startswith('[') and counter.endswith(']') and packets.isdigit() and size.isdigit())
    return int(packets)


def challenge(p, action):
    nonce = secrets.token_hex(32)
    signal.alarm(4)
    try:
        if action == 'reject':
            initial = reject_packets(p)
        exchange([nonce, digest(vars(p))])
        reply, results = json.loads(sys.stdin.buffer.readline(512))
        require(reply == nonce)
        if getattr(p, 'direction', None) == 'outgoing':
            results.append(probe(p.server, p.source, p.port))
        allowed, denied, management, target = results
        if action == 'reject':
            require(target == 'refused' and reject_packets(p) == initial + 1)
        return dict(allowedPath=allowed == 'open' and (action != 'allow' or target == 'open'),
                    deniedPath=denied == 'timeout' and (action in ('allow', 'reject') or target == 'timeout'),
                    managementPath=management == 'open')
    except (OSError, ValueError, TypeError, subprocess.SubprocessError):
        return dict(allowedPath=False, deniedPath=False, managementPath=False)
    finally:
        signal.alarm(0)


def safe_dir(path):
    path.mkdir(mode=0o700, exist_ok=True)
    info = path.lstat()
    require(stat.S_ISDIR(info.st_mode) and info.st_uid == 0 and not info.st_mode & 0o077)


def references(port):
    path = Path('/etc/relaxkonos/ufw-server.json')
    if os.path.lexists(path.parent):
        info = path.parent.lstat()
        require(stat.S_ISDIR(info.st_mode) and info.st_uid == 0 and not info.st_mode & 0o022)
    if not os.path.lexists(path):
        return digest(None)
    info = path.lstat()
    require(stat.S_ISREG(info.st_mode) and info.st_uid == 0 and info.st_nlink == 1 and not info.st_mode & 0o077)

    def unique(items):
        require(len(dict(items)) == len(items))
        return dict(items)

    entries = json.loads(path.read_bytes(), object_pairs_hook=unique)
    require(isinstance(entries, dict) and (not entries if port is None else str(port) not in entries))
    for key, item in entries.items():
        require(key == str(int(key)) and 0 < int(key) <= 65535 and item['phase'] == 'held')
    return digest(entries)


@contextlib.contextmanager
def locked():
    from ufw.util import create_lock, release_lock
    lock = create_lock(lockfile='/run/ufw.lock')
    try:
        yield
    finally:
        release_lock(lock)


def rule(p, action):
    from ufw.common import UFWRule
    value = UFWRule(action, 'tcp', str(p.port), src=p.source)
    value.normalize()
    return value


RULE_JUMPS = {'allow': 'ACCEPT', 'deny': 'DROP', 'reject': 'REJECT --reject-with tcp-reset'}


def kernel(p, action):
    jump = RULE_JUMPS[action]
    return f'-A ufw-user-input -s {p.source}/32 -p tcp -m tcp --dport {p.port} -j {jump}'


def snapshot(p):
    from ufw.frontend import UFWFrontend
    from ufw.common import UFWRule
    backend = UFWFrontend(False).backend
    header = backend.get_status(verbose=True).split('\n\n', 1)[0]
    require(header.startswith('Status: active\n') and 'Default: deny (incoming)' in header)
    rows = backend.get_rules_ipv4()
    rows6 = backend.get_rules_ipv6()
    for row in [*rows, *rows6]:
        row.normalize()
    selector = rule(p, 'allow')
    indices = [i for i, row in enumerate(rows) if UFWRule.match(row, selector) != 1]
    require(len(indices) <= 1)
    action = 'absent'
    if indices:
        row = rows[indices[0]]
        action = row.action
        require(action in RULE_JUMPS and UFWRule.match(row, rule(p, action)) == 0)

    def chain(cmd, name):
        return subprocess.check_output([cmd, '-S', name], timeout=3, text=True).splitlines()

    lines = chain('/usr/sbin/iptables', 'ufw-user-input')
    prefix = kernel(p, 'allow').removesuffix('ACCEPT')
    positions = [i for i, line in enumerate(lines) if line.startswith(prefix)]
    require(len(indices) == len(positions) and (not indices or lines[positions[0]] == kernel(p, action)))

    def describe(rows):
        return [(str(row), row.get_comment()) for row in rows]

    state = dict(header=header, dual=backend.use_ipv6(), references=references(p.port),
                 rows=describe(rows), lines=lines, rows6=describe(rows6),
                 lines6=chain('/usr/sbin/ip6tables', 'ufw6-user-input') if backend.use_ipv6() else [])
    return backend, state, action, (indices or [len(rows)])[0], (positions or [len(lines)])[0]


def predict(p, state, row, position):
    rows, lines = state['rows'].copy(), state['lines'].copy()
    if p.before != 'absent':
        rows.pop(row)
        lines.pop(position)
    if p.after != 'absent':
        desired = rule(p, p.after)
        rows.insert(row, (str(desired), desired.get_comment()))
        lines.insert(position, kernel(p, p.after))
    return digest(dict(state, rows=rows, lines=lines))


def identity(info):
    return info.st_dev, info.st_ino, info.st_ctime_ns


def read_receipt(path, checkpoint=None):
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, 'rb') as stored:
        info = os.fstat(fd)
        require(stat.S_ISREG(info.st_mode) and not info.st_uid and not info.st_mode & 0o077
                and info.st_nlink == 1 and 0 < info.st_size <= 4096)
        if checkpoint is not None:
            require(identity(info) == checkpoint)
        data = stored.read(4097)
        require(len(data) == info.st_size and identity(path.lstat()) == identity(info))
    receipt = json.loads(data)
    require(encode(receipt) == data and receipt['operationId'] == path.name)
    return receipt


def save(path, receipt):
    with tempfile.NamedTemporaryFile(dir=STORE, delete=False) as stream:
        stream.write(encode(receipt))
        stream.flush()
        os.fsync(stream.fileno())
        os.replace(stream.name, path)
        checkpoint = identity(os.fstat(stream.fileno()))
    fd = os.open(STORE, os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)
    return checkpoint


class Guard:
    inspection = 'inspect'

    def __init__(self, p, lease):
        self.lease = lease
        self.p = p
        self.used = False
        self.dispatched = False
        self.until = time.monotonic() + 300
        self.expires = time.time() + 300
        self.profile = digest(vars(p))
        self.proposal = None

    def inspect(self):
        p = self.p
        require(not self.used and time.monotonic() < self.until and all(challenge(p, p.before).values()))
        with locked():
            _, state, action, row, position = snapshot(p)
        require(action == p.before)
        if self.proposal:
            require(self.proposal['native'] == digest(state))
            return self.proposal
        self.row = row
        session = secrets.token_hex(32)
        proposal = dict(source=p.source, port=str(p.port), before=p.before, after=p.after,
                        selector=digest(['in', 'tcp', p.source, 'any', p.port]),
                        native=digest(state), expected=predict(p, state, row, position),
                        references=state['references'], management=digest([p.server, p.management]),
                        console=digest([session, self.profile]),
                        expires=datetime.datetime.fromtimestamp(self.expires, datetime.timezone.utc).isoformat())
        proposal['recovery'] = digest([proposal, row, position])
        self.proposal = proposal
        return proposal

    def rollback_if_pending(self, path, pending, checkpoint):
        # A receipt cannot authorize an edit on its own. Only the live fork
        # has the exact reviewed row, ordered native snapshot and profile.
        safe_dir(STORE)
        # change(True) takes the UFW lock and compares the complete predicted
        # post-state, including installation references, before restoring.
        revision = self.change(True, path, pending, checkpoint)
        save(path, dict(pending, outcome='Restored', nativeRevision=revision))

    @contextlib.contextmanager
    def supervise(self, path, pending, checkpoint):
        # Fork only in the single-threaded root guard, before taking the UFW
        # lock. Keep the guard lease until compensation finishes even on SIGKILL.
        parent, child = socket.socketpair()
        try:
            pid = os.fork()
        except OSError:
            parent.close()
            child.close()
            raise
        if not pid:
            try:
                parent.close()
                os.setsid()
                # No Helper connection, listener, probe channel or arbitrary
                # inherited descriptor may keep the caller alive on guard loss.
                with open('/dev/null', 'r+b', buffering=0) as null:
                    for target in (0, 1, 2):
                        os.dup2(null.fileno(), target)
                keep = (child.fileno(), self.lease.fileno())
                for name in os.listdir('/proc/self/fd'):
                    fd = int(name)
                    if fd > 2 and fd not in keep:
                        with contextlib.suppress(OSError):
                            os.close(fd)
                child.sendall(b'+')
                if child.recv(1) == b'W':
                    child.sendall(b'+')
                    if child.recv(1) != b'D':
                        self.rollback_if_pending(path, pending, checkpoint)
                os._exit(0)
            except BaseException:
                os._exit(1)

        child.close()
        try:
            parent.settimeout(4)
            require(parent.recv(1) == b'+')
            yield parent
        finally:
            parent.close()
            _, status = os.waitpid(pid, 0)
            require(os.waitstatus_to_exitcode(status) == 0)

    def arm(self, restore, path, receipt, checkpoint, deadline, supervisor):
        require(read_receipt(path, checkpoint) == receipt)
        if not restore:
            require(time.monotonic() < self.until and time.time() < min(self.expires, deadline / 1000))
            self.dispatched = True
            supervisor.sendall(b'W')
            require(supervisor.recv(1) == b'+')
            if time.monotonic() >= self.until or time.time() >= min(self.expires, deadline / 1000):
                supervisor.sendall(b'D')
                self.dispatched = False
                raise TimeoutError()

    def change(self, restore, path, receipt, checkpoint=None, deadline=None, supervisor=None):
        p, proposal = self.p, self.proposal
        before, after = (p.after, p.before) if restore else (p.before, p.after)
        initial, target = (proposal['expected'], proposal['native']) if restore else (proposal['native'], proposal['expected'])
        with locked():
            backend, state, action, _, _ = snapshot(p)
            require(action == before and digest(state) == initial)
            desired = rule(p, before if after == 'absent' else after)
            if after == 'absent':
                desired.remove = True
            elif restore and before == 'absent' and self.row < len(state['rows']):
                desired.set_position(self.row + 1)
            self.arm(restore, path, receipt, checkpoint, deadline, supervisor)
            try:
                backend.set_rule(desired)
            except Exception:
                # The command may have committed despite an error. Only exact readback counts.
                pass
            _, current, observed, _, _ = snapshot(p)
            require(observed == after and digest(current) == target)
        return target

    def check(self, receipt):
        action = self.p.after if receipt['outcome'] == 'Applied' else self.p.before
        checks = challenge(self.p, action)
        with locked():
            _, current, _, _, _ = snapshot(self.p)
        return dict(nativeRevision=digest(current), **checks)

    def restore(self, path, receipt):
        require(receipt['outcome'] == 'Applied' and self.proposal and
                receipt['recoveryRevision'] == self.proposal['recovery'])
        revision = self.change(True, path, receipt)
        receipt.update(outcome='Restored', nativeRevision=revision)
        save(path, receipt)
        return receipt

    def handle(self, request):
        phase = request['phase']
        if phase == self.inspection:
            return self.inspect()
        op = str(uuid.UUID(request['id']))
        path = STORE / op
        if path.exists():
            receipt = read_receipt(path)
            require(receipt['profile'] == self.profile and receipt['recoveryRevision'] == request['recovery'])
            if phase == 'check':
                return self.check(receipt)
            if phase == 'restore':
                require(time.monotonic() < self.until)
                return self.restore(path, receipt)
            require(phase == 'receipt')
            return receipt

        require(phase == 'apply' and not self.used and self.proposal and
                request['recovery'] == self.proposal['recovery'])
        self.used = True
        receipt = dict(operationId=op, profile=self.profile, recoveryRevision=request['recovery'],
                       outcome='Unknown', nativeRevision='')
        path.touch(mode=0o600, exist_ok=False)
        checkpoint = save(path, receipt)
        try:
            require(all(challenge(self.p, self.p.before).values()))
            with self.supervise(path, receipt, checkpoint) as supervisor:
                revision = self.change(False, path, receipt, checkpoint, request['deadline'], supervisor)
                if all(challenge(self.p, self.p.after).values()):
                    require(read_receipt(path, checkpoint) == receipt)
                    receipt.update(outcome='Applied', nativeRevision=revision)
                    save(path, receipt)
                    supervisor.sendall(b'D')
                    return receipt
                # Closing without D also covers loss of the probe peer.
        except Exception:
            # An unavailable supervisor must refuse the operation before dispatch.
            # After dispatch only durable native evidence can settle the result.
            if self.dispatched:
                raise
            require(read_receipt(path, checkpoint) == receipt)
            receipt.update(outcome='Rejected', nativeRevision=self.proposal['native'])
            save(path, receipt)
            return receipt
        restored = dict(receipt, outcome='Restored', nativeRevision=self.proposal['native'])
        require(read_receipt(path) == restored)
        return restored


# Defaults are five independently observable writes. A crash between families
# must leave a state the live supervisor can recognize without a blind reload.
POLICY_FILES = ('/etc/default/ufw', '/etc/ufw/user.rules', '/etc/ufw/user6.rules')
FAMILIES = (('/usr/sbin/iptables', 'ufw'), ('/usr/sbin/ip6tables', 'ufw6'))
VERDICTS = {'allow': 'ACCEPT', 'deny': 'DROP', 'reject': 'REJECT'}
LIMIT = '-m limit --limit 3/min --limit-burst 10'
LOG = '-j LOG --log-prefix "[UFW BLOCK] "'


def trusted_file(name):
    path = Path(name)
    for directory in (path.parent, *path.parent.parents):
        info = directory.lstat()
        require(stat.S_ISDIR(info.st_mode) and not info.st_uid and not info.st_mode & 0o022)
    info = path.lstat()
    require(stat.S_ISREG(info.st_mode) and not info.st_uid and not info.st_gid and
            info.st_nlink == 1 and stat.S_IMODE(info.st_mode) in (0o600, 0o640, 0o644) and
            info.st_size <= 4 * 1024 * 1024 and not os.listxattr(path))
    return stat.S_IMODE(info.st_mode), path.read_bytes().decode()


def settings(data):
    return [line.strip() for line in data.splitlines() if line.strip() and not line.lstrip().startswith('#')]


def policy_file(index, data, chain, action, other):
    # Match exactly the settings and low-level log rules generated by stock
    # dual-stack UFW. Preserve comments, tuples, user ordering and file mode.
    inputs = dict(input=action, output=other) if chain == 'input' else dict(input=other, output=action)
    inputs['forward'] = 'deny'
    if index == 0:
        expected = [f'DEFAULT_{c.upper()}_POLICY="{VERDICTS[a]}"' for c, a in inputs.items()]
        expected += ['IPV6=yes', 'DEFAULT_APPLICATION_POLICY="SKIP"', 'MANAGE_BUILTINS=no',
                     'IPT_SYSCTL=/etc/ufw/sysctl.conf', 'IPT_MODULES=""']
        require(sorted(settings(data)) == sorted(expected))
        key = f'DEFAULT_{chain.upper()}_POLICY="'
        old = f'{key}{VERDICTS[action]}"\n'
        require(data.splitlines(keepends=True).count(old) == 1 and data.count(old) == 1)
        return data.replace(old, f'{key}@"\n')

    prefix = FAMILIES[index - 1][1]
    start = f'-A {prefix}-after-logging-'
    header = '### LOGGING ###\n'
    rows = [f'{start}{c} {LOG} {LIMIT}\n' for c, a in inputs.items() if a != 'allow']
    require(data.count(header) == 1 and header + ''.join(rows) in data and
            [line for line in data.splitlines(keepends=True) if line.startswith(start)] == rows)
    return data.replace(header + ''.join(rows), header)


def reject_jump(prefix):
    protocol = 'icmp6' if prefix == 'ufw6' else 'icmp'
    return f'-j REJECT --reject-with {protocol}-port-unreachable'


def builtin_policy(action):
    return 'ACCEPT' if action == 'allow' else 'DROP'


def generated(prefix, chain, action):
    jump = reject_jump(prefix) if action == 'reject' else f'-j {VERDICTS[action]}'
    return {
        f'{prefix}-skip-to-policy-{chain}': [jump],
        f'{prefix}-track-{chain}': [f'-p {proto} -m conntrack --ctstate NEW -j ACCEPT'
                                    for proto in ('tcp', 'udp')] if action == 'allow' else [],
        f'{prefix}-after-logging-{chain}': [f'{LIMIT} {LOG}'] if action != 'allow' else [],
        f'{prefix}-reject-{chain}': [jump] if action == 'reject' else []
    }


def filter_state(command, prefix):
    policies, chains = {}, {}
    for line in subprocess.check_output([command, '-S'], timeout=3, text=True).splitlines():
        op, name, *rest = line.split(' ', 2)
        if op == '-P':
            policies[name] = rest[0]
            chains[name] = []
        elif op == '-N':
            require(name.startswith(prefix + '-'))
            chains[name] = []
        else:
            require(op == '-A')
            chains[name].append(rest[0])
    require(set(policies) == {'INPUT', 'OUTPUT', 'FORWARD'})
    for name, target in policies.items():
        chain = name.lower()
        require(chains[name] == [f'-j {prefix}-{stage}-{chain}' for stage in
                                ('before-logging', 'before', 'after', 'after-logging', 'reject', 'track')])
        action = {'ACCEPT': 'allow', 'DROP': 'deny'}[target]
        # UFW keeps DROP on the built-in chain for both deny and reject.
        # Count it as REJECT only if both generated jumps agree exactly.
        if chains[f'{prefix}-reject-{chain}']:
            action = 'reject'
        require(target == builtin_policy(action))
        for key, rules in generated(prefix, chain, action).items():
            require(chains[key] == rules)
        policies[name] = VERDICTS[action]
    return policies, chains


def replace_filter(command, prefix, chain, before, after):
    # One nft transaction per family. Never force-stop UFW, flush a table,
    # reinstall user rules or run local init scripts.
    lines = ['*filter', f':{chain.upper()} {builtin_policy(after)} [0:0]']
    for op, action in [('-D', before), ('-A', after)]:
        for key, rules in generated(prefix, chain, action).items():
            lines.extend(f'{op} {key} {rule}' for rule in rules)
    subprocess.run([command + '-restore', '--noflush', '--wait', '3'], check=True,
                   input='\n'.join(lines + ['COMMIT', '']), text=True, timeout=6,
                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def replace_file(name, mode, data):
    path = Path(name)
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as stream:
        try:
            os.fchmod(stream.fileno(), mode)
            stream.write(data.encode())
            stream.flush()
            os.fsync(stream.fileno())
            os.replace(stream.name, path)
        finally:
            Path(stream.name).unlink(missing_ok=True)
    fd = os.open(path.parent, os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)


def defaults_state():
    files = [trusted_file(name) for name in POLICY_FILES]
    conf = trusted_file('/etc/ufw/ufw.conf')
    require(sorted(settings(conf[1])) == ['ENABLED=yes', 'LOGLEVEL=low'])
    extras = {}
    for name in ('before.rules', 'after.rules', 'before6.rules', 'after6.rules', 'before.init', 'after.init'):
        local = trusted_file('/etc/ufw/' + name)
        require(local[1] == Path('/usr/share/ufw', name).read_text())
        extras[name] = digest(local)
    return dict(references=references(None), config=conf, extras=extras, files=files,
                filters=[filter_state(*family) for family in FAMILIES])


def defaults_steps(p, state):
    import copy
    chain = 'input' if p.direction == 'incoming' else 'output'
    opposite = 'output' if chain == 'input' else 'input'
    steps = []
    after = copy.deepcopy(state)
    for i, (mode, data) in enumerate(state['files']):
        normalized = policy_file(i, data, chain, p.before, p.other)
        if i == 0:
            key = f'DEFAULT_{chain.upper()}_POLICY="'
            updated = data.replace(f'{key}{VERDICTS[p.before]}"\n', f'{key}{VERDICTS[p.after]}"\n')
        else:
            prefix = FAMILIES[i - 1][1]
            header = '### LOGGING ###\n'
            rows = ''.join(f'-A {prefix}-after-logging-{c} {LOG} {LIMIT}\n'
                           for c in ('input', 'output', 'forward')
                           if c == 'forward' or (p.after if c == chain else p.other) != 'allow')
            updated = normalized.replace(header, header + rows)
        require(normalized == policy_file(i, updated, chain, p.after, p.other))
        after['files'][i] = (mode, updated)
        steps.append((digest(after), (POLICY_FILES[i], mode, data, updated)))
    for i, (command, prefix) in enumerate(FAMILIES):
        require('(nf_tables)' in subprocess.check_output([command, '--version'], timeout=3, text=True))
        policies, chains = after['filters'][i]
        require(policies == {chain.upper(): VERDICTS[p.before], opposite.upper(): VERDICTS[p.other], 'FORWARD': 'DROP'})
        policies[chain.upper()] = VERDICTS[p.after]
        chains.update(generated(prefix, chain, p.after))
        steps.append((digest(after), (command, prefix, chain)))
    return steps


class DefaultsGuard(Guard):
    inspection = 'inspect-defaults'

    def inspect(self):
        p = self.p
        require(not self.used and time.monotonic() < self.until and all(challenge(p, p.before).values()))
        with locked():
            state = defaults_state()
            steps = defaults_steps(p, state)
        if self.proposal:
            require(self.proposal['native'] == digest(state))
            return self.proposal
        self.steps = steps
        incoming = p.direction == 'incoming'
        proposal = dict(beforeIncoming=p.before if incoming else p.other, beforeOutgoing=p.other if incoming else p.before,
                        incoming=p.after if incoming else p.other, outgoing=p.other if incoming else p.after,
                        native=digest(state), expected=steps[-1][0], references=state['references'],
                        management=digest([p.server, p.management]), console=digest([secrets.token_hex(32), self.profile]),
                        allowProbe=digest([self.profile, p.allowed]), denyProbe=digest([self.profile, p.denied]),
                        expires=datetime.datetime.fromtimestamp(self.expires, datetime.timezone.utc).isoformat())
        proposal['recovery'] = digest([proposal, [revision for revision, _ in steps]])
        self.proposal = proposal
        return proposal

    def change(self, restore, path, receipt, checkpoint=None, deadline=None, supervisor=None):
        p = self.p
        revisions = [self.proposal['native']] + [revision for revision, _ in self.steps]
        with locked():
            observed = digest(defaults_state())
            # Only the live supervisor with the unchanged pending receipt may
            # reverse a prefix. A later restore must see the entire after-state.
            if restore and checkpoint is not None:
                count = revisions.index(observed)
            else:
                count = len(self.steps)
                require(observed == revisions[-1 if restore else 0])
            self.arm(restore, path, receipt, checkpoint, deadline, supervisor)
            for i in (reversed(range(count)) if restore else range(count)):
                args = self.steps[i][1]
                if i < len(POLICY_FILES):
                    name, mode, old, new = args
                    if old != new:
                        replace_file(name, mode, old if restore else new)
                else:
                    replace_filter(*args, *((p.after, p.before) if restore else (p.before, p.after)))
                observed = digest(defaults_state())
                require(observed == revisions[i if restore else i + 1])
            return observed

    def check(self, receipt):
        checks = challenge(self.p, self.p.after if receipt['outcome'] == 'Applied' else self.p.before)
        with locked():
            return dict(nativeRevision=digest(defaults_state()), **checks)


def guard(p):
    require(os.geteuid() == 0)
    os.umask(0o077)
    os.environ['LC_ALL'] = 'C'
    gettext.install('ufw')
    sys.argv[0] = sys.executable

    def timeout(*_):
        raise TimeoutError()

    signal.signal(signal.SIGALRM, timeout)
    safe_dir(RUN)
    safe_dir(STORE)
    import fcntl
    with (RUN / 'active').open('w') as lease, socket.socket(socket.AF_UNIX) as listener:
        fcntl.flock(lease, fcntl.LOCK_EX | fcntl.LOCK_NB)
        endpoint = RUN / 'guard.sock'
        endpoint.unlink(missing_ok=True)
        listener.bind(str(endpoint))
        listener.listen(4)
        actor = (DefaultsGuard if hasattr(p, 'direction') else Guard)(p, lease)
        while True:
            client, _ = listener.accept()
            with client:
                try:
                    require(struct.unpack('3i', client.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))[1] == 0)
                    client.settimeout(3)
                    with client.makefile('rb') as stream:
                        request = stream.read(513)
                    require(len(request) <= 512)
                    reply = actor.handle(json.loads(request))
                    # System.Text.Json uses numeric enum values for this private receipt.
                    if 'outcome' in reply:
                        reply = dict(reply, outcome=['Unknown', 'Rejected', 'Applied', 'Restored'].index(reply['outcome']))
                        del reply['profile']
                    client.sendall(encode(reply))
                except Exception as error:
                    print('Guard refused request:', type(error).__name__, file=sys.stderr)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('role', choices=['guard', 'peer', 'defaults-guard', 'defaults-peer'])
    for name in ('source', 'server'):
        parser.add_argument(name, type=lambda s: str(ipaddress.IPv4Address(s)))
    for name in ('allowed', 'denied', 'management', 'port'):
        parser.add_argument(name, type=int)
    for name in ('before', 'after'):
        parser.add_argument(name, choices=['absent', *RULE_JUMPS])
    parser.add_argument('direction', nargs='?', choices=['incoming', 'outgoing'], default=argparse.SUPPRESS)
    parser.add_argument('other', nargs='?', choices=list(VERDICTS), default=argparse.SUPPRESS)
    p = parser.parse_args()
    role = vars(p).pop('role')
    require(len({p.allowed, p.denied, p.management}) == 3 and p.source != p.server and
            p.before != p.after and all(0 < port <= 65535 for port in (p.allowed, p.denied, p.management, p.port)))
    if role.startswith('defaults-'):
        require(hasattr(p, 'direction') and hasattr(p, 'other') and
                p.before in VERDICTS and p.after in VERDICTS and p.port not in (p.allowed, p.denied, p.management))
    else:
        require(not hasattr(p, 'direction') and not hasattr(p, 'other'))
    (peer if role.endswith('peer') else guard)(p)


if __name__ == '__main__':
    main()
