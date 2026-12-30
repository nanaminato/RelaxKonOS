"""Run as root on Linux. Only temporary directories are used, without APT or systemd."""
import os
from pathlib import Path
import pwd
import stat
import subprocess
import sys
import tempfile


def check(source, account="nobody", harness=None):
    if sys.platform != "linux" or os.geteuid() != 0:
        raise SystemExit("Run the filesystem checks on a Linux test host as root.")
    user = pwd.getpwnam(account)
    assert user.pw_uid and user.pw_gid
    program = source.split("<<'NGINX_STORAGE' || exit 66\n", 1)[1].split("\nNGINX_STORAGE\n", 1)[0]
    subprocess.run(["bash", "-n"], input=source, text=True, check=True)
    with tempfile.TemporaryDirectory(dir="/var/tmp", prefix="rk-nginx-storage-") as folder:
        root = Path(folder)
        def invoke(base, allowed=True):
            result = subprocess.run([sys.executable, "-I", "-c", program, str(base), account],
                                    capture_output=True, timeout=10)
            if (result.returncode == 0) != allowed:
                raise AssertionError("Unexpected storage initialization result for " + base.name)

        active = root / "new"
        active.mkdir()
        invoke(active)
        parent = active / "webserver"
        child = parent / "nginx"
        proof = parent / ".nginx-storage"
        initial = proof.read_bytes()
        info = proof.stat()
        assert info.st_uid == 0 and info.st_gid == user.pw_gid and stat.S_IMODE(info.st_mode) == 0o440
        entry = child.stat()
        assert (entry.st_uid, entry.st_gid) == (user.pw_uid, user.pw_gid)
        assert not list(child.iterdir()) and initial.decode("ascii").split(":")[:5] == [
            str(i) for i in (entry.st_uid, entry.st_gid, os.major(entry.st_dev),
                             os.minor(entry.st_dev), entry.st_ino)]
        site = child / "site"
        site.write_bytes(b"data")
        invoke(active)
        assert proof.read_bytes() == initial and proof.stat().st_ino == info.st_ino and site.read_bytes() == b"data"
        print("PASS new Linux Nginx storage recorded empty, original proof and site retained across reinstall")
        alias = parent / "alias"
        os.link(proof, alias)
        invoke(active, False)
        alias.unlink()
        proof.chmod(0o640)
        invoke(active, False)
        proof.chmod(0o440)
        proof.write_bytes(initial + b"x")
        invoke(active, False)
        proof.write_bytes(initial)
        child.rename(alias)
        invoke(active, False)
        assert not child.exists()
        child.mkdir()
        os.chown(child, user.pw_uid, user.pw_gid)
        invoke(active, False)
        assert (alias / "site").read_bytes() == b"data" and proof.read_bytes() == initial
        print("PASS linked, writable or altered proof and absent or substituted storage refused")
        old = root / "old"
        previous = old / "webserver" / "nginx"
        previous.mkdir(parents=True)
        os.chown(previous, user.pw_uid, user.pw_gid)
        invoke(old)
        (previous / "file").write_bytes(b"old")
        invoke(old)
        assert not (previous.parent / proof.name).exists() and (previous / "file").read_bytes() == b"old"
        other = root / "linked"
        other.mkdir()
        (other / "webserver").symlink_to(previous.parent)
        invoke(other, False)
        assert not (previous.parent / proof.name).exists()
        print("PASS preexisting empty and populated storage not adopted, symbolic parent refused")
        if harness:
            base = root / "inventory"
            base.mkdir()
            invoke(base)
            directory = base / "webserver" / "nginx"
            (directory / "empty").mkdir(mode=0o750)
            (directory / "site").write_bytes(b"data")
            (directory / ".relaxkonos-managed").write_bytes(
                b"RelaxKonOS owns this Nginx installation. Do not move this marker.\n")
            for path in directory.iterdir():
                os.chown(path, user.pw_uid, user.pw_gid)
            subprocess.run([harness, "--linux-nginx-retention-checks", str(base)], check=True, timeout=60)
            record = (directory / ".helper-retained.json").stat()
            assert record.st_uid == 0 and record.st_gid == user.pw_gid and stat.S_IMODE(record.st_mode) == 0o440
            assert (directory / "site").read_bytes() == b"data" and (directory / "empty").is_dir()
            assert not (directory / ".relaxkonos-managed").exists()
            print("PASS protected inventory mode, service group and retained contents verified independently")
            root.chmod(0o711)
            base.chmod(0o711)
            server = base / "server"
            server.mkdir(mode=0o700)
            os.chown(server, user.pw_uid, user.pw_gid)
            subprocess.run([harness, "--linux-nginx-removal-checks", str(base)], check=True, timeout=60,
                           cwd=server, user=user.pw_uid, group=user.pw_gid, extra_groups=[],
                           env={"PATH": "/usr/bin:/bin", "HOME": str(server), "TMPDIR": str(server),
                                "DOTNET_EnableDiagnostics": "0"})
            assert not list(directory.iterdir()) and (directory.parent / ".nginx-storage").is_file()
            print("PASS nonroot deletion kept original empty storage and installer proof")
    assert not root.exists()
    print("PASS isolated root and temporary files removed")


if __name__ == "__main__":
    import argparse
    parser = argparse.ArgumentParser()
    parser.add_argument("--harness", type=Path, help="Verified self-contained Linux Server.Tests executable")
    args = parser.parse_args()
    check((Path(__file__).resolve().parents[2] / "deployment/linux/install-relaxkonos-services.sh")
          .read_text(encoding="utf-8"), harness=args.harness)
