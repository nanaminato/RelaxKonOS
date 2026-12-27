"""Run only inside the private database-systemd-live boot, with two published database entries."""
import concurrent.futures
import datetime
import shutil


def exercise_database_packages():
    global processes
    assert database_fixture and Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    assert {i[1] for i in socket.if_nameindex()} == {'lo'}
    module = 'relaxkonos.database'
    source = 'private-database-acceptance'
    scratch = Path('/opt/offline-signing')
    scratch.mkdir(mode=0o700)
    signing_key = scratch/'sign.pem'
    entry = 'RelaxKonOS.ServerModule.DatabaseObservation'
    command = [server/'RelaxKonOS.Server', 'modules']
    commit = Path('/opt/source-commit').read_text().strip()
    assert len(commit) == 40 and int(commit, 16)
    stop()
    management = data/'module-management'
    assert management.is_dir()
    run('bash', '/opt/install-relaxkonos-module-host.sh', server/'module-host/RelaxKonOS.ServerModuleHost',
        management/'packages', 'rkserver')
    packages = []
    try:
        run('openssl', 'genpkey', '-algorithm', 'EC', '-pkeyopt', 'ec_paramgen_curve:P-256', '-out', signing_key)
        for i, version in enumerate(('1.0.0', '1.0.1', '1.0.2'), 1):
            fixture = version == '1.0.2'
            assembly = 'HostFixture.dll' if fixture else entry + '.dll'
            entry_type = 'HostFixture.FixtureUnhealthyDatabaseEntry' if fixture else entry + '.DatabaseModuleHostEntry'
            package = json.loads(run(*command, 'pack-package',
                '--publish-dir', Path('/opt', version), '--output-dir', scratch/version,
                '--module-id', module, '--version', version, '--release-id', 'test-db-' + version,
                '--publisher-id', 'acceptance', '--purpose', 'official', '--rid', 'linux-x64',
                '--entry-assembly', assembly, '--entry-type', entry_type,
                '--build-id', 'db-build-' + version, '--source-commit', commit,
                '--source-id', source, '--sequence', str(i), '--artifact-origin', 'https://modules.example/',
                '--private-key', signing_key, '--key-id', 'disposable', '--validity-seconds', '3600',
                '--runtime', 'module-host', '--host-api-min', '2.6.0', '--host-api-max', '3.0.0'))
            packages.append(package)
            shutil.copyfile(package['archivePath'], scratch/Path(package['archivePath']).name)
        assert (Path('/opt/1.0.0')/(entry+'.dll')).read_bytes() != (Path('/opt/1.0.1')/(entry+'.dll')).read_bytes()
        policy = dict(schemaVersion=1, sourceId=source, revision=1, enabled=True, publisherId='acceptance',
                      purpose='official', artifactOrigin='https://modules.example/', authorizedModuleIds=[module],
                      publicKeysSpki={'disposable': packages[0]['publicKeySpki']}, maximumValiditySeconds=3600,
                      developmentServiceId=None)
        now = datetime.datetime.now(datetime.timezone.utc).replace(microsecond=0)
        payload = dict(schemaVersion=1, sourceId=source, sequence=3, issuedAt=now.isoformat(),
                       expiresAt=(now+datetime.timedelta(minutes=55)).isoformat(),
                       releases=[p['release'] for p in packages], revokedReleaseIds=[], revokedDigests=[])
        (scratch/'policy.json').write_text(json.dumps(policy))
        (scratch/'payload.json').write_text(json.dumps(payload))
        run(*command, 'sign-catalog', '--payload', scratch/'payload.json', '--policy', scratch/'policy.json',
            '--private-key', signing_key, '--key-id', 'disposable', '--artifact-dir', scratch,
            '--output', scratch/'signed.json')
    finally:
        signing_key.unlink(missing_ok=True)
    # The persisted enablement set becomes authoritative in managed mode.
    for option in list(env):
        if option.startswith('Modules__'):
            del env[option]
    with (server/'appsettings.host.json').open('x') as settings:
        json.dump(dict(ModuleManagement=dict(Authority='managed'), ModuleHosts=dict(ProbeIntervalSeconds=1),
                       ModulePackages=dict(Sources={source:policy})), settings)
    identity = json.loads(run(*command, 'diagnose', '--content-root', server))
    run(*command, 'accept-catalog', '--content-root', server, '--source-id', source,
        '--catalog', scratch/'signed.json', '--service-id', identity['serviceId'],
        '--expected-revision', 'uninitialized', '--idempotency-key', 'database-acceptance')
    check('ephemeral test source signed three distinct ModuleHost releases, root accepted merged catalog')

    def receipt(op):
        return api('server/module-package-operations/' + op)

    def install(package):
        payload = Path(package['archivePath']).read_bytes()
        digest = hashlib.sha256(payload).hexdigest()
        assert digest == package['archiveSha256'].lower()
        client = http.client.HTTPConnection('127.0.0.1', 15514, timeout=30)
        try:
            client.request('POST', '/api/v1.0/server/module-packages/upload', payload,
                           {'Authorization':'Bearer ' + token, 'Content-Type':'application/octet-stream'})
            response = client.getresponse()
            assert response.status == 200, ('upload', response.status)
            upload = json.load(response)
        finally:
            client.close()
        route = 'server/module-packages/plans'
        manifest = package['release']['manifest']
        plan = api(route, dict(sourceId=source, releaseId=manifest['releaseId'], uploadId=upload['uploadId']))
        assert plan['runtime'] == 'module-host' and plan['moduleId'] == module and plan['version'] == manifest['version']
        endpoint = route + '/' + plan['planId'] + '/apply'
        result = api(endpoint, method='POST')
        op = result['operationId']
        assert api(endpoint, method='POST')['operationId'] == op
        actual = receipt(op)
        assert actual['artifactSha256'].lower() == digest and actual['version'] == manifest['version']
        check(f"package {actual['version']} {digest} operation {op} {actual['state']} {actual.get('problemCode')}")
        return op

    def healthy(version):
        for _ in range(80):
            hosts = api('server/module-hosts')['hosts']
            state = next((i for i in hosts if i['moduleId'] == module), {})
            if state.get('status') == 'running' and state['version'] == version:
                break
            time.sleep(.25)
        else:
            raise AssertionError(('module host', state.get('status'), state.get('problemCode')))
        health = next(i for i in api('server/module-health')['modules'] if i['moduleId'] == module)
        assert health['status'] == 'healthy' and health['version'] == version, (health['status'], health.get('problemCode'))
        fact = next(i for i in api('server/modules') if i['id'] == module)
        assert fact['effectiveEnabled'] and fact['effectiveVersion'] == fact['installedVersion'] == version
        assert fact['artifactDigest'].lower() == next(p['archiveSha256'].lower() for p in packages
                                                      if p['release']['manifest']['version'] == version)
        mysql_query()
        catalog('mysql', profiles_for('mysql')[native], 'sample')
        return catalog('postgresql', profiles_for('postgresql')['pinned'], 'public.acceptance')

    def manage(action):
        facts = api('server/modules')
        target = next(i for i in facts if i['id'] == module)
        desired = [i['id'] for i in facts if i['desiredEnabled']]
        plan = api('server/module-plans', dict(serviceId=target['serviceId'], action=action, moduleIds=[module],
                   enabledModuleIds=desired, expectedRevision=target['desiredRevision'], idempotencyKey=uuid.uuid4().hex))
        assert not plan['blockedBy'] and not plan['restartRequired'], (action, plan['blockedBy'])
        applied = api('server/module-plans/' + plan['planId'] + '/apply', method='POST')
        until = time.monotonic() + 45
        while True:
            saved = api('server/module-operations/' + applied['operationId'])
            assert saved['planId'] == plan['planId']
            if saved['state'] not in ('Prepared', 'Applying', 'Verifying') or time.monotonic() >= until:
                break
            time.sleep(.2)
        assert saved['state'] == 'Succeeded', (action, saved['state'], saved.get('problemCode'))
        check(f"database management {action} {saved['operationId']} {saved['state']}")

    processes = start()

    def change_while_observing(package):
        with concurrent.futures.ThreadPoolExecutor(1) as pool:
            pending = pool.submit(install, package)
            probes = 0
            while not pending.done():
                assert api('proxy/subscriptions') == []
                assert api('browser/bookmarks') is not None
                probes += 1
                time.sleep(.1)
            result = pending.result()
        assert probes > 0
        check(f"concurrent Core and proxy checks {probes}")
        return result

    original = install(packages[0])
    assert receipt(original)['state'] == 'AwaitingRestart'
    catalog('postgresql', profiles_for('postgresql')['pinned'], 'public.acceptance')
    stop()
    processes = start()
    first = healthy('1.0.0')
    assert receipt(original)['state'] == 'Succeeded', receipt(original)['state']
    check('signed database 1.0.0 accepted on restart, healthy ModuleHost and both real SQL catalogs')
    pids_before = pids()
    core, daemon = processes
    assert api('browser/bookmarks') is not None
    manage('Stop')
    api('databases/postgresql/instances', expected=503)
    api('databases/mysql', expected=503)
    assert api('browser/bookmarks') is not None
    manage('Restart')
    api('databases/postgresql/objects', first, 409)
    current = healthy('1.0.0')
    check('module stop withheld native and broker routes, restart invalidated prior SQL scope')
    update = change_while_observing(packages[1])
    assert receipt(update)['state'] == 'Succeeded'
    api('databases/postgresql/objects', current, 409)
    updated = healthy('1.0.1')
    assert core.poll() is None and daemon.poll() is None and pids() == pids_before
    assert api('browser/bookmarks') is not None
    verify_data()
    check('online signed database 1.0.1 serving both engines; Core, Helper, proxy and SQL processes retained')
    failed = receipt(change_while_observing(packages[2]))
    assert failed['state'] == 'Failed' and failed['problemCode'] == 'module-host-update-rolled-back'
    api('databases/postgresql/objects', updated, 409)
    recovered = healthy('1.0.1')
    assert core.poll() is None and daemon.poll() is None and pids() == pids_before
    assert api('proxy/subscriptions') == []
    verify_data()
    check('unhealthy signed 1.0.2 rolled back to 1.0.1; recovered broker and both SQL catalogs verified')

    # Re-read the selected release and operation history after host shutdown, independent of process memory.
    stop()
    processes = start()
    restored = healthy('1.0.1')
    api('databases/postgresql/objects', recovered, 409)
    assert receipt(original)['state'] == receipt(update)['state'] == 'Succeeded'
    assert receipt(failed['operationId']) == failed
    check('Core restart preserved the recovered selection and all three package receipts')

    active, = [i for i in api('server/module-packages/installed')['items'] if i['moduleId'] == module]
    assert active['version'] == '1.0.1' and active['active']
    target = dict(artifactSha256=active['artifactSha256'], manifestSha256=active['manifestSha256'])
    route = 'server/module-trust/' + module
    denied = api(route, dict(target, trusted=False))
    assert denied['trusted'] is False
    api('databases/postgresql/instances', expected=503)
    api('databases/postgresql/objects', restored, 503)
    api('databases/mysql', expected=503)
    assert api('proxy/subscriptions') == []
    granted = api(route, dict(target, trusted=True))
    assert granted['trusted'] and granted['revision'] != denied['revision']
    api('databases/postgresql/objects', restored, 503)
    manage('Restart')
    api('databases/postgresql/objects', restored, 409)
    healthy('1.0.1')
    assert pids() == pids_before
    check('trust revocation closed broker and SQL admission; re-grant required a fresh generation and connection')


exercise_database_packages()
