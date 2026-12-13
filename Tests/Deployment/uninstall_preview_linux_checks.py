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
    def collect(self, user=False, *, escape=False, changed=False, denied=False):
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
        with patch.dict(world, inspect=inspect, os=fake, mount_boundaries=lambda: set()), \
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

    def test_system(self):
        result, observed = self.collect()
        self.assertIn(("/etc/relaxkonos/server.env", "stat"), observed)
        self.assertNotIn(("/etc/relaxkonos/server.env", "read"), observed)
        self.assertEqual(len([r for r in result["resources"] if r["kind"] == "PostgreSql"]), 2)
        self.assertTrue(result["remnants"])

    def test_incomplete(self):
        for user in (True, False):
            with self.assertRaises(PermissionError):
                self.collect(user, denied=True)
            with self.assertRaises(ValueError):
                self.collect(user, changed=True)


if __name__ == "__main__":
    unittest.main()
