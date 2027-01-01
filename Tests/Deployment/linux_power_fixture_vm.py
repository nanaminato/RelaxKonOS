"""Test shutdown and restart of only a brand-new, network-free VMware Workstation test guest.

Requires pycdlib, vmrun, the kernel + image from linux_power_fixture_image.sh,
and the candidate server zip. Never opens an existing VM as the test target.
"""
import argparse
import gzip
import hashlib
import io
from pathlib import Path
import re
import secrets
import shutil
import struct
import tarfile
import subprocess
import time

import pycdlib


def checksum(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def create(directory, image, bundle, sha, user, cut_id, block_error, docker_targets=False):
    assert checksum(bundle) == sha and re.fullmatch("[a-f0-9]{64}", sha)
    signatures = {name: value for value, name in (row.split() for row in (image/"sha256").read_text().splitlines())}
    for name in ("boot.img", "disk.gz"):
        assert checksum(image/name) == signatures[name]
    directory.mkdir()
    iso = pycdlib.PyCdlib()
    iso.new(vol_ident="RKPOWER")
    iso.add_file(str(image/"boot.img"), iso_path="/BOOT.IMG;1")
    iso.add_eltorito("/BOOT.IMG;1", boot_load_size=4, boot_info_table=True)
    iso.add_file(str(bundle), iso_path="/SERVER.ZIP;1")
    script = Path(__file__).with_name("linux_power_fixture_guest.sh").read_bytes().replace(b"\r\n", b"\n")
    for short, data in [("TEST.SH", script), ("BUNDLE.SHA", (sha + "  /mnt/server.zip\n").encode())]:
        iso.add_fp(io.BytesIO(data), len(data), iso_path="/" + short + ";1")
    if docker_targets:
        test_root = Path(__file__).resolve().parent
        script = (test_root / 'linux_docker_probe_guest.sh').read_bytes().replace(b"\r\n", b"\n")
        # Use the normal verified disk and boot guard, selecting the offline test only.
        iso.add_fp(io.BytesIO(script), len(script), iso_path="/DOCKER.SH;1")
        stream = io.BytesIO()
        with tarfile.open(fileobj=stream, mode='w') as archive:
            for filename in ('squid-systemd-live.py', 'docker-api-systemd-live.py',
                             'docker-watch-api-live.py', 'docker-target-systemd-live.py'):
                body = (test_root.parent / 'Server' / filename).read_bytes().replace(b"\r\n", b"\n")
                info = tarfile.TarInfo(filename)
                info.size = len(body)
                archive.addfile(info, io.BytesIO(body))
        stream.seek(0)
        iso.add_fp(stream, len(stream.getvalue()), iso_path="/DOCKER.TAR;1")
    elif not cut_id and not block_error:
        tests = Path(__file__).resolve().parent
        for name, source in (("CLI.SH", tests.parents[1] / "deployment/launcher/relaxkonos-deploy.sh"),
                             ("RETAIN.SH", tests / "linux_power_fixture_launcher.sh")):
            data = source.read_bytes().replace(b"\r\n", b"\n")
            iso.add_fp(io.BytesIO(data), len(data), iso_path="/" + name + ";1")
    if cut_id:
        iso.add_fp(io.BytesIO(cut_id.encode()), len(cut_id), iso_path="/CUT.ID;1")
    if user:
        user_test = Path(__file__).with_name("linux_power_fixture_user.sh").read_bytes().replace(b"\r\n", b"\n")
        iso.add_fp(io.BytesIO(user_test), len(user_test), iso_path="/USER.SH;1")
    if block_error:
        fault = Path(__file__).with_name("linux_power_fixture_fault.sh").read_bytes().replace(b"\r\n", b"\n")
        iso.add_fp(io.BytesIO(fault), len(fault), iso_path="/FAULT.SH;1")
    iso.write(str(directory/"boot.iso"))
    iso.close()

    offset, sectors = 2048, 6 * 1024**3 // 512
    with (directory/"guest-flat.vmdk").open("xb") as dest, gzip.open(image/"disk.gz", "rb") as src:
        dest.seek(446)
        dest.write(struct.pack("<B3sB3sII", 0x80, b"\x20\x21\x00", 0x83, b"\xfe\xff\xff", offset, sectors))
        dest.seek(510)
        dest.write(b"\x55\xaa")
        dest.seek(offset * 512)
        shutil.copyfileobj(src, dest, 2**20)
        assert dest.tell() == (sectors + offset)*512
    (directory/"guest.vmdk").write_text(f'''# Disk DescriptorFile
version=1
encoding="UTF-8"
CID=31bea723
parentCID=ffffffff
createType="monolithicFlat"
RW {sectors + offset} FLAT "guest-flat.vmdk" 0
ddb.adapterType = "ide"
ddb.geometry.cylinders = "{(sectors + offset)//(16*63)}"
ddb.geometry.heads = "16"
ddb.geometry.sectors = "63"
''', encoding="ascii")
    vm = directory/"rk-power.vmx"
    vm.write_text(f'''.encoding = "UTF-8"
config.version = "8"
virtualHW.version = "19"
displayName = "RelaxKonOS disposable power {directory.name}"
guestOS = "ubuntu-64"
firmware = "bios"
bios.bootOrder = "cdrom,hdd"
memsize = "3072"
numvcpus = "2"
ethernet0.present = "FALSE"
usb.present = "FALSE"
sound.present = "FALSE"
floppy0.present = "FALSE"
ide0:0.present = "TRUE"
ide0:0.fileName = "guest.vmdk"
ide1:0.present = "TRUE"
ide1:0.fileName = "boot.iso"
ide1:0.deviceType = "cdrom-image"
serial0.present = "TRUE"
serial0.fileType = "file"
serial0.fileName = "serial.log"
serial0.startConnected = "TRUE"
isolation.tools.copy.disable = "TRUE"
isolation.tools.paste.disable = "TRUE"
isolation.tools.hgfs.disable = "TRUE"
msg.autoAnswer = "TRUE"
tools.syncTime = "FALSE"
''', encoding="utf-8")
    return vm


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("directory", type=Path)
    parser.add_argument("bundle", type=Path)
    parser.add_argument("sha")
    parser.add_argument("--user", action="store_true", help="Test LinuxUser instead of LinuxSystem")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--docker-targets", action="store_true", help="Boot a private Docker daemon for offline target probes")
    mode.add_argument("--block-error", action="store_true", help="Fail state writes on a guest RAM disk")
    mode.add_argument("--confirm-two-hard-power-cuts", action="store_true",
                      help="Allow two abrupt power losses only on the newly created disposable disk")
    parser.add_argument("--vmrun", required=True, type=Path)
    args = parser.parse_args()
    directory = args.directory.absolute()
    if (not __debug__ or directory.exists() or directory.resolve() != directory or
            not re.fullmatch(r"test-[a-zA-Z0-9]+", directory.name)):
        raise ValueError("Expected an unused test directory")
    cut_id = secrets.token_hex(16) if args.confirm_two_hard_power_cuts else None
    if args.user and args.docker_targets:
        parser.error("Docker standby requires LinuxSystem")
    vm = create(directory, directory.parent, args.bundle, args.sha, args.user, cut_id, args.block_error, args.docker_targets)
    disk = (directory/"guest-flat.vmdk").stat()
    print("PASS prepared new isolated guest with verified server archive and private disk", flush=True)
    print("Mode", "LinuxUser" if args.user else "LinuxSystem", "archive", args.sha, flush=True)

    def control(*cmd):
        result = subprocess.run([str(args.vmrun), "-T", "ws", *cmd], stdin=subprocess.DEVNULL,
                                capture_output=True, timeout=120)
        if result.returncode:
            raise RuntimeError("VMware " + cmd[0] + " failed")
        return result.stdout.decode(errors="replace")

    def running():
        return vm in [Path(s) for s in control("list").splitlines()[1:]]

    def stopped():
        for _ in range(60):
            if not running():
                return True
            time.sleep(1)
        return False

    def check_fixture(*extra_files):
        for name in ("rk-power.vmx", "guest-flat.vmdk", "guest.vmdk", "boot.iso", *extra_files):
            path = directory/name
            if path.resolve(strict=True) != path or path.stat().st_nlink != 1:
                raise RuntimeError("Unexpected fixture link")
        current = (directory/"guest-flat.vmdk").stat()
        if current.st_size != disk.st_size or not current.st_ino or (
                current.st_dev, current.st_ino) != (disk.st_dev, disk.st_ino):
            raise RuntimeError("Unexpected disk")
        # VMware can update the CID on every boot. The single extent must
        # always reference the original local disk, with no parent or snapshot.
        descriptor = (directory/"guest.vmdk").read_text(encoding="ascii").splitlines()
        extents = [row.strip() for row in descriptor
                   if row.strip() and not row.lstrip().startswith("#") and "=" not in row]
        if extents != [f'RW {disk.st_size // 512} FLAT "guest-flat.vmdk" 0'] or any(
                row.strip().lower().startswith("parentfilenamehint") for row in descriptor):
            raise RuntimeError("Unexpected disk extent")
        fields = {k.lower(): v for k, v in re.findall(r'^([\w.:-]+)\s*=\s*"([^"]*)"', vm.read_text(), re.M)}
        if (fields.get("displayname") != "RelaxKonOS disposable power " + directory.name or
                fields.get("isolation.tools.hgfs.disable") != "TRUE" or
                fields.get("ide0:0.filename") != "guest.vmdk" or fields.get("ide1:0.filename") != "boot.iso" or
                any(k.startswith(("ethernet", "sharedfolder")) and k.endswith((".present", ".enabled")) and
                    v != "FALSE" for k, v in fields.items()) or
                any(re.fullmatch(r"(ide|scsi|sata|nvme)\d+:\d+\.present", k) and v == "TRUE" and
                    k not in ("ide0:0.present", "ide1:0.present") for k, v in fields.items())):
            raise RuntimeError("Unexpected guest configuration")

    def cut():
        # Only an explicit request and the fresh serial marker may reach this path.
        if not cut_id or not running():
            raise RuntimeError("Unexpected guest")
        check_fixture("serial.log")
        control("stop", str(vm), "hard")

    serial = directory/"serial.log"
    boots = set()
    points = [f"CUT {point} {cut_id}" if cut_id else "SHUTDOWN " + point for point in ("database", "record")]
    if args.block_error or args.docker_targets:
        points = []
    for phase, target in enumerate([*points, "DONE"], 1):
        if running() or serial.exists():
            raise RuntimeError("Fixture was not cold")
        check_fixture()
        control("start", str(vm), "nogui")
        deadline = time.monotonic() + 350
        printed = 0
        try:
            while time.monotonic() < deadline:
                time.sleep(.25)
                try:
                    text = serial.read_bytes().decode(errors="replace")
                except (FileNotFoundError, PermissionError):
                    if time.monotonic() > deadline - 300 and not running():
                        raise RuntimeError("Guest stopped before serial output")
                    continue
                rows = re.findall(r"RK ([^\r\n]+)\r?\n", text, re.M)
                for row in rows[printed:]:
                    if re.fullmatch(r"Boot [0-9a-f-]{36}", row):
                        boots.add(row)
                        print("PASS cold boot", phase, flush=True)
                    elif row.startswith(("PASS ", "SHUTDOWN ", "FAIL ", "DONE", "offline ", "begin ", "state directory fsync ")):
                        print(row[:152], flush=True)
                    if row.startswith("FAIL "):
                        raise RuntimeError("Guest check failed")
                printed = len(rows)
                if "reboot: Power down" in text and target not in rows:
                    raise RuntimeError("Guest stopped before the expected checkpoint")
                if target in rows:
                    if len(boots) != phase:
                        raise RuntimeError("Boot identity mismatch")
                    if args.docker_targets:
                        # A generic Docker success line also exists in the
                        # non-target fixture. Require each target in order.
                        targets = ("container_inspect", "container_stats", "container_logs", "image_inspect",
                                   "target_network_inspect", "volume_inspect")
                        expected = [
                            "offline disk verified",
                            "PASS private LinuxSystem disk, loopback only, local Docker fixture",
                            "PASS container log populated before zero-line monitoring",
                            "PASS Docker setup closed: " + ", ".join(targets),
                            "PASS no standby reads with Core up, real Engine baselines with Core down",
                            "PASS all six distinct Engine requests overlapped during standby delays",
                            "PASS timeout observed, restarted standby and denied reads retained all open incidents",
                            *(f"PASS {name} one warning, one independent recovery under Core, no evidence or raw target"
                              for name in targets),
                            "PASS systemd docker acceptance", "DONE",
                        ]
                        if [row for row in rows if row in expected] != expected:
                            raise RuntimeError("Incomplete or duplicate Docker target checks")
                    elif not args.user and not args.block_error and not cut_id:
                        checks = [
                            ["begin installed LinuxSystem release",
                             "PASS LinuxSystem bootstrap and services installer refused orphan WAL without publishing identity",
                             "PASS LinuxSystem healthy, installation identity captured",
                             "PASS LinuxSystem duplicate record refused for four actions without restart, same identity repaired and healthy",
                             "PASS LinuxSystem launcher replay and policy conflict verified, changed root refused, three databases unchanged, retained identity and custom Git root recovered"],
                            ["PASS new boot after database removal, original identity and staged copy present",
                             "PASS healthy reinstall recovered original installation, signing identity and registered custom root with SQLite quick_check"],
                            ["PASS new boot with only installation record, reinstall refused and record unchanged"],
                        ]
                        expected = ["offline disk verified", *checks[phase - 1], target]
                        if [row for row in rows if row in expected] != expected:
                            raise RuntimeError("Missing LinuxSystem recovery checkpoints")
                    if args.user and not args.block_error:
                        checkpoints = [
                            ("initial", "PASS LinuxUser healthy, captured identity and seeded three databases"),
                            ("database", "PASS LinuxUser new boot, original keys and three SQLite markers recovered, quick_check passed"),
                            ("record", "PASS LinuxUser incomplete identity refused on cold boot, record unchanged"),
                        ]
                        step, result = checkpoints[phase - 1]
                        expected = ["offline disk verified", "begin LinuxUser " + step, result, target]
                        if not cut_id and phase == 1:
                            expected[2:2] = [
                                "PASS LinuxUser linked lock, empty-store rekey and five mismatched maintenance actions refused, verified repair healthy",
                                "PASS LinuxUser orphan WAL refused, missing audit key not regenerated, changed installation root refused",
                                "PASS LinuxUser launcher replay and policy conflict verified, changed identity refused, original keys and three markers verified on reinstall",
                                "PASS LinuxUser writer exited after anonymous header, no visible snapshot, identity and three databases verified on reinstall"]
                        if [row for row in rows if row in expected] != expected:
                            raise RuntimeError("Missing LinuxUser recovery checkpoints")
                    if args.block_error:
                        start = "begin LinuxUser initial" if args.user else "begin LinuxSystem initial"
                        recovered = ("PASS recovered identity and three SQLite markers after remount" if args.user else
                                     "PASS recovered identity and registered Git root after remount")
                        expected = ["offline disk verified", start,
                                    "PASS isolated ext4 on guest tmpfs",
                                    "PASS database block write failed and uninstall stopped",
                                    "PASS restore block write failed and reinstall stopped before publication",
                                    "PASS recovery snapshot and installation record unchanged after remount",
                                    recovered,
                                    "PASS record block write failed and uninstall stopped",
                                    "PASS refused incomplete identity after remount, record unchanged", "DONE"]
                        if args.user:
                            expected[3:3] = [
                                "PASS publish CleanPlatformData uninstall.user_data_failed exit=66",
                                "PASS publish block write failed and uninstall stopped",
                                "PASS original database files unchanged after remount, no recovery snapshot",
                                "PASS original identity and three SQLite markers verified before and after reinstall"]
                        else:
                            expected.insert(expected.index(recovered),
                                            "PASS stale running plan refused after reinstall, service healthy and journal unchanged")
                        if [row for row in rows if row in expected] != expected:
                            raise RuntimeError("Missing or unexpected fault checkpoints")
                        check_fixture("serial.log")
                    elif cut_id and phase < 3:
                        if (rows[-1] != target or rows.count(target) != 1 or "offline disk verified" not in rows
                                or "reboot: Power down" in text):
                            raise RuntimeError("Unexpected power checkpoint")
                        cut()
                    elif phase < 3:
                        check_fixture("serial.log")
                    break
            else:
                raise TimeoutError("No verified checkpoint")
        except BaseException:
            if not stopped():
                print("Guest has not shut down", flush=True)
            raise
        if not stopped():
            raise RuntimeError("Guest did not power off")
        if cut_id and phase < 3:
            print("PASS hard power cut at", target.split()[1], flush=True)
        else:
            print("PASS guest shutdown", phase, flush=True)
        serial.rename(directory/f"boot-{phase}.log")
    if args.docker_targets:
        print("PASS isolated Docker target guest stopped after orderly shutdown")
        return
    if args.block_error:
        count = "four" if args.user else "three"
        print(f"PASS {count} block errors on guest RAM disk, orderly shutdown, fixture stopped")
        return
    kind = "hard power cuts" if cut_id else "orderly restarts"
    print(f"PASS verified both {kind} across three distinct boots; fixture stopped")


if __name__ == "__main__":
    main()
