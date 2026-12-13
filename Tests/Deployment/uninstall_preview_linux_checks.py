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
    def collect(self, user=False, *, escape=False, changed=False, denied=False, mounts=()):
        main = runpy.run_path(str(SOURCE))["main"]
        world = main.__globals__
        request = dict(mode="LinuxUser" if user else "LinuxSystem", id="rki-" + "1" * 32, version="v1")
        roots = dict(dataRoot="/data", configRoot="/cfg", stateRoot="/state", cacheRoot="/cache") if user else dict(
            installRoot="/program", dataRoot="/data")
        doc = dict(schemaVersion=1 if user else 2, installed=True, mode="user" if user else "linuxSystem",
                   version="v1", installationId=request["id"], **roots)
        if user:
            doc["installRoot"] = "/data"
        manifest = dict(programRoot="/data/server", configurationRoot="/cfg", databaseRoot="/state/server",
                        secretsRoot="/state/secrets", logsRoot="/state/logs", cacheRoot="/cache",
                        stateRoot="/state-shadow" if escape else "/state")
        observed = []

        def inspect(path, operation="stat"):
            observed.append((path, operation))
            if path.endswith((".pid", ".starttime")):
                raise FileNotFoundError()
            locator = path.endswith("roots.json")
            if locator and denied:
                raise PermissionError()
            if operation == "stat":
                mode = stat.S_IFDIR | 0o700 if path in roots.values() else stat.S_IFREG | 0o700
                return SimpleNamespace(st_dev=1, st_mode=mode, st_uid=123 if user else 0)
            if operation == "link":
                return "versions/v1"
            if operation == "instances":
                return ["2" * 32]
            if operation == "read":
                if locator:
                    return json.dumps(roots).encode()
                if path.endswith("install-state.json"):
                    if changed and observed.count((path, operation)) > 1:
                        return json.dumps(dict(doc, version="other")).encode()
                    return json.dumps(doc).encode()
                if path.endswith("install-manifest.json"):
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
