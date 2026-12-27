"""Disposable Ubuntu Noble boot only, via run-database-systemd-linux.sh."""
import fcntl
import hashlib
import pwd

assert database_fixture and 'VERSION_ID="24.04"' in Path('/etc/os-release').read_text()
assert {i[1] for i in socket.if_nameindex()} == {'lo'}
control = Path('/var/lib/relaxkonos/mysql-control')
pg_control = Path('/var/lib/relaxkonos/postgresql-control')
units = Path('/etc/systemd/system')
uid, gid = pwd.getpwnam('dbmysql')[2:4]


def run(*args, **kwargs):
    result = subprocess.run(args, capture_output=True, text=True, timeout=60, **kwargs)
    if result.returncode:
        print('fixture command failed', args[0], result.returncode, result.stderr[-1200:])
        if args[:2] == ('systemctl', 'start'):
            print(subprocess.run(['systemctl', '--no-pager', 'status', args[-1]], capture_output=True,
                                 text=True, timeout=10).stdout[-700:])
            for path in Path('/var/log/postgresql').glob('postgresql-16-*.log'):
                print(path.read_text()[-450:])
        raise RuntimeError(args[0])
    return result.stdout.strip()


def snapshot():
    def record(file):
        st = file.lstat()
        return (file.name, st.st_dev, st.st_ino, st.st_size, st.st_mode, st.st_mtime_ns, st.st_ctime_ns,
                hashlib.sha256(file.read_bytes()).digest() if file.is_file() and not file.is_symlink() else None)
    return [record(p) for p in [control, *sorted(control.iterdir())]] if control.exists() else []


def mysql_query(status=200):
    before = snapshot()
    result = api('databases/mysql', expected=status)
    assert before == snapshot(), 'query changed control files'
    if result is not None:
        assert result['supported'] and not result['installed']
    return result


def inventory(engine, partial=False):
    before = snapshot()
    result = api('databases/' + engine + '/instances')
    assert before == snapshot()
    codes = [i['code'] for source in result['summary']['sources'] for i in source['issues']]
    if partial:
        assert result['summary']['outcome'] == 'partial' and 'database.maintenanceUnavailable' in codes, codes
    for row in result['items']:
        assert row['maintenanceEvidence'] != 'verified' and row['backupState'] == 'none'
        assert row['maintenance']['availability'] == 'denied'
        assert row['credentialState'] == 'missing'
    return {row['displayName']: row for row in result['items']}


run('systemctl', 'start', 'dbus.socket')
assert not control.exists() and not pg_control.exists()
mysql_query()
assert not control.exists()
control.mkdir(mode=0o700, parents=True)
mysql_query()
assert not list(control.iterdir())
state = control/'state.json'
lock = control/'lock'
ledger = dict(Revision=7, Installed=False, Instance=None, Pending=None, Receipts={})
state.write_text(json.dumps(ledger))
state.chmod(0o600)
mysql_query(503)
assert not lock.exists()
lock.touch(mode=0o600)
assert mysql_query()['revision'] == 7
with lock.open('rb') as held:
    fcntl.flock(held, fcntl.LOCK_EX | fcntl.LOCK_NB)
    mysql_query(503)
control.chmod(0o755)
mysql_query(503)
control.chmod(0o700)
state.rename(control/'saved')
state.symlink_to(control/'saved')
mysql_query(503)
state.unlink()
(control/'saved').rename(state)
assert mysql_query()['revision'] == 7
check('MySQL no root, empty root and locked state unchanged; missing lock, contention, unsafe mode and link rejected')

# Two real PostgreSQL clusters with the same major, including a product-shaped name.
pg_suffix = 'rk' + uuid.uuid4().hex
Path('/run/postgresql').mkdir(mode=0o775, exist_ok=True)
postgres = pwd.getpwnam('postgres')
os.chown('/run/postgresql', postgres.pw_uid, postgres.pw_gid)
for cluster, port in [('main', '5432'), (pg_suffix, '5544')]:
    if not Path('/etc/postgresql/16', cluster).exists():
        run('pg_createcluster', '16', cluster, '--port', port, '--start-conf', 'manual')
    run('pg_conftool', '16', cluster, 'set', 'listen_addresses', '')
    run('systemctl', 'start', 'postgresql@16-' + cluster + '.service')
    run('runuser', '-u', 'postgres', '--', 'psql', '-p', port, '-v', 'ON_ERROR_STOP=1', '-c',
        'CREATE TABLE acceptance(n INT); INSERT INTO acceptance VALUES (' + port + ')')
assert run('runuser', '-u', 'rkserver', '--', 'systemctl', 'is-active', 'postgresql@16-main.service') == 'active'
pg = inventory('postgresql')
assert len(pg) == 2 and all(row['serviceState'] == 'running' for row in pg.values()), [r['serviceState'] for r in pg.values()]
assert not pg_control.exists()
check('two PostgreSQL 16 services answered SQL, neither inherited maintenance or a schedule, no ledger created')

