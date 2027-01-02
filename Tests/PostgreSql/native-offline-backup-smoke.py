"""Run inside an isolated DB-02 fixture with a running managed instance and a fresh release payload."""
import base64
from contextlib import closing
from datetime import datetime
import json
import hashlib
import tempfile
import os
from pathlib import Path
import pwd
import re
import secrets
import sqlite3
import subprocess
import sys
import time
import urllib.request
import uuid

if not __debug__:
    raise RuntimeError('DB-02 fixture checks require Python assertions')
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


def configure(enabled, keep=3):
    state = request()
    assert state['Running'] and state['ConnectionVerified'] and state['PendingOperationId'] is None
    return request('PostgreSqlExecute', {'Confirmed': True, 'Maintenance': {
        'Action': 'ConfigureBackupSchedule', 'InstanceId': state['InstanceId'], 'ExpectedRevision': state['Revision'],
        'Schedule': {'Enabled': enabled, 'IntervalHours': 1, 'KeepLast': keep, 'AllowDowntime': True}}})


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


def exact_due_ticks(utc):
    # datetime truncates the seventh fractional digit emitted by DateTimeOffset.
    match = re.fullmatch(r"(.*T[0-9]{2}:[0-9]{2}:[0-9]{2})(?:[.]([0-9]{1,7}))?(?:Z|[+]00:00)", utc)
    assert match
    seconds = datetime.fromisoformat(match[1]) - datetime.min
    return (seconds.days * 86400 + seconds.seconds) * 10_000_000 + int((match[2] or "").ljust(7, "0"))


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
    assert sql(state, 'SHOW config_file;') == f'/etc/postgresql/{major}/rk{source}/postgresql.conf'
    trial(state, path, record['ManifestHash'], major)
    assert sql(state, check) == '99|f'
    print('PASS restored backup has original row and grant while source has changed')


def trial(state, path, digest, major):
    raw = (path / 'manifest.json').read_bytes()
    assert hashlib.sha256(raw).hexdigest().upper() == digest
    manifest = json.loads(raw)
    assert uuid.UUID(manifest['Instance']) == uuid.UUID(state['InstanceId'])
    assert manifest['Snapshot']['Port'] == state['Port']
    assert uuid.UUID(manifest['Snapshot']['Pending']['Id']).hex == path.name
    assert subprocess.check_output(['dpkg-query', '-W', '-f=${Version}', f'postgresql-{major}'],
                                   text=True) == manifest['Version']
    ctl = f'/usr/lib/postgresql/{major}/bin/pg_ctl'
    check = "SELECT value, has_table_privilege('pg_monitor','db07_offline_sample','SELECT') FROM db07_offline_sample;"
    with tempfile.TemporaryDirectory(dir='/var/lib/postgresql', prefix='db07-') as folder:
        target = Path(folder) / 'data'
        postgres = pwd.getpwnam('postgres')
        os.chown(folder, postgres.pw_uid, postgres.pw_gid)
        config = Path(folder) / 'config'
        for destination, field in ((target, 'Files'), (config, 'ConfigurationFiles')):
            source = path / destination.name
            assert source.is_dir() and not source.is_symlink()
            subprocess.run(['cp', '-a', '--reflink=auto', source, destination], check=True)
            observed = {}
            for item in destination.rglob('*'):
                assert not item.is_symlink()
                if not item.is_dir():
                    assert item.is_file()
                    with item.open('rb') as stream:
                        observed[str(item.relative_to(destination))] = hashlib.file_digest(stream, 'sha256').hexdigest().upper()
            assert observed == manifest[field]
        subprocess.run(['runuser', '-u', 'postgres', '--', f'/usr/lib/postgresql/{major}/bin/pg_checksums',
                        '--check', '-D', target], check=True, stdout=subprocess.DEVNULL)
        command = ['runuser', '-u', 'postgres', '--', ctl, '-D', target, '-w']
        options = (f"-c config_file={config}/postgresql.conf -c data_directory={target} -c listen_addresses='' "
                   f"-c hba_file={config}/pg_hba.conf -c ident_file={config}/pg_ident.conf -c ssl=off "
                   f"-c unix_socket_directories={folder} -c unix_socket_permissions=0700 -c external_pid_file={folder}/trial.pid")
        subprocess.run([*command, '-l', folder + '/trial.log', '-o', options, 'start'], check=True)
        try:
            assert sql(state, 'SHOW data_directory;', folder) == str(target)
            assert not sql(state, 'SHOW listen_addresses;', folder)
            assert sql(state, 'SHOW unix_socket_directories;', folder) == folder
            assert sql(state, 'SHOW ssl;', folder) == 'off'
            for key, file in (('config_file', 'postgresql.conf'), ('hba_file', 'pg_hba.conf'), ('ident_file', 'pg_ident.conf')):
                assert sql(state, f'SHOW {key};', folder) == str(config / file)
            assert sql(state, check, folder) == '28|t'
        finally:
            subprocess.run([*command, '-m', 'fast', 'stop'], check=True)
    print('PASS exact package, both file sets, checksums, private paths, no TCP, original row and SELECT')


