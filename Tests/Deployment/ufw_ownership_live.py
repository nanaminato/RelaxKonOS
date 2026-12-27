"""Exercise the generated deployment function in run-ufw-ownership.sh only."""
import json
import os
from pathlib import Path
import socket
import subprocess

if (os.environ.get('container') != 'systemd-nspawn'
        or os.readlink('/proc/self/ns/net') == Path('/opt/host-network').read_text().strip()
        or {name for _, name in socket.if_nameindex()} != {'lo'}):
    raise RuntimeError('Requires private systemd-nspawn network and fixture root')
ledger = Path('/etc/relaxkonos/ufw-server.json')
a, b = ['rki-' + c * 32 for c in 'ab']
source = Path('/opt/launcher.sh').read_text()
function = source[source.index('apply_firewall_choice() {'):source.index('action_install_like() {')]
harness = function + """
state_field() { echo "http://0.0.0.0:$port_number"; }
json_string_or_null() { echo "$1"; }
diagnostics_path() { echo /dev/stderr; }
launcher_fail() { exit 45; }
options_mode=linuxSystem
sudo_requested=false
installation_id=$1
port_number=$2
options_add_firewall=$3
options_remove_firewall=$4
apply_firewall_choice /unused
echo "$firewall_status"
"""


def ufw(*args):
    return subprocess.check_output(['/usr/sbin/ufw', *args], timeout=12, text=True)


def deploy(owner=a, port=5100, remove=False, refused=False, expected=None, interrupt=None, drift=False):
    script = harness
    if interrupt:
        assert script.count(interrupt) == 1
        extra = "; backend.set_rule(rule('5601',False,'operator'))" if drift else ''
        script = script.replace(interrupt, interrupt + extra + '; os.kill(os.getpid(),9)')
    result = subprocess.run(['/bin/bash', '-ceu', script, 'test', owner, str(port),
                             str(not remove).lower(), str(remove).lower()],
                            text=True, capture_output=True, timeout=15)
    if interrupt:
        assert result.returncode == 45 and not result.stdout
    elif refused:
        assert result.returncode == 45 and 'UFW reference' in result.stderr, (result.returncode,result.stderr[-114:])
    else:
        assert result.returncode == 0, result.stderr
        assert result.stdout.strip() == (expected or ('rulesRemoved' if remove else 'ruleAdded')), result.stdout


def record():
    return json.loads(ledger.read_text())


def native():
    return [Path('/etc/ufw', name).read_bytes() for name in ('user.rules', 'user6.rules')]


assert ufw('status').strip() == 'Status: inactive'
deploy(expected='disabled')
assert not ledger.exists()
ufw('--force', 'enable')
deploy(port=5099, interrupt='backend.set_rule(target)')
assert not record() and '5099/tcp' not in ufw('status')
print('PASS first IPv4 rule compensated after SIGKILL')
ufw('allow', '5101/tcp', 'comment', 'RelaxKonOS')
ufw('deny', '5102/tcp', 'comment', 'operator')
before = native()
deploy(port=5102, refused=True)
deploy(port=5101)
assert record()['5101']['creator'] is None
deploy(remove=True)
assert native() == before and not record()
print('PASS disabled, external deny protected, external allow reused without adoption')
deploy()
created = record()['5100']
assert created['creator'] == a and created['dual'] and created['phase'] == 'held'
assert ledger.stat().st_mode & 0o777 == 0o600
marker = 'RelaxKonOS-' + created['witness']
assert ufw('status').count(marker) == 2
deploy()
assert record()['5100'] == created
deploy(b)
assert record()['5100']['references'] == [a, b]
ufw('insert', '1', 'allow', '5111/tcp', 'comment', 'other')
before = native()
deploy(remove=True)
assert native() == before and record()['5100']['references'] == [b]
deploy(b, remove=True)
state = ufw('status')
assert marker not in state and 'other' in state and 'RelaxKonOS' in state and 'operator' in state
assert not record()
print('PASS native dual-stack rule, idempotent repair, shared release and reorder')

deploy(interrupt='change(key,item,False)')
assert record()['5100']['phase'] == 'adding'
before = native()
deploy()
assert record()['5100']['phase'] == 'held' and native() == before
deploy(remove=True, interrupt='change(key,item,True)')
assert record()['5100']['phase'] == 'removing'
before = native()
deploy(remove=True)
assert not record() and native() == before
print('PASS interrupted add and removal reconciled from native state')

deploy()
deploy(port=5200)
ufw('allow', '5200/tcp', 'comment', 'external')
before = native()
original = ledger.read_bytes()
deploy(remove=True, refused=True)
deploy(b, port=5200, refused=True)
assert native() == before and ledger.read_bytes() == original
ledger.chmod(0o644)
deploy(remove=True, refused=True)
ledger.chmod(0o600)
ledger.rename(ledger.with_suffix('.saved'))
deploy(remove=True)
assert native() == before and not ledger.exists()
deploy()
assert record()['5100']['creator'] is None
deploy(remove=True)
assert native() == before and not record()
print('PASS drift blocks batch before mutation, unsafe or missing receipt grants no ownership')

before = native()
deploy(port=5300, interrupt='backend.set_rule(target)')
assert '5300' not in record() and native() == before
assert '5300/tcp' not in ufw('status')
print('PASS independent compensation of interrupted IPv4 allow')
deploy(port=5400)
ufw('allow', '5401/tcp', 'comment', 'after')
before = native()
original = ledger.read_bytes()
deploy(remove=True, interrupt='backend.set_rule(target)')
assert native() == before and ledger.read_bytes() == original
assert ufw('status').count('5400/tcp') == 2
print('PASS independent restoration of interrupted removal in original position')

deploy(port=5600, interrupt='backend.set_rule(target)', drift=True)
state = ufw('status')
assert state.count('5600/tcp') == 1 and state.count('5601/tcp') == 1
assert record()['5600']['phase'] == 'adding'
before = native()
deploy(port=5600, refused=True)
deploy(remove=True, refused=True)
assert native() == before
print('PASS independent recovery refuses unexpected native state, retry remains blocked')
