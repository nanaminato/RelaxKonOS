"""Run in the private Docker watch boot with only the HEAD check enabled."""
assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {item[1] for item in socket.if_nameindex()} == {'lo'}


def ping_only():
    assert daemon_pid() == pid
    assert not any(event.is_set() for event in (entered, list_entered, inspect_entered, version_entered))
    for source in ('docker-api', 'docker-inventory', 'docker-network-inspect', 'docker-version'):
        assert checkpoint(source) is None


def wait_ping(sequence):
    until = time.monotonic() + 40
    while checkpoint('docker-ping') != sequence:
        assert worker == standby() and processes[0].poll() is not None
        assert time.monotonic() < until, (sequence, ping_entered.is_set())
        time.sleep(.25)
    ping_only()


unit('start')
time.sleep(12)
worker = standby()
assert owner.is_file() and processes[0].poll() is None
assert not ping_entered.is_set() and checkpoint('docker-ping') is None
ping_only()
os.chmod('/run/docker.sock', 0o600)
processes[0].terminate()
processes[0].wait(timeout=20)
time.sleep(15)
assert (data/'module-management/docker-ping.lock').is_file() and not ping_entered.is_set()
wait_ping(None)
check('Core disabled by default, standby idle, socket denial did not establish a baseline')
os.chmod('/run/docker.sock', 0o660)
wait_ping(0)
assert ping_entered.is_set()
check('standby alone established HEAD /_ping baseline on real dockerd, no inventory or info requests')
ping_entered.clear()
ping_stall.set()
assert ping_entered.wait(15)
wait_ping(1)
ping_error.set()
ping_stall.clear()
assert ping_denied.wait(25)
wait_ping(1)
unit('restart')
new_worker = standby()
assert worker != new_worker
worker = new_worker
ping_denied.clear()
assert ping_denied.wait(25)
wait_ping(1)
check('HEAD timeout persisted across independent service restart and Engine rejection')
stop()
if mobile:
    processes = start(login=False)
    ping_denied.clear()
    assert ping_denied.wait(20)
    verify_mobile('docker-ping', 'docker.ping_timeout', ping_error)
    ping_only()
else:
    processes = start()
    ping_denied.clear()
    assert ping_denied.wait(20)
    incident = verify(1, ping=True)
    ping_only()
    ping_error.clear()
    until = time.monotonic() + 20
    while checkpoint('docker-ping') != 2:
        assert time.monotonic() < until
        time.sleep(.25)
    verify(2, incident, ping=True)
    ping_only()
    stop()
    processes = start()
    time.sleep(12)
    verify(2, incident, ping=True)
    ping_only()
    assert worker == standby()
    check(f'Core recovered the same ping alert {incident}, one timeout and recovery after restart')
unit('stop')
stop()
check('systemd docker acceptance')
raise SystemExit(0)