def backup_receipts(native, count, executor):
    automatic = {b['Id'].upper(): b['ManifestHash'] for b in native['Backups']
                 if b['Automatic'] and b['RestoreVerified']}
    assert len(automatic) == count
    with closing(sqlite3.connect((data/'identity.db').as_uri() + '?mode=ro', uri=True)) as db:
        rows = db.execute('SELECT OperationId,State,ManifestDigest FROM db_backup_claims').fetchall()
        assert len(rows) == count and all(state == 'Completed' and automatic[op] == digest
                                          for op, state, digest in rows)
        assert db.execute('SELECT InstanceId,OperationId,ExecutorId FROM db_backup_executors').fetchall() == [
            (native['InstanceId'].upper(), native['BackupSchedule']['LastOperationId'].upper(), executor)]
    return set(automatic)


def interrupt_before_settlement(core, schedule, before):
    # Kill only our child and only inside the window between two independent durable writes.
    until = time.monotonic() + 180
    while time.monotonic() < until:
        assert core.poll() is None
        with closing(sqlite3.connect((data/'identity.db').as_uri() + '?mode=ro', uri=True)) as db:
            pending = db.execute("""SELECT c.OperationId FROM db_backup_claims c
                JOIN db_backup_executors e ON c.OperationId=e.OperationId AND c.InstanceId=e.InstanceId
                WHERE c.ScheduleId=? AND c.State='Pending' AND c.ManifestDigest IS NULL
                AND e.ExecutorId='postgresql.core'""", (schedule.upper(),)).fetchall()
        if pending:
            (operation,), = pending
            assert operation not in before
            queue = json.loads((data/'installation-operations.json').read_bytes())
            if any(e['operation']['operationId'].upper() == operation and
                   e['operation']['service'] == 'PostgreSqlBackupAutomation' and
                   e['operation']['state'] == 'Succeeded' for e in queue['entries']):
                core.kill()
                assert core.wait(timeout=15) == -9
                with closing(sqlite3.connect((data/'identity.db').as_uri() + '?mode=ro', uri=True)) as db:
                    assert db.execute("SELECT OperationId FROM db_backup_claims WHERE State='Pending'").fetchall() == pending
                print('PASS Core stopped after queue success with pending operation', operation, flush=True)
                return operation
        time.sleep(.2)
    raise AssertionError('Did not observe the pending settlement window')


