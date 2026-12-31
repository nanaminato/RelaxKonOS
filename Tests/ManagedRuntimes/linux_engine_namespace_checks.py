"""Kernel ownership checks inside run-git-build-https-linux.sh's private mounts."""
from contextlib import contextmanager
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

if not __debug__ or os.geteuid() != 0 or os.getppid() != 1:
    raise SystemExit("Use the private BuildKit fixture")

fixture = Path(sys.argv[1]).resolve(strict=True)
assert fixture.name == "RelaxKonOS.Server.Tests.dll"
assert os.path.ismount("/dev/shm") and os.path.ismount("/run")
prefix = "RelaxKonOS.LocalEngineWrites."
parent = Path("/dev/shm")
root_marker = parent / (prefix + "0")
assert root_marker.is_dir() and not root_marker.is_symlink()
assert root_marker.stat().st_mode & 0o7777 == 0o555
other = 65534


@contextmanager
def writer(kind, uid, expected):
    command = ["unshare", "--net", "setpriv", "--reuid", str(uid), "--regid", str(uid), "--clear-groups",
               "dotnet", str(app / fixture.name), "--engine-write-worker", kind]
    with subprocess.Popen(command, cwd=app, stdout=subprocess.PIPE, text=True,
                          env=dict(PATH="/usr/bin:/bin", HOME="/tmp", TMPDIR="/dev/shm",
                                   DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1")) as child:
        try:
            reply = child.stdout.readline().strip()
            assert reply == expected, (kind, uid, reply, expected)
            if reply == "busy":
                assert child.wait(timeout=8) == 0
            else:
                assert not Path(f"/proc/{child.pid}/ns/net").samefile("/proc/self/ns/net")
            yield child
        finally:
            if child.poll() is None:
                child.kill()
            child.wait(timeout=8)


with tempfile.TemporaryDirectory(prefix="rk-workers-", dir="/run") as directory:
    app = Path(directory)
    for file in fixture.parent.iterdir():
        if file.suffix in (".dll", ".json", ".so"):
            shutil.copyfile(file, app / file.name)
            (app / file.name).chmod(0o444)
    app.chmod(0o755)
    for kind, opposing in (("build", "change"), ("change", "build")):
        for uid in (0, other):
            with writer(kind, uid, "owned") as owner:
                for challenger in (0, other):
                    with writer(opposing, challenger, "busy"):
                        assert owner.poll() is None
            # The crashed owner left its empty directory. Ownership must have drained.
            with writer(opposing, other - uid, "owned"):
                pass
    print("PASS separate network namespaces, same and different UID, both conflict directions and post-kill recovery")
    bad = parent / (prefix + "60001")
    for shape in ("symlink", "regular", "wrong-owner"):
        if shape == "symlink":
            bad.symlink_to(root_marker)
        elif shape == "regular":
            bad.write_bytes(b"unchanged")
        else:
            bad.mkdir()
            bad.chmod(0o555)
        try:
            with writer("build", other, "busy"), writer("change", 0, "busy"):
                if shape == "symlink":
                    assert bad.is_symlink() and bad.samefile(root_marker)
                elif shape == "regular":
                    assert bad.read_bytes() == b"unchanged"
                else:
                    assert bad.stat().st_uid == 0
        finally:
            if shape == "wrong-owner":
                bad.rmdir()
            else:
                bad.unlink()
    with writer("build", 0, "owned"):
        pass
    print("PASS linked, non-directory and mismatched-owner markers refused untouched, retry after removal")
