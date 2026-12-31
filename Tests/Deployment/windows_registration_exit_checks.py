"""Exercise Windows installation metadata publication, never an installed path or service."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

ENGINE = Path(__file__).resolve().parents[2] / "deployment/windows/RelaxKonOSDatabaseRecovery.ps1"
COMMAND = r"""
$ErrorActionPreference = 'Stop'
. $env:RK_TEST_ENGINE
$owner = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$path = $env:RK_TEST_FILE
$record = [ordered]@{ version='new'; data=('z' * 150000) }
Write-InstallationFile $path $record windowsUser
$acl = Get-Acl -LiteralPath $path
$rules = $acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])
if (!$acl.AreAccessRulesProtected -or $rules.Count -ne 2 -or
    $owner -notin $rules.IdentityReference.Value -or 'S-1-5-18' -notin $rules.IdentityReference.Value) {
    throw 'Unexpected record access.'
}
"""
OLD = b'{"version":"original"}'
NEW = dict(version="new", data="z"*150000)


def exercise(host):
    source = ENGINE.read_text(encoding="utf-8-sig")
    with tempfile.TemporaryDirectory(prefix="rk-record-") as folder:
        root = Path(folder)
        engine = root / "instrumented.ps1"
        data = root / "data"
        data.mkdir()
        env = {k: v for k, v in os.environ.items() if k.upper() != "PSMODULEPATH"}

        def run(path, marker=None, action=None):
            if marker:
                assert source.count(marker) == 1, marker
                engine.write_text(source.replace(marker, marker + "\n" + action), encoding="utf-8-sig")
            result = subprocess.run([host, "-NoProfile", "-NonInteractive", "-Command", COMMAND],
                                    env={**env, "RK_TEST_FILE": str(path),
                                         "RK_TEST_ENGINE": str(engine if marker else ENGINE)},
                                    capture_output=True, timeout=45)
            assert set(data.iterdir()) <= {path}, "Unpublished file survived process exit."
            if path.exists():
                assert path.stat().st_nlink == 1
            return result

        # Hold both staged files, then terminate the process without a finally block.
        state = data / "install-state.json"
        identity = data / "appsettings.host.json"
        engine.write_text(source, encoding="utf-8-sig")
        for publish_identity in (False, True):
            state.write_bytes(OLD)
            identity.write_bytes(OLD)
            stage = r"""
$ErrorActionPreference = 'Stop'
. $env:RK_TEST_ENGINE
$state = Join-Path $env:RK_TEST_DIR 'install-state.json'
$identity = Join-Path $env:RK_TEST_DIR 'appsettings.host.json'
$prior = (Get-FileHash $state).Hash
$keys = Write-InstallationFile $identity @{version='saved'} windowsUser -Stage
$next = Write-InstallationFile $state @{version='uninstalled'} windowsUser -Stage -PriorDigest $prior
if ($next.OriginalDigest() -cne $prior -or [IO.Directory]::GetFiles($env:RK_TEST_DIR,'*.tmp').Length -ne 2) { exit 1 }
if ($env:RK_TEST_PUBLISH -eq 'yes') { $null = $keys.Publish() }
[Environment]::Exit(84)
"""
            result = subprocess.run([host, "-NoProfile", "-NonInteractive", "-Command", stage],
                                    env={**env, "RK_TEST_FILE": str(state), "RK_TEST_DIR": str(data),
                                         "RK_TEST_ENGINE": str(engine), "RK_TEST_PUBLISH": "yes" if publish_identity else "no"},
                                    capture_output=True, timeout=45)
            assert result.returncode == 84, result.stderr
            assert state.read_bytes() == OLD and state.stat().st_nlink == 1
            assert set(data.iterdir()) == {state, identity} and identity.stat().st_nlink == 1
            if publish_identity:
                assert json.loads(identity.read_bytes()) == {"version": "saved"}
            else:
                assert identity.read_bytes() == OLD
        identity.unlink()
        print(f"PASS {host} process exit before and after identity publication removed both stages and retained active record")

        for name in ("install-state.json", "appsettings.host.json"):
            path = data / name
            for marker, action in (
                ("var handle = CreatePrivateFile(temporary, descriptor);",
                 "Environment.Exit(81);"),
                ("output.Write(buffer, 0, count);",
                 "if (output is FileStream) { output.Flush(); Environment.Exit(81); }"),
                ("Require(Digest(record) == Expected);", "Environment.Exit(81);"),
            ):
                path.write_bytes(OLD)
                result = run(path, marker, action)
                assert result.returncode == 81, result.stderr
                assert path.read_bytes() == OLD
            print(f"PASS {host} {name} exit after create, partial write and verification retained prior bytes")
            locked = run(path, "Require(Digest(record) == Expected);", """
                try { File.WriteAllText(target, "changed"); }
                catch (IOException e) { if ((e.HResult & 65535) == 32) Environment.Exit(83); throw; }
            """)
            assert locked.returncode == 83 and path.read_bytes() == OLD, locked.stderr
            print(f"PASS {host} {name} prior record blocked competing writes during verification")
            for replace in (True, False):
                if not replace:
                    path.unlink()
                result = run(path, "LinkRecord(handle, target, replace);", "Environment.Exit(82);")
                assert result.returncode == 82, result.stderr
                assert json.loads(path.read_bytes()) == NEW
            print(f"PASS {host} {name} exit after replace and first publication kept complete single-link record")
            path.unlink()
            conflict = run(path, "Require(Digest(record) == Expected);", 'File.WriteAllText(target,"late");')
            assert conflict.returncode != 0 and path.read_bytes() == b"late"
            ok = run(path)
            assert ok.returncode == 0, ok.stderr
            assert json.loads(path.read_bytes()) == NEW
            print(f"PASS {host} {name} late creation preserved, retry replaced record with protected DACL")
            path.unlink()

        path = data / "install-state.json"
        path.write_bytes(OLD)
        alias = root / "alias"
        os.link(path, alias)
        result = subprocess.run([host, "-NoProfile", "-NonInteractive", "-Command", COMMAND],
                                env={**env, "RK_TEST_FILE": str(path), "RK_TEST_ENGINE": str(ENGINE)},
                                capture_output=True, timeout=45)
        assert result.returncode != 0 and b"Unsafe stopped database path" in result.stderr
        assert path.read_bytes() == alias.read_bytes() == OLD and path.stat().st_nlink == 2
        assert list(data.iterdir()) == [path]
        print(f"PASS {host} pre-existing hard-linked installation record refused without changes")


if __name__ == "__main__":
    if sys.platform != "win32" or not __debug__:
        raise SystemExit("Requires Windows NTFS, both PowerShell hosts and enabled assertions.")
    for shell in ("powershell.exe", "pwsh.exe"):
        exercise(shell)
