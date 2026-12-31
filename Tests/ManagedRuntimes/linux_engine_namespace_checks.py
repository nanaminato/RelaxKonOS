"""Kernel ownership checks inside run-git-build-https-linux.sh's private mounts."""
from contextlib import contextmanager
import ctypes
import os
import struct
from pathlib import Path
import shutil
import signal
import select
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
    if len(sys.argv) == 3:
        # A real, stopped Docker CLI has been reparented to the fixture.
        pid = int(sys.argv[2])
        proc = Path(f"/proc/{pid}")
        status = (proc / "status").read_text()
        assert "PPid:\t1\n" in status and "State:\tT (stopped)" in status
        assert (proc / "exe").samefile(os.environ["MB03_DOCKER"])
        marker = parent / (prefix + "0.native")
        assert marker.is_dir() and not marker.is_symlink()
        assert any(fd.samefile(marker) for fd in (proc / "fd").iterdir())
        # Distinguish the orphan's lock from the dead host's primary.
        subprocess.run(["flock", "-xn", str(root_marker), "true"], check=True)
        descriptor = os.pidfd_open(pid)
        try:
            with writer("change", other, "busy"), writer("build", 0, "busy"):
                assert not select.select([descriptor], [], [], 0)[0]
            signal.pidfd_send_signal(descriptor, signal.SIGCONT)
            assert select.select([descriptor], [], [], 20)[0]
        finally:
            os.close(descriptor)
        with writer("change", other, "owned"):
            pass
        with writer("build", 0, "owned"):
            pass
        print("PASS orphan Docker CLI retained the native lock after Core SIGKILL, Git and Docker refused across namespaces and admitted after CLI exit")
        sys.exit(0)
    # Exercise a new UID under a service umask. An unfinished 0500 staging
    # directory must neither participate in admission nor be deleted by it.
    name = prefix + str(other)
    assert not (parent / name).exists()
    with tempfile.TemporaryDirectory(prefix="." + name + ".", dir=parent) as scratch:
        pending = Path(scratch)
        pending.chmod(0o500)
        old_mask = os.umask(0o077)
        libc = ctypes.CDLL(None)
        watcher = libc.inotify_init1(os.O_NONBLOCK | os.O_CLOEXEC)
        assert watcher >= 0
        try:
            create, attrib, moved_from, moved_to = 0x100, 0x04, 0x40, 0x80
            assert libc.inotify_add_watch(watcher, bytes(parent), create | attrib | moved_from | moved_to) >= 0
            with writer("change", other, "owned"):
                assert (parent / name).stat().st_mode & 0o7777 == 0o555
                inode = (parent / name).stat().st_ino
                data = os.read(watcher, 65536)
                events = []
                while data:
                    _, mask, cookie, length = struct.unpack_from("iIII", data)
                    entry = os.fsdecode(data[16:16+length].split(b"\x00", 1)[0])
                    events.append((entry, mask, cookie))
                    data = data[16+length:]
                (entry, mask, cookie), = [event for event in events if event[0] == name]
                assert mask & moved_to and cookie
                source, = [item for item, flags, key in events if flags & moved_from and key == cookie]
                assert source.startswith("." + name + ".")
                assert any(item == source and flags & attrib for item, flags, _ in events)
            with writer("build", other, "owned"):
                assert (parent / name).stat().st_ino == inode
                assert pending.stat().st_mode & 0o7777 == 0o500
        finally:
            os.close(watcher)
            os.umask(old_mask)
    print("PASS umask 0077, permission change before atomic move, abandoned staging ignored and lock inode reused")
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
