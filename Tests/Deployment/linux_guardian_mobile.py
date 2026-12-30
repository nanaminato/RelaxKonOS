"""Executed in the authenticated LinuxSystem fixture after the APK uses PAM."""
import base64
import hashlib
import secrets
import runpy
import stat

assert user == 'rktest' and Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
directory = Path('/opt/nginx-clients')
assert len(password) == 64


capsule = Path('/opt/mobile.backup')
expected = Path('/opt/mobile.digest')


def definition_digest(definition):
    return hashlib.sha256(json.dumps(definition, sort_keys=True).encode()).digest()


def verify_android(stage):
    global token
    assert stage == 'android'
    with open(directory/'exported', 'rb', opener=lambda p, f: os.open(p, f | os.O_NOFOLLOW)) as exported:
        info = os.fstat(exported.fileno())
        assert stat.S_ISREG(info.st_mode) and info.st_uid == directory.stat().st_uid and info.st_nlink == 1
        assert 0 < info.st_size <= 256 * 1024
        backup = exported.read(info.st_size)
    assert b'Mobile recovery' not in backup and b'/usr/bin/sleep' not in backup
    session = sign_in('Guardian verification')
    token = session['accessToken']
    try:
        route = 'guardian/workloads'
        row, = api(route)
        workload = row['id']
        endpoint = route + '/' + workload
        assert row['name'] == 'Mobile recovery' and not row['enabledOnBoot'] and row.get('processId') is None
        assert row['actualState'].lower() == row['desiredState'].lower() == 'stopped'
        original = api(endpoint)['definition']
        assert original['runAs'] == user and original['runAsIdentity'] and not original['enabledOnBoot']
        assert original['arguments'] == ['90'] and original['executablePath'] == '/usr/bin/sleep'
        assert original['workingDirectory'] == '/home/rktest'
        print('PASS fresh Linux PAM session read Android-restored definition, identity pinned, stopped and boot disabled')
        body = dict(data=base64.b64encode(backup).decode())
        api('guardian/restore', body, expected=409)
        assert api(endpoint, method='DELETE')['success']
        assert not api(route)
        assert api('guardian/restore', body)['workloadId'] == workload
        assert api(endpoint)['definition'] == original
        restored, = api(route)
        assert restored.get('processId') is None and not restored['enabledOnBoot']
        assert restored['actualState'].lower() == restored['desiredState'].lower() == 'stopped'
        assert api(endpoint, method='DELETE')['success'] and not api(route)
        for path, content in [(capsule, backup), (expected, definition_digest(original))]:
            with path.open('xb') as file:
                os.fchmod(file.fileno(), 0o600)
                file.write(content)
        print('PASS Linux refused overwrite and restored the Android re-export once, identical definition and no process')
    finally:
        api('auth/logout', dict(refreshToken=session['refreshToken']), expected=204)
        token = None


if sys.argv[3] == '--guardian-mobile':
    login = password
    if Path('/opt/test-guardian-tablet').is_file():
        assert management is not None
        connection = http.client.HTTPSConnection('127.0.0.1', 5000, context=management, timeout=10)
        try:
            connection.connect()
            login += '\n' + hashlib.sha256(connection.sock.getpeercert(binary_form=True)).hexdigest().upper()
        finally:
            connection.close()
    runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](
        login, verify_android, core_port=5000, by_stage=True, android_only=True)
else:
    session = sign_in('Guardian recovery verification')
    token = session['accessToken']
    try:
        route = 'guardian/workloads'
        body = dict(data=base64.b64encode(capsule.read_bytes()).decode())
        if sys.argv[3] == '--guardian-reinstall':
            assert not api(route)
            key = Path('/opt/mobile.key')
            preserved = key.read_bytes()
            try:
                key.write_bytes(secrets.token_bytes(32))
                api('guardian/restore', body, expected=409)
                assert not api(route)
            finally:
                key.write_bytes(preserved)
            restored_id = api('guardian/restore', body)['workloadId']
            print('PASS wrong key rejected in empty installation, external key restored the Android envelope')
        row, = api(route)
        endpoint = route + '/' + row['id']
        if sys.argv[3] == '--guardian-reinstall':
            assert restored_id == row['id']
        assert row['actualState'].lower() == row['desiredState'].lower() == 'stopped'
        assert not row['enabledOnBoot'] and row.get('processId') is None and row['restartCount'] == 0
        assert definition_digest(api(endpoint)['definition']) == expected.read_bytes()
        api('guardian/restore', body, expected=409)
        if sys.argv[3] == '--guardian-restart':
            assert api(endpoint, method='DELETE')['success'] and not api(route)
            print('PASS identical workload after Agent and Core restarts, no boot launch, replay refused, cleanup verified')
    finally:
        api('auth/logout', dict(refreshToken=session['refreshToken']), expected=204)
        token = None
