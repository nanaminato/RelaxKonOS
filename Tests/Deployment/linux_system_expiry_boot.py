"""Run only under linux_system_guardian_boot.sh --managed-expiry with an isolated instance."""
from pathlib import Path
import re
import json
import uuid
import http.client
import time
import socket
import secrets
import subprocess

assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {item[1] for item in socket.if_nameindex()} == {'lo'}
assert Path('/usr/local').samefile('/opt/local') and not any(Path('/usr/local').iterdir())
assert not Path('/var/lib/relaxkonos').exists() and not Path('/opt/relaxkonos').exists()
assert not Path('/etc/systemd/system/relaxkonos-sing-box.service').exists()
bundle, = [file.parent for file in Path('/opt/bundle').rglob('manifest.json')
           if (file.parent/'deployment/bootstrap/install-relaxkonos.sh').is_file()]


def run(*args, timeout=110, private_input=None):
    result = subprocess.run(args, input=private_input, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=timeout)
    if result.returncode:
        for line in result.stdout.splitlines()[-20:]:
            if not re.search('secret|password|token|key|credential|authorization|[0-9a-f]{20}', line, re.I):
                print('DIAG', line[:180])
        raise AssertionError((args[0], result.returncode))
    return result.stdout.strip()


def pid(unit):
    return int(run('systemctl', 'show', 'relaxkonos-' + unit, '-p', 'MainPID', '--value'))


run('tar', '-xzf', '/opt/check.tar.gz', '--no-same-owner', '-C', '/opt')
fixture = Path('/opt/check/RelaxKonOS.ManagedRuntimes.Tests')
fixture.chmod(0o755)
# The numeric destination used by ProxyFullServerTrafficProbe is assigned to the only local interface.
run('ip', 'address', 'add', '93.184.216.34/32', 'dev', 'lo')
assert not run('ip', 'route', 'show', 'default')
Path('/opt/expiry-private-boot').touch(exist_ok=False)
run('bash', bundle/'deployment/bootstrap/install-relaxkonos.sh', '--non-interactive', '--mode', 'system',
    '--bundle', bundle, '--network', 'local', '--server-port', '5000', '--file-access', 'restricted',
    '--administrator-file-access', 'restricted', '--root-file-access', 'restricted',
    '--guardian-enabled', 'false', '--auto-start', 'true')
assert pid('server')
helper = pid('privileged-helper')
worker = pid('proxy-expiry')
assert helper and worker
assert not Path('/etc/relaxkonos/guardian.env').exists()
assert not Path('/etc/systemd/system/relaxkonos-guardian.service').exists()
assert 'GuardianAgent__SharedSecret=\n' in Path('/etc/relaxkonos/server.env').read_text()
instance, = [line.split('=', 1)[1] for line in Path('/etc/relaxkonos/server.env').read_text().splitlines()
             if line.startswith('Observability__InstanceId=')]
