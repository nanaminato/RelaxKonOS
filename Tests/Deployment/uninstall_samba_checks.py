"""Exercise the production LinuxSystem uninstall preflight, even on a Windows build host."""
from io import BytesIO, StringIO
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
SOURCE = SCRIPT.split("<<'SAMBA'\n", 1)[1].split("\ntry:\n    native = snapshot()", 1)[0]


class SambaRemoval(unittest.TestCase):
    def setUp(self):
        self.load("true", "false")

    def load(self, purge, keep):
        ns = self.ns = {}
        with patch.object(sys, "argv", ["-", PROGRAM, DATA, purge, keep, "", "revision"]):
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
            dirname=posixpath.dirname, normpath=posixpath.normpath, commonpath=posixpath.commonpath,
            lexists=lambda path: path.endswith("usershares"), isdir=lambda _: True, islink=lambda _: False,
            realpath=lambda path, strict: self.targets.get(path, posixpath.normpath(path))),
            stat=lambda _: SimpleNamespace(st_dev=1, st_ino=self.inode), listdir=lambda _: self.users)
        ns["read_config"] = lambda path: (self.config[path].encode(), self.inode)
        ns["output"] = self.output
        self.processes = ns["smbd_processes"]
        ns["smbd_processes"] = lambda: []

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

    def test_explicit_component_requires_no_reserved_source_and_checks_retained_data(self):
        self.ns["cleanup"] = True
        system = self.ns["os"]
        def absent(path):
            raise FileNotFoundError()
        system.lstat = absent
        self.ns["snapshot"]()
        system.lstat = lambda _: object()
        with self.assertRaises(ValueError):
            self.ns["snapshot"]()
        system.lstat = absent
        self.config[INCLUDE] += "\n# RelaxKonOS SMB managed include - do not edit"
        with self.assertRaises(ValueError):
            self.ns["snapshot"]()
        with patch.object(sys, "argv", ["-", PROGRAM, DATA, "false", "false", "smb,mihomo", "revision"]):
            exec(SOURCE, self.ns)
        self.assertIn(DATA, self.ns["roots"])

    def test_no_service_cannot_hide_dangling_configuration_parent(self):
        self.ns["cleanup"] = True
        self.ns["service"] = lambda: None
        def lookup(path):
            if path == "/etc/samba":
                return SimpleNamespace(st_mode=0o120777, st_uid=0)
            raise FileNotFoundError()
        self.ns["os"].lstat = lookup
        with self.assertRaises(ValueError):
            self.ns["snapshot"]()

    def test_service_mount_projection(self):
        project = self.ns["mount_view"]
        paths = {INCLUDE, "/srv/team", "/srv/team work", DATA}
        root = "1 0 8:1 / / rw - ext4 /dev/root rw\n"
        clone = "23 0 8:1 / / ro - ext4 /dev/root ro\n"
        def mount(source, target):
            return f"24 23 8:1 {source} {target} ro - ext4 /dev/root ro\n"

        baseline = project([root], paths)
        self.assertEqual(project([clone, mount("/private/tmp", "/tmp"), mount(DATA, "/srv/teams")], paths), baseline)
        for target in ["/etc", INCLUDE, "/srv", "/srv/team", "/srv/team/sub", "/srv/team\\040work/sub",
                       DATA + "/child"]:
            with self.subTest(target=target):
                self.assertNotEqual(project([clone, mount(DATA, target)], paths), baseline)
        self.assertNotEqual(project([clone, mount("/clean", "/srv")], paths),
                            project([clone, mount("/private", "/srv")], paths))
        for rows in ([], [root, root], [root, "malformed"], [root, mount(DATA, "/srv/../srv")]):
            with self.assertRaises(ValueError):
                project(rows, paths)

    def test_service_view_rechecks_after_testparm(self):
        system = self.ns["os"]
        system.readlink = lambda _: "mnt:[1]"
        state = {"MainPID": "55", "MountNamespace": "mnt:[2]"}
        self.ns["service"] = lambda: (ENTRY, state)
        root = "1 0 8:1 / / rw - ext4 /dev/root rw\n"
        bind = "2 1 8:1 /var/lib/relaxkonos /srv/team/sub rw - ext4 /dev/root rw\n"
        opened = []
        def mounts(path, **kwargs):
            opened.append(path)
            return StringIO(root + (bind if len(opened) == 4 else ""))
        self.ns["open"] = mounts
        with self.assertRaises(ValueError):
            self.ns["snapshot"]()
        self.assertEqual(opened, ["/proc/self/mountinfo", "/proc/55/mountinfo"] * 2)
        self.ns["open"] = lambda *args, **kwargs: StringIO(root)
        self.ns["snapshot"]()
        system.stat = lambda p: SimpleNamespace(st_dev=1, st_ino=11 if p == "/proc/55/root" + INCLUDE else self.inode)
        with self.assertRaises(ValueError):
            self.ns["snapshot"]()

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

    def test_process_evidence_for_unlinked_and_inaccessible_daemons(self):
        system = self.ns["os"]
        system.listdir = lambda _: ["self", "105"]
        system.path.basename = posixpath.basename
        system.path.isfile = lambda _: True
        system.path.samefile = lambda a, b: True
        image = "/usr/sbin/smbd"
        table = b"1 0 0:1 / /proc rw - proc proc rw\n"
        name = b"smbd\n"

        def task(path, mode):
            self.assertEqual(mode, "rb")
            return BytesIO({"/proc/self/mountinfo": table, "/proc/105/comm": name,
                            "/proc/105/stat": b"105 (worker ) name) S 55 0 0\n"}[path])

        self.ns["open"] = task
        system.readlink = lambda path: image if path.endswith("/exe") else "mnt:[2]"
        self.assertEqual(list(self.processes()), [("105", "55", "mnt:[2]")])
        for image in ("/usr/sbin/smbd (deleted)", "/opt/other/smbd"):
            with self.assertRaises(ValueError):
                list(self.processes())
        system.readlink = lambda _: (_ for _ in ()).throw(PermissionError())
        with self.assertRaises(ValueError):
            list(self.processes())
        name = b"other\n"
        self.assertEqual(list(self.processes()), [])
        table = table.rstrip() + b",hidepid=2\n"
        with self.assertRaises(ValueError):
            list(self.processes())

    def test_service_tree_requires_one_master_in_one_namespace(self):
        main = {"MainPID": "55", "MountNamespace": "mnt:[2]"}
        check = self.ns["verify_smbd_tree"]
        workers = [("57", "56", "mnt:[2]"), ("55", "1", "mnt:[2]"), ("56", "55", "mnt:[2]")]
        self.ns["smbd_processes"] = lambda: workers
        check(main)
        with self.assertRaises(ValueError):
            self.ns["service"]()
        self.state = "LoadState=not-found\nActiveState=inactive\nMainPID=0\n"
        with self.assertRaises(ValueError):
            self.ns["service"]()
        for rows in ([], workers + [("58", "1", "mnt:[2]")],
                     workers + [("58", "55", "mnt:[3]")], workers + [("58", "58", "mnt:[2]")],
                     workers + [("58", "59", "mnt:[2]"), ("59", "58", "mnt:[2]")]):
            self.ns["smbd_processes"] = lambda: rows
            with self.subTest(rows=rows), self.assertRaises(ValueError):
                check(main)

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