def check(handoff=False, interrupt=False):
    assert not healthy() and data.exists() == interrupt and not data.is_symlink()
    assert not Path('/run/relaxkonos/privileged.sock').exists()
    if not interrupt:
        subprocess.run(['useradd', '-r', '-U', '-M', account], check=True)
    user = pwd.getpwnam(account)
    if interrupt:
        assert {p.name for p in Path('/sys/class/net').iterdir()} == {'lo'}
        assert data.stat().st_uid == user.pw_uid and user.pw_uid != 0
    else:
        data.mkdir(mode=0o700)
        os.chown(data, user.pw_uid, user.pw_gid)
    config = Path('/etc/relaxkonos/privileged-helper.json')
    config.parent.mkdir(mode=0o755, exist_ok=True)
    socket = '/run/relaxkonos/privileged.sock'
    helper_config = dict(socketPath=socket, socketGroupId=user.pw_gid, allowedUids=[user.pw_uid],
                         maximumConcurrentRequests=8)
    if interrupt:
        assert not config.is_symlink() and config.stat().st_uid == 0 and config.stat().st_mode & 0o777 == 0o600
        assert json.loads(config.read_text()) == helper_config
    else:
        with config.open('x') as stream:
            os.fchmod(stream.fileno(), 0o600)
            json.dump(helper_config, stream)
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

    def once(expected, code=0, transfer=None):
        result = subprocess.run([executable, 'postgresql-backup-once'], env=environment, **settings,
                                stdout=subprocess.PIPE, stderr=log, timeout=180)
        log.write(result.stdout)
        assert result.returncode == code and expected.encode() in result.stdout.splitlines(), (expected, result.returncode)
        markers = [line for line in result.stdout.splitlines() if line.startswith(b'database.backup_handoff_')]
        assert markers == ([transfer.encode()] if transfer else [])
        print('PASS', expected, transfer or '', flush=True)

    core = None
    granted = False
    initial = request()
    assert not (initial.get('BackupSchedule') or {}).get('Enabled')
    log_file = '/var/log/db07-interrupt.log' if interrupt else '/var/log/db07-acceptance.log'
    with open(log_file, 'xb', buffering=0) as log:
        os.fchmod(log.fileno(), 0o600)
        daemon = subprocess.Popen([helper, '--linux-service', '--config', config], stdout=log, stderr=log)
        try:
            for _ in range(80):
                if Path(socket).is_socket():
                    break
                time.sleep(.1)
            assert Path(socket).is_socket()
            if interrupt:
                assert initial['Running'] and initial['ConnectionVerified'] and not initial['PendingOperationId']
                assert initial['BackupSchedule']['Enabled'] is False
                assert sql(initial, 'SELECT value FROM db07_offline_sample;') == '99'
                before = backup_receipts(initial, 3, 'postgresql.offline')
                granted = True
                policy = configure(True, keep=4)['BackupSchedule']
                core = start_core()
                operation = interrupt_before_settlement(core, policy['Id'], before)
                assert not healthy()
                committed = request()
                assert committed['BackupSchedule']['LastOperationId'].upper() == operation
                assert committed['BackupSchedule']['LastOutcome'] == 'database.backup_schedule_verified'
                for _ in range(2):
                    once('database.backup_not_due')
                    after = request()
                    assert after['Revision'] == committed['Revision'] and after['Backups'] == committed['Backups']
                    assert backup_receipts(after, 4, 'postgresql.core') == before | {operation}
                core = start_core()
                once('database.backup_owner_busy')
                assert backup_receipts(request(), 4, 'postgresql.core') == before | {operation}
                assert Path(log.name).read_bytes().splitlines().count(b'database.backup_handoff_core') == 1
                print('PASS offline settlement after Core termination, no new claim or owner change on replay and restart')
                return
            core = start_core()
            once('database.backup_owner_busy')
            stop(core)
            assert not healthy()
            sql(initial, 'CREATE TABLE db07_offline_sample(value int); INSERT INTO db07_offline_sample VALUES (28); '
                         'GRANT SELECT ON db07_offline_sample TO pg_monitor;')
            # Let the released worker provision its own claim table without a due backup.
            disabled = configure(False)['BackupSchedule']
            assert not disabled['Enabled']
            once('database.backup_not_due')
            before = configure(True)
            granted = True
            schedule = before['BackupSchedule']
            due = int(datetime.fromisoformat(schedule['NextDueAt'].replace('Z', '+00:00')).timestamp())
            source = before['InstanceId'].upper()
            database = 'file:' + str(data/'identity.db') + '?mode=rw'
            columns = 'ScheduleId, InstanceId, DueAtUtc, OperationId, State, ManifestDigest'
            for policy_id, state, digest in [(schedule['Id'], 'Pending', None), (disabled['Id'], 'Completed', 'Z' * 64)]:
                op = str(uuid.uuid4()).upper()
                synthetic = (policy_id.upper(), source, due - 3600, op, state, digest)
                with closing(sqlite3.connect(database, uri=True)) as db, db:
                    assert db.execute('SELECT count(*) FROM db_backup_claims').fetchone() == (0,)
                    db.execute(f'INSERT INTO db_backup_claims ({columns}) VALUES (?,?,?,?,?,?)', synthetic)
                once('database.backup_unverified', 75)
                held = request()
                assert not healthy() and held['Revision'] == before['Revision'] and held['Running']
                assert held['BackupSchedule'] == schedule and held['Backups'] == before['Backups']
                assert held['PendingOperationId'] is None
                with closing(sqlite3.connect(database, uri=True)) as db, db:
                    assert db.execute(f'SELECT {columns} FROM db_backup_claims').fetchall() == [synthetic]
                    deleted = db.execute('DELETE FROM db_backup_claims WHERE OperationId=?', (op,))
                    assert deleted.rowcount == 1
                print('PASS earlier ' + state + ' claim blocked dispatch without changing grant, database or claims')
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
                assert db.execute('SELECT InstanceId,OperationId,ExecutorId FROM db_backup_executors').fetchall() == [
                    (source, row[0][0], 'postgresql.offline')]
                assert db.execute('SELECT DueAtUtcTicks FROM db_backup_executors').fetchall() == [
                    (exact_due_ticks(schedule['NextDueAt']),)]
            assert request()['Revision'] == after['Revision']
            print('PASS Helper manifest matches reopened SQLite claim, verified restart and no duplicate')
            if handoff:
                def verify_owner(expected, executor, count):
                    native = request()
                    latest = native['BackupSchedule']
                    assert latest['Id'] == expected['Id'] and latest['NextDueAt'] != expected['NextDueAt']
                    assert latest['LastOutcome'] == 'database.backup_schedule_verified'
                    assert native['Running'] and native['ConnectionVerified'] and not native['PendingOperationId']
                    backup_receipts(native, count, executor)
                    with closing(sqlite3.connect(database.replace('mode=rw', 'mode=ro'), uri=True)) as db:
                        assert db.execute('SELECT DueAtUtcTicks FROM db_backup_executors WHERE OperationId=?',
                                          (latest['LastOperationId'].upper(),)).fetchall() == [
                            (exact_due_ticks(expected['NextDueAt']),)]
                    assert sql(native, 'SELECT value FROM db07_offline_sample;') == '99'
                    print('PASS', executor, 'verified manifests', count, 'last operation', latest['LastOperationId'], flush=True)

                # Replace the authorized policy so each executor gets a real due slot without changing the clock.
                stop(core)
                online = configure(True)['BackupSchedule']
                assert online['Id'] != policy['Id']
                core = start_core()
                once('database.backup_owner_busy')
                until = time.monotonic() + 210
                while time.monotonic() < until:
                    assert healthy() and core.poll() is None
                    with closing(sqlite3.connect(database.replace('mode=rw', 'mode=ro'), uri=True)) as db:
                        found = db.execute('SELECT State FROM db_backup_claims WHERE ScheduleId=?',
                                           (online['Id'].upper(),)).fetchall()
                    if found == [('Completed',)]:
                        break
                    assert found in ([], [('Pending',)]), found
                    time.sleep(1)
                else:
                    raise AssertionError('Core failed to complete its scheduled backup')
                assert Path(log.name).read_bytes().splitlines().count(b'database.backup_handoff_core') == 1
                verify_owner(online, 'postgresql.core', 2)
                stop(core)
                prior = request()['BackupSchedule']['LastOperationId'].upper()
                ticks = exact_due_ticks(online['NextDueAt'])
                offline = configure(True)['BackupSchedule']
                assert offline['Id'] != online['Id']

                def change_owner_time(expected, replacement):
                    with closing(sqlite3.connect(database, uri=True)) as db, db:
                        changed = db.execute("""UPDATE db_backup_executors SET DueAtUtcTicks=?
                            WHERE InstanceId=? AND OperationId=? AND ExecutorId='postgresql.core' AND DueAtUtcTicks=?""",
                                             (replacement, source, prior, expected))
                        assert changed.rowcount == 1

                change_owner_time(ticks, ticks + 10_000_000)
                try:
                    once('database.backup_unverified', 75)
                    unchanged = request()
                    assert unchanged['BackupSchedule'] == offline and unchanged['Running']
                    assert unchanged['PendingOperationId'] is None
                    with closing(sqlite3.connect(database.replace('mode=rw', 'mode=ro'), uri=True)) as db:
                        assert db.execute('SELECT count(*) FROM db_backup_claims').fetchone() == (2,)
                finally:
                    change_owner_time(ticks + 10_000_000, ticks)
                print('PASS prior Core slot drift blocked offline takeover without dispatch')
                once('database.backup_verified', transfer='database.backup_handoff_offline')
                once('database.backup_not_due')
                verify_owner(offline, 'postgresql.offline', 3)
                core = start_core()
                once('database.backup_owner_busy')
                verify_owner(offline, 'postgresql.offline', 3)
                print('PASS offline to Core and back, no transfer on replay or restart')
        finally:
            stop(core)
            stop(daemon)
            if granted:
                assert not configure(False)['BackupSchedule']['Enabled']


