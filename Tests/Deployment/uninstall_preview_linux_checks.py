"""Offline fixture for the exact embedded Python checks. No host connection or deployment."""
import contextlib
import io
import json
import os
import tempfile
from pathlib import Path
import runpy
import stat
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

SOURCE = (Path(__file__).resolve().parents[2] / "Client/RelaxKonOS.Client/Services/ServerCenter/"
          "UninstallPreview/LinuxUninstallFacts.py")


class InboundUninstallTests(unittest.TestCase):
    def test_system_policy_guard(self):
        import subprocess
        script = Path(__file__).resolve().parents[2] / "deployment/bootstrap/uninstall-relaxkonos.sh"
        block = script.read_text(encoding="utf-8").split("def require(ok, message=", 1)[1]
        world = dict(sys=sys, os=os, subprocess=subprocess)
        exec("def require(ok, message=" + block.split("def verify_worker(", 1)[0], world)
        check = world["require_inbound_detached"]
        with patch("os.path.lexists", return_value=False) as relay, patch("subprocess.check_output") as query:
            query.return_value = b"Environment=HOME=/srv/server\nPassEnvironment=\n"
            check()
            self.assertEqual([args.args[0][2] for args in query.call_args_list],
                             ["relaxkonos-server.service", "relaxkonos-proxy-expiry.service"])
            for sequence in ([b"Environment=RELAXKONOS_INBOUND_RECOVERY_URL=private-fixture"],
                             [b"", b"PassEnvironment=RELAXKONOS_INBOUND_RECOVERY_CHECKPOINT"], []):
                relay.return_value = not sequence
                query.side_effect = sequence
                with contextlib.redirect_stderr(io.StringIO()) as output, self.assertRaises(SystemExit) as raised:
                    check()
                self.assertEqual(raised.exception.code, 66)
                self.assertNotIn("private-fixture", output.getvalue())
                relay.assert_called_with("/run/relaxkonos-inbound-checkpoint.sock")


