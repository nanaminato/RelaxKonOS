"""Real engine retain, reinstall and purge. Only inside the private systemd boot."""
import json
import os
import signal
import time
import uuid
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


def interrupt_launcher(phase):
    # At preflight, also prevent dispatch with a mismatched installation ID.
    # At stopping, let the real engine finish while only the parent is paused.
    operation = str(uuid.uuid4())
    other = 'rki-' + uuid.uuid4().hex
    assert other != original
    payload = json.dumps(dict(schemaVersion=1, operationId=operation, kind='uninstall', options=dict(
        source='officialStable', network='loopback', mode=mode, retention='retain', confirmed=True,
        expectedInstallationId=other if phase == 'preflight' else original))).encode()
    home = Path(env['HOME'])
    journal = (home / 'state' if uid else Path('/var/lib')) / 'relaxkonos-deployment'
    receipt = journal / 'operations' / (operation + '.json')
    diagnostics = receipt.with_suffix('.log')
    stages = [home / (phase + '-' + name) for name in ('dispatch', 'reconnect')]
    for folder in stages:
        folder.mkdir(mode=0o700)
        for name, data in [('launcher.sh', Path('/mnt/cli.sh').read_bytes()), ('request.json', payload)]:
            target = folder / name
            target.write_bytes(data)
            target.chmod(0o600)
            os.chown(target, uid, uid)
        os.chown(folder, uid, uid)

    options = dict(env=env, user=uid, group=uid, extra_groups=[], stdin=subprocess.DEVNULL)

    def query(*args):
        return subprocess.check_output(['bash', 'launcher.sh', *args], cwd=stages[1], timeout=20, **options)

    before = record.read_bytes()
    with subprocess.Popen(['bash', 'launcher.sh', '--run'], cwd=stages[0], stdout=subprocess.PIPE,
                          stderr=subprocess.PIPE, **options) as child:
        try:
            deadline = time.monotonic() + 45
            while True:
                assert child.poll() is None and time.monotonic() < deadline
                ready = phase == 'preflight' or diagnostics.is_file()
                if ready and receipt.is_file() and json.loads(receipt.read_bytes())['phase'] == phase:
                    child.send_signal(signal.SIGSTOP)
                    break
                time.sleep(.003)
            pending = query('--query', operation)
            running = json.loads(pending)
            assert running['state'] == 'running' and running['phase'] == phase
            assert pending == receipt.read_bytes()
            if phase == 'stopping':
                deadline = time.monotonic() + 100
                children = Path(f'/proc/{child.pid}/task/{child.pid}/children')
                while True:
                    ids = children.read_text().split()
                    if len(ids) == 1:
                        fields = Path(f'/proc/{ids[0]}/stat').read_text().rsplit(')', 1)[1].split()
                        if fields[0] == 'Z':
                            assert fields[49] == '0'  # /proc/pid/stat field 52, exit_code
                            break
                    assert time.monotonic() < deadline
                    time.sleep(.1)
                engine_data = diagnostics.read_bytes()
                outcome, = [json.loads(line.split(b' ', 1)[1]) for line in engine_data.splitlines()
                            if line.startswith(b'uninstall-execution ')]
                assert outcome['succeeded'] and outcome['recoveryMaterialPreserved']
                assert outcome['completed'][-1]['targetId'] == 'platform.binaries'
                assert not program.exists() and query('--query', operation) == pending
        finally:
            if child.poll() is None:
                child.kill()
            child.wait(timeout=15)
        assert child.returncode == -signal.SIGKILL
    # A short-lived subprocess can also have inherited the lock.
    for _ in range(50):
        data = query('--query', operation)
        if json.loads(data)['state'] != 'running':
            break
        time.sleep(.1)
    item = json.loads(data)
    assert item['operationId'] == operation and item['state'] == item['phase'] == 'interrupted'
    assert item['problemCode'] == 'server-deployment.interrupted' and item['completedAtUtc']
    assert item['sequence'] > running['sequence'] and not item['cancellable'] and item['result'] is None
    assert data == query('--run') == query('--query', operation) == receipt.read_bytes()
    if phase == 'stopping':
        assert diagnostics.read_bytes() == engine_data
        kept = json.loads(record.read_bytes())
        assert not kept['installed'] and kept['installationId'] == original
        print('PASS', mode, 'engine retained data successfully, lost launcher marked interrupted without inferring success or redispatch')
        return
    assert not diagnostics.exists()
    assert before == record.read_bytes() and saved == identity() and program.is_dir()
    with urllib.request.urlopen('http://127.0.0.1:5000/healthz', timeout=5) as response:
        assert response.status == 200
    print('PASS', mode, 'live preflight held, lost launcher interrupted, same receipt from second staging, untouched healthy installation')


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
        interrupt_launcher('preflight')
        interrupt_launcher('stopping')
        run(install)
        with urllib.request.urlopen('http://127.0.0.1:5000/healthz', timeout=5) as response:
            assert response.status == 200
        active = json.loads(record.read_bytes())
        assert active['installed'] and original == active['installationId'] and saved == identity()
        print('PASS', mode, 'original identity and keys restored after launcher interruption')
    else:
        assert original == active['installationId'] and saved == identity()
    print('PASS', mode, policy, 'healthy installed service and original identity')
    watch = Path('/etc/systemd/system/relaxkonos-tunnel-watch.service')
    if mode == 'linuxSystem':
        assert watch.read_bytes().splitlines()[0] == b'# RelaxKonOS offline FRPC watch'
        worker = int(subprocess.check_output(['systemctl', 'show', watch.name, '-p', 'MainPID', '--value']))
        assert worker > 0 and os.stat(f'/proc/{worker}').st_uid != 0
        assert Path(f'/proc/{worker}/cmdline').read_bytes().split(b'\0')[1:] == [b'tunnel-watch-worker', b'']
        assert Path(f'/proc/{worker}/exe').samefile(program/'current/server/RelaxKonOS.Server')
    else:
        assert not watch.exists()
    run(['bash', '/mnt/retain.sh', mode, original, policy])
    assert not watch.exists() and not Path('/run/relaxkonos-tunnel-watch').exists()
    if mode == 'linuxSystem':
        assert not Path(f'/proc/{worker}').exists()
        print('PASS', mode, policy, 'non-root FRPC monitor, service and runtime directory removed')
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
