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


sibling_names = []


def shares(name='Documents'):
    result = api(route+'shares')
    issues = [i['code'] for s in result['summary']['sources'] for i in s['issues']]
    assert result['summary']['outcome'] == 'partial' and issues == ['effective_access_unverified'], issues
    items = {i['resource']['value']['name']: i for i in result['items']}
    assert len(items) == len(result['items']) and set(items) == {'Documents', *sibling_names}
    item = items[name]
    assert item['ownership'] == 'noRecord'
    resource = item['resource']
    assert resource['value']['name'] == name and not resource['value']['managed']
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
        assert 'removal_authorization_required' in denied['blockers']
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


def transfer(writable=False):
    base = ['smbclient','//127.0.0.1/Documents','-m','SMB3','--option=client min protocol=SMB3','-A','/opt/private.auth','-c']
    copy = Path('/opt/download')
    subprocess.run(base+['get probe /opt/download'], check=True, stdout=log, stderr=log, timeout=12)
    assert copy.read_bytes() == probe.read_bytes()
    copy.unlink()
    if writable:
        anonymous = base[:-3] + ['-N', '-c', 'put /srv/fixture/probe denied']
        assert subprocess.run(anonymous, stdout=log, stderr=log, timeout=12).returncode != 0
        assert not (probe.parent/'denied').exists()
        subprocess.run(base+['put /srv/fixture/probe uploaded'], check=True, stdout=log, stderr=log, timeout=12)
        subprocess.run(base+['get uploaded /opt/download'], check=True, stdout=log, stderr=log, timeout=12)
        assert copy.read_bytes() == probe.read_bytes() == (probe.parent/'uploaded').read_bytes()
        copy.unlink()
        return
    assert subprocess.run(base+['put /srv/fixture/probe denied'], stdout=log, stderr=log, timeout=12).returncode != 0
    assert not (probe.parent/'denied').exists()


def apply(change, expected):
    result = api(route+'shares/apply', change)
    assert result['stage'] == expected and result['nativeCommitted'] and result['auditState'] == 'recorded', result
    assert result['operationId'] == change['operationId'] and result['ledgerState'] == 'notRequired'
    assert result['verificationState'] == expected
    patch = change['intent']['patch']
    label = patch.get('description', 'Original remark')
    value = shares()['value']
    assert value['description'] == label and value['diskFlags']['readOnly'] == patch.get('readOnly', True)
    expected_file = original.replace(b'Original remark', label.encode())
    if patch.get('readOnly') is False:
        expected_file = expected_file.replace(b'read only = yes', b'read only = no')
    assert source.read_bytes() == expected_file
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

import hashlib
policy = Path('/etc/samba/relaxkonos-access.json')
writable = original.replace(b'read only = yes', b'read only = no')


def digest(data):
    return hashlib.sha256(data).hexdigest().upper()


grant = dict(Share='Documents', Path='/srv/fixture', User='rktest', EntrySha256=digest(entry),
             ReadOnlySha256=digest(original), WritableSha256=digest(writable))


def access(read_only, denied=False, mixed=False):
    resource = shares()
    patch = dict(readOnly=read_only)
    if mixed:
        patch['description'] = 'Mixed change'
    change = dict(kind='patch', shareRef=resource['resourceKey'], expectedRevision=resource['revision'], patch=patch)
    review = api(route+'shares/preview', change)
    assert review['accessMayChange'] and review['directoryPreserved'] and review['reloadRequired']
    if denied:
        assert 'coverage_incomplete' in review['blockers'], review['blockers']
        return
    assert not review['blockers'], review['blockers']
    return dict(operationId=str(uuid.uuid4()), reviewId=review['reviewId'], intent=change)


access(False, denied=True)
policy.write_text(json.dumps(grant))
policy.chmod(0o644)
access(False, denied=True)
policy.chmod(0o600)
for invalid in [dict(grant, User='other'), dict(grant, Path='/srv/other'), dict(grant, WritableSha256='A'*64)]:
    policy.write_text(json.dumps(invalid))
    access(False, denied=True)
