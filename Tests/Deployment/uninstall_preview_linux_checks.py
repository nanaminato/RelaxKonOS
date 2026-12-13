"""Offline fixture for the exact embedded Python checks. No host connection or deployment."""
import contextlib
import io
import json
from pathlib import Path
import runpy
import stat
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import patch

SOURCE = (Path(__file__).resolve().parents[2] / "Client/RelaxKonOS.Client/Services/ServerCenter/"
          "UninstallPreview/LinuxUninstallFacts.py")


class PreviewTests(unittest.TestCase):
    def collect(self, user=False, *, escape=False, changed=False, denied=False, mounts=(), overrides=None,
                drift=False, state_fields=None, pam=b"local", private=False, database_error=None, count=1):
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

        def inspect(path, operation="stat"):
            observed.append((path, operation))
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
        with patch.dict(world, inspect=inspect, os=fake, mount_boundaries=lambda: set(mounts),
                        unit_status=lambda unit: {"LoadState": "not-found"}), \
                patch.object(sys, "stdin", io.StringIO(json.dumps(request))), contextlib.redirect_stdout(result):
            main()
        return json.loads(result.getvalue()), observed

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

    def test_user_state(self):
        for fields in (dict(schemaVersion=True), dict(installRoot="/other")):
            with self.subTest(fields=fields), self.assertRaises(ValueError):
                self.collect(True, state_fields=fields)

    def test_user_manifest(self):
        for override in (dict(secretsRoot="/state/secrets"), dict(databaseRoot="/state/../outside"),
                         dict(schemaVersion=True), dict(installationId="different"), dict(mode="system"), dict(version="v0")):
            with self.subTest(override=override):
                result, observed = self.collect(True, overrides=override)
                self.assertIsNone(result["manifest"])
                self.assertFalse(any(".." in path for path, _ in observed))
        with self.assertRaises(ValueError):
            self.collect(True, drift=True)

    def test_nested_mounts(self):
        result, observed = self.collect(True, mounts=["/data/other", "/data/bin/private", "/data/server-old",
                                                    "/state/cache/private", "/cfg2", "/cache/user secrets"])
        self.assertEqual(result["mounted"], ["Cache", "State", "UserBin"])
        self.assertNotIn("private", json.dumps(result))
        self.assertFalse(any("private" in path for path, _ in observed))
        result, _ = self.collect(mounts=["/data-shadow", "/program/other", "/data/a", "/data/b"])
        self.assertEqual(result["mounted"], ["Data", "Program"])
        self.assertEqual(self.collect(mounts=["/data2", "/program-old"])[0]["mounted"], [])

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
        def inspect(path, operation="stat"):
            if operation == "read":
                return b"42" if path.endswith(".pid") else b"1234"
            return SimpleNamespace(st_uid=123, st_size=4)
        def identity(pid):
            return (123, "1234", "/active/server/RelaxKonOS.Server")
        with patch.dict(world, unit_status=lambda unit: sample, process_identity=identity, inspect=inspect):
            def collect(personal):
                return api["integrations"](personal, "/state", "/active", 123)
            self.assertTrue(collect(True)[0]["running"])
            self.assertIsNone(collect(True)[1]["associated"])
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
