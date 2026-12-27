"""Executed only by run-squid-systemd-linux.sh identity in a disposable private boot."""
import sqlite3

assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {i[1] for i in socket.if_nameindex()} == {'lo'}
assert os.geteuid() == 0 and not database_fixture
database = data/'relaxkonos.db'
passwd_file, shadow_file, group_file = map(Path, ('/etc/passwd', '/etc/shadow', '/etc/group'))
assert all(not p.is_symlink() and not p.is_mount() for p in (passwd_file, group_file, shadow_file))
initial_users = passwd_file.read_text()
initial_groups = group_file.read_text()
initial_shadow = shadow_file.read_text()
assert {s.split(':')[0] for s in initial_users.splitlines()} == {'root', 'proxy', 'nobody', 'rktest', 'rkserver'}
assert initial_shadow == f'root:!:20000:0:99999:7:::\nrktest:{hashed}:20000:0:99999:7:::\n'
assert 'rksubject' not in initial_groups
assert data == Path('/opt/server/data') and database.is_file()
subject_secret = secrets.token_hex(32)
subject_hash = subprocess.check_output(['openssl', 'passwd', '-6', '-stdin'], input=subject_secret + '\n', text=True).strip()


def account(uid):
    assert all(p.poll() is not None for p in processes)
    assert uid in (None, 1102, 1103)
    passwd_file.write_text(initial_users + (f'rksubject:x:{uid}:1102:subject:/home/rksubject:/bin/bash\n' if uid else ''))
    group_file.write_text(initial_groups + ('rksubject:x:1102:\n' if uid else ''))
    shadow_file.write_text(initial_shadow + (f'rksubject:{subject_hash}:20000:0:99999:7:::\n' if uid else ''))


def subject(expected=200):
    global token
    token = None
    return api('auth/login', dict(identifier='rksubject', password=subject_secret, clientPlatform='linux',
                                  deviceName='UID acceptance', clientVersion='1.0'), expected)


def principal(value):
    claims = json.loads(base64.urlsafe_b64decode(value.split('.')[1] + '=='))
    return uuid.UUID(claims['sub']), uuid.UUID(claims['workspace_id'])


def verify_state(review, version, recovered=0):
    db = sqlite3.connect(database.as_uri() + '?mode=ro', uri=True)
    try:
        rows = db.execute("""SELECT PlatformIdentity,IdentityReviewRequired,SecurityVersion,w.Id
                              FROM users u JOIN workspaces w ON u.Id=w.UserId WHERE u.Id=?""",
                          (str(owner).upper(),)).fetchall()
        assert rows == [('1102', review, version, str(workspace).upper())]
        events = dict(db.execute("""SELECT EventType,count(*) FROM authentication_security_events
                       WHERE CanonicalUserId=? AND EventType IN ('AccountLoginRecovered','CanonicalIdentityMismatch')
                       GROUP BY EventType""", (str(owner).upper(),)))
        assert events.get('CanonicalIdentityMismatch', 0) == int(version > 0)
        assert events.get('AccountLoginRecovered', 0) == recovered
    finally:
        db.close()


def recover(confirm, expected):
    assert all(p.poll() is not None for p in processes)
    result = subprocess.run([server/'RelaxKonOS.Server', 'auth', 'recover', '--database', database,
                             '--user-id', str(owner), '--enable-system-login', '--remove-alias'],
                            cwd=server, env=env, input=str(confirm)+'\n', text=True, capture_output=True, timeout=20)
    assert result.returncode == expected
    if expected == 0:
        assert 'Recovery completed' in result.stdout
    elif confirm == owner:
        assert 'Repair and verify' in result.stderr and 'Type the user GUID' not in result.stdout
    else:
        assert 'Recovery cancelled' in result.stderr


def purge_check(retained, target="browser.bookmarks"):
    assert all(p.poll() is not None for p in processes)
    run = subprocess.run([server/'RelaxKonOS.Server', 'check-data-purge', data], cwd=server, env=env,
                         user=1101, group=1101, extra_groups=[], text=True, capture_output=True, timeout=20)
    expected = 'purge-blocked retained=' + target if retained else 'purge-check-ok'
    assert run.returncode == (66 if retained else 0) and run.stdout.strip() == expected, (run.returncode, run.stdout[:150])


