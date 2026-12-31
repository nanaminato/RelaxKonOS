"""Real engine retain, reinstall and purge. Only inside the private systemd boot."""
import json
import os
from pathlib import Path
import socket
import subprocess
import urllib.request

assert os.geteuid() == 0 and Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {name for _, name in socket.if_nameindex()} == {'lo'}
mode = Path('/opt/test-launcher-replay').read_text().strip()
assert mode in ('linuxSystem', 'linuxUser')
bundle = Path('/opt/bundle')
env = dict(PATH='/usr/sbin:/usr/bin:/sbin:/bin', HOME='/root', USER='root', LOGNAME='root')
if mode == 'linuxUser':
    uid = 1100
    home = Path('/home/rktest')
    assert home.stat().st_uid == uid
    env.update(HOME=str(home), USER='rktest', LOGNAME='rktest', XDG_STATE_HOME=str(home / 'state'),
               XDG_CONFIG_HOME=str(home / 'config'), XDG_CACHE_HOME=str(home / 'cache'),
               XDG_DATA_HOME=str(home / 'data'))
    install = [bundle / 'deployment/user/relaxkon', 'install', '--bundle', bundle,
               '--port', '5000', '--guardian-enabled', 'false']
    state = home / 'state/relaxkonos'
    program = home / 'data/relaxkonos/server'
    secrets = home / 'config/relaxkonos/secrets'
else:
    uid = 0
    state = Path('/var/lib/relaxkonos')
    program = Path('/opt/relaxkonos')
    secrets = Path('/etc/relaxkonos/server.env')
    install = ['bash', bundle / 'deployment/bootstrap/install-relaxkonos.sh', '--bundle', bundle,
               '--non-interactive', '--mode', 'system', '--network', 'local', '--server-port', '5000',
               '--file-access', 'restricted', '--administrator-file-access', 'restricted',
               '--root-file-access', 'restricted', '--certificate-mode', 'none', '--guardian-enabled', 'false',
               '--auto-start', 'true']


def run(args):
    proc = subprocess.run(args, cwd=env['HOME'], env=env, user=uid, group=uid, extra_groups=[],
                          capture_output=True, timeout=120)
    if proc.returncode:
        for line in proc.stderr.splitlines():
            if line.startswith(b'uninstall phase '):
                print(line.decode())
        raise AssertionError((mode, policy, str(args[0]), proc.returncode))


def identity():
    if uid:
        values = [(secrets / name).read_bytes() for name in
                  ('jwt.secret', 'observability.instance-id', 'observability-audit-hmac.key')]
    else:
        values = [line.split(b'=', 1)[1] for line in secrets.read_bytes().splitlines() if line.startswith(
            (b'Jwt__Secret=', b'Observability__InstanceId=', b'Observability__AuditHmacKey='))]
    assert len(values) == 3 and all(values)
    return values


record = state / 'install-state.json'
assert not program.exists() and not record.exists()
for policy in ('retain', 'delete'):
    run(install)
    with urllib.request.urlopen('http://127.0.0.1:5000/healthz', timeout=5) as response:
        assert response.status == 200
    active = json.loads(record.read_bytes())
    assert active['installed'] and program.is_dir()
    if policy == 'retain':
        original = active['installationId']
        saved = identity()
    else:
        assert original == active['installationId'] and saved == identity()
    print('PASS', mode, policy, 'healthy installed service and original identity')
    run(['bash', '/mnt/retain.sh', mode, original, policy])
    assert not program.exists()
    with socket.socket() as sock:
        assert sock.connect_ex(('127.0.0.1', 5000)) != 0
    if policy == 'retain':
        kept = json.loads(record.read_bytes())
        assert not kept['installed'] and kept['installationId'] == original
    else:
        assert not record.exists() and not secrets.exists() and not (state / 'server').exists()
    print('PASS', mode, policy, 'engine removed, invalid and opposite policies rejected, exact replay and query')
print('PASS', mode, 'installed launcher policy replay')
