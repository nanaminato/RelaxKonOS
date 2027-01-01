"""Exercise the unmodified Linux system uninstaller in a private filesystem with fake systemd."""
import base64
import hashlib
import json
import os
from pathlib import Path
import secrets
import shutil
import sqlite3
import subprocess
import sys
import tempfile
import unittest
import uuid

from linux_purge_sqlite_probe import seed

REPO = Path(__file__).resolve().parents[2]
SYSTEMCTL = r"""#!/bin/bash
set -eu
if [[ $1 == show && $2 == smbd.service ]]; then
    printf 'LoadState=not-found\nActiveState=inactive\nMainPID=0\n'
    exit 0
fi
echo "$*" >>/case/calls
[[ $1 == show ]] || exit 0
case "$2" in
  relaxkonos-sing-box.service)
    printf 'LoadState=not-found\nActiveState=inactive\nMainPID=0\nFragmentPath=\n'
    exit 0 ;;
  relaxkonos-server.service|relaxkonos-proxy-expiry.service|relaxkonos-docker-watch.service|relaxkonos-guardian-watch.service|relaxkonos-tunnel-watch.service|relaxkonos-certificate-renewal.timer|relaxkonos-certificate-renewal.service|relaxkonos-postgresql-backup.timer|relaxkonos-postgresql-backup.service|relaxkonos-subscription-refresh.timer|relaxkonos-subscription-refresh.service) exe=/case/program/versions/1/server/RelaxKonOS.Server ;;
  relaxkonos-guardian.service) exe=/case/data/guardian/program/RelaxKonOS.Guardian.Agent ;;
  relaxkonos-privileged-helper.service) exe=/usr/local/lib/relaxkonos/privileged-helper/RelaxKonOS.PrivilegedHelper ;;
  *) exit 91 ;;
esac
case "$4" in
  FragmentPath) echo "/etc/systemd/system/$2" ;;
  User) echo root ;;
  LoadState,User,Group,ActiveState,MainPID)
    role=relaxkonos-server
    if [[ -f /case/wrong-user && $2 == relaxkonos-proxy-expiry.service ]]; then role=root; fi
    printf 'LoadState=loaded\nUser=%s\nGroup=relaxkonos-server\nActiveState=inactive\nMainPID=0\n' "$role" ;;
  Unit) echo "${2%.timer}.service" ;;
  ExecStart)
    arg=proxy-expiry-worker
    if [[ $2 == relaxkonos-guardian-watch.service && ! -f /case/wrong-guardian-watch ]]; then arg=guardian-watch-worker; fi
    if [[ $2 == relaxkonos-tunnel-watch.service && ! -f /case/wrong-tunnel-watch ]]; then arg=tunnel-watch-worker; fi
    if [[ $2 == relaxkonos-docker-watch.service && ! -f /case/wrong-watch ]]; then arg=docker-watch-worker; fi
    if [[ $2 == relaxkonos-certificate-renewal.service ]]; then arg=certificate-renewal-once; fi
    if [[ $2 == relaxkonos-postgresql-backup.service ]]; then arg=postgresql-backup-once; fi
    if [[ $2 == relaxkonos-subscription-refresh.service ]]; then arg=subscription-refresh-once; fi
    echo "{ path=$exe ; argv[]=$exe $arg ; }" ;;
  ActiveState) if [[ -f /case/running && $2 == relaxkonos-certificate-renewal.service ]]; then echo activating; elif [[ -f /case/subscription && $2 == relaxkonos-subscription-refresh.service ]]; then echo activating; elif [[ -f /case/backup && $2 == relaxkonos-postgresql-backup.service ]]; then echo activating; else echo inactive; fi ;;
  Environment,PassEnvironment)
    if [[ -f /case/$2.policy ]]; then echo 'Environment=RELAXKONOS_INBOUND_RECOVERY_URL=private-fixture'; fi ;;
  DropInPaths) if [[ -f /case/override && $2 == relaxkonos-server.service ]]; then echo /unexpected.conf; fi ;;
  NeedDaemonReload) if [[ -f /case/reload && $2 == relaxkonos-privileged-helper.service ]]; then echo yes; else echo no; fi ;;
  *) exit 92 ;;
esac
"""
MAINTENANCE = r"""#!/bin/bash
set -eu
if [[ $1 == coordinate-system-uninstall || $1 == resume-system-uninstall ]]; then
    exec python3 -I /case/coordinator.py "$@"
fi
if [[ ${3:-} == --maintenance=check-component-state ]]; then
    [[ $1 == --contentRoot && $2 == /case/program/versions/1/server && ! -f /case/recovery ]] || exit 66
    [[ $4 == --maintenanceDataRoot && $5 == /case/data && $6 == --maintenanceComponents && -n $7 && $# == 7 ]] || exit 64
    echo component-check-ok
    exit 0
fi
if [[ $1 == check-data-purge ]]; then
    [[ $2 == /case/data/server && ! -f /case/pending ]] || exit 66
    if [[ -f /case/late && $(grep -c '^stop relaxkonos-server.service' /case/calls) -gt 0 ]]; then exit 66; fi
    echo purge-check-ok
    exit 0
fi
[[ $3 == --maintenance=remove-managed-components && $4 == --maintenanceDataRoot && $5 == /case/data &&
   $6 == --maintenanceComponents && $DOTNET_ENVIRONMENT == Production ]] || exit 98
mkdir -p /case/data/server/deployment
python3 -I - "$7" <<'PY'
import hashlib, json, pathlib, sys, uuid
ok = not pathlib.Path('/case/fail').exists()
steps = [dict(Component=c, Succeeded=ok) for c in sys.argv[1].split(',')]
operation = str(uuid.uuid4())
revision = 'A' * 64
stages = [('FreezeConflictingWrites', operation), ('ReverifyPlanRevision', revision), ('VerifyRetainedIndependence', operation)]
for item in steps:
    stages.extend([('ProcessExplicitComponents', item['Component']), ('VerifyComponentReceipts', item['Component'])])
if pathlib.Path('/case/skip-verification').exists():
    stages.pop()
execution = dict(planId=operation, planRevision=revision, succeeded=ok, failed=[], notExecuted=[],
                 completed=[dict(stage=s, targetId=t, status='Completed') for s,t in stages])
content = json.dumps(dict(OperationId=operation, Succeeded=ok, Components=steps, Execution=execution)).encode()
if not pathlib.Path('/case/replay').exists():
    pathlib.Path('/case/data/server/deployment/component-cleanup.json').write_bytes(content)
if ok:
    print('cleanup-ok ' + hashlib.sha256(content).hexdigest().upper())
sys.exit(0 if ok else 70)
PY
"""


