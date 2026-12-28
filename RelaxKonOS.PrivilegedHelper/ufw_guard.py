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


def peer(p):
    def probe(port):
        try:
            with socket.socket() as client:
                client.settimeout(.85)
                client.bind((p.source, 0))
                client.connect((p.server, port))
                return 'open'
        except TimeoutError:
            return 'timeout'
        except OSError:
            return 'error'

    ports = [p.allowed, p.denied, p.management, p.port]
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        while line := sys.stdin.buffer.readline(512):
            nonce, profile = json.loads(line)
            require(profile == digest(vars(p)))
            exchange([nonce, list(pool.map(probe, ports))])


def challenge(p, action):
    nonce = secrets.token_hex(32)
    signal.alarm(4)
    try:
        exchange([nonce, digest(vars(p))])
        reply, results = json.loads(sys.stdin.buffer.readline(512))
        require(reply == nonce)
        allowed, denied, management, target = results
        return dict(allowedPath=allowed == 'open' and (action != 'allow' or target == 'open'),
                    deniedPath=denied == 'timeout' and (action == 'allow' or target == 'timeout'),
                    managementPath=management == 'open')
    except (OSError, ValueError, TypeError):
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
    require(isinstance(entries, dict) and str(port) not in entries)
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


def kernel(p, action):
    jump = 'ACCEPT' if action == 'allow' else 'DROP'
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
        require(action in ('allow', 'deny') and UFWRule.match(row, rule(p, action)) == 0)

    def chain(cmd, name):
        return subprocess.check_output([cmd, '-S', name], timeout=3, text=True).splitlines()

    lines = chain('/usr/sbin/iptables', 'ufw-user-input')
    positions = [i for i, line in enumerate(lines) if line in (kernel(p, 'allow'), kernel(p, 'deny'))]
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
        if phase == 'inspect':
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
        actor = Guard(p, lease)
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
    parser.add_argument('role', choices=['guard', 'peer'])
    for name in ('source', 'server'):
        parser.add_argument(name, type=lambda s: str(ipaddress.IPv4Address(s)))
    for name in ('allowed', 'denied', 'management', 'port'):
        parser.add_argument(name, type=int)
    for name in ('before', 'after'):
        parser.add_argument(name, choices=['absent', 'allow', 'deny'])
    p = parser.parse_args()
    role = vars(p).pop('role')
    require(len({p.allowed, p.denied, p.management}) == 3 and p.source != p.server and
            p.before != p.after and all(0 < port <= 65535 for port in (p.allowed, p.denied, p.management, p.port)))
    (peer if role == 'peer' else guard)(p)


if __name__ == '__main__':
    main()
