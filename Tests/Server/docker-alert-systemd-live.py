"""Run from squid-systemd-live.py inside the isolated Docker boot only."""
import sqlite3

assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {i[1] for i in socket.if_nameindex()} == {'lo'}
assert Path('/etc/systemd/system/docker.service').read_text().count('--bridge=none') == 1
event_type = 'docker.engine_unavailable'


def docker_unit(*args):
    return subprocess.check_output(['systemctl', *args], text=True, timeout=30).strip()


def start_engine():
    docker_unit('start', 'docker.service')
    pid = int(docker_unit('show', '--value', '-p', 'MainPID', 'docker.service'))
    assert pid > 1 and os.readlink(f'/proc/{pid}/exe') == '/usr/bin/dockerd'
    version = subprocess.check_output(['docker', '--host', 'unix:///run/docker.sock', 'version',
                                       '--format', '{{.Server.Version}}'], text=True, timeout=10).strip()
    assert version and version[0].isdigit()
    check(f'private dockerd {version} pid={pid} running')
    return pid


def stopped():
    assert docker_unit('show', '--value', '-p', 'ActiveState', 'docker.service') == 'inactive'
    assert docker_unit('show', '--value', '-p', 'SubState', 'docker.socket') == 'listening'


def cursor():
    with sqlite3.connect(f'file:{data}/event-alerts.db?mode=ro', uri=True) as db:
        return db.execute("SELECT sequence FROM event_source_checkpoints WHERE source_name='docker-heartbeat' "
                          "AND source_instance_id=?", (uuid.UUID(env['Observability__InstanceId']).hex,)).fetchone()


def await_step(step):
    until = time.monotonic() + 55
    while time.monotonic() < until:
        if cursor() == (step,):
            return
        time.sleep(.5)
    raise TimeoutError(f'Docker checkpoint {step} missing')


def verify_events(codes):
    events = api('event-alerts/events?type=' + event_type)['items']
    assert [row['problemCode'] for row in reversed(events)] == codes
    assert all(not row.get('evidence') and row['resourceType'] == 'docker-engine' for row in events)
    incidents = [a for a in api('event-alerts/alerts')['items'] if a['type'] == event_type]
    if not codes:
        assert not incidents
        return
    assert len(incidents) == 1 and incidents[0]['occurrenceCount'] == (len(codes) + 1) // 2
    assert incidents[0]['status'].lower() == ('open' if len(codes) % 2 else 'resolved')
    return incidents[0]['alertId']


docker_unit('start', 'docker.socket')
stopped()
verify_events([])
first = start_engine()
await_step(0)
verify_events([])
check('verified local running baseline with no initial incident')
stop()
docker_unit('stop', 'docker.service')
stopped()
processes = start()
await_step(1)
incident = verify_events([event_type])
stopped()
check(f'outage during Core downtime observed at restart, single incident={incident}')
stop()
processes = start()
time.sleep(17)
stopped()
assert cursor() == (1,) and verify_events([event_type]) == incident
check('Core restarted again during outage, activation socket still listening, no duplicate')
second = start_engine()
assert second != first
await_step(2)
assert verify_events([event_type, 'docker.engine_recovered']) == incident
check('one recovery event resolved the original incident with occurrence count one')

# Kill only this private boot's verified dockerd. systemd must show both a failed
# service and zero MainPID before the passive reader is allowed to count it.
assert int(docker_unit('show', '--value', '-p', 'MainPID', 'docker.service')) == second
docker_unit('kill', '--kill-whom=main', '--signal=SIGKILL', 'docker.service')
for _ in range(100):
    if docker_unit('show', '--value', '-p', 'ActiveState', 'docker.service') == 'failed':
        break
    time.sleep(.1)
assert docker_unit('show', '--value', '-p', 'SubState', 'docker.service') == 'failed'
assert docker_unit('show', '--value', '-p', 'MainPID', 'docker.service') == '0'
assert docker_unit('show', '--value', '-p', 'Result', 'docker.service') == 'signal'
await_step(3)
codes = [event_type, 'docker.engine_recovered', event_type]
assert verify_events(codes) == incident
assert docker_unit('show', '--value', '-p', 'ActiveState', 'docker.service') == 'failed'
assert docker_unit('show', '--value', '-p', 'SubState', 'docker.socket') == 'listening'
check('failed daemon, zero MainPID and listening socket, same incident reopened with count two')
stop()
third = start_engine()
assert third not in (first, second)
processes = start()
await_step(4)
assert verify_events(codes + ['docker.engine_recovered']) == incident
assert int(docker_unit('show', '--value', '-p', 'MainPID', 'docker.service')) == third
check('independent recovery during Core downtime, resolved once after restart, engine unchanged')
