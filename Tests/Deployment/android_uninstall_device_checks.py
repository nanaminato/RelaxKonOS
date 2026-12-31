"""Check handoff runner isolation without contacting an Android device."""
from concurrent.futures import ThreadPoolExecutor
from contextlib import ExitStack, redirect_stdout
from io import BytesIO, StringIO
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
from unittest.mock import patch

from android_system_handoff import record_fixture
from linux_uninstall_clients import android_client, android_target, reserve_tablet
from tablet_session_switch import TabletSessionCheck


def target(device, *, hardware=True, package=None, model="SM-X510", user="0", kind="certificate"):
    name = package or "app.relaxkonos.mobile.statelesscheck" + (".tablet" if hardware else "")
    instrumentation = name + ".test/androidx.test.runner.AndroidJUnitRunner"
    responses = {"ro.kernel.qemu": "0" if hardware else "1", "ro.product.model": model,
                 "get-current-user": user, "instrumentation": f"instrumentation:{instrumentation} (target={name})"}

    def run(command, **_):
        return SimpleNamespace(returncode=0, stdout=responses[command[-1]].encode())

    with patch("linux_uninstall_clients.subprocess.run", run), redirect_stdout(StringIO()):
        return android_target(device, kind)


def check_joint_session():
    # A second fixture must never open the channel before both verified identities are present.
    check = TabletSessionCheck(7)
    commands = []
    sent = []

    def android(*args):
        commands.append(args)
        return "55600" if args[0] == "forward" else ""

    steps = BytesIO(b"LINUX\nREVOKED\nWINDOWS\nRECONNECTED\nDONE\n")
    with patch("tablet_session_switch.reserve_tablet"), patch("tablet_session_switch.android_target", return_value=([], android, "runner", [])), \
            patch("tablet_session_switch.instrument", return_value=(steps, sent.append, lambda: None)), \
            redirect_stdout(StringIO()) as output, ThreadPoolExecutor(2) as pool:
        win = pool.submit(check.windows, 5012, b"win", b"pin2 ids2", b"private-two")
        assert check.windows_ready.wait(2) and not commands
        pool.submit(check.linux, 5011, b"pin1 ids1", b"private-one").result(3)
        win.result(3)
    check.assert_passed()
    assert check.first is None and check.second is None and "private-one" not in output.getvalue()
    assert sent == [b"5011 rktest pin1 ids1 private-one\n", b"5012 win pin2 ids2 private-two\n"]
    assert commands[-3:] == [("reverse", "--remove", "tcp:5012"), ("reverse", "--remove", "tcp:5011"),
                             ("forward", "--remove", "tcp:55600")]
    print("PASS dual-host barrier, private order and scoped transport cleanup")

    check = TabletSessionCheck(7)
    with patch.object(check, "_check", side_effect=RuntimeError("private-one")), \
            redirect_stdout(StringIO()) as output, ThreadPoolExecutor(2) as pool:
        win = pool.submit(check.windows, 5012, b"win", b"pin2 ids2", b"private-two")
        pool.submit(check.linux, 5011, b"pin1 ids1", b"private-one").result(3)
        win.result(3)
    assert check.first is None and check.second is None and "private-one" not in output.getvalue()
    try:
        check.assert_passed()
    except RuntimeError as error:
        assert str(error) == "Tablet session verification failed"
    else:
        raise AssertionError("Tablet failure was lost")
    print("PASS failed tablet check releases desktop teardowns and remains a failure")


def check_tablet_relay(kind, case, wire):
    commands = []
    sent = []

    def android(*args):
        commands.append(args)
        return "55600" if args[0] == "forward" else ""

    args = target(7, kind=kind + "-tablet")
    with patch("linux_uninstall_clients.android_target", return_value=(args[0], android, *args[2:])) as select, \
            patch("linux_uninstall_clients.instrument", return_value=(None, sent.append, None)) as launch, ExitStack() as stack:
        android_client(stack, 7, 5011, b"pin records", b"private", kind)
        select.assert_called_once_with(7, kind + "-tablet")
        suffix = "UninstallHandoffReviewTest" if kind in ("proxy", "tunnel") else "HandoffReviewTest#linuxSystem"
        assert launch.call_args.args[5].endswith(case + suffix)
        assert sent == [wire]
    assert commands[1:] == [("reverse", "--no-rebind", "tcp:5011", "tcp:5011"),
                            ("reverse", "--remove", "tcp:5011"), ("forward", "--remove", "tcp:55600")]
    print("PASS tablet", case, "Linux TLS relay, private framing and scoped cleanup")


