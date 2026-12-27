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
        if args[0] == 'systemctl' and args[1] in ('start', 'restart'):
            print(subprocess.run(['systemctl', '--no-pager', 'status', args[-1]], capture_output=True,
                                 text=True, timeout=10).stdout[-700:])
            for path in Path('/var/log/postgresql').glob('postgresql-16-*.log'):
                print('\n'.join(line for line in path.read_text().splitlines() if 'FATAL:' in line or 'ERROR:' in line and 'password' not in line.lower())[-450:])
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

# The private namespace has only loopback. Trust the disposable CA only in this Core.
stop()
certs = Path('/opt/sql-test')
certs.mkdir(mode=0o755)
ca = certs/'ca.pem'
leaf = certs/'server.pem'
run('openssl', 'req', '-new', '-x509', '-nodes', '-newkey', 'rsa:2048', '-days', '2',
    '-subj', '/CN=Private acceptance CA', '-addext', 'keyUsage=critical,keyCertSign,cRLSign', '-keyout', certs/'ca.key', '-out', ca)
run('openssl', 'req', '-new', '-nodes', '-newkey', 'rsa:2048', '-subj', '/CN=localhost',
    '-keyout', certs/'server.key', '-out', certs/'server.csr')
(certs/'extensions').write_text('subjectAltName=IP:127.0.0.1\nextendedKeyUsage=serverAuth\n'
                                  'crlDistributionPoints=URI:http://127.0.0.1:18937/sql.crl\n')
# VerifyFull in MySqlConnector checks online revocation. Serve a signed empty CRL over loopback.
import http.server
import threading

(certs/'index').touch()
(certs/'ca.conf').write_text(f'''[ca]
default_ca=fixture
[fixture]
database={certs}/index
private_key={certs}/ca.key
certificate={ca}
default_md=sha256
default_crl_days=1
''')
run('openssl', 'ca', '-config', certs/'ca.conf', '-gencrl', '-out', certs/'list.pem')
run('openssl', 'crl', '-in', certs/'list.pem', '-outform', 'DER', '-out', certs/'sql.crl')


