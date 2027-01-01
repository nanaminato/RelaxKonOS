"""Run with an unprivileged Linux test account and a published keeper directory."""
from contextlib import contextmanager
import base64
import hashlib
import http.client
import ipaddress
import json
import os
from pathlib import Path
import re
import secrets
import select
import shutil
import ssl
import subprocess
import sys
import tempfile
import uuid

header = 'X-RelaxKonOS-Challenge'
app = Path(sys.argv[1]).resolve(strict=True)
assert sys.platform == 'linux' and os.getuid() != 0 and __debug__


def openssl(*args):
    subprocess.run(['openssl', *args], check=True, capture_output=True, timeout=15)


def certificates(address):
    openssl('req', '-x509', '-newkey', 'rsa:2048', '-noenc', '-days', '1', '-subj', '/CN=Keeper test root',
            '-addext', 'basicConstraints=critical,CA:TRUE,pathlen:0', '-addext', 'keyUsage=critical,keyCertSign',
            '-keyout', 'root.key', '-out', 'root.pem')
    openssl('req', '-new', '-newkey', 'rsa:2048', '-noenc', '-subj', '/CN=Keeper test leaf',
            '-keyout', 'key.pem', '-out', 'request')
    Path('extensions').write_text('subjectAltName=IP:' + address + '\nextendedKeyUsage=serverAuth\n')
    openssl('x509', '-req', '-in', 'request', '-CA', 'root.pem', '-CAkey', 'root.key', '-days', '1',
            '-set_serial', '1', '-extfile', 'extensions', '-out', 'cert.pem')
    Path('root.key').unlink()


def line(process):
    if not select.select([process.stdout], [], [], 20)[0]:
        raise TimeoutError('keeper output')
    message = process.stdout.readline().decode().strip()
    if not message:
        raise RuntimeError('keeper exited: ' + str(process.poll()))
    return message


def refuse_bad_receipt(command, receipt):
    result = subprocess.run(command, input=receipt, capture_output=True, timeout=15)
    assert result.returncode == 64 and not result.stdout and not result.stderr


@contextmanager
def keeper(address, peer, instance, current, *, startup_checks=False):
    # Read-only mounts also prevent the reader from changing the operator's
    # database. Keep the host network to permit a real peer on the test LAN.
    command = ['bwrap', '--unshare-all', '--share-net', '--die-with-parent', '--clearenv',
               '--ro-bind', '/usr', '/usr', '--symlink', 'usr/bin', '/bin', '--symlink', 'usr/lib', '/lib',
               '--symlink', 'usr/lib64', '/lib64', '--dev', '/dev', '--proc', '/proc', '--tmpfs', '/tmp',
               '--ro-bind', str(app), '/keeper', '--ro-bind', str(Path.cwd()), '/operator',
               '--chdir', '/keeper', '--setenv', 'HOME', '/tmp', '--setenv', 'DOTNET_PROCESSOR_COUNT', '1',
               '/usr/bin/dotnet', '/keeper/InboundCheckpointKeeper.dll', address, '0', peer,
               instance, '/operator/history.db', '/operator/cert.pem', '/operator/key.pem']
    digest = hashlib.sha256(current).hexdigest().encode()
    receipt = f'{instance} {2:019d} '.encode() + digest + b'\n'
    if startup_checks:
        for bad in (b'', digest + b'\n', receipt[:-1], receipt[:-1] + b'\r\n',
                    receipt[:57] + b'z' * 64 + b'\n', receipt + b'\n',
                    str(uuid.uuid4()).encode() + receipt[36:], receipt[:37] + b'0' * 19 + receipt[56:]):
            refuse_bad_receipt(command, bad)
        print('PASS empty, truncated, CRLF, non-hexadecimal and surplus receipts rejected before listening')
    with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, bufsize=0) as process:
        try:
            process.stdin.write(receipt)
            process.stdin.close()
            ready = line(process)
            assert re.fullmatch('ready [0-9]{1,5}', ready)
            yield process, int(ready.split()[1])
        finally:
            if process.poll() is None:
                process.terminate()
                try:
                    process.wait(timeout=8)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait(timeout=5)