COORDINATOR = r"""
import json, pathlib, sys
_, command, revision, retention, choice, program, data, components, approval = sys.argv
assert (program,data)==("/case/program","/case/data")
assert command in ("coordinate-system-uninstall", "resume-system-uninstall")
prior = json.loads(input()) if command == "resume-system-uninstall" else None
root = pathlib.Path("/case")
plan = prior["planId"] if prior else "uplan-" + "a"*32
print("plan",json.dumps(dict(planId=plan,revision=revision,retention=retention,guardian=choice,components=components,businessTargets=[] if approval=="none" else ["browser.bookmarks"])),flush=True)
steps = [("freeze","FreezeConflictingWrites",plan),("revision","ReverifyPlanRevision",revision),
         ("independence","VerifyRetainedIndependence",plan)]
if components!="none":
    steps.extend([("components","ProcessExplicitComponents","batch."+components),
                  ("verify-components","VerifyComponentReceipts","batch."+components)])
if choice=="remove":
    steps.append(("guardian","RemovePrograms","executor.guardian"))
steps.append(("programs","RemovePrograms","platform.binaries"))
if retention=="delete":
    steps.append(("data","CleanPlatformData","platform.data"))
done,failed,pending=[],[],[]
data_approved=False
for name,stage,target in steps:
    if prior and name == "components":
        done.append(dict(stage=stage,targetId=target,status="SkippedAlreadyCompleted"))
        continue
    if failed:
        pending.append(dict(stage=stage,targetId=target,status="NotExecuted"))
        continue
    if name=="freeze" and (root/"wrong-step").exists():
        print("data",flush=True)
        sys.exit(66)
    print(name,flush=True)
    result = input()
    allow = True
    if result == name+" ready":
        assert name in ("components","guardian","programs","data") and retention=="delete"
        if name == "programs" and (root/"late-unit").exists():
            (root/"etc/systemd/system/relaxkonos-docker-watch.service").write_text("# foreign\n")
        allow = not (root/("block-"+name)).exists()
        if name == "data": data_approved = allow
        print(name+(" approved" if allow else " denied"),flush=True)
        result = input()
        if not allow:
            assert result==name+" failed"
    if result == name+" failed":
        failed.append(dict(stage=stage,targetId=target,status="Failed",
                           errorCode="uninstall.system_purge_drift" if not allow else "uninstall.system_" + name + "_failed"))
    else:
        assert result == name+" "+(revision if name=="revision" else "ok")
        done.append(dict(stage=stage,targetId=target,status="Completed"))
print("receipt",json.dumps(dict(planId=plan,planRevision=revision,succeeded=not failed,recoveryMaterialPreserved=data_approved if (root/"invert").exists() else not data_approved,
                                 completed=done,failed=failed,notExecuted=pending)))
sys.exit(66 if failed else 0)
"""


@unittest.skipUnless(sys.platform.startswith("linux") and shutil.which("bwrap"),
                     "Requires Linux user namespaces and bubblewrap")
