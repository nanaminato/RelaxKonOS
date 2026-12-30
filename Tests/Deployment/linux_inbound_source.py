"""Temporary HTTPS authority in the isolated LinuxSystem test boot only."""
from contextlib import contextmanager
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import re
import socket
import ssl
import subprocess
import threading


@contextmanager
def custodian(instance, previous, current, dropins, *, resume=False, persist=False):
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    assert {s[1] for s in socket.if_nameindex()} == {'lo'}
    path = '/v1/inbound/' + instance + '/latest'
    challenges = set()
    storage = Path('/opt/rk-independent')
    if not resume:
        storage.mkdir(mode=0o700)
    register = storage / 'history.db'

    def invoke(action, data=b'', expected=0):
        result = subprocess.run(['python3', '-I', '/opt/inbound_checkpoint_registry.py', action,
                                 str(register), instance], input=data, capture_output=True, timeout=10)
        assert result.returncode == expected and not result.stderr
        if action != 'latest':
            assert not result.stdout
        return result.stdout

    if not resume:
        invoke('enroll', previous)
        assert invoke('latest') == previous
        invoke('advance', previous + current)
        invoke('advance', previous + current, 66)
        invoke('advance', current + previous, 66)
        assert invoke('latest') == current
        print('PASS LinuxSystem operator registry advanced from previous to current, rejected stale writer and prior generation replay')
    else:
        current = invoke('latest')
        assert re.fullmatch(rb'RK-INBOUND-1-[0-9A-F]{64}\n', current)

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_GET(self):
            nonce = self.headers.get('X-RelaxKonOS-Challenge', '')
            assert self.path == path and re.fullmatch('[A-F0-9]{64}', nonce) and nonce not in challenges
            reference = invoke('latest')
            assert reference == current
            challenges.add(nonce)
            self.send_response(200)
            self.send_header('X-RelaxKonOS-Challenge', nonce)
            self.send_header('Cache-Control', 'no-store')
            self.send_header('Content-Type', 'application/octet-stream')
            self.send_header('Content-Length', str(len(reference)))
            self.end_headers()
            self.wfile.write(reference)

    def systemctl(*args):
        subprocess.run(['systemctl', *args], check=True, timeout=20)

    cert = Path('/opt/rk-source.pem')
    key = storage/'key.pem'
    cfg = storage/'openssl.cnf'
    if not resume:
        cfg.write_text('[req]\ndistinguished_name=dn\n[dn]\n')
        subprocess.run(['openssl', 'req', '-x509', '-newkey', 'rsa:2048', '-noenc', '-days', '1',
                        '-config', cfg, '-subj', '/CN=127.0.0.1', '-addext', 'subjectAltName=IP:127.0.0.1',
                        '-keyout', key, '-out', cert], check=True, capture_output=True, timeout=15)
        cert.chmod(0o644)
    pin = hashlib.sha256(ssl.PEM_cert_to_DER_cert(cert.read_text())).hexdigest().upper()
    port_file = storage/'port'
    origin = ThreadingHTTPServer(('127.0.0.1', int(port_file.read_text()) if resume else 0), Handler)
    if not resume:
        port_file.write_text(str(origin.server_port))
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    context.load_cert_chain(cert, key)
    origin.socket = context.wrap_socket(origin.socket, server_side=True)
    thread = threading.Thread(target=origin.serve_forever, daemon=True)
    thread.start()
    unit = Path('/etc/systemd/system/rk-source.socket')
    relay = unit.with_suffix('.service')
    target = f'127.0.0.1:{origin.server_port}'
    def provision(file, text):
        if resume:
            assert file.read_text() == text
        else:
            with file.open('x') as stream:
                stream.write(text)

    provision(unit, '[Socket]\nListenStream=/run/relaxkonos-inbound-checkpoint.sock\n'
                    'SocketUser=relaxkonos-server\nSocketMode=0600\nRemoveOnStop=yes\n')
    provision(relay, '[Service]\nUser=nobody\nGroup=nogroup\nNoNewPrivileges=yes\n'
                     f'ExecStart=/usr/lib/systemd/systemd-socket-proxyd {target}\n')
    for dropin in dropins:
        provision(dropin, '[Service]\nRestart=no\n'
                          f'Environment=SSL_CERT_FILE={cert}\n'
                          f'Environment=RELAXKONOS_INBOUND_RECOVERY_URL=https://{target}{path}\n'
                          f'Environment=RELAXKONOS_INBOUND_RECOVERY_TLS_SHA256={pin}\n')
    try:
        systemctl('daemon-reload')
        systemctl('start', unit.name)
        status = subprocess.check_output(['systemctl', 'show', 'relaxkonos-proxy-expiry.service',
                                          '-p', 'PrivateNetwork,RestrictAddressFamilies'], text=True).splitlines()
        assert 'PrivateNetwork=yes' in status and 'RestrictAddressFamilies=AF_UNIX' in status, status
        yield challenges
    finally:
        systemctl('stop', unit.name, relay.name)
        origin.shutdown()
        origin.server_close()
        thread.join(5)
        if not persist:
            for item in (cert, key, cfg, port_file, register, unit, relay, *dropins):
                item.unlink()
            storage.rmdir()
            for dropin in dropins:
                dropin.parent.rmdir()
        systemctl('daemon-reload')
