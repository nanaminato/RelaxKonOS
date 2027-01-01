"""Executed only in the isolated system boot after installing the complete release."""
import secrets

assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {item[1] for item in socket.if_nameindex()} == {'lo'}
entry = Path('/etc/samba/smb.conf')
source = entry.with_name('private.conf')
entry.write_text("""[global]
security = user
server role = standalone server
workgroup = WORKGROUP
netbios name = PRIVATE
interfaces = lo
bind interfaces only = yes
smb ports = 445
include = /etc/samba/private.conf
""")
outside = Path('/srv/fixture')
alias = Path('/srv/alias')
alias.symlink_to(data/'server')
original = """[External$]
path = /srv/fixture
browseable = no
valid users = rktest
guest ok = no
read only = no
"""
source.write_text(original)
source.chmod(0o640)
with open('/opt/smb.auth', 'x') as auth:
    os.fchmod(auth.fileno(), 0o600)
    password = secrets.token_hex(24)
    auth.write('username = rktest\npassword = ' + password + '\n')
    subprocess.run(['smbpasswd', '-s', '-a', 'rktest'], input=(password+'\n')*2,
                   text=True, check=True, capture_output=True, timeout=10)
    del password
subprocess.run(['systemctl', 'start', 'smbd.service'], check=True, timeout=25)
master = subprocess.check_output(['systemctl', 'show', 'smbd.service', '-p', 'MainPID', '--value'])
assert int(master) > 1
client = ['smbclient', '//127.0.0.1/External$', '-m', 'SMB3', '--option=client min protocol=SMB3',
          '-A', '/opt/smb.auth', '-c']
probe = Path('/opt/probe')
probe.write_bytes(secrets.token_bytes(40))
for _ in range(50):
    if subprocess.run(client+['put /opt/probe before'], capture_output=True, timeout=8).returncode == 0:
        break
    time.sleep(.1)
assert (outside/'before').read_bytes() == probe.read_bytes()
services = {name: pid(name) for name in ('server', 'privileged-helper', 'guardian')}
assert all(services.values())

# The disposable boot has its own account database and loopback-only Samba.
with Path('/etc/sudoers').open('x') as policy:
    os.fchmod(policy.fileno(), 0o440)
    policy.write('@includedir /etc/sudoers.d\n')
password = secrets.token_hex(32)
subprocess.run(['chpasswd'], input='rktest:' + password + '\n', text=True, check=True, timeout=15)
version = Path(f'/proc/{services["server"]}/exe').resolve(strict=True).parent.parent.name
subprocess.run(['python3', '-IBu', '/opt/samba-host.py', version, 'rktest', '--samba-host'],
               input=password + '\n', text=True, check=True, timeout=110)
del password
master = subprocess.check_output(['systemctl', 'show', 'smbd.service', '-p', 'MainPID', '--value'])
assert int(master) > 1 and source.read_text() == original
assert all(pid(name) == old for name, old in services.items())
# Start a new systemd rate-limit window for the three mount-namespace fixtures.
subprocess.run(['systemctl', 'is-active', '--quiet', 'smbd.service'], check=True, timeout=10)
subprocess.run(['systemctl', 'reset-failed', 'smbd.service'], check=True, timeout=10)


def unchanged():
    assert all(pid(name) == old for name, old in services.items())
    assert not marker.exists() and program.is_dir() and data.is_dir()
    assert subprocess.check_output(['systemctl', 'show', 'smbd.service', '-p', 'MainPID', '--value']) == master

# A service may see a private bind below the share while the host sees only an empty folder.
hidden = data/'samba-private'
hidden.mkdir(mode=0o755)
(hidden/'marker').write_bytes(probe.read_bytes())
(hidden/'marker').chmod(0o644)
nested = outside/'nested'
nested.mkdir()
override = Path('/etc/systemd/system/smbd.service.d/view.conf')

def restart_samba(options):
    global master
    override.write_text('[Service]\nPrivateMounts=yes\n' + options)
    subprocess.run(['systemctl', 'daemon-reload'], check=True, timeout=20)
    subprocess.run(['systemctl', 'restart', 'smbd.service'], check=True, timeout=30)
    master = subprocess.check_output(['systemctl', 'show', 'smbd.service', '-p', 'MainPID', '--value'])
    assert int(master) > 1 and not Path(f'/proc/{int(master)}/ns/mnt').samefile('/proc/self/ns/mnt')
    unchanged()

restart_samba(f'BindReadOnlyPaths={hidden}:{nested}\n')
assert not (nested/'marker').exists()
# systemd may report the new PID before it accepts authenticated shares.
for _ in range(50):
    fetched = subprocess.run(client+['get nested/marker /opt/observed'], capture_output=True, timeout=10)
    if fetched.returncode == 0:
        break
    time.sleep(.1)
