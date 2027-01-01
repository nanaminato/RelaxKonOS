"""Run against a read-only Linux server payload in a disposable, offline container."""
import base64
import fcntl
import json
import os
from pathlib import Path
import secrets
import shutil
import subprocess
import sys
import tempfile
import uuid


def check(label, code, marker=None, args=("postgresql-backup-once",)):
    result = subprocess.run([exe, *args], cwd=server, env=env, capture_output=True, timeout=20)
    assert result.returncode == code, (label, result.returncode)
    if marker:
        assert ("database.backup_" + marker).encode() in result.stdout.splitlines(), label
    print("PASS", label, code, marker or "")


if os.geteuid() == 0 or not __debug__:
    raise SystemExit("Use a non-root user with assertions enabled")
os.umask(0o077)
with tempfile.TemporaryDirectory(dir=".") as work:
    server = Path(work).resolve() / "server"
    shutil.copytree(sys.argv[1], server)
    exe = server / "RelaxKonOS.Server"
    exe.chmod(0o700)
    data = server / "data"
    modules = data / "module-management"
    database = data / "identity.db"
    env = dict(PATH=os.environ["PATH"], HOME=str(data), DOTNET_ENVIRONMENT="Production",
               Server__Mode="system", Identity__LinuxPamTransport="helper", Privileges__Backend="helper",
               PrivilegedHelper__SocketPath=str(data/"missing.sock"), Storage__Provider="sqlite",
               Storage__DatabasePath=str(database), Modules__Database__Enabled="true",
               Observability__LogDirectory=str(data/"logs"), Observability__AuditDatabasePath=str(data/"audit.db"),
               Observability__InstanceId=str(uuid.uuid4()),
               Observability__AuditHmacKey=base64.b64encode(secrets.token_bytes(32)).decode(),
               GuardianAgent__Enabled="false", Certificate__StorageRoot=str(data/"certificates"))
    for verb in ("postgresql-backup-once", "proxy-expiry-worker", "terminal-worker",
                 "mihomo-version-worker", "check-data-purge", "tailscale-recovery-console"):
        check(verb, 64, args=(verb, "extra", "extra"))
    modules.mkdir(parents=True, exist_ok=True)
    lock = modules/"host.lock"
    state = modules/"state.json"
    check("missing owner", 78)
    assert not state.exists() and not lock.exists()
    doc = dict(serviceId=uuid.uuid4().hex, revision="fixture", enabledIds=[], policies={}, plans=[], operations=[])
    state.write_text(json.dumps(doc))
    with lock.open("xb") as handle:
        fcntl.flock(handle, fcntl.LOCK_EX)
        check("concurrent owner", 0, "owner_busy")
    check("disabled", 0, "not_enabled")
    doc["enabledIds"].append("relaxkonos.database")
    state.write_text(json.dumps(doc))
    original = state.read_bytes()
    startup = modules/"package-startup.json"
    startup.touch()
    check("unsettled startup", 78)
    startup.unlink()
    check("missing database", 78)
    assert not database.exists()
    database.touch()
    check("absent helper", 75, "unverified")
    assert state.read_bytes() == original and database.stat().st_size == 0
    print("PASS no module publication or database initialization")