policy.write_text(json.dumps(grant)[:-1] + ', "User":"rktest"}')
access(False, denied=True)
policy.write_text(json.dumps(grant))
access(False, denied=True, mixed=True)
stale = access(False)
policy.write_text(json.dumps(grant, indent=2))
api(route+'shares/apply', stale, 409)
assert source.read_bytes() == original
transfer()
check('missing, unsafe, mismatched, duplicate, mixed and rotated Samba grants refused')
directory = probe.parent.stat()
apply(access(False), 'verified')
transfer(writable=True)
apply(access(True), 'verified')
transfer()
now = probe.parent.stat()
assert (now.st_ino, now.st_uid, now.st_gid, now.st_mode) == (directory.st_ino, directory.st_uid, directory.st_gid, directory.st_mode)
assert (probe.parent/'uploaded').read_bytes() == probe.read_bytes()
assert subprocess.check_output(['systemctl','show','-p','MainPID','--value','smbd.service'],text=True).strip() == pid
check('approved read-only toggle, authenticated SMB3 upload and download, anonymous denied, write refused after restore')

drop = Path('/etc/systemd/system/smbd.service.d/refuse.conf')
drop.write_text('[Service]\nExecReload=/usr/bin/grep -q "read only = yes" /etc/samba/fixture.conf\n')
subprocess.run(['systemctl', 'daemon-reload'], check=True)
refused = access(False)
receipt = api(route+'shares/apply', refused)
assert receipt['stage'] == 'compensated' and receipt['verificationState'] == 'verified', receipt
assert receipt['nativeCommitted'] and receipt['auditState'] == 'recorded'
assert original == source.read_bytes() and main.read_bytes() == entry
assert api(route+'shares/apply', refused) == receipt
transfer()
policy.unlink()
check('rejected writable reload compensated, read-only SMB3 access restored')

# Make the extra systemd reload step reject only the new intent. The rollback must
# verify the replacement identity, reload the original and retain an honest receipt.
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

if Path('/opt/nginx-clients').is_dir() and not Path('/opt/samba-removal').exists():
    import runpy
    drop.unlink()
    subprocess.run(['systemctl', 'daemon-reload'], check=True)
    policy.write_text(json.dumps(grant))
    policy.chmod(0o600)
    (probe.parent/'uploaded').unlink()
    def verify_handoff(stage):
        can_write = stage == 'desktop'
        assert main.read_bytes() == entry and source.read_bytes() == (writable if can_write else original)
        assert shares()['value']['diskFlags']['readOnly'] is (not can_write)
        assert subprocess.check_output(['systemctl', 'show', '-p', 'MainPID', '--value', 'smbd.service'], text=True).strip() == pid
        if can_write:
            assert not (probe.parent/'uploaded').exists()
        transfer(writable=can_write)
        assert (probe.parent/'uploaded').read_bytes() == probe.read_bytes()
        assert not list(source.parent.glob('.rk-samba-*'))
        check('Samba native definition, same daemon and authenticated SMB3 ' +
              ('write' if can_write else 'write rejection') + ' after ' + stage)
    runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](password, verify_handoff, by_stage=True)
    policy.unlink()

    # Start a new platform identity with an empty data directory, leaving smbd and the include intact.
    prior_token = token
    prior_ref = shares()['resourceKey']
    stop()
    assert data == Path('/opt/server/data') and (data/'identity.db').is_file()
    data.rename('/opt/previous-platform-data')
    data.mkdir(mode=0o700)
    os.chown(data, 1101, 1101)
    env.update(Observability__InstanceId=str(uuid.uuid4()), Jwt__Secret=secrets.token_hex(48),
               Observability__AuditHmacKey=base64.b64encode(secrets.token_bytes(32)).decode())
    transfer()
    processes = start()
    fresh_token, token = token, prior_token
    api(route+'shares', expected=401)
    token = fresh_token
    fresh = shares()
    assert fresh['resourceKey'] != prior_ref and fresh['value']['diskFlags']['readOnly'] is True
    assert fresh['value']['description'] == 'Original remark'
    api(route+'operations/'+running['operationId'], expected=404)
    api(route+'shares/preview', dict(kind='patch', shareRef=prior_ref, expectedRevision=fresh['revision'],
                                     patch=dict(description='Stale identity')), 404)
    assert source.read_bytes() == original
    apply(preview('New platform'), 'verified')
    visible('New platform')
    apply(preview('Original remark'), 'verified')
    visible('Original remark')
    verify_handoff('new platform')
    check('fresh Core data and signing identity, old login, operation and share reference rejected, new review verified')

