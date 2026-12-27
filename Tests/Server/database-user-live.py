"""Linux User Mode release, inside the disposable database acceptance system."""
import runpy


def database_user():
    global token
    assert database_fixture and Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    assert {i[1] for i in socket.if_nameindex()} == {'lo'}
    assert all(process.poll() is not None for process in processes)
    # The fixture boots only rkverify.service. Reach normal login readiness
    # before testing the release's unmodified PAM login stack.
    run('systemctl', 'start', 'systemd-user-sessions.service')
    check('systemd user sessions ready for the login PAM stack')
    assert not any(Path(p).exists() for p in ('/etc/nologin', '/run/nologin'))
    user = pwd.getpwnam('rktest')
    assert user.pw_uid == user.pw_gid == 1100 and os.getgrouplist('rktest', 1100) == [1100]
    home = Path(user.pw_dir)
    assert home == Path('/home/rktest')
    home.mkdir(mode=0o700)
    os.chown(home, 1100, 1100)
    bundle = Path('/opt/user-bundle')
    launcher = bundle/'deployment/user/relaxkon'
    installed = home/'data/relaxkonos/server/current/server'
    state = home/'state/relaxkonos'
    user_env = dict(PATH=env['PATH'], HOME=str(home), USER='rktest', LOGNAME='rktest',
                    XDG_CONFIG_HOME=str(home/'config'), XDG_DATA_HOME=str(home/'data'),
                    XDG_CACHE_HOME=str(home/'cache'), XDG_STATE_HOME=str(home/'state'),
                    SSL_CERT_FILE=str(ca), RELAXKONOS_PORT='15514')
    engine_pids = pids()

    def command(*args):
        result = subprocess.run([launcher, *args], user=1100, group=1100, extra_groups=[], cwd=home,
                                env=user_env, text=True, capture_output=True, timeout=80, stdin=subprocess.DEVNULL)
        if result.returncode:
            import re
            logfile = state/'logs/server.log'
            if logfile.exists():
                text = logfile.read_text(errors='replace')
                print('personal exceptions', re.findall(r'[A-Za-z.]+Exception\b', text)[-6:])
            print('launcher codes', re.findall(r'(?:deployment|uninstall)\.[a-z0-9_]+', result.stderr)[-5:])
            raise RuntimeError(('personal launcher', args[0], result.returncode))
        return result.stdout

    def login():
        global token
        token = None
        pid = int((state/'run/server.pid').read_text())
        assert Path('/proc', str(pid), 'exe').samefile(installed/'RelaxKonOS.Server')
        assert Path('/proc', str(pid)).owner() == 'rktest'
        for _ in range(150):
            try:
                api('databases/mysql/instances', expected=401)
                break
            except OSError:
                time.sleep(.15)
        else:
            raise RuntimeError('User Mode readiness')
        token = api('auth/login', dict(identifier='rktest', password=password, clientPlatform='linux',
                                      deviceName='personal SQL test', clientVersion='1.0'))['tokens']['accessToken']
        api('webservers/native', expected=403)
        return json.loads(base64.urlsafe_b64decode(token.split('.')[1] + '=='))

    def install():
        command('install', '--bundle', bundle, '--port', '15514', '--guardian-enabled', 'false')
        owner = login()
        record = json.loads((state/'install-state.json').read_text())
        return owner, record['installationId']

    def uninstall(retain=False):
        flags = ['--retain-data'] if retain else ['--delete-data', '--confirm-delete-data']
        lines = command('uninstall', *flags).splitlines()
        result, = [json.loads(line.removeprefix('uninstall-execution ')) for line in lines
                   if line.startswith('uninstall-execution ')]
        assert result['succeeded'] and not result['failed'] and not result['notExecuted']
        assert result['completed'][-1]['targetId'] == ('platform.binaries' if retain else 'platform.data')
        assert state.exists() == retain and not installed.exists() and pids() == engine_pids
        verify_data()
        check('personal ' + flags[0] + ' ' + result['planId'] + ' kept native database PIDs and data')

    def grant(owner):
        command('stop')
        for i, (engine, identity, service) in enumerate([('postgresql', pgid, 'linux/postgresql/16/main'),
                                                        ('mysql', myid, 'linux/mysql/mysql.service')]):
            for j in range(2):
                profile = sealed_profile(engine, 'personal' if not j else 'locked', identity,
                                         None if j else service, owner, installed, user_env, 1100)
                if j:
                    profile['Name'] = 'invalid-binding'
                for k, v in profile.items():
                    if v is not None:
                        user_env[f'DatabaseObservation__Profiles__{i * 2 + j}__{k}'] = v
        command('start')
        current = login()
        assert all(current[key] == owner[key] for key in ('sub', 'workspace_id'))
        return read_catalogs()

    def read_catalogs():
        rows = profiles_for('postgresql')
        local, = [r for r in rows.values() if r['source'] == 'nativeService' and r['credentialRef']]
        my = profiles_for('mysql')
        for items in (rows, my):
            assert items['invalid-binding']['credentialState'] == 'keyUnavailable'
        catalog('mysql', my[native], 'sample')
        return catalog('postgresql', local, 'public.acceptance')

    owner, original = install()
    for engine in ('postgresql', 'mysql'):
        rows = api('databases/' + engine + '/instances')['items']
        assert len(rows) == 2 and all(row['credentialRef'] is None for row in rows)
    old = grant(owner)
    check('ordinary Linux user with no Helper: sealed profiles and both TLS SQL catalogs')
    if Path('/opt/nginx-clients').is_dir():
        def verify_desktop(stage):
            assert stage == 'desktop'
            verify_data()
            check('desktop read personal SQL catalogs without the system Helper')
        runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](
            password, verify_desktop, by_stage=True, desktop_only=True)
    uninstall(retain=True)
    retained, same = install()
    assert original == same and all(retained[k] == owner[k] for k in ('sub', 'workspace_id'))
    api('databases/postgresql/objects', old, 409)
    old = read_catalogs()
    check('retained user and encrypted SQL profiles reopened both catalogs with fresh connections')
    prior_token = token
    uninstall()
    fresh, replacement = install()
    token, current = prior_token, token
    api('databases/mysql/instances', expected=401)
    token = current
    assert replacement != original
    assert (fresh['sub'], fresh['workspace_id']) != (owner['sub'], owner['workspace_id'])
    for engine in ('postgresql', 'mysql'):
        rows = api('databases/' + engine + '/instances')['items']
        assert len(rows) == 2 and all(row['credentialRef'] is None for row in rows)
    api('databases/postgresql/objects', old, 409)
    grant(fresh)
    check('new personal installation rejected old encrypted profile scope and SQL connection before reauthorization')
    uninstall()


database_user()
