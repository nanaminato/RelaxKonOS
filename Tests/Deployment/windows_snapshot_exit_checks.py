"""Exercise the NTFS snapshot handle in a separate process, without installing services."""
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
    if ($env:RK_POINT -eq 'after') { [Environment]::Exit(92) }
    throw 'Unknown checkpoint.'
}
throw 'The staging callback did not stop this child.'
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


if __name__ == "__main__":
    if sys.platform != "win32" or not __debug__:
        raise SystemExit("Requires Windows NTFS, both PowerShell hosts and enabled assertions.")
    for host in ("powershell.exe", "pwsh.exe"):
        check(host, "before", 91)
        check(host, "after", 92)
