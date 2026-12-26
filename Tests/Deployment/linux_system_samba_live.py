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

def unchanged():
    assert all(pid(name) == old for name, old in services.items())
    assert not marker.exists() and program.is_dir() and data.is_dir()
    assert subprocess.check_output(['systemctl', 'show', 'smbd.service', '-p', 'MainPID', '--value']) == master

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
config = [(p.stat().st_ino, p.read_bytes()) for p in (entry, source)]
remove('--remove-data')
assert not program.exists() and not data.exists()
assert subprocess.check_output(['systemctl', 'show', 'smbd.service', '-p', 'MainPID', '--value']) == master
assert [(p.stat().st_ino, p.read_bytes()) for p in (entry, source)] == config
subprocess.run(client+['get before /opt/download'], check=True, capture_output=True, timeout=10)
subprocess.run(client+['put /opt/download after'], check=True, capture_output=True, timeout=10)
assert (outside/'after').read_bytes() == Path('/opt/download').read_bytes() == probe.read_bytes()
print('PASS independent Samba master, include, authenticated SMB3 upload and download after purge')
print('PASS isolated Samba uninstall')
