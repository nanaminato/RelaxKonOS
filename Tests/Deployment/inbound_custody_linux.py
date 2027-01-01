"""Run only in a disposable Linux container with a fresh /fixture tmpfs."""
import base64
from concurrent.futures import ThreadPoolExecutor
import hashlib
import select
import socket
import threading
import os
from pathlib import Path
import secrets
import subprocess
import sys
import uuid

root = Path('/fixture')
if not (__debug__ and os.getuid() == 0 and root.is_mount() and not any(root.iterdir())):
    raise SystemExit('requires disposable tmpfs')
os.umask(0o077)
operator, escrow = 1654, 1655
dbdir, custody = root/'operator', root/'custody'
for path, uid in ((dbdir, operator), (custody, escrow)):
    path.mkdir(mode=0o700)
    os.chown(path, uid, uid)

instance = str(uuid.uuid4())
assert {n for _, n in socket.if_nameindex()} == {'lo'}
account = 1656
work = Path('/work')
assert work.is_mount() and not any(work.iterdir())
(work/'home').mkdir()
os.chown(work/'home', account, account)
for path in (Path('/var/lib/relaxkonos/proxy'), Path('/etc/relaxkonos/proxy')):
    assert path.is_mount() and not any(path.iterdir()) and path.stat().st_uid == account
    assert path.stat().st_mode & 0o077 == 0
env = dict(HOME='/work/home', PrivilegedHelper__SocketPath='/run/isolated.sock', Observability__InstanceId=instance, PATH='/usr/bin', DOTNET_PROCESSOR_COUNT='1')

def server(*args, code=0):
    child = subprocess.run(['/usr/bin/dotnet', *args], env=env, cwd=work, user=account, group=account,
                           extra_groups=[], capture_output=True, timeout=22)
    assert child.returncode == code, (args[-1], child.returncode, code, len(child.stderr))
    return child.stdout

server('/test/RelaxKonOS.Server.Tests.dll', '--inbound-checkpoint-fixture')
cli = ['/server/RelaxKonOS.Server.dll', 'inbound-checkpoint']

def restore(generation):
    for src, folder in [('state', '/var/lib/relaxkonos/proxy/state'), ('config', '/etc/relaxkonos/proxy')]:
        target = Path(folder)
        target.mkdir(exist_ok=True)
        os.chown(target, account, account)
        for item in (work/generation/src).iterdir():
            out = target/item.name
            out.write_bytes(item.read_bytes())
            os.chown(out, account, account)

restore('old')
a = server(*cli, 'export')
restore('latest')
b = server(*cli, 'export')
assert len(a) == len(b) == 78 and a != b
c = b'RK-INBOUND-1-' + b'C'*64 + b'\n'
print('PASS isolated Server exported distinct encrypted generations for one installation')
da, db, dc = [hashlib.sha256(value).hexdigest().encode() + b'\n' for value in (a, b, c)]
registry = dbdir/'history.db'


def run(uid, *args, data=b'', code=0):
    child = subprocess.run(args, input=data, user=uid, group=uid, extra_groups=[], capture_output=True, timeout=20)
    assert child.returncode == code, (args[0], child.returncode, code)
    if code:
        assert not child.stdout
    return child.stdout


def register(action, data):
    return run(operator, sys.executable, '-IB', '/keeper/inbound_checkpoint_registry.py',
               action, registry, instance, data=data)


def record(action, revision, data=b'', code=0, uid=escrow, identity=instance):
    return run(uid, sys.executable, '-IB', '/custody.py', action, custody, identity, str(revision),
               data=data, code=code)


