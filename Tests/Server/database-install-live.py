"""Run the shipped system installer and uninstaller inside the private SQL boot."""
import re
import runpy


def database_install():
    global token
    assert database_fixture and Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    assert {i[1] for i in socket.if_nameindex()} == {'lo'}
    assert all(process.poll() is not None for process in processes)
    bundle = Path('/opt/system-bundle')
    program = Path('/opt/relaxkonos')
    installed = program/'current/server'
    state = Path('/var/lib/relaxkonos')
    record = state/'install-state.json'
    settings = Path('/etc/relaxkonos/server.env')
    assert not program.exists() and not record.exists() and not settings.exists()
    assert not control.exists() and not pg_control.exists()
    engine_pids = pids()
    # Withdraw only the initial fixture's PAM file and IPC configuration.
    pam = Path('/etc/pam.d/relaxkonos')
    assert pam.read_text() == 'auth required pam_unix.so\naccount required pam_unix.so\n'
    pam.unlink()
    config.unlink()
    if ipc.exists():
        assert ipc.is_socket()
        ipc.unlink()
    run('systemctl', 'start', 'systemd-user-sessions.service')
    bindings = {}
    original_settings = ''

    def command(action, *args):
        script = bundle/'deployment/bootstrap'/f'{action}-relaxkonos.sh'
        result = subprocess.run(['bash', script, '--non-interactive', *args], cwd=bundle,
                                text=True, capture_output=True, timeout=110, stdin=subprocess.DEVNULL)
        if result.returncode:
            # Never echo settings, command lines, SQL errors or generated login data.
            print('bootstrap failure', action, result.returncode,
                  re.findall(r'(?:deployment|uninstall)\.[a-z0-9_]+|[a-zA-Z.]+Exception\b|line [0-9]+', result.stderr)[-8:])
            raise RuntimeError(action)
        return result.stdout

    def login():
        global token
        token = None
        for _ in range(180):
            try:
                api('databases/mysql/instances', expected=401)
                break
            except OSError:
                time.sleep(.15)
        else:
            raise RuntimeError('system readiness')
        pid = run('systemctl', 'show', '-p', 'MainPID', '--value', 'relaxkonos-server')
        assert Path('/proc', pid, 'exe').samefile(installed/'RelaxKonOS.Server')
        assert Path('/proc', pid).owner() == 'relaxkonos-server'
        assert run('systemctl', 'is-active', 'relaxkonos-privileged-helper') == 'active'
        token = api('auth/login', dict(identifier='rktest', password=password, clientPlatform='linux',
                                      deviceName='system SQL test', clientVersion='1.0'))['tokens']['accessToken']
        return json.loads(base64.urlsafe_b64decode(token.split('.')[1] + '=='))

    def apply():
        # Re-submit the same ciphertext explicitly after reinstall, including after purge.
        # Replacing the fixture grants must not append duplicate service variables.
        assert original_settings and 'DatabaseObservation__Profiles__' not in original_settings
        with settings.open('w') as stream:
            stream.write(original_settings)
            print(f'\nSSL_CERT_FILE={ca}', file=stream)
            for field, value in bindings.items():
                assert not any(c in value for c in '\n\r"\\')
                print(f'{field}="{value}"', file=stream)
        run('systemctl', 'restart', 'relaxkonos-server')
        return login()

    def install():
        nonlocal original_settings
        command('install', '--mode', 'system', '--bundle', bundle, '--network', 'local', '--server-port', '15514',
                '--file-access', 'restricted', '--administrator-file-access', 'restricted',
                '--root-file-access', 'restricted', '--guardian-enabled', 'false', '--auto-start', 'true')
        original_settings = settings.read_text()
        entry = json.loads(record.read_bytes())
        assert entry['mode'] == 'linuxSystem' and entry['installed'] and pids() == engine_pids
        return (apply() if bindings else login()), entry['installationId']

    def remove(installation, retain=False):
        lines = command('uninstall', '--expected-installation-id', installation,
                        *([] if retain else ['--remove-data'])).splitlines()
        receipt, = [json.loads(line.removeprefix('uninstall-execution ')) for line in lines
                    if line.startswith('uninstall-execution ')]
        assert receipt['succeeded'] and not receipt['failed'] and not receipt['notExecuted']
        assert all(step['status'] == 'Completed' for step in receipt['completed'])
        assert receipt['completed'][-1]['targetId'] == ('platform.binaries' if retain else 'platform.data')
        assert state.exists() == retain and not program.exists() and pids() == engine_pids
        verify_data()
        check('system ' + ('retain ' if retain else 'purge ') + receipt['planId'] + ' kept native database PIDs and data')

    def read_catalogs():
        rows = profiles_for('postgresql')
        local, = [r for r in rows.values() if r['source'] == 'nativeService' and r['credentialRef']]
        my = profiles_for('mysql')
        for items in (rows, my):
            assert items['invalid-binding']['credentialState'] == 'keyUnavailable'
        catalog('mysql', my[native], 'sample')
        return catalog('postgresql', local, 'public.acceptance')

    def grant(owner):
        account = pwd.getpwnam('relaxkonos-server')
        seal_env = dict(PATH=env['PATH'], HOME=str(state/'server-home'))
        for i, (engine, identity, service) in enumerate([('postgresql', pgid, 'linux/postgresql/16/main'),
                                                        ('mysql', myid, 'linux/mysql/mysql.service')]):
            for j in range(2):
                profile = sealed_profile(engine, 'system' if not j else 'locked', identity,
                                         None if j else service, owner, installed, seal_env, account.pw_uid)
                if j:
                    profile['Name'] = 'invalid-binding'
                for k, v in profile.items():
                    if v is not None:
                        bindings[f'DatabaseObservation__Profiles__{i * 2 + j}__{k}'] = v
        current = apply()
        assert all(current[key] == owner[key] for key in ('sub', 'workspace_id'))
        return read_catalogs()

    def unbound():
        for engine in ('postgresql', 'mysql'):
            rows = api('databases/' + engine + '/instances')['items']
            assert len(rows) == 2 and all(row['credentialRef'] is None for row in rows)

    owner, original = install()
    unbound()
    old = grant(owner)
    check('shipped system installer, non-root service and Helper read both TLS SQL catalogs')
    if Path('/opt/nginx-clients').is_dir():
        def verify_desktop(stage):
            assert stage == 'desktop'
            verify_data()
            check('desktop read installed system SQL catalogs')
        runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](
            password, verify_desktop, by_stage=True, desktop_only=True)
    remove(original, retain=True)
    retained, same = install()
    assert original == same and all(retained[k] == owner[k] for k in ('sub', 'workspace_id'))
    api('databases/postgresql/objects', old, 409)
    old = read_catalogs()
    check('retained system identity and encrypted SQL profiles reopened both catalogs with fresh connections')
    previous = token
    remove(same)
    fresh, replacement = install()
    token, current = previous, token
    api('databases/mysql/instances', expected=401)
    token = current
    assert replacement != original and (fresh['sub'], fresh['workspace_id']) != (owner['sub'], owner['workspace_id'])
    unbound()
    api('databases/postgresql/objects', old, 409)
    grant(fresh)
    check('new system installation rejected old encrypted profiles and SQL connection before reauthorization')
    remove(replacement)


database_install()
