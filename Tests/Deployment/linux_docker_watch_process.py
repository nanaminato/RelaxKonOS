"""Run published Linux observers without Core inside an isolated container."""
import base64
import fcntl
import json
import socket
import struct
import os
from pathlib import Path
import runpy
import subprocess
import sys
import time
import uuid

bundle = Path(sys.argv[1])
server = bundle / "payload/linux/server"
policy = runpy.run_path(str(bundle / "deployment/verify-release-inventory.py"))["linux_watch_policy"]
role = sys.argv[2] if len(sys.argv) > 2 else "docker"
assert role in ("docker", "guardian", "tunnel", "docker-handoff")
worker_name = role.split("-")[0]
owner = Path(f"/run/relaxkonos-{worker_name}-watch/owner")
assert os.getuid() != 0 and not owner.exists()
os.chdir("/tmp")
for name in ("appsettings.json", "appsettings.Production.json"):
    if (server / name).exists():
        Path(name).write_bytes((server / name).read_bytes())
env = dict(os.environ, HOME="/tmp", DOTNET_ENVIRONMENT="Production",
           PrivilegedHelper__SocketPath="/run/relaxkonos/privileged.sock",
           Observability__InstanceId=str(uuid.uuid4()), Observability__LogDirectory="/tmp/logs",
           Observability__AuditDatabasePath="/tmp/audit.db",
           Observability__AuditHmacKey=base64.b64encode(os.urandom(48)).decode(),
           Storage__DatabasePath="/tmp/server.db")
switches = ["EventAlerts__Docker" + kind + "ListProbeEnabled=true" for kind in
            ("Container", "Image", "Network", "Volume")]
settings = policy("\n".join(switches + ["EventAlerts__DockerSampleSeconds=5", "EventAlerts__Enabled=true"]))
assert len(settings) == 6
env.update(line.split("=", 1) for line in settings)
if role in ("guardian", "tunnel"):
    del env["Observability__AuditHmacKey"]
    if role == "guardian":
        env.update(GuardianAgent__Enabled="true", GuardianAgent__PipeName="relaxkonos-guardian",
                   GuardianAgent__SharedSecret=base64.b64encode(os.urandom(48)).decode())
    else:
        env.update(EventAlerts__TunnelDefinitionId=str(uuid.uuid4()), EventAlerts__TunnelServiceId=str(uuid.uuid4()))
if role == "docker-handoff":
    # Existence sentinel only. No Docker daemon, privileged operation or real host data.
    assert Path("/usr/bin/dockerd").is_file()
    management = Path("data/module-management")
    management.mkdir(parents=True)
    lock = management / "host.lock"
    lock.touch()
    state = management / "state.json"
    state.write_text(json.dumps(dict(serviceId=str(uuid.uuid4()), revision="same",
                                     enabledIds=["relaxkonos.docker"], policies={}, plans=[], operations=[])))
    env.update(ModuleManagement__Authority="managed")
cmd = [str(server / "RelaxKonOS.Server"), worker_name + "-watch-worker"]
options = dict(env=env, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def held():
    if not owner.is_file():
        return False
    with owner.open("r+b") as stream:
        try:
            fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)
            return False
        except BlockingIOError:
            return True


for cycle in range(2):
    if role == "docker-handoff":
        env["PrivilegedHelper__SocketPath"] = f"/tmp/helper-{cycle}.sock"
        listener = socket.socket(socket.AF_UNIX)
        listener.bind(env["PrivilegedHelper__SocketPath"])
        listener.listen(1)
        listener.settimeout(10)
    with subprocess.Popen(cmd, **options) as worker:
        try:
            limit = time.monotonic() + 12
            while not held():
                assert worker.poll() is None and time.monotonic() < limit, worker.returncode
                time.sleep(.05)
            if role == "docker-handoff":
                with listener.accept()[0] as peer, lock.open("r+b") as host:
                    pid, uid, _ = struct.unpack("3i", peer.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))
                    assert (pid, uid) == (worker.pid, os.getuid())
                    peer.settimeout(1)
                    assert peer.recv(4096)
                    # Simulate Core taking the real flock during a pending handshake.
                    fcntl.flock(host, fcntl.LOCK_EX | fcntl.LOCK_NB)
                    replacement = management / "new.json"
                    replacement.write_bytes(state.read_bytes())
                    replacement.replace(state)
                    print("PASS host.lock acquired before Helper reply, same-revision state replaced.")
            assert subprocess.run(cmd, **options, timeout=12).returncode == 75
            time.sleep(6)
            assert worker.poll() is None and held()
            assert not any(line.split()[3] == "0A" for net in ("tcp", "tcp6")
                           for line in Path("/proc/net/" + net).read_text().splitlines()[1:])
        finally:
            if role == "docker-handoff":
                listener.close()
            if worker.poll() is None:
                worker.terminate()
                worker.wait(timeout=10)
        assert worker.returncode == 0 and not held()
    print("PASS", role, "observer generation", cycle + 1, "uid", os.getuid(),
          "owner exclusive, duplicate exit 75, no TCP listener, graceful exit 0.")
