"""Executed by the private boot harness after PAM login. No host share or credentials."""
assert samba and {i[1] for i in socket.if_nameindex()} == {'lo'}
test = subprocess.run(['/usr/bin/sudo', '-n', str(helper), '--user-execution'], user=1101, group=1101,
                      extra_groups=[], capture_output=True, input=b'', timeout=15)
assert test.returncode == 1 and b'invalid' in test.stdout.lower(), (test.returncode, test.stderr[:180])
source = Path('/etc/samba/fixture.conf')
main = Path('/etc/samba/smb.conf')
main.write_text("""[global]
    security = user
    server role = standalone server
    workgroup = WORKGROUP
    netbios name = PRIVATE
    interfaces = lo
    bind interfaces only = yes
    smb ports = 445
    include = /etc/samba/fixture.conf
""")
source.write_text("""# external definition
[Documents]
    comment = Original remark
    path = /srv/fixture
    read only = yes
    guest ok = no
    valid users = rktest
    browseable = yes
    available = yes
    create mask = 0640
""")
source.chmod(0o640)
original = source.read_bytes()
entry = main.read_bytes()
probe = Path('/srv/fixture/probe')
probe.write_bytes(secrets.token_bytes(32))
secret = secrets.token_hex(24)
with open('/opt/private.auth', 'x') as auth:
    os.fchmod(auth.fileno(), 0o600)
    auth.write('username = rktest\npassword = ' + secret + '\n')
subprocess.run(['smbpasswd', '-s', '-a', 'rktest'], input=(secret+'\n')*2, text=True,
               stdout=log, stderr=log, check=True, timeout=10)
del secret


def shares():
    result = api(route+'shares')
    issues = [i['code'] for s in result['summary']['sources'] for i in s['issues']]
    assert result['summary']['outcome'] == 'partial' and issues == ['effective_access_unverified'], issues
    item, = result['items']
    assert item['ownership'] == 'noRecord'
    resource = item['resource']
    assert resource['value']['name'] == 'Documents' and not resource['value']['managed']
    return resource


def preview(label):
    resource = shares()
    change = dict(kind='patch', shareRef=resource['resourceKey'], expectedRevision=resource['revision'],
                  patch=dict(description=label))
    api(route+'shares/preview', {k:v for k,v in change.items() if k != 'expectedRevision'}, 428)
    review = api(route+'shares/preview', change)
    assert review['blockers'] == [] and review['directoryPreserved'] and not review['accessMayChange'], review['blockers']
    assert review['reloadRequired'] == (label != 'On disk')
    if label == 'On disk':
        denied = api(route+'shares/preview', dict(change, patch=dict(readOnly=False)))
        assert 'coverage_incomplete' in denied['blockers']
        denied = api(route+'shares/preview', {**{k:v for k,v in change.items() if k != 'patch'}, 'kind':'removeDefinition'})
        assert 'creation_continuity_unverified' in denied['blockers']
    return dict(operationId=str(uuid.uuid4()), reviewId=review['reviewId'], intent=change)


def serve():
    subprocess.run(['systemctl', 'start', 'smbd.service'], check=True, timeout=28)
    for _ in range(40):
        with socket.socket() as client:
            if client.connect_ex(('127.0.0.1',445)) == 0:
                break
        time.sleep(.15)
    else:
        raise RuntimeError('smbd not listening')
    return subprocess.check_output(['systemctl','show','-p','MainPID','--value','smbd.service'], text=True).strip()


def transfer():
    base = ['smbclient','//127.0.0.1/Documents','-m','SMB3','--option=client min protocol=SMB3','-A','/opt/private.auth','-c']
    copy = Path('/opt/download')
    subprocess.run(base+['get probe /opt/download'], check=True, stdout=log, stderr=log, timeout=12)
    assert copy.read_bytes() == probe.read_bytes()
    copy.unlink()
    assert subprocess.run(base+['put /srv/fixture/probe denied'], stdout=log, stderr=log, timeout=12).returncode != 0
    assert not (probe.parent/'denied').exists()