def check_windows_records():
    prefix = "MOBILE 5011 rkbook123456789abc "
    pin = "A" * 64
    owner, a, b = (f"00000000-0000-0000-0000-{i:012d}" for i in range(3))
    for kind, ids in (("backup-batch", a + "," + b), ("proxy", a),
                      ("tunnel-definition", b), ("tunnel-profile", owner)):
        target(7, kind="windows-" + kind)
        row = prefix + pin + " " + owner + " " + ids
        assert record_fixture(row, kind, True)[2:] == (pin, owner, ids)
        plain = prefix + owner + " " + ids
        assert record_fixture(plain, kind, False)[2:] == ("", owner, ids)
        for invalid in (plain, row.replace(pin, pin.lower()), row.replace("5011", "65536"), row + " extra",
                        row.removesuffix(ids) + (a + "," + a if kind == "backup-batch" else a if ids == owner else owner)):
            try:
                record_fixture(invalid, kind, True)
            except RuntimeError:
                continue
            raise AssertionError("Malformed tablet record selection accepted")
    print("PASS Windows tablet pin, target scope, ordered backup IDs and isolated APK checks")


def check_exclusive_tablet():
    with TemporaryDirectory() as directory:
        with ExitStack() as first:
            reserve_tablet(first, Path(directory))
            with ExitStack() as second:
                try:
                    reserve_tablet(second, Path(directory))
                except RuntimeError as error:
                    assert "exclusive handoff" in str(error)
                else:
                    raise AssertionError("Concurrent instrumentation could interrupt the first handoff")
        with ExitStack() as released:
            reserve_tablet(released, Path(directory))
    print("PASS physical tablet exclusive reservation and release")


def main():
    check_windows_records()
    check_exclusive_tablet()
    for kind in ("deployment", "volume"):
        check_tablet_relay(kind, "Catalog", b"5011 rktest pin records private\n")
    for kind in ("proxy", "tunnel"):
        check_tablet_relay(kind, kind.title(), b"5011 rktest pin records private\n")
    check_joint_session()
    check_tablet_relay("compose", "Compose", b"5011 pin records private\n")
    check_tablet_relay("backup", "Backup", b"5011 rktest pin records private\n")
    adb, _, runner, flags = target(7)
    assert adb == ["adb", "-t", "7"] and ".tablet.test/" in runner
    assert flags == ["--user", "0", "-e", "tabletReview", "true"]
    for kind in ("guardian-recovery", "deployment-recovery", "docker-alert", "frpc-alert"):
        recovery = target(7, kind=kind)
        assert (recovery[0], recovery[2], recovery[3]) == (adb, runner, flags)
    nginx = target(7, kind="nginx")
    assert (nginx[0], nginx[2], nginx[3]) == (adb, runner, flags)
    adb, _, runner, flags = target("emulator-5596", hardware=False)
    assert adb == ["adb", "-s", "emulator-5596"] and ".tablet" not in runner and not flags
    for device, options in [(0, {}), (True, {}), ("7", {}), ("emulator-5596", {}), (7, {"hardware": False}),
                            (7, {"user": "10", "kind": "docker-alert"}), (7, {"user": "10", "kind": "frpc-alert"}),
                            (7, {"user": "10", "kind": "guardian-recovery"}),
                            (7, {"user": "10", "kind": "deployment-recovery"}),
                            (7, {"user": "10"}), (7, {"user": "10", "kind": "nginx"}), (7, {"model": "other"}), (7, {"kind": "backup"}), (7, {"kind": "compose"}),
                            (7, {"kind": "proxy"}), (7, {"kind": "tunnel"}), (7, {"package": "app.relaxkonos.mobile"}),
                            (7, {"package": "app.relaxkonos.mobile.statelesscheck"})]:
        try:
            target(device, **options)
        except RuntimeError:
            continue
        raise AssertionError("Non-isolated test target accepted")
    print("PASS uninstall handoff transport, model, owner, TLS case and APK isolation")


if __name__ == "__main__":
    main()
