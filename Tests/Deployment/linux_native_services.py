"""Exercise real external services only in linux_system_guardian_boot.sh's disposable root."""
import hashlib
import http.client
import json
import os
from pathlib import Path
import socket
import shutil
import subprocess
import time
import uuid


def exercise_personal(bundle, verify):
    home = Path('/home/rktest')
    state = home / 'state/relaxkonos'
    program = home / 'data/relaxkonos/server'
    env = dict(PATH='/usr/sbin:/usr/bin:/sbin:/bin', USER='rktest', LOGNAME='rktest', HOME=str(home),
               XDG_CONFIG_HOME=str(home / 'config'), XDG_STATE_HOME=str(home / 'state'),
               XDG_CACHE_HOME=str(home / 'cache'), XDG_DATA_HOME=str(home / 'data'))
    assert home.stat().st_uid == 1100 and not state.exists() and not program.exists()

    def engine(*args, uncertain=False):
        result = subprocess.run([bundle / 'deployment/user/relaxkon', *args], env=env, cwd=home,
                                user=1100, group=1100, extra_groups=[], capture_output=True, timeout=100)
        if uncertain:
            if args[0] == 'stop':
                assert result.returncode == 1
            else:
                assert result.returncode == 64 and b'Server identity is uncertain' in result.stderr
        elif result.returncode:
            raise AssertionError(('LinuxUser', args[0], result.returncode))

    def install(guardian=False):
        engine('install', '--bundle', str(bundle), '--port', '18082', '--guardian-enabled', str(guardian).lower())
        engine('status')
        process = int((state / 'run/server.pid').read_text())
        assert process > 1 and Path(f'/proc/{process}').stat().st_uid == 1100
        assert Path(f'/proc/{process}/exe').samefile(program / 'current/server/RelaxKonOS.Server')
        client = http.client.HTTPConnection('127.0.0.1', 18082, timeout=5)
        try:
            client.request('GET', '/healthz')
            assert client.getresponse().status == 200
        finally:
            client.close()
        return json.loads((state / 'install-state.json').read_text())['installationId']

    def guardian_identity():
        path = program.parent / 'guardian'
        process = int((path / 'run/guardian.pid').read_text())
        proc = Path(f'/proc/{process}')
        assert process > 1 and proc.stat().st_uid == 1100
        assert (proc / 'exe').samefile(path / 'program/RelaxKonOS.Guardian.Agent')
        stamp = (path / 'run/guardian.starttime').read_bytes().strip()
        assert stamp == (proc / 'stat').read_bytes().rsplit(b') ', 1)[1].split()[19]
        return process, stamp

    def uninstall(purge, keep=False):
        process = int((state / 'run/server.pid').read_text())
        engine('uninstall', *(['--delete-data', '--confirm-delete-data'] if purge else ['--retain-data']),
               *(['--keep-guardian'] if keep else []))
        assert not program.exists() and not (state / 'run/server.pid').exists()
        assert not Path(f'/proc/{process}/exe').exists()
        assert state.exists() != purge

    if shutil.which('awk', path=env['PATH']) is None:
        print('PASS LinuxUser fixture has no awk on the launcher path')
    first = install()
    record = state / 'run/server.starttime'
    process = int((state / 'run/server.pid').read_text())
    stamp = record.read_bytes()
    expected = Path(f'/proc/{process}/stat').read_bytes().rsplit(b') ', 1)[1].split()[19]
    assert stamp.strip() == expected and record.stat().st_uid == 1100
    try:
        record.write_bytes(str(int(expected) + 1).encode() + b'\n')
        engine('status', uncertain=True)
        engine('start', uncertain=True)
        engine('stop', uncertain=True)
        assert Path(f'/proc/{process}/exe').samefile(program / 'current/server/RelaxKonOS.Server')
    finally:
        record.write_bytes(stamp)
    engine('status')
    print('PASS LinuxUser start time matched proc, drift refused status, duplicate start and stop, restored identity healthy')
    verify('after first personal installation')
    uninstall(False)
    verify('after retained personal uninstall')
    assert install() == first
    verify('after same-identity personal reinstall')
    uninstall(True)
    verify('after first personal purge')
    second = install(guardian=True)
    assert second != first
    agent = guardian_identity()
    verify('after new-identity personal reinstall')
    uninstall(False, keep=True)
    assert guardian_identity() == agent
    verify('while the retained personal Guardian runs alone')
    assert install(guardian=True) == second and guardian_identity() == agent
    verify('after personal Guardian handback')
    uninstall(True)
    assert not Path(f'/proc/{agent[0]}/exe').exists()
    print('PASS LinuxUser same agent and start time across retention and handback, stopped on final purge')
    verify('after final personal purge')


