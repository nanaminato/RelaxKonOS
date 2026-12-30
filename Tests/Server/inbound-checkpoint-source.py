"""Exercise the real CLI, Core and expiry startup against an isolated TLS custodian."""
import base64
import hashlib
from http.server import BaseHTTPRequestHandler
from socketserver import ThreadingUnixStreamServer
import os
from pathlib import Path
import re
import shutil
import socket
import ssl
import subprocess
import threading
import uuid

assert Path.cwd() == Path('/work') and os.environ['HOME'] == '/work/home'
assert {name for _, name in socket.if_nameindex()} == {'lo'}
instance = os.environ['Observability__InstanceId']
route = '/v1/inbound/' + str(uuid.UUID(instance)) + '/latest'
challenge = 'X-RelaxKonOS-Challenge'
latest = Path('reference').read_bytes()
old = Path('earlier').read_bytes()
assert len(latest) == len(old) == 78 and latest != old
Path('openssl.cnf').write_text('[req]\ndistinguished_name=dn\n[dn]\n')

def openssl(*args):
    subprocess.run(['openssl', *args], capture_output=True, check=True, timeout=15)


def der(name):
    return ssl.PEM_cert_to_DER_cert(Path(name).read_text())


for name in ('root', 'other'):
    openssl('req', '-x509', '-newkey', 'rsa:2048', '-noenc', '-days', '1',
            '-config', 'openssl.cnf', '-subj', '/CN=' + name,
            '-addext', 'basicConstraints=critical,CA:TRUE,pathlen:0',
            '-addext', 'keyUsage=critical,keyCertSign', '-keyout', name + '.key', '-out', name)
openssl('req', '-new', '-newkey', 'rsa:2048', '-noenc', '-config', 'openssl.cnf',
        '-subj', '/CN=127.0.0.1', '-keyout', 'key', '-out', 'request')
Path('extensions').write_text('subjectAltName=IP:127.0.0.1\nextendedKeyUsage=serverAuth\n')
openssl('x509', '-req', '-in', 'request', '-CA', 'root', '-CAkey', 'root.key', '-days', '1',
        '-set_serial', '1', '-extfile', 'extensions', '-out', 'cert')
pin = hashlib.sha256(der('cert')).hexdigest().upper()
seen = set()
errors = []


class Custodian(BaseHTTPRequestHandler):
    def handle(self):
        try:
            super().handle()
        except (BrokenPipeError, ConnectionResetError):
            pass  # Certificate rejection can close the socket before the first request.

    def log_message(self, *args):
        pass

    def do_GET(self):
        nonce = self.headers.get(challenge, '')
        if (self.path != route or nonce in seen or not re.fullmatch('[A-F0-9]{64}', nonce)
                or 'no-store' not in self.headers.get('Cache-Control', '')
                or any(self.headers.get(name) for name in ('Authorization', 'Cookie', 'Content-Length'))):
            errors.append('unexpected request')
        seen.add(nonce)
        mode = self.server.mode
        body = {'stale': old, 'oversize': latest + latest, 'short': latest[:-1],
                'malformed': latest[:-1] + b'\r'}.get(mode, latest)
        self.send_response({'redirect': 307, 'missing': 404}.get(mode, 200))
        if mode == 'redirect':
            self.send_header('Location', route)
        if mode != 'cache':
            self.send_header('Cache-Control', 'no-store')
        self.send_header(challenge, '0' * 64 if mode == 'replay' else nonce)
        self.send_header('Content-Type', 'application/octet-stream')
        self.send_header('Content-Length', str(len(body)))
        self.end_headers()
        try:
            self.wfile.write(body)
        except OSError:
            pass  # The client rejects invalid headers before reading the body.


server = ThreadingUnixStreamServer('/run/relaxkonos-inbound-checkpoint.sock', Custodian)
context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
context.load_cert_chain('cert', 'key')
server.socket = context.wrap_socket(server.socket, server_side=True)
worker = threading.Thread(target=server.serve_forever, daemon=True)
worker.start()
url = 'https://127.0.0.1' + route
source = 'RELAXKONOS_INBOUND_RECOVERY_URL'
fingerprint = 'RELAXKONOS_INBOUND_RECOVERY_TLS_SHA256'
manual = 'RELAXKONOS_INBOUND_RECOVERY_CHECKPOINT'
cli = ('inbound-checkpoint', 'verify-latest')
expiry = ('proxy-expiry-worker',)


