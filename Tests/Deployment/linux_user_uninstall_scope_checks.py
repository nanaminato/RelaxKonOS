"""Run the shipped user engine as an ordinary Linux account in temporary XDG roots."""
import json
import os
import sqlite3
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from linux_purge_sqlite_probe import seed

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
targets = {"bkm-": "browser.bookmarks", "hst-": "browser.history"}
selected = [targets[code[:4]] for code in approval.split(",") if code != "none"]
print('plan', json.dumps(dict(planId=plan, revision=revision, retention=retention, guardian=guardian, components=components, businessTargets=selected)), flush=True)
explicit = [('bookmarks' if target == 'browser.bookmarks' else target, 'ProcessExplicitBusinessData', target)
            for target in selected]
completed = []
for step, stage, target in [('freeze','FreezeConflictingWrites',plan),('revision','ReverifyPlanRevision',revision),
                            ('independence','VerifyRetainedIndependence',plan),*explicit,('programs','RemovePrograms','platform.binaries'),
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
                   recoveryMaterialPreserved=not (home/'invert').exists(),completed=completed,failed=[failed],notExecuted=[skipped])))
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
print('receipt', json.dumps(dict(planId=plan,planRevision=revision,succeeded=True,recoveryMaterialPreserved=(home/'invert').exists(),completed=completed,failed=[],notExecuted=[])))
""")
        self.server.write_text("""#!/bin/bash
set -eu
if [[ $1 == coordinate-user-uninstall || $1 == resume-user-uninstall ]]; then
    exec python3 -I "$HOME/driver.py" "$@"
