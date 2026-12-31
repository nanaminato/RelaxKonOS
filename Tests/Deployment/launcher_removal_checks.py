"""Run generated Linux uninstall dispatch with a simulated engine and private state."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from installation_option_checks import function

SCRIPT = """set -euo pipefail
options_mode=$1; options_retention=$2; options_expected_installation_id=$3
sudo_requested=false; options_guardian_enabled=false; options_remove_components=
acquire_write_lock() { :; }
preflight_install() { [[ $(state_flag "$PWD/install-state.json" installed) == true ]]; }
mode_install_state() { echo "$PWD/install-state.json"; }
mode_install_root() { echo "$PWD"; }
mode_data_root() { echo "$PWD"; }
system_install_root() { echo "$PWD"; }
system_data_root() { echo "$PWD"; }
user_data_root() { echo "$PWD"; }
user_state_root() { echo "$PWD"; }
user_config_root() { echo "$PWD"; }
user_cache_root() { echo "$PWD"; }
system_uninstall_engine_path() { echo fixture; }
user_engine_path() { echo fixture; }
launcher_fail() { echo "$1"; exit 2; }
now_utc() { echo now; }
emit_event() { echo "$1"; }
result_json() { echo "result $4"; }
run_engine() {
  printf '%s\\n' "$@" > arguments
  if [[ -f next ]]; then mv next install-state.json; else rm -- install-state.json; fi
}
""" + "\n".join(function(name) for name in (
    "state_field", "state_flag", "read_state", "require_expected_installation_id", "uninstall_snapshot", "action_uninstall"
)) + '\naction_uninstall\nprintf "id=%s\\n%s\\n" "$installation_id" "$record_result"\n'


@unittest.skipUnless(sys.platform == "linux", "Requires Linux file ownership and nonblocking I/O")
class RemovalChecks(unittest.TestCase):
    def exercise(self, mode):
        with tempfile.TemporaryDirectory(prefix="rk removal ") as directory:
            path = Path(directory).resolve()
            state = path / "install-state.json"
            identifier = "rki-" + "a"*32
            other = "rki-" + "b"*32
            personal = mode == "linuxUser"
            digest = "purgeDatabaseSha256" if personal else "purgeDatabase"
            doc = dict(schemaVersion=1 if personal else 2, installed=True, mode="user" if personal else mode,
                       version="1.0", installationId=identifier, installRoot=str(path), dataRoot=str(path))
            if personal:
                doc["stateRoot"] = str(path)
            active = json.dumps(doc)
            doc.update(installed=False, retainedIdentitySha256="b"*64, **{digest: None})
            retained = json.dumps(doc)

            def run(policy, before, after, *, success=False, dispatched=True, expected=""):
                args = path / "arguments"
                args.unlink(missing_ok=True)
                new = path / "next"
                new.unlink(missing_ok=True)
                if after is not None:
                    new.write_text(after)
                    new.chmod(0o600)
                state.unlink(missing_ok=True)
                if before is None:
                    os.mkfifo(state, 0o600)
                else:
                    state.write_text(before)
                    state.chmod(0o600)
                result = subprocess.run(["bash", "-c", SCRIPT, "test", mode, policy, expected], cwd=path,
                                        capture_output=True, text=True, timeout=10)
                self.assertEqual(result.returncode, 0 if success else 2, (result.stdout, result.stderr))
                self.assertEqual(args.exists(), dispatched)
                if dispatched:
                    words = args.read_text().splitlines()
                    self.assertEqual(words[words.index("--expected-installation-id")+1], identifier)
                self.assertEqual("completed" in result.stdout.splitlines(), success)
                if success:
                    self.assertIn("id=" + (identifier if policy == "retain" else "") + "\n", result.stdout)
                    self.assertIn("result " + ("true" if policy == "retain" else "false"), result.stdout)
                else:
                    self.assertIn("installation_id_mismatch" if expected else "uninstall_incomplete", result.stdout)

            run("retain", active, retained, expected=other, dispatched=False)
            run("retain", None, retained, dispatched=False)
            run("retain", '{"insta\\u006cled":true,'+active[1:], retained, dispatched=False)
            for invalid in (None, "{", active, retained.replace(identifier,other),
                            json.dumps(dict(doc, version="2")), json.dumps(dict(doc, installed="false")),
                            json.dumps(dict(doc, **{digest: "a"*64}))):
                run("retain", active, invalid)
            run("retain", active, retained, success=True)
            run("delete", active, retained)
            run("delete", active, None, success=True)

    def test_user(self):
        self.exercise("linuxUser")

    def test_system(self):
        self.exercise("linuxSystem")


if __name__ == "__main__":
    unittest.main()
