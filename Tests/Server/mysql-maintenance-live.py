"""Run only in the disposable Noble boot provided by run-database-systemd-linux.sh.
Real Helper, APT, systemd services and PAM logins. No application ledger is seeded.
"""
import fcntl
import hashlib
import http.server
import shutil
import threading

assert database_fixture and 'VERSION_ID="24.04"' in Path('/etc/os-release').read_text()
assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {i[1] for i in socket.if_nameindex()} == {'lo'}
control = Path('/var/lib/relaxkonos/mysql-control')
assert not control.exists() and not Path('/usr/sbin/mysqld').exists()
state_path = control / 'state.json'
engine = 'databases/mysql'
receipts = []


def run(*args):
    return subprocess.check_output(args, text=True, timeout=45).strip()


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def submit(service, body, *, kind='Configure', expect_error=None, status=202, interrupted=False):
    if status != 403:
        capability = dict(MySql='NativeServiceAction', MySqlAccounts='DatabaseAccountsManage',
                          MySqlMaintenance='DatabaseMaintenance')[service]
        assert api('privileged/elevation', dict(capability=capability, target=service.lower()))['elevated']
    path = '/api/v1.0/installations/' + service + '/' + kind
    client = http.client.HTTPConnection('127.0.0.1', 15514, timeout=30)
    try:
        client.request('POST', path, json.dumps(body), {'Content-Type': 'application/json',
                       'Authorization': 'Bearer ' + token, 'Idempotency-Key': str(uuid.uuid4())})
        response = client.getresponse()
        assert response.status == status, (service, body.get('action', kind), response.status, status)
        if status != 202:
            return
        result = json.load(response)
    finally:
        client.close()
    operation = 'installations/' + result['operationId']
    deadline = time.monotonic() + 120
    while result['state'].lower() in ('queued', 'running'):
        assert time.monotonic() < deadline, (operation, result['stage'])
        time.sleep(.3)
        result = api(operation)
    if interrupted:
        assert result['state'].lower() == 'interrupted' and result['problemCode'] == 'database.recovery_required', (
            operation, result['state'], result.get('problemCode'))
    elif expect_error:
        assert result['state'].lower() == 'failed' and result['problemCode'] == expect_error, (operation, result.get('problemCode'))
    else:
        assert result['state'].lower() == 'succeeded', (operation, body.get('action', kind), result['state'], result.get('problemCode'))
        receipts.append(operation)
    return operation


def request(action, **extra):
    return dict(confirmed=True, action=action, revision=api(engine)['revision'], **extra)


# APT runs without an uplink. Serve only the distribution's signed InRelease and
# the corresponding uncompressed Packages from the base, never create a signing key
# or turn off the Helper's signature, freshness or package digest verification.
def ubuntu_indexes():
    files = {}
    lists = Path('/var/lib/apt/lists')
    for suite in ['noble', 'noble-updates', 'noble-security']:
        prefix = f'archive.ubuntu.com_ubuntu_dists_{suite}_'
        origin = f'http://archive.ubuntu.com/ubuntu/dists/{suite}/'
        release = lists / (prefix + 'InRelease')
        files[origin + 'InRelease'] = release
        for component in ['main', 'universe']:
            source, = lists.glob(prefix + component + '_binary-amd64_Packages*')
            packages = Path('/opt') / (suite + '-' + component + '-Packages')
            with packages.open('xb') as output:
                subprocess.run(['/usr/lib/apt/apt-helper', 'cat-file', source], check=True, stdout=output, timeout=30)
            relative = component + '/binary-amd64/Packages'
            sha = digest(packages)
            assert any(line.split() == [sha, str(packages.stat().st_size), relative]
                       for line in release.read_text().splitlines())
            files[origin + relative] = packages
            files[origin + component + '/binary-amd64/by-hash/SHA256/' + sha] = packages
    return files