assert fetched.returncode == 0 and Path('/opt/observed').read_bytes() == probe.read_bytes()
print('PASS independent SMB3 client read the private bind absent in the uninstall namespace')
request = ['bash', bundle/'deployment/bootstrap/uninstall-relaxkonos.sh',
           '--expected-installation-id', identity, '--remove-data']
def assert_blocked():
    # Even a regression must never approve a purge of the fixture.
    result = subprocess.run(request, input='n\n', capture_output=True, text=True, timeout=45)
    assert result.returncode == 66 and 'deployment.smb_references_unknown' in result.stderr, (
        result.returncode, 'confirmation reached' if 'removes RelaxKonOS' in result.stdout else 'unexpected result')
    unchanged()
    assert (hidden/'marker').read_bytes() == probe.read_bytes()

assert_blocked()
print('PASS private bind below a hidden share blocked purge before confirmation and service stop')
private_config = Path('/opt/redirected.conf')
private_config.write_text(original.replace('/srv/fixture', str(hidden)))
restart_samba(f'BindReadOnlyPaths={private_config}:{source}\n')
assert not source.samefile(f'/proc/{int(master)}/root{source}')
assert_blocked()
print('PASS private Samba include mapping blocked purge without deleting the referenced data')
restart_samba('')

# This process is not a child of the unit's MainPID and uses a separate config.
second = Path('/opt/independent')
second.mkdir(mode=0o700)
for folder in ('locks', 'state', 'cache', 'private', 'run'):
    (second/folder).mkdir(mode=0o700)
config_path = second/'smb.conf'
config_path.write_text(f'''[global]
security = user
server role = standalone server
workgroup = WORKGROUP
netbios name = SECOND
interfaces = lo
bind interfaces only = yes
smb ports = 1445
pid directory = {second}/run
state directory = {second}/state
cache directory = {second}/cache
lock directory = {second}/locks
private dir = {second}/private
[Second]
path = {hidden}
valid users = rktest
guest ok = no
read only = yes
''')
secret = secrets.token_hex(24)
with open(second/'auth', 'x') as auth:
    os.fchmod(auth.fileno(), 0o600)
    auth.write('username = rktest\npassword = ' + secret + '\n')
subprocess.run(['smbpasswd', '-c', config_path, '-s', '-a', 'rktest'], input=(secret+'\n')*2,
               text=True, check=True, capture_output=True, timeout=10)
del secret
with subprocess.Popen(['/usr/sbin/smbd', '--foreground', '--no-process-group', '-s', config_path],
                      stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True) as other:
    try:
        for _ in range(50):
            assert other.poll() is None and other.pid != int(master)
            listing = subprocess.run(['smbclient', '-g', '-L', '127.0.0.1', '-p', '1445', '-A', second/'auth',
                                      '-m', 'SMB3', '--option=client min protocol=SMB3'],
                                     capture_output=True, timeout=10)
            if b'Disk|Second|' in listing.stdout:
                break
            time.sleep(.1)
        assert b'Disk|Second|' in listing.stdout
        print('PASS independent smbd published Second on loopback while the system service stayed active')
        assert_blocked()
        assert other.poll() is None
    finally:
        if other.poll() is None:
            other.terminate()
        other.wait(timeout=15)
print('PASS independent smbd blocked purge without stopping either server')
for location, options in [(program, []), (program/'current/server', []), (data/'server', ['--remove-data']),
                          (alias, ['--remove-data']), (data.parent, ['--remove-data'])]:
    source.write_text(original.replace('/srv/fixture', str(location)))
    assert 'deployment.smb_path_in_use' in remove(*options, expect=66)
    unchanged()
print('PASS hidden nested include protected programs, data, parent and symlink target before stop')
for bad in [original.replace('/srv/fixture', '/srv/%U'), '[homes]\npath=/srv/fixture\n',
            'include = /etc/samba/absent.conf\n', original+'copy = unknown\n']:
    source.write_text(bad)
    assert 'deployment.smb_references_unknown' in remove('--remove-data', expect=66)
    unchanged()
source.write_text(original)
user_share = Path('/var/lib/samba/usershares/external')
user_share.touch()
assert 'deployment.smb_references_unknown' in remove('--remove-data', expect=66)
user_share.unlink()
unchanged()
print('PASS dynamic, missing include, copied and usershare sources refused before stop')