def exercise(install, remove, program, data, pid, bundle):
    if (Path('/run/systemd/container').read_text().strip() != 'systemd-nspawn'
            or {name for _, name in socket.if_nameindex()} != {'lo'}
            or program.exists() or data.exists()):
        raise RuntimeError('Expected an empty private Linux installation')
    services = ('nginx.service', 'squid.service')
    originals = {}

    def create(path, content):
        file = Path(path)
        file.parent.mkdir(parents=True, exist_ok=True)
        with file.open('x') as output:
            output.write(content)
            os.fchmod(output.fileno(), 0o644)
        originals[file] = (file.stat().st_ino, hashlib.sha256(file.read_bytes()).digest())

    def unit(name, command):
        create('/etc/systemd/system/' + name, '[Unit]\nDefaultDependencies=no\n[Service]\n'
               'Type=simple\nRestart=no\nExecStart=' + command + '\n')

    marker = uuid.uuid4().hex
    create('/srv/site/probe', marker)
    create('/etc/nginx/nginx.conf', """user nobody nogroup;
worker_processes 1;
error_log stderr;
pid /run/nginx.pid;
events { worker_connections 128; }
http {
    access_log off;
    client_body_temp_path /tmp/ng-body;
    proxy_temp_path /tmp/ng-proxy;
    fastcgi_temp_path /tmp/ng-fastcgi;
    uwsgi_temp_path /tmp/ng-uwsgi;
    scgi_temp_path /tmp/ng-scgi;
    server { listen 127.0.0.1:18081; root /srv/site; }
}
""")
    create('/etc/squid/squid.conf', """http_port 127.0.0.1:12345
visible_hostname independent-local-proxy
acl local_client src 127.0.0.1/32
acl local_origin dst 127.0.0.1/32
acl origin_port port 18081
http_access allow local_client local_origin origin_port
http_access deny all
cache deny all
access_log stdio:/var/log/squid/access.log squid
shutdown_lifetime 1 seconds
""")
    unit(services[0], '/usr/sbin/nginx -g "daemon off;"')
    unit(services[1], '/usr/sbin/squid -N -f /etc/squid/squid.conf')

    def request(proxy):
        connection = http.client.HTTPConnection('127.0.0.1', 12345 if proxy else 18081, timeout=4)
        try:
            target = '/probe?' + uuid.uuid4().hex
            connection.request('GET', ('http://127.0.0.1:18081' if proxy else '') + target,
                               headers={'Cache-Control': 'no-cache'})
            response = connection.getresponse()
            assert response.status == 200 and response.read(256) == marker.encode()
        finally:
            connection.close()

    def processes():
        result = []
        for service in services:
            process = int(subprocess.check_output(['systemctl', 'show', '-p', 'MainPID', '--value', service]))
            assert process > 1
            proc = Path('/proc') / str(process)
            assert (proc / 'exe').samefile('/usr/sbin/' + service.split('.')[0])
            result.append((process, (proc / 'stat').read_text().rsplit(')', 1)[1].split()[19]))
        return result

    def verify(phase):
        assert processes() == before
        for path, stamp in originals.items():
            assert not path.is_symlink() and (path.stat().st_ino, hashlib.sha256(path.read_bytes()).digest()) == stamp
        request(False)
        request(True)
        assert processes() == before
        print('PASS independent Nginx and Squid main processes, units, configs, site, direct and proxy requests', phase)

    def systemctl(*args):
        subprocess.run(['systemctl', *args], check=True, timeout=25)

    systemctl('daemon-reload')
    try:
        systemctl('start', *services)
        for attempt in range(100):
            try:
                request(False)
                request(True)
                break
            except OSError:
                time.sleep(.2)
        else:
            raise RuntimeError('External services failed to start')
        before = processes()
        verify('before platform installation')
        personal = Path('/opt/test-native-user').is_file()
        if personal:
            exercise_personal(bundle, verify)
        else:
            first = install()
            verify('after first installation')
            remove(installation=first)
            assert not program.exists() and data.is_dir() and not pid('server') and not pid('guardian')
            verify('after retained uninstall')
            assert install() == first
            verify('after same-identity reinstall')
            remove('--remove-data', installation=first)
            assert not program.exists() and not data.exists() and not pid('server') and not pid('guardian')
            verify('after first purge')
            second = install()
            assert second != first
            verify('after new-identity reinstall')
            remove('--remove-data', installation=second)
            assert not program.exists() and not data.exists() and not pid('server') and not pid('guardian')
            verify('after final purge')
    finally:
        systemctl('stop', *services)
    mode = 'LinuxUser' if personal else 'LinuxSystem'
    print('PASS', mode, 'independent Nginx and Squid lifecycle')
