"""Exercise the NTFS snapshot handle in a separate process, without installing services."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

ENGINE = Path(__file__).resolve().parents[2] / "deployment/windows/RelaxKonOSDatabaseRecovery.ps1"
SCRIPT = r"""
$ErrorActionPreference = 'Stop'
. $env:RK_ENGINE
$root = $env:RK_ROOT
$state = Join-Path $root 'install-state.json'
$record = [IO.File]::ReadAllText($state) | ConvertFrom-Json
if ($env:RK_POINT -eq 'verify') {
    Invoke-StoppedDatabaseRecovery $root windowsUser $record
    exit 0
}
Invoke-StoppedDatabaseRecovery $root windowsUser $record -CommitSnapshot {
    param([string] $Digest)
    if ($Digest -cnotmatch '^[0-9A-F]{64}$') { throw 'Missing digest.' }
    if ($env:RK_POINT -eq 'before') { [Environment]::Exit(91) }
    $record.purgeDatabaseSha256 = $Digest
    [IO.File]::WriteAllText($state, ($record | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
    if ($env:RK_POINT -eq 'commit') { return $true }
    if ($env:RK_POINT -eq 'after') { [Environment]::Exit(92) }
    throw 'Unknown checkpoint.'
}
if ($env:RK_POINT -ne 'commit') { throw 'The staging callback did not stop this child.' }
"""


def check(shell, point, exit_code):
    with tempfile.TemporaryDirectory(prefix="rk-snapshot-") as folder:
        root = Path(folder)
        deployment = root / "deployment"
        deployment.mkdir()
        server = root / "server"
        server.mkdir()
        original = {server / name: name.encode() * 30000 for name in
                    ("relaxkonos.db", "relaxkonos.db-wal", "event-alerts.db", "security-audit.db")}
        for path, data in original.items():
            path.write_bytes(data)
        state = root / "install-state.json"
        state.write_text(json.dumps(dict(installationId="fixture", retainedIdentitySha256="C"*64,
                                         purgeDatabaseSha256=None)), encoding="utf8")
        env = {k: v for k, v in os.environ.items() if k.upper() != "PSMODULEPATH"}

        def run(step):
            return subprocess.run([shell, "-NoProfile", "-NonInteractive", "-Command", SCRIPT],
                                  env={**env, "RK_ROOT": folder, "RK_ENGINE": str(ENGINE), "RK_POINT": step},
                                  timeout=40, capture_output=True)

        def verify_originals():
            assert not list(deployment.iterdir()), "An uncommitted snapshot survived exit"
            assert {p: p.read_bytes() for p in server.iterdir()} == original

        result = run(point)
        assert result.returncode == exit_code, result.stderr
        verify_originals()
        digest = json.loads(state.read_bytes())["purgeDatabaseSha256"]
        assert bool(digest) == (point == "after")
        if digest:
            # No snapshot remains. Exactly the stopped originals must verify.
            wal = server / "relaxkonos.db-wal"
            wal.write_bytes(b"modified")
            refused = run("verify")
            assert refused.returncode != 0 and b"Invalid stopped database set" in refused.stderr
            assert wal.read_bytes() == b"modified"
            wal.write_bytes(original[wal])
            restored = run("verify")
            assert restored.returncode == 0, restored.stderr
            verify_originals()
        print(f"PASS {shell} exit {point} digest registration, no orphan snapshot, original set intact")
        if digest:
            print(f"PASS {shell} changed WAL refused and matching originals verified without snapshot")


def instrument(engine, marker, action, before=False):
    """Patch only an isolated copy. No crash switch is shipped in the installer."""
    original = ENGINE.read_text(encoding="utf-8-sig")
    assert original.count(marker) == 1
    replacement = action + "\n" + marker if before else marker + "\n" + action
    engine.write_text(original.replace(marker, replacement), encoding="utf-8-sig")
    return engine


def check_interrupted_io(shell):
    with tempfile.TemporaryDirectory(prefix="rk-files-") as folder:
        root = Path(folder)
        server = root / "server"
        deployment = root / "deployment"
        server.mkdir()
        deployment.mkdir()
        db = server / "relaxkonos.db"
        snapshot = deployment / ".purge-sqlite"
        state = root / "install-state.json"
        original = b"stopped" * 70000
        db.write_bytes(original)
        state.write_text(json.dumps(dict(installationId="fixture", retainedIdentitySha256="C"*64,
                                         purgeDatabaseSha256=None)), encoding="utf8")
        empty = state.read_bytes()
        env = {k: v for k, v in os.environ.items() if k.upper() != "PSMODULEPATH"}

        def run(point, marker=None, action=None, *, before=False):
            engine = instrument(root / "isolated.ps1", marker, action, before) if marker else ENGINE
            return subprocess.run([shell, "-NoProfile", "-NonInteractive", "-Command", SCRIPT],
                                  env={**env, "RK_ROOT": folder, "RK_ENGINE": str(engine), "RK_POINT": point},
                                  timeout=40, capture_output=True)

        create = next(line for line in ENGINE.read_text().splitlines() if "var file = CreateFileW(" in line)
        for marker, action, code in (
                (create, "if (!file.IsInvalid) Environment.Exit(93);", 93),
                ("writer.Write(file.Length);", "if (output is FileStream) { output.Flush(); Environment.Exit(94); }", 94)):
            result = run("before", marker, action)
            assert result.returncode == code, (result.returncode, result.stderr)
            assert not list(deployment.iterdir()), "snapshot survived interrupted creation or write"
            assert db.read_bytes() == original and state.read_bytes() == empty
        print(f"PASS {shell} child exited immediately after create and during snapshot write, no remnants")

        # Simulate a file system that acknowledges clearing the mark but
        # still removes the file. The caller must not start deleting originals.
        result = run("commit", "uint flags = 8;", "flags |= 1;")
        assert result.returncode != 0 and b"Invalid stopped database set" in result.stderr
        assert not snapshot.exists() and db.read_bytes() == original
        assert json.loads(state.read_bytes())["purgeDatabaseSha256"]
        print(f"PASS {shell} missing copy after successful registration blocked purge")
        # Fail publication after the delete disposition has been cleared.
        failure = 'if (stream.CanWrite) throw new IOException("PublicationSyncFailed");'
        sync_marker = "stream.Flush(true);"
        state.write_bytes(empty)
        result = run("commit", sync_marker, failure, before=True)
        assert result.returncode != 0 and b"PublicationSyncFailed" in result.stderr, result.stderr
        assert db.read_bytes() == original
        published = hashlib.sha256(snapshot.read_bytes()).hexdigest().upper()
        assert published == json.loads(state.read_bytes())["purgeDatabaseSha256"]
        result = run("verify")
        assert result.returncode == 0 and not list(deployment.iterdir()), result.stderr
        assert db.read_bytes() == original
        print(f"PASS {shell} snapshot publication sync failure blocked purge and retained a verifiable copy")

        state.write_bytes(empty)
        result = run("commit")
        assert result.returncode == 0, result.stderr
        saved = snapshot.read_bytes()
        record = state.read_bytes()
        db.unlink()
        for marker, action, code in (
                ("output.Write(buffer, 0, count);", "if (output is FileStream) Environment.Exit(95);", 95),
                ("RenameWithoutReplacement(created.SafeFileHandle, row.Key);", "Environment.Exit(96);", 96)):
            result = run("verify", marker, action)
            assert result.returncode == code, (result.returncode, result.stderr)
            assert not list(server.iterdir()), "partial restore or temporary file survived"
            assert snapshot.read_bytes() == saved and state.read_bytes() == record
        result = run("verify", "created.Flush(true);", 'File.WriteAllText(row.Key, "conflict");')
        assert result.returncode != 0 and list(server.iterdir()) == [db]
        assert db.read_bytes() == b"conflict" and snapshot.read_bytes() == saved and state.read_bytes() == record
        db.unlink()
        result = run("verify", sync_marker, failure, before=True)
        assert result.returncode != 0 and b"PublicationSyncFailed" in result.stderr, result.stderr
        assert list(server.iterdir()) == [db] and db.read_bytes() == original
        assert snapshot.read_bytes() == saved and state.read_bytes() == record
        db.unlink()
        result = run("verify", "KeepOnClose(created);", "Environment.Exit(97);")
        assert result.returncode == 97 and list(server.iterdir()) == [db], result.stderr
        assert db.read_bytes() == original and snapshot.read_bytes() == saved and state.read_bytes() == record
        print(f"PASS {shell} restore publication sync failure and exit after sync retained member, copy and record")
        result = run("verify")
        assert result.returncode == 0, result.stderr
        assert db.read_bytes() == original and not list(deployment.iterdir())
        print(f"PASS {shell} interrupted restore write and rename, late conflict preserved, clean retry")


if __name__ == "__main__":
    if sys.platform != "win32" or not __debug__:
        raise SystemExit("Requires Windows NTFS, both PowerShell hosts and enabled assertions.")
    for host in ("powershell.exe", "pwsh.exe"):
        check(host, "before", 91)
        check(host, "after", 92)
        check_interrupted_io(host)
