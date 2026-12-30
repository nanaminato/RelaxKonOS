"""Exercise real external services only in linux_system_guardian_boot.sh's disposable root."""
import hashlib
import http.client
import os
from pathlib import Path
import socket
import subprocess
import time
import uuid


def exercise(install, remove, program, data, pid):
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
    print('PASS LinuxSystem independent Nginx and Squid lifecycle')
