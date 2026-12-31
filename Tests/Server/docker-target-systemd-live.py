"""Inside the isolated watch-api systemd boot only. No registry or host mounts."""
import io
import tarfile

targets = {}


def configure_targets():
    assert isolated_docker_vm
    assert {item[1] for item in socket.if_nameindex()} == {'lo'}
    assert '--bridge=none' in Path('/etc/systemd/system/docker.service').read_text()
    assert daemon_pid() == pid and not target_requests

    def cli(*args, content=None):
        return subprocess.check_output(['docker', '--host', 'unix:///run/docker.sock', *args],
                                       input=content, timeout=40).decode().strip()

    # Permit the fixture's setup endpoints only until the disposable resources exist.
    seed_routes.update(['/images/create', '/volumes/create', '/containers/create'])
    volume = 'rk-private-target'
    try:
        with io.BytesIO() as stream:
            with tarfile.open(fileobj=stream, mode='w', dereference=True) as archive:
                binary = '/usr/bin/sleep'
                archive.add(binary, arcname='sleep')
                for part in subprocess.check_output(['ldd', binary], text=True).split():
                    if part.startswith('/'):
                        archive.add(part, arcname=part.lstrip('/'))
            cli('import', '-', 'rk-target:local', content=stream.getvalue())
        assert cli('volume', 'create', volume) == volume
        cid = cli('create', '--pull=never', '--network=none', '--cap-drop=ALL', '--read-only',
                  'rk-target:local', '/sleep', '480')
        assert re.fullmatch('[0-9a-f]{64}', cid)
        seed_routes.add('/containers/' + cid + '/start')
        assert cli('start', cid) == cid
    finally:
        seed_routes.clear()
    env.update(EventAlerts__DockerApiProbeEnabled='false', EventAlerts__DockerInventoryProbeEnabled='false',
               EventAlerts__DockerVersionProbeEnabled='false', EventAlerts__DockerNetworkInspectProbeEnabled='false',
               EventAlerts__DockerContainerInspectId=cid, EventAlerts__DockerContainerStatsId=cid,
               EventAlerts__DockerVolumeInspectName=volume)
    for label, path in [('container_inspect', f'containers/{cid}/json'),
                        ('container_stats', f'containers/{cid}/stats?stream=false&one-shot=true'),
                        ('volume_inspect', f'volumes/{volume}')]:
        events = tuple(threading.Event() for _ in range(4))
        target_requests['/v1.47/' + path] = targets[label] = events
    check('private Docker container and local volume created offline, fixture write permissions closed')


def run_targets():
    global processes

    def steps():
        with sqlite3.connect(f"file:{server / env['EventAlerts__DatabasePath']}?mode=ro", uri=True) as db:
            values = dict(db.execute("SELECT source_name, sequence FROM event_source_checkpoints"))
        return tuple(values.get('docker-' + name.replace('_', '-')) for name in targets)

    def expect(expected, offline):
        deadline = time.monotonic() + 50
        while steps() != expected:
            assert worker == standby() and pid == daemon_pid()
            assert (processes[0].poll() is not None) == offline
            assert time.monotonic() < deadline, (steps(), expected, [v[0].is_set() for v in targets.values()])
            time.sleep(.25)

    unit('start')
    worker = standby()
    time.sleep(12)
    assert steps() == (None,) * 3 and not any(v[0].is_set() for v in targets.values())
    processes[0].terminate()
    processes[0].wait(timeout=20)
    expect((0, 0, 0), True)
    assert all(v[0].is_set() for v in targets.values())
    check('no standby reads with Core up, three independent real Engine baselines with Core down')
    for _, block, _, _ in targets.values():
        block.set()
    expect((1, 1, 1), True)
    for _, block, refuse, _ in targets.values():
        refuse.set()
        block.clear()
    unit('restart')
    previous, worker = worker, standby()
    assert previous != worker
    for _, _, _, denied in targets.values():
        denied.clear()
    assert all(v[3].wait(20) for v in targets.values())
    assert steps() == (1, 1, 1)
    check('three simultaneous timeouts, restarted standby and denied reads retained all open incidents')
    stop()
    processes = start()
    ids = {}
    for name in targets:
        kind = 'docker.' + name + '_timeout'
        incidents = [a for a in api('event-alerts/alerts')['items'] if a['type'] == kind]
        alert, = incidents
        assert alert['occurrenceCount'] == 1 and alert['status'].lower() == 'open'
        ids[name] = alert['alertId']
    for pos, (_, _, refuse, _) in enumerate(targets.values(), 1):
        refuse.clear()
        expect((2,) * pos + (1,) * (3 - pos), False)
    for name in targets:
        kind = 'docker.' + name + '_timeout'
        history = api('event-alerts/events?type=' + kind)['items']
        assert [row['problemCode'] for row in history] == ['docker.' + name + '_recovered', kind]
        alert, = [a for a in api('event-alerts/alerts')['items'] if a['type'] == kind]
        assert alert['alertId'] == ids[name] and alert['status'].lower() == 'resolved' and alert['occurrenceCount'] == 1
        public = json.dumps([history, alert])
        assert not any(env[key] in public for key in ('EventAlerts__DockerContainerInspectId','EventAlerts__DockerVolumeInspectName'))
        assert all(not row.get('evidence') for row in history)
        check(name + ' one warning, one independent recovery under Core, no evidence or raw target')
    assert worker == standby() and pid == daemon_pid()
    unit('stop')
    stop()
    check('systemd docker acceptance')