record('deliver', 1, code=66)
record('enroll', 1, da)
record('enroll', 1, da, 66)
record('advance', 2, dc + db, 66)
record('advance', 2, da + db)
record('advance', 3, db + da, 66)
record('deliver', 1, code=66)
record('deliver', 2, code=66, identity=str(uuid.uuid4()))
record('deliver', 2, code=66, uid=operator)
record('advance', 3, db + dc, 66, uid=operator)
run(operator, 'test', '!', '-r', custody)
run(escrow, 'test', '!', '-r', dbdir)
print('PASS separate UIDs, no registry access by custodian, no digest access by registry, stale and replay denied')
head = custody/'0000000000000000002.receipt'
os.chmod(head, 0o440)
record('deliver', 2, code=66)
os.chmod(head, 0o400)
head.rename(root/'held')
head.symlink_to(root/'held')
record('deliver', 2, code=66)
head.unlink()
(root/'held').rename(head)
os.link(head, root/'alias')
record('deliver', 2, code=66)
(root/'alias').unlink()
receipt = record('deliver', 2)
assert receipt == f'{instance} {2:019d} '.encode() + db
print('PASS broad permissions, symlink and hard link refused; exact custody receipt recovered')
register('enroll', a)
register('advance', a+b)
run(operator, 'openssl', 'req', '-x509', '-newkey', 'rsa:2048', '-noenc', '-days', '1',
    '-subj', '/CN=local-root', '-addext', 'basicConstraints=critical,CA:TRUE,pathlen:0',
    '-addext', 'keyUsage=critical,keyCertSign', '-keyout', dbdir/'root.key', '-out', dbdir/'root.pem')
run(operator, 'openssl', 'req', '-new', '-newkey', 'rsa:2048', '-noenc', '-subj', '/CN=127.0.0.1',
    '-keyout', dbdir/'key.pem', '-out', dbdir/'request')
(dbdir/'ext').write_text('subjectAltName=IP:127.0.0.1\nextendedKeyUsage=serverAuth\n')
os.chown(dbdir/'ext', operator, operator)
run(operator, 'openssl', 'x509', '-req', '-in', dbdir/'request', '-CA', dbdir/'root.pem', '-CAkey', dbdir/'root.key',
    '-days', '1', '-set_serial', '1', '-extfile', dbdir/'ext', '-out', dbdir/'cert.pem')
(dbdir/'root.key').unlink()
command = ['/usr/bin/dotnet', '/keeper/InboundCheckpointKeeper.dll', '127.0.0.1', '0', '127.0.0.1',
           instance, registry, dbdir/'cert.pem', dbdir/'key.pem']
for bad in (db, receipt[:-1], receipt+b'\n', str(uuid.uuid4()).encode()+receipt[36:],
            receipt[:37]+b'0'*19+receipt[56:], receipt[:57]+b'Z'*64+b'\n'):
    run(operator, *command, data=bad, code=64)
print('PASS keeper refuses bare digest, foreign instance, invalid ordinal, digest and framing before listening')

