"""Use the private Engine only. No registry or host mounts in the test container."""
import hashlib
import io
import tarfile

targets = {}


def configure_targets():
    probe = None
    if not isolated_docker_vm:
        assert mobile and Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
        probe = Path('/opt/docker-probe').read_text().strip()
        assert probe in ('container_inspect', 'image_inspect', 'target_network_inspect', 'volume_inspect')
    assert {item[1] for item in socket.if_nameindex()} == {'lo'}
    assert '--bridge=none' in Path('/etc/systemd/system/docker.service').read_text()
    assert daemon_pid() == pid and not target_requests

    def cli(*args, content=None):
        return subprocess.check_output(['docker', '--host', 'unix:///run/docker.sock', *args],
                                       input=content, timeout=40).decode().strip()

    # Permit the fixture's setup endpoints only until the disposable resources exist.
    volume = 'rk-private-target'
    cid = image = network = ''
    try:
        if probe in (None, 'volume_inspect'):
            seed_routes.add('/volumes/create')
            assert cli('volume', 'create', volume) == volume
        if probe in (None, 'target_network_inspect'):
            network = cli('network', 'inspect', '--format', '{{.Id}}', 'host')
            assert re.fullmatch('[0-9a-f]{64}', network)
        if probe in (None, 'image_inspect', 'container_inspect'):
            seed_routes.add('/images/create')
            with io.BytesIO() as stream:
                with tarfile.open(fileobj=stream, mode='w', dereference=True) as archive:
                    binaries = {'sleep': '/usr/bin/sleep'}
                    if isolated_docker_vm:
                        binaries['sh'] = '/bin/sh'
                    dependencies = set()
                    for name, binary in binaries.items():
                        archive.add(binary, arcname=name)
                        dependencies.update(part for part in subprocess.check_output(['ldd', binary], text=True).split()
                                            if part.startswith('/'))
                    for part in sorted(dependencies):
                        archive.add(part, arcname=part.lstrip('/'))
                image = cli('import', '-', 'rk-target:local', content=stream.getvalue())
                assert re.fullmatch('sha256:[0-9a-f]{64}', image)
        if probe in (None, 'container_inspect'):
            seed_routes.add('/containers/create')
            command = ['/sh', '-c', 'echo rk-log-fixture; exec /sleep 480'] if isolated_docker_vm else ['/sleep', '480']
            cid = cli('create', '--pull=never', '--network=none', '--cap-drop=ALL', '--read-only',
                      'rk-target:local', *command)
            assert re.fullmatch('[0-9a-f]{64}', cid)
        if isolated_docker_vm:
            seed_routes.add('/containers/' + cid + '/start')
            assert cli('start', cid) == cid
            for _ in range(30):
                if cli('logs', '--tail', '1', cid) == 'rk-log-fixture':
                    break
                time.sleep(.1)
            else:
                raise AssertionError('Expected a nonempty container log before enabling the zero-line probe')
            check('container log populated before zero-line monitoring')
    finally:
        seed_routes.clear()
    env.update(EventAlerts__DockerApiProbeEnabled='false', EventAlerts__DockerInventoryProbeEnabled='false',
               EventAlerts__DockerVersionProbeEnabled='false', EventAlerts__DockerNetworkInspectProbeEnabled='false')
    if probe in (None, 'image_inspect'):
        env['EventAlerts__DockerImageInspectId'] = image
    if network:
        env['EventAlerts__DockerTargetNetworkInspectId'] = network
    if cid:
        env['EventAlerts__DockerContainerInspectId'] = cid
    if isolated_docker_vm:
        env['EventAlerts__DockerContainerStatsId'] = cid
        env['EventAlerts__DockerContainerLogsId'] = cid
    if probe in (None, 'volume_inspect'):
        env['EventAlerts__DockerVolumeInspectName'] = volume
    for label, path in [('container_inspect', f'containers/{cid}/json'),
                        ('container_stats', f'containers/{cid}/stats?stream=false&one-shot=true'),
                        ('container_logs', f'containers/{cid}/logs?stdout=true&stderr=true&follow=false&tail=0'),
                        ('image_inspect', f'images/{image}/json'),
                        ('target_network_inspect', f'networks/{network}'),
                        ('volume_inspect', f'volumes/{volume}')]:
        if probe and label != probe:
            continue
        source = 'docker-' + label.replace('_', '-')
        instance = uuid.UUID(env['Observability__InstanceId']).hex
        key = f'{instance}:{source}:{path}'.encode()
        target_instances[source] = uuid.UUID(bytes_le=hashlib.sha256(key).digest()[:16]).hex
        events = tuple(threading.Event() for _ in range(4))
        target_requests['/v1.47/' + path] = targets[label] = events
    check('Docker setup closed: ' + ', '.join(targets))


def run_targets():
    global processes

    def steps():
        return tuple(checkpoint(source) for source in target_instances)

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
    assert steps() == (None,) * len(targets) and not any(v[0].is_set() for v in targets.values())
    processes[0].terminate()
    processes[0].wait(timeout=20)
    expect((0,) * len(targets), True)
    assert all(v[0].is_set() for v in targets.values())
    check('no standby reads with Core up, real Engine baselines with Core down')
    for _, block, _, _ in targets.values():
        block.set()
    expect((1,) * len(targets), True)
    if isolated_docker_vm:
        assert len(targets) == 6 and target_overlap.is_set()
        check('all six distinct Engine requests overlapped during standby delays')
    for _, block, refuse, _ in targets.values():
        refuse.set()
        block.clear()
    unit('restart')
    previous, worker = worker, standby()
    assert previous != worker
    for _, _, _, denied in targets.values():
        denied.clear()
    assert all(v[3].wait(20) for v in targets.values())
    assert steps() == (1,) * len(targets)
    check('timeout observed, restarted standby and denied reads retained all open incidents')
    stop()
    processes = start()
    ids = {}
    for name in targets:
        kind = 'docker.' + name + '_timeout'
        incidents = [a for a in api('event-alerts/alerts')['items'] if a['type'] == kind]
        alert, = incidents
        assert alert['occurrenceCount'] == 1 and alert['status'].lower() == 'open'
        ids[name] = alert['alertId']
    for pos, (name, (_, _, refuse, _)) in enumerate(targets.items(), 1):
        if mobile:
            verify_mobile('docker-' + name.replace('_', '-'), 'docker.' + name + '_timeout', refuse)
        else:
            refuse.clear()
        expect((2,) * pos + (1,) * (len(targets) - pos), False)
    for name in targets:
        kind = 'docker.' + name + '_timeout'
        history = api('event-alerts/events?type=' + kind)['items']
        assert [row['problemCode'] for row in history] == ['docker.' + name + '_recovered', kind]
        alert, = [a for a in api('event-alerts/alerts')['items'] if a['type'] == kind]
        assert alert['alertId'] == ids[name] and alert['status'].lower() == 'resolved' and alert['occurrenceCount'] == 1
        public = json.dumps([history, alert])
        identifiers = ('EventAlerts__DockerContainerInspectId', 'EventAlerts__DockerContainerStatsId',
                       'EventAlerts__DockerContainerLogsId', 'EventAlerts__DockerImageInspectId',
                       'EventAlerts__DockerTargetNetworkInspectId', 'EventAlerts__DockerVolumeInspectName')
        assert not any(env[key] in public for key in identifiers if key in env)
        assert 'rk-log-fixture' not in public
        assert all(not row.get('evidence') for row in history)
        check(name + ' one warning, one independent recovery under Core, no evidence or raw target')
    assert worker == standby() and pid == daemon_pid()
    unit('stop')
    stop()
    check('systemd docker acceptance')
