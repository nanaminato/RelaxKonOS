"""Read-only maintenance discovery over product-created clusters, isolated Noble boot only.
The fixture seeds the installed package record only. It never imports an existing cluster.
"""
import fcntl
import hashlib
import pwd

assert database_fixture and 'VERSION_ID="24.04"' in Path('/etc/os-release').read_text()
assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {i[1] for i in socket.if_nameindex()} == {'lo'}
control = Path('/var/lib/relaxkonos/postgresql-control')
assert not control.exists()
route_pg = 'databases/postgresql'


def run(*args):
    return subprocess.check_output(args, text=True, timeout=45).strip()


def digest(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest().upper()


def execute(service, capability, request):
    assert api('privileged/elevation', dict(capability=capability, target=service.lower()))['elevated']
    key = str(uuid.uuid4())
    client = http.client.HTTPConnection('127.0.0.1', 15514, timeout=30)
    try:
        client.request('POST', '/api/v1.0/installations/' + service + '/Configure', json.dumps(request),
                       {'Content-Type': 'application/json', 'Authorization': 'Bearer ' + token, 'Idempotency-Key': key})
        response = client.getresponse()
        result = json.load(response)
        assert response.status == 202, (response.status, result.get('title'))
    finally:
        client.close()
    operation = 'installations/' + result['operationId']
    deadline = time.monotonic() + 60
    while result['state'].lower() in ('queued', 'running'):
        assert time.monotonic() < deadline
        time.sleep(.25)
        result = api(operation)
    assert result['state'].lower() == 'succeeded', (result['state'], result.get('problemCode'))
    return operation


run('systemctl', 'start', 'dbus.socket')
postgres = pwd.getpwnam('postgres')
runtime = Path('/run/postgresql')
runtime.mkdir(mode=0o775, exist_ok=True)
os.chown(runtime, postgres.pw_uid, postgres.pw_gid)
# The package installer creates an empty default cluster on the fresh base.
# Only the disposable, private copy is used. Initialization requires an empty host.
if Path('/etc/postgresql/16/main').exists():
    assert run('pg_lsclusters', '--no-header').split()[:4] == ['16', 'main', '5432', 'down']
    run('pg_dropcluster', '16', 'main')
assert not run('pg_lsclusters', '--no-header')
package = 'postgresql-16'
version = run('dpkg-query', '-W', '-f=${Version}', package)
fields = dict(line.split(': ', 1) for line in run('apt-cache', 'show', package + '=' + version).splitlines()
              if line.startswith(('Filename: ', 'SHA256: ', 'Size: ')))
base_uri = 'https://archive.ubuntu.com/ubuntu/'
target = dict(PackageName=package, Version=version, Architecture='amd64', RepositoryId='acceptance',
              BaseUri=base_uri, Suite='noble', Area='main', PoolUri=base_uri + fields['Filename'],
              Sha256=fields['SHA256'], Bytes=int(fields['Size']), AlsoInstalls=[])
control.mkdir(mode=0o700, parents=True)
(control / 'lock').touch(mode=0o600)
with (control / 'state.json').open('x') as record:
    os.fchmod(record.fileno(), 0o600)
    json.dump(dict(Revision=1, Package=target, BinaryHash=digest('/usr/lib/postgresql/16/bin/postgres'),
                   ServiceHash=digest('/usr/lib/systemd/system/postgresql@.service'), Port=5432,
                   Receipts=[], Databases=[], Accounts=[]), record)
initial = api(route_pg)
assert initial['installed'] and initial['managed'] and not initial.get('problemCode'), initial.get('problemCode')
assert not initial.get('instanceId')
check('seeded installed PostgreSQL package record ' + version + ', no managed instances')
ids = [uuid.uuid4(), uuid.uuid4()]
receipts = []
for idx, instance in enumerate(ids):
    port = 55432 + idx
    command = dict(action='Initialize', instanceId=str(instance), port=port, expectedRevision=api(route_pg)['revision'])
    operation = execute('PostgreSql', 'NativeServiceAction', dict(confirmed=True, command=command))
    receipts.append(operation)
    state = api(route_pg + '?instance=' + str(instance))
    assert state['connectionVerified'] and state['running'] and state['instanceId'] == str(instance)
    assert run('runuser', '-u', 'postgres', '--', 'psql', '-XAtw', '-h', '/run/postgresql/rk' + instance.hex,
               '-p', str(port), '-d', 'postgres', '-c', 'SHOW data_directory') == (
                   '/var/lib/relaxkonos/databases/' + instance.hex + '/data')
    check(f'product initialized and verified cluster {idx + 1}, operation {operation}')


exec(Path('/opt/database-control-live.py').read_text())
for idx, instance in enumerate(ids):
    kind = 'postgresql-extra' if idx else 'postgresql'
    record = control / (f'instance-{instance.hex}.json' if idx else 'state.json')
    recover_control(kind, instance, record, f'postgresql@16-rk{instance.hex}.service')
    assert api(route_pg + '?instance=' + str(instance))['connectionVerified']


def sql(index, statement):
    return run('runuser', '-u', 'postgres', '--', 'psql', '-XAtw', '-v', 'ON_ERROR_STOP=1',
               '-h', '/run/postgresql/rk' + ids[index].hex, '-p', str(55432 + index),
               '-d', 'postgres', '-c', statement)


for idx in range(2):
    sql(idx, f'CREATE TABLE rk_acceptance(id integer PRIMARY KEY); INSERT INTO rk_acceptance VALUES ({idx + 1})')
stop()
processes = start()
policy = dict(action='ConfigureBackupSchedule', instanceId=str(ids[0]), expectedRevision=api(route_pg)['revision'],
              schedule=dict(enabled=True, intervalHours=24, keepLast=2, allowDowntime=True))
receipts.append(execute('PostgreSqlBackupAutomation', 'DatabaseBackupAutomation', dict(confirmed=True, maintenance=policy)))
assert not (control / 'state.json.authority-key').exists()
assert (control / f'instance-{ids[1].hex}.json.authority-key').exists()
check('PostgreSQL schedule mutation retired only the prior primary authority key')
# Grant the first due slot to the real offline runner. Leave the Helper and peer running.
peer_unit = 'postgresql@16-rk' + ids[1].hex + '.service'
peer_pid = run('systemctl', 'show', '-p', 'MainPID', '--value', peer_unit)
assert int(peer_pid) > 1
core, daemon = processes
core.terminate()
core.wait(timeout=15)
assert daemon.poll() is None
for expected in ['database.backup_verified', 'database.backup_not_due']:
    proc = subprocess.run([server / 'RelaxKonOS.Server', 'postgresql-backup-once'], cwd=server, env=env,
                          user=1101, group=1101, extra_groups=[], text=True, capture_output=True, timeout=110)
    statuses = [line for line in proc.stdout.splitlines() if line.startswith('database.')]
    if proc.returncode or statuses != [expected]:
        state_on_disk = json.loads((control / 'state.json').read_bytes())
        print('offline status', proc.returncode, statuses,
              (state_on_disk.get('BackupSchedule') or {}).get('LastOutcome'),
              (state_on_disk.get('Pending') or {}).get('Phase'))
        raise AssertionError(expected)
    assert run('systemctl', 'show', '-p', 'MainPID', '--value', peer_unit) == peer_pid
    check('offline ' + expected + ', independent secondary PID unchanged')
daemon.terminate()
daemon.wait(timeout=15)
processes = start()
scheduled = api(route_pg)
backup, = scheduled['backups']
assert backup['automatic'] and backup['restoreVerified'] and scheduled['connectionVerified']
assert scheduled['backupSchedule']['lastOutcome'] == 'database.backup_schedule_verified'
assert scheduled['backupSchedule']['lastOperationId'] == backup['id']
assert not api(route_pg + '?instance=' + str(ids[1])).get('backups')
check('recovered one verified automatic backup after restart ' + backup['id'])
read_value = 'SELECT id FROM rk_acceptance'
assert sql(0, read_value) == '1' and sql(1, read_value) == '2'
for idx in range(2):
    sql(idx, 'UPDATE rk_acceptance SET id = id + 10')
assert sql(0, read_value) == '11' and sql(1, read_value) == '12'
restore = dict(action='Restore', instanceId=str(ids[0]), expectedRevision=scheduled['revision'], backupId=backup['id'])
receipts.append(execute('PostgreSqlMaintenance', 'DatabaseMaintenance', dict(confirmed=True, maintenance=restore)))
restored = api(route_pg)
assert not restored['running'] and not restored.get('pendingOperationId')
check('restored primary to stopped state using automatic backup, ' + receipts[-1])
command = dict(action='Start', instanceId=str(ids[0]), port=55432, expectedRevision=restored['revision'])
receipts.append(execute('PostgreSql', 'NativeServiceAction', dict(confirmed=True, command=command)))
assert sql(0, read_value) == '1' and sql(1, read_value) == '12'
assert run('systemctl', 'show', '-p', 'MainPID', '--value', peer_unit) == peer_pid
check('primary row 1 -> 11 -> 1, secondary row 2 -> 12 unchanged by restore, same peer PID')
run('pg_createcluster', '16', 'main', '--port', '5432', '--start-conf', 'manual')
run('systemctl', 'start', 'postgresql@16-main.service')
names = ['PostgreSQL 16 (rk' + i.hex + ')' for i in ids]


def observe(expected, *, controller=True):
    before = {p: digest(p) for p in control.glob('*.json')}
    result = api(route_pg + '/instances')
    assert before == {p: digest(p) for p in control.glob('*.json')}
    rows = {row['displayName']: row for row in result['items']}
    assert len(rows) == len(result['items']) == 3
    for name, evidence in zip(['PostgreSQL 16 (main)', *names], ['none', *expected], strict=True):
        row = rows[name]
        assert row['maintenanceEvidence'] == evidence, (name, row['maintenanceEvidence'])
        eligible = evidence == 'verified'
        assert row['maintenance']['availability'] == ('requiresConfirmation' if eligible and controller else 'denied'), row['maintenance']
        assert row['backupState'] == ('scheduled' if eligible and name == names[0] else 'none')
    return result


observe(['verified', 'verified'])
check('two verified managed instances, scheduled primary only, external main denied')
previous, token = token, None
successor = api('auth/login', dict(identifier='rktest', password=password, clientPlatform='linux',
                                   deviceName='Database successor', clientVersion='1.0'))['tokens']['accessToken']
token = previous
observe(['verified', 'verified'], controller=False)
assert api(receipts[0])['state'].lower() == 'succeeded'
for route_name in ['installations/PostgreSql/Configure', receipts[0] + '/cancel',
                   'installations/Frp/file-reference', 'installations/Mihomo/package',
                   'databases/postgresql/credentials', 'databases/mysql/credentials']:
    api(route_name, {}, 403)
token = successor
observe(['verified', 'verified'])
check('previous controller read own receipt and native rows, six writes denied after handoff')

primary_unit = 'postgresql@16-rk' + ids[0].hex + '.service'
secondary_unit = 'postgresql@16-rk' + ids[1].hex + '.service'


def pid_of(unit):
    pid = int(run('systemctl', 'show', '-p', 'MainPID', '--value', unit))
    assert pid > 1
    return pid


primary_pid = pid_of(primary_unit)
for action in ['Stop', 'Start']:
    state = api(route_pg + '?instance=' + str(ids[1]))
    command = dict(action=action, instanceId=str(ids[1]), port=55433, expectedRevision=state['revision'])
    receipts.append(execute('PostgreSql', 'NativeServiceAction', dict(confirmed=True, command=command)))
    rows = observe(['verified', 'verified'])['items']
    statuses = {row['displayName']: row['serviceState'] for row in rows}
    assert statuses[names[1]] == ('stopped' if action == 'Stop' else 'running')
    assert statuses[names[0]] == 'running' and pid_of(primary_unit) == primary_pid
    check('successor ' + action + ' on secondary only, primary stayed active, ' + receipts[-1])
secondary_pid = pid_of(secondary_unit)
stop()
processes = start()
for receipt in receipts:
    assert api(receipt)['state'].lower() == 'succeeded'
observe(['verified', 'verified'])
assert pid_of(primary_unit) == primary_pid and pid_of(secondary_unit) == secondary_pid
assert sql(0, read_value) == '1' and sql(1, read_value) == '12'
check('Core and Helper restart, receipts reloaded, maintenance and backup evidence recovered')
for idx in range(2):
    config_pg = Path('/etc/postgresql/16/rk' + ids[idx].hex + '/postgresql.conf')
    original = config_pg.read_bytes()
    try:
        config_pg.write_bytes(original + b'\n# change detected by Helper\n')
        observe(['drifted' if i == idx else 'verified' for i in range(2)])
    finally:
        config_pg.write_bytes(original)
    observe(['verified', 'verified'])
check('configuration drift removed eligibility only for the affected instance, restored on exact recovery')
with (control / 'lock').open('rb') as gate:
    fcntl.flock(gate, fcntl.LOCK_EX | fcntl.LOCK_NB)
    assert observe(['none', 'none'])['summary']['outcome'] == 'partial'
observe(['verified', 'verified'])
check('busy Helper ledger retained three native rows without maintenance or schedule, fresh read recovered')
