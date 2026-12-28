"""Exercise a deployed HTTP application and a retained, integrated system Nginx in private nspawn."""
import base64
import hashlib
import http.client
import io
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tarfile
import time
import uuid


include = Path('/etc/nginx/conf.d')
sites = include/'relaxkonos.d'
metadata = sites/'sites.json'
site = sites/'probe.conf'
instance = hashlib.sha256(b'/usr/sbin/nginx').hexdigest()[:32]
entrypoint = ['/usr/bin/python3', '-IS', '-c', '''
import _socket as sock
s = sock.socket()
s.bind(('0.0.0.0', 8080))
s.listen()
while True:
    fd, _ = s._accept()
    c = sock.socket(fileno=fd)
    try:
        if c.recv(8192):
            c.sendall(b'HTTP/1.1 200 OK\\r\\nContent-Length: 10\\r\\nConnection: close\\r\\n\\r\\nprobe-live')
    except OSError:
        pass
    finally:
        c.close()
''']


def worker_layer():
    # Package only the isolated interpreter, its encodings, socket extension and required libraries.
    import _socket
    lib = Path('/usr/lib')/('python%d.%d' % sys.version_info[:2])
    paths = [Path('/usr/bin/python3')]
    if hasattr(_socket, '__file__'):
        paths.append(Path(_socket.__file__))
    for program in paths.copy():
        linked = subprocess.check_output(['ldd', program], text=True, timeout=8)
        assert 'not found' not in linked
        for library in re.findall(r'(?<!\S)(/[^ ]+) +\(0x', linked):
            assert Path(library).resolve(strict=True).is_relative_to('/usr/lib')
            paths.append(Path(library))
    paths.extend((lib/'encodings').glob('*.py'))
    paths.extend(p for p in lib.glob('*.py') if p.is_file() and not p.is_symlink())
    buffer = io.BytesIO()
    with tarfile.open(fileobj=buffer, mode='w', format=tarfile.USTAR_FORMAT) as tar:
        for source in sorted(set(paths)):
            body = source.read_bytes()
            info = tarfile.TarInfo(str(source)[1:])
            info.mode, info.size = 0o755, len(body)
            tar.addfile(info, io.BytesIO(body))
    return buffer.getvalue()


def configure(env):
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    env['Modules__WebServer__Enabled'] = 'true'
    sites.mkdir(parents=True)
    Path('/var/lib/nginx').mkdir()
    Path('/var/log/nginx').mkdir()
    Path('/etc/nginx/nginx.conf').write_text('''user nobody nogroup;
worker_processes 1;
pid /run/nginx.pid;
events {}
http {
    access_log off;
    include /etc/nginx/conf.d/*.conf;
}
''')
    (include/'relaxkonos.conf').write_text('''# Managed by RelaxKonOS. Do not edit.
# RelaxKonOS-owned Nginx integration anchor.
include /etc/nginx/conf.d/relaxkonos.d/*.conf;
''')
    (include/'control.conf').write_text('''server {
    listen 18082;
    server_name control.test;
    location / { return 200 "retained"; }
}
''')
    metadata.write_text(json.dumps([dict(id='probe', serverId=instance, name='probe',
        bindings=[dict(domain='probe.test', port=18080)], updatedAt='2026-01-01T00:00:00Z',
        routes=[dict(path='/prior/', upstream='http://127.0.0.1:18082')])]))
    site.write_text('''# Managed by RelaxKonOS. Site: probe
server {
    listen 18080;
    server_name probe.test;
    location ^~ /prior/ {
        proxy_pass http://127.0.0.1:18082;
        proxy_http_version 1.1;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection "upgrade";
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
    }
    location / { return 404; }
}
''')
    for path in (sites, site, metadata):
        os.chown(path, 1101, 1101)
    subprocess.run(['systemctl', 'start', 'nginx'], check=True, timeout=10)


def probe(path, body):
    connection = http.client.HTTPConnection('127.0.0.1', 18080, timeout=3)
    try:
        connection.request('GET', path, headers={'Host': 'probe.test'})
        response = connection.getresponse()
        assert response.status == 200 and response.read() == body, (path, response.status)
    finally:
        connection.close()