class RetainedComponentChecks(unittest.TestCase):
    def setUp(self):
        # Model default system directories consistently even under an SSH account with umask 002.
        self.addCleanup(os.umask, os.umask(0o022))
        temp = tempfile.TemporaryDirectory(prefix="rk-retain-")
        self.addCleanup(temp.cleanup)
        self.root = root = Path(temp.name) / "case"
        local = Path(temp.name) / "local"
        self.program = root / "program"
        self.data = root / "data"
        for path in ("etc/relaxkonos/proxy", "etc/systemd/system", "data/guardian", "data/server",
                     "program/versions/1/server", "program/versions/1/guardian", "var/lib"):
            (root / path).mkdir(parents=True)
        (root / "etc/passwd").write_text("root:x:0:0:root:/root:/bin/bash\nrelaxkonos-server:x:0:0::/case/data:/bin/false\n")
        (root / "etc/group").write_text("root:x:0:\n")
        self.installation = "rki-" + uuid.uuid4().hex
        self.record = self.data / "install-state.json"
        self.record.write_text(json.dumps(dict(schemaVersion=2, mode="linuxSystem", installed=True,
            installRoot="/case/program", dataRoot="/case/data", installationId=self.installation,
            guardianEnabled=True, autoStart=True, version="1", previousVersion=None, networkProfile="local",
            listenUrl="http://127.0.0.1:5000", fileAccess="restricted", administratorFileAccess="restricted",
            rootFileAccess="restricted", certificateMode="none", dockerAccess=False)))
        for folder in (self.program, self.program / "versions", self.data):
            folder.chmod(0o755)
        self.record.chmod(0o600)
        (self.program / "current").symlink_to("versions/1")
        for suffix in ("timer", "service"):
            (root / f"etc/systemd/system/relaxkonos-certificate-renewal.{suffix}").write_text("# RelaxKonOS offline certificate renewal\n")
            (root / f"etc/systemd/system/relaxkonos-certificate-renewal.{suffix}").chmod(0o644)
            (root / f"etc/systemd/system/relaxkonos-postgresql-backup.{suffix}").write_text("# RelaxKonOS offline PostgreSQL backup\n")
            (root / f"etc/systemd/system/relaxkonos-postgresql-backup.{suffix}").chmod(0o644)
            (root / f"etc/systemd/system/relaxkonos-subscription-refresh.{suffix}").write_text("# RelaxKonOS offline subscription refresh\n")
            (root / f"etc/systemd/system/relaxkonos-subscription-refresh.{suffix}").chmod(0o644)
        for unit in ("server", "proxy-expiry", "docker-watch", "guardian-watch", "tunnel-watch", "guardian", "privileged-helper"):
            (root / f"etc/systemd/system/relaxkonos-{unit}.service").touch()
        for unit, marker in (("docker-watch", "offline Docker watch"), ("guardian-watch", "offline Guardian watch"), ("tunnel-watch", "offline FRPC watch"), ("proxy-expiry", "proxy credential expiry")):
            worker = root / f"etc/systemd/system/relaxkonos-{unit}.service"
            worker.write_text(f"# RelaxKonOS {marker}\n")
            worker.chmod(0o644)
        (local / "lib/relaxkonos/privileged-helper").mkdir(parents=True)
        (local / "lib/relaxkonos/privileged-helper/RelaxKonOS.PrivilegedHelper").touch()
        (self.data / "guardian").chmod(0o700)
        (self.data / "guardian/program").mkdir()
        agent = b"""#!/bin/bash
set -eu
[[ $# == 3 && $1 == --check-uninstall && $2 == remove && $3 == /case/data/guardian ]] || exit 64
[[ ! -e /case/agent-refused ]] || exit 66
echo guardian-uninstall-ok
"""
        inventory = [["RelaxKonOS.Guardian.Agent", hashlib.sha256(agent).hexdigest()]]
        (self.data / "guardian/program.sha256").write_text(
            hashlib.sha256(json.dumps(inventory, separators=(",", ":")).encode()).hexdigest())
        # Match the installer even under a group-writable developer umask.
        for directory in (self.data / "guardian/program", self.program / "versions/1/guardian"):
            directory.chmod(0o755)
            image = directory / "RelaxKonOS.Guardian.Agent"
            image.write_bytes(agent)
            image.chmod(0o755)
        (self.data / "guardian/program.sha256").chmod(0o600)
        server = self.program / "versions/1/server/RelaxKonOS.Server"
        (root / "coordinator.py").write_text(COORDINATOR)
        server.write_text(MAINTENANCE)
        server.chmod(0o755)
        self.database = self.data / "server/relaxkonos.db"
        self.database.write_text("ownership")
        self.keys = [base64.b64encode(secrets.token_bytes(48)).decode(), str(uuid.uuid4()),
                     base64.b64encode(secrets.token_bytes(48)).decode()]
        self.identity = "".join(f"{key}={value}\n" for key, value in zip(
            ["Jwt__Secret", "Observability__InstanceId", "Observability__AuditHmacKey"], self.keys))
        (root / "etc/relaxkonos/server.env").write_text(self.identity + "Transient=omit\n")
        (root / "etc/relaxkonos/server.env").chmod(0o600)
        (root / "etc/relaxkonos/guardian.env").write_text("fixture")
        (root / "systemctl").write_text(SYSTEMCTL)
        (root / "systemctl").chmod(0o755)
        (root / "uninstall").write_text((REPO / "deployment/bootstrap/uninstall-relaxkonos.sh").read_text())
        self.receipt = root / "var/lib/relaxkonos-deployment/component-cleanup.json"
        self.command = ["bwrap", "--die-with-parent", "--unshare-all", "--uid", "0", "--gid", "0",
            # Host root is unmapped in a user namespace. Give the fake systemctl
            # root-owned parent directories and keep the host's smbd out of /usr.
            "--clearenv", "--setenv", "PATH", "/usr/bin:/bin", "--ro-bind", "/usr", "/system",
            "--dir", "/usr/bin", "--symlink", "system/bin", "/bin",
            "--symlink", "/system/lib", "/usr/lib", "--symlink", "/system/lib64", "/usr/lib64",
            "--symlink", "usr/lib", "/lib", "--symlink", "usr/lib64", "/lib64",
            "--dev", "/dev", "--proc", "/proc", "--tmpfs", "/tmp", "--tmpfs", "/run",
            "--bind", root, "/case", "--bind", root / "etc", "/etc", "--bind", root / "var", "/var",
            "--bind", local, "/usr/local", "--ro-bind", root / "systemctl", "/usr/bin/systemctl",
            "--chdir", "/case", "--", "/bin/bash"]

    def bootstrap_probe(self, action="upgrade", extra=""):
        source = (REPO / "deployment/bootstrap/install-relaxkonos.sh").read_text()
        script = r"""set -euo pipefail
DATA_ROOT=/case/data
INSTALL_ROOT=/case/program
ACTION=$1
EXPECTED_INSTALLATION_ID=
GUARDIAN_ENABLED_SET=false
AUTO_START_SET=false
NETWORK_PROFILE_SET=false
FILE_ACCESS_SET=false
ADMINISTRATOR_FILE_ACCESS_SET=false
ROOT_FILE_ACCESS_SET=false
CERTIFICATE_MODE_SET=false
SERVER_PORT_SET=false
DOCKER_ACCESS_SET=false
"""
        script += source[source.index("declare -A recorded"):source.index("write_install_state()")]
        script += source[source.index("installation_snapshot()"):source.index("# Invoked after release")]
        script += source[source.index('snapshot="$(installation_snapshot)'):source.index('case "$NETWORK_PROFILE" in local|lan)')]
        script += extra + "\n"
        start = source.index('checked_snapshot="$(installation_snapshot)')
        script += source[start:source.index('case "$ACTION" in', start)]
        script += 'echo "$RECORDED_VERSION/$GUARDIAN_ENABLED/$SERVER_PORT/$DOCKER_ACCESS/$FILE_ACCESS"\n'
        (self.root / "probe").write_text(script)
        return subprocess.run([*self.command, "/case/probe", action], capture_output=True, text=True, timeout=8)

    def test_bootstrap_snapshot_reads_top_level_settings_and_rejects_duplicates(self):
        state = json.loads(self.record.read_bytes())
        state["extra"] = dict(version="2", guardianEnabled=False, listenUrl="http://0.0.0.0:8080",
                              dockerAccess=True, fileAccess="full")
        self.record.write_text(json.dumps(state).replace('"version"', '"ver\\u0073ion"', 1))
        result = self.bootstrap_probe()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stdout.strip(), "1/true/5000/false/restricted")
        self.record.write_text('{"version":"1",' + self.record.read_text()[1:])
        self.assertEqual(self.bootstrap_probe().returncode, 65)

    def test_bootstrap_snapshot_rejects_invalid_active_records(self):
        state = json.loads(self.record.read_bytes())
        for key, value in (("version", "../1"), ("previousVersion", "1/../2"), ("mode", "user"),
                           ("schemaVersion", 2.0), ("installed", 1), ("guardianEnabled", "true"),
                           ("autoStart", None), ("dockerAccess", 0), ("fileAccess", 1),
                           ("listenUrl", "http://0.0.0.0:5000"), ("listenUrl", "http://127.0.0.1:65536"),
                           ("installationId", "changed"), ("purgeDatabase", None), ("dataRoot", "/case/else")):
            with self.subTest(key=key, value=value):
                self.record.write_text(json.dumps({**state, key: value}))
                self.assertEqual(self.bootstrap_probe().returncode, 65)

    def test_bootstrap_snapshot_rechecks_before_activation(self):
        for command in ("echo >> data/install-state.json", "echo >> /etc/relaxkonos/server.env"):
            with self.subTest(command=command):
                result = self.bootstrap_probe(extra=command)
                self.assertEqual(result.returncode, 65, result.stderr)
                self.assertIn("changed during release verification", result.stderr)

    def test_bootstrap_snapshot_protects_record_and_active_identity(self):
        for path in (self.record, self.root / "etc/relaxkonos/server.env"):
            with self.subTest(path=path):
                saved = path.with_suffix(".saved")
                path.chmod(0o644)
                self.assertEqual(self.bootstrap_probe().returncode, 65)
                path.chmod(0o600)
                path.rename(saved)
                os.link(saved, path)
                self.assertEqual(self.bootstrap_probe().returncode, 65)
                path.unlink()
                path.symlink_to(saved.name)
                self.assertEqual(self.bootstrap_probe().returncode, 65)
                path.unlink()
                os.mkfifo(path)
                self.assertEqual(self.bootstrap_probe().returncode, 65)
                path.unlink()
                # Both JSON and server.env tolerate trailing whitespace. Only
                # the explicit byte limit should reject the extra byte.
                path.write_bytes(saved.read_bytes().ljust(65536, b"\n"))
                path.chmod(0o600)
                self.assertEqual(self.bootstrap_probe().returncode, 0)
                with path.open("ab") as stream:
                    stream.write(b"\n")
                self.assertEqual(self.bootstrap_probe().returncode, 65)
                saved.replace(path)

    def test_bootstrap_snapshot_rechecks_retained_identity_and_settings(self):
        state = json.loads(self.record.read_bytes())
        retained = self.data / "deployment/server.env"
        retained.parent.mkdir(exist_ok=True)
        retained.write_text(self.identity)
        retained.chmod(0o600)
        state.update(installed=False, purgeDatabase=None,
                     retainedIdentitySha256=hashlib.sha256(retained.read_bytes()).hexdigest())
        self.record.write_text(json.dumps(state))
        result = self.bootstrap_probe("install")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stdout.strip(), "1/true/5000/false/restricted")
        for command in ("sed -i s/restricted/full/g data/install-state.json", "echo >> data/deployment/server.env"):
            with self.subTest(command=command):
                result = self.bootstrap_probe("install", extra=command)
                self.assertEqual(result.returncode, 65)
        self.assertIn("Missing or changed retained identity.", result.stderr)

    def test_bootstrap_snapshot_only_repair_can_recreate_a_missing_link(self):
        link = self.program / "current"
        link.unlink()
        for action in ("upgrade", "rollback", "configure"):
            self.assertEqual(self.bootstrap_probe(action).returncode, 65)
        self.assertEqual(self.bootstrap_probe("repair").returncode, 0)
        link.symlink_to("versions/2")
        self.assertEqual(self.bootstrap_probe("repair").returncode, 65)

    def test_bind_alias_of_data_is_blocked_before_service_stop(self):
        self.command[1:1] = ["--ro-bind", self.data / "server", "/published"]
        # The mount preflight now runs before the first managed unit query.
        calls = self.root / "calls"
        calls.touch()
        self.uninstall("--remove-data", expected=66)
        self.assertNotIn("stop ", calls.read_text())
        self.assertTrue(self.database.is_file())

    def test_foreign_docker_monitor_command_blocks_all_stops(self):
        (self.root / "wrong-watch").touch()
        self.uninstall(expected=65)
        self.assertNotIn("stop ", (self.root / "calls").read_text())
        self.assertTrue(self.record.exists() and self.database.exists())

    def test_foreign_guardian_monitor_command_blocks_all_stops(self):
        (self.root / "wrong-guardian-watch").touch()
        self.uninstall(expected=65)
        self.assertNotIn("stop ", (self.root / "calls").read_text())
        self.assertTrue(self.record.exists() and self.database.exists())

    def test_foreign_tunnel_monitor_command_blocks_all_stops(self):
        (self.root / "wrong-tunnel-watch").touch()
        self.uninstall(expected=65)
        self.assertNotIn("stop ", (self.root / "calls").read_text())
        self.assertTrue(self.record.exists() and self.database.exists())

    def test_foreign_worker_registration_blocks_before_stop(self):
        watch = self.root / "etc/systemd/system/relaxkonos-docker-watch.service"
        original = watch.read_bytes()
        watch.write_bytes(b"# foreign\n" + original)
        self.uninstall(expected=65)
        watch.write_bytes(original)
        watch.chmod(0o664)
        self.uninstall("--remove-data", expected=65)
        watch.chmod(0o644)
        (self.root / "wrong-user").touch()
        self.uninstall(expected=65)
        self.assertNotIn("stop ", (self.root / "calls").read_text())
        self.assertTrue(self.program.exists() and self.database.exists())

    def test_worker_replaced_during_program_approval_is_preserved(self):
        (self.root / "late-unit").touch()
        receipt = self.uninstall("--remove-data", expected=66)
        self.assertEqual([row["targetId"] for row in receipt["failed"]], ["platform.binaries"])
        self.assertEqual([row["targetId"] for row in receipt["notExecuted"]], ["platform.data"])
        watch = self.root / "etc/systemd/system/relaxkonos-docker-watch.service"
        self.assertEqual(watch.read_text(), "# foreign\n")
        self.assertTrue(self.program.exists() and self.database.exists())

    def test_guardian_evidence_refusal_blocks_before_service_stop(self):
        (self.root / "agent-refused").touch()
        self.uninstall("--remove-data", expected=66)
        self.assertNotIn("stop ", (self.root / "calls").read_text())
        self.assertTrue(self.program.exists() and self.database.exists())

    def test_changed_guardian_program_blocks_before_service_stop(self):
        (self.data / "guardian/program/unowned").write_text("independent")
        self.uninstall(expected=66)
        self.uninstall("--remove-data", expected=66)
        self.assertNotIn("stop ", (self.root / "calls").read_text())

    def test_unfinished_frp_cleanup_requires_explicit_retry(self):
        intent = self.root / "var/lib/relaxkonos-components/frp-removal.json"
        intent.parent.mkdir(parents=True, exist_ok=True)
        intent.write_text("pending")
        self.uninstall(expected=66)
        self.uninstall("--remove-data", "--remove-components", "nginx", expected=66)
        self.assertNotIn("stop ", (self.root / "calls").read_text())
        self.uninstall("--remove-components", "frp", expected=70)
        self.assertTrue(intent.is_file() and self.record.is_file() and self.program.exists())

    def test_running_renewal_stops_removal_before_service_stop(self):
        (self.root / "running").touch()
        self.uninstall(expected=66)
        self.assertNotIn("stop ", (self.root / "calls").read_text())
        self.assertTrue(self.record.is_file())

    def test_database_control_state_is_not_platform_data(self):
        for base in (self.data, self.data / "server"):
            for name in ("postgresql-control", "mysql-control"):
                control = base / name
                control.mkdir(mode=0o700)
                for item in ("state.json", "instance-" + "1" * 32 + ".json", "lock"):
                    path = control / item
                    path.write_bytes(b"owned")
                    self.uninstall("--remove-data", expected=66)
                    self.assertNotIn("stop ", (self.root / "calls").read_text())
                    self.assertEqual(path.read_bytes(), b"owned")
                    path.unlink()
                (control / "lock").touch()
                import fcntl
                with (control / "lock").open("rb") as held:
                    fcntl.flock(held, fcntl.LOCK_EX)
                    self.uninstall("--remove-data", expected=66)
                self.assertNotIn("stop ", (self.root / "calls").read_text())
        self.uninstall("--remove-data")
        self.assertFalse(self.data.exists())

    def test_granted_backup_blocks_removal_while_timer_idle(self):
        control = self.root / "var/lib/relaxkonos/postgresql-control"
        control.mkdir(mode=0o700, parents=True)
        path = control / "state.json"
        marker = control / "state.json.authority-key"
        marker.touch(mode=0o600)
        for flags in ([], ["--remove-data"]):
            self.uninstall(*flags, expected=66)
            self.assertNotIn("stop ", (self.root / "calls").read_text())
        marker.unlink()
        for policy, pending in (({"Enabled": True}, None), ({"Enabled": 0}, None), (None, {"Phase": "Prepared"})):
            path.write_text(json.dumps(dict(Pending=pending, BackupSchedule=policy)))
            path.chmod(0o600)
            for flags in ([], ["--remove-data"]):
                self.uninstall(*flags, expected=66)
                self.assertNotIn("stop ", (self.root / "calls").read_text())
        path.write_text(json.dumps(dict(Pending=None, BackupSchedule={"Enabled": False})))
        self.uninstall()
        self.assertTrue(path.is_file())

    def test_inbound_policy_blocks_removal_before_stop(self):
        for path in (self.root / "relaxkonos-server.service.policy",
                     self.root / "relaxkonos-proxy-expiry.service.policy",
                     self.root / "etc/relaxkonos/server.env"):
            previous = path.read_bytes() if path.exists() else None
            with path.open("a") as stream:
                stream.write(" RELAXKONOS_INBOUND_RECOVERY_CHECKPOINT=private-fixture\n")
            for flags in ([], ["--remove-data"]):
                self.uninstall(*flags, expected=66)
                self.assertNotIn("stop ", (self.root / "calls").read_text())
            if previous is None:
                path.unlink()
            else:
                path.write_bytes(previous)
        self.uninstall()

    def test_subscription_grant_and_worker_block_removal_before_stop(self):
        grant = self.root / "etc/relaxkonos/subscription-refresh.json"
        grant.parent.mkdir(parents=True, exist_ok=True)
        grant.write_text('["00000000-0000-0000-0000-000000000001"]')
        self.uninstall(expected=66)
        self.assertTrue(grant.is_file())
        grant.unlink()
        (self.root / "subscription").touch()
        self.uninstall(expected=66)
        self.assertNotIn("stop ", (self.root / "calls").read_text())
        self.assertTrue(self.record.is_file())

    def test_running_backup_stops_removal_before_service_stop(self):
        (self.root / "backup").touch()
        self.uninstall(expected=66)
        self.assertNotIn("stop ", (self.root / "calls").read_text())
        self.assertTrue(self.record.is_file())

    def uninstall(self, *args, expected=0):
        result = subprocess.run([*self.command, "/case/uninstall", "--install-root", "/case/program",
            "--data-root", "/case/data", "--expected-installation-id", self.installation, "--non-interactive", *args],
            capture_output=True, text=True, timeout=25)
        self.assertEqual(result.returncode, expected, result.stderr)
        if expected == 0 or "uninstall-execution " in result.stdout:
            receipt, = [json.loads(line.removeprefix("uninstall-execution ")) for line in result.stdout.splitlines()
                        if line.startswith("uninstall-execution ")]
            self.assertEqual(receipt["succeeded"], expected == 0)
            return receipt

    def test_refuse_false_preservation_after_data_denial(self):
        (self.root / "block-data").touch()
        (self.root / "invert").touch()
        self.assertIsNone(self.uninstall("--remove-data", expected=66))
        self.assertEqual(self.database.read_text(), "ownership")

    def test_refuse_claim_of_preservation_after_purge(self):
        (self.root / "invert").touch()
        self.assertIsNone(self.uninstall("--remove-data", expected=66))
        self.assertFalse(self.data.exists())

    def test_coordinator_cannot_request_data_before_freeze(self):
        (self.root / "wrong-step").touch()
        self.uninstall("--remove-data", expected=66)
        self.assertNotIn("stop ", (self.root / "calls").read_text())
        self.assertTrue(self.program.exists() and self.database.exists())

    def test_guardian_denial_preserves_binaries_and_database(self):
        (self.root / "block-guardian").touch()
        receipt = self.uninstall("--remove-data", expected=66)
        self.assertEqual(receipt["failed"][0]["targetId"], "executor.guardian")
        self.assertEqual(len(receipt["notExecuted"]), 2)
        self.assertTrue(self.program.exists() and self.database.exists() and (self.data/"guardian/program").exists())

    def test_resume_before_first_program_approval(self):
        block = self.root / "block-guardian"
        block.touch()
        receipt = self.uninstall("--remove-data", expected=66)
        block.unlink()
        retry = ("--remove-data", "--resume-plan", receipt["planId"])
        journal = self.receipt.with_name("uninstall.json")
        saved = journal.read_bytes()
        calls = (self.root / "calls").read_bytes().count(b"stop ")
        for key, value in (("errorCode", "uninstall.system_guardian_failed"),
                           ("targetId", "platform.binaries"), ("stage", "CleanPlatformData")):
            changed = json.loads(saved)
            changed["receipt"]["failed"][0][key] = value
            journal.write_text(json.dumps(changed))
            self.uninstall(*retry, expected=66)
        self.assertEqual(calls, (self.root / "calls").read_bytes().count(b"stop "))
        journal.write_bytes(saved)
        final = self.uninstall(*retry)
        self.assertEqual(final["planId"], receipt["planId"])
        self.assertFalse(self.program.exists() or self.database.exists())

    def test_purge_denial_after_program_removal(self):
        (self.root / "block-data").touch()
        receipt = self.uninstall("--remove-data", expected=66)
        self.assertEqual(receipt["failed"][0]["targetId"], "platform.data")
        self.assertEqual(receipt["completed"][-1]["targetId"], "platform.binaries")
        self.assertFalse(self.program.exists())
        self.assertEqual(self.database.read_text(), "ownership")
        self.assertTrue((self.data/"deployment/server.env").read_text() == self.identity)
        self.assertFalse(json.loads(self.record.read_text())["installed"])

    def test_redirected_recovery_directory_stops_before_freeze(self):
        (self.data/"deployment").symlink_to(self.data/"server", target_is_directory=True)
        for flags in ([], ["--remove-data"]):
            self.uninstall(*flags, expected=66)
        self.assertFalse((self.data/"server/server.env").exists())
        self.assertFalse((self.root/"calls").exists())

    def test_unapproved_override_or_stale_unit_blocks_before_stop(self):
        for flag in ("reload", "override"):
            marker = self.root / flag
            marker.touch()
            self.uninstall(expected=66)
            marker.unlink()
        self.assertNotIn("stop ", (self.root / "calls").read_text())

    def test_same_installation_replacement_during_confirmation(self):
        for relative in ("data/install-state.json", "program/versions/1/server/RelaxKonOS.Server",
                         "etc/systemd/system/relaxkonos-server.service", "etc/relaxkonos/server.env"):
            with self.subTest(path=relative):
                with subprocess.Popen([*self.command, "/case/uninstall", "--install-root", "/case/program",
                        "--data-root", "/case/data", "--expected-installation-id", self.installation],
                        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True) as proc:
                    try:
                        self.assertIn("removes RelaxKonOS", proc.stdout.readline())
                        path = self.root / relative
                        other = path.with_suffix(".replacement")
                        shutil.copy2(path, other)
                        other.replace(path)
                        _, error = proc.communicate("y\n", timeout=20)
                        self.assertEqual(proc.returncode, 66, error)
                        self.assertIn("changed since uninstall review", error)
                    finally:
                        if proc.poll() is None:
                            proc.kill()
        self.assertNotIn("stop ", (self.root / "calls").read_text())

    def test_reinstall_rejects_misdirected_or_ambiguous_identity(self):
        self.uninstall()
        (self.root / "install").write_text((REPO / "deployment/bootstrap/install-relaxkonos.sh").read_text())
        original = self.record.read_bytes()
        for change in ({"schemaVersion": 1}, {"installRoot": "/case/other"}, {"dataRoot": "/case/other"}, None):
            with self.subTest(change=change):
                if change is None:
                    changed = b'{"installationId":"duplicate",' + original[1:]
                else:
                    changed = json.dumps(dict(json.loads(original), **change)).encode()
                self.record.write_bytes(changed)
                result = subprocess.run([*self.command, "/case/install", "--mode", "system", "--install-root",
                    "/case/program", "--data-root", "/case/data", "--non-interactive", "--bundle", "/case/absent"],
                    capture_output=True, text=True, timeout=25)
                self.assertEqual(result.returncode, 65, result.stderr)
                self.assertIn("Missing or changed retained identity.", result.stderr)
                self.assertEqual(self.record.read_bytes(), changed)
                self.assertFalse(self.program.exists())

    def test_install_record_sync_failure_and_existing_side_link(self):
        source = (REPO / "deployment/bootstrap/install-relaxkonos.sh").read_text()
        block = source[source.index("write_install_state()"):source.index("# --- versioned payload")]
        other = self.root / "other"
        other.write_bytes(b"unchanged")
        self.record.with_suffix(".json.new").symlink_to("../other")
        (self.root / "publish").write_text("""set -euo pipefail
DATA_ROOT=/case/data INSTALL_ROOT=/case/program
NETWORK_PROFILE=local LISTEN_URL=http://127.0.0.1:5000 CERTIFICATE_MODE=none
FILE_ACCESS=restricted ADMINISTRATOR_FILE_ACCESS=restricted ROOT_FILE_ACCESS=restricted
DOCKER_ACCESS=false GUARDIAN_ENABLED=true AUTO_START=true
INSTALLATION_ID=$1
export FAIL_SYNC=$2
python3() {
    command python3 -I -c '
import errno,os,sys,stat
flush = os.fsync
def inject(fd):
    kind = "directory" if stat.S_ISDIR(os.fstat(fd).st_mode) else "file"
    if kind == os.environ["FAIL_SYNC"]:
        raise OSError(errno.EIO, "sync failed")
    flush(fd)
os.fsync = inject
exec(compile(sys.stdin.read(), "<installation record>", "exec"))
' "${@:3}"
}
""" + block + 'write_install_state 2 1\n')
        before = self.record.read_bytes()
        for stage in ("file", "directory", "success"):
            with self.subTest(stage=stage):
                result = subprocess.run([*self.command, "/case/publish", self.installation, stage],
                                        capture_output=True, text=True, timeout=20)
                if stage == "success":
                    self.assertEqual(result.returncode, 0, result.stderr)
                else:
                    self.assertNotEqual(result.returncode, 0)
                    self.assertIn("sync failed", result.stderr)
                self.assertEqual(other.read_bytes(), b"unchanged")
                self.assertFalse(list(self.data.glob(".install-state.*")))
                if stage == "file":
                    self.assertEqual(self.record.read_bytes(), before)
                else:
                    self.assertEqual(json.loads(self.record.read_bytes())["version"], "2")
                    self.assertEqual(self.record.stat().st_mode & 0o777, 0o600)

    def test_retain_and_reinstall_identity(self):
        with (self.root / "etc/relaxkonos/server.env").open("a") as env:
            env.write("EventAlerts__DockerContainerListProbeEnabled=true\n"
                      "EventAlerts__DockerVolumeInspectName=private-fixture\n"
                      f"EventAlerts__TunnelServiceId={uuid.uuid4()}\n"
                      f"EventAlerts__TunnelDefinitionId={uuid.uuid4()}\n")
        retained = {"data/guardian/workloads.json": "[]", "data/server/runtimes/frp/state.json": "{}",
            "data/proxy/state/mihomo-runtime.json": "{}", "data/webserver/nginx/.relaxkonos-managed": "owned",
            "etc/relaxkonos/proxy/active.yaml": "fixture", "etc/nginx/nginx.conf": "config", "etc/samba/smb.conf": "config"}
        for name, content in retained.items():
            (self.root / name).parent.mkdir(parents=True, exist_ok=True)
            (self.root / name).write_text(content)
            (self.root / name).chmod(0o600)
        self.uninstall()
        self.assertFalse(self.program.exists())
        for name, content in retained.items():
            self.assertEqual((self.root / name).read_text(), content)
        self.assertFalse(self.receipt.exists())
        self.assertEqual(self.database.read_text(), "ownership")
        self.assertFalse(json.loads(self.record.read_text())["installed"])
        self.assertEqual(json.loads(self.record.read_text())["installationId"], self.installation)
        for name in ("server.env", "guardian.env"):
            self.assertFalse((self.root / "etc/relaxkonos" / name).exists())
        self.assertTrue((self.data / "deployment/server.env").read_text() == self.identity)
        calls = (self.root / "calls").read_text()
        self.assertFalse((self.root / "etc/systemd/system/relaxkonos-guardian-watch.service").exists())
        self.assertFalse((self.root / "etc/systemd/system/relaxkonos-tunnel-watch.service").exists())
        self.assertLess(calls.index("stop relaxkonos-docker-watch.service relaxkonos-guardian-watch.service relaxkonos-tunnel-watch.service"), calls.index("stop relaxkonos-server.service"))
        self.assertFalse((self.root / "etc/systemd/system/relaxkonos-docker-watch.service").exists())
        for component in ("mihomo", "nginx", "smb", "frp"):
            self.assertNotIn(component, calls)
        source = (REPO / "deployment/linux/install-relaxkonos-services.sh").read_text()
        block = source[source.index("JWT_SECRET=\n"):source.index('previous_umask="$(umask)"', source.index("JWT_SECRET=\n"))]
        preflight = source[source.index('SERVER_DATA="$DATA_ROOT/server"'):source.index('if ! id -u "$SERVICE_USER"')]
        (self.root / "recover").write_text("set -eu\nDATA_ROOT=/case/data\n" + preflight + block +
            '[[ -z "$WATCH_POLICY" ]]\n'
            'printf "%s\\n" "$JWT_SECRET" "$OBSERVABILITY_INSTANCE_ID" "$OBSERVABILITY_AUDIT_HMAC_KEY"\n')
        recovered = subprocess.check_output([*self.command, "/case/recover"], text=True, timeout=20)
        self.assertTrue(recovered.splitlines() == self.keys)

    def test_unresolved_database_stops_before_shutdown_and_cleanup(self):
        (self.root / "pending").touch()
        self.uninstall("--remove-data", "--remove-components", "nginx", expected=66)
        self.assertNotIn("stop ", (self.root / "calls").read_text())
        (self.root / "pending").unlink()
        (self.root / "late").touch()
        self.uninstall("--remove-data", "--remove-components", "nginx", expected=66)
        self.assertIn("stop relaxkonos-server.service", (self.root / "calls").read_text())
        self.assertTrue(self.record.exists() and self.database.exists() and self.program.exists())
        self.assertFalse(self.receipt.exists())

    def program_failure(self, expected):
        block = self.root / "rm"
        block.write_text("""#!/bin/bash
set -eu
if [[ $# == 3 && $1 == -rf && $2 == -- && $3 == /case/program ]]; then
    [[ ! -e /case/program/current && ! -L /case/program/current ]]
    /bin/rm -f -- /case/program/versions/1/server/RelaxKonOS.Server
    if [[ -f /case/change-identity ]]; then
        cp /case/data/install-state.json /case/data/other
        mv /case/data/other /case/data/install-state.json
    fi
    exit 1
fi
exec /bin/rm "$@"
""")
        block.chmod(0o755)
        self.command[-4:-4] = ["--ro-bind", block, "/usr/bin/rm"]
        return self.uninstall("--remove-data", expected=expected)

    def test_partial_program_removal_keeps_identity(self):
        receipt = self.program_failure(expected=70)
        self.assertTrue(receipt["recoveryMaterialPreserved"])
        self.assertEqual(receipt["failed"][0]["targetId"], "platform.binaries")
        self.assertEqual([r["targetId"] for r in receipt["notExecuted"]], ["platform.data"])
        self.assertFalse((self.program / "current").is_symlink())
        self.assertFalse(json.loads(self.record.read_text())["installed"])
        self.assertTrue((self.data / "deployment/server.env").is_file())

    def test_changed_record_during_program_failure_is_not_marked(self):
        (self.root / "change-identity").touch()
        self.program_failure(expected=66)
        self.assertTrue(json.loads(self.record.read_text())["installed"])

    def interrupt_snapshot(self, hook):
        wrapper = self.root / "python3"
        wrapper.write_text("""#!/bin/bash
if [[ $1 == -I && $2 == - && $4 == stage ]]; then
    exec /bin/python3 -I -c '
import os, sys, json
from pathlib import Path
record = Path("/case/data/install-state.json")
%s
sys.argv[0] = "-"
exec(compile(sys.stdin.read(), "<purge>", "exec"), {})
' "${@:3}"
fi
exec /bin/python3 "$@"
""" % hook)
        wrapper.chmod(0o755)
        self.command[-4:-4] = ["--ro-bind", wrapper, "/usr/bin/python3"]
        receipt = self.uninstall("--remove-data", expected=70)
        self.assertEqual(receipt["failed"][0]["stage"], "CleanPlatformData")
        self.assertFalse(receipt["recoveryMaterialPreserved"])
        self.assertEqual((self.data / "deployment/server.env").read_text(), self.identity)
        self.assertEqual(self.database.read_bytes(), b"ownership")

    def test_purge_registration_interrupted_before_replace_can_reinstall(self):
        self.interrupt_snapshot("""
def stop(src, dst, **kwargs):
    if dst == str(record):
        Path("/case/before-replace").touch()
        os._exit(92)
    raise AssertionError()
os.replace = stop
""")
        self.assertTrue((self.root / "before-replace").exists())
        self.assertIsNone(json.loads(self.record.read_bytes())["purgeDatabase"])
        self.assertFalse((self.data / ".purge-sqlite").exists())
        result = self.bootstrap_probe("install")
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_purge_registration_interrupted_before_link_keeps_originals(self):
        self.interrupt_snapshot("""
def stop(src, dst, **kwargs):
    if dst == ".purge-sqlite":
        Path("/case/before-link").touch()
        os._exit(92)
    raise AssertionError()
os.link = stop
""")
        self.assertTrue((self.root / "before-link").exists())
        claim = json.loads(self.record.read_bytes())["purgeDatabase"]
        self.assertEqual(claim["files"]["relaxkonos.db"][1], hashlib.sha256(b"ownership").hexdigest())
        self.assertFalse((self.data / ".purge-sqlite").exists())
        result = self.bootstrap_probe("install")
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_purge_registration_changed_after_publication(self):
        self.interrupt_snapshot("""
sync = os.fsync
def corrupt(fd):
    sync(fd)
    if record.with_name(".purge-sqlite").exists() and json.loads(record.read_bytes()).get("purgeDatabase"):
        record.write_bytes(b"{}")
os.fsync = corrupt
""")
        self.assertEqual(self.record.read_bytes(), b"{}")
        self.assertTrue((self.data / ".purge-sqlite").read_bytes().endswith(b"ownership"))
        self.assertEqual(self.bootstrap_probe("install").returncode, 65)

    def test_late_journal_after_snapshot_registration_preserves_both_sets(self):
        server = self.data / "server"
        (server / "event-alerts.db").write_bytes(b"events")
        self.interrupt_snapshot("""
publish = os.replace
def inject(src, dst, **kwargs):
    publish(src, dst, **kwargs)
    if dst == str(record):
        with open("/case/data/server/event-alerts.db-journal", "xb") as stream:
            stream.write(b"late journal")
os.replace = inject
""")
        self.assertEqual((server / "event-alerts.db").read_bytes(), b"events")
        journal = server / "event-alerts.db-journal"
        self.assertEqual(journal.read_bytes(), b"late journal")
        saved = json.loads(self.record.read_bytes())
        self.assertFalse(saved["installed"])
        self.assertIsNotNone(saved["purgeDatabase"])
        snapshot = self.record.with_name(".purge-sqlite")
        self.assertIn(b"events", snapshot.read_bytes())

    def fail_purge_sync(self, folder, occurrence):
        if not shutil.which("strace"):
            self.skipTest("requires strace syscall injection")
        # Trace only the unmodified purge directory sync invocation inside
        # the private mount namespace. Earlier snapshot writes must succeed.
        wrapper = self.root / "python3"
        wrapper.write_text("""#!/bin/bash
if [[ $# == 3 && $1 == -I && $2 == - && $3 == %s ]]; then
    echo attempt >> /case/sync-attempts
    if [[ $(wc -l < /case/sync-attempts) == %d ]]; then
        exec /bin/strace -qq -y -o /case/trace -P "$3" -e trace=fsync -e inject=fsync:error=EIO:when=1 /bin/python3 "$@"
    fi
fi
exec /bin/python3 "$@"
""" % (folder, occurrence))
        wrapper.chmod(0o755)
        self.command[-4:-4] = ["--ro-bind", wrapper, "/usr/bin/python3"]
        receipt = self.uninstall("--remove-data", expected=70)
        self.assertIn("EIO", (self.root / "trace").read_text())
        self.assertEqual(receipt["failed"][0]["stage"], "CleanPlatformData")
        self.assertFalse(receipt["recoveryMaterialPreserved"])
        self.assertFalse(self.database.exists())

    def test_sync_database_unlink_keeps_recovery_stream(self):
        original = self.database.read_bytes()
        self.fail_purge_sync("/case/data", 1)
        self.assertTrue((self.data / ".purge-sqlite").read_bytes().endswith(original))
        self.assertTrue((self.data / "deployment/server.env").exists())
        self.assertFalse(json.loads(self.record.read_bytes())["installed"])

    def test_sync_snapshot_unlink_keeps_keys(self):
        self.fail_purge_sync("/case/data", 2)
        self.assertFalse((self.data / ".purge-sqlite").exists())
        self.assertTrue((self.data / "deployment/server.env").exists())
        self.assertTrue(self.record.exists())

    def test_sync_identity_unlink_keeps_record(self):
        self.fail_purge_sync("/case/data/deployment", 1)
        self.assertFalse((self.data / "deployment/server.env").exists())
        self.assertTrue(self.record.exists())

    def test_sync_deployment_directory_removal_keeps_record(self):
        self.fail_purge_sync("/case/data", 3)
        self.assertEqual(list(self.data.iterdir()), [self.record])

    def test_sync_record_unlink_cannot_report_success(self):
        self.fail_purge_sync("/case/data", 4)
        self.assertEqual(list(self.data.iterdir()), [])

    def test_sync_data_directory_removal_cannot_report_success(self):
        self.fail_purge_sync("/case", 1)
        self.assertFalse(self.data.exists())

    def test_active_sqlite_writer_refuses_purge(self):
        seed(self.database.parent)
        db = sqlite3.connect(self.database.with_name("event-alerts.db"))
        try:
            db.execute("INSERT INTO witness VALUES(17)")
            receipt = self.uninstall("--remove-data", expected=70)
            self.assertEqual(receipt["failed"][0]["stage"], "CleanPlatformData")
            self.assertTrue(self.database.exists())
            self.assertIsNone(json.loads(self.record.read_bytes())["purgeDatabase"])
            self.assertFalse((self.data / ".purge-sqlite").exists())
            db.commit()
        finally:
            db.close()
        with sqlite3.connect(self.database.with_name("event-alerts.db")) as check:
            self.assertEqual(check.execute("SELECT * FROM witness").fetchall(), [(17,)])

    def test_late_sqlite_writer_blocked_until_removal(self):
        seed(self.database.parent)
        shutil.copyfile(Path(__file__).with_name("linux_purge_sqlite_probe.py"), self.root / "writer.py")
        block = self.root / "rm"
        block.write_text("""#!/bin/bash
if [[ $# == 3 && $1 == -rf && $2 == -- && $3 == /case/data/server ]]; then
    /bin/python3 -I /case/writer.py "$3" /case/blocked
    exit 1
fi
exec /bin/rm "$@"
""")
        block.chmod(0o755)
        self.command[-4:-4] = ["--ro-bind", block, "/usr/bin/rm"]
        self.uninstall("--remove-data", expected=70)
        self.assertTrue((self.root / "blocked").exists(), "SQLite writers were not excluded at rm")
        self.assertTrue((self.data / ".purge-sqlite").exists())
        result = self.bootstrap_probe("install")
        self.assertEqual(result.returncode, 0, result.stderr)

    def test_data_failure_keeps_identity(self):
        block = self.root / "rm"
        block.write_text("""#!/bin/bash
if [[ $# == 3 && $1 == -rf && $2 == -- && $3 == /case/data/server ]]; then
    exit 1
fi
exec /bin/rm "$@"
""")
        block.chmod(0o755)
        self.command[-4:-4] = ["--ro-bind", block, "/usr/bin/rm"]
        hidden = self.data / ".hidden"
        hidden.touch()
        receipt = self.uninstall("--remove-data", expected=70)
        self.assertEqual(receipt["failed"][0]["stage"], "CleanPlatformData")
        self.assertFalse(receipt["recoveryMaterialPreserved"])
        self.assertFalse(self.program.exists() or hidden.exists())
        record = json.loads((self.data / "install-state.json").read_text())
        self.assertFalse(record["installed"])
        self.assertEqual(record["installationId"], self.installation)
        self.assertEqual(len((self.data / "deployment/server.env").read_text().splitlines()), 3)
        self.assertTrue((self.data / "server").is_dir())
        pending = self.data / ".purge-sqlite"
        self.assertEqual(pending.stat().st_mode & 0o777, 0o600)
        self.assertEqual(pending.stat().st_nlink, 1)
        self.assertTrue(pending.read_bytes().endswith(self.database.read_bytes()))
        self.assertEqual(record["purgeDatabase"]["files"], {
            "relaxkonos.db": [len(self.database.read_bytes()), hashlib.sha256(self.database.read_bytes()).hexdigest()]})

    def test_unexpected_purge_snapshot_refused_before_stop(self):
        pending = self.data / ".purge-sqlite"
        pending.write_bytes(b"retained")
        self.uninstall("--remove-data", expected=66)
        self.assertEqual(pending.read_bytes(), b"retained")
        self.assertTrue(self.program.exists())
        self.assertFalse((self.root/"calls").exists() and "stop " in (self.root/"calls").read_text())

    def test_final_record_survives_without_keys_and_cannot_be_reinstalled(self):
        block = self.root / "rm"
        block.write_text("""#!/bin/bash
if [[ $# == 2 && $1 == -- && $2 == /case/data/install-state.json ]]; then
    exit 1
fi
exec /bin/rm "$@"
""")
        block.chmod(0o755)
        self.command[-4:-4] = ["--ro-bind", block, "/usr/bin/rm"]
        receipt = self.uninstall("--remove-data", expected=70)
        self.assertEqual(receipt["failed"][0]["stage"], "CleanPlatformData")
        self.assertFalse(receipt["recoveryMaterialPreserved"])
        self.assertEqual(list(self.data.iterdir()), [self.record])
        snapshot = self.record.read_bytes()
        self.assertFalse(json.loads(snapshot)["installed"])
        self.assertEqual(json.loads(snapshot)["retainedIdentitySha256"], hashlib.sha256(self.identity.encode()).hexdigest())
        (self.root / "install").write_text((REPO / "deployment/bootstrap/install-relaxkonos.sh").read_text())
        result = subprocess.run([*self.command, "/case/install", "--mode", "system", "--install-root", "/case/program",
            "--data-root", "/case/data", "--non-interactive", "--bundle", "/case/absent"],
            capture_output=True, text=True, timeout=25)
        self.assertEqual(result.returncode, 65, result.stderr)
        self.assertIn("Missing or changed retained identity.", result.stderr)
        self.assertEqual(self.record.read_bytes(), snapshot)
        self.assertFalse(self.program.exists())

    def test_purge_does_not_select_components(self):
        self.uninstall("--remove-data")
        self.assertFalse(self.program.exists() or self.data.exists() or self.receipt.exists())

    def test_refusal_before_component_batch_preserves_install(self):
        (self.root / "block-components").touch()
        self.uninstall("--remove-data", "--remove-components", "mihomo", expected=66)
        self.assertFalse((self.data / "server/deployment/component-cleanup.json").exists())
        self.assertTrue(self.record.is_file() and self.program.exists())

    def test_resume_rechecks_evidence_without_repeating_maintenance(self):
        self.receipt.mkdir(parents=True)
        args = ("--remove-components", "mihomo")
        first = self.uninstall(*args, expected=70)
        self.assertEqual(first["failed"][0]["stage"], "VerifyComponentReceipts")
        retry = ("--resume-plan", first["planId"])
        self.assertEqual(sorted(p.name for p in self.receipt.parent.iterdir()), ["component-cleanup.json", "uninstall.json"])
        self.receipt.rmdir()
        local = self.data / "server/deployment/component-cleanup.json"
        original = local.read_bytes()
        journal = self.receipt.with_name("uninstall.json")
        previous = journal.read_bytes()
        calls = (self.root / "calls").read_bytes().count(b"stop ")
        for wrong in ("uninstall.user_verify-components_failed", "uninstall.system_components_failed"):
            altered = json.loads(previous)
            altered["receipt"]["failed"][0]["errorCode"] = wrong
            journal.write_text(json.dumps(altered))
            self.uninstall(*args, *retry, expected=66)
        journal.write_bytes(previous)
        local.write_bytes(original + b" ")
        self.uninstall(*args, *retry, expected=66)
        local.write_bytes(original)
        self.uninstall(*args, *retry, "--remove-data", expected=66)
        self.uninstall("--remove-components", "frp", *retry, expected=66)
        self.uninstall(*args, "--resume-plan", "uplan-" + "b"*32, expected=66)
        journal.chmod(0o644)
        self.uninstall(*args, *retry, expected=66)
        journal.chmod(0o600)
        self.assertEqual(previous, journal.read_bytes())
        self.assertEqual(calls, (self.root / "calls").read_bytes().count(b"stop "))
        (self.root / "fail").touch()  # A second dispatch would fail.
        last = self.uninstall(*args, *retry)
        self.assertEqual(last["completed"][3]["status"], "SkippedAlreadyCompleted")
        self.assertEqual(last["completed"][4]["status"], "Completed")
        self.assertEqual(json.loads(journal.read_bytes())["receipt"], last)
        self.assertEqual(original, self.receipt.read_bytes())

    def test_selective_cleanup_preserves_platform_data(self):
        self.uninstall("--remove-components", "mihomo,nginx")
        self.assertFalse(self.program.exists())
        self.assertEqual(self.database.read_text(), "ownership")
        self.assertEqual([step["Component"] for step in json.loads(self.receipt.read_text())["Components"]], ["nginx", "mihomo"])

    def test_missing_component_verification_blocks_archiving_and_purge(self):
        (self.root / "skip-verification").touch()
        self.uninstall("--remove-components", "frp", "--remove-data", expected=70)
        self.assertTrue(self.program.exists() and self.database.is_file() and not self.receipt.exists())

    def test_interrupted_component_cleanup_blocks_before_stop(self):
        for base in (self.data, self.data / "server"):
            transaction = base / "deployment/pending-transaction.json"
            transaction.parent.mkdir(mode=0o700, exist_ok=True)
            transaction.write_bytes(b"pending")
            self.uninstall("--remove-components", "frp", expected=66)
            self.uninstall("--remove-data", "--remove-components", "mihomo", expected=66)
            self.assertNotIn("stop ", (self.root / "calls").read_text())
            self.assertFalse(self.receipt.exists())
            self.assertEqual(transaction.read_bytes(), b"pending")
            transaction.unlink()

    def test_module_recovery_refuses_components_before_stop(self):
        (self.root / "recovery").touch()
        self.uninstall("--remove-components", "frp", expected=66)
        self.uninstall("--remove-data", "--remove-components", "mihomo", expected=66)
        self.assertNotIn("stop ", (self.root / "calls").read_text())
        self.assertFalse(self.receipt.exists())

    def test_smb_without_explicit_ledger_confirmation_stops_before_any_unit(self):
        self.uninstall("--remove-components", "smb", expected=66)
        self.uninstall("--remove-data", "--remove-components", "frp,smb", expected=66)
        self.assertNotIn("stop ", (self.root / "calls").read_text() if (self.root / "calls").exists() else "")
        self.assertTrue(self.program.exists() and self.record.exists() and self.database.exists())
        self.assertFalse(self.receipt.exists())

    def test_stale_success_cannot_authorize_data_removal(self):
        stale = self.data / "server/deployment/component-cleanup.json"
        stale.parent.mkdir(exist_ok=True)
        stale.write_text(json.dumps(dict(OperationId=str(uuid.uuid4()), Succeeded=True,
            Components=[dict(Component="mihomo", Succeeded=True)])))
        (self.root / "replay").touch()
        self.uninstall("--remove-components", "mihomo", "--remove-data", expected=70)
        self.assertTrue(self.program.exists() and self.database.is_file() and not self.receipt.exists())

    def test_selecting_mihomo_cannot_destroy_nested_runtime_data(self):
        for base in (self.data, self.data / "server"):
            for name in ("managed-mihomo", "proxy/engines/mihomo", "proxy/state/mihomo-runtime.json"):
                proof = base / name
                proof.parent.mkdir(parents=True, exist_ok=True)
                proof.write_bytes(b"runtime")
                for options in ([], ["--remove-components", "frp,mihomo"]):
                    self.uninstall("--remove-data", *options, expected=66)
                    self.assertEqual(proof.read_bytes(), b"runtime")
                proof.unlink()
        (self.data / "proxy").rename(self.data / "parked")
        (self.data / "proxy").symlink_to("missing")
        self.uninstall("--remove-data", "--remove-components", "mihomo", expected=66)
        self.assertNotIn("stop ", (self.root / "calls").read_text())
        self.assertFalse(self.receipt.exists())

    def test_failure_preserves_installation_and_retry_is_explicit(self):
        failure = self.root / "fail"
        failure.touch()
        options = ("--remove-data", "--remove-components", "nginx,frp,mihomo")
        self.uninstall(*options, expected=70)
        self.assertTrue(self.program.exists() and json.loads(self.record.read_text())["installed"])
        self.assertEqual(self.database.read_text(), "ownership")
        self.assertFalse(self.receipt.exists())
        self.assertFalse(json.loads((self.data / "server/deployment/component-cleanup.json").read_text())["Succeeded"])
        failure.unlink()
        self.uninstall(*options)
        self.assertFalse(self.program.exists() or self.data.exists())
        receipt = json.loads(self.receipt.read_text())
        self.assertTrue(receipt["Succeeded"])
        self.assertEqual([item["Component"] for item in receipt["Components"]], options[-1].split(","))

    def test_inbound_state_and_dormant_registration_block_before_stop(self):
        for name in ("data/proxy/state/proxy-server.protected", "data/proxy/state/proxy-server.protected.staged",
                     "etc/systemd/system/relaxkonos-sing-box.service"):
            path = self.root / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.touch()
            self.uninstall("--remove-data", expected=66)
            self.assertNotIn("stop ", (self.root / "calls").read_text())
            self.assertTrue(path.exists())
            path.unlink()


if __name__ == "__main__":
    unittest.main()
