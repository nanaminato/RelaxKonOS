"""Run inside an isolated DB-02 fixture with a running managed instance and a fresh release payload."""
import base64
import json
import hashlib
import tempfile
import os
from pathlib import Path
import pwd
import secrets
import sqlite3
import subprocess
import time
import urllib.request
import uuid

assert os.geteuid() == 0 and Path('/etc/relaxkonos-db02-disposable').read_text().strip() == 'DB-02'
server = Path('/opt/server')
data = server / 'data'
helper = Path('/opt/privileged-helper/RelaxKonOS.PrivilegedHelper')
tool = '/opt/acceptance/RelaxKonOS.PostgreSql.Tests'
account = 'db07test'
port = 15514
address = f'http://127.0.0.1:{port}'
opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))


def request(kind='PostgreSqlQuery', options=None):
    message = {'operation': kind, 'operationId': str(uuid.uuid4())}
    if options:
        message['postgreSql'] = options
    reply = json.loads(subprocess.check_output([tool, 'helper-stdin'], input=json.dumps(message).encode()))
    assert reply['success'], reply.get('error')
    return json.loads(base64.b64decode(reply['outputBase64']))


def configure(enabled):
    state = request()
    assert state['Running'] and state['ConnectionVerified'] and state['PendingOperationId'] is None
    return request('PostgreSqlExecute', {'Confirmed': True, 'Maintenance': {
        'Action': 'ConfigureBackupSchedule', 'InstanceId': state['InstanceId'], 'ExpectedRevision': state['Revision'],
        'Schedule': {'Enabled': enabled, 'IntervalHours': 1, 'KeepLast': 3, 'AllowDowntime': True}}})


def healthy():
    try:
        with opener.open(address + '/healthz', timeout=1) as response:
            return response.status == 200
    except OSError:
        return False


def stop(process):
    if process and process.poll() is None:
        process.terminate()
        process.wait(timeout=20)


def sql(state, statement, socket=None):
    directory = socket or '/run/postgresql/rk' + uuid.UUID(state['InstanceId']).hex
    return subprocess.check_output(['runuser', '-u', 'postgres', '--', 'psql', '-XqAtw',
        '-v', 'ON_ERROR_STOP=1', '-h', str(directory), '-p', str(state['Port']), '-d', 'postgres'],
        text=True, input=statement).strip()


def prove_copy(state, record):
    source = uuid.UUID(state['InstanceId']).hex
    backup = uuid.UUID(record['Id']).hex
    path = Path('/var/lib/relaxkonos/postgresql-control/backups') / source / backup
    assert hashlib.sha256((path / 'manifest.json').read_bytes()).hexdigest().upper() == record['ManifestHash']
    # Change only the disposable source after backup to distinguish it from the recovered copy.
    sql(state, 'UPDATE db07_offline_sample SET value=99; REVOKE SELECT ON db07_offline_sample FROM pg_monitor;')
    check = "SELECT value, has_table_privilege('pg_monitor','db07_offline_sample','SELECT') FROM db07_offline_sample;"
    assert sql(state, check) == '99|f'
    major = int(sql(state, 'SHOW server_version_num;')) // 10000
    config_path = sql(state, 'SHOW config_file;')
    assert config_path == f'/etc/postgresql/{major}/rk{source}/postgresql.conf'
    ctl = f'/usr/lib/postgresql/{major}/bin/pg_ctl'
    with tempfile.TemporaryDirectory(dir='/var/lib/postgresql', prefix='db07-') as folder:
        target = Path(folder) / 'copy'
        postgres = pwd.getpwnam('postgres')
        os.chown(folder, postgres.pw_uid, postgres.pw_gid)
        subprocess.run(['cp', '-a', '--reflink=auto', path / 'data', target], check=True)
        command = ['runuser', '-u', 'postgres', '--', ctl, '-D', target, '-w']
        options = (f"-c config_file={config_path} -c data_directory={target} -c listen_addresses='' "
                   f"-c unix_socket_directories={folder} -c external_pid_file={folder}/trial.pid")
        subprocess.run([*command, '-l', folder + '/trial.log', '-o', options, 'start'], check=True)
        try:
            assert sql(state, 'SHOW data_directory;', folder) == str(target)
            assert not sql(state, 'SHOW listen_addresses;', folder)
            assert sql(state, check, folder) == '28|t'
            assert sql(state, check) == '99|f'
        finally:
            subprocess.run([*command, '-m', 'fast', 'stop'], check=True)
    print('PASS isolated restore has original row and grant while source has changed')