def removal():
    review = api(bookmarks + '/removal/review', method='POST')
    assert review['count'] == 1 and review['dataId'] == 'browser.bookmarks'
    return dict(review=review, confirmedDataId=review['dataId'])


survivor = principal(token)
stop()
account(1102)
key = Path('/opt/subject.key')
with key.open('xb') as stream:
    os.fchmod(stream.fileno(), 0o600)
    stream.write(secrets.token_bytes(32))
os.chown(key, 1101, 1101)
binding = 'BusinessRecovery__Subjects__Linux__1102__'
env.update({'BusinessRecovery__HostId': str(uuid.uuid4()), binding+'Username': 'rksubject',
            binding+'SubjectId': str(uuid.uuid4()), binding+'KeyFile': str(key)})
processes = start()
original = subject()['tokens']
owner, workspace = principal(original['accessToken'])
verify_state(0, 0)
token = original['accessToken']
bookmarks = 'browser/bookmarks'
marker = dict(title='Original owner', url='https://old-owner.test/')
def remove_and_verify():
    approved = removal()
    plan = approved['review']['planId']
    path = bookmarks + '/removal/receipts/' + plan
    api(path, expected=404)
    result = api(bookmarks + '/removal/apply', approved)
    assert result == dict(planId=plan, dataId='browser.bookmarks', removed=1)
    api(bookmarks + '/removal/apply', approved, 409)
    assert api(path) == result
    return path, result


api(bookmarks, dict(title='Initial', url='https://receipt.test/'), 201)
initial_path, initial_receipt = remove_and_verify()
created = api(bookmarks, marker, 201)
sealed = api(bookmarks + '/backup', method='POST')
assert b'old-owner.test' not in base64.b64decode(sealed['data'], validate=True)
old_review = removal()
stop()
account(None)
processes = start()
assert principal(token) == survivor
verify_state(1, 1)
token = original['accessToken']
api('auth/me', expected=401)
token = None
api('auth/refresh', dict(refreshToken=original['refreshToken']), 401)
check('deleted Linux UID isolated, old access and refresh denied, other PAM user and workspace unchanged')
stop()
purge_check(True)
account(1103)
recover(owner, 1)
processes = start()
token = subject()['tokens']['accessToken']
replacement = principal(token)
assert replacement[0] != owner and replacement[1] != workspace
api(initial_path, expected=404)
check('same-name replacement UID denied the old bookmark removal receipt')
assert not api(bookmarks)
api(bookmarks + '/restore', sealed, 409)
api(bookmarks + '/removal/apply', old_review, 409)
assert not api(bookmarks)
check('replacement could not read or restore old encrypted bookmarks or reuse their removal review')
verify_state(1, 1)
check('same Linux name with new UID received a distinct workspace and could not recover the old identity')
stop()
account(1102)
processes = start()
subject(401)
verify_state(1, 1)
check('return of observed missing UID and original name did not automatically reactivate the old account')
stop()
purge_check(True)
recover(uuid.uuid4(), 1)
verify_state(1, 1)
recover(owner, 0)
verify_state(0, 2, 1)
processes = start()
assert principal(token) == survivor
token = subject()['tokens']['accessToken']
assert principal(token) == (owner, workspace)
verify_state(0, 2, 1)
check('wrong recovery confirmation refused, explicit recovery restored the first workspace with one recovery audit')
assert api(initial_path) == initial_receipt
assert api(bookmarks) == [created]
api(bookmarks + '/removal/apply', old_review, 409)
assert api(bookmarks + '/removal/apply', removal())['removed'] == 1
assert not api(bookmarks)
assert api(bookmarks + '/restore', sealed) == dict(added=1, preserved=0)
assert api(bookmarks + '/restore', sealed) == dict(added=0, preserved=1)
assert api(bookmarks)[0]['url'] == marker['url']
final_path, final_receipt = remove_and_verify()
stop()
purge_check(False)
processes = start()
api(final_path, expected=404)
token = subject()['tokens']['accessToken']
assert api(initial_path) == initial_receipt and api(final_path) == final_receipt
assert not api(bookmarks)
check('bookmark receipts recovered after restart and isolated from surviving account, plan ' + final_receipt['planId'])
check('retention held during review, fresh approval required after recovery, encrypted bookmark restored once, final purge check passed')