def exercise_restore(state, backup):
    # Only after both trials. This replaces the contents of the disposable source.
    root = (Path('/var/lib/relaxkonos/postgresql-control/backups') /
            uuid.UUID(state['InstanceId']).hex / uuid.UUID(backup['Id']).hex)
    check = "SELECT value, has_table_privilege('pg_monitor','db07_offline_sample','SELECT') FROM db07_offline_sample;"
    if sql(state, check) == '28|t':
        # A resumed trial may have already restored this disposable sample.
        sql(state, 'UPDATE db07_offline_sample SET value=99; REVOKE SELECT ON db07_offline_sample FROM pg_monitor;')
    assert sql(state, check) == '99|f'
    command = {'Confirmed': True, 'Maintenance': {'Action': 'Restore', 'InstanceId': state['InstanceId'],
               'ExpectedRevision': state['Revision'], 'BackupId': backup['Id']}}
    for name in ('config/pg_hba.conf', 'data/postgresql.auto.conf', 'manifest.json'):
        file = root / name
        assert file.resolve(strict=True) == file and file.is_file() and file.stat().st_nlink == 1
        original = file.read_bytes()
        try:
            file.write_bytes(original + b' ')
            operation = dict(operation='PostgreSqlExecute', operationId=str(uuid.uuid4()), postgreSql=command)
            result = json.loads(subprocess.check_output([tool, 'helper-stdin'], input=json.dumps(operation).encode()))
            assert not result['success'] and result['error'] == 'database.backup_changed', result.get('error')
        finally:
            file.write_bytes(original)
        observed = request()
        assert observed['Running'] and not observed['PendingOperationId'] and observed['Revision'] == state['Revision']
        assert sql(state, check) == '99|f'
    print('PASS three changed backup files rejected before dispatch and source remained available')
    verify_restore(state, request('PostgreSqlExecute', command))


