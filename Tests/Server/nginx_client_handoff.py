"""Optional native client handoff. This runs inside the private nginx acceptance boot."""
import os
from pathlib import Path
import select
import socket
import socketserver
import threading
import time


class CoreStream(socketserver.BaseRequestHandler):
    def handle(self):
        with socket.create_connection(('127.0.0.1', self.server.core_port), timeout=10) as core:
            self.request.settimeout(30)
            while True:
                readable, _, _ = select.select([self.request, core], [], [], 90)
                if not readable:
                    return
                for source in readable:
                    data = source.recv(65536)
                    if not data:
                        return
                    (core if source is self.request else self.request).sendall(data)


def verify_clients(secret, verify, *, core_port=15514, by_stage=False, desktop_only=False, android_only=False, android_takeover=False, after_android=False):
    assert core_port in (15514, 5000)
    # Only the SSH operator can reach this directory. Never listen on a host network interface.
    root = Path('/opt/nginx-clients')
    owner = root.stat()
    assert owner.st_mode & 0o777 == 0o700
    if after_android:
        # The original socket and login must be gone. Only the three
        # non-sensitive acknowledgements survive the first client.
        assert desktop_only and by_stage and core_port == 5000
        assert {p.name for p in root.iterdir()} == {"android.verified", "removed", "closed"}
    else:
        assert not list(root.iterdir())
    endpoint = root/'core.sock'
    login = root/'login'
    # Set permissions at bind time. The mounted directory belongs to the operator,
    # so the root fixture must never chmod a pathname after creation.
    previous = os.umask(0o177)
    try:
        listener = socketserver.ThreadingUnixStreamServer(str(endpoint), CoreStream)
    finally:
        os.umask(previous)
    with listener as relay:
        relay.core_port = core_port
        relay.daemon_threads = True
        os.chown(endpoint, owner.st_uid, owner.st_gid, follow_symlinks=False)
        threading.Thread(target=relay.serve_forever, daemon=True).start()
        try:
            with login.open('xb', buffering=0) as credentials:
                os.fchmod(credentials.fileno(), 0o600)
                credentials.write(secret.encode('ascii'))
                os.fchown(credentials.fileno(), owner.st_uid, owner.st_gid)
            stages = [('desktop', 18085), ('android', 18084), ('handoff', 18084)]
            assert not (desktop_only and android_only)
            assert not android_takeover or (android_only and by_stage)
            if desktop_only:
                stages = stages[:1]
            elif android_only:
                stages = stages[1:2]
                if android_takeover:
                    stages.insert(0, ('takeover', 18084))
            for client, port in stages:
                deadline = time.monotonic() + 100
                while not (root/client).exists():
                    assert not (root/'abort').exists(), 'client aborted'
                    assert time.monotonic() < deadline, client
                    time.sleep(.1)
                verify(client if by_stage else port)
                (root/(client + '.verified')).touch(mode=0o600, exist_ok=False)
        finally:
            relay.shutdown()
            login.unlink(missing_ok=True)
            endpoint.unlink(missing_ok=True)