class PreviewTests(unittest.TestCase):
    def collect(self, user=False, *, escape=False, changed=False, denied=False, mounts=(), aliases=(), overrides=None,
                drift=False, state_fields=None, pam=b"local", private=False, database_error=None, count=1,
                guardian=None, pending=False, db_control=None, sing_box=None, proxy_state=False, pg=None, running=None, ledger=None,
                subscription_policy=False, relay=False, override=None, missing_active=False, runtime_path=None, certificates=False,
                changed_job=None, compose=False, samba=None, nginx=False, retained=None, recovery=None, inbound=None):
        main = runpy.run_path(str(SOURCE))["main"]
        world = main.__globals__
        request = dict(mode="LinuxUser" if user else "LinuxSystem", id="rki-" + "1" * 32, version="v1")
        roots = dict(dataRoot="/data", configRoot="/cfg", stateRoot="/state", cacheRoot="/cache") if user else dict(
            installRoot="/program", dataRoot="/data")
        doc = dict(schemaVersion=1 if user else 2, installed=True, mode="user" if user else "linuxSystem",
                   version="v1", installationId=request["id"], **roots)
        if user:
            doc["installRoot"] = "/data"
        doc.update(state_fields or {})
        manifest = dict(schemaVersion=1, mode="user", installationId=request["id"], version="v1",
                        programRoot="/data/server", configurationRoot="/cfg", databaseRoot="/state/server",
                        secretsRoot="/cfg/secrets", logsRoot="/state/logs", cacheRoot="/cache",
                        stateRoot="/state-shadow" if escape else "/state")
        manifest.update(overrides or {})
        observed = []

        def inspect(path, operation="stat", *, owner=None, limit=262144):
            observed.append((path, operation))
            if path == ("/state" if user else "/data") + "/.purge-sqlite":
                self.assertEqual(operation, "ledger")
                if recovery is PermissionError:
                    raise PermissionError()
                if recovery is None or (recovery == "drift" and observed.count((path, operation)) == 1):
                    raise FileNotFoundError()
                return SimpleNamespace(st_mode=recovery)
            if path == "/usr/sbin/smbd":
                if samba == "denied":
                    raise PermissionError()
                if samba != "binary":
                    raise FileNotFoundError()
            if operation == "nonempty" and path.endswith("/server/managed-certificates"):
                if certificates is None:
                    raise PermissionError()
                return certificates
            if operation == "nonempty" and path.endswith("/webserver/nginx"):
                if nginx is None:
                    raise PermissionError()
                if nginx == "absent":
                    raise FileNotFoundError()
                return nginx
            if operation == "nonempty":
                if path == retained:
                    return True
                raise FileNotFoundError()
            if operation in ("proxy-artifacts", "inbound-head"):
                if inbound is None or path != inbound[0]:
                    raise FileNotFoundError()
                if inbound[1] is None:
                    raise PermissionError()
                return inbound[1]
            if operation == "compose":
                if compose is None:
                    raise PermissionError()
                return path.endswith("/" + str(compose))
            if operation == "database-control":
                if path != db_control:
                    raise FileNotFoundError()
                return True
            if operation == "ledger" and "/proxy/" in path:
                if inbound and inbound[0] == path:
                    return SimpleNamespace(st_mode=stat.S_IFREG, st_nlink=1)
                raise FileNotFoundError()
            if operation == "ledger":
                base = ("/state" if user else "/data") + "/server/relaxkonos.db"
                self.assertTrue(path.startswith(base))
                mode = (ledger if ledger is not None else {"": stat.S_IFREG}).get(path[len(base):])
                if mode is None:
                    raise FileNotFoundError()
                if mode is PermissionError:
                    raise PermissionError()
                return SimpleNamespace(st_mode=mode)
            if path in ("/var/lib/relaxkonos/postgresql-control", "/var/lib/relaxkonos/postgresql-control/state.json"):
                if pg is None:
                    raise FileNotFoundError
                if operation == "stat":
                    return SimpleNamespace(st_mode=stat.S_IFDIR | 0o700, st_uid=0)
                return json.dumps(pg).encode()
            if path.endswith(("/proxy/state/proxy-server.protected", "/proxy/state/proxy-server.protected.staged")):
                if proxy_state:
                    return SimpleNamespace(st_mode=stat.S_IFREG)
                raise FileNotFoundError()
            if path.endswith("/proxy/state/mihomo-runtime.json") and path not in (runtime_path, "/var/lib/relaxkonos/proxy/state/mihomo-runtime.json"):
                raise FileNotFoundError()
            if missing_active and path == "/program/versions/v1/server/RelaxKonOS.Server":
                raise FileNotFoundError()
            if path == "/run/relaxkonos-inbound-checkpoint.sock":
                if relay:
                    return SimpleNamespace(st_mode=stat.S_IFSOCK)
                raise FileNotFoundError()
            if path == "/etc/relaxkonos/subscription-refresh.json" and not subscription_policy:
                raise FileNotFoundError()
            if path == "/etc/systemd/system/relaxkonos-sing-box.service":
                raise FileNotFoundError()
            if path.startswith("/data/guardian/state/" if user else "/data/guardian/"):
                if not guardian or path.split("/")[-1] not in guardian:
                    raise FileNotFoundError()
                return guardian[path.split("/")[-1]]
            if operation == "stat" and path.endswith(("/deployment/pending-transaction.json", "/tunnels/frpc-publication.journal.json",
                                      "/managed-mihomo", "/databases", "/proxy-server", "/mysql", "/postgresql-control/backups",
                                      "/mysql-control/backups", "/proxy/engines/mihomo")):
                if not pending or path != ("/state" if user else "/data") + "/server/deployment/pending-transaction.json":
                    raise FileNotFoundError()
            if path.endswith((".pid", ".starttime")):
                raise FileNotFoundError()
            locator = path.endswith("roots.json")
            if locator and denied:
                raise PermissionError()
            if private and path in ("/etc/relaxkonos/server.env", "/etc/pam.d/relaxkonos"):
                raise PermissionError()
            if operation == "stat":
                if path == "/usr/local/lib/relaxkonos" or path.endswith(("/data", "/remote-tls")) or "/backups/" in path:
                    return SimpleNamespace(st_dev=1, st_mode=stat.S_IFDIR | 0o755, st_uid=0)
                mode = stat.S_IFDIR | 0o700 if path in roots.values() else stat.S_IFREG | 0o700
                return SimpleNamespace(st_dev=1, st_mode=mode, st_uid=123 if user else 0)
            if operation == "link":
                return "versions/v1"
            if operation == "instances":
                if database_error and path == "/data/mysql-control/backups":
                    raise database_error()
                return [f"{i + 1:032x}" for i in range(count)]
            if operation == "read":
                if path.startswith("/etc/systemd/system/relaxkonos-"):
                    if changed_job == "owner":
                        raise ValueError()
                    marker = {"certificate-renewal": "certificate renewal", "postgresql-backup": "PostgreSQL backup",
                              "subscription-refresh": "subscription refresh"}[path.split("relaxkonos-")[1].split(".")[0]]
                    return b"foreign" if changed_job == "marker" else ("# RelaxKonOS offline " + marker).encode()
                if path == "/etc/pam.d/relaxkonos":
                    return pam
                if locator:
                    return json.dumps(roots).encode()
                if path.endswith("install-state.json"):
                    if changed and observed.count((path, operation)) > 1:
                        return json.dumps(dict(doc, version="other")).encode()
                    return json.dumps(doc).encode()
                if path.endswith("install-manifest.json"):
                    if drift and observed.count((path, operation)) > 1:
                        return json.dumps(dict(manifest, version="changed")).encode()
                    return json.dumps(manifest).encode()
                if path.endswith(("/uninstall-relaxkonos.sh", "/user/relaxkon")):
                    return b"fixture"
            raise AssertionError((path, operation))

        result = io.StringIO()
        fake = SimpleNamespace(geteuid=lambda: 123, environ={"HOME": "/home/u", "XDG_STATE_HOME": "/xdg"},
                               access=lambda *args, **kwargs: True, X_OK=1)
        table = [("8:1", "/", "/")] + [("8:2", "/", m) for m in mounts] + [
            ("8:1", name, "/private-export-" + str(i)) for i, name in enumerate(aliases)]
        def status(unit):
            if unit in ("relaxkonos-server.service", "relaxkonos-proxy-expiry.service"):
                return dict(DropInPaths="/run/recovery.conf" if unit == override else "", NeedDaemonReload="no")
            if unit == "smbd.service":
                if user:
                    raise AssertionError("Personal preview inspected system Samba")
                observed.append((unit, "status"))
                if samba == "running" or samba == "changed" and observed.count((unit, "status")) > 1:
                    return dict(LoadState="loaded", ActiveState="active", MainPID="51")
            if unit == "relaxkonos-sing-box.service" and sing_box is not None:
                return sing_box
            if unit.split(".")[0] in ("relaxkonos-certificate-renewal", "relaxkonos-postgresql-backup",
                                      "relaxkonos-subscription-refresh"):
                binary = "/program/versions/v1/server/RelaxKonOS.Server"
                base = unit.split(".")[0]
                command = "other" if changed_job == "argument" else base.removeprefix("relaxkonos-") + "-once"
                return dict(LoadState="loaded", ActiveState=("active" if unit.endswith(".timer") else "activating")
                            if unit == running else "inactive",
                            Unit="other" if changed_job == "target" else base + ".service",
                            ExecStart="{ path=" + binary + " ; argv[]=" + binary + " " + command + " ; }",
                            MainPID="0", FragmentPath="/etc/systemd/system/" + unit,
                            DropInPaths="/foreign" if unit == override else "", NeedDaemonReload="no")
            return dict(LoadState="not-found", ActiveState="inactive", MainPID="0", FragmentPath="")

        def standalone():
            if user:
                raise AssertionError("Personal preview inspected system processes")
            return samba == "standalone"

        with patch.dict(world, inspect=inspect, os=fake, mount_boundaries=lambda: table,
                        unit_status=status, visible_smbd=standalone), \
                patch.object(sys, "stdin", io.StringIO(json.dumps(request))), contextlib.redirect_stdout(result):
            main()
        return json.loads(result.getvalue()), observed

    def test_samba_absence_needs_service_binary_and_process_checks(self):
        for scenario, expected in [(None, False), ("binary", None), ("running", None), ("standalone", None), ("denied", None)]:
            result, _ = self.collect(samba=scenario)
            self.assertIs(result["programShareConflict"], expected)
            self.assertIs(result["dataShareConflict"], expected)
            self.assertNotIn("/usr/sbin/smbd", json.dumps(result))
        with self.assertRaises(ValueError):
            self.collect(samba="changed")
        result, observed = self.collect(True)
        self.assertIsNone(result["programShareConflict"])
        self.assertIsNone(result["dataShareConflict"])
        self.assertNotIn(("/usr/sbin/smbd", "stat"), observed)

    def test_visible_smbd_and_hidden_process_table(self):
        probe = runpy.run_path(str(SOURCE))["visible_smbd"]
        for mount, name, expected in [(b"rw", b"python", False), (b"rw,hidepid=0", b"smbd[notifyd]", True),
                                      (b"rw,hidepid=2", b"python", True), (b"rw", b"smbd", True)]:
            def opened(path, mode):
                self.assertEqual(mode, "rb")
                self.assertIn(path, ("/proc/self/mountinfo", "/proc/12/comm"))
                return io.BytesIO(b"1 0 0:1 / /proc rw - proc proc " + mount + b"\n"
                                  if path.endswith("mountinfo") else name + b"\n")
            with patch.dict(probe.__globals__, open=opened, os=SimpleNamespace(listdir=lambda _: ["self", "12"])):
                self.assertIs(probe(), expected)

    def test_certificate_material_without_reading_keys(self):
        for user in (True, False):
            for present in (True, False, None):
                facts, observed = self.collect(user, certificates=present)
                self.assertIs(facts["dataBlocked"], present)
                target = ("/state" if user else "/data") + "/server/managed-certificates"
                self.assertIn((target, "nonempty"), observed)
                self.assertFalse(any(path.startswith(target + "/") for path, operation in observed))

    def test_inbound_artifacts_metadata_only(self):
        for user in (True, False):
            for parent in ("proxy/state", "proxy/config", "proxy/state/inbound", "proxy/config/inbound"):
                target = ("/state/" if user else "/data/") + parent
                for value in (True, False, None):
                    facts, observed = self.collect(user, inbound=(target, value))
                    self.assertIs(facts["dataBlocked"], value)
                    self.assertIn((target, "proxy-artifacts"), observed)
            for relative in ("proxy/state/proxy-server.receipts", "proxy/config/proxy-server.receipts.seal"):
                path = ("/state/" if user else "/data/") + relative
                facts, observed = self.collect(user, inbound=(path, True))
                self.assertTrue(facts["dataBlocked"])
                self.assertIn((path, "ledger"), observed)
            for value in (True, False, None):
                facts, observed = self.collect(user, inbound=("/etc/relaxkonos/proxy", value))
                self.assertIs(facts["dataBlocked"], False if user else value)
                self.assertEqual(not user, ("/etc/relaxkonos/proxy", "inbound-head") in observed)

    @unittest.skipUnless(sys.platform == "linux", "Requires Linux descriptor traversal")
    def test_orphan_names_without_opening_contents(self):
        check = runpy.run_path(str(SOURCE))["inspect"]
        check.__globals__["mounts"] = set()
        with tempfile.TemporaryDirectory() as root:
            for leaf in ("proxy-server.protected.expiry", "proxy-server.protected.uninstall",
                         "proxy-server.head.uninstall", "proxy-server.head.new", "proxy-server.protected.staged.new",
                         "mihomo-publication.protected", ".apply-x", "x.publication", "backup-x.yaml", "active.yaml.tmp",
                         "proxy-operations.json.new", "proxy-tun-recovery.json.bak", "mihomo-version-probe.pending"):
                # A dangling link must be counted without opening or following it.
                path = Path(root, leaf)
                path.symlink_to("missing")
                self.assertTrue(check(root, "proxy-artifacts"))
                self.assertEqual(leaf.startswith("proxy-server.head"), check(root, "inbound-head"))
                path.unlink()
            Path(root, "unrelated").touch()
            self.assertFalse(check(root, "proxy-artifacts"))
            self.assertFalse(check(root, "inbound-head"))

    @unittest.skipUnless(sys.platform == "linux", "Requires Linux descriptor traversal")
    def test_fixed_runtime_lock_metadata(self):
        check = runpy.run_path(str(SOURCE))["inspect"]
        check.__globals__["mounts"] = set()
        with tempfile.TemporaryDirectory() as root:
            def blocked():
                return check(root, "fixed-runtime", owner=os.getuid())

            state = Path(root, "state")
            state.mkdir(mode=0o700)
            self.assertTrue(blocked())
            lock = state / "instance.lock"
            lock.touch(mode=0o600)
            self.assertFalse(blocked())
            lock.write_bytes(b"not empty")
            self.assertTrue(blocked())
            lock.write_bytes(b"")
            lock.chmod(0o644)
            self.assertTrue(blocked())
            lock.chmod(0o600)
            extra = Path(root, "runtime.archive")
            extra.touch()
            self.assertTrue(blocked())
            extra.unlink()
            extra = state / "archive-state.json"
            extra.symlink_to("absent")
            self.assertTrue(blocked())
            extra.unlink()
            lock.unlink()
            lock.symlink_to("absent")
            self.assertTrue(blocked())

    def test_nginx_metadata_only(self):
        for user in (True, False):
            for present in (True, False, None, "absent"):
                facts, observed = self.collect(user, nginx=present)
                self.assertIs(facts["dataBlocked"], False if present == "absent" else present)
                target = ("/state" if user else "/data") + "/webserver/nginx"
                self.assertIn((target, "nonempty"), observed)
                self.assertFalse(any(path.startswith(target + "/") for path, operation in observed))

    def test_retained_business_directories(self):
        for user in (True, False):
            for name in ("server/application-deployments", "server/backup-recovery",
                         "server/tunnels/frp", "server/tunnels/recovery", "server/runtimes/frp/frps",
                         "privileged-runtimes/frp", "runtimes/frp", "proxy/config/profiles"):
                target = ("/state/" if user else "/data/") + name
                facts, observed = self.collect(user, retained=target)
                self.assertIs(facts["dataBlocked"], True)
                self.assertIn((target, "nonempty"), observed)
                self.assertFalse(any(path.startswith(target + "/") for path, operation in observed))

    def test_compose_metadata_only(self):
        for user in (True, False):
            for name in ("compose", "docker-compose", False, None):
                facts, observed = self.collect(user, compose=name)
                self.assertIs(facts["dataBlocked"], None if name is None else bool(name))
                self.assertTrue(any(operation == "compose" for path, operation in observed))

    def test_database_metadata_without_opening_ledger(self):
        for user in (True, False):
            def blocked(ledger):
                facts, observed = self.collect(user, ledger=ledger)
                self.assertFalse(any("relaxkonos.db" in name and op not in ("stat", "ledger")
                                     for name, op in observed))
                return facts["dataBlocked"]
            self.assertIs(blocked({}), True)
            self.assertIsNone(blocked({"": PermissionError}))
            for suffix in ("", "-wal", "-shm", "-journal"):
                for mode in (stat.S_IFREG, stat.S_IFLNK, stat.S_IFDIR, stat.S_IFIFO):
                    self.assertIs(blocked({"": stat.S_IFREG, suffix: mode}), mode != stat.S_IFREG)

    @unittest.skipUnless(sys.platform == "linux" and os.geteuid() != 0, "ordinary Linux account required")
    def test_private_home_ledger_paths(self):
        main = runpy.run_path(str(SOURCE))["main"]
        with tempfile.TemporaryDirectory(dir="/var/tmp") as home, patch.dict(os.environ, {"HOME": home}, clear=True):
            world = main.__globals__
            world["mounts"] = {point for _, _, point in world["mount_boundaries"]()}
            roots = world["roots"](True, os.geteuid())
            for path in roots.values():
                Path(path).mkdir(parents=True)
            state, program = Path(roots["State"]), Path(roots["Data"]) / "server"
            request = dict(mode="LinuxUser", id="rki-" + "1" * 32, version="v1")
            document = dict(schemaVersion=1, installed=True, mode="user", installRoot=roots["Data"],
                            installationId=request["id"], version=request["version"],
                            **{role.lower()+"Root": path for role, path in roots.items()})
            record = state / "install-state.json"
            record.write_text(json.dumps(document))
            record.chmod(0o600)
            (program / "versions/v1").mkdir(parents=True)
            (program / "current").symlink_to("versions/v1")
            database = state / "server/relaxkonos.db"
            database.parent.mkdir()

            manifest = state / "install-manifest.json"
            manifest.write_text(json.dumps(dict(schemaVersion=1, mode="user", installationId=request["id"],
                version=request["version"], programRoot=str(program), configurationRoot=roots["Config"],
                databaseRoot=str(database.parent), secretsRoot=roots["Config"] + "/secrets", logsRoot=str(state / "logs"),
                cacheRoot=roots["Cache"], stateRoot=str(state))))
            manifest.chmod(0o600)

            def check(expected, in_scope=True):
                result = io.StringIO()
                with patch.object(sys, "stdin", io.StringIO(json.dumps(request))), contextlib.redirect_stdout(result):
                    main()
                self.assertIs(json.loads(result.getvalue())["dataBlocked"], expected)
                self.assertIs(json.loads(result.getvalue())["manifest"], in_scope)
                self.assertNotIn(".purge-sqlite", result.getvalue())

            check(True)
            recovery = state / ".purge-sqlite"
            recovery.touch(mode=0)
            check(True, False)
            recovery.unlink()
            recovery.symlink_to("missing")
            check(True, False)
            recovery.unlink()
            database.touch(mode=0)
            check(False)
            proxy = state / "proxy/state"
            proxy.mkdir(parents=True)
            (proxy / "ordinary").touch(mode=0)
            check(False)
            receipts = proxy / "proxy-server.receipts"
            seal = state / "proxy/config/proxy-server.receipts.seal"
            seal.parent.mkdir()
            receipts.touch(mode=0)
            check(True)
            seal.touch(mode=0)
            check(False)
            receipts.unlink()
            check(True)
            receipts.symlink_to(seal)
            check(True)
            receipts.unlink()
            seal.unlink()
            check(False)
            for artifact in ("proxy-server.protected.expiry", "proxy-server.protected.uninstall",
                             "proxy-operations.json.new", "mihomo-publication.protected",
                             "proxy-server.receipts.seal", "proxy-server.receipts.new"):
                (proxy / artifact).touch(mode=0)
                check(True)
                (proxy / artifact).unlink()
            proxy.chmod(0)
            try:
                check(None)
            finally:
                proxy.chmod(0o700)
            check(False)
            web = state / "webserver"
            nginx = web / "nginx"
            nginx.mkdir(parents=True)
            web.chmod(0o100)
            try:
                check(False)
                (nginx / "site.conf").touch(mode=0)
                check(True)
                nginx.chmod(0)
                check(None)
            finally:
                web.chmod(0o700)
                nginx.chmod(0o700)
            (nginx / "site.conf").unlink()
            nginx.rmdir()
            nginx.symlink_to(database.parent)
            check(None)
            nginx.unlink()
            check(False)
            guardian = Path(roots["Data"]) / "guardian/state"
            guardian.mkdir(parents=True)
            files = [database.parent / "event-alerts.db", guardian / "workload-events.db", guardian / "script-claims.db", guardian / "workload-runs.db"]
            key = guardian / "script-claims.key"
            key.touch(mode=0)
            for file in files:
                file.touch(mode=0)
            result = io.StringIO()
            with patch.object(sys, "stdin", io.StringIO(json.dumps(request))), contextlib.redirect_stdout(result):
                main()
            resources = json.loads(result.getvalue())["resources"]
            self.assertEqual({x["path"] for x in resources if x["kind"] == "PlatformDatabase"},
                             {str(path) for path in [database, *files]})
            self.assertIn(str(key), {x["path"] for x in resources if x["kind"] == "Credentials"})
            compose = state / "compose"
            working = compose / "preview"
            working.mkdir(parents=True)
            ledger = compose / "stack-operations.json"
            ledger.touch(mode=0)
            check(False)
            side = working / ".draft"
            side.touch(mode=0)
            check(True)
            side.unlink()
            side.hardlink_to(ledger)
            check(True)
            side.unlink()
            ledger.unlink()
            working.rmdir()
            compose.rmdir()
            for suffix in ("-wal", "-shm", "-journal", ""):
                entry = database.with_name(database.name + suffix)
                if not suffix:
                    database.unlink()
                entry.symlink_to(record)
                check(True)
                entry.unlink()
                entry.mkdir()
                check(True)
                entry.rmdir()
                entry.touch(mode=0)
                check(False)
            self.assertEqual(json.loads(record.read_text()), document)

    def test_worker_registration_and_process_must_match(self):
        for kind in ("Docker", "Guardian"):
            with self.subTest(kind=kind):
                self.check_worker_registration(kind)

    def check_worker_registration(self, kind):
        service = kind.lower()
        marker = f"# RelaxKonOS offline {kind} watch\n".encode()
        api = runpy.run_path(str(SOURCE))
        workers = api["worker_evidence"]
        binary = "/program/versions/v1/server/RelaxKonOS.Server"
        fragment = f"/etc/systemd/system/relaxkonos-{service}-watch.service"
        status = dict(LoadState="loaded", ActiveState="active", MainPID="212", DropInPaths="",
                      FragmentPath=fragment, NeedDaemonReload="no", User="relaxkonos-server", Group="relaxkonos-server",
                      ExecStart="{ path=" + binary + " ; argv[]=" + binary + f" {service}-watch-worker ; }}")
        content = Mock(return_value=marker)
        process = Mock(return_value=(991, "98765", binary))
        image = SimpleNamespace(st_dev=1, st_ino=2, st_mode=stat.S_IFREG | 0o755, st_uid=0, st_gid=0,
                                st_size=1024, st_mtime_ns=1, st_ctime_ns=2)
        def inspect(path, *args, **kwargs):
            return image if path == binary else content(path, *args, **kwargs)

        command = (binary + f"\0{service}-watch-worker\0").encode()
        account = SimpleNamespace(getpwnam=lambda _: SimpleNamespace(pw_uid=991))

        def observe():
            return workers("/program/versions/v1")[kind + "Watch"]

        fake_os = SimpleNamespace(path=os.path, stat=Mock(return_value=image), fsencode=os.fsencode)
        with patch.dict(workers.__globals__, unit_status=lambda _: status, inspect=inspect, process_identity=process, os=fake_os), \
                patch.dict(sys.modules, pwd=account), patch("builtins.open", side_effect=lambda *_: io.BytesIO(command)):
            self.assertTrue(observe()[0])
            content.assert_called_once_with(fragment, "read", owner=0, limit=16384)
            for override in (dict(MainPID="0", ActiveState="activating"), dict(DropInPaths="override.conf"),
                             dict(FragmentPath=fragment + ".other"), dict(NeedDaemonReload="yes"),
                             dict(User="root"), dict(Group="root"), dict(LoadState="not-found"),
                             dict(ExecStart=status["ExecStart"].replace(service + "-watch", "proxy-expiry")),
                             dict(ExecStart=status["ExecStart"] * 2)):
                with patch.dict(status, override):
                    self.assertIsNone(observe())
            with patch.dict(status, MainPID="0", ActiveState="inactive"):
                self.assertFalse(observe()[0])
                with patch.object(image, "st_mode", stat.S_IFREG | 0o777):
                    self.assertIsNone(observe())
            with patch.object(fake_os.stat, "return_value", SimpleNamespace(st_dev=1, st_ino=3)):
                self.assertIsNone(observe())
            content.return_value = b"# RelaxKonOS proxy credential expiry\n"
            self.assertIsNone(observe())
            content.return_value = marker
            process.side_effect = [(991, "1", binary), (991, "2", binary)]
            self.assertIsNone(observe())
            process.side_effect = None
            command = (binary + "\0proxy-expiry-worker\0").encode()
            self.assertIsNone(observe())

    def test_worker_drift_invalidates_preview(self):
        main = runpy.run_path(str(SOURCE))["main"]
        with patch("runpy.run_path", return_value={"main": main}), \
                patch.dict(main.__globals__, worker_evidence=Mock(side_effect=[
                    {"DockerWatch": None}, {"DockerWatch": (True, "new process")}])):
            with self.assertRaises(ValueError):
                self.collect()

    def test_offline_integrations(self):
        jobs = ("CertificateRenewal", "PostgreSqlSchedule", "SubscriptionRefresh")
        result, _ = self.collect(running="relaxkonos-certificate-renewal.timer")
        rows = result["integrations"][-3:]
        self.assertEqual([r["kind"] for r in rows], list(jobs))
        self.assertEqual([r["running"] for r in rows], [True, False, False])
        self.assertTrue(all(r["associated"] and r["installed"] for r in rows))
        self.assertFalse(result["offlineJobBlocked"])
        self.assertNotIn("argv[]", json.dumps(result))
        for fault in ("marker", "argument", "target", "owner"):
            broken, _ = self.collect(changed_job=fault)
            self.assertIs(broken["offlineJobBlocked"], None if fault == "owner" else True)
            self.assertTrue(all(r["associated"] is None for r in broken["integrations"][-3:]))
        self.assertEqual(len(self.collect(True)[0]["integrations"]), 2)

    def test_offline_job_blockers(self):
        def blocked(grant, pending=None):
            return self.collect(pg=dict(BackupSchedule=grant, Pending=pending))[0]["offlineJobBlocked"]
        self.assertTrue(blocked({"Enabled": True}))
        self.assertTrue(blocked(None, {}))
        self.assertFalse(blocked({"Enabled": False}))
        self.assertIsNone(blocked({}))
        self.assertIsNone(self.collect(True)[0]["offlineJobBlocked"])
        self.assertTrue(self.collect(subscription_policy=True)[0]["offlineJobBlocked"])
        self.assertTrue(self.collect(relay=True)[0]["offlineJobBlocked"])
        self.assertIsNone(self.collect(True, relay=True)[0]["offlineJobBlocked"])
        for role in ("server", "proxy-expiry"):
            self.assertTrue(self.collect(override=f"relaxkonos-{role}.service")[0]["offlineJobBlocked"])
        for job in ("postgresql-backup", "certificate-renewal", "subscription-refresh"):
            for suffix in ("timer", "service"):
                self.assertTrue(self.collect(override=f"relaxkonos-{job}.{suffix}")[0]["offlineJobBlocked"])
            self.assertTrue(self.collect(running=f"relaxkonos-{job}.service")[0]["offlineJobBlocked"])

    def test_nested_mihomo_ledger_alone_blocks_purge(self):
        for root in ("/data", "/data/server", "/state", "/state/server", "/cfg", "/cache"):
            user = not root.startswith("/data")
            result, _ = self.collect(user, runtime_path=root + "/proxy/state/mihomo-runtime.json")
            self.assertTrue(result["dataBlocked" if user else "nestedMihomo"], root)

    def test_only_active_cleanup_executable_counts(self):
        self.assertTrue(self.collect()[0]["cleanup"])
        facts, observed = self.collect(missing_active=True)
        self.assertFalse(facts["cleanup"])
        self.assertFalse(any(name in ("/program/server/RelaxKonOS.Server", "/program/runtime/server/RelaxKonOS.Server")
                             for name, _ in observed))

    def test_proxy_service_registration(self):
        self.assertTrue(self.collect(proxy_state=True)[0]["dataBlocked"])
        self.assertFalse(self.collect()[0]["proxyServerRegistered"])
        self.assertTrue(self.collect(sing_box={"LoadState": "loaded", "ActiveState": "inactive"})[0]["proxyServerRegistered"])
        self.assertIsNone(self.collect(sing_box={})[0]["proxyServerRegistered"])
        self.assertIsNone(self.collect(True, sing_box={"LoadState":"loaded"})[0]["proxyServerRegistered"])

    def test_user(self):
        result, observed = self.collect(True)
        self.assertTrue(result["manifest"])
        self.assertIn(("/xdg/relaxkonos-deployment/user-roots.json", "read"), observed)
        self.assertIn(("/state/server/relaxkonos.db", "stat"), observed)
        self.assertNotIn(("/state/server/relaxkonos.db", "read"), observed)
        self.assertFalse(self.collect(True, escape=True)[0]["manifest"])
        resources = {(row["kind"], row["path"]) for row in result["resources"]}
        self.assertTrue({("Credentials", "/cfg/secrets"), ("Cache", "/cache"),
                         ("Audit", "/state/server/security-audit.db")} <= resources)
        self.assertNotIn(("/state/secrets", "stat"), observed)
        self.assertFalse(any(op == "read" and ("secrets" in path or path.endswith(".db")) for path, op in observed))

    def test_database_control_artifacts_only_block_system_data_purge(self):
        for root in ("/data", "/data/server"):
            for name in ("postgresql-control", "mysql-control"):
                target = root + "/" + name
                snapshot, observed = self.collect(db_control=target)
                self.assertTrue(snapshot["dataBlocked"])
                self.assertIn((target, "database-control"), observed)
                self.assertNotIn((target + "/state.json", "read"), observed)
                self.assertFalse(self.collect(True, db_control=target)[0]["dataBlocked"])

    def test_guardian_and_data_preflight(self):
        self.assertFalse(self.collect(False)[0]["guardianWorkloads"])
        self.assertTrue(self.collect(False, pending=True)[0]["dataBlocked"])
        self.assertTrue(self.collect(False, pending=True)[0]["cleanupPending"])
        self.assertFalse(self.collect(False)[0]["cleanupPending"])
        self.assertIsNone(self.collect(True)[0]["cleanupPending"])
        self.assertTrue(self.collect(False, guardian={"workloads.json": b'[{}]'})[0]["guardianWorkloads"])
        self.assertFalse(self.collect(True)[0]["guardianWorkloads"])
        self.assertFalse(self.collect(True)[0]["dataBlocked"])
        self.assertTrue(self.collect(True, pending=True)[0]["dataBlocked"])
        busy = self.collect(True, guardian={"workloads.json": b'[{"name":"private-name"}]'})[0]
        self.assertTrue(busy["guardianWorkloads"])
        self.assertNotIn("private-name", json.dumps(busy))
        for user in (False, True):
            both = self.collect(user, guardian={"workloads.json": b'[{}]', "scripts.json": b'[{"state":"running"}]'})[0]
            self.assertTrue(both["guardianWorkloads"])
            self.assertTrue(both["guardianScriptsBusy"])
            malformed = self.collect(user, guardian={"workloads.json": b'[{}]', "scripts.json": b'invalid'})[0]
            self.assertTrue(malformed["guardianWorkloads"])
            self.assertIsNone(malformed["guardianScriptsBusy"])
        self.assertIsNone(self.collect(True, guardian={"scripts.json": b'invalid'})[0]["guardianScriptsBusy"])
        for user in (False, True):
            for missing in ("script-claims.key", "script-claims.db"):
                self.assertIsNone(self.collect(user, guardian={missing: SimpleNamespace(st_mode=stat.S_IFREG, st_dev=1)})[0]["guardianScriptsBusy"])
            self.assertIsNone(self.collect(user, guardian={"scripts.json": b"[]"})[0]["guardianScriptsBusy"])
        for state in ("queued", "cancelling", "running", "succeeded", "interrupted"):
            body = json.dumps([dict(state=state)]).encode()
            metadata = SimpleNamespace(st_mode=stat.S_IFREG | 0o600, st_dev=1)
            self.assertEqual(self.collect(True, guardian={"scripts.json": body, "script-claims.key": metadata,
                                                          "script-claims.db": metadata})[0]["guardianScriptsBusy"],
                             state not in ("succeeded", "interrupted"))

    def test_directory_snapshot(self):
        api = runpy.run_path(str(SOURCE))
        world = api["inspect"].__globals__
        info = dict(st_dev=2, st_ino=7, st_mode=stat.S_IFDIR | 0o700, st_uid=0,
                    st_gid=0, st_size=4096, st_mtime_ns=11, st_ctime_ns=13)
        original = SimpleNamespace(**info)
        for operation in ("instances", "nonempty"):
            for fault in ("stable", "replaced", "removed", "modified"):
                with self.subTest(operation=operation, fault=fault):
                    last = {"replaced": SimpleNamespace(**{**info, "st_ino": 99}),
                            "removed": FileNotFoundError()}.get(fault, original)
                    after = SimpleNamespace(**{**info, "st_mtime_ns": 20}) if fault == "modified" else original
                    entry = SimpleNamespace(name="a" * 32)
                    fake = SimpleNamespace(O_PATH=1, O_DIRECTORY=2, O_NOFOLLOW=4, O_CLOEXEC=8,
                                           O_RDONLY=0, O_NONBLOCK=16, close=Mock(),
                                           stat=Mock(side_effect=[original, last]), open=Mock(side_effect=[10, 11]),
                                           fstat=Mock(side_effect=[original, after]),
                                           scandir=Mock(return_value=contextlib.nullcontext(iter([entry]))))
                    with patch.dict(world, os=fake, mounts=set()):
                        if fault == "stable":
                            self.assertEqual(api["inspect"]("/backups", operation),
                                             [entry.name] if operation == "instances" else True)
                        else:
                            with self.assertRaises(ValueError):
                                api["inspect"]("/backups", operation)
                    self.assertEqual(fake.close.call_count, 2)
                    fake.scandir.assert_called_once_with(11)

    def test_metadata_handle_binding(self):
        api = runpy.run_path(str(SOURCE))
        world = api["metadata"].__globals__
        content = b'{"stateRoot":"/state"}'
        info = dict(st_dev=1, st_ino=5, st_mode=stat.S_IFREG | 0o600, st_uid=123,
                    st_gid=123, st_size=len(content), st_mtime_ns=11, st_ctime_ns=13)
        original = SimpleNamespace(**info)
        for fault in ("stable", "owner", "writable", "open-missing", "changed-inode",
                      "changed-owner", "changed-mode", "same-size-edit", "renamed", "deleted"):
            with self.subTest(fault=fault):
                fake = SimpleNamespace(O_PATH=1, O_DIRECTORY=2, O_NOFOLLOW=4, O_CLOEXEC=8,
                                       O_RDONLY=0, O_NONBLOCK=16, close=Mock())
                def changed(**fields):
                    return SimpleNamespace(**{**info, **fields})
                first = {"owner": changed(st_uid=0), "writable": changed(st_mode=stat.S_IFREG | 0o622)}.get(fault, original)
                opened = {"changed-inode": changed(st_ino=8), "changed-owner": changed(st_uid=0),
                          "changed-mode": changed(st_mode=stat.S_IFREG | 0o666)}.get(fault, original)
                last = {"renamed": changed(st_ino=8), "deleted": FileNotFoundError()}.get(fault, original)
                fake.stat = Mock(side_effect=[first, last])
                fake.open = Mock(side_effect=[10, FileNotFoundError() if fault == "open-missing" else 11])
                fake.fstat = Mock(side_effect=[opened, changed(st_ctime_ns=14) if fault == "same-size-edit" else original])
                fake.fdopen = Mock(return_value=io.BytesIO(content))
                with patch.dict(world, os=fake, mounts=set()):
                    if fault == "stable":
                        self.assertEqual(api["metadata"]("/locator", 123), {"stateRoot": "/state"})
                    else:
                        with self.assertRaises(ValueError):
                            api["metadata"]("/locator", 123)
                if fault in ("owner", "writable", "open-missing", "changed-inode", "changed-owner", "changed-mode"):
                    fake.fdopen.assert_not_called()
                self.assertEqual(fake.close.call_count, 1 if fault in ("owner", "writable", "open-missing") else 2)
                if fake.open.call_count == 2:
                    self.assertEqual(fake.open.call_args.args[1], fake.O_NOFOLLOW | fake.O_CLOEXEC | fake.O_NONBLOCK)

    def test_user_state(self):
        for fields in (dict(schemaVersion=True), dict(installRoot="/other")):
            with self.subTest(fields=fields), self.assertRaises(ValueError):
                self.collect(True, state_fields=fields)

    def test_user_recovery_entry_is_never_read_or_reused(self):
        for kind in (stat.S_IFREG, stat.S_IFDIR, stat.S_IFLNK, stat.S_IFIFO, PermissionError):
            result, requests = self.collect(True, recovery=kind)
            self.assertIs(result["manifest"], None if kind is PermissionError else False)
            self.assertEqual(requests.count(("/state/.purge-sqlite", "ledger")), 2)
            self.assertNotIn(".purge-sqlite", json.dumps(result))
        with self.assertRaises(ValueError):
            self.collect(True, recovery="drift")

    def test_system_recovery_scope(self):
        self.assertIs(self.collect()[0]["manifest"], True)
        for kind in (stat.S_IFREG, stat.S_IFLNK, PermissionError):
            result, requests = self.collect(recovery=kind)
            self.assertIs(result["manifest"], None if kind is PermissionError else False)
            self.assertEqual(requests.count(("/data/.purge-sqlite", "ledger")), 2)
            self.assertNotIn(".purge-sqlite", json.dumps(result))
        with self.assertRaises(ValueError):
            self.collect(recovery="drift")

    def test_user_manifest(self):
        for override in (dict(secretsRoot="/state/secrets"), dict(databaseRoot="/state/../outside"),
                         dict(schemaVersion=True), dict(installationId="different"), dict(mode="system"), dict(version="v0")):
            with self.subTest(override=override):
                result, observed = self.collect(True, overrides=override)
                self.assertIs(result["manifest"], False)
                self.assertFalse(any(".." in path for path, _ in observed))
        with self.assertRaises(ValueError):
            self.collect(True, drift=True)

    def test_bind_sources_are_reported_only_by_affected_role(self):
        for user, aliases, expected in (
            (True, ["/data/bin/secret", "/state/server"], ["State", "UserBin"]),
            (False, ["/data/server", "/program-old"], ["Data"]),
            (False, ["/usr/local/lib/relaxkonos"], ["Program"]),
            (False, ["/data/guardian"], ["Data", "Program"]),
        ):
            result, observed = self.collect(user, aliases=aliases)
            self.assertEqual(result["mounted"], expected)
            self.assertNotIn("private-export", json.dumps(result))
            self.assertFalse(any("private-export" in path for path, _ in observed))

    def test_nested_mounts(self):
        result, observed = self.collect(True, mounts=["/data/other", "/data/bin/private", "/data/server-old",
                                                    "/state/cache/private", "/cfg2", "/cache/user secrets"])
        self.assertEqual(result["mounted"], ["Cache", "State", "UserBin"])
        self.assertNotIn("private", json.dumps(result))
        self.assertFalse(any("private" in path for path, _ in observed))
        result, _ = self.collect(mounts=["/data-shadow", "/program/other", "/data/a", "/data/b"])
        self.assertEqual(result["mounted"], ["Data", "Program"])
        self.assertEqual(self.collect(mounts=["/data2", "/program-old"])[0]["mounted"], [])

    def test_agent_and_core_journals_are_distinct_metadata_only(self):
        for user in (False, True):
            root = "/data/guardian/state/" if user else "/data/guardian/"
            server = "/state/server/" if user else "/data/server/"
            files = {name: SimpleNamespace(st_dev=1, st_mode=stat.S_IFREG | 0o600)
                     for name in ("script-claims.db", "workload-events.db", "workload-runs.db")}
            result, observed = self.collect(user, guardian=files)
            actual = {row["path"] for row in result["resources"] if row["kind"] == "PlatformDatabase"}
            self.assertEqual(actual, {server+"relaxkonos.db", server+"event-alerts.db", *(root+n for n in files)})
            self.assertFalse(any(path in actual and op == "read" for path, op in observed))
            files["script-claims.db"].st_mode = stat.S_IFDIR
            result, _ = self.collect(user, guardian=files)
            self.assertIn("PlatformDatabase", result["unverified"])

    def test_system(self):
        result, observed = self.collect()
        self.assertIn(("/etc/relaxkonos/server.env", "stat"), observed)
        self.assertNotIn(("/etc/relaxkonos/server.env", "read"), observed)
        self.assertEqual(len([r for r in result["resources"] if r["kind"] == "PostgreSql"]), 2)
        self.assertTrue(result["remnants"])
        self.assertTrue(result["deployment"]["tools"])
        self.assertFalse(result["deployment"]["pamManaged"])
        resources = {(r["kind"], r["path"]) for r in result["resources"]}
        self.assertTrue({("Certificate", "/data/server/certificates/bootstrap.pfx"),
                         ("Certificate", "/var/lib/relaxkonos/certificates"),
                         ("Certificate", "/data/server/managed-certificates"),
                         ("Audit", "/data/server/security-audit.db")} <= resources)
        self.assertFalse(any(op == "read" and path.endswith((".env", ".db", ".pfx", "privileged-helper.json"))
                             for path, op in observed))

        for base in ("/data", "/var/lib/relaxkonos"):
            instance = "0" * 31 + "1"
            self.assertIn(("DatabaseBackup", base + "/mysql-control/backups/" + instance), resources)
            self.assertIn(("DatabaseBackup", base + "/postgresql-control/backups/" + instance), resources)
            self.assertIn(("Certificate", base + "/mysql/" + instance + "/remote-tls"), resources)
        self.assertFalse(result["truncated"])
        self.assertFalse(result["unverified"])

    def test_database_coverage(self):
        for error in (FileNotFoundError, PermissionError, OverflowError):
            result, _ = self.collect(database_error=error)
            self.assertEqual("DatabaseBackup" in result["unverified"], error != FileNotFoundError)
            self.assertEqual(result["truncated"], error == OverflowError)
        result, _ = self.collect(count=256)
        self.assertEqual(len(result["resources"]), 256)
        self.assertTrue(result["truncated"])
        self.assertIn("DatabaseBackup", result["unverified"])
        self.assertIn("MySql", result["unverified"])

    def test_deployment(self):
        marker = b"# Managed by RelaxKonOS PAM authentication service."
        self.assertTrue(self.collect(pam=marker + b"\nlocal")[0]["deployment"]["pamManaged"])
        self.assertFalse(self.collect(pam=marker + b" suffix")[0]["deployment"]["pamManaged"])
        result, _ = self.collect(private=True)
        self.assertIsNone(result["deployment"]["server"])
        self.assertIsNone(result["deployment"]["pam"])
        self.assertIsNone(self.collect(True)[0]["deployment"])

    def test_integrations(self):
        api = runpy.run_path(str(SOURCE))
        world = api["integrations"].__globals__
        sample = dict(LoadState="loaded", ActiveState="active", MainPID="42", DropInPaths="",
                      FragmentPath="/etc/systemd/system/relaxkonos-server.service", NeedDaemonReload="no")
        def inspect(path, operation="stat", *, owner=None, limit=262144):
            if operation == "read":
                return b"42" if path.endswith(".pid") else b"1234"
            return SimpleNamespace(st_uid=123, st_size=4)
        def identity(pid):
            return (123, "1234", "/active/server/RelaxKonOS.Server")
        with patch.dict(world, unit_status=lambda unit: sample, process_identity=identity, inspect=inspect):
            def collect(personal):
                return api["integrations"](personal, "/state", "/active", 123, "/data")
            self.assertTrue(collect(True)[0]["running"])
            self.assertIsNone(collect(True)[1]["associated"])
            with patch.dict(world, process_identity=lambda pid: (123, "1234", "/data/guardian/program/RelaxKonOS.Guardian.Agent")):
                self.assertTrue(collect(True)[1]["associated"])
                with patch.dict(sample, FragmentPath="/etc/systemd/system/relaxkonos-guardian.service"):
                    self.assertTrue(collect(False)[1]["associated"])
                    with patch.dict(world, process_identity=lambda pid: (0, "1234", "/active/guardian/RelaxKonOS.Guardian.Agent")):
                        self.assertIsNone(collect(False)[1]["associated"])
            self.assertTrue(collect(False)[0]["associated"])
            sample["ActiveState"] = "inactive"
            self.assertFalse(collect(False)[0]["running"])
            sample["ActiveState"] = "active"
            sample["DropInPaths"] = "/foreign"
            self.assertIsNone(collect(False)[0]["associated"])
            world["process_identity"] = lambda pid: (123, "4321", identity(pid)[2])
            self.assertIsNone(collect(True)[0]["running"])

    def test_incomplete(self):
        for user in (True, False):
            with self.assertRaises(PermissionError):
                self.collect(user, denied=True)
            with self.assertRaises(ValueError):
                self.collect(user, changed=True)


if __name__ == "__main__":
    unittest.main()
