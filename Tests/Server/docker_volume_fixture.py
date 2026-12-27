"""An Engine VolumeDriver test double used only inside a private nspawn root."""
import http.server
import json
import os
from pathlib import Path
import socket
import socketserver
import threading

DRIVER = 'rkfixture'


def start_driver():
    assert os.environ.get('container') == 'systemd-nspawn'
    assert os.environ.get('RK_PRIVATE_RESOURCES') == '1'
    assert {name for _, name in socket.if_nameindex()} == {'lo'}
    assert not Path('/run/docker.sock').exists()
    root = Path('/run/docker/plugins')
    root.mkdir(parents=True, exist_ok=True)
    volumes = {}
    events = []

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
                volumes.setdefault(name, dict(Name=name, Mountpoint='/fixture/' + name,
                                               CreatedAt='2026-01-01T00:00:00Z'))
            elif action == 'VolumeDriver.Remove' and item:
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
