"""Only executed by squid-systemd-live.py in a fresh private systemd boot."""
import datetime
import hashlib
import sqlite3

assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {i[1] for i in socket.if_nameindex()} == {'lo'}
assert not Path('/run/docker.sock').exists()
sources = {
    'deployment.operation_failed': data/'application-deployments/operations.json',
    'docker.operation_failed': data/'docker-compose/stack-operations.json',
}
db = data/'event-alerts.db'


def read_rows():
    rows = [item for item in api('event-alerts/events')['items'] if item['type'] in sources]
    assert 'fixture-private-diagnostic' not in json.dumps(rows) and 'terminal-alerts' not in json.dumps(rows)
    assert all(not row.get('evidence') for row in rows)
    return rows


assert read_rows() == [] and db.is_file()
stop()
assert all(proc.poll() is not None for proc in processes)
# The offline fixture uses the production stores. Place its synthetic completions after this host's baseline.
expected = {}
first = set()
blocked = set()
for kind, path in sources.items():
    ledger = json.loads((Path('/opt')/path.name).read_bytes())
    assert not path.exists()
    path.parent.mkdir(mode=0o700, exist_ok=True)
    os.chown(path.parent, 1101, 1101)
    for entry in ledger['entries']:
        op = entry['operation']
        assert op.get('projectName', op.get('applicationName')) == 'terminal-alerts'
        state = op['state'].lower()
        assert state in ('failed', 'partialfailed', 'cancelled', 'interrupted', 'succeeded')
        op['createdAt'] = datetime.datetime.now(datetime.timezone.utc).isoformat()
        time.sleep(.01)
        op['completedAt'] = datetime.datetime.now(datetime.timezone.utc).isoformat()
        if state in ('cancelled', 'interrupted'):
            continue
        identifier = str(uuid.UUID(op['operationId']))
        expected[identifier] = (kind, op['completedAt'], state == 'succeeded')
        (first if state == 'failed' else blocked).add(identifier)
    with path.open('x') as out:
        os.fchmod(out.fileno(), 0o600)
        json.dump(ledger, out)
    os.chown(path, 1101, 1101)
assert len(first) == 2 and len(blocked) == 3


def ledger_snapshot():
    return [(p.stat().st_ino, hashlib.sha256(p.read_bytes()).hexdigest()) for p in sources.values()]


original = ledger_snapshot()
with sqlite3.connect(db) as connection:
    ids = ','.join("'" + item + "'" for item in sorted(blocked))
    connection.execute(f"""CREATE TRIGGER reject_terminal BEFORE INSERT ON operational_events
                           WHEN lower(NEW.operation_id) IN ({ids})
                           BEGIN SELECT RAISE(ABORT, 'fixture'); END;""")
processes = start()


def verify(wanted):
    until = time.monotonic() + 55
    while True:
        rows = read_rows()
        actual = {item['operationId'] for item in rows}
        assert actual <= wanted and len(rows) == len(actual)
        if actual == wanted:
            break
        assert time.monotonic() < until, ('missing terminal events', len(wanted - actual))
        time.sleep(.5)
    for item in rows:
        kind, at, recovered = expected[item['operationId']]
        assert item['type'] == kind and datetime.datetime.fromisoformat(item['occurredAt']) == datetime.datetime.fromisoformat(at)
        assert item['outcome'].lower() == ('recovered' if recovered else 'failed')
    alerts = [item for item in api('event-alerts/alerts')['items'] if item['type'] in sources]
    assert len(alerts) == 2 and {item['type'] for item in alerts} == set(sources)
    for item in alerts:
        assert item['status'].lower() == ('open' if wanted == first else 'resolved')
        assert item['occurrenceCount'] == (2 if wanted != first and item['type'] == 'docker.operation_failed' else 1)
    assert ledger_snapshot() == original and not Path('/run/docker.sock').exists()
    return {item['operationId']: item['eventId'] for item in rows}, {item['type']: item['alertId'] for item in alerts}


initial, incidents = verify(first)
for _ in range(100):
    warnings = Path('/opt/private.log').read_text(errors='replace')
    if all(f'Terminal alert replay for {name}' in warnings for name in ('DeploymentOperationDto', 'DockerStackOperationDto')):
        break
    time.sleep(.1)
else:
    raise AssertionError('Expected a failed write from both collectors')
check('two open failures via PAM, both collectors hit the write barrier, three events outstanding')
with sqlite3.connect(db) as connection:
    connection.execute('DROP TRIGGER reject_terminal')
completed, resolved = verify(set(expected))
assert resolved == incidents and initial.items() <= completed.items()
assert all(proc.poll() is None for proc in processes)
check(f'Core {processes[0].pid} retried in process, five timestamped events, deployment count one, Compose count two, both resolved')
for kind, identifier in resolved.items():
    check(f'{kind} alert {identifier}')
stop()
processes = start()
assert verify(set(expected)) == (completed, resolved)
check('restart preserved event and alert IDs, no cancelled or interrupted signals, diagnostics absent, ledger files unchanged')

# Reopen the very same committed histories against a new event store. A module
# that is disabled must not project anything even though Core owns its ledger.
stop()
env.update(EventAlerts__Enabled='false', EventAlerts__DatabasePath='data/disabled.db')
processes = start()
api('event-alerts/events', expected=404)
stop()
assert not (data/'disabled.db').exists() and ledger_snapshot() == original
check('disabled alert center returned 404 and did not create a replay database')
env['EventAlerts__Enabled'] = 'true'
for module, enabled_kind in [('Docker', 'deployment.operation_failed'),
                             ('ApplicationDeployments', 'docker.operation_failed')]:
    switch = f'Modules__{module}__Enabled'
    env[switch] = 'false'
    env['EventAlerts__DatabasePath'] = f'data/without-{module}.db'
    processes = start()
    wanted = {op for op, (kind, _, _) in expected.items() if kind == enabled_kind}
    for _ in range(60):
        rows = read_rows()
        if len(rows) >= len(wanted):
            break
        time.sleep(.25)
    assert {row['operationId'] for row in rows} == wanted
    assert not any(item['type'] in sources for item in api('event-alerts/alerts')['items'])
    stop()
    with sqlite3.connect(f'file:{server/env["EventAlerts__DatabasePath"]}?mode=ro', uri=True) as connection:
        actual = connection.execute("SELECT type, count(*) FROM operational_events GROUP BY type").fetchall()
        assert [pair for pair in actual if pair[0] in sources] == [(enabled_kind, len(wanted))]
    assert ledger_snapshot() == original
    check(f'{module} off, {len(wanted)} older {enabled_kind} entries only, no pre-baseline alerts')
    del env[switch]
env['EventAlerts__DatabasePath'] = 'data/event-alerts.db'
processes = start()
assert verify(set(expected)) == (completed, resolved)
check('re-enabled sources returned to original event store with unchanged receipts')
