"""Exercise real host facts output, including nested installation state keys."""
import json
import subprocess
import sys
from pathlib import Path
import unittest

from installation_option_checks import BASH, function


class ProbeJsonChecks(unittest.TestCase):
    def run_facts(self, state):
        definitions = "\n".join(function(name) for name in (
            "state_field", "state_flag", "probe_json", "json_string_or_null",
            "json_escape", "json_number_or_null"))
        script = r'''set -euo pipefail
export PATH="/usr/bin:$PATH"
options_mode=
options_server_port=
read_state() { printf '%s' "$STATE"; }
existing_installation_state() { [[ -z $STATE ]] || printf /user/install-state.json; return 0; }
system_data_root() { printf /system; }
user_state_root() { printf /user; }
mode_install_root() { printf /tmp; }
is_supported_linux_system() { return 0; }
now_utc() { printf '2026-10-15T00:00:00Z'; }
'''
        import os
        python = "python3() { '" + Path(sys.executable).as_posix() + "' \"$@\"; }\n"
        result = subprocess.run([BASH, "-c", script + python + definitions + "\nprobe_json\n"],
                                env={**os.environ, "STATE": state}, capture_output=True, text=True)
        self.assertEqual(result.returncode, 0, result.stderr)
        return json.loads(result.stdout)

    def test_linux_unit_inventory(self):
        expected = [
            "relaxkonos-server.service", "relaxkonos-privileged-helper.service",
            "relaxkonos-proxy-expiry.service", "relaxkonos-docker-watch.service", "relaxkonos-guardian-watch.service", "relaxkonos-tunnel-watch.service",
            "relaxkonos-certificate-renewal.timer",
            "relaxkonos-certificate-renewal.service", "relaxkonos-postgresql-backup.timer",
            "relaxkonos-postgresql-backup.service", "relaxkonos-subscription-refresh.timer",
            "relaxkonos-subscription-refresh.service", "relaxkonos-guardian.service",
        ]
        script = """set -eu
mode_install_state() { printf /system/install-state.json; }
state_flag() { if [[ $2 == installed ]]; then printf %s "$installed"; else printf %s "$guardian"; fi; }
systemctl() {
    local unit=${!#}
    [[ $unit != "$missing" ]] || return 1
    if [[ $unit == "$foreign" ]]; then printf /other; else printf /etc/systemd/system/%s "$unit"; fi
}
""" + function("mode_service_names") + """
installed=true guardian=true missing= foreign=
mode_service_names linuxSystem; echo
guardian=false
mode_service_names linuxSystem; echo
missing=relaxkonos-subscription-refresh.service foreign=relaxkonos-certificate-renewal.timer
mode_service_names linuxSystem; echo
installed=false
mode_service_names linuxSystem; echo
installed=true
mode_service_names linuxUser; echo
"""
        actual = subprocess.check_output([BASH, "-c", script], text=True)
        self.assertEqual([json.loads(line) for line in actual.splitlines()], [
            expected, expected[:-1], [item for item in expected[:-1] if item not in ("relaxkonos-certificate-renewal.timer", "relaxkonos-subscription-refresh.service")], [], []])

    def test_installed_host_uses_top_level_fields(self):
        state = {"mode": "user", "installed": True, "version": "1.2.3",
                 "installationId": "rki-test", "manifest": {"mode": "user", "installed": False,
                 "version": "nested"}}
        for text in (json.dumps(state), json.dumps(state, indent=2)):
            probe = self.run_facts(text)
            self.assertEqual(probe["existingMode"], "linuxUser")
            self.assertTrue(probe["existingInstalled"])
            self.assertEqual(probe["existingVersion"], "1.2.3")
            self.assertEqual(len(probe), 18)

    def test_fresh_host_emits_valid_nulls(self):
        probe = self.run_facts("")
        self.assertIsNone(probe["existingMode"])
        self.assertFalse(probe["existingInstalled"])
        self.assertEqual(len(probe), 18)


if __name__ == "__main__":
    unittest.main()
