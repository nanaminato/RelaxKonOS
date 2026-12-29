"""Run the shipped user engine as an ordinary Linux account in temporary XDG roots."""
import json
import os
import sqlite3
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ENGINE = Path(__file__).resolve().parents[2] / "deployment/user/relaxkon"


@unittest.skipUnless(sys.platform == "linux" and os.geteuid() != 0, "ordinary Linux account required")
class UserRootChecks(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory(prefix="rk user ")
        self.addCleanup(tmp.cleanup)
        self.home = Path(tmp.name)
        self.env = dict(PATH="/usr/bin:/bin", HOME=tmp.name)
        for role in ("data", "config", "state", "cache"):
            path = self.home / role
            path.mkdir(mode=0o700)
            self.env["RELAXKONOS_USER_" + role.upper() + "_ROOT"] = str(path)
        data, config, state, cache = [str(self.home / role) for role in ("data", "config", "state", "cache")]
        documents = dict(schemaVersion=1, mode="user", installationId="rki-" + "a"*32, version="1")
        identity = self.home / "config/secrets"
        identity.mkdir(mode=0o700)
        for name in ("jwt.secret", "observability.instance-id", "observability-audit-hmac.key"):
            (identity / name).write_text(name)
            (identity / name).chmod(0o600)
        self.record = self.home / "state/install-state.json"
        self.record.write_text(json.dumps(dict(documents, installed=True, guardianEnabled=False,
            installRoot=data, dataRoot=data, configRoot=config, stateRoot=state, cacheRoot=cache)))
        self.manifest = self.home / "state/install-manifest.json"
        self.manifest.write_text(json.dumps(dict(documents, programRoot=data+"/server", configurationRoot=config,
            databaseRoot=state+"/server", secretsRoot=config+"/secrets", logsRoot=state+"/logs",
            cacheRoot=cache, stateRoot=state)))
        self.server = self.home / "data/server/versions/1/server/RelaxKonOS.Server"
        self.server.parent.mkdir(parents=True)
        (self.home / "data/server/current").symlink_to("versions/1")
        (self.home / "driver.py").write_text("""import json, pathlib, sys
action, revision, retention, guardian, data, state, components, approval = sys.argv[1:]
assert components == 'none'
home = pathlib.Path(state).parent
plan = 'uplan-' + 'a'*32
if action == 'resume-user-uninstall':
    prior = json.loads(input())
    assert prior['planId'] == plan and prior['planRevision'] == revision and not prior['succeeded']
    assert prior['failed'][0]['errorCode'] == 'uninstall.user_purge_drift'
    (home/'resumed').touch()
print('plan', json.dumps(dict(planId=plan, revision=revision, retention=retention, guardian=guardian, components=components, businessTargets=[] if approval=="none" else ["browser.bookmarks"])), flush=True)
completed = []
for step, stage, target in [('freeze','FreezeConflictingWrites',plan),('revision','ReverifyPlanRevision',revision),
                            ('independence','VerifyRetainedIndependence',plan),('programs','RemovePrograms','platform.binaries'),
                            ('data','CleanPlatformData','platform.data')]:
    if step == 'programs' and (home/'wrong').exists():
        print('data', flush=True)
        sys.exit(0)
    if step == 'revision' and (home/'drift').exists():
        path = pathlib.Path(state)/'install-manifest.json'
        copy = path.with_suffix('.copy')
        copy.write_bytes(path.read_bytes())
        copy.replace(path)
    print(step, flush=True)
    reply = input()
    if step in ('programs','data'):
        if reply != step+' ready':
            sys.exit(66)
        if step == 'programs' and (home/'deny').exists():
            print('programs denied', flush=True)
            assert input() == 'programs failed'
            failed = dict(stage=stage,targetId=target,status='Failed',errorCode='uninstall.user_purge_drift')
            skipped = dict(stage='CleanPlatformData',targetId='platform.data',status='NotExecuted')
            print('receipt', json.dumps(dict(planId=plan, planRevision=revision, succeeded=False,
                   recoveryMaterialPreserved=True,completed=completed,failed=[failed],notExecuted=[skipped])))
            sys.exit(66)
        if step == 'programs' and (home/'other-step').exists():
            print('data approved', flush=True)
            if input() == 'programs failed':
                (home/'refused').touch()
            sys.exit(66)
        print(step+' approved', flush=True)
        reply = input()
    if reply != step+' '+(revision if step == 'revision' else 'ok'):
        sys.exit(66)
    completed.append(dict(stage=stage,targetId=target,status='Completed'))
print('receipt', json.dumps(dict(planId=plan,planRevision=revision,succeeded=True,recoveryMaterialPreserved=False,completed=completed,failed=[],notExecuted=[])))
""")
        self.server.write_text("""#!/bin/bash
set -eu
if [[ $1 == coordinate-user-uninstall || $1 == resume-user-uninstall ]]; then
    exec python3 -I "$HOME/driver.py" "$@"
fi
test "$1" == check-data-purge
touch "$HOME/called"
if [[ -f "$HOME/reply" ]]; then
    cat "$HOME/reply"
    exit "$(cat "$HOME/status")"
fi
if [[ -f "$HOME/replace" ]]; then
    file="$HOME/state/install-manifest.json"
    cp -p -- "$file" "$file.new"
    mv -- "$file.new" "$file"
fi
echo purge-check-ok
""")
        self.server.chmod(0o700)

    def purge(self, expected, *args):
        result = subprocess.run(["bash", ENGINE, "uninstall", "--delete-data", "--confirm-delete-data", *args],
                                capture_output=True, env=self.env, timeout=10)
        self.assertEqual(result.returncode, expected, result.stderr)
        self.assertEqual(self.record.exists(), expected != 0)
        self.assertEqual(self.server.exists(), expected != 0)
        return result

    def test_retry_requires_the_same_private_receipt(self):
        blocked = self.home / "deny"
        blocked.touch()
        self.purge(66)
        blocked.unlink()
        record = self.home / "state/run/uninstall-retry.json"
        self.assertEqual(record.stat().st_mode & 0o777, 0o600)
        content = record.read_bytes()
        plan = json.loads(content)["planId"]
        args = ("--resume-plan", plan)
        self.purge(66, "--resume-plan", "uplan-" + "b"*32)
        record.chmod(0o640)
        self.purge(66, *args)
        record.chmod(0o600)
        copy = self.home / "copy"
        os.link(record, copy)
        self.purge(66, *args)
        record.unlink()
        record.symlink_to(copy)
        self.purge(66, *args)
        record.unlink()
        copy.rename(record)
        for invalid in (b'{"succeeded":false,' + content[1:], content.replace(b"purge_drift", b"programs_failed"),
                        content + b"x"*16384, content + b"\n"):
            record.write_bytes(invalid)
            self.purge(66, *args)
        self.assertFalse((self.home / "resumed").exists())
        record.write_bytes(content)
        self.purge(0, *args)
        self.assertTrue((self.home / "resumed").exists())
        self.assertFalse(record.exists())

    def test_strict_purge_diagnostics(self):
        approved = b"purge-check-ok\n"
        denial = b"purge-blocked retained=browser.bookmarks unresolved=platform.modules\n"
        for status, output in ((0, denial), (66, approved), (0, approved + b"extra\n"),
                               (66, denial + b"/unexpected/path\n"), (66, b"purge-blocked retained=/private\n"),
                               (66, b"purge-blocked unresolved=" + b"x" * 65 + b"\n"), (66, denial)):
            with self.subTest(status=status, output=output):
                (self.home / "reply").write_bytes(output)
                (self.home / "status").write_text(str(status))
                denied = self.purge(66)
                message = denial.rstrip() if (status, output) == (66, denial) else b"Purge check failed"
                self.assertEqual(denied.stderr, message + b". Data was preserved.\n")

    def test_changed_manifest_after_read(self):
        (self.home / "replace").touch()
        self.purge(66)
        self.assertTrue((self.home / "called").exists())

    def test_inactive_record_and_aliased_manifest(self):
        original = self.record.read_bytes()
        self.record.write_text(json.dumps(dict(json.loads(original), installed=False)))
        self.purge(66)
        self.record.write_bytes(original)
        os.link(self.manifest, self.home / "retained")
        self.purge(66)
        self.assertFalse((self.home / "called").exists())

    def test_aliases_and_nested_roots_rejected_before_lock(self):
        for alias in ("cache/../data", "state/nested", "config", "data"):
            self.env["RELAXKONOS_USER_CACHE_ROOT"] = str(self.home / alias)
            self.purge(64)
            self.assertFalse((self.home / "state/run").exists())

    def test_mihomo_data_and_unverified_parent(self):
        for path in ("state/proxy/state/mihomo-runtime.json", "cache/proxy/engines/mihomo",
                     "config/proxy/state/mihomo-runtime.json", "state/server/managed-mihomo"):
            retained = self.home / path
            retained.parent.mkdir(parents=True, exist_ok=True)
            retained.write_bytes(b"runtime")
            self.purge(66)
            self.assertEqual(retained.read_bytes(), b"runtime")
            retained.unlink()
        (self.home / "state/server/proxy").symlink_to("missing")
        self.purge(66)
        self.assertFalse((self.home / "called").exists())

    def test_post_stop_revision_change(self):
        (self.home / "drift").touch()
        self.purge(66)

    def test_coordinator_cannot_skip_program_removal(self):
        (self.home / "wrong").touch()
        self.purge(66)

    def test_data_approval_cannot_authorize_program_removal(self):
        (self.home / "other-step").touch()
        self.purge(66)
        self.assertTrue((self.home / "refused").exists())

    def test_interrupted_purge_needs_the_original_nonempty_wal(self):
        folder = self.home / "state/server"
        folder.mkdir(mode=0o700)
        main = folder / "relaxkonos.db"
        wal = folder / "relaxkonos.db-wal"
        source = self.home / "source"
        db = sqlite3.connect(source)
        try:
            self.assertEqual(db.execute("PRAGMA journal_mode=WAL").fetchone(), ("wal",))
            db.execute("CREATE TABLE probe(value)")
            db.execute("INSERT INTO probe VALUES (42)")
            db.commit()
            main.write_bytes(source.read_bytes())
            original = (self.home / "source-wal").read_bytes()
            self.assertGreater(len(original), 32)
            wal.write_bytes(original)
        finally:
            db.close()
        locked = self.home / "cache/locked"
        locked.mkdir()
        (locked / "item").touch()
        locked.chmod(0o500)
        try:
            failed = subprocess.run(["bash", ENGINE, "uninstall", "--delete-data", "--confirm-delete-data"],
                                    capture_output=True, env=self.env, timeout=10)
        finally:
            locked.chmod(0o700)
        self.assertEqual(failed.returncode, 66, failed.stderr)
        self.assertFalse(self.server.exists())
        saved = self.record.read_bytes()
        self.assertFalse(json.loads(saved)["installed"])
        self.assertEqual(wal.read_bytes(), original)

        def try_install(message):
            result = subprocess.run(["bash", ENGINE, "install", "--bundle", self.home / "missing"],
                                    capture_output=True, env=self.env, timeout=10)
            self.assertEqual(result.returncode, 64, result.stderr)
            self.assertIn(message, result.stderr)
            self.assertEqual(self.record.read_bytes(), saved)
            self.assertFalse(self.server.exists())

        wal.unlink()
        try_install(b"database files changed after interrupted purge")
        wal.write_bytes(original[:-1])
        try_install(b"database files changed after interrupted purge")
        wal.write_bytes(original)
        try_install(b"complete server bundle")
        db = sqlite3.connect(main)
        try:
            self.assertEqual(db.execute("SELECT value FROM probe").fetchall(), [(42,)])
        finally:
            db.close()

    def test_clean_private_installation(self):
        self.purge(0)
        self.assertTrue((self.home / "called").exists())


if __name__ == "__main__":
    unittest.main()
