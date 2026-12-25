"""Only run inside the disposable boot created by linux_system_guardian_boot.sh."""
import json
import os
from pathlib import Path
import re
import socket
import sqlite3
import struct
import subprocess
import time
import uuid


assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {item[1] for item in socket.if_nameindex()} == {'lo'}
assert Path('/usr/local').samefile('/opt/local') and not any(Path('/usr/local').iterdir())
bundle, = [file.parent for file in Path('/opt/bundle').rglob('manifest.json')
           if (file.parent/'deployment/bootstrap/install-relaxkonos.sh').is_file()]
program = Path('/opt/relaxkonos')
data = Path('/var/lib/relaxkonos')
assert not program.exists() and not data.exists()
guardian = data/'guardian'
marker = Path('/etc/relaxkonos/guardian.detached')
home = Path('/home/rktest')
heartbeat = home/'beats'


def run(script, *args, expect=0):
    result = subprocess.run(['bash', bundle/'deployment/bootstrap'/script, '--non-interactive', *args],
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=100, text=True)
    if result.returncode != expect:
        for line in result.stdout.splitlines()[-12:]:
            if not re.search('secret|password|token|key|credential|authorization', line, re.I):
                print(line[:180])
        raise AssertionError((script, result.returncode, expect))
    return result.stdout


def pid(service):
    return int(subprocess.check_output(['systemctl', 'show', 'relaxkonos-' + service + '.service',
                                        '-p', 'MainPID', '--value']))


def install(port=5000, expect=0, source=bundle):
    output = run('install-relaxkonos.sh', '--mode', 'system', '--bundle', str(source), '--network', 'local',
        '--server-port', str(port), '--file-access', 'restricted', '--administrator-file-access', 'restricted',
        '--root-file-access', 'restricted', '--guardian-enabled', 'true', '--auto-start', 'true', expect=expect)
    if expect:
        return output
    assert not marker.exists() and pid('server') and pid('guardian')
    return json.loads((data/'install-state.json').read_bytes())['installationId']


def remove(*options, expect=0):
    run('uninstall-relaxkonos.sh', '--expected-installation-id', identity, *options, expect=expect)


def request(command, **fields):
    with socket.socket(socket.AF_UNIX) as channel:
        channel.settimeout(8)
        channel.connect('/tmp/CoreFxPipe_relaxkonos-guardian')
        assert struct.unpack('3i', channel.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))[:2] == (agent, 0)
        message = dict(sharedSecret=secret, command=command, correlation=dict(correlationId=str(uuid.uuid4())), **fields)
        channel.sendall(json.dumps(message).encode() + b'\n')
        response = json.loads(channel.makefile('rb').readline(1048576))
        assert response['success'], (command, response.get('problemCode'))


def check_beats():
    assert pid('guardian') == agent and Path(f'/proc/{agent}/exe').samefile(guardian/'program/RelaxKonOS.Guardian.Agent')
    initial = heartbeat.stat().st_size if heartbeat.exists() else 0
    for _ in range(80):
        if heartbeat.exists() and heartbeat.stat().st_size > initial + 24:
            break
        time.sleep(.1)
    assert heartbeat.stat().st_size > initial + 24 and len(set(heartbeat.read_text().splitlines())) == 1


identity = install()
agent = pid('guardian')
core = pid('server')
secret = dict(line.split('=', 1) for line in Path('/etc/relaxkonos/guardian.env').read_text().splitlines())[
    'RELAXKONOS_GUARDIAN_SHARED_SECRET']
print('PASS release installation and independent systemd Agent')
health_cli = program/'current/server/RelaxKonOS.Server'
env_file = Path('/etc/relaxkonos/server.env')
# Only the private boot may exercise the privileged maintenance CLI.
receipt_path = data/'server/deployment/component-cleanup.json'
outside = Path('/run/unselected-cleanup')
assert not receipt_path.exists() and not outside.exists()
env = dict(PATH='/usr/bin:/bin', DOTNET_ENVIRONMENT='Production', maintenanceComponents='frp',
           maintenanceDataRoot=str(outside), maintenance='remove-managed-components')
base = [health_cli, '--contentRoot', health_cli.parent]
selection = ['--maintenance=remove-managed-components', '--maintenanceDataRoot', data]
for args in ([], selection, [*selection, '--maintenanceComponents', ''],
             [*selection, '--maintenanceComponents', 'frp,'],
             [*selection, '--maintenanceComponents', 'frp', '--maintenanceComponents', 'nginx']):
    result = subprocess.run([*base, *args], env=env, timeout=15, capture_output=True)
    assert result.returncode == 64 and not receipt_path.exists() and not outside.exists(), result.returncode
    assert pid('server') == core and pid('guardian') == agent