def verify_restore(state, restored):
    check = "SELECT value, has_table_privilege('pg_monitor','db07_offline_sample','SELECT') FROM db07_offline_sample;"
    assert not restored['PendingOperationId'] and not restored['BackupSchedule']['Enabled']
    if not restored['Running']:
        restored = request('PostgreSqlExecute', {'Confirmed': True, 'Command': {'Action': 'Start',
            'InstanceId': state['InstanceId'], 'ExpectedRevision': restored['Revision'], 'Port': state['Port']}})
    assert restored['ConnectionVerified'] and not restored['BackupSchedule']['Enabled']
    assert sql(restored, check) == '28|t'
    print('PASS Helper restored exact automatic backup and kept the schedule revoked')


def resume_restore():
    ledger = Path('/var/lib/relaxkonos/postgresql-control/state.json')
    raw = ledger.read_bytes()
    pending = json.loads(raw)['Pending']
    assert pending['Phase'] == 'RestoreDispatched' and pending['Request']['Maintenance']['Action'] == 'Restore'
    state = request()
    assert state['PendingOperationId'] == pending['Id'] and not state['Running']
    assert not state['BackupSchedule']['Enabled']
    options = {'Confirmed': True, 'RecoverOperationId': pending['Id']}
    operation = uuid.UUID(pending['Id']).hex
    parent = Path('/var/lib/relaxkonos/databases') / uuid.UUID(state['InstanceId']).hex
    staged, source, prior = parent / ('restore-' + operation), parent / 'data', parent / ('before-restore-' + operation)
    assert parent.resolve(strict=True) == parent and not prior.exists()
    assert all(p.is_dir() and not p.is_symlink() for p in (source, staged))
    marker = Path('/etc/systemd/system') / ('postgresql@18-rk' + uuid.UUID(state['InstanceId']).hex + '.service')

    def refused(code):
        message = dict(operation='PostgreSqlRecover', operationId=str(uuid.uuid4()), postgreSql=options)
        result = json.loads(subprocess.check_output([tool, 'helper-stdin'], input=json.dumps(message).encode()))
        assert not result['success'] and result['error'] == code, result.get('error')
        assert marker.readlink() == Path('/dev/null') and ledger.read_bytes() == raw
        assert staged.is_dir() and source.is_dir() and not request()['Running']

    filesystem = subprocess.check_output(['stat', '-f', '-c', '%T', parent], text=True).strip()
    if filesystem == 'overlayfs':
        refused('database.restore_storage_unsupported')
        print('PASS overlay refusal retained the original operation, isolation and both trees')
        return
    assert filesystem == 'tmpfs'
    for directory in (staged, source):
        probe = directory / 'db07-extra'
        with probe.open('xb') as file:
            file.write(b'unexpected')
        try:
            refused('database.restore_uncertain')
        finally:
            probe.unlink()
    prior.mkdir()
    try:
        refused('database.restore_uncertain')
    finally:
        prior.rmdir()
    print('PASS staged drift, source drift and ambiguous prior directory refused')
    result = request('PostgreSqlRecover', options)
    assert result['CommittedOperationId'] == pending['Id']
    assert not staged.exists() and not prior.exists() and not marker.is_symlink()
    verify_restore(state, result)
    replay = request('PostgreSqlRecover', options)
    assert replay['CommittedOperationId'] == pending['Id'] and replay['Running']
    assert len(replay['Backups']) == len(state['Backups']) and not replay['BackupSchedule']['Enabled']
    print('PASS original restore operation recovered and replay did not take another backup')


