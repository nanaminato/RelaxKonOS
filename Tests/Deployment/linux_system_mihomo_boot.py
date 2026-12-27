"""Verify an unregistered Mihomo process never becomes a subscription or a managed profile."""
import http.client
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import sys
import time


assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {item[1] for item in socket.if_nameindex()} == {'lo'}
assert Path('/usr/local').samefile('/opt/local') and not any(Path('/usr/local').iterdir())
assert not Path('/var/lib/relaxkonos').exists() and not Path('/opt/relaxkonos').exists()
bundle, = [file.parent for file in Path('/opt/bundle').rglob('manifest.json')
           if (file.parent/'deployment/bootstrap/install-relaxkonos.sh').is_file()]
version = json.loads((bundle/'manifest.json').read_text())['version']
assert 'rktest:!:' in Path('/etc/shadow').read_text()
password = secrets.token_hex(32)
subprocess.run(['chpasswd'], input='rktest:' + password + '\n', text=True, check=True)
subprocess.run(['bash', bundle/'deployment/bootstrap/install-relaxkonos.sh', '--non-interactive', '--mode', 'system',
                '--bundle', bundle, '--network', 'local', '--server-port', '5000', '--file-access', 'restricted',
                '--administrator-file-access', 'restricted', '--root-file-access', 'restricted',
                '--guardian-enabled', 'false', '--auto-start', 'true'], check=True, timeout=110,
               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def core():
    return int(subprocess.check_output(['systemctl', 'show', 'relaxkonos-server', '-p', 'MainPID', '--value']))


def check_catalog():
    # systemd reports the new PID before Kestrel binds. Retry TCP setup only.
    for attempt in range(300):
        try:
            with socket.create_connection(('127.0.0.1', 5000), timeout=2):
                break
        except ConnectionRefusedError:
            if attempt == 299: raise
            time.sleep(.1)
    result = subprocess.run([sys.executable, '-IB', '/opt/activation.py', version, 'rktest', '--external-mihomo'],
                            text=True, input=password + '\n', timeout=60, check=True, stdout=subprocess.PIPE)
    assert 'PASS authenticated empty profiles and subscriptions' in result.stdout


controller = secrets.token_hex(32)
home = Path('/home/rktest')
active = home/'active.yaml'
assert not active.exists()
active.write_text(f"""mixed-port: 49091
bind-address: 127.0.0.1
allow-lan: false
external-controller: 127.0.0.1:49090
secret: {controller}
proxy-groups:
  - name: external-only
    type: select
    proxies: [DIRECT]
rules:
  - MATCH,external-only
""")
active.chmod(0o600)
os.chown(active, 1100, 1100)
original = active.read_bytes()


def read_controller():
    connection = http.client.HTTPConnection('127.0.0.1', 49090, timeout=3)
    try:
        connection.request('GET', '/proxies/external-only', headers={'Authorization': 'Bearer ' + controller})
        response = connection.getresponse()
        assert response.status == 200 and json.loads(response.read())['now'] == 'DIRECT'
    finally:
        connection.close()


before = core()
assert before
with subprocess.Popen(['/opt/mihomo', '-d', home, '-f', active], cwd=home, user=1100, group=1100,
                      extra_groups=[], env={'HOME': str(home), 'PATH': '/usr/bin:/bin'},
                      stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL) as child:
    try:
        for attempt in range(100):
            assert child.poll() is None
            try:
                read_controller()
                break
            except ConnectionRefusedError:
                if attempt == 99: raise
                time.sleep(.1)
        check_catalog()
        subprocess.run(['systemctl', 'restart', 'relaxkonos-server'], check=True, timeout=45)
        after = core()
        assert after and before != after
        check_catalog()
        read_controller()
        assert child.poll() is None and active.read_bytes() == original
        print('PASS live external selector, unchanged YAML and process, empty authenticated catalog before and after Core restart',
              child.pid, before, after)
    finally:
        if child.poll() is None:
            child.terminate()
            try: child.wait(timeout=10)
            except subprocess.TimeoutExpired: child.kill()
check_catalog()
print('PASS independent external Mihomo')
