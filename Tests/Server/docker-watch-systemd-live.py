"""Only called by docker-alert-systemd-live after an authenticated running baseline."""
watch = 'relaxkonos-docker-watch.service'
owner = Path('/run/relaxkonos-docker-watch/owner')
unit = Path('/etc/systemd/system') / watch
assert 'ExecStart=/opt/server/RelaxKonOS.Server docker-watch-worker' in unit.read_text()
assert 'PrivateNetwork=yes' in unit.read_text()
with Path('/etc/relaxkonos/server.env').open('x') as config_file:
    os.fchmod(config_file.fileno(), 0o600)
    for key, value in env.items():
        assert '\n' not in value
        config_file.write(key + '=' + value + '\n')


def watcher_pid():
    result = int(docker_unit('show', '--value', '-p', 'MainPID', watch))
    assert result > 1 and Path(f'/proc/{result}/exe').samefile(server / 'RelaxKonOS.Server')
    assert os.stat(f'/proc/{result}').st_uid == 1101
    return result


def offline():
    processes[0].terminate()
    processes[0].wait(timeout=20)
    assert processes[1].poll() is None
    with socket.socket() as test:
        assert test.connect_ex(('127.0.0.1', 15514)) != 0


def start_watch():
    docker_unit('start', watch)
    for _ in range(60):
        if owner.exists():
            return watcher_pid()
        time.sleep(.25)
    raise AssertionError('no ownership file: ' + docker_unit('show', '-p', 'Result,ExecMainStatus', watch))


worker = start_watch()
duplicate = subprocess.run([server / 'RelaxKonOS.Server', 'docker-watch-worker'],
                           cwd=server, user=1101, group=1101, extra_groups=[], env=env,
                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=10)
assert duplicate.returncode == 75, duplicate.returncode
assert worker == watcher_pid()
check('packaged standby running as uid 1101, second process refused, Core healthy')
offline()
docker_unit('stop', 'docker.service')
stopped()
await_step(1)
stopped()
assert worker == watcher_pid() and processes[1].poll() is None
check('Core down, outage committed by standalone watch, activation socket stayed idle, sequence 1')
docker_unit('stop', watch)
replacement = start_watch()
assert replacement != worker
time.sleep(17)
assert cursor() == (1,)
stopped()
check('standby restart during outage did not duplicate event')
second = start_engine()
assert first != second
await_step(2)
assert replacement == watcher_pid() and processes[0].poll() is not None
check('new activation and two running samples resolved outage before Core restart, sequence 2')
stop()
processes = start()
incident = verify_events([event_type, 'docker.engine_recovered'])
assert replacement == watcher_pid()
check('Core resumed, authenticated replay of one resolved incident ' + str(incident))

# A disabled module must stop the standby even when the separate service
# still has its original environment enabling Docker.
stop()
env['Modules__Docker__Enabled'] = 'false'
processes = start()
offline()
docker_unit('stop', 'docker.service')
time.sleep(23)
stopped()
assert cursor() == (2,) and replacement == watcher_pid()
check('persisted Docker module disable blocked offline observation, no socket activation')
docker_unit('stop', watch)
stop()
check('systemd docker acceptance')
raise SystemExit(0)
