"""Runs in docker-api-systemd-live.py with the isolated latency plugin active."""
import fcntl

watch = 'relaxkonos-docker-watch.service'
owner = Path('/run/relaxkonos-docker-watch/owner')
assert not entered.is_set() and not list_entered.is_set() and not inspect_entered.is_set()
# Only the standby receives these options. Online Core cannot produce a probe result.
env.update(EventAlerts__DockerApiProbeEnabled='true', EventAlerts__DockerInventoryProbeEnabled='true',
           EventAlerts__DockerNetworkInspectProbeEnabled='true')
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
time.sleep(14)
assert not entered.is_set() and not list_entered.is_set() and not inspect_entered.is_set()
assert all((data/'module-management'/name).is_file() for name in ['docker-info.lock', 'docker-inventory.lock', 'docker-network-inspect.lock'])
expect_offline(None, None, None)
check('Core down, no Docker socket permission, three probes inconclusive')
os.chmod('/run/docker.sock', 0o660)
expect_offline(0, 0, 0)
assert entered.is_set() and list_entered.is_set() and inspect_entered.is_set()
check('three offline baselines with only the standby and Helper, no login')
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
    fcntl.flock(host_lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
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
check('standby restart preserved all three incidents without duplicate events')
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
check(f'Core network-only probe recovered original alert={network_incident}, count=1, no info or lists')
assert inspect_entered.is_set() and not entered.is_set() and not list_entered.is_set()
unit('stop')
stop()
check('systemd docker acceptance')
raise SystemExit(0)
