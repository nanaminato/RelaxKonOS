"""Exercise the real uninstall coordinator over private pipes. Never invoke a removal."""
import argparse
from contextlib import closing
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import tempfile
import threading
import uuid


def seed_ledger(db):
    # Minimal projection. HostStorageChecks exercises the full migrated schema.
    db.executescript("""
        PRAGMA journal_mode=WAL;
        CREATE TABLE relaxkonos_host_schema_migrations(version);
        INSERT INTO relaxkonos_host_schema_migrations VALUES(47);
        CREATE TABLE git_build_roots(relative_path TEXT PRIMARY KEY NOT NULL) STRICT;
        CREATE TABLE nginx_storage_roots(relative_path TEXT PRIMARY KEY NOT NULL) STRICT;
        CREATE TABLE docker_compose_roots(relative_path TEXT PRIMARY KEY NOT NULL) STRICT;
        CREATE TABLE certificate_material_roots(relative_path TEXT PRIMARY KEY NOT NULL) STRICT;
        CREATE TABLE application_deployment_roots(relative_path TEXT PRIMARY KEY NOT NULL) STRICT;
        CREATE TABLE docker_container_operations(pending);
        CREATE TABLE docker_network_operations(pending);
        CREATE TABLE docker_network_creation_operations(pending);
        CREATE TABLE docker_volume_operations(pending);
        CREATE TABLE docker_image_operations(pending);
        CREATE TABLE docker_image_pull_operations(pending);
        CREATE TABLE docker_container_creation_operations(pending);
        CREATE TABLE docker_image_import_operations(pending);
        CREATE TABLE docker_image_build_operations(pending);
        CREATE TABLE docker_engine_operations(pending);
        CREATE TABLE docker_proxy_operations(pending);
        CREATE TABLE docker_compose_operations(pending);
        CREATE TABLE firewall_rule_operations(pending);
        CREATE TABLE firewall_rule_responsibilities(binding_hash,receipt_id,generation,protected_record);
        CREATE TABLE smb_share_operations(operation_id, owner_hash, target_hash, pending, generation, protected_record);
        CREATE TABLE smb_windows_ownership_ledger(share_id, share_name, path_hash, snapshot_hash,
            reconciliation_required, updated_at, creation_operation, creation_snapshot, pending_operation, normalized_name, protected_state BLOB);
        CREATE TABLE smb_windows_server_security_ledger(reconciliation_required);
        CREATE TABLE bookmarks(value);
        CREATE TABLE history_entries(value);
        CREATE TABLE proxy_profiles(value);
        CREATE TABLE proxy_profile_publication(value);
        CREATE TABLE tunnel_server_profiles(value);
        CREATE TABLE tunnel_definitions(value);
        CREATE TABLE tunnel_secrets(value);
        CREATE TABLE proxy_subscriptions(pending_draft_operation_id,pending_draft_abandoning,
            pending_draft_identity,pending_draft_previous_identity,pending_draft_retrieved_at,pending_draft_executor,pending_draft_slot,
            subscription_id,last_draft_refresh_operation_id,last_draft_executor,last_draft_slot,last_draft_not_applied_at);
        CREATE TABLE certificate_operations(completed_at);
        CREATE TABLE certificate_records(value);
        CREATE TABLE acme_account_records(value);
        CREATE TABLE certificate_deployment_records(value);
        CREATE TABLE webserver_operations(completed_at);
    """)


