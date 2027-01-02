"""Run from squid-systemd-live.py inside the isolated Docker boot only."""
from contextlib import closing
import ctypes
import signal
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
    with closing(sqlite3.connect(f'file:{data}/event-alerts.db?mode=ro', uri=True)) as db:
        return db.execute("SELECT sequence FROM event_source_checkpoints WHERE source_name='docker-heartbeat' "
                          "AND source_instance_id=?", (uuid.UUID(env['Observability__InstanceId']).hex,)).fetchone()


def verify_service_watermark(inactive):
    stamps = [int(docker_unit('show', '--value', '-p', field + 'TimestampMonotonic', 'docker.service'))
              for field in ('ActiveEnter', 'ActiveExit', 'InactiveEnter', 'InactiveExit')]
    with closing(sqlite3.connect(f'file:{data}/event-alerts.db?mode=ro', uri=True)) as db:
        recorded = db.execute('SELECT stamp,inactive FROM docker_service_watermarks WHERE instance_id=?',
                              (uuid.UUID(env['Observability__InstanceId']).hex,)).fetchone()
    assert recorded == (max(stamps), int(inactive)), (recorded, stamps, inactive)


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
verify_service_watermark(inactive=False)
verify_events([])
check('verified local running baseline with no initial incident')
watch_test = Path('/opt/docker-watch-systemd-live.py')
if watch_test.exists():
    exec(compile(watch_test.read_bytes(), watch_test.name, 'exec'))
stop()
docker_unit('stop', 'docker.service')
stopped()
processes = start()
await_step(1)
verify_service_watermark(inactive=True)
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
verify_service_watermark(inactive=False)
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
verify_service_watermark(inactive=True)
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
verify_service_watermark(inactive=False)
assert verify_events(codes + ['docker.engine_recovered']) == incident
assert int(docker_unit('show', '--value', '-p', 'MainPID', 'docker.service')) == third
check('independent recovery during Core downtime, resolved once after restart, engine unchanged')

def verify_activation():
    active = int(docker_unit('show', '--value', '-p', 'ActiveEnterTimestampMonotonic', 'docker.service'))
    assert active > 0
    until = time.monotonic() + 35
    while time.monotonic() < until:
        with closing(sqlite3.connect(f'file:{data}/event-alerts.db?mode=ro', uri=True)) as db:
            recorded = db.execute('SELECT active_enter FROM docker_activations WHERE instance_id=?',
                                  (uuid.UUID(env['Observability__InstanceId']).hex,)).fetchone()
        if recorded == (active,):
            verify_service_watermark(inactive=False)
            return
        time.sleep(.5)
    raise TimeoutError('Missing service activation checkpoint')


# Both platform processes are absent for the entire outage and recovery.
stop()
assert all(p.poll() is not None for p in processes)
docker_unit('stop', 'docker.service')
stopped()
time.sleep(16)
stopped()
fourth = start_engine()
assert fourth != third and cursor() == (4,)
processes = start()
await_step(6)
verify_activation()
codes += ['docker.engine_recovered', event_type, 'docker.engine_recovered']
assert verify_events(codes) == incident
check('Core and Helper offline through stop and recovery, latest >=15s interval recorded once, resolved count three')
stop()
processes = start()
time.sleep(13)
verify_activation()
assert cursor() == (6,) and verify_events(codes) == incident
assert int(docker_unit('show', '--value', '-p', 'MainPID', 'docker.service')) == fourth
check('same activation after restart, event sequence unchanged and daemon still running')
stop()
docker_unit('stop', 'docker.service')
stopped()
fifth = start_engine()
assert fifth != fourth
processes = start()
verify_activation()
assert cursor() == (6,) and verify_events(codes) == incident
assert int(docker_unit('show', '--value', '-p', 'MainPID', 'docker.service')) == fifth
check('short offline restart below threshold left the same resolved incident and six events')


# Only this test client connects to the private socket. Check responsiveness
# independently of the Helper's passive evidence and the Core event timeline.
def engine_ping(expect_timeout):
    with socket.socket(socket.AF_UNIX) as stream:
        stream.settimeout(3)
        stream.connect('/run/docker.sock')
        stream.sendall(b'GET /_ping HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n')
        try:
            response = http.client.HTTPResponse(stream)
            response.begin()
            assert not expect_timeout and response.status == 200 and response.read(4) == b'OK'
        except TimeoutError:
            if not expect_timeout:
                raise