def verify(api, docker, restart, data, repository, calls, env, handoff):
    assert data.resolve() == Path('/opt/server/data')
    assert docker('info', '--format', '{{.DockerRootDir}}') == '/var/lib/rk-docker'
    probe('/prior/', b'retained')
    prefix = 'application-deployments/'
    app = api(prefix+'applications', dict(name='probe-site', sourceKind='image', hostPort=18081,
              siteId='probe'), key=uuid.uuid4().hex)
    aid = str(uuid.UUID(app['id']))
    path = prefix+'applications/'+aid
    backup = 'backup-recovery/applications/'+aid+'/'
    request = dict(confirmed=True, source=dict(imageReference=repository+':stable'), expectedUpdatedAt=app['updatedAt'])
    operation = api(path+'/deploy', request, expected=202, key=uuid.uuid4().hex)['operationId']
    until = time.monotonic()+75
    next_check = time.monotonic()+10
    while (result := api(prefix+'operations/'+operation))['state'].lower() in ('queued', 'running'):
        if time.monotonic() >= next_check:
            next_check = time.monotonic()+20
            print('deployment progress', result['stage'], docker('ps', '-a', '--format', '{{.Status}} {{.Ports}}'), flush=True)
            for candidate in docker('ps', '-aq').splitlines():
                logs = subprocess.run(['docker', 'logs', '--tail', '5', candidate], capture_output=True, timeout=5)
                errors = re.findall(rb"(?:Error|Exception): [a-zA-Z0-9 '.:/_-]+", logs.stderr)
                print('fixture diagnostics', errors[-2:], flush=True)
            try:
                client = http.client.HTTPConnection('127.0.0.1', 18081, timeout=2)
                client.request('GET', '/')
                print('backend status', client.getresponse().status, flush=True)
                client.close()
            except (OSError, http.client.HTTPException) as error:
                print('backend status', type(error).__name__, flush=True)
        assert time.monotonic() < until, 'deployment timeout'
        time.sleep(.2)
    assert result['state'].lower() == 'succeeded', (result['stage'], result.get('problemCode'))
    current = api(path)['application']
    cid = current['containerId']
    assert current['domain'] == 'probe.test:18080' and current['siteId'] == 'probe'
    print('PASS deployed HTTP site', aid, cid, current['currentRevisionId'], flush=True)

    def observed():
        probe('/', b'probe-live')
        probe('/prior/', b'retained')
        item = json.loads(docker('inspect', '--type', 'container', cid))[0]
        assert item['State']['Running'] and item['RestartCount'] == 0
        master = int(Path('/run/nginx.pid').read_text())
        workers = Path(f'/proc/{master}/task/{master}/children').read_text().strip()
        assert workers and item['NetworkSettings']['Ports']['8080/tcp'] == [dict(HostIp='127.0.0.1', HostPort='18081')]
        return master, workers, item['State']['Pid'], item['State']['StartedAt'], len(calls)

    def snapshot():
        return {p: (p.stat().st_ino, p.stat().st_mtime_ns, p.read_bytes())
                for p in Path('/etc/nginx').rglob('*') if p.is_file()}

    time.sleep(1)
    original = observed()
    files = snapshot()
    exported = api(backup+'export-descriptor', method='POST')['data']
    raw = base64.b64decode(exported, validate=True)
    assert b'probe.test' not in raw and b'probe-site' not in raw
    print('PASS protected descriptor', hashlib.sha256(raw).hexdigest(), 'PIDs and requests', original, flush=True)

    def fresh():
        assert (data/'application-deployments/catalog.json').is_file()
        data.rename('/opt/source-private-data-'+uuid.uuid4().hex)
        data.mkdir(mode=0o700)
        os.chown(data, 1101, 1101)
        assert observed() == original and snapshot() == files

    restart(fresh)
    api(path, expected=404)
    req = dict(data=exported, confirmed=True)
    route = backup+'restore-descriptor'
    replay = uuid.uuid4().hex
    # A second application's pending definition can claim the site even without a live container.
    other = api(prefix+'applications', dict(name='other-site', sourceKind='image', hostPort=18084,
                siteId='probe'), key=uuid.uuid4().hex)
    api(route, req, expected=409, key=replay)
    api(path, expected=404)
    assert api(prefix+'applications/'+other['id'])['application']['siteId'] == 'probe'
    restart(fresh)
    api(path, expected=404)
    print('PASS existing application association blocks restore', flush=True)
    for file, change in ((metadata, lambda body: body.replace(instance.encode(), b'f'*32)),
                         (site, lambda body: body.replace(b':18081;', b':18083;')),
                         (include/'control.conf', lambda body: body+b'# changed\n')):
        before = file.read_bytes()
        changed = change(before)
        assert changed != before
        file.write_bytes(changed)
        try:
            drift = snapshot()
            api(route, req, expected=409, key=replay)
            api(path, expected=404)
            assert observed() == original and snapshot() == drift
        finally:
            file.write_bytes(before)
            os.utime(file, ns=(file.stat().st_atime_ns, files[file][1]))
        print('PASS drift refused with unchanged traffic', file.name, flush=True)
    assert snapshot() == files
    restored = api(route, req, expected=201, key=replay)
    assert restored['id'] == aid and restored['containerId'] == cid and restored['domain'] == current['domain']
    api(route, req, expected=409, key=uuid.uuid4().hex)
    restart()
    assert api(route, req, expected=201, key=replay)['id'] == aid
    view = api(path)
    assert not view['operations'] and view['application']['siteId'] == 'probe'
    assert view['application']['currentRevisionId'] == current['currentRevisionId']

    def check_session(control):
        record = api(path)['application']
        assert record['containerId'] == cid and record['domain'] == 'probe.test:18080'
        api(route, req, expected=201 if control else 403, key=replay)
        api(backup+'export-descriptor', expected=200 if control else 403, method='POST')

    handoff(check_session)
    print('PASS both sessions read original site and only new controller can export and replay', flush=True)
    assert observed() == original and snapshot() == files
    print('PASS exact route, original worker and backend, prior traffic, same-key replay and no registry calls added',
          original, flush=True)
