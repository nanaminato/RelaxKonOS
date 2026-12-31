"""Runs in docker-api-systemd-live.py with the isolated latency plugin active."""
import fcntl

watch = 'relaxkonos-docker-watch.service'
owner = Path('/run/relaxkonos-docker-watch/owner')
assert not entered.is_set() and not list_entered.is_set() and not inspect_entered.is_set()
# The current Core has already started with all probes off.
mobile = Path('/opt/nginx-clients').is_dir()
env.update(EventAlerts__DockerApiProbeEnabled='true', EventAlerts__DockerInventoryProbeEnabled='true',
           EventAlerts__DockerNetworkInspectProbeEnabled='true',
           EventAlerts__DockerVersionProbeEnabled='false' if mobile else 'true')
ping_test = Path('/opt/docker-ping-systemd-live.py')
if ping_test.is_file():
    env.update(EventAlerts__DockerPingProbeEnabled='true', EventAlerts__DockerNetworkInspectProbeEnabled='false',
               EventAlerts__DockerVersionProbeEnabled='false')
if mobile or ping_test.is_file():
    env.update(EventAlerts__DockerApiProbeEnabled='false', EventAlerts__DockerInventoryProbeEnabled='false')
if target_fixture.is_file():
    exec(compile(target_fixture.read_bytes(), target_fixture.name, 'exec'))
    configure_targets()
with Path('/etc/relaxkonos/server.env').open('x') as file:
    os.fchmod(file.fileno(), 0o600)
    for key, value in env.items():
        assert '\n' not in value
        file.write(key + '=' + value + '\n')


def unit(*args):
    return subprocess.check_output(['systemctl', *args, watch], text=True, timeout=25).strip()


def standby():
    worker = int(unit('show', '--value', '-p', 'MainPID'))
    assert worker > 1 and os.stat(f'/proc/{worker}').st_uid == 1101
    assert Path(f'/proc/{worker}/exe').samefile(server / 'RelaxKonOS.Server')
    return worker


def expect_offline(info, inventory, network=1):
    until = time.monotonic() + 42
    while True:
        assert processes[0].poll() is not None and processes[1].poll() is None
        assert worker == standby() and daemon_pid() == pid
        steps = checkpoint(), checkpoint('docker-inventory'), checkpoint('docker-network-inspect')
        if steps == (info, inventory, network):
            return
        assert time.monotonic() < until, (steps, info, inventory, entered.is_set(), list_entered.is_set())
        time.sleep(.4)


def verify_mobile(source, event_type, blocked):
    import runpy
    verify_clients = runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients']

    def read_incident():
        with sqlite3.connect(f"file:{server / env['EventAlerts__DatabasePath']}?mode=ro", uri=True) as db:
            row, = db.execute("SELECT alert_id,occurrence_count,status FROM operational_alerts "
                              "WHERE type=?", (event_type,))
            actions = db.execute("SELECT kind FROM alert_actions WHERE alert_id=?", (row[0],)).fetchall()
            return row, actions

    (incident, count, state), actions = read_incident()
    assert count == 1 and state == 0 and actions == []
    def final_check(_):
        assert read_incident() == ((incident, 1, 2), [('acknowledged',)])
        assert checkpoint(source) == 2 and checkpoint() is None
        assert not entered.is_set() and not list_entered.is_set()

    with ThreadPoolExecutor(max_workers=1) as pool:
        login = password + '\n' + tablet_pin if tablet_tls else password
        pending = pool.submit(verify_clients, login, final_check, android_only=True)
        until = time.monotonic() + 90
        while read_incident()[0][2] == 0:
            if pending.done():
                pending.result()
                raise AssertionError('missing Android acknowledgement')
            assert time.monotonic() < until
            time.sleep(.2)
        assert read_incident() == ((incident, 1, 1), [('acknowledged',)])
        assert checkpoint(source) == 1
        check('Android acknowledgement committed once while the Engine request was denied')
        blocked.clear()
        pending.result(timeout=60)
    check('one persisted Android acknowledgement and automatic Core recovery ' + incident)


if target_fixture.is_file():
    run_targets()
    raise SystemExit(0)
if ping_test.is_file():
    exec(compile(ping_test.read_bytes(), ping_test.name, 'exec'))

unit('start')
time.sleep(12)
worker = standby()
assert owner.is_file() and processes[0].poll() is None
assert not entered.is_set() and not list_entered.is_set() and not inspect_entered.is_set()
check('Core owns host, opted-in standby idle')
os.chmod('/run/docker.sock', 0o600)
processes[0].terminate()
processes[0].wait(timeout=20)
with socket.socket() as test:
    assert test.connect_ex(('127.0.0.1', 15514)) != 0
