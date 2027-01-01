"""Run inside squid-systemd-live.py on a disposable private systemd boot only."""
import ctypes
import http.server
import select
import struct
import re
import sqlite3
import ssl
import threading
from contextlib import closing

assert subscription and {i[1] for i in socket.if_nameindex()} == {'lo'}
subprocess.run(['ip', 'address', 'add', '192.0.2.9/32', 'dev', 'lo'], check=True)
hits = {}
fetching = threading.Event()
release_fetch = threading.Event()
policy = Path('/etc/relaxkonos/subscription-refresh.json')


class Feed(http.server.BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_GET(self):
        hits[self.path] = n = hits.get(self.path, 0) + 1
        if self.path in ('/interrupt', '/withdraw') and n == 2:
            fetching.set()
            release_fetch.wait(35)
            return
        if self.path == '/race' and n == 2:
            race_file.write_text('# edited externally\n' + race_file.read_text())
        if self.path == '/revoked' and n == 2:
            policy.unlink()
        content = f"""mode: rule
proxies:
  - name: test-{n}
    type: socks5
    server: 127.0.0.1
    port: 19991
proxy-groups:
  - name: TEST
    type: select
    proxies: [test-{n}, DIRECT]
rules:
  - MATCH,DIRECT
""".encode()
        self.send_response(200)
        self.send_header('Content-Type', 'text/yaml')
        self.send_header('Content-Length', str(len(content)))
        self.end_headers()
        self.wfile.write(content)


source = http.server.ThreadingHTTPServer(('192.0.2.9', 18443), Feed)
tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
tls.load_cert_chain('/opt/feed.crt', '/opt/feed.key')
source.socket = tls.wrap_socket(source.socket, server_side=True)
threading.Thread(target=source.serve_forever, daemon=True).start()


def run(expected, code=0):
    result = subprocess.run([server/'RelaxKonOS.Server', 'subscription-refresh-once'], cwd=server,
                            env=env, user=1101, group=1101, extra_groups=[], stdout=subprocess.PIPE,
                            stderr=log, text=True, timeout=50)
    events = re.findall('proxy.subscription_schedule_[a-z_]+', result.stdout)
    assert result.returncode == code and (not expected or 'proxy.subscription_schedule_' + expected in events), (
        result.returncode, events)


def grant(*rows):
    policy.write_text(json.dumps([item['id'] for item in rows]))
    policy.chmod(0o644)


def target(row):
    return Path('/etc/relaxkonos/proxy/profiles') / (uuid.UUID(row['profileId']).hex + '.yaml')


def create(name):
    row = api('proxy/subscriptions', dict(name=name, url='https://feed.example.test:18443/' + name,
                                         downloadRoute='direct'), 201)
    assert not row['isActive'] and row['lastUpdatedAt'] and 'test-1' in target(row).read_text()
    return row


def offline():
    with socket.socket() as sock:
        assert sock.connect_ex(('127.0.0.1', 15514)) != 0


first, second, race, revoked = [create(name) for name in ('first', 'second', 'race', 'revoked')]
withdrawn = create('withdraw')
published = create('published')
validating = create('validating')
interrupted = create('interrupt')
untouched = target(interrupted).read_bytes()
race_file = target(race)
before = race_file.read_bytes()
original = target(revoked).read_bytes()
initial = dict(hits)
def reconcile(code, *args, phase='fetch'):
    result = subprocess.run([server/'RelaxKonOS.Server', 'subscription-reconcile-' + phase, *args], cwd=server,
                            env=env, user=1101, group=1101, extra_groups=[], stdout=subprocess.PIPE,
                            stderr=log, text=True, timeout=35)
    assert result.returncode == code, result.returncode
    assert (f'proxy.subscription_schedule_{phase}_closed' in result.stdout) == (code == 0)


run('not_configured')
reconcile(64)
reconcile(64, published['id'], 'invalid', phase='draft')
reconcile(75, published['id'], str(uuid.uuid4()), phase='draft')
reconcile(64, withdrawn['id'], 'invalid')
reconcile(64, withdrawn['id'], str(uuid.uuid4()), 'extra')
reconcile(75, withdrawn['id'], str(uuid.uuid4()))
grant(first)
policy.chmod(0o666)
run(None, 78)
grant(first)
run('owner_busy')
stop()
offline()
run('not_due')
assert hits == initial
check('real TLS import, inactive Mihomo drafts, absent/unsafe grants, Core ownership and due checks')
# Only advance fixture subscriptions, while the fixture Core is stopped.
with closing(sqlite3.connect(data/'identity.db')) as db:
    assert db.execute("UPDATE proxy_subscriptions SET last_updated_at='2024-01-01T00:00:00.0000000+00:00'").rowcount == 8
    db.commit()


def interrupt_fetch(row):
    grant(row)
    fetching.clear()
    release_fetch.clear()
    with subprocess.Popen([server/'RelaxKonOS.Server', 'subscription-refresh-once'], cwd=server,
                          env=env, user=1101, group=1101, extra_groups=[], stdout=log, stderr=log) as worker:
        try:
            assert fetching.wait(25)
            with closing(sqlite3.connect(data/'identity.db')) as db:
                op, who, state = db.execute('SELECT OperationId, ExecutorId, State FROM p4_task_claims WHERE TaskId=?',
                                            (row['id'].upper(),)).fetchone()
                assert (who, state) == ('mihomo.fetch.offline', 'Pending')
            worker.kill()
            assert worker.wait(timeout=5) == -9
            return op
        finally:
            release_fetch.set()


op = interrupt_fetch(interrupted)
run('failed', 75)
run('failed', 75)
assert hits['/interrupt'] == 2 and target(interrupted).read_bytes() == untouched
with closing(sqlite3.connect(data/'identity.db')) as db:
    assert db.execute('SELECT OperationId, State FROM p4_task_claims').fetchall() == [(op, 'Failed')]
    assert db.execute('SELECT COUNT(*) FROM proxy_subscriptions WHERE pending_draft_operation_id IS NOT NULL').fetchone() == (0,)
check('SIGKILL during HTTPS fetch, original slot failed once without replacing, activating or refetching')
prior = target(withdrawn).read_bytes()
aborted = interrupt_fetch(withdrawn)
reconcile(78, withdrawn['id'], aborted)
policy.unlink()
reconcile(75, withdrawn['id'], aborted, phase='draft')
reconcile(75, withdrawn['id'], op)
reconcile(75, first['id'], aborted)
reconcile(0, withdrawn['id'], aborted)
reconcile(75, withdrawn['id'], aborted)
with closing(sqlite3.connect(data/'identity.db')) as db:
    assert db.execute('SELECT State FROM p4_task_claims WHERE OperationId=?', (aborted,)).fetchone() == ('Failed',)
assert not policy.exists() and hits['/withdraw'] == 2 and target(withdrawn).read_bytes() == prior
check('revoked interrupted fetch closed by exact ID pair only, no reauthorization, download or file change')
# The final check must see revocation after downloading and staging the YAML.
# Watch only this private profile directory. No validator or service is mocked.
stream_fd = ctypes.CDLL(None, use_errno=True)
watch = stream_fd.inotify_init1(os.O_CLOEXEC)
assert watch >= 0
try:
    directory = target(validating).parent
    assert stream_fd.inotify_add_watch(watch, os.fsencode(directory), 0x8) >= 0  # IN_CLOSE_WRITE
    prior = target(validating).read_bytes()
    grant(validating)
    with subprocess.Popen([server/'RelaxKonOS.Server', 'subscription-refresh-once'], cwd=server,
                          env=env, user=1101, group=1101, extra_groups=[], stdout=log, stderr=log) as worker:
        assert select.select([watch], [], [], 25)[0]
        event = os.read(watch, 4096)
        _, mask, _, length = struct.unpack_from('iIII', event)
        stage_name = event[16:16+length].rstrip(b'\0')
        assert mask & 0x8 and re.fullmatch(b'[.]draft-[a-f0-9]{32}', stage_name)
        policy.unlink()
        assert worker.wait(timeout=25) == 75
    assert not (directory/os.fsdecode(stage_name)).exists()
    assert hits['/validating'] == 2 and target(validating).read_bytes() == prior
    with closing(sqlite3.connect(data/'identity.db')) as db:
        assert db.execute('SELECT ExecutorId, State FROM p4_task_claims WHERE TaskId=?',
                          (validating['id'].upper(),)).fetchall() == [('mihomo.fetch.offline', 'Failed')]
        assert db.execute('SELECT pending_draft_operation_id, last_draft_refresh_operation_id FROM proxy_subscriptions '
                          'WHERE subscription_id=?', (validating['id'],)).fetchall() == [(None, None)]
    check('withdrawal after HTTPS staging prevented writer promotion and preserved the previous draft')
finally:
    os.close(watch)

# Fail the state transition after the real rename. The receipt and slot must
# both roll back. Restart through the service without a third HTTPS request.
with closing(sqlite3.connect(data/'identity.db')) as db:
    db.executescript("""
        CREATE TRIGGER reject_slot_commit BEFORE UPDATE OF State ON p4_task_claims
        WHEN NEW.State='Completed' BEGIN SELECT RAISE(ABORT, 'private slot failure'); END;
    """)
grant(published)
run('pending', 75)
grant(first)
run('pending', 75)
replaced = target(first).read_bytes()
assert b'test-2' in replaced and hits['/first'] == 2
proof = """SELECT c.OperationId,c.State,s.pending_draft_operation_id,s.last_draft_refresh_operation_id
           FROM p4_task_claims c JOIN proxy_subscriptions s ON s.subscription_id=c.TaskId COLLATE NOCASE
           WHERE c.TaskId=? COLLATE NOCASE AND
           ((c.State='Pending' AND s.pending_draft_executor=c.ExecutorId AND s.pending_draft_slot=c.SlotUtc)
            OR (c.State='Completed' AND s.last_draft_executor=c.ExecutorId AND s.last_draft_slot=c.SlotUtc
                AND s.pending_draft_executor IS NULL AND s.pending_draft_slot IS NULL))"""
with closing(sqlite3.connect(data/'identity.db')) as db:
    (operation, state, intent, receipt), = db.execute(proof, (first['id'],)).fetchall()
    assert state == 'Pending' and intent == operation.lower() and receipt is None
    db.execute('DROP TRIGGER reject_slot_commit')
    db.commit()
    (writer, state, intent, receipt), = db.execute(proof, (published['id'],)).fetchall()
    assert state == 'Pending' and intent == writer.lower() and receipt is None
draft = target(published)
exact = draft.read_bytes()
assert b'test-2' in exact and hits['/published'] == 2
grant(published)
reconcile(78, published['id'], writer, phase='draft')
policy.unlink()
reconcile(75, published['id'], writer)
reconcile(75, published['id'], operation, phase='draft')
draft.write_bytes(exact + b'# external change\n')
reconcile(75, published['id'], writer, phase='draft')
assert draft.read_bytes() == exact + b'# external change\n'
draft.write_bytes(exact)
stage = draft.with_name('.draft-' + uuid.UUID(writer).hex)
stage.hardlink_to(draft)
reconcile(75, published['id'], writer, phase='draft')
assert stage.read_bytes() == draft.read_bytes() == exact
stage.unlink()
stage.symlink_to('missing-candidate')
reconcile(75, published['id'], writer, phase='draft')
assert stage.is_symlink()
stage.unlink()
before_proof = draft.stat()
reconcile(0, published['id'], writer, phase='draft')
reconcile(75, published['id'], writer, phase='draft')
assert not policy.exists() and hits['/published'] == 2 and draft.read_bytes() == exact
assert (draft.stat().st_ino, draft.stat().st_mtime_ns) == (before_proof.st_ino, before_proof.st_mtime_ns)
with closing(sqlite3.connect(data/'identity.db')) as db:
    assert db.execute(proof, (published['id'],)).fetchall() == [(writer, 'Completed', None, writer.lower())]
check('revoked published draft closed once without a grant, download, file edit or activation')
grant(first)
with open('/etc/relaxkonos/server.env', 'x') as stream:
    os.fchmod(stream.fileno(), 0o600)
    for key, value in env.items():
        assert '\n' not in value
        print(key + '=' + value, file=stream)
unit = 'relaxkonos-subscription-refresh.service'
assert (data/'module-management/host.lock').is_file() and policy.is_file()
# Keep the oneshot loaded so systemctl can inspect its result after exit.
subprocess.run(['systemctl', 'start', 'relaxkonos-subscription-refresh.timer'], check=True, timeout=30)
subprocess.run(['systemctl', 'start', unit], check=True, timeout=50)
result = subprocess.check_output(['systemctl', 'show', unit, '-p', 'Result,ConditionResult,ExecMainStatus'], text=True)
assert hits['/first'] == 2, result
assert set(result.splitlines()) == {'Result=success', 'ConditionResult=yes', 'ExecMainStatus=0'}, result
offline()
updated = target(first).read_bytes()
assert updated == replaced
with closing(sqlite3.connect(data/'identity.db')) as db:
    assert db.execute(proof, (first['id'],)).fetchall() == [(operation, 'Completed', None, operation.lower())]
check('slot failure rolled back the receipt, service settled the original operation without another fetch')
assert hits['/first'] == 2 and b'test-2' in updated and b'test-1' not in updated
run('already_completed')
assert hits['/first'] == 2 and updated == target(first).read_bytes()
check('Core stopped, offline refresh committed and same UTC slot skipped without another request')
grant(race, revoked)
run('failed', 75)
assert race_file.read_bytes() == b'# edited externally\n' + before
assert not policy.exists() and target(revoked).read_bytes() == original
assert hits['/race'] == hits['/revoked'] == 2
check('manual draft edit and grant revocation during download each prevent replacement')
grant(first, second)
processes = start()
for _ in range(140):
    if b'test-2' in target(second).read_bytes():
        break
    time.sleep(.1)
else:
    print(re.findall('proxy.subscription_schedule_[a-z_]+', Path('/opt/private.log').read_text(errors='replace')))
    raise AssertionError('online worker')
for row in [first, second, published]:
    assert 'test-2' in api('proxy/subscriptions/' + row['id'] + '/content')['content']
stop()
with closing(sqlite3.connect(data/'identity.db')) as db:
    claims = {task.lower(): (who, state) for task, who, state in db.execute(
        'SELECT TaskId, ExecutorId, State FROM p4_task_claims')}
    assert claims == {published['id']: ('mihomo.draft.offline', 'Completed'),
                      first['id']: ('mihomo.draft.offline', 'Completed'),
                      second['id']: ('mihomo.draft.core', 'Completed'),
                      race['id']: ('mihomo.fetch.offline', 'Failed'),
                      revoked['id']: ('mihomo.fetch.offline', 'Failed'),
                      validating['id']: ('mihomo.fetch.offline', 'Failed'),
                      withdrawn['id']: ('mihomo.fetch.offline', 'Failed'),
                      interrupted['id']: ('mihomo.fetch.offline', 'Failed')}, list(claims.values())
run('already_completed')
processes = start()
assert all(not row['isActive'] for row in api('proxy/subscriptions'))
assert hits == {path: 2 for path in initial}
check('online worker took second grant, both persisted across restart without activation or replay')
# Move only the two settled fixture slots back one hour. Keep the operation IDs,
# draft files and receipts intact. Neither the host clock nor its database changes.
stop()
offline()
subprocess.run(['systemctl', 'stop', 'relaxkonos-subscription-refresh.timer'], check=True, timeout=20)
def history(db, row):
    return db.execute('SELECT SlotUtc, OperationId, ExecutorId, State FROM p4_task_claims '
                      'WHERE TaskId=? COLLATE NOCASE ORDER BY SlotUtc', (row['id'],)).fetchall()


old = {}
with closing(sqlite3.connect(data/'identity.db')) as db:
    for row in (first, second):
        assert db.execute("UPDATE p4_task_claims SET SlotUtc=SlotUtc-3600 "
                          "WHERE TaskId=? COLLATE NOCASE AND State='Completed'", (row['id'],)).rowcount == 1
        assert db.execute("UPDATE proxy_subscriptions SET last_draft_slot=last_draft_slot-3600,last_updated_at='2024-01-01T00:00:00.0000000+00:00' "
                          "WHERE subscription_id=?", (row['id'],)).rowcount == 1
        old[row['id']], = history(db, row)
    db.commit()

grant(second)
run('handoff_offline')
run('already_completed')
assert hits['/second'] == 3 and hits['/first'] == 2
grant(first, second)
processes = start()
for _ in range(180):
    with closing(sqlite3.connect(data/'identity.db')) as db:
        if len(history(db, first)) == 2 and history(db, first)[-1][-1] == 'Completed':
            break
    time.sleep(.1)
else:
    raise AssertionError('Core did not take the next slot')
assert b'proxy.subscription_schedule_handoff_core' in Path('/opt/private.log').read_bytes()
run('owner_busy')
for row, owner in ((first, 'mihomo.draft.core'), (second, 'mihomo.draft.offline')):
    with closing(sqlite3.connect(data/'identity.db')) as db:
        previous, current = history(db, row)
        assert previous == old[row['id']] and current[0] > previous[0] and current[1] != previous[1]
        assert current[2:] == (owner, 'Completed')
        assert db.execute('SELECT pending_draft_operation_id,last_draft_refresh_operation_id,last_draft_slot,last_draft_executor '
                          'FROM proxy_subscriptions WHERE subscription_id=?', (row['id'],)).fetchone() == (
                              None, current[1].lower(), current[0], owner)
    assert 'test-3' in api('proxy/subscriptions/' + row['id'] + '/content')['content']
stop()
run('already_completed')
processes = start()
assert all(not row['isActive'] for row in api('proxy/subscriptions'))
assert hits == {path: 3 if path in ('/first', '/second') else 2 for path in initial}
check('Core to offline and offline to Core with distinct UTC claims, original receipts and no extra downloads')
source.shutdown()
source.server_close()