def exercise(binary, mode, change, stage):
    with tempfile.TemporaryDirectory(prefix="rk-revision-") as directory:
        root = Path(directory).resolve()
        program = root / "program"
        program.mkdir()
        data = root / "data"
        server = data / "server"
        modules = server / "module-management"
        modules.mkdir(parents=True)
        (modules / "host.lock").touch()
        (modules / "state.json").write_text(json.dumps(dict(serviceId=uuid.uuid4().hex, revision="fixture",
                                                           enabledIds=[], policies={}, plans=[], operations=[])))
        main = server / "relaxkonos.db"
        wal = server / "relaxkonos.db-wal"
        with closing(sqlite3.connect(main, isolation_level=None)) as db:
            seed_ledger(db)
            if change in ("compose-root", "nginx-root", "git-root"):
                custom = data / "private-storage" / "selected"
                custom.mkdir(parents=True)
                registration = {"git-root": "git_build_roots", "nginx-root": "nginx_storage_roots",
                                "compose-root": "docker_compose_roots"}[change]
                db.execute(f"INSERT INTO {registration} VALUES(?)", (str(custom.relative_to(data)),))
            db.execute("PRAGMA wal_autocheckpoint=0")
            journal = server / "relaxkonos.db-journal"
            if change == "journal":
                assert db.execute("PRAGMA journal_mode=PERSIST").fetchone() == ("persist",)
            db.execute("INSERT INTO firewall_rule_operations VALUES(0)")
            if change == "smb-receipt":
                db.execute("INSERT INTO smb_windows_ownership_ledger VALUES ('fixture','fixture',?,?,0,'now',?,?,NULL,'FIXTURE',NULL)",
                           ('A'*64, 'B'*64, uuid.uuid4().hex, 'C'*64))
            if change == "subscription-claim":
                db.execute("CREATE TABLE p4_task_claims(TaskId TEXT,SlotUtc INTEGER,ExecutorId TEXT,OperationId TEXT,State TEXT)")
                db.execute("INSERT INTO p4_task_claims VALUES (?,3600,'mihomo.fetch.offline',?,'Failed')",
                           (str(uuid.uuid4()).upper(), str(uuid.uuid4()).upper()))
            sidecar = journal if change == "journal" else wal
            if change != "journal":
                db.execute("PRAGMA wal_checkpoint(TRUNCATE)").fetchone()
                if change == "smb-corrupt":
                    # Keep an empty SMB page in the WAL to overwrite in place.
                    db.execute("INSERT INTO smb_share_operations VALUES(?, ?, ?, 1, 1, zeroblob(512))",
                               (uuid.uuid4().hex, 'A'*64, 'B'*64))
                    db.execute("DELETE FROM smb_share_operations")
                elif change == "wal":
                    db.execute("UPDATE firewall_rule_operations SET rowid=2")
                elif change == "smb-receipt":
                    db.execute("UPDATE smb_windows_ownership_ledger SET snapshot_hash=?", ('D'*64,))
                elif change == "subscription-claim":
                    db.execute("UPDATE p4_task_claims SET SlotUtc=7200")
                if change in ("wal", "smb-corrupt", "smb-receipt", "subscription-claim"):
                    assert db.execute("PRAGMA wal_checkpoint(RESTART)").fetchone()[0] == 0
            table = {"tailscale-operations": "operations", "tailscale-login": "login_operations"}.get(change)
            if table:
                ledger = server / change / "operations.db"
                ledger.parent.mkdir()
                with closing(sqlite3.connect(ledger, isolation_level=None)) as index:
                    index.execute(f"CREATE TABLE {table}(id TEXT PRIMARY KEY, document BLOB NOT NULL, "
                                  "pending INTEGER NOT NULL CHECK(pending IN (0,1)))")
                    index.execute(f"INSERT INTO {table} VALUES (?,randomblob(120),0)", (str(uuid.uuid4()),))
                files = (main, sidecar, ledger)
            elif change == "git-ledger":
                ledger = server / "git-builds" / "builds.json"
                ledger.parent.mkdir()
                ledger.write_bytes(b'{"credentials":[],"builds":[]} ')
                files = (main, sidecar, ledger)
            else:
                files = (main, sidecar)
            stamps = [f.stat() for f in files]
            original = [f.read_bytes() for f in files]
            revision = "a" * 64
            args = [binary, f"coordinate-{mode}-uninstall", revision, "delete", "absent", program, data, "none", "none"]
            with subprocess.Popen(args, cwd=root, text=True, stdin=subprocess.PIPE, stdout=subprocess.PIPE) as proc:
                timer = threading.Timer(40, proc.kill)
                timer.start()
                try:
                    def read():
                        line = proc.stdout.readline().rstrip()
                        assert line, (mode, stage, change, proc.poll())
                        return line

                    def reply(expected, answer):
                        assert read() == expected, expected
                        print(answer, file=proc.stdin, flush=True)

                    plan = read()
                    assert plan.startswith("plan ") and json.loads(plan[5:])["revision"] == revision
                    reply("freeze", "freeze ok")
                    reply("revision", "revision " + revision)
                    reply("independence", "independence ok")
                    for step in ("programs", "data"):
                        if step == stage:
                            if change in ("compose-root", "nginx-root", "git-root"):
                                custom.rename(custom.with_name("old"))
                                custom.mkdir()
                            elif change == "git-ledger":
                                # Change just one whitespace byte in an otherwise empty, valid ledger.
                                with ledger.open("r+b") as target:
                                    target.seek(-1, os.SEEK_END)
                                    target.write(b"\t")
                            elif table:
                                with closing(sqlite3.connect(ledger, isolation_level=None)) as index:
                                    assert index.execute(f"UPDATE {table} SET document=randomblob(120) "
                                                         "WHERE pending=0").rowcount == 1
                                assert list(ledger.parent.iterdir()) == [ledger]
                            elif change == "subscription-claim":
                                assert db.execute("UPDATE p4_task_claims SET SlotUtc=10800 WHERE SlotUtc=7200").rowcount == 1
                            elif change == "smb-corrupt":
                                db.execute("INSERT INTO smb_share_operations VALUES(?, ?, ?, 0, 1, zeroblob(512))",
                                           (uuid.uuid4().hex, 'A'*64, 'B'*64))
                            elif change == "smb-receipt":
                                assert db.execute("UPDATE smb_windows_ownership_ledger SET snapshot_hash=?",
                                                  ('E'*64,)).rowcount == 1
                            elif change == "journal":
                                # A PERSIST commit zeros the header. Change one inactive
                                # trailing byte only in this disposable, non-hot journal.
                                assert len(original[1]) > 512 and original[1][:8] == bytes(8)
                                with journal.open("r+b") as file:
                                    file.seek(-1, os.SEEK_END)
                                    file.write(bytes([original[1][-1] ^ 1]))
                            else:
                                db.execute("INSERT INTO firewall_rule_operations VALUES(0)")
                                if change == "main":
                                    db.execute("PRAGMA wal_checkpoint(TRUNCATE)").fetchone()
                            for stamp, file in zip(stamps, files):
                                assert os.path.samestat(stamp, file.stat()) and stamp.st_size == file.stat().st_size
                            changed = [old != f.read_bytes() for old, f in zip(original, files)]
                            expected = [False, False, True] if table or change == "git-ledger" else [change == "main", change in ("wal", "journal", "smb-corrupt", "smb-receipt", "subscription-claim")]
                            assert changed == expected, changed
                            # Corrupt evidence must also block a fresh plan.
                            result = subprocess.run([binary, "check-data-purge", server], cwd=root,
                                                    capture_output=True, text=True, timeout=15)
                            if change == "smb-corrupt":
                                assert result.returncode == 66 and "platform.database" in result.stdout, result
                                assert db.execute("SELECT pending, generation, protected_record FROM smb_share_operations").fetchall() == [(0, 1, bytes(512))]
                            else:
                                assert result.returncode == 0 and result.stdout.strip() == "purge-check-ok", result
                        reply(step, step + " ready")
                        if step == stage:
                            reply(step + " denied", step + " refused")
                            break
                        reply(step + " approved", step + " ok")
                    result = read()
                    assert result.startswith("receipt ")
                    receipt = json.loads(result[8:])
                    assert proc.wait(timeout=8) == (66 if stage else 0)
                    assert receipt["succeeded"] == (stage is None)
                    if stage:
                        failure, = receipt["failed"]
                        assert failure["errorCode"] == f"uninstall.{mode}_purge_drift"
                        assert failure["targetId"] == ("platform.binaries" if stage == "programs" else "platform.data")
                        assert [r["targetId"] for r in receipt["notExecuted"]] == (
                            ["platform.data"] if stage == "programs" else [])
                    expected_rows = 2 if change in ("main", "wal") else 1
                    assert db.execute("SELECT count(*) FROM firewall_rule_operations").fetchone()[0] == expected_rows
                finally:
                    timer.cancel()
                    if proc.poll() is None:
                        proc.kill()
            print(f"PASS {mode} {change} before {stage} denied" if stage else f"PASS {mode} stable approval", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("server", type=Path)
    binary = parser.parse_args().server.resolve(strict=True)
    for mode in ("user", "system"):
        exercise(binary, mode, None, None)
        for target in ("programs", "data"):
            for variant in ("wal", "smb-corrupt", "smb-receipt", "subscription-claim", "main", "journal", "tailscale-operations", "tailscale-login", "compose-root", "nginx-root", "git-root", "git-ledger"):
                exercise(binary, mode, variant, target)