print('PASS ambient, omitted, empty, malformed and repeated cleanup selections rejected before host startup')
for flags in [('--remove-components', 'smb'), ('--remove-data', '--remove-components', 'frp,smb')]:
    remove(*flags, expect=66)
    assert pid('server') == core and pid('guardian') == agent
    assert not marker.exists() and not receipt_path.exists()
    assert subprocess.run(['systemctl', 'is-active', '--quiet', 'relaxkonos-subscription-refresh.timer']).returncode == 0
print('PASS unverifiable SMB retain and purge rejected before stop, detach or cleanup')
modules = data/'server/module-management'
state = modules/'state.json'
startup = modules/'package-startup.json'
assert state.is_file() and not startup.exists()
original = state.read_bytes()
startup.write_text('fixture')
try:
    remove('--remove-components', 'mihomo', expect=66)
    remove('--remove-data', '--remove-components', 'mihomo', expect=66)
    remove('--remove-data', expect=66)
    remove('--remove-data', '--keep-guardian', expect=66)
    assert not marker.exists()
    assert pid('server') == core and pid('guardian') == agent and not receipt_path.exists()
    assert startup.read_text() == 'fixture' and state.read_bytes() == original
finally:
    startup.unlink()
print('PASS pending module startup rejected before stop and preserved for Core')
bad_file = Path('/run/unselected-guardian.env')
bad_file.write_text('GuardianAgent__Enabled=false\n')
try:
    for path, code in ((env_file, 0), (bad_file, 70)):
        probe = subprocess.run([health_cli, 'guardian-health', '--environment-file', path],
                               env={'PATH': '/usr/bin:/bin', 'GuardianAgent__Enabled': 'false',
                                    'GuardianAgent__PipeName': 'wrong-pipe'}, timeout=12, capture_output=True)
        assert probe.returncode == code and not probe.stdout and not probe.stderr
finally:
    bad_file.unlink()
print('PASS explicit Guardian health input excludes inherited environment and refuses disabled endpoint')
# Seed a pending reservation only in the disposable boot's fresh database.
with sqlite3.connect(data/'server/relaxkonos.db') as db:
    for kind in ("compose", "container", "network", "network_creation", "volume", "image", "image_pull", "container_creation"):
        operation = uuid.uuid4().hex
        table = f"docker_{kind}_operations"
        if kind == "compose":
            db.execute(f"INSERT INTO {table} VALUES (?,'test','engine',?,1,0,randomblob(32))", (operation, operation))
        else:
            db.execute(f"INSERT INTO {table} VALUES (?,'test','target',1,randomblob(32))", (operation,))
        db.commit()
        remove('--remove-data', '--keep-guardian', expect=66)
        assert pid('server') == core and pid('guardian') == agent and not marker.exists()
        assert db.execute(f"DELETE FROM {table} WHERE operation_id=? AND pending=1", (operation,)).rowcount == 1
        db.commit()
    print("PASS all eight pending Docker operations blocked system purge before shutdown")
    # Isolated, no scheduled work. Leave existing scheduler tables in place.
    for table, columns, values in (
        ("p4_task_claims", "TaskId TEXT,SlotUtc INTEGER,ExecutorId TEXT,OperationId TEXT,State TEXT",
         (str(uuid.uuid4()), 0, 'mihomo.draft.offline', str(uuid.uuid4()), 'Pending')),
        ("db_backup_claims", "ScheduleId TEXT,InstanceId TEXT,DueAtUtc INTEGER,OperationId TEXT,State TEXT,ManifestDigest TEXT",
         (str(uuid.uuid4()), str(uuid.uuid4()), 0, str(uuid.uuid4()), 'Pending', None))
    ):
        created = not db.execute("SELECT 1 FROM sqlite_schema WHERE name=?", (table,)).fetchone()
        if created:
            db.execute(f"CREATE TABLE {table} ({columns})")
        db.execute(f"INSERT INTO {table} VALUES ({','.join('?' for _ in values)})", values)
        db.commit()
        remove('--remove-data', '--keep-guardian', expect=66)
        assert pid('server') == core and pid('guardian') == agent and not marker.exists()
        assert db.execute(f"DELETE FROM {table} WHERE OperationId=? AND State='Pending'", (values[3],)).rowcount == 1
        if created:
            assert not db.execute(f"SELECT 1 FROM {table}").fetchone()
            db.execute(f"DROP TABLE {table}")
        db.commit()
