"""Check handoff runner isolation without contacting an Android device."""
from contextlib import redirect_stdout
from io import StringIO
from types import SimpleNamespace
from unittest.mock import patch

from linux_uninstall_clients import android_target


def target(device, *, hardware=True, package=None, model="SM-X510", user="0", kind="certificate"):
    name = package or "app.relaxkonos.mobile.statelesscheck" + (".tablet" if hardware else "")
    instrumentation = name + ".test/androidx.test.runner.AndroidJUnitRunner"
    responses = {"ro.kernel.qemu": "0" if hardware else "1", "ro.product.model": model,
                 "get-current-user": user, "instrumentation": f"instrumentation:{instrumentation} (target={name})"}

    def run(command, **_):
        return SimpleNamespace(returncode=0, stdout=responses[command[-1]].encode())

    with patch("linux_uninstall_clients.subprocess.run", run), redirect_stdout(StringIO()):
        return android_target(device, kind)


def main():
    adb, _, runner, flags = target(7)
    assert adb == ["adb", "-t", "7"] and ".tablet.test/" in runner
    assert flags == ["--user", "0", "-e", "tabletReview", "true"]
    adb, _, runner, flags = target("emulator-5596", hardware=False)
    assert adb == ["adb", "-s", "emulator-5596"] and ".tablet" not in runner and not flags
    for device, options in [(0, {}), (True, {}), ("7", {}), ("emulator-5596", {}), (7, {"hardware": False}),
                            (7, {"user": "10"}), (7, {"model": "other"}), (7, {"kind": "backup"}),
                            (7, {"package": "app.relaxkonos.mobile"}),
                            (7, {"package": "app.relaxkonos.mobile.statelesscheck"})]:
        try:
            target(device, **options)
        except RuntimeError:
            continue
        raise AssertionError("Non-isolated test target accepted")
    print("PASS uninstall handoff transport, model, owner, TLS case and APK isolation")


if __name__ == "__main__":
    main()
