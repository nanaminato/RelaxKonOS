"""Check both self-contained Linux uninstallers against the same mount namespace snapshots."""
from pathlib import Path
import io
import runpy
from unittest.mock import patch
import posixpath
import re
import textwrap
from types import SimpleNamespace
import unittest

ROOT = Path(__file__).resolve().parents[2]


def policy(script):
    text = (ROOT / script).read_text()
    start = text.index("def check_mount_scope(")
    end = text.index('with open("/proc/self/mountinfo"', start)
    code = textwrap.dedent(text[text.rfind("\n", 0, start) + 1:end])
    namespace = dict(os=SimpleNamespace(path=posixpath), re=re)
    exec(code, namespace)
    return namespace["check_mount_scope"]


def mount(source, destination, device="8:2"):
    return f"4 2 {device} {source} {destination} rw - ext4 /dev/test rw"


class MountScope(unittest.TestCase):
    def check(self, extra, allowed=False):
        for script in ("deployment/bootstrap/uninstall-relaxkonos.sh", "deployment/user/relaxkon"):
            with self.subTest(script=script, extra=extra):
                verify = policy(script)
                args = (extra, ["/var/data"], self.assertTrue)
                if allowed:
                    verify(*args)
                else:
                    self.assertRaises(AssertionError, verify, *args)

        preview = runpy.run_path(str(ROOT / "Client/RelaxKonOS.Client/Services/ServerCenter/UninstallPreview/LinuxUninstallFacts.py"))
        with patch("builtins.open", return_value=io.BytesIO("\n".join(extra).encode())):
            try:
                blocked = preview["mounted_scope"](preview["mount_boundaries"](), "/var/data")
            except ValueError:
                blocked = True
        self.assertEqual(blocked, not allowed, "Preview and installer must agree.")

    def test_reverse_bind(self):
        root = mount("/vm", "/")
        for origin in ("/vm/var/data", "/vm/var/data/db", "/vm/var", "/vm"):
            self.check([root, mount(origin, r"/published\040folder")])
        self.check([root, mount("/vm/var/data-old", "/published")], True)
        self.check([root, mount("/vm/var/data", "/published", "8:3")], True)

    def test_nested_volume(self):
        base = [mount("/", "/"), mount(r"/disk\040one", "/var", "8:3")]
        self.check(base, True)
        self.check(base + [mount(r"/disk\040one/data/db", "/published", "8:3")])
        self.check(base + [mount("/other", "/var/data/mounted", "8:4")])
        self.check(base + [mount("/other", "/var", "8:4")])

    def test_kernel_namespace_is_not_a_directory(self):
        root = mount("/", "/")
        ns = "5 2 0:4 net:[123] /run/netns/test rw - nsfs nsfs rw"
        self.check([root, ns], True)
        self.check([root, ns.replace("/run/netns/test", "/var/data/test")])
        self.check([root, ns.replace("net:[123]", "invalid")])
        self.check([root, ns.replace("- nsfs", "- ext4")])

    def test_unlinked_tmpfs_bind_in_private_boot(self):
        root = mount("/", "/")
        overlay = "5 2 0:68 /.#proc-kmsgabc//deleted /proc/kmsg ro - tmpfs tmpfs rw"
        self.check([root, overlay], True)
        self.check([root, overlay.replace("/proc/kmsg", "/var/data/test")])
        self.check([root, overlay.replace("0:68", "8:2")])
        self.check([root, overlay.replace("tmpfs", "ext4")])
        self.check([root, overlay.replace("/.#proc", "/../.#proc")])
        self.check([root, overlay.replace("/proc/kmsg", "/proc/kmsg//deleted")])

    def test_unknown_namespace(self):
        self.check([])
        self.check([mount("/", "/"), "malformed"])
        self.check([mount("/", "/"), mount("relative", "/published")])


if __name__ == "__main__":
    unittest.main()