db.close()
print("PASS pending subscription and PostgreSQL backup claims blocked purge before shutdown")
runner = home/'worker.py'
runner.write_text('import os,time\nassert os.getuid()==1100\nassert not any(k.startswith(("RELAXKONOS_GUARDIAN_",'
                  '"Jwt__","GuardianAgent__","Observability__")) for k in os.environ)\n'
                  'for _ in range(2400):\n with open("beats","a") as f: print(os.getpid(),file=f)\n time.sleep(.15)\n')
launch = dict(executablePath='/usr/bin/python3', workingDirectory=str(home), runAs='rktest', runAsIdentity='1100')
request('upsert', definition=dict(id='dependent', name='Dependent', arguments=[str(program/'current')], **launch))
remove('--keep-guardian', expect=66)
assert pid('server') == core and pid('guardian') == agent and not marker.exists()
request('delete', workloadId='dependent')
request('upsert', definition=dict(id='clock', name='Clock', arguments=[str(runner)], enabledOnBoot=True, **launch))
request('start', workloadId='clock')
check_beats()
remove(expect=66)
remove('--keep-guardian', '--remove-components', 'frp', expect=66)
assert pid('server') == core and not marker.exists()
print('PASS dependent workload, implicit stop and mixed removal blocked before service stop')
unit = Path('/etc/systemd/system/relaxkonos-guardian.service')
original = unit.read_bytes()
unit.write_bytes(original + b'# unexpected drift\n')
subprocess.run(['systemctl', 'daemon-reload'], check=True)
remove('--keep-guardian', expect=66)
assert pid('server') == core and not marker.exists()
unit.write_bytes(original)
subprocess.run(['systemctl', 'daemon-reload'], check=True)
print('PASS changed systemd unit blocked before service stop')
for purge in (False, True):
    old = identity
    remove('--keep-guardian', *(['--remove-data'] if purge else []))
    assert not program.exists() and marker.is_file() and not Path('/etc/relaxkonos/server.env').exists()
    assert (data/'install-state.json').exists() != purge
    if purge:
        assert list(data.iterdir()) == [guardian]
    check_beats()
    if not purge:
        time.sleep(51)
        assert not program.exists() and pid('server') == 0
        check_beats()
        print('PASS workload continued across three watchdog intervals')
    else:
        install(5001, expect=66)
        assert marker.exists() and not os.path.lexists(program/'current')
        check_beats()
        print('PASS changed endpoint rejected before activation')
    alternate = Path('/opt/alternate')
    if alternate.is_dir():
        dll = 'payload/linux/guardian/RelaxKonOS.Guardian.Agent.dll'
        assert (alternate/dll).read_bytes() != (bundle/dll).read_bytes()
        assert json.loads((alternate/'manifest.json').read_bytes())['version'] != json.loads(
            (bundle/'manifest.json').read_bytes())['version']
        protected = [marker, unit, Path('/etc/relaxkonos/guardian.env'), guardian/'program.sha256',
                     guardian/'registration.sha256', data/'install-state.json']
        def snapshot():
            return {path: path.read_bytes() for path in protected if path.is_file()}
        retained = snapshot()
        output = install(expect=66, source=alternate)
        assert 'Cannot verify independent Guardian' in output
        assert snapshot() == retained and not os.path.lexists(program/'current') and not pid('server')
        request('status')
        check_beats()
        print('PASS mismatched release rejected before activation, purge =', purge)
    identity = install()
    assert (identity != old) == purge and core != pid('server')
    check_beats()
    print('PASS reattach running workload and Agent, purge =', purge)
request('stop', workloadId='clock')
request('delete', workloadId='clock')
# No managed runtime is installed. Only the explicitly selected footprint check should run.
os.environ.update(maintenanceComponents='frp', maintenanceDataRoot=str(outside))
original = state.read_bytes()
prior = state.stat()
remove('--remove-components', 'mihomo')
after = state.stat()
assert not startup.exists() and state.read_bytes() == original
assert (after.st_uid, after.st_mode, after.st_ino, after.st_mtime_ns) == (prior.st_uid, prior.st_mode, prior.st_ino, prior.st_mtime_ns)
assert install() == identity and pid('server') and pid('guardian')
print('PASS retained component check preserved module state, ownership and restart')
remove('--remove-data', '--remove-components', 'mihomo')
receipt = json.loads(Path('/var/lib/relaxkonos-deployment/component-cleanup.json').read_bytes())
item, = receipt['Components']
assert receipt['Succeeded'] and item['Component'] == 'mihomo' and item['Succeeded'] and not outside.exists()
print('PASS explicit Mihomo footprint check only, no ambient FRP or data root override')
assert not data.exists() and not program.exists() and not marker.exists()
print('PASS independent system Guardian')
