"""Executed only by run-squid-systemd-linux.sh identity in a disposable private boot."""
import sqlite3

assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {i[1] for i in socket.if_nameindex()} == {'lo'}
assert os.geteuid() == 0 and not database_fixture
database = data/'identity.db'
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


survivor = principal(token)
stop()
account(1102)
processes = start()
original = subject()['tokens']
owner, workspace = principal(original['accessToken'])
verify_state(0, 0)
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
account(1103)
recover(owner, 1)
processes = start()
replacement = principal(subject()['tokens']['accessToken'])
assert replacement[0] != owner and replacement[1] != workspace
verify_state(1, 1)
check('same Linux name with new UID received a distinct workspace and could not recover the old identity')
stop()
account(1102)
processes = start()
subject(401)
verify_state(1, 1)
check('return of observed missing UID and original name did not automatically reactivate the old account')
stop()
recover(uuid.uuid4(), 1)
verify_state(1, 1)
recover(owner, 0)
verify_state(0, 2, 1)
processes = start()
assert principal(token) == survivor
assert principal(subject()['tokens']['accessToken']) == (owner, workspace)
verify_state(0, 2, 1)
check('wrong recovery confirmation refused, explicit recovery restored the first workspace with one recovery audit')