if not mobile:
    # The first confirmed service sample opens the standby's own event connection.
    # Hold the writer across the entire lease, including its release.
    writer = sqlite3.connect(f"file:{server / env['EventAlerts__DatabasePath']}?mode=rw", uri=True)
    try:
        writer.execute('BEGIN IMMEDIATE')
        deadline = time.monotonic() + 24
        started = None
        with (data/'module-management/host.lock').open('r+b') as lock:
            while True:
                now = time.monotonic()
                assert now < deadline, 'no bounded lease while event database was busy'
                try:
                    fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
                except BlockingIOError:
                    if started is None:
                        started = now
                    assert now - started < 2.5, 'event writer held standby ownership past deadline'
                else:
                    fcntl.flock(lock, fcntl.LOCK_UN)
                    if started is not None and now - started > .65:
                        elapsed = now - started
                        break
                    started = None
                time.sleep(.025)
        assert writer.in_transaction and .65 < elapsed < 2
        assert worker == standby() and processes[1].poll() is None
        assert not any(event.is_set() for event in (entered, list_entered, inspect_entered, version_entered))
        expect_offline(None, None, None)
        assert checkpoint('docker-version') is None
        check(f'event writer still locked, standby released host lease after {elapsed:.3f}s without API baselines')
    finally:
        writer.rollback()
        writer.close()
time.sleep(14)
assert not entered.is_set() and not list_entered.is_set() and not inspect_entered.is_set()
locks = ['docker-network-inspect.lock']
if not mobile:
    locks += ['docker-info.lock', 'docker-inventory.lock', 'docker-version.lock']
assert all((data/'module-management'/name).is_file() for name in locks)
expect_offline(None, None, None)
assert checkpoint('docker-version') is None and not version_entered.is_set()
check('Core down, no Docker socket permission, enabled probes inconclusive')
if not mobile:
    # Block only the private Helper child while the standby tries to sample.
    # Prove the ownership lease is released before making the Helper available.
    child = processes[1]
    assert child.poll() is None and Path(f'/proc/{child.pid}/exe').samefile(helper)
    child.send_signal(signal.SIGSTOP)
    try:
        deadline = time.monotonic() + 14
        lease = data/'module-management/host.lock'
        started = None
        with lease.open('r+b') as lock:
            while True:
                now = time.monotonic()
                assert now < deadline, 'no bounded passive Docker sample during Helper pause'
                try:
                    fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
                except BlockingIOError:
                    if started is None:
                        started = now
                    elif now - started > .3:
                        os.chmod('/run/docker.sock', 0o660)
                else:
                    fcntl.flock(lock, fcntl.LOCK_UN)
                    if started is not None and now - started > .3:
                        assert 1.4 < now - started < 3.5, now - started
                        break
                    started = None
                time.sleep(.04)
        assert child.poll() is None and standby() == worker
        expect_offline(None, None, None)
        assert checkpoint('docker-version') is None
        assert not any(event.is_set() for event in (entered, list_entered, inspect_entered, version_entered))
        check('paused Helper released offline lease at sample deadline, no Engine reads or baselines')
    finally:
        child.send_signal(signal.SIGCONT)
os.chmod('/run/docker.sock', 0o660)
if mobile:
    expect_offline(None, None, 0)
    inspect_stall.set()
    expect_offline(None, None, 1)
    inspect_error.set()
    inspect_stall.clear()
    assert inspect_denied.wait(24)
    check('standby alone opened network inspection incident, holding Engine denial')
    stop()
    processes = start(login=False)

    verify_mobile('docker-network-inspect', 'docker.network_inspect_timeout', inspect_error)
    unit('stop')
    stop()
    check('systemd docker acceptance')
    raise SystemExit(0)

expect_offline(0, 0, 0)
assert entered.is_set() and list_entered.is_set() and inspect_entered.is_set()
def expect_version(sequence):
    until = time.monotonic() + 42
    while checkpoint('docker-version') != sequence:
        assert time.monotonic() < until, ('version', sequence, version_entered.is_set())
        assert worker == standby() and daemon_pid() == pid and processes[0].poll() is not None
        time.sleep(.4)


expect_version(0)
assert version_entered.is_set()
check('four offline baselines with only the standby and Helper, no login')
version_stall.set()
version_entered.clear()
assert version_entered.wait(15)
expect_version(1)
expect_offline(0, 0, 0)
version_error.set()
version_stall.clear()
assert version_denied.wait(24)
expect_version(1)
check('version alone timed out, Engine denial did not resolve it, other three checkpoints unchanged')
inspect_stall.set()
inspect_entered.clear()
assert inspect_entered.wait(12)
list_entered.clear()
assert list_entered.wait(11)
probe()
expect_offline(0, 0)
check('network inspection alone timed out with healthy inventory and info, offline sequence 0/0/1')
inspect_error.set()
inspect_stall.clear()
assert inspect_denied.wait(24)
expect_offline(0, 0)
check('Engine denied inspection, successful network list did not close the incident')

