"""Start the published Linux Docker observer alone inside an isolated container."""
import base64
import fcntl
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
owner = Path("/run/relaxkonos-docker-watch/owner")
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
cmd = [str(server / "RelaxKonOS.Server"), "docker-watch-worker"]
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
    with subprocess.Popen(cmd, **options) as worker:
        try:
            limit = time.monotonic() + 12
            while not held():
                assert worker.poll() is None and time.monotonic() < limit, worker.returncode
                time.sleep(.05)
            assert subprocess.run(cmd, **options, timeout=12).returncode == 75
            time.sleep(6)
            assert worker.poll() is None and held()
            assert not any(line.split()[3] == "0A" for net in ("tcp", "tcp6")
                           for line in Path("/proc/net/" + net).read_text().splitlines()[1:])
        finally:
            if worker.poll() is None:
                worker.terminate()
                worker.wait(timeout=10)
        assert worker.returncode == 0 and not held()
    print("PASS Docker observer generation", cycle + 1, "uid", os.getuid(),
          "four list switches, owner exclusive, duplicate exit 75, no TCP listener, graceful exit 0.")