if __name__ == '__main__':
    if sys.argv[1:] in (['--trial-receipt'], ['--exercise-restore']):
        assert not healthy()
        state = request()
        assert not state['BackupSchedule']['Enabled'] and state['Running'] and not state['PendingOperationId']
        with sqlite3.connect('file:' + str(data/'identity.db') + '?mode=ro', uri=True) as db:
            (operation, digest), = db.execute(
                "select OperationId, ManifestDigest from db_backup_claims where State='Completed'").fetchall()
        backup, = [b for b in state['Backups'] if b['Id'].upper() == operation and b['Automatic'] and b['RestoreVerified']]
        assert backup['ManifestHash'] == digest
        if sys.argv[1] == '--exercise-restore':
            exercise_restore(state, backup)
            sys.exit(0)
        print(json.dumps(dict(InstanceId=uuid.UUID(state['InstanceId']).hex, Port=state['Port'],
                              BackupId=uuid.UUID(operation).hex, ManifestHash=digest)))
    elif sys.argv[1:] == ['--resume-restore']:
        resume_restore()
    elif sys.argv[1:] == ['--clean-root']:
        assert not Path('/var/lib/relaxkonos').exists() and not server.exists() and not helper.exists()
        assert not list(Path('/etc/postgresql').glob('*/*/postgresql.conf'))
        assert not subprocess.check_output(['pg_lsclusters', '-h'])
        assert {p.name for p in Path('/sys/class/net').iterdir()} == {'lo'}
        identity = json.load(sys.stdin)
        trial(identity, Path('/opt/db07-trial') / uuid.UUID(identity['BackupId']).hex, identity['ManifestHash'], 18)
        print('PASS clean root without source, Helper, Core or network')
    else:
        assert sys.argv[1:] in ([], ['--handoff'], ['--interrupt-after-handoff'])
        check(handoff=sys.argv[1:] == ['--handoff'], interrupt=sys.argv[1:] == ['--interrupt-after-handoff'])