# Remove only this boot's exact external definition, never the directory or its contents.
remove_policy = Path('/etc/samba/relaxkonos-remove.json')
assert api(route+'capabilities')['shareRemovalSupported']
assert not remove_policy.exists()
expected_files = {p.name: (p.stat().st_ino, p.read_bytes()) for p in probe.parent.iterdir()}


def approve_removal():
    approval = dict(Share='Documents', Path='/srv/fixture', User='rktest', EntrySha256=digest(entry),
                    DefinitionSha256=digest(source.read_bytes()), Revision=shares()['revision'])
    remove_policy.write_text(json.dumps(approval))
    remove_policy.chmod(0o600)


def removal(allowed, name='Documents'):
    resource = shares(name)
    action, = [a for a in resource['actions'] if a['action'] == 'remove']
    intent = dict(kind='removeDefinition', shareRef=resource['resourceKey'], expectedRevision=resource['revision'])
    review = api(route+'shares/preview', intent)
    assert review['directoryPreserved'] and review['accessMayChange'] and review['reloadRequired']
    difference, = review['differences']
    assert difference['before'] == name and difference.get('after') is None
    if allowed:
        assert action['availability'] == 'requiresConfirmation' and action['reasonCode'] == 'removal_review_required'
        assert not review['blockers'] and review['apply']['availability'] == 'requiresConfirmation', review['blockers']
    else:
        assert action['availability'] != 'requiresConfirmation'
        assert 'removal_authorization_required' in review['blockers'] and review['apply']['availability'] == 'denied'
    request = dict(operationId=str(uuid.uuid4()), reviewId=review['reviewId'], intent=intent)
    if not allowed:
        api(route+'shares/apply', request, 409)
    return request


removal(False)
approve_removal()
remove_policy.chmod(0o644)
removal(False)
remove_policy.chmod(0o600)
revoked = removal(True)
remove_policy.unlink()
api(route+'shares/apply', revoked, 409)
approve_removal()
replaced = removal(True)
duplicate = source.with_suffix('.new')
duplicate.write_bytes(original)
duplicate.chmod(0o640)
os.replace(duplicate, source)
api(route+'shares/apply', replaced, 409)
removal(False)
assert source.read_bytes() == original
transfer()
check('removal denied for absent, public, revoked and byte-identical replaced definitions')

if not drop.exists():
    drop.write_text('[Service]\nExecReload=/usr/bin/grep -q "comment = Original remark" /etc/samba/fixture.conf\n')
    subprocess.run(['systemctl', 'daemon-reload'], check=True)
approve_removal()
refused = removal(True)
failed = api(route+'shares/apply', refused)
assert failed['stage'] == 'compensated' and failed['verificationState'] == 'verified', failed
assert failed['auditState'] == 'recorded' and failed['nativeCommitted']
assert source.read_bytes() == original and main.read_bytes() == entry
assert api(route+'shares/apply', refused) == failed
removal(False)
visible('Original remark')
transfer()
check('removal reload refused, original definition and SMB3 read restored, spent authorization denied')

drop.unlink()
subprocess.run(['systemctl', 'daemon-reload'], check=True)
approve_removal()
request = removal(True)
api(route+'shares/apply', dict(request, reviewId='sr_'+'0'*43), 409)
result = api(route+'shares/apply', request)
assert result['stage'] == 'verified' and result['verificationState'] == 'verified', result
assert result['nativeCommitted'] and result['ledgerState'] == 'notRequired' and result['auditState'] == 'recorded'


retained = b'# external definition\n'
independent = {}


