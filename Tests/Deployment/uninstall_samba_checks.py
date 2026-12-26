"""Exercise the production LinuxSystem uninstall preflight, even on a Windows build host."""
from pathlib import Path
import posixpath
from types import SimpleNamespace
import sys
import unittest
from unittest.mock import patch


ENTRY = "/etc/samba/smb.conf"
INCLUDE = "/etc/samba/external.conf"
PROGRAM = "/opt/relaxkonos"
DATA = "/var/lib/relaxkonos"
SCRIPT = (Path(__file__).resolve().parents[2] / "deployment/bootstrap/uninstall-relaxkonos.sh").read_text(encoding="utf-8")
SOURCE = SCRIPT.split("<<'SAMBA'\n", 1)[1].split("\ntry:\n    print(hashlib.sha256(json.dumps(snapshot()", 1)[0]


class SambaRemoval(unittest.TestCase):
    def setUp(self):
        self.load("true", "false")

    def load(self, purge, keep):
        ns = self.ns = {}
        with patch.object(sys, "argv", ["-", PROGRAM, DATA, purge, keep]):
            exec(SOURCE, ns)
        self.config = {ENTRY: "[global]\ninclude = " + INCLUDE,
                       INCLUDE: "[External$]\nbrowseable=no\ndirectory=/srv/team"}
        self.native = "[global]\n[External$]\n\tpath = /srv/team\n"
        self.users = []
        self.inode = 10
        self.state = "LoadState=loaded\nActiveState=inactive\nSubState=dead\nNeedDaemonReload=no\nMainPID=0\n"
        self.command = "/usr/sbin/smbd --foreground --configfile=" + ENTRY
        self.targets = {"/srv/alias": DATA + "/server"}
        ns["os"] = SimpleNamespace(path=SimpleNamespace(
            normpath=posixpath.normpath, commonpath=posixpath.commonpath,
            lexists=lambda path: path.endswith("usershares"), isdir=lambda _: True, islink=lambda _: False,
            realpath=lambda path, strict: self.targets.get(path, posixpath.normpath(path))),
            stat=lambda _: SimpleNamespace(st_dev=1, st_ino=self.inode), listdir=lambda _: self.users)
        ns["read_config"] = lambda path: (self.config[path].encode(), self.inode)
        ns["output"] = self.output

    def output(self, args):
        if args[0] == "/usr/bin/systemctl":
            return self.state + "ExecStart={ path=/usr/sbin/smbd ; argv[]=" + self.command + " ; }\n"
        self.assertEqual(args, ["/usr/bin/testparm", "-s", ENTRY])
        return self.native

    def test_hidden_share_and_ancestors(self):
        folder = self.ns["check_folder"]
        for path in (PROGRAM, "/opt", PROGRAM + "/current", "/etc/relaxkonos", "/usr/local/lib",
                     DATA + "/server", "/srv/alias", "/srv/../opt", "/"):
            with self.subTest(path=path), self.assertRaisesRegex(SystemExit, "deployment.smb_path_in_use"):
                folder(path)
        folder(PROGRAM + "-copy")
        self.assertIn("external$", self.ns["snapshot"]()[2])

    def test_retained_data_and_agent(self):
        self.load("false", "false")
        self.ns["check_folder"](DATA + "/server")
        with self.assertRaises(SystemExit):
            self.ns["check_folder"](DATA + "/guardian")
        self.load("false", "true")
        self.ns["check_folder"](DATA + "/guardian")

    def test_ambiguous_config(self):
        for body in ("[homes]\npath=/srv", "include=" + ENTRY, "include=/missing", "path=/srv/team",
                     "[one]\npath=/srv\npath=/srv", "[a]\npath=/srv\n[A]\npath=/srv",
                     "[a]\npath=/srv/\\\nteam", "[a]\npath=/srv/%U", "[a]\npath=../relative",
                     "usershare path=/srv", "registry shares=yes", "config backend=registry",
                     "[a]\ncopy=other", "[a]\ncomment=NoPath"):
            self.config[INCLUDE] = body
            with self.subTest(body=body), self.assertRaises((ValueError, KeyError)):
                self.ns["inspect"](ENTRY)

    def test_effective_config_and_identity(self):
        snapshot = self.ns["snapshot"]
        before = snapshot()
        self.inode += 1
        self.assertNotEqual(snapshot(), before)
        self.users.append("team")
        with self.assertRaises(ValueError):
            snapshot()
        self.users.clear()
        self.native = self.native.replace("/srv/team", "/srv/other")
        with self.assertRaises(ValueError):
            snapshot()
        self.native += "[late]\n\tpath = " + DATA + "\n"
        with self.assertRaises(SystemExit):
            snapshot()

    def test_daemon_reload_and_changed_command(self):
        service = self.ns["service"]
        self.command += " ; ignore_errors=no ; start_time=[Mon] ; pid=250"
        before = service()
        self.command = self.command.replace("[Mon] ; pid=250", "[n/a] ; pid=0")
        self.assertEqual(service(), before)
        self.command = self.command.replace("--foreground", "--daemon")
        self.assertNotEqual(service(), before)
        self.command = self.command.replace("--daemon", "--foreground")
        self.state += "InvocationID=changed\n"
        self.assertNotEqual(service(), before)

    def test_service_evidence(self):
        service = self.ns["service"]
        for extra in (" -s /other", " $SMBDOPTIONS", " --option=x", " --configfile="):
            with self.subTest(extra=extra), self.assertRaises(ValueError):
                self.command = "/usr/sbin/smbd -s " + ENTRY + extra
                service()
        self.state = "LoadState=not-found\nActiveState=inactive\nMainPID=0\n"
        self.assertIsNone(service())
        self.ns["os"].path.lexists = lambda _: True
        with self.assertRaises(ValueError):
            service()


if __name__ == "__main__":
    unittest.main()
