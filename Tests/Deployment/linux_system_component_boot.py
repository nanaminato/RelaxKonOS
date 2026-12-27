"""Run only via linux_system_guardian_boot.sh --component-center in a private boot."""
import hashlib
import http.server
import json
import os
from pathlib import Path
import re
import secrets
import socket
import ssl
import subprocess
import threading
import time
import uuid

if not __debug__:
    raise RuntimeError('Private boot assertions required')
assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {item[1] for item in socket.if_nameindex()} == {'lo'}
assert Path('/usr/local').samefile('/opt/local') and not any(Path('/usr/local').iterdir())
assert not Path('/var/lib/relaxkonos').exists() and not Path('/opt/relaxkonos').exists()
assert not Path('/etc/systemd/system/relaxkonos-sing-box.service').exists()
bundle, = [file.parent for file in Path('/opt/bundle').rglob('manifest.json')
           if (file.parent/'deployment/bootstrap/install-relaxkonos.sh').is_file()]


def run(*args, timeout=110):
    result = subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=timeout)
    if result.returncode:
        for line in result.stdout.splitlines()[-20:]:
            if not re.search('secret|password|token|key|credential|authorization|[0-9a-f]{20}', line, re.I):
                print(line[:180])
        raise AssertionError((args[0], result.returncode))
    return result.stdout.strip()


def pid(unit):
    return int(run('systemctl', 'show', 'relaxkonos-' + unit, '-p', 'MainPID', '--value'))


os.chdir('/opt')
run('ip', 'address', 'add', '192.168.246.11/32', 'dev', 'lo')
assert not run('ip', 'route', 'show', 'default')
run('tar', '-xzf', 'component.tar.gz', '--no-same-owner')
client = Path('/opt/check/RelaxKonOS.Installation.Tests')
client.chmod(0o755)
archives = {'sing-box-1.13.21-linux-amd64.tar.gz': '24f9ef8e7234e13e71e74c3598a4164c5fe07b7b67ccc6e96cf68b54789f72cd',
            'sing-box-1.14.3-linux-amd64.tar.gz': 'e2bdf179c15a3652955dc44867e33ca0965c9c9b91b34267dcc5a5d639a5feee'}
for name, digest in archives.items():
    assert hashlib.sha256(Path(name).read_bytes()).hexdigest() == digest
assert not Path('publisher-private.pem').exists()
policy = json.loads(Path('policy.json').read_bytes())
assert policy['sourceId'] == 'rk-cc74' and policy['runtimeId'] == 'sing-box'
assert policy['baseUri'] == 'https://192.168.246.11:18443/'
assert policy['privateNetworks'] == [{'cidr': '192.168.246.11/32', 'port': 18443}]

# Both the Helper and the client must validate the certificate using system trust.
Path('/etc/ssl/certs').mkdir(parents=True)
Path('/etc/ssl/openssl.cnf').touch()
run('openssl', 'req', '-newkey', 'rsa:2048', '-nodes', '-x509', '-days', '1', '-subj', '/CN=Private boot CA',
    '-addext', 'basicConstraints=critical,CA:TRUE', '-keyout', 'ca.key', '-out', '/etc/ssl/certs/ca-certificates.crt')
run('openssl', 'req', '-newkey', 'rsa:2048', '-nodes', '-subj', '/CN=Private boot', '-out', 'tls.csr', '-keyout', 'tls.key')
Path('extensions').write_text('subjectAltName=IP:127.0.0.1,IP:192.168.246.11\nextendedKeyUsage=serverAuth\n')
run('openssl', 'x509', '-req', '-in', 'tls.csr', '-days', '1', '-CA', '/etc/ssl/certs/ca-certificates.crt',
    '-CAkey', 'ca.key', '-set_serial', '1', '-extfile', 'extensions', '-out', 'tls.crt')
Path('ca.key').unlink()
Path('tls.pass').touch(mode=0o600)
Path('tls.pass').write_text(secrets.token_hex(24))
run('openssl', 'pkcs12', '-export', '-inkey', 'tls.key', '-in', 'tls.crt', '-out', 'tls.pfx', '-passout', 'file:tls.pass')
Path('tls.pfx').chmod(0o600)


cancellation = Path('check-cancellation').exists()
gate = Path('/opt/download.json')