class OfflineIndex(http.server.BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_GET(self):
        source = indexes.get(self.path)
        if source is None:
            self.send_error(404)
            return
        with source.open('rb') as stream:
            self.send_response(200)
            self.send_header('Content-Length', str(source.stat().st_size))
            self.end_headers()
            shutil.copyfileobj(stream, self.wfile)
        served.add(source)


run('systemctl', 'start', 'dbus.socket')
assert not api(engine)['installed'] and not control.exists()
indexes, served = ubuntu_indexes(), set()
control.mkdir(mode=0o700, parents=True)
for file in Path('/opt/archives').glob('*.deb'):
    shutil.copyfile(file, control / file.name)
assert len(list(control.iterdir())) == 3 and not state_path.exists()
apt_config = Path('/etc/apt/apt.conf.d/99-rk-acceptance')
assert not apt_config.exists()
with http.server.ThreadingHTTPServer(('127.0.0.1', 0), OfflineIndex) as mirror:
    apt_config.write_text(f'Acquire::http::Proxy::archive.ubuntu.com "http://127.0.0.1:{mirror.server_port}/";\n'
                          'Acquire::Languages "none";\nAcquire::CompressionTypes::Order:: "uncompressed";\n')
    threading.Thread(target=mirror.serve_forever, daemon=True).start()
    try:
        operation = submit('MySql', request('Install', installVersion='8.4.13'), kind='Install')
        assert len(served) == 9, len(served)
    finally:
        mirror.shutdown()
        apt_config.unlink()
assert api(engine)['installed'] and not api(engine).get('instanceId')
check('official 8.4.13 package set installed via Core and Helper using nine signed repository inputs, ' + operation)


def interrupt_helper(action, phase, **fields):
    global processes
    daemon = processes[1]
    assert daemon.args[0] == helper and daemon.poll() is None

    def kill_at_phase():
        deadline = time.monotonic() + 20
        while time.monotonic() < deadline:
            intent = json.loads(state_path.read_bytes()).get('Pending')
            if intent and intent['Phase'] == phase and intent['Request']['Action'] == action:
                daemon.kill()
                return
            time.sleep(.002)

    watcher = threading.Thread(target=kill_at_phase, daemon=True)
    body = request(action, **fields)
    watcher.start()
    interrupted = submit('MySql', body, interrupted=True)
    watcher.join(timeout=3)
    assert not watcher.is_alive() and daemon.wait(timeout=5) == -9
    original = interrupted.split('/')[-1]
    durable = json.loads(state_path.read_bytes())
    assert durable['Pending']['Id'] == original and durable['Pending']['Phase'] == phase
    assert original not in durable['Receipts']
    stop()
    processes = start()
    state = api(engine)
    assert state['pendingOperationId'] == original
    check('killed Helper during ' + action + ' at ' + phase + ', recovered pending operation ' + original)
    command = dict(confirmed=True, recoverOperationId=original)
    if action == 'Initialize':
        assert state['problemCode'] == 'database.mysql_initialize_uncertain'
        before = state_path.read_bytes()
        submit('MySql', command, kind='Repair', interrupted=True)
        assert state_path.read_bytes() == before and not api(engine).get('instanceId')
        assert not list(Path('/etc/systemd/system').glob('relaxkonos-mysql-*.service'))
        stop()
        check('systemd database initialization uncertain')
        raise SystemExit(0)
    assert durable['Pending']['Request']['InstanceId'] == durable['Pending']['Instance'] == fields['instanceId']
    result = submit('MySql', command, kind='Repair')
    after = json.loads(state_path.read_bytes())
    assert after['Receipts'][original]['InstanceId'] == fields['instanceId'] and not after.get('Pending')
    check('interrupted Start reconciled for the reviewed instance, ' + result)
    return result


def interrupted_initialize(mode):
    global processes, token
    # Simulate an inaccessible ancestor without changing the target data directory.
    # The denied variant instead relies on the test host's existing restrictions.
    ancestor = control.parent
    permissions = ancestor.stat().st_mode & 0o777
    if mode == 'recover':
        ancestor.chmod(0o700)
    try:
        failed = submit('MySql', request('Initialize'), interrupted=True)
    finally:
        if mode == 'recover':
            ancestor.chmod(permissions)
    original = failed.split('/')[-1]
    command = dict(confirmed=True, recoverOperationId=original)
    before = state_path.read_bytes()
    pending = json.loads(before)['Pending']
    assert pending['Id'] == original and pending['Phase'] == 'InitializeRetryable', pending['Phase']
    target = uuid.UUID(pending['Instance'])
    directory = Path('/var/lib/relaxkonos/mysql') / target.hex / 'data'
    assert directory.is_dir() and not any(directory.iterdir())
    identity = directory.stat()
    assert api(engine)['problemCode'] == 'database.mysql_initialize_retry'
    check('failed native initialization, empty directory, original ' + original + ', instance ' + target.hex)
    stop()
    processes = start()
    restarted = api(engine)
    assert restarted['pendingOperationId'] == original and not restarted.get('instanceId')
    assert restarted['problemCode'] == 'database.mysql_initialize_retry'
    check('Core and Helper restart retained original uncommitted initialization')
    previous, token = token, None
    successor = api('auth/login', dict(identifier='rktest', password=password, clientPlatform='linux',
                                       deviceName='Initialization successor', clientVersion='1.0'))['tokens']['accessToken']
    token = previous
    submit('MySql', command, kind='Repair', status=403)
    assert state_path.read_bytes() == before and api(engine)['pendingOperationId'] == original
    token = successor
    check('former controller retained pending visibility, repair HTTP 403, ledger unchanged')

    def refused():
        unchanged = state_path.read_bytes()
        submit('MySql', command, kind='Repair', interrupted=True)
        assert state_path.read_bytes() == unchanged

    submit('MySql', dict(confirmed=True, recoverOperationId=str(uuid.uuid4())), kind='Repair', interrupted=True)
    assert state_path.read_bytes() == before
    check('unrelated recovery identifier could not take over the pending operation')
    # Test the crash boundary independently of the observed nonzero exit.
    try:
        uncertain = json.loads(before)
        uncertain['Pending'].update(Phase='InitializeDispatched', EmptyDirectoryProof=None)
        state_path.write_text(json.dumps(uncertain))
        assert api(engine)['problemCode'] == 'database.mysql_initialize_uncertain'
        refused()
        assert not any(directory.iterdir())
        for change in [dict(Revision=restarted['revision'] + 1), dict(Phase='Unknown')]:
            altered = json.loads(before)
            if 'Revision' in change:
                altered['Pending']['Request'].update(change)
            else:
                altered['Pending'].update(change)
            state_path.write_text(json.dumps(altered))
            api(engine, expected=503)
    finally:
        state_path.write_bytes(before)
    check('indeterminate dispatch not replayed, unknown phase and mismatched revision HTTP 503')
    witness = directory / 'partial'
    witness.write_bytes(b'incomplete')
    try:
        refused()
        assert witness.read_bytes() == b'incomplete'
    finally:
        witness.unlink()
    saved = directory.with_name('original')
    directory.rename(saved)
    try:
        directory.mkdir(mode=0o700)
        os.chown(directory, identity.st_uid, identity.st_gid)
        assert directory.stat().st_ino != identity.st_ino
        refused()
        assert not any(directory.iterdir())
        directory.rmdir()
        directory.symlink_to(saved)
        refused()
        assert directory.is_symlink() and not any(saved.iterdir())
        directory.unlink()
    finally:
        if not directory.exists() and not directory.is_symlink():
            saved.rename(directory)
    assert state_path.read_bytes() == before
    check('partial contents, same-owner empty replacement and symlink refused with unchanged pending intent')
    if mode == 'denied':
        refused()
        assert api(engine)['pendingOperationId'] == original and not any(directory.iterdir())
        check('host restriction remains, repair did not commit, no instance published')
        stop()
        check('systemd database initialization refusal')
        raise SystemExit(0)
    repair = submit('MySql', command, kind='Repair')
    committed = json.loads(state_path.read_bytes())
    assert not committed.get('Pending') and committed['Instance'] == str(target)
    assert committed['Revision'] == restarted['revision'] + 1 and directory.stat().st_ino == identity.st_ino
    assert committed['Receipts'][original]['Action'] == 'Initialize'
    assert committed['Receipts'][repair.split('/')[-1]]['RecoverOperationId'] == original
    # A second explicit reconciliation must read the receipt and leave the database running.
    service = 'relaxkonos-mysql-' + target.hex + '.service'
    main_pid = run('systemctl', 'show', '-p', 'MainPID', '--value', service)
    assert int(main_pid) > 1
    submit('MySql', command, kind='Repair')
    assert api(engine)['revision'] == committed['Revision']
    assert run('systemctl', 'show', '-p', 'MainPID', '--value', service) == main_pid
    check('same instance and directory, original and repair receipts committed once, repeat reconciliation kept PID')
    return repair


mode_file = Path('/opt/mysql-initialization-test')
init_mode = mode_file.read_text().strip() if mode_file.exists() else ''
if init_mode == 'interrupt':
    interrupt_helper('Initialize', 'InitializeDispatched')
operation = interrupted_initialize(init_mode) if init_mode else submit('MySql', request('Initialize'))
initial = api(engine)
assert initial['verified'] and initial['running'] and initial['version'] == '8.4.13'
instance = uuid.UUID(initial['instanceId'])
unit = 'relaxkonos-mysql-' + instance.hex + '.service'
unit_file = Path('/etc/systemd/system') / unit
socket_file = '/run/relaxkonos-mysql-' + instance.hex + '/mysql.sock'
check('product initialized instance ' + instance.hex + ', ' + operation)


exec(Path('/opt/database-control-live.py').read_text())
recover_control('mysql', instance, state_path, unit)
assert api(engine)['verified']


def observe(evidence='verified', *, controller=True, state='running'):
    before = digest(state_path) if state_path.exists() else None
    result = api(engine + '/instances')
    assert before == (digest(state_path) if state_path.exists() else None)
    row, = result['items']
    assert row['displayName'] == 'MySQL (' + unit + ')'
    assert row['serviceState'] == state, row['serviceState']
    assert row['maintenanceEvidence'] == evidence, row['maintenanceEvidence']
    eligible = evidence == 'verified'
    assert row.get('version') == ('8.4.13' if eligible else None), row.get('version')
    assert row['maintenance']['availability'] == ('requiresConfirmation' if eligible and controller else 'denied')
    return result


def pid():
    value = int(run('systemctl', 'show', '-p', 'MainPID', '--value', unit))
    assert value > 1
    return value


def sql(statement):
    return run('mysql', '--no-defaults', '--no-login-paths', '--protocol=SOCKET', '--socket=' + socket_file,
               '--user=root', '--batch', '--skip-column-names', '-e', statement)


def maintain(action, **fields):
    return request('Maintain', maintenance=dict(instanceId=str(instance), action=action, version='8.4.13', **fields))


observe()
stale = request('Stop', instanceId=str(instance))
submit('MySql', request('Verify', instanceId=str(instance)))
before_pid, before_hash = pid(), digest(state_path)
submit('MySql', request('Stop'), status=400)
for body in [stale, request('Stop', instanceId=str(uuid.uuid4()))]:
    submit('MySql', body, expect_error='database.plan_changed')
assert pid() == before_pid and digest(state_path) == before_hash and not api(engine).get('pendingOperationId')
check('missing instance HTTP 400, stale revision and wrong instance plan_changed, no pending intent or PID change')
submit('MySqlAccounts', request('CreateDatabase', account=dict(instanceId=str(instance), database='rkcheck')))
sql('CREATE TABLE rkcheck.witness(id INT) ENGINE=InnoDB; INSERT INTO rkcheck.witness VALUES(84)')
read_value = 'SELECT id FROM rkcheck.witness'
assert sql(read_value) == '84'
reference, account_password = uuid.uuid4(), secrets.token_hex(24)
assert api('privileged/elevation', dict(capability='DatabaseAccountsManage', target='mysqlaccounts'))['elevated']
staged = api(engine + '/credentials', dict(reference=str(reference), instanceId=str(instance), password=account_password))
assert uuid.UUID(staged['reference']) == reference
sealed = data / 'database-secrets' / (reference.hex + '.json')
sealed_digest = digest(sealed)
assert account_password.encode() not in sealed.read_bytes()
account = dict(instanceId=str(instance), database='rkcheck', user='reader', host='localhost',
               grant='ReadOnly', credentialReference=str(reference))
submit('MySqlAccounts', request('CreateAccount', account=account))


def read_as_reader():
    options = Path('/run/rk-reader.cnf')
    with options.open('x') as stream:
        os.fchmod(stream.fileno(), 0o600)
        stream.write('[client]\npassword=' + account_password + '\n')
    try:
        return run('mysql', '--defaults-file=' + str(options), '--no-login-paths', '--protocol=SOCKET',
                   '--socket=' + socket_file, '--user=reader', '--batch', '--skip-column-names', '-e', read_value)
    finally:
        options.unlink()


assert read_as_reader() == '84'
check('staged credential absent in plaintext from sealed file, managed reader verified row 84')
previous, token = token, None
successor = api('auth/login', dict(identifier='rktest', password=password, clientPlatform='linux',
                                   deviceName='MySQL successor', clientVersion='1.0'))['tokens']['accessToken']
token = previous
observe(controller=False)
assert api(receipts[0])['state'].lower() == 'succeeded'
submit('MySql', request('Stop', instanceId=str(instance)), status=403)
submit('MySqlMaintenance', maintain('Backup'), status=403)
api(engine + '/credentials', {}, 403)
assert pid() == before_pid
token = successor
observe()
check('old controller kept read access, stop, backup and credential staging HTTP 403, successor eligible')
for action in ['Stop', 'Start']:
    operation = submit('MySql', request(action, instanceId=str(instance)))
    observe(state='stopped' if action == 'Stop' else 'running')
    check('successor ' + action + ' confirmed on instance ' + instance.hex + ', ' + operation)
assert sql(read_value) == '84'
if init_mode == 'recover':
    submit('MySql', request('Stop', instanceId=str(instance)))
    interrupt_helper('Start', 'Prepared', instanceId=str(instance))
    observe()
    assert sql(read_value) == '84'
external = Path('/var/lib/mysql')
external.mkdir()
try:
    submit('MySqlMaintenance', maintain('Backup'), expect_error='database.external_installation')
    assert not api(engine).get('pendingOperationId')
finally:
    external.rmdir()
check('external default data directory blocked managed backup before intent')
operation = submit('MySqlMaintenance', maintain('Backup'))
backup, = api(engine)['backups']
sql('UPDATE rkcheck.witness SET id=99')
assert read_as_reader() == '99'
restore = submit('MySqlMaintenance', maintain('Restore', backupId=backup['id']))
assert read_as_reader() == '84'
check('cold backup and restore row 84 -> 99 -> 84, ' + operation + ', ' + restore)
before_pid = pid()
stop()
processes = start()
for receipt in receipts:
    assert api(receipt)['state'].lower() == 'succeeded'
observe()
assert pid() == before_pid and sql(read_value) == '84' and api(engine)['backups'] == [backup]
check('Core and Helper restart, same database PID, row, receipts and backup recovered')
original = unit_file.read_bytes()
try:
    unit_file.write_bytes(original + b'\n# unexpected change\n')
    observe('drifted')
finally:
    unit_file.write_bytes(original)
observe()
with (control / 'lock').open('rb') as gate:
    fcntl.flock(gate, fcntl.LOCK_EX | fcntl.LOCK_NB)
    assert observe('none')['summary']['outcome'] == 'partial'
saved = state_path.with_suffix('.saved')
state_path.rename(saved)
try:
    observe('none')
finally:
    saved.rename(state_path)
original_ledger = state_path.read_bytes()
try:
    altered = json.loads(original_ledger)
    assert not altered.get('Pending')
    intent = dict(Confirmed=True, Action='Stop', Revision=altered['Revision'], InstanceId=str(instance))
    altered['Pending'] = dict(Id=str(uuid.uuid4()), Request=intent, Instance=str(uuid.uuid4()), Phase='Prepared')
    state_path.write_text(json.dumps(altered))
    api(engine, expected=503)
    assert observe('none')['summary']['outcome'] == 'partial'
    altered['Pending'].update(Instance=str(instance), Phase='InitializeDispatched')
    state_path.write_text(json.dumps(altered))
    api(engine, expected=503)
    altered['Pending'].update(Phase='Prepared')
    intent['Revision'] -= 1
    state_path.write_text(json.dumps(altered))
    api(engine, expected=503)
finally:
    state_path.write_bytes(original_ledger)
observe()
check('inconsistent target, phase or revision returned HTTP 503, native row retained without authority, exact ledger recovered')
assert pid() == before_pid and sql(read_value) == '84'
check('unit drift, busy lock and missing ledger denied maintenance without hiding or adopting native MySQL')
data_dir = Path('/var/lib/relaxkonos/mysql') / instance.hex / 'data'
backup_dir = control / 'backups' / instance.hex


def packages_removed():
    for suffix in ('server-core', 'client-core', 'client-plugins'):
        query = subprocess.run(['dpkg-query', '-W', '-f=${db:Status-Status}', 'mysql-community-' + suffix],
                               text=True, capture_output=True, timeout=10)
        assert (query.returncode == 1 and 'no packages found' in query.stderr.lower()
                or query.returncode == 0 and query.stdout in ('config-files', 'not-installed')), suffix
    assert not Path('/usr/sbin/mysqld').exists() and not Path('/usr/bin/mysql').exists()


retained = submit('MySqlMaintenance', maintain('UninstallKeepData'))
packages_removed()
assert digest(sealed) == sealed_digest and (backup_dir / uuid.UUID(backup['id']).hex).is_dir()
stop()
processes = start()
assert api(retained)['state'].lower() == 'succeeded'
check('three packages removed, backup and sealed file retained across Core and Helper restart, ' + retained)
assert not api(engine)['installed'] and data_dir.is_dir() and not unit_file.exists()
reinstalled = submit('MySqlMaintenance', maintain('Reinstall'))
observe()
assert digest(sealed) == sealed_digest and read_as_reader() == '84' and uuid.UUID(api(engine)['instanceId']) == instance
check('keep-data uninstall and reinstall recovered same instance, sealed credential and reader row 84, ' + reinstalled)
removed = submit('MySqlMaintenance', maintain('UninstallDeleteData', deleteConfirmation=instance.hex))
packages_removed()
deleted = api(engine)
assert not deleted['installed'] and not deleted.get('instanceId') and not deleted.get('backups')
assert not sealed.exists() and not data_dir.exists() and not unit_file.exists() and not backup_dir.exists()
assert not api(engine + '/instances')['items']
check('confirmed delete removed managed packages, unit, data, sealed credential, backup directory and instance, ' + removed)
