"""Check the handoff driver without accessing any Android device or server."""
from types import SimpleNamespace
import unittest
from unittest.mock import MagicMock, patch

from drive_nginx_handoff import exercise, tablet_loopback
from windows_firewall_guard import tablet_address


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

    def test_failed_desktop_does_not_allocate_tablet_mapping(self):
        ssh = MagicMock()
        sftp = ssh.open_sftp.return_value.__enter__.return_value
        sftp.open.return_value.__enter__.return_value.read.return_value = b"a" * 64
        relay = MagicMock()
        relay.return_value.__enter__.return_value.server_address = ("127.0.0.1", 41234)

        def run(command, **options):
            if command[0] == "desktop":
                return SimpleNamespace(returncode=1)
            self.assertEqual(command[3], "shell")
            return self.adb(command, **options)

        with patch("drive_nginx_handoff.socketserver.ThreadingTCPServer", relay), patch(
                "drive_nginx_handoff.subprocess.run", run):
            with self.assertRaisesRegex(RuntimeError, "Desktop SQL observation failed"):
                exercise(ssh, "/var/tmp/rk-nginx-clients.example", "desktop", "adb", None,
                         tablet_transport=51, database=True)

    def test_changed_tablet_refused_before_mapping(self):
        with patch("drive_nginx_handoff.subprocess.run", self.adb), self.assertRaisesRegex(RuntimeError, "changed"):
            with tablet_loopback(self.target, "41234", b"Original tablet"):
                self.fail("accepted changed tablet")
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

    def test_frpc_requires_dedicated_tablet_and_desktop_before_reading_login(self):
        ssh = MagicMock()
        for desktop, transport, other in [(None, 7, {}), ("desktop", None, {}),
                                          ("desktop", True, {}), ("desktop", 7, {"docker_alert": True}),
                                          ("desktop", 7, {"tunnels": True})]:
            with self.subTest(desktop=desktop, transport=transport, other=other), self.assertRaises(ValueError):
                exercise(ssh, "/var/tmp/rk-nginx-clients.example", desktop, "adb", None,
                         frpc_alert=True, tablet_transport=transport, **other)
        ssh.open_sftp.assert_not_called()

    def test_recovery_uses_mapped_port_and_isolated_package(self):
        ssh = MagicMock()
        sftp = ssh.open_sftp.return_value.__enter__.return_value
        sftp.open.return_value.__enter__.return_value.read.return_value = b"a" * 64 + b"\nYQ==\nYg==\nYw=="
        relay = MagicMock()
        relay.return_value.__enter__.return_value.server_address = ("127.0.0.1", 41234)
        commands = []

        def run(command, **options):
            if command[3:5] != ["shell", "-T"]:
                return self.adb(command, **options)
            self.assertEqual(command[:3], self.target)
            commands.append(command[5])
            result = b"OK (1 test)" if command[5].startswith("am instrument") else b"test export"
            return SimpleNamespace(stdout=result)

        with patch("drive_nginx_handoff.subprocess.run", run), patch(
                "drive_nginx_handoff.socketserver.ThreadingTCPServer", relay):
            exercise(ssh, "/var/tmp/rk-nginx-clients.example", None, "adb", None,
                     tablet_transport=51, subscription_recovery=True)
        self.assertEqual(len(commands), 4)
        self.assertIn("subscriptionRecoveryPort 9011 -e useTestLoopback true", commands[1])
        self.assertIn(".statelesscheck.tablet.test/", commands[1])
        for index in (0, 2, 3):
            self.assertTrue(commands[index].startswith("run-as app.relaxkonos.mobile.statelesscheck.tablet "))
        self.assertIn("rm -f files/subscription-recovery files/subscription-recovery-export", commands[-1])
        self.assertEqual(self.existing, [self.previous])

    def test_reject_ambiguous_selection_before_ssh(self):
        for device, transport, scope in [
            ("emulator-5582", 51, "firewall"), (None, True, "firewall"),
            (None, -1, "database"), (None, 51, "docker"), ("tablet", None, "firewall")
        ]:
            with self.assertRaises(ValueError):
                exercise(None, "/var/tmp/rk-nginx-clients.example", None, "adb", device,
                         tablet_transport=transport, **{scope: True})


class WindowsDirectTests(unittest.TestCase):
    def test_address_from_selected_primary_user_route(self):
        with patch("windows_firewall_guard.subprocess.check_output",
                   side_effect=[b"0", b"192.168.2.8 dev wlan0 src 192.168.2.9 uid 2000"]) as adb:
            self.assertEqual(tablet_address(53, "192.168.2.8", "192.168.2.3"), "192.168.2.9")
            adb.assert_called_with(["adb", "-t", "53", "shell", "ip", "-4", "route", "get", "192.168.2.8"],
                                   timeout=8)

    def test_reject_ambiguous_or_unexpected_address(self):
        for route in ["", "src 192.168.2.9 src 192.168.2.10", "src 192.168.2.9/24",
                      "src 192.168.2.3", "src 192.168.2.8", "src 192.168.2.0",
                      "src 192.168.2.255", "src 192.168.3.9"]:
            with self.subTest(route=route), patch("windows_firewall_guard.subprocess.check_output",
                                                 side_effect=[b"0", route.encode()]), self.assertRaises(ValueError):
                tablet_address(53, "192.168.2.8", "192.168.2.3")

    def test_reject_public_network_and_secondary_user(self):
        with patch("windows_firewall_guard.subprocess.check_output", side_effect=[b"0", b"src 203.0.113.9", b"11"]):
            for transport in [True, -1, 53, 53]:
                with self.assertRaises(ValueError):
                    tablet_address(transport, "203.0.113.8", "203.0.113.3")


if __name__ == "__main__":
    unittest.main()