def verify_missing():
    for path, (stamp, data) in independent.items():
        assert path.stat().st_ino == stamp.st_ino and path.stat().st_ctime_ns == stamp.st_ctime_ns
        assert path.read_bytes() == data
    remaining = api(route+'shares')['items']
    assert [item['resource']['value']['name'] for item in remaining] == sibling_names
    if sibling_names:
        assert [item['resource']['value'] for item in remaining] == controls
        read_controls()
    assert source.read_bytes() == retained and main.read_bytes() == entry
    assert source.stat().st_mode & 0o777 == 0o640 and source.stat().st_uid == source.stat().st_gid == 0
    assert not list(source.parent.glob('.rk-samba-*'))
    assert subprocess.check_output(['systemctl','show','-p','MainPID','--value','smbd.service'],text=True).strip() == pid
    for _ in range(15):
        unavailable = subprocess.run(['smbclient','//127.0.0.1/Documents','-m','SMB3','--option=client min protocol=SMB3',
                                      '-A','/opt/private.auth','-c','ls'], capture_output=True, timeout=10)
        if unavailable.returncode != 0 and b'NT_STATUS_BAD_NETWORK_NAME' in unavailable.stdout + unavailable.stderr:
            break
        time.sleep(.2)
    else:
        raise AssertionError('Expected explicit missing SMB3 share')
    assert probe.parent.stat().st_ino == directory.st_ino
    assert {p.name: (p.stat().st_ino, p.read_bytes()) for p in probe.parent.iterdir()} == expected_files


verify_missing()
check('authorized removal '+request['operationId']+' same smbd '+pid+', SMB3 BAD_NETWORK_NAME, data and comments preserved')
removed_inode = source.stat().st_ino
remove_policy.unlink()
stop()
processes = start()
assert api(route+'operations/'+request['operationId']) == result
assert api(route+'shares/apply', request) == result and api(route+'shares')['items'] == []
assert source.stat().st_ino == removed_inode
check('restarted Core and Helper, absent definition and idempotent removal receipt')

# Three independent definitions in the same include. Only the middle one is authorized.
sibling_names = ['Archive', 'PublicDocs']
samples = {name: secrets.token_bytes(32) for name in sibling_names}


def control_definition(name):
    folder = Path('/srv') / name
    folder.mkdir(mode=0o755)
    os.chown(folder, 1100, 1100)
    (folder / 'probe').write_bytes(samples[name])
    (folder / 'probe').chmod(0o644)
    return original.replace(b'Documents', name.encode()).replace(b'/srv/fixture', str(folder).encode()).replace(
        b'Original remark', name.encode()+b' remark')


def read_controls():
    for name in sibling_names:
        copy = Path('/opt/download')
        subprocess.run(['smbclient', '//127.0.0.1/'+name, '-m', 'SMB3', '--option=client min protocol=SMB3',
                        '-A', '/opt/private.auth', '-c', 'get probe /opt/download'],
                       check=True, stdout=log, stderr=log, timeout=12)
        assert copy.read_bytes() == samples[name]
        copy.unlink()


prefix, suffix = map(control_definition, sibling_names)
combined = prefix + original + suffix
retained = prefix + retained + suffix
source.write_bytes(combined)
subprocess.run(['systemctl', 'reload', 'smbd.service'], check=True, timeout=30)
read_controls()
controls = [shares(name)['value'] for name in sibling_names]
approve_removal()
for name in sibling_names:
    removal(False, name)
stale = removal(True)
source.write_bytes(combined.replace(b'Archive remark', b'Changed remark'))
api(route+'shares/apply', stale, 409)
removal(False)
assert source.read_bytes() == combined.replace(b'Archive remark', b'Changed remark')
for unsafe in [prefix.replace(b'/srv/Archive', b'/srv/fixture'), prefix.replace(b'browseable = yes', b'browseable = no'),
               prefix.replace(b'guest ok = no', b'guest ok = yes'), prefix + b'    admin users = rktest\n']:
    source.write_bytes(unsafe + original + suffix)
    approval = dict(Share='Documents', Path='/srv/fixture', User='rktest', EntrySha256=digest(entry),
                    DefinitionSha256=digest(source.read_bytes()), Revision=api(route+'shares')['items'][0]['resource']['revision'])
    remove_policy.write_text(json.dumps(approval))
    target, = [i['resource'] for i in api(route+'shares')['items'] if i['resource']['value']['name'] == 'Documents']
    denied = api(route+'shares/preview', dict(kind='removeDefinition', shareRef=target['resourceKey'],
                                            expectedRevision=target['revision']))
    assert 'removal_authorization_required' in denied['blockers']