# Two disposable MySQL daemons with independent Unix sockets and no network listener.
instance = uuid.uuid4()
managed = 'relaxkonos-mysql-' + instance.hex + '.service'
def mysql_sql(name, sql):
    return run('/usr/bin/mysql', '--no-defaults', '--protocol=socket', '-uroot', '-N', '-B',
               '--socket=/var/lib/mysql/' + name + '/mysql.sock', '-e', sql)


for name, unit in [('native', 'mysql.service'), ('candidate', managed)]:
    directory = Path('/var/lib/mysql', name)
    directory.mkdir(mode=0o700, parents=True)
    os.chown(directory, uid, gid)
    run('runuser', '-u', 'dbmysql', '--', '/usr/sbin/mysqld', '--no-defaults', '--initialize-insecure', '--secure-file-priv=NULL',
        '--datadir=' + str(directory), '--skip-networking', '--mysqlx=OFF')
    (units/unit).write_text(f"""[Unit]
DefaultDependencies=no
[Service]
User=dbmysql
UMask=0077
ExecStart=/usr/sbin/mysqld --no-defaults --datadir={directory} --socket={directory}/mysql.sock --pid-file={directory}/mysql.pid --skip-networking --mysqlx=OFF --skip-log-bin --secure-file-priv=NULL
""")
    run('systemctl', 'daemon-reload')
    run('systemctl', 'start', unit)
    for _ in range(100):
        if (directory/'mysql.sock').is_socket():
            break
        time.sleep(.1)
    else:
        print(run('journalctl', '--no-pager', '-u', unit, '-n', '8')[-1150:])
        raise RuntimeError('missing MySQL socket')
    assert mysql_sql(name, 'SELECT 42') == '42'
    value = 41 if name == 'native' else 42
    mysql_sql(name, f'CREATE DATABASE acceptance; CREATE TABLE acceptance.sample(n INT); INSERT INTO acceptance.sample VALUES ({value})')

def pids():
    return [run('systemctl', 'show', '-p', 'MainPID', '--value', unit) for unit in
            ['mysql.service', managed, 'postgresql@16-main.service', 'postgresql@16-' + pg_suffix + '.service']]


initial = pids()
assert len(set(initial)) == 4 and '0' not in initial
native = 'MySQL (mysql.service)'
candidate = 'MySQL (' + managed + ')'
my = inventory('mysql')
assert set(my) == {native, candidate} and all(row['serviceState'] == 'running' for row in my.values())
assert all(row['maintenanceEvidence'] == 'none' for row in my.values())
# A stale claim must not let the generic service inherit the managed unit's facts.
state.write_text(json.dumps(dict(ledger, Installed=True, Instance=str(instance))))
drift = inventory('mysql')
assert drift[native]['maintenanceEvidence'] == 'none' and drift[native]['version'] is None
assert drift[candidate]['maintenanceEvidence'] == 'drifted'
state.write_text('{')
assert set(inventory('mysql', partial=True)) == set(my)
state.unlink()
lock.unlink()
control.rmdir()
assert set(inventory('mysql')) == set(my) and not control.exists()
check('two MySQL services answered SQL; wrong package, unreadable and missing ledger kept both visible without maintenance')

def verify_data():
    for port in ('5432', '5544'):
        assert run('runuser', '-u', 'postgres', '--', 'psql', '-p', port, '-Atc', 'SELECT n FROM acceptance') == port
    for name, expected in [('native', '41'), ('candidate', '42')]:
        assert mysql_sql(name, 'SELECT n FROM acceptance.sample') == expected


verify_data()
old_ref = my[native]['instanceRef']
processes[1].terminate()
processes[1].wait(timeout=15)
assert set(inventory('mysql', partial=True)) == set(my)
assert set(inventory('postgresql', partial=True)) == set(pg)
check('Helper stopped independently, non-root Core retained all four instances with partial evidence')
stop()
verify_data()
assert pids() == initial and not control.exists() and not pg_control.exists()
data.rename('/opt/prior-platform')
data.mkdir(mode=0o700)
os.chown(data, 1101, 1101)
env.update(Observability__InstanceId=str(uuid.uuid4()), Jwt__Secret=secrets.token_hex(48))
processes = start()
assert set(inventory('postgresql')) == set(pg)
fresh = inventory('mysql')
assert set(fresh) == set(my) and fresh[native]['instanceRef'] != old_ref
api('databases/mysql/connections/test', dict(instanceRef=old_ref, credentialRef=str(uuid.uuid4())), 409)
assert pids() == initial and not control.exists() and not pg_control.exists()
for engine, row in [('mysql', fresh[native]), ('postgresql', next(iter(inventory('postgresql').values())))]:
    missing = api('databases/' + engine + '/connections/test',
                  dict(instanceRef=row['instanceRef'], credentialRef=str(uuid.uuid4())))
    assert missing['state'] == 'authRequired' and not missing['identityVerified'] and missing['connectionRef'] is None
verify_data()
check('four native PIDs and distinct SQL rows survived Core and Helper downtime and fresh platform identity')
check('old reference rejected, neither engine issued a connection reference without credentials')
