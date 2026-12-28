"""Check the handoff driver without accessing any Android device or server."""
from types import SimpleNamespace
import unittest
from unittest.mock import patch

from drive_nginx_handoff import exercise, tablet_loopback


class TabletTransportTests(unittest.TestCase):
    def setUp(self):
        self.target = ["adb", "-t", "51"]
        self.mapping = b"usb tcp:9011 tcp:41234"
        self.previous = b"usb tcp:9010 tcp:41111"
        self.existing = [self.previous]
        self.user = b"0"

    def adb(self, command, **options):
        self.assertEqual(command[:3], self.target)
        self.assertTrue(options["check"])
        args = command[3:]
        if args == ["shell", "getprop", "ro.product.model"]:
            data = b"Test tablet"
        elif args == ["shell", "am", "get-current-user"]:
            data = self.user
        elif args == ["reverse", "--no-rebind", "tcp:0", "tcp:41234"]:
            self.existing.append(self.mapping)
            data = b"9011"
        elif args == ["reverse", "--list"]:
            data = b"\n".join(self.existing)
        elif args == ["reverse", "--remove", "tcp:9011"]:
            self.existing.remove(self.mapping)
            data = b""
        else:
            self.fail("unexpected ADB request")
        return SimpleNamespace(stdout=data + b"\r\n")

    def test_interruption_only_removes_created_listener(self):
        with patch("drive_nginx_handoff.subprocess.run", self.adb), self.assertRaises(InterruptedError):
            with tablet_loopback(self.target, "41234") as port:
                self.assertEqual(port, "9011")
                raise InterruptedError()
        self.assertEqual(self.existing, [self.previous])

    def test_replaced_listener_is_never_removed(self):
        replacement = b"usb tcp:9011 tcp:41112"
        with patch("drive_nginx_handoff.subprocess.run", self.adb), self.assertRaisesRegex(RuntimeError, "changed"):
            with tablet_loopback(self.target, "41234"):
                self.existing[-1] = replacement
        self.assertEqual(self.existing, [self.previous, replacement])

    def test_refuse_secondary_user_before_opening_listener(self):
        self.user = b"11"
        with patch("drive_nginx_handoff.subprocess.run", self.adb), self.assertRaisesRegex(RuntimeError, "primary user"):
            with tablet_loopback(self.target, "41234"):
                self.fail("accepted wrong user")
        self.assertEqual(self.existing, [self.previous])

    def test_reject_ambiguous_selection_before_ssh(self):
        for device, transport, scope in [
            ("emulator-5582", 51, "firewall"), (None, True, "firewall"),
            (None, -1, "database"), (None, 51, "docker"), ("tablet", None, "firewall")
        ]:
            with self.assertRaises(ValueError):
                exercise(None, "/var/tmp/rk-nginx-clients.example", None, "adb", device,
                         tablet_transport=transport, **{scope: True})


if __name__ == "__main__":
    unittest.main()