# An inactive profile is a separate retained record even without a subscription.
profiles = 'proxy/profiles'
assert not api(profiles)
draft = api(profiles, dict(name='Draft', engineId='mihomo'), 201)
profile = profiles + '/' + draft['id']
review_profile = profile + '/removal/review'
apply_profile = profile + '/removal/apply'
api(profile, expected=405, method='DELETE')
before_edit = api(review_profile, method='POST')
changed = api(profile, dict(name='Changed', engineId='mihomo', expectedRevision=draft['revision']), method='PUT')
assert changed['revision'] == 2
api(apply_profile, dict(review=before_edit, confirmedProfileId=draft['id']), 409)
before_restart = api(review_profile, method='POST')
stop()
purge_check(True, 'proxy.profiles')
processes = start()
token = subject()['tokens']['accessToken']
api(apply_profile, dict(review=before_restart, confirmedProfileId=draft['id']), 409)
assert api(profiles) == [changed]
check('inactive proxy profile held purge, DELETE retired, stale edit and pre-restart approval refused')
plan = api(review_profile, method='POST')
assert (plan['profileId'], plan['name'], plan['revision']) == (draft['id'], 'Changed', 2)
profile_receipt = profiles + '/removal/receipts/' + plan['planId']
api(profile_receipt, expected=404)
api(apply_profile, dict(review=plan, confirmedProfileId=str(uuid.uuid4())), 409)
assert api(profiles) == [changed]
request = dict(review=plan, confirmedProfileId=draft['id'])
result = api(apply_profile, request)
assert set(result) == {'planId','profileId','revision','removedAt'}
assert result['profileId'] == draft['id'] and result['revision'] == 2 and result['planId'] == plan['planId']
api(apply_profile, request, 409)
api(profile, dict(name='Stale', engineId='mihomo', expectedRevision=2), 400, 'PUT')
assert not api(profiles) and api(profile_receipt) == result
stop()
purge_check(False)
processes = start()
token = subject()['tokens']['accessToken']
assert not api(profiles) and api(profile_receipt) == result
check('proxy profile receipt survived restart, wrong ID, replay and stale PUT refused, purge released, plan ' + plan['planId'])

if Path('/opt/nginx-clients').is_dir():
    import runpy
    identities = []
    receipts = []

    def verify_profile(stage):
        rows = api(profiles)
        with sqlite3.connect('file:' + str(data/'relaxkonos.db') + '?mode=ro', uri=True) as database:
            if stage == 'desktop':
                row, = rows
                assert row['name'] == 'Handoff' and row['revision'] == 1 and not row['isActive']
                identities.append(row['id'])
            else:
                assert not rows
                saved, = database.execute('SELECT plan_id,revision FROM proxy_profile_removal_receipts WHERE profile_id=?',
                                          (identities[0],))
                assert saved[1] == 1
                receipts.append(saved[0])
            stored = database.execute('SELECT count(*) FROM proxy_profiles WHERE profile_id=?', (identities[0],))
            assert stored.fetchone() == (int(stage == 'desktop'),)
        check('profile handoff confirmed in SQLite and observer API after ' + stage)

    runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](password, verify_profile, by_stage=True)
    assert len(receipts) == 2 and receipts[0] == receipts[1]
    stop()
    purge_check(False)
    processes = start()
    persisted = api(profiles + '/removal/receipts/' + receipts[0])
    assert persisted['profileId'] == identities[0] and persisted['revision'] == 1
    check('new controller verified Android profile receipt after restart, plan ' + receipts[0])
