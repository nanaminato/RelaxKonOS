"""Exercise the actual Engine API using a delayed read in a private Docker boot."""
import http.server
from concurrent.futures import ThreadPoolExecutor
import socketserver
import sqlite3
import threading

assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {item[1] for item in socket.if_nameindex()} == {'lo'}
assert '--authorization-plugin=rk-latency' in Path('/etc/systemd/system/docker.service').read_text()
assert not Path('/run/docker.sock').exists()
stall = threading.Event()
entered = threading.Event()
plugin_socket = '/run/rk-latency.sock'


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
            if (self.path == '/AuthZPlugin.AuthZReq' and request.get('RequestMethod') == 'GET'
                    and request.get('RequestUri') == '/v1.47/info'):
                entered.set()
                if stall.is_set():
                    time.sleep(18)
            response = dict(Allow=request.get('RequestMethod') in ('GET', 'HEAD'))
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


def verify(step, incident=None):
    with sqlite3.connect(f'file:{data}/event-alerts.db?mode=ro', uri=True) as db:
        row = db.execute("SELECT sequence FROM event_source_checkpoints WHERE source_name='docker-api' "
                         "AND source_instance_id=?", (uuid.UUID(env['Observability__InstanceId']).hex,)).fetchone()
        assert row == (step,), (row, step)
    events = api('event-alerts/events?type=docker.api_timeout')['items']
    assert [e['problemCode'] for e in reversed(events)] == ['docker.api_timeout', 'docker.api_recovered'][:step]
    assert all(not e.get('evidence') and e['resourceType'] == 'docker-api' for e in events)
    assert not api('event-alerts/events?type=docker.engine_unavailable')['items']
    alerts = [a for a in api('event-alerts/alerts')['items'] if a['type'] == 'docker.api_timeout']
    if step == 0:
        assert not alerts
        return
    alert, = alerts
    assert alert['status'].lower() == ('open' if step == 1 else 'resolved') and alert['occurrenceCount'] == 1
    assert incident is None or incident == alert['alertId']
    return alert['alertId']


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
    subprocess.run(['systemctl', 'stop', 'docker.service', 'docker.socket'], check=True, timeout=35)
    listener.shutdown()
