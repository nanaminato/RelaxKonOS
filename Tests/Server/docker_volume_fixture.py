"""An Engine VolumeDriver test double used only inside a private nspawn root."""
from datetime import datetime, timezone
import http.server
import json
import os
from pathlib import Path
import socket
import socketserver
import threading

DRIVER = 'rkfixture'


def start_driver(recover=False):
    assert os.environ.get('container') == 'systemd-nspawn'
    assert os.environ.get('RK_PRIVATE_RESOURCES') == '1'
    assert {name for _, name in socket.if_nameindex()} == {'lo'}
    assert not Path('/run/docker.sock').exists()
    root = Path('/run/docker/plugins')
    root.mkdir(parents=True, exist_ok=True)
    storage = os.environ.get('RK_PLUGIN_STORAGE') == '1'
    location = Path('/var/lib/rk-volume-data')
    metadata = Path('/var/lib/rk-volume-created')
    mounts = set()
    volumes = {}
    events = []
    if storage:
        assert not Path('/opt/nginx-clients').exists()
        if recover:
            assert location.is_dir() and not location.is_symlink() and metadata.is_file() and not metadata.is_symlink()
            volumes['plugin-data'] = dict(Name='plugin-data', Mountpoint=str(location), CreatedAt=metadata.read_text())
        else:
            assert not os.path.lexists(location) and not os.path.lexists(metadata)
    else:
        assert not recover

    class Driver(http.server.BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_POST(self):
            request = json.loads(self.rfile.read(int(self.headers.get('Content-Length', '0'))) or b'{}') or {}
            name = request.get('Name')
            action = self.path.split('/')[-1]
            events.append((action, name))
            item = volumes.get(name)
            reply = {}
            if action == 'Plugin.Activate':
                reply = dict(Implements=['VolumeDriver'])
            elif action == 'VolumeDriver.Capabilities':
                reply = dict(Capabilities=dict(Scope='global'))
            elif action == 'VolumeDriver.List':
                reply = dict(Volumes=list(volumes.values()))
            elif action == 'VolumeDriver.Get':
                reply = dict(Volume=item) if item else dict(Err='no such volume')
            elif action == 'VolumeDriver.Create' and not request.get('Opts'):
                if storage and name != 'plugin-data':
                    reply = dict(Err='unexpected storage volume')
                elif not item:
                    created = '2026-01-01T00:00:00Z'
                    if storage:
                        location.mkdir(mode=0o700)
                        created = datetime.now(timezone.utc).isoformat()
                        with metadata.open('x') as output:
                            output.write(created)
                    volumes[name] = dict(Name=name, Mountpoint=str(location) if storage else '/fixture/' + name,
                                         CreatedAt=created)
            elif action == 'VolumeDriver.Mount' and item and storage and request.get('ID'):
                mounts.add(request['ID'])
                reply = dict(Mountpoint=item['Mountpoint'])
            elif action == 'VolumeDriver.Unmount' and item and storage and request.get('ID') in mounts:
                mounts.remove(request['ID'])
            elif action == 'VolumeDriver.Remove' and item:
                if mounts:
                    reply = dict(Err='volume in use')
                else:
                    if storage:
                        # No user paths or recursive removal. Only the test writer creates this file.
                        (location / 'marker').unlink(missing_ok=True)
                        location.rmdir()
                        metadata.unlink()
                    del volumes[name]
            elif action == 'VolumeDriver.Path' and item:
                reply = dict(Mountpoint=item['Mountpoint'])
            else:
                reply = dict(Err='unsupported fixture action')
            body = json.dumps(reply).encode()
            self.send_response(200)
            self.send_header('Content-Type', 'application/vnd.docker.plugins.v1.1+json')
            self.send_header('Content-Length', str(len(body)))
            self.end_headers()
            self.wfile.write(body)

    server = socketserver.UnixStreamServer(str(root / (DRIVER + '.sock')), Driver)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    return server, volumes, events