class TestCrl(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path != '/sql.crl':
            return self.send_error(404)
        body = (certs/'sql.crl').read_bytes()
        self.send_response(200)
        self.send_header('Content-Type', 'application/pkix-crl')
        self.send_header('Content-Length', str(len(body)))
        self.end_headers()
        self.wfile.write(body)
        self.server.reads += 1

    def log_message(self, *args):
        pass


crl_server = http.server.HTTPServer(('127.0.0.1', 18937), TestCrl)
crl_server.reads = 0
threading.Thread(target=crl_server.serve_forever, daemon=True).start()
run('openssl', 'x509', '-req', '-in', certs/'server.csr', '-CA', ca, '-CAkey', certs/'ca.key',
    '-CAcreateserial', '-days', '2', '-extfile', certs/'extensions', '-out', leaf)
for file, owner in [('pg.key', postgres.pw_uid), ('my.key', uid)]:
    with (certs/file).open('xb') as handle:
        os.fchmod(handle.fileno(), 0o600)
        handle.write((certs/'server.key').read_bytes())
    os.chown(certs/file, owner, -1)
env['SSL_CERT_FILE'] = str(ca)
secret = secrets.token_hex(24)


def provision(args, sql):
    # Credential-bearing statements stay off the command line and out of test output.
    p = subprocess.run(args, input=sql, capture_output=True, text=True, timeout=15)
    assert p.returncode == 0, ('fixture role setup', args[0], p.returncode)


for cluster, port in [('main', '5432'), (pg_suffix, '5544')]:
    provision(['runuser', '-u', 'postgres', '--', 'psql', '-p', port, '-v', 'ON_ERROR_STOP=1'],
              f"CREATE ROLE rkreader LOGIN PASSWORD '{secret}'; GRANT SELECT ON acceptance TO rkreader;"
              "GRANT EXECUTE ON FUNCTION pg_catalog.pg_control_system() TO rkreader;")
    for key, value in [('listen_addresses', '127.0.0.1'), ('ssl', 'on'), ('ssl_cert_file', str(leaf)),
                       ('ssl_key_file', str(certs/'pg.key'))]:
        run('pg_conftool', '16', cluster, 'set', key, value)
    conf = Path('/etc/postgresql/16', cluster, 'postgresql.conf')
    text = conf.read_text()
    # IP literals and absolute paths need string quoting in postgresql.conf.
    for value in ('127.0.0.1', str(leaf), str(certs/'pg.key')):
        text = text.replace('= ' + value, "= '" + value + "'")
    conf.write_text(text)
    run('systemctl', 'restart', f'postgresql@16-{cluster}.service')


def pg_identity(port):
    return run('runuser', '-u', 'postgres', '--', 'psql', '-p', port, '-Atc',
               'SELECT system_identifier FROM pg_catalog.pg_control_system()')


pgid = pg_identity('5432')
other = pg_identity('5544')
assert pgid != other
myid = mysql_sql('native', 'SELECT @@server_uuid')
provision(['/usr/bin/mysql', '--no-defaults', '--protocol=socket', '-uroot',
           '--socket=/var/lib/mysql/native/mysql.sock'],
          f"CREATE USER 'rkreader'@'127.0.0.1' IDENTIFIED BY '{secret}' REQUIRE SSL;"
          "GRANT SELECT ON acceptance.sample TO 'rkreader'@'127.0.0.1';")
unit = units/'mysql.service'
run('systemctl', 'stop', unit.name)
mysql_dir = Path('/var/lib/mysql/native')
for src, dst in [(ca, 'ca.pem'), (leaf, 'server-cert.pem'), (certs/'my.key', 'server-key.pem')]:
    path = mysql_dir/dst
    path.write_bytes(src.read_bytes())
    path.chmod(0o600)
    os.chown(path, uid, gid)
unit.write_text(unit.read_text().replace('--skip-networking',
    '--bind-address=127.0.0.1 --port=3306 --ssl-ca=ca.pem --ssl-cert=server-cert.pem --ssl-key=server-key.pem'))
run('systemctl', 'daemon-reload')
run('systemctl', 'restart', unit.name)
claims = json.loads(base64.urlsafe_b64decode(token.split('.')[1] + '=='))
orphan = Path('/opt/orphan')
orphan.mkdir(mode=0o700)
os.chown(orphan, 1101, 1101)
profiles = []


def sealed_profile(engine, name, identity, service, owner, directory, settings, account, bad=False, foreign=False):
    pg = engine == 'postgresql'
    binding = dict(SubjectId=str(uuid.uuid4()) if foreign else owner['sub'], WorkspaceId=owner['workspace_id'],
                   Name=name, Engine=engine, NativeIdentity=service)
    login = dict(Host='127.0.0.1', Port=5432 if pg else 3306, Database='postgres' if pg else 'acceptance',
                 Username='rkreader', Password=secrets.token_hex(24) if bad else secret, ServerIdentity=identity)
    sealed = subprocess.run([directory/'RelaxKonOS.Server', 'database-observation-seal'], cwd=directory,
                            env=settings, user=account, group=pwd.getpwuid(account).pw_gid, extra_groups=[],
                            input=json.dumps(dict(Binding=binding, Login=login)), text=True, capture_output=True, timeout=20)
    assert sealed.returncode == 0 and secret not in sealed.stdout + sealed.stderr, ('seal', name, sealed.returncode)
    profile = json.loads(sealed.stdout)
    assert 'Password' not in profile and profile.get('Protected')
    return profile


def seal(engine, name, identity, service=None, bad=False, missing=False, foreign=False):
    profiles.append(sealed_profile(engine, name, identity, service, claims, server,
                                   dict(env, HOME=str(orphan if missing else data)), 1101, bad, foreign))


seal('postgresql', 'local-pg', pgid, 'linux/postgresql/16/main')
seal('postgresql', 'pinned', pgid)
seal('postgresql', 'other-cluster', other)
seal('postgresql', 'foreign', pgid, foreign=True)
seal('postgresql', 'locked', pgid, missing=True)
seal('postgresql', 'wrong-password', pgid, bad=True)
seal('mysql', 'local-my', myid, 'linux/mysql/mysql.service')
seal('mysql', 'wrong-password', myid, bad=True)
seal('mysql', 'other-server', mysql_sql('candidate', 'SELECT @@server_uuid'))
seal('mysql', 'renamed', myid)
profiles[-1]['Name'] = 'tampered'
for i, profile in enumerate(profiles):
    for field, value in profile.items():
        if value is not None:
            env[f'DatabaseObservation__Profiles__{i}__{field}'] = value
processes = start()


def profiles_for(engine):
    result = api(f'databases/{engine}/instances')
    assert result['summary']['outcome'] == 'partial'
    assert secret not in json.dumps(result) and 'rkreader' not in json.dumps(result)
    for item in result['items']:
        assert item['maintenance']['availability'] == 'denied'
    return {item['displayName']: item for item in result['items']}


def test_sql(engine, row, expected):
    path = f'databases/{engine}/connections/test'
    request = dict(instanceRef=row['instanceRef'], credentialRef=row['credentialRef'])
    api(path, dict(request, credentialRef=str(uuid.uuid4())), 409)
    reply = api(path, request)
    assert secret not in json.dumps(reply) and 'rkreader' not in json.dumps(reply)
    assert reply['state'] == expected, (engine, row['displayName'], reply['state'], expected)
    assert bool(reply['connectionRef']) == reply['identityVerified'] == (expected == 'verified')
    return dict(request, connectionRef=reply['connectionRef'])


def catalog(engine, row, name):
    request = test_sql(engine, row, 'verified')
    reply = api(f'databases/{engine}/objects', request)['objects']
    assert reply['summary']['outcome'] == 'complete'
    assert [(i['kind'], i['name']) for i in reply['items']] == [('table', name)]
    return request


pp = profiles_for('postgresql')
mm = profiles_for('mysql')
assert 'foreign' not in pp and len(pp) == 6 and len(mm) == 5, (len(pp), len(mm))
for row in (pp['locked'], mm['tampered']):
    assert row['credentialState'] == 'keyUnavailable' and row['credentialRef'] is None
    assert row['testConnection']['availability'] == 'denied'
ssl_state = mysql_sql('native', 'SELECT @@have_ssl')
if ssl_state != 'YES':
    journal = run('journalctl', '-u', unit.name, '--no-pager', '-n', '30')
    print([line[-210:] for line in journal.splitlines() if any(s in line for s in ['SSL', 'TLS', 'certificate'])][-6:])
    raise RuntimeError('MySQL TLS state ' + ssl_state)
catalog('postgresql', pp['pinned'], 'public.acceptance')
catalog('mysql', mm[native], 'sample')
assert crl_server.reads > 0
check('both engines passed first catalog read with a signed private CRL')
for engine, rows, mismatch in [('postgresql', pp, 'other-cluster'), ('mysql', mm, 'other-server')]:
    test_sql(engine, rows['wrong-password'], 'authRequired')
    test_sql(engine, rows[mismatch], 'failed')
check('SQL profiles ignored another user; missing key, header tampering, wrong passwords and wrong server IDs denied')
local_pg, = [r for r in pp.values() if r['source'] == 'nativeService' and r['credentialRef']]
catalog('postgresql', local_pg, 'public.acceptance')
catalog('mysql', mm[native], 'sample')
request = catalog('postgresql', pp['pinned'], 'public.acceptance')
verify_data()
check('TLS PostgreSQL and MySQL native profiles and explicit PostgreSQL endpoint returned only granted table metadata')

if Path('/opt/database-install-live.py').is_file():
    stop()
    exec(compile(Path('/opt/database-install-live.py').read_bytes(), 'database-install-live.py', 'exec'))
    check('systemd database acceptance')
    raise SystemExit(0)

if Path('/opt/database-user-live.py').is_file():
    stop()
    exec(compile(Path('/opt/database-user-live.py').read_bytes(), 'database-user-live.py', 'exec'))
    check('systemd database acceptance')
    raise SystemExit(0)

if Path('/opt/database-module-live.py').is_file():
    exec(compile(Path('/opt/database-module-live.py').read_bytes(), 'database-module-live.py', 'exec'))
    pp = profiles_for('postgresql')
    request = catalog('postgresql', pp['pinned'], 'public.acceptance')

if Path('/opt/nginx-clients').is_dir():
    import runpy

    def verify_desktop(stage):
        assert stage == 'desktop'
        verify_data()
        check('desktop PAM client read both catalogs, native data unchanged')

    runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](
        password, verify_desktop, by_stage=True, desktop_only=True)