assert str(uuid.UUID(instance)) == instance and uuid.UUID(instance).int
Path('/opt/proxy-instance').write_text(instance)
Path('/opt/proxy-instance').chmod(0o644)
foreign = Path('/opt/foreign')
if foreign.is_dir():
    installation = json.loads(Path('/var/lib/relaxkonos/install-state.json').read_bytes())['installationId']
    source_id = (foreign/'source-id').read_text()
    assert installation and source_id and installation != source_id
    print('PASS distinct installations', source_id, installation)
    version = Path('/opt/relaxkonos/current').resolve(strict=True).name
    account = 'rktest'
    password = secrets.token_hex(32)
    run('chpasswd', private_input=account + ':' + password + '\n')
    state = Path('/var/lib/relaxkonos/proxy/state/proxy-server.protected')
    index = state.with_suffix('.protected.expiry')
    head = Path('/etc/relaxkonos/proxy/proxy-server.head')
    staged = state.with_suffix('.protected.staged')
    files = (state, index, head)

    def check_http(flag):
        # systemctl start returns before the new Kestrel listener is ready.
        deadline = time.monotonic() + 30
        while time.monotonic() < deadline:
            client = http.client.HTTPConnection('127.0.0.1', 5000, timeout=2)
            try:
                client.request('GET', '/healthz')
                response = client.getresponse()
                if response.status == 200 and json.loads(response.read())['status'] == 'healthy':
                    break
            except (OSError, http.client.HTTPException):
                pass
            finally:
                client.close()
            time.sleep(.25)
        else:
            raise AssertionError('Core did not become ready')
        run('python3', '-IBu', '/opt/activation.py', version, account, flag, private_input=password + '\n')

    def stop():
        run('systemctl', 'stop', 'relaxkonos-server', 'relaxkonos-proxy-expiry')
        assert not pid('server') and not pid('proxy-expiry')

    def start():
        run('systemctl', 'start', 'relaxkonos-proxy-expiry', 'relaxkonos-server')
        assert pid('server') and pid('proxy-expiry') and pid('privileged-helper') == helper

    check_http('--empty-ledger')
    stop()
    assert all(not path.exists() and not path.is_symlink() for path in (*files, staged))
    for batch in ((state, index), (head,)):
        for path in batch:
            if not path.parent.exists():
                run('install', '-d', '-o', 'relaxkonos-server', '-g', 'relaxkonos-server', '-m', '0700', path.parent)
            run('install', '-o', 'relaxkonos-server', '-g', 'relaxkonos-server', '-m', '0600', foreign/path.name, path)
        start()
        check_http('--foreign-ledger')
        stop()
        assert not staged.exists() and not Path('/etc/systemd/system/relaxkonos-sing-box.service').exists()
        assert head.exists() == (head in batch)
        for path in files if head in batch else (state, index):
            assert path.is_file() and not path.is_symlink() and path.read_bytes() == (foreign/path.name).read_bytes()
        print('PASS HTTP read, export, issue and restart refused without rewriting', 'foreign head' if head in batch else 'missing head')
    # No Core or worker is running. Restore only the source fixture's
    # ephemeral key files. Never replace the recipient's configuration.
    assert Path('/opt/source-instance').read_text() != instance
    home = Path('/var/lib/relaxkonos/server-home')
    ring = home/'.aspnet/DataProtection-Keys'
    assert ring.resolve(strict=True) == ring and ring.is_dir()
    restored = []
    for key in (foreign/'keys').iterdir():
        assert re.fullmatch(r'key-[0-9a-f-]{36}\.xml', key.name) and key.is_file() and not key.is_symlink()
        target = ring/key.name
        assert not target.exists() and not target.is_symlink()
        run('install', '-o', 'relaxkonos-server', '-g', 'relaxkonos-server', '-m', '0600', key, target)
        restored.append(target)
    assert restored
    assert run('setpriv', '--reuid=relaxkonos-server', '--regid=relaxkonos-server', '--clear-groups',
               '--no-new-privs', 'env', 'HOME='+str(home), fixture, 'runtime-proxy-offline-expiry',
               'verify-recipient') == 'recipient-verified'
    print('PASS original scope verified all four pre-expiry grants with restored keys, target denied ledger and schedule')
    start()
    check_http('--foreign-ledger')
    stop()
    assert not staged.exists() and not Path('/etc/systemd/system/relaxkonos-sing-box.service').exists()
    print('PASS HTTP read, export, issue and restart refused even with original keys')
    for key in restored:
        assert not key.is_symlink() and key.read_bytes() == (foreign/'keys'/key.name).read_bytes()
        key.unlink()
    for path in files:
        assert not path.is_symlink() and path.read_bytes() == (foreign/path.name).read_bytes()
        path.unlink()
    start()
    check_http('--empty-ledger')
    assert json.loads(Path('/var/lib/relaxkonos/install-state.json').read_bytes())['installationId'] == installation
    assert all(not path.exists() for path in (*files, staged))
    output = run('bash', bundle/'deployment/bootstrap/uninstall-relaxkonos.sh', '--non-interactive',
                 '--expected-installation-id', installation, '--remove-data')
    receipt, = [json.loads(line.removeprefix('uninstall-execution ')) for line in output.splitlines()
                if line.startswith('uninstall-execution ')]
    assert receipt['succeeded'] and not receipt['notExecuted'] and not receipt['failed']
    plan = receipt['planId']
    assert re.fullmatch(r'uplan-[a-f0-9]{32}', plan)
    assert [(s['stage'], s['targetId'], s['status']) for s in receipt['completed']] == [
        ('FreezeConflictingWrites', plan, 'Completed'),
        ('ReverifyPlanRevision', receipt['planRevision'], 'Completed'),
        ('VerifyRetainedIndependence', plan, 'Completed'),
        ('RemovePrograms', 'platform.binaries', 'Completed'),
        ('CleanPlatformData', 'platform.data', 'Completed')]
    print('PASS five-step purge without Guardian registration', plan)
    assert not Path('/etc/relaxkonos/guardian.env').exists()
    assert not Path('/opt/relaxkonos').exists() and not Path('/var/lib/relaxkonos').exists()
    print('PASS independent destination refused foreign ledger')
    raise SystemExit(0)

run('systemctl', 'stop', 'relaxkonos-server')
assert not pid('server')
assert Path(f'/proc/{worker}/exe').samefile('/opt/relaxkonos/current/server/RelaxKonOS.Server')
assert b'proxy-expiry-worker' in Path(f'/proc/{worker}/cmdline').read_bytes().split(bytes(1))
assert Path(f'/proc/{worker}').stat().st_uid != 0
print('PASS installed release, Core stopped, production Helper and non-root worker active')
assert 'rktest:!:' in Path('/etc/shadow').read_text()
password = secrets.token_hex(32)
run('chpasswd', private_input='rktest:' + password + '\n')
for line in run(fixture, 'runtime-proxy-offline-expiry', 'run', timeout=155, private_input=password + '\n').splitlines():
    if line.startswith('PASS '):
        print(line)
restarted = pid('proxy-expiry')
assert pid('server') and pid('privileged-helper') == helper and restarted and restarted != worker
assert Path(f'/proc/{restarted}/exe').samefile('/opt/relaxkonos/current/server/RelaxKonOS.Server')
assert Path(f'/proc/{restarted}').stat().st_uid != 0
assert not Path('/etc/systemd/system/relaxkonos-sing-box.service').exists()
if Path('/opt/replay-source').exists():
    source_id = json.loads(Path('/var/lib/relaxkonos/install-state.json').read_bytes())['installationId']
    Path('/opt/source-id').write_text(source_id)
print('PASS independent managed expiry')