with subprocess.Popen(['bash', bundle/'deployment/bootstrap/uninstall-relaxkonos.sh',
                       '--expected-installation-id', identity, '--remove-data'],
                      stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True) as job:
    assert 'removes RelaxKonOS' in job.stdout.readline()
    replacement = source.with_suffix('.new')
    replacement.write_bytes(source.read_bytes())
    replacement.chmod(0o640)
    replacement.replace(source)
    _, error = job.communicate('y\n', timeout=40)
    assert job.returncode == 66 and 'smb_references_unknown' in error
unchanged()
print('PASS same bytes on a replacement inode invalidated the reviewed removal')
# Selecting SMB checks both roots even when platform data would be retained.
source.write_text(original.replace('/srv/fixture', str(hidden)))
assert 'deployment.smb_path_in_use' in remove('--remove-components', 'smb', expect=66)
source.write_text(original)
unchanged()
reserved = entry.with_name('relaxkonos.conf')
with reserved.open('x') as managed:
    managed.write('[Orphan]\npath = /srv/fixture\n')
assert 'deployment.smb_references_unknown' in remove('--remove-components', 'smb,mihomo', expect=66)
unchanged()
reserved.unlink()
source.write_text('# RelaxKonOS SMB managed include - do not edit\n' + original)
assert 'deployment.smb_references_unknown' in remove('--remove-components', 'smb', '--remove-data', expect=66)
source.write_text(original)
unchanged()
print('PASS explicit SMB selection protected retained data, dedicated include and orphan marker before stop')

receipt_path = Path('/var/lib/relaxkonos-deployment/component-cleanup.json')
db = sqlite3.connect(data/'server/relaxkonos.db')
try:
    for insert, delete in [
        ("INSERT INTO smb_share_operations VALUES(?, 'fixture', 'test', 1, 0, X'01')",
         "DELETE FROM smb_share_operations WHERE operation_id=?"),
        ("INSERT INTO smb_windows_ownership_ledger (share_id,share_name,path_hash,snapshot_hash,reconciliation_required,updated_at)"
         " VALUES(?, 'foreign', 'test', 'other', 0, CURRENT_TIMESTAMP)",
         "DELETE FROM smb_windows_ownership_ledger WHERE share_id=?")]:
        key = str(uuid.uuid4())
        with db:
            db.execute(insert, (key,))
        try:
            assert 'component cleanup' in remove('--remove-components', 'smb,mihomo', expect=66)
            unchanged()
            assert not receipt_path.exists() and not (data/'server/deployment/component-cleanup.json').exists()
        finally:
            with db:
                assert db.execute(delete, (key,)).rowcount == 1
finally:
    db.close()
print('PASS pending share transaction and foreign ownership stopped the entire component selection before service stop')

def component_receipt(names):
    receipt = json.loads(receipt_path.read_bytes())
    execution = receipt['Execution']
    assert receipt['Succeeded'] and execution['succeeded'] and receipt['OperationId'] == execution['planId']
    assert [item['Component'] for item in receipt['Components']] == names
    assert all(item['Succeeded'] for item in receipt['Components'])
    assert [(item['stage'], item['targetId']) for item in execution['completed'][3:]] == [
        (stage, name) for name in names for stage in ('ProcessExplicitComponents', 'VerifyComponentReceipts')]
    return receipt['OperationId']