class Mirror(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def copyfile(self, source, output):
        if cancellation and self.path.endswith('.tar.gz'):
            chunk = source.read(65536)
            output.write(chunk)
            output.flush()
            temporary = gate.with_suffix('.tmp')
            temporary.write_text(json.dumps(dict(bytesSent=len(chunk), path=self.path)))
            temporary.replace(gate)
            time.sleep(45)
        try:
            super().copyfile(source, output)
        except (BrokenPipeError, ConnectionResetError):
            if not cancellation:
                raise

    def send_head(self):
        if self.path not in {'/catalog.json', *('/' + name for name in archives)}:
            self.send_error(404)
            return None
        return super().send_head()


mirror = http.server.ThreadingHTTPServer(('192.168.246.11', 18443), Mirror)
tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
tls.load_cert_chain('tls.crt', 'tls.key')
mirror.socket = tls.wrap_socket(mirror.socket, server_side=True)
threading.Thread(target=mirror.serve_forever, daemon=True).start()
password = secrets.token_urlsafe(32)
encoded = subprocess.check_output(['openssl', 'passwd', '-6', '-stdin'], text=True, input=password+'\n').strip()
shadow = Path('/etc/shadow')
shadow.write_text(shadow.read_text().replace('rktest:!:', 'rktest:'+encoded+':'))
Path('/etc/pam.d/common-auth').write_text('auth required pam_unix.so\n')
Path('/etc/pam.d/common-account').write_text('account required pam_unix.so\n')
Path('/etc/pam.d/sudo').write_text('@include common-auth\n@include common-account\n')
run('bash', bundle/'deployment/bootstrap/install-relaxkonos.sh', '--non-interactive', '--mode', 'system',
    '--bundle', bundle, '--network', 'local', '--server-port', '5000', '--file-access', 'restricted',
    '--administrator-file-access', 'restricted', '--root-file-access', 'restricted',
    '--guardian-enabled', 'false', '--auto-start', 'true', '--certificate-mode', 'custom',
    '--certificate-path', '/opt/tls.pfx', '--certificate-password-file', '/opt/tls.pass')
helper = Path('/proc/%d/exe' % pid('privileged-helper')).resolve(strict=True)
assert helper.samefile('/usr/local/lib/relaxkonos/privileged-helper/RelaxKonOS.PrivilegedHelper')
Path('/etc/sudoers').write_text(f'root ALL=(ALL) ALL\nrktest ALL=(root) {helper}\n@includedir /etc/sudoers.d\n')
Path('/etc/sudoers').chmod(0o440)
run('sudo', '-n', '-l', '-U', 'rktest', '-u', 'root', '--', helper)


def ready():
    for _ in range(45):
        if subprocess.run(['curl', '-fsS', '--max-time', '2', 'https://127.0.0.1:5000/healthz'],
                          stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL).returncode == 0:
            return
        time.sleep(1)
    raise AssertionError('HTTPS health check failed')


def confirm(revision):
    result = json.loads(run(helper, 'runtime-source', 'inspect', '/opt/policy.json'))
    run(helper, 'runtime-source', 'confirm', '/opt/policy.json', str(revision), result['confirmationFingerprint'])


ready()
confirm(0)
print('PASS HTTPS Server, installed Helper and signed source registered')
try:
    mode = '--component-center-cancel-host' if cancellation else '--component-center-host'
    versions = ['rk-cc74-v1.13.21'] if cancellation else ['rk-cc74-v1.13.21', 'rk-cc74-v1.14.3']
    result = subprocess.run([client, mode, *['https://127.0.0.1:5000/']*2, 'rktest', 'rk-cc74', *versions, '/opt/evidence'],
                            env=dict(os.environ, RK_CC_PASSWORD=password, RK_CC_ADMIN_PASSWORD=password,
                                     RK_CC_DOWNLOAD_GATE=str(gate), HOME='/root'),
                            timeout=260, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    for line in result.stdout.splitlines():
        if line.startswith(('PASS: Host ', 'FAIL: Host ', 'Host acceptance stopped', 'Host cancellation stopped')):
            print(line)
    if result.returncode:
        print('Client exit', result.returncode)
        ledger = Path('/var/lib/relaxkonos/proxy-server/state/archive-state.json')
        if ledger.is_file():
            state = json.loads(ledger.read_bytes())
            for item in [state.get('pending'), state.get('removal'), *state.get('receipts', [])]:
                if item:
                    for field in ['stage', 'outcome', 'problemCode', 'recoveryProblemCode']:
                        value = str(item.get(field) or '')
                        if re.fullmatch(r'[a-zA-Z0-9_.-]{1,96}', value):
                            print('Helper', field, value)
        raise AssertionError('Component lifecycle failed')
    pattern = 'component-cancel-*/cancellation.json' if cancellation else 'component-host-*/evidence.json'
    evidence, = Path('/opt/evidence').glob(pattern)
    report = json.loads(evidence.read_bytes())
    assert report['state'] == 'passed'
    # Keep only reproducible identifiers and measured values in the host log.
    # Never dump task envelopes, the signed source policy or client credentials.
    print('PASS component assertions', int(report['checks']))
    if cancellation:
        tasks = [r for r in report['records'] if 'runId' in r]
        assert [r['phase'] for r in tasks] == ['queued', 'download']
        assert len({uuid.UUID(r['runId']) for r in tasks}) == 2
        for record in tasks:
            print('PASS cancelled task', record['phase'], uuid.UUID(record['runId']))
    else:
        terminal = [r for r in report['records'] if 'stateRevision' in r]
        assert len(terminal) == 7 and len({uuid.UUID(r['runId']) for r in terminal}) == 7
        revisions = [int(r['stateRevision']) for r in terminal]
        assert revisions == sorted(set(revisions))
        for record in terminal:
            version = record.get('measuredVersion') or '-'
            assert version in ('1.13.21', '1.14.3', '-')
            print('PASS component task', uuid.UUID(record['runId']), record['change'],
                  'revision', record['stateRevision'], 'measured', version)
    if not cancellation:
        server = pid('server')
        run('systemctl', 'restart', 'relaxkonos-server')
        ready()
        assert server and pid('server') not in (0, server)
        observation = subprocess.run([client, '--component-center-observe-host', *['https://127.0.0.1:5000/']*2,
                                      'rktest', evidence.parent, '/opt/observations'],
                                     env=dict(os.environ, RK_CC_PASSWORD=password, HOME='/root'),
                                     timeout=185, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
        if observation.returncode:
            print('Successful observations', observation.stdout.count('PASS: Host observation'))
            raise AssertionError('Post-restart read-only observation failed')
        result_path, = Path('/opt/observations').glob('component-observe-*/observation.json')
        observed = json.loads(result_path.read_bytes())
        assert observed['state'] == 'passed'
        print('PASS new Core and new client, read-only task observations', observed['checks'])
finally:
    policy.update(enabled=False, trustRevision=1)
    Path('policy.json').write_text(json.dumps(policy))
    confirm(1)
    mirror.shutdown()
print('PASS isolated component lifecycle')