def invoke(mode, args=cli, *, expected=66, requests=1, changes=None):
    before = len(seen)
    server.mode = mode
    env = dict(os.environ, SSL_CERT_FILE='/work/root', PrivilegedHelper__SocketPath='/run/isolated.sock')
    env.update({source: url, fingerprint: pin})
    for name, value in (changes or {}).items():
        if value is None:
            env.pop(name)
        else:
            env[name] = value
    result = subprocess.run(['dotnet', '/server/RelaxKonOS.Server.dll', *args], env=env, capture_output=True,
                            input=b'', timeout=23)
    assert result.returncode == expected and not result.stdout and not result.stderr, (
        mode, args, result.returncode, len(result.stdout), len(result.stderr))
    assert len(seen) == before + requests and not errors, (mode, args, before, len(seen))


try:
    for change in ({source: None}, {fingerprint: None}, {source: None, fingerprint: None},
                   {source: url.replace(instance, str(uuid.uuid4()))}, {source: url.replace('https:', 'http:')},
                   {source: url + '?query'}, {source: url.replace('://', '://user@')}, {fingerprint: ''},
                   {manual: latest.decode().strip()}, {'Server__Mode': 'user'}):
        invoke('configuration', requests=0, changes=change)
    invoke('untrusted', requests=0, changes={'SSL_CERT_FILE': '/work/absent'})
    invoke('wrong pin', requests=0, changes={fingerprint: '0' * 64})
    invoke('current', expected=0)
    print('PASS HTTPS current reference accepted, mismatched host, trust, pin and ambiguous sources denied before GET')
    ca = 'RELAXKONOS_INBOUND_RECOVERY_CA_DER'
    authority = base64.b64encode(der('root')).decode()
    private = {ca: authority, 'SSL_CERT_FILE': '/work/absent'}
    invoke('private root', expected=0, changes=private)
    for value in ('', 'x' * 8193, authority + '\n', base64.b64encode(der('root') * 2).decode(),
                  base64.b64encode(der('cert')).decode(), base64.b64encode(der('other')).decode()):
        invoke('invalid or wrong private root', requests=0, changes={ca: value})
    invoke('private pin', requests=0, changes={**private, fingerprint: '0' * 64})
    invoke('private name', requests=0, changes={**private, source: url.replace('127.0.0.1', '127.0.0.2')})
    for service in ((), expiry):
        invoke('root without source', service, requests=0, changes={ca: authority, source: None, fingerprint: None})
    print('PASS private CA scoped to request, invalid CA, system fallback, wrong name, pin and lone CA refused')
    for mode in ('redirect', 'missing', 'cache', 'replay', 'oversize', 'short', 'malformed', 'stale'):
        invoke(mode)
    print('PASS redirect, missing, cacheable, replayed, oversized, short, malformed and superseded references refused')
    for service in ((), expiry):
        invoke('stale', service)
        invoke('replay', service)
    print('PASS Core and standalone expiry refused stale and replayed remote references independently with exit 66')
    for folder, destination in [('state', '/var/lib/relaxkonos/proxy/state'), ('config', '/etc/relaxkonos/proxy')]:
        for item in (Path('old') / folder).iterdir():
            shutil.copyfile(item, Path(destination) / item.name)
    for service in (cli, (), expiry):
        invoke('current', service)
    print('PASS coherent old ledger rejected by CLI, Core and standalone expiry against latest custodian response')
    for folder, destination in [('state', '/var/lib/relaxkonos/proxy/state'), ('config', '/etc/relaxkonos/proxy')]:
        for item in (Path('latest') / folder).iterdir():
            shutil.copyfile(item, Path(destination) / item.name)
    invoke('current', expected=0)
finally:
    server.shutdown()
    server.server_close()
    worker.join(5)
for service in (cli, (), expiry):
    invoke('offline', service, requests=0)
print('PASS restored current ledger accepted and custodian outage refused without cached fallback')