# The durable snapshot may take long enough for a share or a mount to change.
# Only the isolated guest has these sentinels. Refuse the real removal even
# if the uninstaller regresses and reaches rm without checking the new view.
def late_dependency(point):
    hook = Path('/opt/late-' + point)
    hook.mkdir(mode=0o700)
    (hook/'python3').write_text("""#!/bin/bash
set -eu
if [[ $# == 4 && $1 == -I && $2 == - && $3 == /var/lib/relaxkonos/install-state.json && $4 == stage ]]; then
    exec /usr/bin/python3 -I -c '
import os, sys, subprocess
from pathlib import Path
hook = Path("%s")
link = os.link
def publish(src, dst, **kwargs):
    link(src, dst, **kwargs)
    assert dst == ".purge-sqlite"
    if hook.name == "late-mount":
        target = Path("/var/lib/relaxkonos/server/late-bind")
        target.mkdir()
        subprocess.run(["mount", "--bind", "/srv/fixture", target], check=True)
    if hook.name == "late-share":
        include = Path("/etc/samba/private.conf")
        include.write_text(include.read_text().replace("/srv/fixture", "/var/lib/relaxkonos/server"))
    (hook/"linked").touch()
os.link = publish
sys.argv[0] = "-"
exec(compile(sys.stdin.read(), "<stage>", "exec"), {})
' "${@:3}"
fi
exec /usr/bin/python3 "$@"
""" % hook)
    (hook/'rm').write_text("""#!/bin/bash
set -eu
hook=%s
if [[ $# == 3 && $1 == -rf && $2 == -- && $3 == /var/lib/relaxkonos/server ]]; then
    if [[ $hook != /opt/late-retire ]]; then
        touch "$hook/unsafe"
        exit 1
    fi
    /usr/bin/rm "$@"
    cp -p /etc/samba/private.conf "$hook/new.conf"
    mv "$hook/new.conf" /etc/samba/private.conf
    touch "$hook/swapped"
    exit 0
fi
if [[ $# == 2 && $1 == -- && $2 == /var/lib/relaxkonos/.purge-sqlite ]]; then
    touch "$hook/unsafe"
    exit 1
fi
exec /usr/bin/rm "$@"
""" % hook)
    for name in ('python3', 'rm'):
        (hook/name).chmod(0o700)
    inode = source.stat().st_ino
    result = subprocess.run(['bash', bundle/'deployment/bootstrap/uninstall-relaxkonos.sh',
                             '--non-interactive', '--expected-installation-id', identity, '--remove-data'],
                            env=dict(os.environ, PATH=str(hook)+':'+os.environ['PATH']),
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=130)
    assert (hook/'linked').is_file(), (point, result.returncode)
    assert not (hook/'unsafe').exists(), 'unsafe removal reached after late ' + point
    assert result.returncode == 70 and not program.exists(), (point, result.returncode)
    receipt, = [json.loads(line.removeprefix('uninstall-execution ')) for line in result.stdout.splitlines()
                if line.startswith('uninstall-execution ')]
    failure, = receipt['failed']
    assert not receipt['succeeded'] and failure['stage'] == 'CleanPlatformData'
    assert failure['errorCode'] == 'uninstall.system_data_failed' and not receipt['recoveryMaterialPreserved']
    record = json.loads((data/'install-state.json').read_bytes())
    assert not record['installed'] and record['installationId'] == identity and (data/'deployment/server.env').is_file()
    assert (data/'.purge-sqlite').is_file() and (outside/'before').read_bytes() == probe.read_bytes()
    databases = ('relaxkonos.db', 'security-audit.db', 'event-alerts.db')
    assert set(databases) <= record['purgeDatabase']['files'].keys()
    if point == 'retire':
        assert (hook/'swapped').is_file() and source.stat().st_ino != inode and source.read_text() == original
        assert not (data/'server').exists() and 'deployment.smb_references_unknown' in result.stdout
    else:
        assert all((data/'server'/name).is_file() for name in databases)
        if point == 'share':
            assert 'deployment.smb_path_in_use' in result.stdout
            source.write_text(original)
        else:
            assert 'Unresolved transaction, workload, mount or retained component dependency.' in result.stdout
            target = data/'server/late-bind'
            assert target.samefile(outside)
            subprocess.run(['umount', str(target)], check=True)
            target.rmdir()
    assert install() == identity and not (data/'.purge-sqlite').exists()
    assert all((data/'server'/name).is_file() for name in databases)
    assert subprocess.check_output(['systemctl', 'show', 'smbd.service', '-p', 'MainPID', '--value']) == master
    print('PASS late ' + point + ' refused before removal, snapshot and keys retained, same identity reinstalled')


for interruption in ('share', 'mount', 'retire'):
    late_dependency(interruption)

config = [(p.stat().st_ino, p.read_bytes()) for p in (entry, source)]
remove('--remove-components', 'smb')
first = component_receipt(['smb'])
assert not program.exists() and data.is_dir()
assert (data/'server/deployment/component-cleanup.json').read_bytes() == receipt_path.read_bytes()
assert install() == identity
assert subprocess.check_output(['systemctl', 'show', 'smbd.service', '-p', 'MainPID', '--value']) == master
assert [(p.stat().st_ino, p.read_bytes()) for p in (entry, source)] == config
print('PASS explicit SMB empty ownership, receipt verified and same identity reinstalled', first)
remove('--remove-data', '--remove-components', 'mihomo,smb')
final = component_receipt(['smb', 'mihomo'])
assert final != first
print('PASS independent ordered SMB and Mihomo receipts after purge', final)
assert not program.exists() and not data.exists()
assert subprocess.check_output(['systemctl', 'show', 'smbd.service', '-p', 'MainPID', '--value']) == master
assert [(p.stat().st_ino, p.read_bytes()) for p in (entry, source)] == config
subprocess.run(client+['get before /opt/download'], check=True, capture_output=True, timeout=10)
subprocess.run(client+['put /opt/download after'], check=True, capture_output=True, timeout=10)
assert (outside/'after').read_bytes() == Path('/opt/download').read_bytes() == probe.read_bytes()
print('PASS independent Samba master, include, authenticated SMB3 upload and download after purge')
print('PASS isolated Samba uninstall')
