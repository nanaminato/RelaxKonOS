"""Exercise the actual Engine API using a delayed read in a private Docker boot."""
import http.server
import re
from concurrent.futures import ThreadPoolExecutor
import signal
import socketserver
import sqlite3
import threading

assert isolated_docker_vm or Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {item[1] for item in socket.if_nameindex()} == {'lo'}
assert '--authorization-plugin=rk-latency' in Path('/etc/systemd/system/docker.service').read_text()
assert not Path('/run/docker.sock').exists()
stall = threading.Event()
info_error = threading.Event()
info_denied = threading.Event()
list_denied = threading.Event()
ping_entered = threading.Event()
ping_stall = threading.Event()
ping_error = threading.Event()
ping_denied = threading.Event()
version_entered = threading.Event()
version_stall = threading.Event()
version_error = threading.Event()
version_denied = threading.Event()
version_allowed = threading.Event()
version_ok = threading.Event()
inspect_entered = threading.Event()
inspect_stall = threading.Event()
inspect_error = threading.Event()
inspect_denied = threading.Event()
list_path = '/v1.47/networks'
list_stall = threading.Event()
list_error = threading.Event()
list_entered = threading.Event()
hold_containers = threading.Event()
containers_waiting = threading.Event()
release_containers = threading.Event()
images_requested = threading.Event()
entered = threading.Event()
plugin_socket = '/run/rk-latency.sock'


target_fixture = Path('/opt/docker-target-systemd-live.py')
seed_routes = set()
target_requests = {}
target_instances = {}
target_delay_lock = threading.Lock()
target_delays = {}
target_overlap = threading.Event()