def check():
    assert not healthy() and not data.exists()
    assert not Path('/run/relaxkonos/privileged.sock').exists()
    subprocess.run(['useradd', '-r', '-U', '-M', account], check=True)
    user = pwd.getpwnam(account)
    data.mkdir(mode=0o700)
    os.chown(data, user.pw_uid, user.pw_gid)
    config = Path('/etc/relaxkonos/privileged-helper.json')
    config.parent.mkdir(mode=0o755, exist_ok=True)
    socket = '/run/relaxkonos/privileged.sock'
    with config.open('x') as stream:
        os.fchmod(stream.fileno(), 0o600)
        json.dump(dict(socketPath=socket, socketGroupId=user.pw_gid, allowedUids=[user.pw_uid],
                       maximumConcurrentRequests=8), stream)
    Path(socket).parent.mkdir(mode=0o750, exist_ok=True)
    environment = dict(PATH=os.environ['PATH'], HOME=str(data), DOTNET_ENVIRONMENT='Production',
        Server__Mode='system', Identity__LinuxPamTransport='helper', Privileges__Backend='helper',
        PrivilegedHelper__SocketPath=socket, Storage__Provider='sqlite', Storage__DatabasePath=str(data/'identity.db'),
        Observability__LogDirectory=str(data/'logs'), Observability__AuditDatabasePath=str(data/'audit.db'),
        Observability__InstanceId=str(uuid.uuid4()), Observability__AuditHmacKey=base64.b64encode(secrets.token_bytes(32)).decode(),
        GuardianAgent__Enabled='false', ASPNETCORE_URLS=address, Certificate__StorageRoot=str(data/'certificates'))
    for module in ('Terminal', 'Firewall', 'SystemPerformance', 'Git', 'Tailscale', 'Docker', 'WebServer'):
        environment[f'Modules__{module}__Enabled'] = 'false'
    core_environment = dict(environment, Jwt__Secret=secrets.token_hex(48))
    settings = dict(user=user.pw_uid, group=user.pw_gid, extra_groups=[], cwd=server)
    executable = str(server/'RelaxKonOS.Server')

    def start_core():
        process = subprocess.Popen([executable], **settings, env=core_environment, stdout=log, stderr=log)
        for _ in range(160):
            if healthy():
                return process
            if process.poll() is not None:
                break
            time.sleep(.25)
        stop(process)
        raise RuntimeError('Core readiness failed')

    def once(expected):
        result = subprocess.run([executable, 'postgresql-backup-once'], env=environment, **settings,
                                stdout=subprocess.PIPE, stderr=log, timeout=180)
        log.write(result.stdout)
        assert result.returncode == 0 and expected.encode() in result.stdout.splitlines(), (expected, result.returncode)
        print('PASS', expected, flush=True)

    core = None
    granted = False
    initial = request()
    assert not (initial.get('BackupSchedule') or {}).get('Enabled')
    with open('/var/log/db07-acceptance.log', 'xb', buffering=0) as log:
        os.fchmod(log.fileno(), 0o600)
        daemon = subprocess.Popen([helper, '--linux-service', '--config', config], stdout=log, stderr=log)
        try:
            for _ in range(80):
                if Path(socket).is_socket():
                    break
                time.sleep(.1)
            assert Path(socket).is_socket()
            core = start_core()
            once('database.backup_owner_busy')
            stop(core)
            assert not healthy()
            sql(initial, 'CREATE TABLE db07_offline_sample(value int); INSERT INTO db07_offline_sample VALUES (28); '
                         'GRANT SELECT ON db07_offline_sample TO pg_monitor;')
            before = configure(True)
            granted = True
            once('database.backup_verified')
            assert not healthy()
            after = request()
            policy = after['BackupSchedule']
            assert after['Running'] and after['ConnectionVerified']
            assert policy['LastOutcome'] == 'database.backup_schedule_verified'
            assert policy['LastOperationId'] != before['BackupSchedule']['LastOperationId']
            copies = [b for b in after['Backups'] if b['Id'] == policy['LastOperationId']]
            assert len(copies) == 1 and copies[0]['Automatic'] and copies[0]['RestoreVerified']
            once('database.backup_not_due')
            assert request()['Revision'] == after['Revision'] and not healthy()
            prove_copy(after, copies[0])
            core = start_core()
            with sqlite3.connect('file:' + str(data/'identity.db') + '?mode=ro', uri=True) as db:
                row = db.execute('select OperationId, State, ManifestDigest from db_backup_claims').fetchall()
                assert row == [(policy['LastOperationId'].upper(), 'Completed', copies[0]['ManifestHash'])]
            assert request()['Revision'] == after['Revision']
            print('PASS Helper manifest matches reopened SQLite claim, verified restart and no duplicate')
        finally:
            stop(core)
            stop(daemon)
            if granted:
                assert not configure(False)['BackupSchedule']['Enabled']


if __name__ == '__main__':
    check()
