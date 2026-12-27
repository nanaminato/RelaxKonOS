"""Run only under linux_system_guardian_boot.sh --managed-expiry with an isolated instance."""
from pathlib import Path
import re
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
                print(line[:180])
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
run('systemctl', 'stop', 'relaxkonos-server')
assert not pid('server')
assert Path(f'/proc/{worker}/exe').samefile('/opt/relaxkonos/current/server/RelaxKonOS.Server')
assert b'proxy-expiry-worker' in Path(f'/proc/{worker}/cmdline').read_bytes().split(bytes(1))
assert Path(f'/proc/{worker}').stat().st_uid != 0
print('PASS installed release, Core stopped, production Helper and non-root worker active')
assert 'rktest:!:' in Path('/etc/shadow').read_text()
password = secrets.token_urlsafe(32)
run('chpasswd', private_input='rktest:' + password + '\n')
for line in run(fixture, 'runtime-proxy-offline-expiry', 'run', timeout=155, private_input=password + '\n').splitlines():
    if line.startswith('PASS '):
        print(line)
restarted = pid('proxy-expiry')
assert pid('server') and pid('privileged-helper') == helper and restarted and restarted != worker
assert Path(f'/proc/{restarted}/exe').samefile('/opt/relaxkonos/current/server/RelaxKonOS.Server')
assert Path(f'/proc/{restarted}').stat().st_uid != 0
assert not Path('/etc/systemd/system/relaxkonos-sing-box.service').exists()
print('PASS independent managed expiry')