class Latency(http.server.BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        length = int(self.headers.get('Content-Length', '0'))
        assert length <= 4 * 1024 * 1024
        request = json.loads(self.rfile.read(length) or b'{}')
        if self.path == '/Plugin.Activate':
            response = dict(Implements=['authz'])
        else:
            assert self.path in ('/AuthZPlugin.AuthZReq', '/AuthZPlugin.AuthZRes')
            info = (self.path == '/AuthZPlugin.AuthZReq' and request.get('RequestMethod') == 'GET'
                    and request.get('RequestUri') == '/v1.47/info')
            if (hold_containers.is_set() and self.path == '/AuthZPlugin.AuthZReq'
                    and request.get('RequestMethod') == 'GET'):
                route = request.get('RequestUri', '').partition('?')[0]
                if route == '/v1.47/containers/json':
                    containers_waiting.set()
                    assert release_containers.wait(10)
                if route == '/v1.47/images/json':
                    images_requested.set()
            if info:
                delay_info = stall.is_set()
                entered.set()
                if delay_info:
                    time.sleep(18)
            resource = (self.path == '/AuthZPlugin.AuthZReq' and request.get('RequestMethod') == 'GET'
                        and request.get('RequestUri', '').partition('?')[0] == list_path)
            if resource:
                delay_list = list_stall.is_set()
                list_entered.set()
                if delay_list:
                    time.sleep(18)
            ping = (self.path == '/AuthZPlugin.AuthZReq' and request.get('RequestMethod') == 'HEAD'
                    and request.get('RequestUri') == '/_ping')
            if ping:
                ping_entered.set()
                if ping_stall.is_set():
                    time.sleep(18)
            version = (self.path == '/AuthZPlugin.AuthZReq' and request.get('RequestMethod') == 'GET'
                       and request.get('RequestUri') == '/v1.47/version')
            if version:
                version_entered.set()
                if version_stall.is_set():
                    time.sleep(18)
            inspecting = (self.path == '/AuthZPlugin.AuthZReq' and request.get('RequestMethod') == 'GET'
                          and request.get('RequestUri') == '/v1.47/networks/none')
            if inspecting:
                inspect_entered.set()
                if inspect_stall.is_set():
                    time.sleep(18)
            response = dict(Allow=request.get('RequestMethod') in ('GET', 'HEAD')
                            and not (ping and ping_error.is_set())
                            and not (version and version_error.is_set())
                            and not (inspecting and inspect_error.is_set())
                            and not (info and info_error.is_set()) and not (resource and list_error.is_set()))
            if target_fixture.is_file():
                route = request.get('RequestUri', '')
                if request.get('RequestMethod') == 'POST':
                    path = re.sub(r'^/v[0-9]+\.[0-9]+/', '/', route.partition('?')[0])
                    response['Allow'] = path in seed_routes
                if request.get('RequestMethod') == 'GET' and route in target_requests and self.path == '/AuthZPlugin.AuthZReq':
                    reached, block, refuse, denied = target_requests[route]
                    reached.set()
                    if block.is_set():
                        # Observe real overlap in the Engine's authorization
                        # callbacks, independent of persisted timeout rows.
                        with target_delay_lock:
                            target_delays[route] = target_delays.get(route, 0) + 1
                            if target_delays.keys() == target_requests.keys():
                                target_overlap.set()
                        try:
                            time.sleep(18)
                        finally:
                            with target_delay_lock:
                                target_delays[route] -= 1
                                if not target_delays[route]:
                                    del target_delays[route]
                    if refuse.is_set():
                        response['Allow'] = False
                        denied.set()
            if version and response['Allow']:
                version_allowed.set()
            if (self.path == '/AuthZPlugin.AuthZRes' and request.get('RequestMethod') == 'GET'
                    and request.get('RequestUri') == '/v1.47/version' and request.get('ResponseStatusCode') == 200):
                version_ok.set()
            if not response['Allow']:
                if ping:
                    ping_denied.set()
                if version:
                    version_denied.set()
                if inspecting:
                    inspect_denied.set()
                if info:
                    info_denied.set()
                if resource:
                    list_denied.set()
        body = json.dumps(response).encode()
        self.send_response(200)
        self.send_header('Content-Type', 'application/vnd.docker.plugins.v1.1+json')
        self.send_header('Content-Length', str(len(body)))
        self.end_headers()
        try:
            self.wfile.write(body)
        except BrokenPipeError:
            pass


class Plugin(socketserver.ThreadingUnixStreamServer):
    daemon_threads = True


def probe():
    with socket.socket(socket.AF_UNIX) as client:
        client.settimeout(3)
        client.connect('/run/docker.sock')
        client.sendall(b'GET /_ping HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n')
        assert client.recv(128).startswith(b'HTTP/1.1 200')
    assert daemon_pid() == pid and Path(f'/proc/{pid}/exe').samefile('/usr/bin/dockerd')


def daemon_pid():
    return int(subprocess.check_output(['systemctl', 'show', '-p', 'MainPID', '--value', 'docker.service']))


def verify(step, incident=None, inventory=False, network=False, version=False, ping=False):
    source = 'docker-inventory' if inventory else 'docker-api'
    event_type = 'docker.inventory_timeout' if inventory else 'docker.api_timeout'
    recovery = 'docker.inventory_recovered' if inventory else 'docker.api_recovered'
    if ping:
        assert not version and not inventory and not network
        source, event_type, recovery = 'docker-ping', 'docker.ping_timeout', 'docker.ping_recovered'
    if version:
        assert not inventory and not network
        source, event_type, recovery = 'docker-version', 'docker.version_timeout', 'docker.version_recovered'
    if network:
        assert not inventory
        source, event_type, recovery = 'docker-network-inspect', 'docker.network_inspect_timeout', 'docker.network_inspect_recovered'
    with sqlite3.connect(f"file:{server / env['EventAlerts__DatabasePath']}?mode=ro", uri=True) as db:
        row = db.execute("SELECT sequence FROM event_source_checkpoints WHERE source_name=? "
                         "AND source_instance_id=?", (source, uuid.UUID(env['Observability__InstanceId']).hex)).fetchone()
        assert row == (step,), (row, step)
    events = api('event-alerts/events?type=' + event_type)['items']
    assert [e['problemCode'] for e in reversed(events)] == [event_type, recovery][:step]
    assert all(not e.get('evidence') and e['resourceType'] == source for e in events)
    assert not api('event-alerts/events?type=docker.engine_unavailable')['items']
    alerts = [a for a in api('event-alerts/alerts')['items'] if a['type'] == event_type]
    if step == 0:
        assert not alerts
        return
    alert, = alerts
    assert alert['status'].lower() == ('open' if step == 1 else 'resolved') and alert['occurrenceCount'] == 1
    assert incident is None or incident == alert['alertId']
    return alert['alertId']


def checkpoint(source='docker-api'):
    with sqlite3.connect(f"file:{server / env['EventAlerts__DatabasePath']}?mode=ro", uri=True) as db:
        instance = target_instances.get(source, uuid.UUID(env['Observability__InstanceId']).hex)
        rows = dict(db.execute("SELECT source_name,sequence FROM event_source_checkpoints "
                               "WHERE source_instance_id=?", (instance,)))
        if env.get('EventAlerts__DockerInventoryProbeEnabled') != 'true':
            assert 'docker-inventory' not in rows and not list_entered.is_set()
        return rows.get(source)


def expect_sequence(step, source='docker-api'):
    deadline = time.monotonic() + 38
    while checkpoint(source) != step:
        assert time.monotonic() < deadline, (source, checkpoint(source), step)
        assert processes[0].poll() is None
        time.sleep(.25)
    assert token is None and daemon_pid() == pid


with Plugin(plugin_socket, Latency) as listener:
    os.chmod(plugin_socket, 0o600)
    threading.Thread(target=listener.serve_forever, daemon=True).start()
    plugins = Path('/etc/docker/plugins')
    plugins.mkdir(parents=True)
    (plugins/'rk-latency.spec').write_text('unix://' + plugin_socket + '\n')
    subprocess.run(['systemctl', 'start', 'docker.service'], check=True, timeout=35)
    pid = daemon_pid()
    assert pid > 1
    probe()
    watch_test = Path('/opt/docker-watch-api-live.py')
    if watch_test.exists():
        exec(compile(watch_test.read_bytes(), watch_test.name, 'exec'))
    api('docker/inventory')
    verify(0)
    assert entered.is_set()
    check(f'authenticated local Docker inventory baseline pid={pid}')
    stall.set()
    entered.clear()
    client = http.client.HTTPConnection('127.0.0.1', 15514, timeout=5)
    try:
        client.request('GET', '/api/v1.0/docker/inventory', headers={'Authorization': 'Bearer ' + token})
        assert entered.wait(5)
    finally:
        client.close()
    time.sleep(19)
    verify(0)
    check('client disconnect while info was stalled did not report an API timeout')
    incident = None
    for attempt in range(2):
        entered.clear()
        started = time.monotonic()
        with ThreadPoolExecutor(max_workers=1) as pool:
            pending = pool.submit(api, 'docker/inventory', expected=503)
            assert entered.wait(5)
            probe()
            if attempt == 0:
                stall.clear()
                assert api('docker/inventory')['resources']['summary']['outcome'] == 'complete'
                verify(0)
                stall.set()
                check('concurrent complete inventory before stalled info timeout, API sequence still 0')
            assert not pending.done()
            pending.result(timeout=30)
        elapsed = time.monotonic() - started
        assert entered.is_set() and 14 <= elapsed < 30, elapsed
        probe()
        incident = verify(1, incident)
        check(f'info timeout {elapsed:.1f}s, ping HTTP 200, same service pid={pid}, one API alert={incident}')
        if attempt == 0:
            stop()
            processes = start()
            time.sleep(13)
            verify(1, incident)
            check('API outage stayed open across Core restart and two polling intervals')
    stall.clear()
    api('docker/inventory')
    api('docker/inventory')
    probe()
    verify(2, incident)
    check('two real inventory reads, original API alert resolved once, no daemon outage')
    verify(0, inventory=True)
    assert list_entered.is_set()
    list_stall.set()
    inventory_incident = None
    # Keep the incident open when a different resource list times out after restart.
    for attempt, resource in enumerate(('networks', 'networks', 'containers/json', 'images/json', 'volumes')):
        list_path = '/v1.47/' + resource
        list_entered.clear()
        entered.clear()
        started = time.monotonic()
        with ThreadPoolExecutor(max_workers=1) as pool:
            pending = pool.submit(api, 'docker/inventory')
            assert list_entered.wait(5) and entered.is_set()
            probe()
            if attempt == 0:
                list_stall.clear()
                assert api('docker/inventory')['resources']['summary']['outcome'] == 'complete'
                verify(0, inventory=True)
                list_stall.set()
                assert not pending.done()
                check('concurrent complete inventory before stalled network list timeout, inventory sequence still 0')
            result = pending.result(timeout=30)
        elapsed = time.monotonic() - started
        outcome = result['resources']['summary']['outcome']
        assert outcome != 'complete' and 14 <= elapsed < 30, (outcome, elapsed)
        probe()
        inventory_incident = verify(1, inventory_incident, inventory=True)
        verify(2, incident)
        check(f'{resource} timeout {elapsed:.1f}s, inventory HTTP 200 {outcome}, info OK, pid={pid}, alert={inventory_incident}')
        if attempt == 0:
            stop()
            processes = start()
            verify(1, inventory_incident, inventory=True)
    list_stall.clear()
    list_path = '/v1.47/networks'
    list_error.set()
    result = api('docker/inventory')
    assert result['resources']['summary']['outcome'] == 'partial'
    verify(1, inventory_incident, inventory=True)
    check('partial inventory after network read refusal did not close the inventory incident')
    list_error.clear()
    for _ in range(2):
        assert api('docker/inventory')['resources']['summary']['outcome'] == 'complete'
        verify(2, inventory_incident, inventory=True)
        verify(2, incident)
    check('complete reads resolved inventory once, service and info checkpoints unaffected')
    entered.clear()
    assert not entered.wait(12)
    check('default configuration did not issue background info reads')
    stop()
    list_entered.clear()
    env.update(EventAlerts__DatabasePath='data/docker-probe.db', EventAlerts__DockerApiProbeEnabled='true')
    processes = start(login=False, docker_access=False)
    assert not entered.wait(13) and checkpoint() is None
    check('no Core socket permission, no requests or API baseline')
    stop()
    processes = start(login=False)
    assert entered.wait(22)
    expect_sequence(0)
    check('background info established its own baseline without login or inventory')
    entered.clear()
    stall.set()
    assert entered.wait(12)
    expect_sequence(1)
    check(f'unattended timeout, API sequence=1, service pid={pid}')
    stop()
    stall.clear()
    info_error.set()
    entered.clear()
    processes = start(login=False)
    assert entered.wait(22)
    time.sleep(7)
    assert checkpoint() == 1 and token is None
    check('Core restart and denied info reads did not resolve the incident')
    info_error.clear()
    expect_sequence(2)
    check('unattended recovery, API sequence=2, no inventory requests')
    stop()
    processes = start()
    background_id = verify(2)
    check(f'one resolved API alert={background_id}, occurrence count=1')
    # Keep the inventory option independent. Its two identity requests must
    # never establish an /info baseline or close a different incident.
    stop()
    env.update(EventAlerts__DatabasePath='data/docker-list-probe.db',
               EventAlerts__DockerApiProbeEnabled='false', EventAlerts__DockerInventoryProbeEnabled='true')
    entered.clear()
    list_entered.clear()
    processes = start(login=False, docker_access=False)
    assert not entered.wait(13) and not list_entered.is_set() and checkpoint('docker-inventory') is None
    check('inventory probe without socket permission sent no request and wrote no baseline')
    stop()
    processes = start(login=False)
    assert list_entered.wait(22)
    expect_sequence(0, 'docker-inventory')
    assert checkpoint() is None
    check('unattended inventory-only baseline, engine info checkpoint absent')
    list_entered.clear()
    list_stall.set()
    assert list_entered.wait(12)
    probe()
    expect_sequence(1, 'docker-inventory')
    assert checkpoint() is None
    check(f'unattended network list timeout, inventory sequence=1, engine ping OK, pid={pid}')
    stop()
    list_stall.clear()
    list_error.set()
    env.update(EventAlerts__DockerApiProbeEnabled='true')
    list_entered.clear()
    processes = start(login=False)
    assert list_entered.wait(22)
    expect_sequence(0)
    time.sleep(6)
    assert checkpoint('docker-inventory') == 1 and token is None
    check('restart, healthy info and HTTP denial preserved the open inventory incident')
    list_path = '/v1.47/volumes'
    list_stall.set()
    list_error.clear()
    list_entered.clear()
    assert list_entered.wait(12)
    list_entered.clear()
    entered.clear()
    assert entered.wait(11) and not list_entered.is_set()
    probe()
    assert checkpoint('docker-inventory') == 1 and checkpoint() == 0
    time.sleep(16)
    assert checkpoint('docker-inventory') == 1 and checkpoint() == 0 and token is None
    check('volume list stalled across info polls, no duplicate incident and no API timeout')
    list_stall.clear()
    expect_sequence(2, 'docker-inventory')
    assert checkpoint() == 0
    check('four complete lists recovered inventory without login, sequence=2')
    stop()
    env.update(EventAlerts__DockerInventoryProbeEnabled='false', EventAlerts__DockerApiProbeEnabled='false')
    processes = start()
    verify(0)
    recovered = verify(2, inventory=True)
    check(f'authenticated replay, one resolved inventory alert={recovered}, occurrence count=1')
    stop()
    list_entered.clear()
    env.update(EventAlerts__DatabasePath='data/docker-probe.db', EventAlerts__DockerApiProbeEnabled='true')
    # Pause only the dockerd inside this private boot, while its /info request
    # is outstanding. Service sampling must continue and supersede that timeout.
    entered.clear()
    stall.set()
    processes = start(login=False)
    assert entered.wait(22) and checkpoint('docker-heartbeat') == 0
    handle = os.pidfd_open(pid)
    try:
        assert daemon_pid() == pid and Path(f'/proc/{pid}/exe').samefile('/usr/bin/dockerd')
        signal.pidfd_send_signal(handle, signal.SIGSTOP)
        try:
            expect_sequence(1, 'docker-heartbeat')
            assert 'State:\tT (stopped)' in Path(f'/proc/{pid}/status').read_text()
            time.sleep(3)
            assert checkpoint() == 2
            check(f'paused during info read, service sequence=1, API still 2, pid={pid}')
        finally:
            stall.clear()
            signal.pidfd_send_signal(handle, signal.SIGCONT)
    finally:
        os.close(handle)
    entered.clear()
    expect_sequence(2, 'docker-heartbeat')
    assert entered.wait(12) and checkpoint() == 2
    probe()
    check('resumed same daemon, service sequence=2, API still 2, background reads resumed')
    subprocess.run(['systemctl', 'stop', 'docker.service'], check=True, timeout=35)
    subprocess.run(['systemctl', 'start', 'docker.socket'], check=True, timeout=10)
    entered.clear()
    assert daemon_pid() == 0 and not entered.wait(17) and daemon_pid() == 0
    subprocess.run(['systemctl', 'is-active', '--quiet', 'docker.socket'], check=True)
    assert checkpoint() == 2 and processes[0].poll() is None
    check('stopped daemon remained inactive with socket listening, API sequence=2')
    subprocess.run(['systemctl', 'stop', 'docker.socket'], check=True, timeout=10)
    listener.shutdown()