source.write_bytes(combined)
check('sibling targets, changed sibling, repeated path, hidden, guest and unknown parameter denied')


def exercise_removal(label):
    global processes
    drop.write_text('[Service]\nExecReload=/usr/bin/grep -q "comment = Original remark" /etc/samba/fixture.conf\n')
    subprocess.run(['systemctl', 'daemon-reload'], check=True)
    approve_removal()
    refused = removal(True)
    failed = api(route+'shares/apply', refused)
    assert failed['stage'] == 'compensated' and failed['verificationState'] == 'verified', failed
    assert source.read_bytes() == combined
    read_controls()
    transfer()
    check(label+', compensated '+refused['operationId']+', exact bytes and three SMB3 reads')
    drop.unlink()
    subprocess.run(['systemctl', 'daemon-reload'], check=True)
    approve_removal()
    request = removal(True)
    result = api(route+'shares/apply', request)
    assert result['stage'] == result['verificationState'] == 'verified' and result['auditState'] == 'recorded', result
    verify_missing()
    remove_policy.unlink()
    removed_inode = source.stat().st_ino
    stop()
    processes = start()
    assert api(route+'operations/'+request['operationId']) == api(route+'shares/apply', request) == result
    assert source.stat().st_ino == removed_inode
    verify_missing()
    return request['operationId']


operation = exercise_removal('three shares')
check('middle removal '+operation+' same smbd '+pid+', BAD_NETWORK_NAME, Archive and PublicDocs SMB3 reads, replay after restart')

# Move the static shares to three direct, separately scoped includes. The grant
# must bind the second file and the current identities of both adjacent files.
left = source.with_name('archive.conf')
right = source.with_name('public.conf')
left.write_bytes(prefix)
right.write_bytes(suffix)
for path in (left, right):
    path.chmod(0o640)
combined = original
retained = b'# external definition\n'
source.write_bytes(combined)
entry = entry.replace(b'    include = /etc/samba/fixture.conf\n',
                      b'    include = /etc/samba/archive.conf\n[global]\n    include = /etc/samba/fixture.conf\n'
                      b'[global]\n    include = /etc/samba/public.conf\n')
main.write_bytes(entry)
subprocess.run(['systemctl', 'reload', 'smbd.service'], check=True, timeout=30)
visible('Original remark')
read_controls()
transfer()
approve_removal()
for name in sibling_names:
    removal(False, name)
stale = removal(True)
duplicate.write_bytes(suffix)
duplicate.chmod(0o640)
os.replace(duplicate, right)
api(route+'shares/apply', stale, 409)
removal(False)
assert source.read_bytes() == combined
approve_removal()
wrong_file = json.loads(remove_policy.read_text())
wrong_file['DefinitionSha256'] = digest(prefix)
remove_policy.write_text(json.dumps(wrong_file))
removal(False)
check('three files, unauthorized targets, adjacent inode replacement and wrong target file digest denied')
independent = {p: (p.stat(), p.read_bytes()) for p in (main, left, right)}
operation = exercise_removal('three files')
check('second file removal '+operation+' same smbd '+pid+', BAD_NETWORK_NAME, entry and adjacent inodes, ctimes and bytes unchanged, SMB3 reads and replay')

if Path('/opt/samba-removal').is_file():
    import runpy
    assert Path('/opt/nginx-clients').is_dir()

    def restore_fixture():
        # The operator, outside the product, explicitly restores this private fixture
        # before each client. Neither the old revision nor its grant is reusable.
        assert source.read_bytes() == retained and main.read_bytes() == entry
        assert not remove_policy.exists()
        source.write_bytes(combined)
        subprocess.run(['systemctl', 'reload', 'smbd.service'], check=True, timeout=30)
        visible('Original remark')
        transfer()
        read_controls()
        approve_removal()

    def verify_removal(stage):
        verify_missing()
        if stage in ('desktop', 'android'):
            remove_policy.unlink()
        check('verified SMB3 BAD_NETWORK_NAME, same smbd, two sibling reads, comments, data and directory after ' + stage)
        if stage == 'desktop':
            restore_fixture()

    restore_fixture()
    runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](password, verify_removal, by_stage=True)