# Take the real host lock between two requests on an already connected
# inventory reader, then release it before the next scheduled sample.
hold_containers.set()
assert containers_waiting.wait(15)
with (data/'module-management/host.lock').open('r+b') as host_lock:
    # The other probes briefly own host.lock while confirming a sample.
    # Keep the container response paused until the test really owns the lock.
    deadline = time.monotonic() + 4
    while True:
        try:
            fcntl.flock(host_lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            break
        except BlockingIOError:
            if time.monotonic() >= deadline:
                raise
            time.sleep(.025)
    assert not images_requested.is_set()
    release_containers.set()
    assert not images_requested.wait(2), 'standby continued into image list after handoff'
    with (data/'module-management/docker-inventory.lock').open('r+b') as inventory_lock:
        fcntl.flock(inventory_lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
assert images_requested.wait(15)
hold_containers.clear()
expect_offline(0, 0)
check('handoff after containers aborted images and freed inventory lock, next sample resumed')

list_stall.set()
list_entered.clear()
assert list_entered.wait(13)
expect_offline(0, 1)
probe()
check('real networks list timeout while info remained healthy, offline sequence 0/1')
stall.set()
entered.clear()
assert entered.wait(12)
expect_offline(1, 1)
check('info timeout during inventory outage, offline sequence 1/1')
unit('restart')
previous = worker
time.sleep(3)
worker = standby()
assert worker != previous
time.sleep(24)
expect_offline(1, 1)
expect_version(1)
check('standby restart preserved all four incidents without duplicate events')
# Replacing latency with a real Engine authorization error cannot establish recovery.
info_error.set()
list_error.set()
stall.clear()
assert info_denied.wait(24)
time.sleep(6)
expect_offline(1, 1)
check('Engine denied info, both incidents stayed open with Core down')
list_stall.clear()
info_error.clear()
expect_offline(2, 1)
assert list_denied.wait(24)
time.sleep(6)
expect_offline(2, 1)
check('engine info recovered, Engine denied networks list, offline sequence 2/1')
list_error.clear()
expect_offline(2, 2)
check('complete inventory resolved the second incident while Core was down, sequence 2/2')

# A late /info timeout must not cross the return of Core or delay serving requests.
stall.set()
entered.clear()
assert entered.wait(12)
started = time.monotonic()
stop()
env.update(EventAlerts__DockerApiProbeEnabled='false', EventAlerts__DockerInventoryProbeEnabled='false')
processes = start()
elapsed = time.monotonic() - started
assert elapsed < 15 and worker == standby(), elapsed
time.sleep(19)
assert worker == standby()
verify(2)
verify(2, inventory=True)
version_incident = verify(1, version=True)
network_incident = verify(1, network=True)
check(f'Core authenticated after {elapsed:.1f}s, two resolved incidents, denied inspection still open, no late timeout')
stall.clear()
entered.clear()
list_entered.clear()
inspect_entered.clear()
inspect_denied.clear()
assert inspect_denied.wait(15)
assert not entered.is_set() and not list_entered.is_set()
verify(1, network_incident, network=True)
inspect_error.clear()
inspect_entered.clear()
assert inspect_entered.wait(15)
until = time.monotonic() + 12
while len(api('event-alerts/events?type=docker.network_inspect_timeout')['items']) != 2:
    assert time.monotonic() < until
    time.sleep(.25)
verify(2, network_incident, network=True)
check(f'Core network probe recovered original alert={network_incident}, count=1, no info or lists')
verify(1, version_incident, version=True)
version_denied.clear()
assert version_denied.wait(15)
version_entered.clear()
version_allowed.clear()
version_ok.clear()
version_error.clear()
until = time.monotonic() + 18
while True:
    event_count = len(api('event-alerts/events?type=docker.version_timeout')['items'])
    if event_count == 2:
        break
    if time.monotonic() >= until:
        with sqlite3.connect(f"file:{server / env['EventAlerts__DatabasePath']}?mode=ro", uri=True) as db:
            row = db.execute("SELECT sequence FROM event_source_checkpoints WHERE source_name='docker-version' "
                             "AND source_instance_id=?", (uuid.UUID(env['Observability__InstanceId']).hex,)).fetchone()
        raise AssertionError(f'version entered={version_entered.is_set()} allowed={version_allowed.is_set()} '
                             f'ok={version_ok.is_set()} ledger={row} http={event_count}')
    time.sleep(.25)
assert version_entered.is_set() and version_allowed.is_set() and version_ok.is_set()
check('Core version GET allowed, Engine returned 200, two HTTP events')
verify(2, version_incident, version=True)
check(f'Core version probe recovered original alert={version_incident}, count=1, no info or lists')
assert inspect_entered.is_set() and not entered.is_set() and not list_entered.is_set()
unit('stop')
stop()
check('systemd docker acceptance')
raise SystemExit(0)