def checks(address, peer, instance, earlier, current, cross):
    assert str(uuid.UUID(instance)) == instance and earlier != current
    assert ipaddress.IPv4Address(address).is_private and ipaddress.IPv4Address(peer).is_private
    registry = app/'inbound_checkpoint_registry.py'
    db = Path.cwd()/'history.db'

    def operator(action, data):
        result = subprocess.run(['python3', '-IB', registry, action, db, instance],
                                input=data, capture_output=True, timeout=10)
        assert result.returncode == 0 and not result.stdout and not result.stderr

    certificates(address)
    operator('enroll', earlier)
    shutil.copyfile(db, 'previous')
    operator('advance', earlier + current)
    db.rename('newest')
    Path('previous').rename(db)
    # The register is coherent and accepted by itself, but the operator has
    # an independent receipt for a later generation.
    assert subprocess.check_output(['python3', '-IB', registry, 'latest', db, instance], timeout=10) == earlier
    route = '/v1/inbound/' + instance + '/latest'
    with keeper(address, peer, instance, current, startup_checks=not cross) as (process, port):
        if cross:
            der = lambda path: ssl.PEM_cert_to_DER_cert(Path(path).read_text())
            print(json.dumps(dict(Url=f'https://{address}:{port}{route}',
                                  Pin=hashlib.sha256(der('cert.pem')).hexdigest().upper(),
                                  Authority=base64.b64encode(der('root.pem')).decode())), flush=True)
            assert input() == 'RESTORE'
            assert [line(process) for _ in range(2)] == ['registry refused'] * 2
            Path('newest').replace(db)
            print('RESTORED', flush=True)
            assert input() == 'FINISH'
            assert [line(process) for _ in range(2)] == ['registry served'] * 2
            assert not select.select([process.stdout], [], [], .3)[0]
            print('PASS Ubuntu keeper refused two rolled-back reads then served two matching Windows service requests', flush=True)
            return

        context = ssl.create_default_context(cafile='root.pem')

        def request(expected, path=route, method='GET', extra=None):
            nonce = secrets.token_hex(32).upper()
            client = http.client.HTTPSConnection(address, port, context=context, timeout=10)
            try:
                client.request(method, path, headers={header: nonce, **(extra or {})})
                response = client.getresponse()
                body = response.read()
                assert response.status == expected and response.getheader('Cache-Control') == 'no-store'
                if expected == 200:
                    assert response.getheader(header) == nonce and body == current
                    assert response.getheader('Content-Type') == 'application/octet-stream'
                    assert response.getheader('Content-Length') == '78'
                else:
                    assert not body and not response.getheader(header)
            finally:
                client.close()

        request(503)
        assert line(process) == 'registry refused'
        Path('newest').replace(db)
        request(200)
        assert line(process) == 'registry served'
        print('PASS coherent database rollback refused with 503 despite valid history, restored registry read over TLS')
        for path in (route + '?x', route + '/', route.replace(instance, str(uuid.uuid4())), '/x/..' + route):
            request(400, path=path)
        for extra in ({header: 'BAD'}, {'Cookie': 'no'}, {'Authorization': 'no'}):
            request(400, extra=extra)
        request(400, method='POST')
        db.rename('missing')
        request(503)
        assert line(process) == 'registry refused' and not db.exists()
        Path('missing').rename(db)
        request(200)
        assert line(process) == 'registry served'
        saved = db.read_bytes()
        db.write_bytes(b'broken')
        request(503)
        assert line(process) == 'registry refused'
        assert db.read_bytes() == b'broken'
        db.write_bytes(saved)
        request(200)
        assert line(process) == 'registry served'
        assert db.read_bytes() == saved
        print('PASS damaged database blocked without rewriting or returning the cached reference')
        print('PASS wrong instance, normalized path, query, credentials, malformed challenge, write and missing register denied')
    with keeper(address, '127.0.0.2', instance, current) as (process, port):
        try:
            request(200)
        except (ConnectionError, ssl.SSLError, http.client.RemoteDisconnected):
            assert process.poll() is None
        else:
            raise AssertionError('unexpected peer accepted')
        print('PASS unauthorized source refused before HTTP with read-only operator mounts')


os.umask(0o077)
with tempfile.TemporaryDirectory() as scratch:
    os.chdir(scratch)
    if len(sys.argv) == 2:
        checks('127.0.0.1', '127.0.0.1', str(uuid.uuid4()), b'RK-INBOUND-1-' + b'A'*64 + b'\n',
               b'RK-INBOUND-1-' + b'B'*64 + b'\n', False)
    else:
        assert len(sys.argv) == 5 and sys.argv[2] == '--cross-host'
        identity, old, new = input().split()
        checks(sys.argv[3], sys.argv[4], identity, old.encode() + b'\n', new.encode() + b'\n', True)
