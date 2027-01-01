"""Exercise the built Server in an empty directory without touching a running installation."""
from hashlib import sha256
import os
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
from uuid import uuid4


def verify(server):
    host, foreign = ("windows", "linux") if os.name == "nt" else ("linux", "windows")
    with TemporaryDirectory() as folder:
        root = Path(folder)

        def check(args, code, output=b"", data=b""):
            result = subprocess.run([server, *args], input=data, capture_output=True, timeout=15, cwd=root)
            if result.returncode != code or result.stdout.splitlines() != output.splitlines() or result.stderr:
                raise RuntimeError(f"{args[0]} expected {code}, got {result.returncode}, "
                                   f"stdout={len(result.stdout)}, stderr={len(result.stderr)}")

        probe = ["check-business-uninstall", root, "bkm-" + "a" * 64, "retain"]
        check(probe, 64)
        check([*probe, foreign + "System"], 64)
        check([*probe, host + "System", "extra"], 64)
        for mode in ("System", "User"):
            check([*probe, host + mode], 66, b"business-check-blocked")
            print(f"PASS {host}{mode} missing approval blocked, no database created")
        print("PASS retired preflight syntax, foreign platform and trailing fields rejected")

        pins = [str(uuid4()) for _ in range(3)] + [uuid4().hex, "1", "A" * 64, "B" * 64]
        for key in (bytes(32), os.urandom(32)):
            # A matching fingerprint cannot make an empty key valid.
            fingerprint = sha256(bytes(32)).hexdigest().upper()
            for action in ("export", "import", "export-revocation", "import-revocation"):
                check(["certificate-transfer", action, *pins, fingerprint], 66, data=key)
        if any(root.iterdir()):
            raise RuntimeError("Rejected preflight created state")
        print("PASS certificate material and revocation transfer reject zero and mismatched keys before host access")


if __name__ == "__main__":
    verify(Path(sys.argv[1]).resolve(strict=True))
