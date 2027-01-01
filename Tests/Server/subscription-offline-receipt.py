"""Disposable Linux container only. Read-only Server payload and private tmpfs mounts."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import sqlite3
import subprocess
import uuid
import time

root = Path("/fixture")
config = Path("/etc/relaxkonos/proxy")
grants = config.parent/"subscription-refresh.json"
if not __debug__ or not all(p.is_mount() and not any(p.iterdir()) for p in (root, config)):
    raise SystemExit("Requires an isolated unprivileged container with empty mounts")
# Only container setup writes the root-owned grant. All Server invocations
# and the fixture data use the unprivileged account.
authorized = uuid.uuid4() if os.getuid() == 0 else None
if authorized:
    if not config.parent.is_mount() or list(config.parent.iterdir()) != [config]:
        raise SystemExit("Requires a private grant mount")
    with grants.open("x") as stream:
        json.dump([str(authorized)], stream)
    grants.chmod(0o644)
    os.setgroups([])
    os.setgid(1654)
    os.setuid(1654)
os.umask(0o077)
server = root/"server"
shutil.copytree("/candidate", server)
exe = server/"RelaxKonOS.Server"
exe.chmod(0o700)
modules = server/"data/module-management"
modules.mkdir(parents=True)
(modules/"host.lock").touch()
(modules/"state.json").write_text(json.dumps(dict(serviceId=uuid.uuid4().hex, revision="fixture",
    enabledIds=["relaxkonos.proxy"], policies={}, plans=[], operations=[])))
task, op, profile = uuid.uuid4(), uuid.uuid4(), uuid.uuid4()
stamp = "2027-01-01T00:02:03.0000000+00:00"
slot = 1798761600
profiles = config/"profiles"
profiles.mkdir()
path = profiles/(profile.hex+".yaml")
body = f"# RelaxKonOS draft refresh {op.hex}\nmode: rule\n".encode()
path.write_bytes(body)
database = root/"receipt.db"
env = dict(PATH=os.environ["PATH"], HOME=str(root), DOTNET_ENVIRONMENT="Production", Server__Mode="system",
           Identity__LinuxPamTransport="helper", Privileges__Backend="helper", Storage__Provider="sqlite",
           Storage__DatabasePath=str(database), Modules__Proxy__Enabled="true")
db = sqlite3.connect(database, isolation_level=None)
db.executescript("""
    CREATE TABLE proxy_profiles(profile_id TEXT, is_active INTEGER);
    CREATE TABLE proxy_subscriptions(subscription_id TEXT, profile_id TEXT, protected_url TEXT,
        pending_draft_operation_id TEXT, pending_draft_identity TEXT, pending_draft_retrieved_at TEXT,
        pending_draft_previous_identity TEXT, pending_draft_abandoning INTEGER, pending_draft_executor TEXT,
        pending_draft_slot INTEGER, last_draft_refresh_operation_id TEXT, last_draft_not_applied_at TEXT,
        last_updated_at TEXT, updated_at TEXT, last_draft_executor TEXT, last_draft_slot INTEGER);
    CREATE TABLE p4_task_claims(TaskId TEXT,SlotUtc INTEGER,ExecutorId TEXT,OperationId TEXT,State TEXT);
""")
db.execute("INSERT INTO proxy_profiles VALUES (?,0)", (str(profile),))
db.execute("""INSERT INTO proxy_subscriptions VALUES
    (?,?, 'unreadable',?,?,?,?,0,'mihomo.draft.core',?,NULL,NULL,NULL,NULL,NULL,NULL)""",
    (str(task), str(profile), str(op), hashlib.sha256(body).hexdigest().upper(), stamp, "A"*64, slot))
db.execute("INSERT INTO p4_task_claims VALUES (?,?,'mihomo.draft.core',?,'Pending')",
           (str(task).upper(), slot, str(op).upper()))


def reconcile(label, code):
    before = list(db.iterdump())
    result = subprocess.run([exe, "subscription-reconcile-draft", str(task), str(op)], cwd=server,
                            env=env, capture_output=True, timeout=40)
    assert result.returncode == code, (label, result.returncode)
    if code:
        assert list(db.iterdump()) == before
    else:
        assert b"proxy.subscription_schedule_draft_closed" in result.stdout.splitlines()
    assert path.read_bytes() == body and list(profiles.iterdir()) == [path]
    print("PASS", label, code)


db.execute("UPDATE p4_task_claims SET ExecutorId='mihomo.draft.offline'")
reconcile("changed owner", 75)
db.execute("UPDATE p4_task_claims SET ExecutorId='mihomo.draft.core',SlotUtc=SlotUtc+3600")
reconcile("changed slot", 75)
db.execute("UPDATE p4_task_claims SET SlotUtc=SlotUtc-3600")
db.execute("UPDATE proxy_subscriptions SET pending_draft_executor=NULL")
reconcile("missing checkpoint owner", 78)
db.execute("UPDATE proxy_subscriptions SET pending_draft_executor='mihomo.draft.core'")
reconcile("original revoked draft", 0)
assert db.execute("SELECT State FROM p4_task_claims").fetchall() == [("Completed",)]
assert db.execute("""SELECT last_draft_refresh_operation_id,last_draft_slot,last_draft_executor,last_updated_at,
    pending_draft_executor,pending_draft_slot,pending_draft_operation_id FROM proxy_subscriptions""").fetchall() == [
        (str(op), slot, "mihomo.draft.core", stamp, None, None, None)]
reconcile("replay", 75)

if authorized:
    # Core stopped after writing a second draft. The grant is still active.
    # A current slot avoids needing any network, secrets, or runtime.
    second = uuid.uuid4()
    profile = uuid.uuid4()
    target = profiles/(profile.hex+".yaml")
    payload = f"# RelaxKonOS draft refresh {second.hex}\nmode: rule\n".encode()
    target.write_bytes(payload)
    current = int(time.time()) // 3600 * 3600
    db.execute("INSERT INTO proxy_profiles VALUES (?,0)", (str(profile),))
    db.execute("""INSERT INTO proxy_subscriptions VALUES
        (?,?, 'unreadable',?,?,?,?,0,'mihomo.draft.core',?,NULL,NULL,NULL,NULL,NULL,NULL)""",
        (str(authorized), str(profile), str(second), hashlib.sha256(payload).hexdigest().upper(), stamp, "A"*64, current))
    db.execute("INSERT INTO p4_task_claims VALUES (?,?,'mihomo.draft.core',?,'Pending')",
               (str(authorized).upper(), current, str(second).upper()))
    for index in range(2):
        result = subprocess.run([exe, "subscription-refresh-once"], cwd=server, env=env,
                                capture_output=True, timeout=40)
        status = [line for line in result.stdout.splitlines() if line.startswith(b"proxy.subscription_schedule_")]
        assert result.returncode == 0 and status == [b"proxy.subscription_schedule_already_completed"], (
            result.returncode, [s for s in status if len(s) < 80])
        assert db.execute("""SELECT last_draft_executor,last_draft_slot,last_draft_refresh_operation_id,
            pending_draft_operation_id FROM proxy_subscriptions WHERE subscription_id=?""",
            (str(authorized),)).fetchall() == [("mihomo.draft.core", current, str(second), None)]
        assert db.execute("SELECT State FROM p4_task_claims WHERE TaskId=?",
                          (str(authorized).upper(),)).fetchall() == [("Completed",)]
        assert target.read_bytes() == payload
        print("PASS offline pass", index + 1, "original Core receipt, no new slot")
db.close()