def apply(change, expected):
    result = api(route+'shares/apply', change)
    assert result['stage'] == expected and result['nativeCommitted'] and result['auditState'] == 'recorded', result
    assert result['operationId'] == change['operationId'] and result['ledgerState'] == 'notRequired'
    assert result['verificationState'] == expected
    label = change['intent']['patch']['description']
    assert shares()['value']['description'] == label
    assert source.read_bytes() == original.replace(b'Original remark', label.encode())
    assert (source.stat().st_mode & 0o777) == 0o640 and source.stat().st_uid == 0 and source.stat().st_gid == 0
    assert main.read_bytes() == entry and not list(source.parent.glob(".rk-samba-*"))
    inode = source.stat().st_ino
    assert api(route+'operations/'+change['operationId']) == result
    assert api(route+'shares/apply', change) == result
    assert source.stat().st_ino == inode
    api(route+'shares/apply', dict(change, intent=dict(change['intent'],patch=dict(description='Mismatch'))),409)
    return result


def visible(label):
    for _ in range(10):
        listing = subprocess.run(['smbclient','-g','-L','127.0.0.1','-m','SMB3','--option=client min protocol=SMB3',
                                 '-A','/opt/private.auth'], capture_output=True, text=True, timeout=12)
        if 'Disk|Documents|'+label in listing.stdout.splitlines():
            return
        time.sleep(.15)
    raise AssertionError('SMB3 did not advertise the expected share description')


stopped = preview('On disk')
api(route+'shares/apply', dict(stopped, reviewId='sr_'+'0'*43),409)
assert source.read_bytes() == original
first = apply(stopped,'configurationOnly')
assert subprocess.run(['systemctl','is-active','--quiet','smbd.service']).returncode != 0
check('unregistered include, read-only and removal denied, stopped publication with exact bytes, owner and mode')
pid = serve()
transfer()
visible('On disk')
check('SMB3 loopback read succeeded, write denied and description visible')
running = preview('Live remark')
prior = source.read_bytes()
source.write_bytes(prior+b'# preserve\n')
api(route+'shares/apply',running,409)
assert source.read_bytes() == prior+b'# preserve\n'
source.write_bytes(prior)
running = preview('Live remark')
second = apply(running,'verified')
visible('Live remark')
transfer()
assert subprocess.check_output(['systemctl','show','-p','MainPID','--value','smbd.service'],text=True).strip() == pid
check('drift refused, testparm and live reload, same master, updated SMB3 description, unchanged read/write behavior')
stop()
processes = start()
assert api(route+'operations/'+stopped['operationId']) == first
assert api(route+'operations/'+running['operationId']) == second
assert api(route+'shares/apply',running) == second
api(route+'shares/preview', running['intent'],404)
check('restarted Core and Helper, same actor receipt recovery, old reference rejected')
restored = preview('Original remark')
apply(restored,'verified')
visible('Original remark')
transfer()
assert source.read_bytes() == original
check('original Samba definition and actual SMB3 data verified')

# Make the extra systemd reload step reject only the new intent. The rollback must
# verify the replacement identity, reload the original and retain an honest receipt.
drop = Path('/etc/systemd/system/smbd.service.d/refuse.conf')
drop.write_text('[Service]\nExecReload=/usr/bin/grep -q "comment = Original remark" /etc/samba/fixture.conf\n')
subprocess.run(['systemctl', 'daemon-reload'], check=True)
refused = preview('Refuse this change')
receipt = api(route+'shares/apply', refused)
assert receipt['stage'] == 'compensated' and receipt['verificationState'] == 'verified', receipt
assert receipt['auditState'] == 'recorded' and receipt['nativeCommitted']
assert source.read_bytes() == original and main.read_bytes() == entry
assert not list(source.parent.glob('.rk-samba-*'))
assert api(route+'operations/'+refused['operationId']) == receipt
after = source.stat().st_ino
assert api(route+'shares/apply', refused) == receipt and after == source.stat().st_ino
visible('Original remark')
transfer()
check('reload rejection compensated, SMB3 access and original definition intact, no staging files or replay')