fi
if [[ $1 == check-business-uninstall ]]; then
    test "$#" == 5 && test "$5" == linuxUser || exit 64
    test "$3" == "$(cat "$HOME/expected")"
    echo business-check-ok
    exit 0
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

    def write_records(self, commands, *, fail_sync=None):
        env = self.env.copy()
        if fail_sync:
            wrapper = self.home / "python3"
            wrapper.write_text("""#!/bin/bash
if [[ $1 == -I && $2 == - && $3 == publish-* ]]; then
    exec /usr/bin/python3 -I -c '
import errno, os, stat, sys
flush = os.fsync
def inject(fd):
    kind = "directory" if stat.S_ISDIR(os.fstat(fd).st_mode) else "file"
    if kind == os.environ["FAIL_SYNC"]:
        open(os.environ["HOME"] + "/injected", "x").close()
        raise OSError(errno.EIO, "sync failed")
    flush(fd)
os.fsync = inject
exec(compile(sys.stdin.read(), "<user engine>", "exec"))
' "${@:3}"
fi
exec /usr/bin/python3 "$@"
""")
            wrapper.chmod(0o700)
            env.update(PATH=str(self.home) + ":" + env["PATH"], FAIL_SYNC=fail_sync)
        functions = ENGINE.read_text().partition("subcommand=${1:-}")[0]
        return subprocess.run(["bash", "-c", functions + "acquire_lifecycle_lock\n" + commands],
                              capture_output=True, env=env, timeout=10)

    def test_publish_records_ignores_existing_side_files(self):
        other = self.home / "unrelated"
        other.write_bytes(b"untouched")
        other.chmod(0o640)
        self.record.with_suffix(".json.new").symlink_to(other)
        os.link(other, self.manifest.with_suffix(".json.new"))
        result = self.write_records('write_install_state 2 1 true\nwrite_install_manifest 2\nwrite_install_state 2 "" false')
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(other.read_bytes(), b"untouched")
        self.assertEqual(other.stat().st_mode & 0o777, 0o640)
        for document in (self.record, self.manifest):
            saved = json.loads(document.read_bytes())
            self.assertEqual(saved["installationId"], "rki-" + "a"*32)
            self.assertEqual(saved["version"], "2")
            self.assertEqual(document.stat().st_mode & 0o777, 0o600)
            self.assertEqual(document.stat().st_nlink, 1)
        self.assertFalse(json.loads(self.record.read_bytes())["installed"])

    def test_sync_failure_during_record_publication(self):
        for document, command in ((self.record, 'write_install_state 2 "" false'),
                                  (self.manifest, 'write_install_manifest 2')):
            for kind in ("file", "directory"):
                with self.subTest(document=document.name, kind=kind):
                    before = document.read_bytes()
                    result = self.write_records(command, fail_sync=kind)
                    self.assertNotEqual(result.returncode, 0)
                    (self.home / "injected").unlink()
                    self.assertFalse(list(document.parent.glob("." + document.name + ".*")))
                    if kind == "file":
                        self.assertEqual(document.read_bytes(), before)
                    else:
                        self.assertEqual(json.loads(document.read_bytes())["version"], "2")

    def test_read_process_start_with_no_tools_or_simple_name_assumptions(self):
        # The kernel can include ')' and whitespace in comm. Exercise the exact shipped
        # function with an empty PATH and compare it with an independent proc read.
        name = "wait )\n ) test"
        source = ENGINE.read_text()
        parser = source[source.index("process_start_time() {"):source.index("record_process() {")]
        # A renamed system utility may exit before the observation. Set comm
        # explicitly, then hold the process on a pipe until the read finishes.
        worker = """
import ctypes, os, sys
assert ctypes.CDLL(None).prctl(15, os.fsencode(sys.argv[1]), 0, 0, 0) == 0  # PR_SET_NAME
print("ready", flush=True)
sys.stdin.buffer.read(1)
"""
        with subprocess.Popen([sys.executable, "-I", "-c", worker, name],
                              stdin=subprocess.PIPE, stdout=subprocess.PIPE) as process:
            try:
                self.assertEqual(process.stdout.readline(), b"ready\n")
                info = Path(f"/proc/{process.pid}/stat").read_bytes()
                self.assertIn(name.encode(), info)
                expected = info.rsplit(b') ', 1)[1].split()[19]
                result = subprocess.run(['/bin/bash', '-eu', '-c', parser + 'process_start_time "$1"',
                                         'check', str(process.pid)], env={'PATH': str(self.home / 'empty')},
                                        capture_output=True, timeout=5)
                self.assertEqual((result.returncode, result.stdout.strip()), (0, expected))
            finally:
                process.terminate()

    def test_status_refuses_unverified_start_time(self):
        directory = self.home / 'state/run'
        directory.mkdir(mode=0o700)
        (directory / 'server.pid').write_text(str(os.getpid()))
        for value in ('', 'not-a-number', '0'):
            (directory / 'server.starttime').write_text(value)
            result = subprocess.run(['bash', ENGINE, 'status'], capture_output=True, env=self.env, timeout=5)
            self.assertEqual(result.returncode, 64)
            self.assertIn(b'Server identity is uncertain', result.stderr)
            self.assertNotIn(b'is stopped', result.stdout)

    def test_invalid_preservation_refuses_retry(self):
        (self.home / "deny").touch()
        (self.home / "invert").touch()
        result = self.purge(66)
        self.assertNotIn(b"uninstall-execution ", result.stdout)
        self.assertFalse((self.home / "state/run/uninstall-retry.json").exists())

    def test_invalid_preservation_after_approval(self):
        (self.home / "invert").touch()
        result = subprocess.run(["bash", ENGINE, "uninstall", "--delete-data", "--confirm-delete-data"],
                                capture_output=True, env=self.env, timeout=10)
        self.assertFalse(self.record.exists())
        self.assertEqual(result.returncode, 66, result.stderr)
        self.assertNotIn(b"uninstall-execution ", result.stdout)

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

        wal.unlink()
        self.check_reinstall()
        wal.write_bytes(original[:-1])
        self.check_reinstall()
        wal.write_bytes(original)
        self.check_reinstall(restored=True)
        self.assertEqual(self.record.read_bytes(), saved)
        db = sqlite3.connect(main)
        try:
            self.assertEqual(db.execute("SELECT value FROM probe").fetchall(), [(42,)])
        finally:
            db.close()

    def test_snapshot_writer_exit_does_not_publish_a_partial_copy(self):
        root = self.home / "state/server"
        root.mkdir(mode=0o700)
        main = root / "relaxkonos.db"
        main.write_bytes(b"original")
        wrapper = self.home / "python3"
        wrapper.write_text("""#!/bin/bash
if [[ $1 == -I && $2 == - && $3 == purge ]]; then
    exec /usr/bin/python3 -I -c '
import os, sys
original = os.fdopen
def watch(fd, mode="r", *args, **kwargs):
    stream = original(fd, mode, *args, **kwargs)
    if mode == "wb":
        write = stream.write
        def partial(data):
            count = write(data)
            if data.startswith(b"RKSQL2"):
                stream.flush()
                with open(os.environ["HOME"] + "/writer-exited", "x"):
                    pass
                os._exit(92)
            return count
        stream.write = partial
    return stream
os.fdopen = watch
sys.argv[0] = "-"
exec(compile(sys.stdin.read(), "<purge>", "exec"), {})
' "${@:3}"
fi
exec /usr/bin/python3 "$@"
""")
        wrapper.chmod(0o755)
        env = dict(self.env, PATH=str(self.home) + ":" + self.env["PATH"])
        result = subprocess.run(["bash", ENGINE, "uninstall", "--delete-data", "--confirm-delete-data"],
                                capture_output=True, env=env, timeout=20)
        self.assertTrue((self.home / "writer-exited").exists())
        self.assertEqual(result.returncode, 66, result.stderr)
        self.assertEqual(main.read_bytes(), b"original")
        self.assertFalse((self.home / "state/.purge-sqlite").exists())
        self.check_reinstall(restored=True)

    def interrupt_snapshot(self, hook):
        server = self.home / "state/server"
        server.mkdir(mode=0o700)
        main = server / "relaxkonos.db"
        main.write_bytes(b"original")
        (server / "event-alerts.db").write_bytes(b"events")
        wrapper = self.home / "python3"
        wrapper.write_text("""#!/bin/bash
if [[ $1 == -I && $2 == - && $3 == purge ]]; then
    exec /usr/bin/python3 -I -c '
import os, sys
publish = os.link
def inject(src, dst, **kwargs):
    publish(src, dst, **kwargs)
    if dst == ".purge-sqlite":
        state = os.environ["HOME"] + "/state"
%s
os.link = inject
sys.argv[0] = "-"
exec(compile(sys.stdin.read(), "<purge>", "exec"), {})
' "${@:3}"
fi
exec /usr/bin/python3 "$@"
""" % hook)
        wrapper.chmod(0o755)
        env = dict(self.env, PATH=str(self.home) + ":" + self.env["PATH"])
        result = subprocess.run(["bash", ENGINE, "uninstall", "--delete-data", "--confirm-delete-data"],
                                capture_output=True, env=env, timeout=20)
        self.assertEqual(result.returncode, 66, result.stderr)
        self.assertIn(b"Data removal stopped", result.stderr)
        self.assertNotIn(b"uninstall-execution ", result.stdout)
        self.assertEqual(main.read_bytes(), b"original")
        self.assertEqual((server / "event-alerts.db").read_bytes(), b"events")
        return server, self.record.with_name(".purge-sqlite")

    def test_restore_refuses_reader_before_replacing_missing_member(self):
        root = self.home / "state/server"
        seed(root)
        snapshot = self.interrupt_server_removal()
        original = snapshot.read_bytes(), self.record.read_bytes()
        missing = root / "relaxkonos.db"
        missing.unlink()
        reader = sqlite3.connect((root/"event-alerts.db").as_uri() + "?mode=ro", uri=True)
        try:
            reader.execute("BEGIN")
            self.assertEqual(reader.execute("SELECT * FROM witness").fetchall(), [])
            self.check_reinstall()
            self.assertFalse(missing.exists())
            self.assertEqual((snapshot.read_bytes(), self.record.read_bytes()), original)
        finally:
            reader.close()
        self.check_reinstall(restored=True)
        self.assertTrue(missing.exists())
        self.assertFalse(snapshot.exists())

    def test_restore_locks_existing_and_new_databases_until_discard(self):
        root = self.home / "state/server"
        seed(root)
        snapshot = self.interrupt_server_removal()
        (root / "relaxkonos.db").unlink()
        (root / "security-audit.db").unlink()
        (self.home / "writer.py").write_bytes(Path(__file__).with_name("linux_purge_sqlite_probe.py").read_bytes())
        wrapper = self.home / "python3"
        wrapper.write_text("""#!/bin/bash
if [[ $1 == -I && $2 == - && $3 == reinstall ]]; then
    exec /usr/bin/python3 -I -c '
import os, subprocess, sys
unlink = os.unlink
def intercept(path, **kwargs):
    home = os.environ["HOME"]
    if path == home + "/state/.purge-sqlite":
        subprocess.run([sys.executable, "-I", home + "/writer.py", home + "/state/server", home + "/blocked"],
                       check=True, timeout=10)
    unlink(path, **kwargs)
os.unlink = intercept
sys.argv[0] = "-"
exec(compile(sys.stdin.read(), "<reinstall>", "exec"), {})
' "${@:3}"
fi
exec /usr/bin/python3 "$@"
""")
        wrapper.chmod(0o755)
        self.check_reinstall(restored=True, env=dict(self.env, PATH=str(self.home) + ":" + self.env["PATH"]))
        self.assertTrue((self.home / "blocked").exists())
        self.assertFalse(snapshot.exists())

    def test_active_sqlite_writer_refuses_purge(self):
        folder = self.home / "state/server"
        seed(folder)
        db = sqlite3.connect(folder / "security-audit.db")
        try:
            db.execute("INSERT INTO witness VALUES(17)")
            result = subprocess.run(["bash", ENGINE, "uninstall", "--delete-data", "--confirm-delete-data"],
                                    capture_output=True, env=self.env, timeout=20)
            self.assertEqual(result.returncode, 66, result.stderr)
            self.assertTrue((folder / "relaxkonos.db").exists())
            self.assertFalse(self.record.with_name(".purge-sqlite").exists())
            saved = json.loads(self.record.read_bytes())
            self.assertFalse(saved["installed"])
            self.assertIsNone(saved["purgeDatabaseSha256"])
            db.commit()
        finally:
            db.close()
        with sqlite3.connect(folder / "security-audit.db") as check:
            self.assertEqual(check.execute("SELECT * FROM witness").fetchall(), [(17,)])
        self.check_reinstall(restored=True)

    def test_late_sqlite_writer_blocked_until_removal(self):
        seed(self.home / "state/server")
        writer = self.home / "writer.py"
        writer.write_bytes(Path(__file__).with_name("linux_purge_sqlite_probe.py").read_bytes())
        wrapper = self.home / "python3"
        wrapper.write_text("""#!/bin/bash
if [[ $1 == -I && $2 == - && $3 == purge ]]; then
    exec /usr/bin/python3 -I -c '
import os, shutil, subprocess, sys
original = shutil.rmtree
def intercept(path):
    home = os.environ["HOME"]
    if path == home + "/state/server":
        subprocess.run([sys.executable, "-I", home + "/writer.py", path, home + "/blocked"], timeout=10)
        raise OSError()
    original(path)
intercept.avoids_symlink_attacks = original.avoids_symlink_attacks
shutil.rmtree = intercept
sys.argv[0] = "-"
exec(compile(sys.stdin.read(), "<purge>", "exec"), {})
' "${@:3}"
fi
exec /usr/bin/python3 "$@"
""")
        wrapper.chmod(0o755)
        env = dict(self.env, PATH=str(self.home) + ":" + self.env["PATH"])
        result = subprocess.run(["bash", ENGINE, "uninstall", "--delete-data", "--confirm-delete-data"],
                                capture_output=True, env=env, timeout=20)
        self.assertEqual(result.returncode, 66, result.stderr)
        self.assertTrue((self.home / "blocked").exists(), "SQLite writers were not excluded at rmtree")
        self.assertTrue(self.record.with_name(".purge-sqlite").exists())
        self.check_reinstall(restored=True)

    def test_purge_registration_same_bytes_new_record_refused(self):
        _, snapshot = self.interrupt_snapshot("""
        record = state + "/install-state.json"
        with open(record, "rb") as original, open(record + ".new", "xb") as copy:
            copy.write(original.read())
        os.chmod(record + ".new", 0o600)
        os.replace(record + ".new", record)
""")
        self.assertIn(b"events", snapshot.read_bytes())
        self.check_reinstall(restored=True)

    def test_purge_registration_identity_changed_after_publication(self):
        secret = self.home / "config/secrets/jwt.secret"
        original = secret.read_bytes()
        _, snapshot = self.interrupt_snapshot("""
        with open(os.environ["HOME"] + "/config/secrets/jwt.secret", "ab") as out:
            out.write(b"changed")
""")
        self.assertEqual(secret.read_bytes(), original + b"changed")
        self.assertIn(b"events", snapshot.read_bytes())
        self.check_reinstall(identity_error=True)
        secret.write_bytes(original)
        self.check_reinstall(restored=True)

    def test_purge_registration_changed_after_publication(self):
        server, snapshot = self.interrupt_snapshot("""
        with open(state + "/install-state.json", "wb") as out:
            out.write(b"{}")
""")
        self.assertEqual(self.record.read_bytes(), b"{}")
        self.check_reinstall(identity_error=True)
        self.assertTrue((server / "relaxkonos.db").is_file())
        self.assertIn(b"events", snapshot.read_bytes())

    def test_late_journal_after_snapshot_registration_preserves_both_sets(self):
        server, snapshot = self.interrupt_snapshot("""
        with open(state + "/server/event-alerts.db-journal", "xb") as stream:
            stream.write(b"late journal")
""")
        self.check_reinstall()
        main = server / "relaxkonos.db"
        journal = server / "event-alerts.db-journal"
        self.assertEqual(journal.read_bytes(), b"late journal")
        saved = json.loads(self.record.read_bytes())
        self.assertFalse(saved["installed"])
        self.assertIsNotNone(saved["purgeDatabaseSha256"])
        self.assertIn(b"events", snapshot.read_bytes())
        journal.unlink()
        self.check_reinstall(restored=True)
        self.assertFalse(snapshot.exists())
        self.assertEqual(main.read_bytes(), b"original")

    def fail_purge_sync(self, folder, occurrence, *, database_removed=True):
        import shutil
        if not shutil.which("strace"):
            self.skipTest("requires strace syscall injection")
        server = self.home / "state/server"
        server.mkdir(mode=0o700)
        (server / "relaxkonos.db").write_bytes(b"original")
        # Limit injection to the purge action and the selected directory.
        wrapper = self.home / "python3"
        wrapper.write_text("""#!/bin/bash
if [[ $1 == -I && $2 == - && $3 == purge ]]; then
    exec /usr/bin/strace -qq -y -o "$HOME/trace" -P "$HOME%s" -e trace=fsync -e inject=fsync:error=EIO:when=%d /usr/bin/python3 "$@"
fi
exec /usr/bin/python3 "$@"
""" % (folder, occurrence))
        wrapper.chmod(0o755)
        env = dict(self.env, PATH=str(self.home) + ":" + self.env["PATH"])
        result = subprocess.run(["bash", ENGINE, "uninstall", "--delete-data", "--confirm-delete-data"],
                                capture_output=True, env=env, timeout=20)
        self.assertEqual(result.returncode, 66, result.stderr)
        self.assertIn("EIO", (self.home / "trace").read_text())
        self.assertIn(b"Data removal stopped", result.stderr)
        self.assertNotIn(b"uninstall-execution ", result.stdout)
        self.assertEqual(server.exists(), not database_removed)

    def test_sync_purge_record_stops_before_snapshot_or_database_removal(self):
        self.fail_purge_sync("/state", 1, database_removed=False)
        self.assertFalse((self.home / "state/.purge-sqlite").exists())
        saved = json.loads(self.record.read_bytes())
        self.assertFalse(saved["installed"])
        self.assertIsNotNone(saved["purgeDatabaseSha256"])
        main = self.home / "state/server/relaxkonos.db"
        inode = main.stat().st_ino
        self.check_reinstall(restored=True)
        self.assertEqual(main.stat().st_ino, inode)
        self.assertEqual(main.read_bytes(), b"original")

    def test_sync_snapshot_publication_keeps_both_complete_copies(self):
        self.fail_purge_sync("/state", 2, database_removed=False)
        snapshot = self.home / "state/.purge-sqlite"
        self.assertEqual(snapshot.stat().st_mode & 0o777, 0o600)
        self.assertEqual(snapshot.stat().st_nlink, 1)
        main = self.home / "state/server/relaxkonos.db"
        inode = main.stat().st_ino
        self.check_reinstall(restored=True)
        self.assertFalse(snapshot.exists())
        self.assertEqual(main.stat().st_ino, inode)
        self.assertEqual(main.read_bytes(), b"original")

    def test_sync_database_unlink_restores_from_snapshot(self):
        self.fail_purge_sync("/state", 3)
        self.assertTrue((self.home / "state/.purge-sqlite").exists())
        self.check_reinstall(restored=True)
        self.assertEqual((self.home / "state/server/relaxkonos.db").read_bytes(), b"original")

    def test_sync_recovery_parent_before_copy_and_on_retry(self):
        self.fail_purge_sync("/state", 3)
        snapshot = self.home / "state/.purge-sqlite"
        original = snapshot.read_bytes(), self.record.read_bytes()
        wrapper = self.home / "python3"
        wrapper.write_text("""#!/bin/bash
if [[ $1 == -I && $2 == - && $3 == reinstall ]]; then
    exec /usr/bin/strace -qq -y -o "$HOME/trace" -P "$HOME/state" -e trace=fsync -e inject=fsync:error=EIO:when=1 /usr/bin/python3 "$@"
fi
exec /usr/bin/python3 "$@"
""")
        for _ in range(2):
            (self.home / "trace").unlink()
            self.check_reinstall(env=dict(self.env, PATH=str(self.home) + ":" + self.env["PATH"]))
            self.assertIn("EIO", (self.home / "trace").read_text())
            self.assertEqual((snapshot.read_bytes(), self.record.read_bytes()), original)
            self.assertEqual(list((self.home / "state/server").iterdir()), [])
        self.check_reinstall(restored=True)
        self.assertFalse(snapshot.exists())
        self.assertEqual((self.home / "state/server/relaxkonos.db").read_bytes(), b"original")

    def test_sync_snapshot_unlink_keeps_identity(self):
        self.fail_purge_sync("/state", 4)
        self.assertFalse((self.home / "state/.purge-sqlite").exists())
        self.assertTrue((self.home / "config/secrets").is_dir())
        self.assertTrue(self.record.exists())

    def test_sync_identity_unlink_keeps_manifest_and_record(self):
        self.fail_purge_sync("/config", 1)
        self.assertFalse((self.home / "config/secrets").exists())
        self.assertTrue(self.manifest.exists() and self.record.exists())

    def test_sync_config_removal_keeps_manifest_and_record(self):
        self.fail_purge_sync("", 1)
        self.assertFalse((self.home / "config").exists())
        self.assertTrue(self.manifest.exists() and self.record.exists())

    def test_sync_manifest_unlink_keeps_record(self):
        self.fail_purge_sync("/state", 5)
        self.assertFalse(self.manifest.exists())
        self.assertTrue(self.record.exists())

    def test_sync_record_unlink_stops_before_lock_release(self):
        self.fail_purge_sync("/state", 6)
        self.assertFalse(self.record.exists())
        self.assertTrue((self.home / "state/run/launcher.lock").exists())

    def test_sync_state_removal_cannot_report_success(self):
        self.fail_purge_sync("", 2)
        self.assertFalse((self.home / "state").exists())

    def interrupt_server_removal(self):
        root = self.home / "state/server"
        root.chmod(0o500)
        try:
            result = subprocess.run(["bash", ENGINE, "uninstall", "--delete-data", "--confirm-delete-data"],
                                    capture_output=True, env=self.env, timeout=10)
        finally:
            root.chmod(0o700)
        self.assertEqual(result.returncode, 66, result.stderr)
        self.assertFalse(self.server.exists())
        self.assertFalse(json.loads(self.record.read_bytes())["installed"])
        snapshot = self.home / "state/.purge-sqlite"
        self.assertEqual(snapshot.stat().st_mode & 0o777, 0o600)
        self.assertEqual(snapshot.stat().st_nlink, 1)
        return snapshot

    def test_reinstall_rejects_orphan_data_before_staging(self):
        self.server.unlink()
        (self.home / "data/server/current").unlink()
        self.record.unlink()
        self.manifest.unlink()
        for secret in (self.home / "config/secrets").iterdir():
            secret.unlink()
        root = self.home / "state/server"
        root.mkdir(mode=0o700)
        for name in ("security-audit.db", "event-alerts.db-wal", "relaxkonos.db-journal", "application-state"):
            with self.subTest(name=name):
                item = root / name
                item.write_bytes(b"retained")
                self.check_reinstall(identity_error=True)
                self.assertEqual(item.read_bytes(), b"retained")
                self.assertFalse(self.record.exists() or self.manifest.exists())
                item.unlink()
        self.check_reinstall(restored=True)

    def test_reinstall_rejects_ambiguous_or_misdirected_records(self):
        self.server.unlink()
        (self.home / "data/server/current").unlink()
        self.assertEqual(self.write_records('write_install_state 1 "" false').returncode, 0)
        for path, key, replacement in (
                (self.record, "configRoot", "/different"), (self.record, "schemaVersion", True),
                (self.record, "installed", True), (self.manifest, "databaseRoot", "/different"),
                (self.manifest, "programRoot", "/different"), (self.manifest, "version", "2"),
                (self.manifest, "stateRoot", None), (self.record, "installationId", None)):
            with self.subTest(document=path.name, key=key):
                original = path.read_bytes()
                if replacement is None:
                    changed = b'{"' + key.encode() + b'":"duplicate",' + original[1:]
                else:
                    changed = json.dumps(dict(json.loads(original), **{key: replacement})).encode()
                path.write_bytes(changed)
                try:
                    self.check_reinstall(identity_error=True)
                    self.assertEqual(path.read_bytes(), changed)
                finally:
                    path.write_bytes(original)
        self.check_reinstall(restored=True)

    def test_reinstall_checks_manifest_before_restoring_missing_member(self):
        root = self.home / "state/server"
        root.mkdir(mode=0o700)
        main = root / "relaxkonos.db"
        main.write_bytes(b"original")
        snapshot = self.interrupt_server_removal()
        main.unlink()
        original = self.manifest.read_bytes()
        self.manifest.write_text(json.dumps(dict(json.loads(original), secretsRoot="/unrelated")))
        self.check_reinstall(identity_error=True)
        self.assertTrue(snapshot.exists())
        self.assertFalse(main.exists())
        self.manifest.write_bytes(original)
        self.check_reinstall(restored=True)
        self.assertEqual(main.read_bytes(), b"original")

    def check_reinstall(self, restored=False, env=None, *, identity_error=False):
        # The test bundle cannot run. A version collision stops staging after
        # the identity checks. Published-package tests also exercise startup.
        bundle = self.home / "fixture-bundle"
        for name in ("payload/linux/server/RelaxKonOS.Server", "payload/linux/guardian/RelaxKonOS.Guardian.Agent",
                     "deployment/user/relaxkon"):
            path = bundle / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.touch()
            path.chmod(0o700)
        (bundle / "manifest.json").write_text(json.dumps(dict(schemaVersion=1, version="1", packageKind="server", files=[])))
        self.server.parent.parent.mkdir(parents=True, exist_ok=True)
        result = subprocess.run(["bash", ENGINE, "install", "--bundle", bundle, "--skip-file-checks"],
                                capture_output=True, env=env or self.env, timeout=10)
        self.assertEqual(result.returncode, 64, result.stderr)
        expected = b"version already installed" if restored else b"database files changed"
        self.assertIn(b"missing or changed retained installation identity" if identity_error else expected, result.stderr)
        self.assertFalse(self.server.exists())

    def test_recover_stopped_database_and_uncheckpointed_wal(self):
        root = self.home / "state/server"
        root.mkdir(mode=0o700)
        main, wal = root/"relaxkonos.db", root/"relaxkonos.db-wal"
        source = self.home / "source"
        db = sqlite3.connect(source)
        try:
            self.assertEqual(db.execute("PRAGMA journal_mode=WAL").fetchone(), ("wal",))
            db.execute("CREATE TABLE t(v)")
            db.execute("INSERT INTO t VALUES (42)")
            db.commit()
            main.write_bytes(source.read_bytes())
            wal.write_bytes((self.home/"source-wal").read_bytes())
        finally:
            db.close()
        before = main.read_bytes(), wal.read_bytes()
        snapshot = self.interrupt_server_removal()
        main.unlink()
        wal.write_bytes(before[1][:-1])
        self.check_reinstall()
        self.assertFalse(main.exists())
        self.assertEqual(wal.read_bytes(), before[1][:-1])
        wal.unlink()
        root.rmdir()
        invalid = subprocess.run(["bash", ENGINE, "install", "--bundle", self.home / "missing"],
                                 capture_output=True, env=self.env, timeout=10)
        self.assertEqual(invalid.returncode, 64)
        self.assertIn(b"complete server bundle", invalid.stderr)
        self.assertFalse(root.exists())
        self.assertTrue(snapshot.exists())
        self.check_reinstall(restored=True)
        self.assertFalse(snapshot.exists())
        self.assertEqual((main.read_bytes(), wal.read_bytes()), before)
        self.assertEqual(root.stat().st_mode & 0o777, 0o700)
        for path in (main, wal):
            self.assertEqual(path.stat().st_mode & 0o777, 0o600)
            self.assertEqual(path.stat().st_nlink, 1)
        db = sqlite3.connect(main)
        try:
            self.assertEqual(db.execute("SELECT v FROM t").fetchall(), [(42,)])
        finally:
            db.close()

    def test_all_stopped_databases_verified_before_any_recovery(self):
        root = self.home / "state/server"
        root.mkdir(mode=0o700)
        members = ["relaxkonos.db", "security-audit.db", "security-audit.db-journal",
                   "event-alerts.db", "event-alerts.db-wal"]
        for name in members:
            (root/name).write_bytes(name.encode())
        snapshot = self.interrupt_server_removal()
        for name in members:
            (root/name).unlink()
        for name in ("event-alerts.db-wal", "security-audit.db-journal", "event-alerts.db"):
            (root/name).write_bytes(b"unrelated")
            self.check_reinstall()
            self.assertEqual(list(root.iterdir()), [root/name])
            self.assertEqual((root/name).read_bytes(), b"unrelated")
            (root/name).unlink()
        self.check_reinstall(restored=True)
        self.assertFalse(snapshot.exists())
        for name in members:
            path = root/name
            self.assertEqual(path.read_bytes(), name.encode())
            self.assertEqual(path.stat().st_mode & 0o777, 0o600)

    def test_recovery_rejects_malformed_stream_and_aliases(self):
        root = self.home / "state/server"
        root.mkdir(mode=0o700)
        main, journal = root/"relaxkonos.db", root/"relaxkonos.db-journal"
        main.write_bytes(b"main")
        journal.write_bytes(b"rollback journal")
        snapshot = self.interrupt_server_removal()
        original = snapshot.read_bytes()
        journal.unlink()
        for bad in (original[:-1], original + b"x", original.replace(b"main", b"MAIN"),
                    original.replace(b"rki-a", b"rki-b"), original.replace(b"journal", b"JOURNAL")):
            self.assertNotEqual(bad, original)
            snapshot.write_bytes(bad)
            self.check_reinstall()
            self.assertFalse(journal.exists())
        snapshot.write_bytes(original)
        snapshot.chmod(0o640)
        self.check_reinstall()
        snapshot.chmod(0o600)
        copy = self.home / "other"
        os.link(snapshot, copy)
        self.check_reinstall()
        snapshot.unlink()
        snapshot.symlink_to(copy)
        self.check_reinstall()
        snapshot.unlink()
        copy.rename(snapshot)
        journal.symlink_to(self.home / "outside")
        self.check_reinstall()
        self.assertFalse((self.home / "outside").exists())
        journal.unlink()
        moved = self.home / "redirect"
        root.rename(moved)
        root.symlink_to(moved)
        self.check_reinstall()
        self.assertFalse(journal.exists())
        root.unlink()
        moved.rename(root)
        inode = main.stat().st_ino
        self.check_reinstall(restored=True)
        self.assertEqual(main.stat().st_ino, inode)
        self.assertEqual(journal.read_bytes(), b"rollback journal")
        self.assertFalse(snapshot.exists())

    def test_preexisting_recovery_blocks_removal_before_stop(self):
        snapshot = self.home / "state/.purge-sqlite"
        snapshot.write_bytes(b"unrelated")
        self.purge(66)
        self.assertEqual(snapshot.read_bytes(), b"unrelated")
        self.assertFalse((self.home / "called").exists())

    def test_separate_history_approval(self):
        history = "hst-" + "c"*64
        (self.home / "expected").write_text(history)
        result = self.purge(0, "--history-authorization", history)
        self.assertIn(b"browser.history", result.stdout)
        self.assertNotIn(history.encode(), result.stdout + result.stderr)

    def test_browser_approval_order(self):
        bookmarks, history = "bkm-" + "b"*64, "hst-" + "c"*64
        (self.home / "expected").write_text(bookmarks + "," + history)
        result = self.purge(0, "--history-authorization", history, "--bookmark-authorization", bookmarks)
        self.assertLess(result.stdout.index(b"browser.bookmarks"), result.stdout.index(b"browser.history"))
        for code in (bookmarks, history):
            self.assertNotIn(code.encode(), result.stdout + result.stderr)

    def test_lifecycle_lock_never_truncates_or_changes_another_file(self):
        folder = self.home / "state/run"
        folder.mkdir(mode=0o700)
        lock = folder / "launcher.lock"
        protected = self.home / "private"
        for kind in ("symlink", "hardlink", "dangling", "occupied", "fifo"):
            with self.subTest(kind=kind):
                lock.unlink(missing_ok=True)
                protected.write_bytes(b"preserve")
                protected.chmod(0o640)
                if kind == "hardlink":
                    os.link(protected, lock)
                elif kind == "symlink":
                    lock.symlink_to(protected)
                elif kind == "dangling":
                    lock.symlink_to(self.home / "missing")
                elif kind == "occupied":
                    lock.write_bytes(b"not a lock")
                else:
                    os.mkfifo(lock)
                result = subprocess.run(["bash", ENGINE, "stop"], env=self.env, capture_output=True, timeout=4)
                self.assertEqual(result.returncode, 64, result.stderr)
                self.assertIn(b"unsafe lifecycle lock", result.stderr)
                self.assertEqual(protected.read_bytes(), b"preserve")
                self.assertEqual(protected.stat().st_mode & 0o777, 0o640)
                self.assertFalse((self.home / "missing").exists())
                if kind == "occupied":
                    self.assertEqual(lock.read_bytes(), b"not a lock")

    def test_competing_lifecycle_operation_preserves_existing_lock(self):
        import fcntl
        folder = self.home / "state/run"
        folder.mkdir(mode=0o700)
        lock = folder / "launcher.lock"
        lock.touch(mode=0o600)
        with lock.open("rb") as holder:
            fcntl.flock(holder, fcntl.LOCK_EX)
            before = lock.stat()
            result = subprocess.run(["bash", ENGINE, "stop"], env=self.env, capture_output=True, timeout=4)
            self.assertEqual(result.returncode, 64, result.stderr)
            self.assertIn(b"another RelaxKonOS lifecycle operation", result.stderr)
            self.assertEqual(lock.stat().st_ctime_ns, before.st_ctime_ns)
        self.purge(0)

    def test_active_lifecycle_rejects_inconsistent_installation_before_writes(self):
        original = self.record.read_bytes()
        saved = json.loads(original)
        manifest = self.manifest.read_bytes()
        config = self.home / "config/appsettings.user.json"
        linked = self.home / "data/server/current"
        other = self.home / "data/server/versions/2"
        other.mkdir()
        for label, changes in (("retained", dict(installed=False)), ("root", dict(configRoot="/other")),
                               ("version", dict(version="2")), ("previous", dict(previousVersion="../other")),
                               ("guardian", dict(guardianEnabled="false")), ("manifest", {}), ("pending", {})):
            self.record.write_text(json.dumps(dict(saved, **changes)))
            self.manifest.write_bytes(manifest)
            if label == "manifest":
                self.manifest.write_text(json.dumps(dict(json.loads(manifest), stateRoot="/other")))
            if label == "pending":
                (self.home / "state/.purge-sqlite").touch()
            for args in (["start"], ["repair"], ["configure", "--network", "lan"],
                         ["rollback"], ["upgrade", "--bundle", str(self.home / "absent")]):
                with self.subTest(label=label, action=args[0]):
                    config.write_bytes(b"original")
                    before = (self.record.read_bytes(), self.manifest.read_bytes())
                    result = subprocess.run(["bash", ENGINE, *args], env=self.env, capture_output=True, timeout=5)
                    self.assertEqual(result.returncode, 64, result.stderr)
                    self.assertIn(b"invalid active installation", result.stderr)
                    self.assertEqual(before, (self.record.read_bytes(), self.manifest.read_bytes()))
                    self.assertEqual(os.readlink(linked), "versions/1")
                    self.assertEqual(config.read_bytes(), b"original")
                    self.assertFalse((self.home / "config/listen-host").exists())

    def test_missing_key_on_empty_store_is_not_regenerated_by_start(self):
        key = self.home / "config/secrets/observability-audit-hmac.key"
        key.unlink()
        result = subprocess.run(["bash", ENGINE, "start"], env=self.env, capture_output=True, timeout=5)
        self.assertEqual(result.returncode, 64, result.stderr)
        self.assertFalse(key.exists())
        self.assertFalse((self.home / "config/appsettings.user.json").exists())

    def test_state_fields_are_read_from_top_level_json_only(self):
        saved = json.loads(self.record.read_bytes())
        saved.update(previousVersion="2", listenUrl="http://127.0.0.1:5000",
                     extra=dict(guardianEnabled=True, version="3", previousVersion="4",
                                listenUrl="http://0.0.0.0:9000"))
        self.record.write_text(json.dumps(saved).replace('"version": "1"', '"vers\\u0069on": "1"'))
        result = self.write_records("read_state_field version; read_state_field previousVersion; "
                                    "read_state_flag guardianEnabled; read_state_field listenUrl")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stdout.splitlines(), [b"1", b"2", b"false", b"http://127.0.0.1:5000"])
        self.record.write_text('{"version":"3",' + self.record.read_text()[1:])
        self.assertNotEqual(self.write_records("read_state_field version").returncode, 0)

    def test_uninstall_checks_expected_identity_before_coordinator(self):
        for choice in (["--retain-data"], ["--delete-data", "--confirm-delete-data"]):
            for args in (["rki-" + "b"*32], ["invalid"],
                         ["rki-" + "a"*32, "--expected-installation-id", "rki-" + "a"*32]):
                before = self.record.read_bytes()
                result = subprocess.run(["bash", ENGINE, "uninstall", *choice, "--expected-installation-id", *args],
                                        capture_output=True, env=self.env, timeout=10)
                self.assertNotEqual(result.returncode, 0)
                self.assertEqual(self.record.read_bytes(), before)
                self.assertFalse((self.home / "called").exists())
                self.assertNotIn(b"uninstall-execution ", result.stdout)
        self.purge(0, "--expected-installation-id", "rki-" + "a"*32)
        self.assertTrue((self.home / "called").exists())

    def test_clean_private_installation(self):
        self.purge(0)
        self.assertTrue((self.home / "called").exists())


if __name__ == "__main__":
    unittest.main()