def unchanged_daemon():
    assert docker_unit('show', '--value', '-p', 'ActiveState', 'docker.service') == 'active'
    assert docker_unit('show', '--value', '-p', 'SubState', 'docker.service') == 'running'
    assert int(docker_unit('show', '--value', '-p', 'MainPID', 'docker.service')) == fifth
    assert docker_unit('show', '--value', '-p', 'InvocationID', 'docker.service') == invocation
    assert os.readlink(f'/proc/{fifth}/exe') == '/usr/bin/dockerd'


invocation = docker_unit('show', '--value', '-p', 'InvocationID', 'docker.service')
assert uuid.UUID(invocation).int
engine_ping(False)
stop()
assert all(p.poll() is not None for p in processes)
handle = os.pidfd_open(fifth)
try:
    unchanged_daemon()
    signal.pidfd_send_signal(handle, signal.SIGSTOP)
    try:
        for _ in range(50):
            if 'State:\tT (stopped)' in Path(f'/proc/{fifth}/status').read_text():
                break
            time.sleep(.1)
        else:
            raise AssertionError('Private dockerd did not stop executing')
        engine_ping(True)
        unchanged_daemon()
        processes = start()
        await_step(7)
        codes.append(event_type)
        assert verify_events(codes) == incident
        stop()
        processes = start()
        time.sleep(14)
        unchanged_daemon()
        assert cursor() == (7,) and verify_events(codes) == incident
        check(f'API timeout after SIGSTOP with platform offline, active daemon pid={fifth}, invocation={invocation}, one outage across two starts')
    finally:
        signal.pidfd_send_signal(handle, signal.SIGCONT)
finally:
    os.close(handle)
engine_ping(False)
await_step(8)
codes.append('docker.engine_recovered')
unchanged_daemon()
assert verify_events(codes) == incident
check('SIGCONT, HTTP 200, same active service and process, incident resolved count four')

# This private boot deliberately has no system message bus. Call PID 1's
# own manager socket inside the fixture, using the same unit methods.
def set_frozen(freeze):
    lib = ctypes.CDLL('libsystemd.so.0')
    pointer = ctypes.c_void_p
    string = ctypes.c_char_p
    lib.sd_bus_new.argtypes = [ctypes.POINTER(pointer)]
    lib.sd_bus_set_address.argtypes = [pointer, string]
    lib.sd_bus_start.argtypes = [pointer]
    lib.sd_bus_call_method.argtypes = [pointer, string, string, string, string, pointer, pointer, string]
    lib.sd_bus_flush_close_unref.argtypes = [pointer]
    lib.sd_bus_flush_close_unref.restype = pointer

    def require(result):
        if result < 0:
            raise OSError(-result, os.strerror(-result))

    bus = pointer()
    require(lib.sd_bus_new(ctypes.byref(bus)))
    try:
        require(lib.sd_bus_set_address(bus, b'unix:path=/run/systemd/private'))
        require(lib.sd_bus_start(bus))
        require(lib.sd_bus_call_method(bus, b'org.freedesktop.systemd1', b'/org/freedesktop/systemd1',
                                       b'org.freedesktop.systemd1.Manager', b'FreezeUnit' if freeze else b'ThawUnit',
                                       None, None, b's', string(b'docker.service')))
    finally:
        lib.sd_bus_flush_close_unref(bus)
    expected = 'frozen' if freeze else 'running'
    for _ in range(50):
        if docker_unit('show', '--value', '-p', 'FreezerState', 'docker.service') == expected:
            return
        time.sleep(.1)
    raise AssertionError(f'Unit freezer did not reach {expected}')


set_frozen(True)
try:
    unchanged_daemon()
    engine_ping(True)
    await_step(9)
    codes.append(event_type)
    assert verify_events(codes) == incident
    check('systemd freeze, active service with API timeout reopened the same incident')
finally:
    set_frozen(False)
engine_ping(False)
await_step(10)
codes.append('docker.engine_recovered')
unchanged_daemon()
verify_activation()
assert verify_events(codes) == incident
check('systemd thaw, HTTP 200 and unchanged activation, ten events and one resolved incident count five')