# Same TLS certificate, address, role and password. Only the database identity changes.
run('systemctl', 'stop', 'postgresql@16-main.service', f'postgresql@16-{pg_suffix}.service')
run('pg_conftool', '16', pg_suffix, 'set', 'port', '5432')
run('systemctl', 'start', f'postgresql@16-{pg_suffix}.service')
assert pg_identity('5432') == other
api('databases/postgresql/objects', request, 409)
test_sql('postgresql', pp['pinned'], 'failed')
replacement = catalog('postgresql', pp['other-cluster'], 'public.acceptance')
assert not control.exists() and not pg_control.exists()
check('same-port PostgreSQL swap rejected stale objects and original pin, verified the replacement independently')

# 257 granted tables and a separate ungranted table test visibility and the hard limit.
provision(['runuser', '-u', 'postgres', '--', 'psql', '-p', '5432', '-v', 'ON_ERROR_STOP=1'],
          'CREATE TABLE aaa_hidden(n int);' +
          ''.join(f'CREATE TABLE t{i:03d}(n int);GRANT SELECT ON t{i:03d} TO rkreader;' for i in range(256)))
limited = api('databases/postgresql/objects', replacement)['objects']
assert limited['summary']['outcome'] == 'partial'
assert [issue['code'] for src in limited['summary']['sources'] for issue in src['issues']] == ['database.truncated']
assert len({entry['objectRef'] for entry in limited['items']}) == len(limited['items']) == 256
assert all('aaa_hidden' not in entry['name'] for entry in limited['items'])
child = api('databases/postgresql/objects', dict(replacement, parentRef=limited['items'][0]['objectRef']))['objects']
assert not child['items'] and child['summary']['outcome'] == 'unavailable'
check('257 granted tables were capped at 256 with partial coverage; hidden table excluded, child lookup unavailable')

# Drop the private CA from the Core environment while keeping the servers running.
stop()
del env['SSL_CERT_FILE']
processes = start()
untrusted_pg = profiles_for('postgresql')['other-cluster']
untrusted_my = profiles_for('mysql')[native]
test_sql('postgresql', untrusted_pg, 'failed')
test_sql('mysql', untrusted_my, 'failed')
api('databases/postgresql/objects', request, 409)
check('both drivers refused untrusted TLS chains; old platform connection still rejected')