with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, user=operator,
                      group=operator, extra_groups=[], bufsize=0) as keeper:
    try:
        keeper.stdin.write(receipt)
        keeper.stdin.close()
        assert select.select([keeper.stdout], [], [], 20)[0]
        ready, port = keeper.stdout.readline().split()
        assert ready == b'ready'
        def request(status):
            challenge = secrets.token_hex(32).upper()
            data = run(operator, 'curl', '-q', '--silent', '--show-error', '--http1.1', '--noproxy', '*',
                       '--max-time', '12', '--cacert', dbdir/'root.pem', '--include',
                       '-H', 'X-RelaxKonOS-Challenge: ' + challenge,
                       f'https://127.0.0.1:{int(port)}/v1/inbound/{instance}/latest')
            headers, body = data.split(b'\r\n\r\n', 1)
            assert int(headers.split()[1]) == status and body == (b if status == 200 else b'')
            if status == 200:
                assert ('X-RelaxKonOS-Challenge: ' + challenge).encode() in headers.split(b'\r\n')

        request(200)
        def der(file):
            return run(operator, 'openssl', 'x509', '-in', dbdir/file, '-outform', 'DER')

        env.update(RELAXKONOS_INBOUND_RECOVERY_URL=f'https://127.0.0.1:{int(port)}/v1/inbound/{instance}/latest',
                   RELAXKONOS_INBOUND_RECOVERY_TLS_SHA256=hashlib.sha256(der('cert.pem')).hexdigest().upper(),
                   RELAXKONOS_INBOUND_RECOVERY_CA_DER=base64.b64encode(der('root.pem')).decode())
        def relay():
            with socket.socket(socket.AF_UNIX) as listener:
                path = '/run/relaxkonos-inbound-checkpoint.sock'
                listener.bind(path)
                os.chown(path, account, account)
                listener.listen(1)
                ready.set()
                for _ in range(5):
                    downstream, _ = listener.accept()
                    with downstream, socket.create_connection(('127.0.0.1', int(port)), timeout=10) as upstream:
                        peers = {downstream: upstream, upstream: downstream}
                        while peers:
                            readable, _, _ = select.select(list(peers), [], [], 12)
                            assert readable
                            for peer in readable:
                                data = peer.recv(65536)
                                if not data:
                                    peers.clear()
                                    break
                                peers[peer].sendall(data)
                    relayed.append(True)

        ready = threading.Event()
        relayed = []
        thread = threading.Thread(target=relay, daemon=True)
        thread.start()
        assert ready.wait(5)
        assert not server(*cli, 'verify-latest')
        restore('old')
        assert not server(*cli, 'verify-latest', code=66)
        assert not server(cli[0], code=66)
        assert not server(cli[0], 'proxy-expiry-worker', code=66)
        restore('latest')
        assert not server(*cli, 'verify-latest')
        thread.join(5)
        assert len(relayed) == 5
        print('PASS actual Server and Unix relay: latest accepted, pre-revocation verify, Core and expiry refused, latest restored')
        for args in ((*cli, 'verify-latest'), (cli[0],), (cli[0], 'proxy-expiry-worker')):
            assert not server(*args, code=66)
        print('PASS relay outage refused by CLI, Core and standalone expiry without cached fallback')
        registry.rename(dbdir/'good')
        register('enroll', b)
        request(503)  # Same reference, wrong revision.
        registry.unlink()
        register('enroll', a)
        register('advance', a+c)
        request(503)  # Right revision, wrong digest.
        (dbdir/'good').replace(registry)
        request(200)
        print('PASS TLS 200/503/503/200 for current, same digest wrong revision, same revision wrong digest, restored')
    finally:
        keeper.terminate()
        keeper.wait(timeout=10)

# Simulate concurrent operators with the same head. A stale request cannot
# overwrite the winning ordinal, even if it proposes a different new digest.
def advance(candidate):
    return subprocess.run([sys.executable, '-IB', '/custody.py', 'advance', custody, instance, '3'],
                          user=escrow, group=escrow, extra_groups=[], input=db+candidate,
                          capture_output=True, timeout=10)

candidates = [dc, hashlib.sha256(b'competing export').hexdigest().encode() + b'\n']
with ThreadPoolExecutor(2) as workers:
    results = list(workers.map(advance, candidates))
assert sorted(item.returncode for item in results) == [0, 66]
assert all(not item.stdout and not item.stderr for item in results)
winner = candidates[next(i for i, item in enumerate(results) if item.returncode == 0)]
assert record('deliver', 3) == f'{instance} {3:019d} '.encode() + winner
record('deliver', 2, code=66)
head.rename(root/'gap')
record('deliver', 3, code=66)
record('deliver', 2, code=66)
(root/'gap').rename(head)
partial = custody/'0000000000000000004.receipt'
partial.touch(mode=0o400)
os.chown(partial, escrow, escrow)
record('deliver', 3, code=66)
record('deliver', 4, code=66)
record('advance', 4, winner + dc, 66)
assert partial.stat().st_size == 0
print('PASS one concurrent custody advance, stale ordinal, gap and interrupted append refused without repair')
