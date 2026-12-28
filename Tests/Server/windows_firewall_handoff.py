"""Exercise installed Windows firewall review and handoff. Use only with disposable systems."""
import argparse
import base64
import hashlib
import ipaddress
from pathlib import Path
import queue
import re
import secrets
import subprocess as sp
import threading
import time

APP = "app.relaxkonos.mobile.statelesscheck"
DESKTOP = Path("Tests/Client/RelaxKonOS.WindowPreviews.Tests/bin/Debug/net10.0/RelaxKonOS.WindowPreviews.Tests.dll")
TEST = "app.relaxkonos.mobile.ui.manage.firewall.WindowsFirewallHandoffTest"
SCRIPT = Path("Tests/Deployment/WindowsSmbServiceAcceptance.ps1")


def lines(proc):
    results = queue.Queue()

    def pump():
        for line in proc.stdout:
            results.put(line.decode(errors="replace").strip())
        results.put(None)

    threading.Thread(target=pump, daemon=True).start()
    return results


def wait_for(results, pattern, stage, seconds):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        try:
            line = results.get(timeout=max(0.1, deadline - time.monotonic()))
        except queue.Empty:
            break
        if line is None:
            break
        match = re.fullmatch(pattern, line)
        if match:
            return match.groups()
        if re.fullmatch(r"Failed at Windows firewall TLS handoff \(\w+\)", line):
            print(line)
    raise RuntimeError(stage)


def send(proc, *fields):
    proc.stdin.write(("\n".join(fields) + "\n").encode())
    proc.stdin.flush()


def run(args):
    host = ipaddress.IPv4Address(args.ip)
    if not host.is_private or host.is_loopback or host.is_unspecified or not 1024 <= args.port <= 65535:
        raise ValueError("Use a private LAN test host")
    if not (re.fullmatch("rki-[0-9a-f]{32}", args.installation) and
            re.fullmatch("[A-F0-9]{64}", args.pin) and re.fullmatch("emulator-[0-9]+", args.device) and
            re.fullmatch(r"C:\\[A-Za-z0-9_-]+", args.staging) and re.fullmatch("[a-zA-Z0-9.-]+", args.ssh_host)):
        raise ValueError("Unexpected test identifiers")
    endpoint = f"https://{host}:{args.port}"
    adb = ["adb", "-s", args.device]
    shell = [*adb, "shell", "-T"]
    private = f"run-as {APP} "
    if not DESKTOP.is_file() or not sp.check_output([*shell, private + "id"]).startswith(b"uid="):
        raise RuntimeError("Missing clients")
    sp.run([*shell, private + "sh -c 'test ! -e files/windows-firewall-input && "
            "test ! -e files/windows-firewall-ready && test ! -e files/windows-firewall-done'"], check=True, timeout=8)
    fixture = args.staging + "\\" + SCRIPT.name
    sha = hashlib.sha256(SCRIPT.read_bytes()).hexdigest()
    remote = f"""$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
if ((Get-FileHash -LiteralPath '{fixture}').Hash -ne '{sha}' -or
    !(Get-NetIPAddress -IPAddress '{host}' -ErrorAction SilentlyContinue)) {{throw 'Fixture mismatch'}}
& '{fixture}' -ExerciseFirewallHandoff -ConfirmMachineChanges -ExpectedInstallationId '{args.installation}'
"""
    ssh = ["ssh", "-F", args.config, "-T", "-o", "StrictHostKeyChecking=yes", "-o", "BatchMode=yes",
           "-o", "ConnectTimeout=10", args.ssh_host, "pwsh", "-NoProfile", "-NonInteractive",
           "-EncodedCommand", base64.b64encode(remote.encode("utf-16-le")).decode()]
    # Secrets only travel through stdin and a private file consumed immediately by the isolated test app.
    secret = "Aa1!" + base64.b64encode(secrets.token_bytes(42)).decode()
    pipes = dict(stdin=sp.PIPE, stdout=sp.PIPE, stderr=sp.STDOUT)
    vm = sp.Popen(ssh, **pipes)
    output = lines(vm)
    desktop = phone = None
    try:
        send(vm, secret)
        account, = wait_for(output, r"READY (rksmb[a-f0-9]{12})", "Windows fixture failed", 45)
        print("PASS temporary Windows fixture ready", flush=True)
        desktop = sp.Popen(["dotnet", str(DESKTOP), "--windows-firewall-live-handoff", endpoint], **pipes)
        messages = lines(desktop)
        send(desktop, args.pin, account, secret)
        old, digest, count = wait_for(messages, r"READY ([A-F0-9]{64}) ([A-F0-9]{64}) ([1-9][0-9]*)",
                                      "Desktop observation failed", 80)
        print(f"PASS desktop TLS, rules={count}, blocked rule and policy reviews", flush=True)
        payload = "\n".join([args.pin, account, secret, old, digest, count]) + "\n"
        sp.run([*shell, private + "sh -c 'umask 077; mkdir -p files; set -C; cat >files/windows-firewall-input'"],
               input=payload.encode(), timeout=8, check=True, stdout=sp.DEVNULL)
        phone = sp.Popen([*shell, "am", "instrument", "-w", "-e", "class", TEST, "-e",
                          "windowsFirewallEndpoint", endpoint, APP + ".test/androidx.test.runner.AndroidJUnitRunner"],
                         stdout=sp.PIPE, stderr=sp.STDOUT)
        for _ in range(90):
            if phone.poll() is not None:
                android_result(phone)
                raise RuntimeError("Android exited before takeover")
            if sp.run([*shell, private + "test -f files/windows-firewall-ready"], timeout=5).returncode == 0:
                break
            time.sleep(1)
        else:
            raise RuntimeError("Android takeover timed out")
        print("PASS Android matching ranges, stale revision rejected and fresh review withheld", flush=True)
        send(desktop, "handoff")
        wait_for(messages, r"PASS desktop retains matching read-only ranges after Android takeover, both reviews denied",
                 "Desktop revocation failed", 55)
        print("PASS original desktop controller still reads same ranges, both previews forbidden", flush=True)
        wait_for(messages, "PASS desktop regained control with new revision and retired old SDK",
                 "Desktop takeover failed", 45)
        sp.run([*shell, private + "touch files/windows-firewall-done"], timeout=5, check=True)
        android_result(phone)
        send(desktop, "complete")
        if desktop.wait(15):
            raise RuntimeError("Desktop logout failed")
        print("PASS desktop regained control, old SDK retired, Android reads same ranges but both previews forbidden")
    finally:
        try:
            if desktop is not None and desktop.poll() is None:
                desktop.stdin.close()
                try:
                    desktop.wait(10)
                except sp.TimeoutExpired:
                    desktop.terminate()
                    desktop.wait(10)
            if phone is not None and phone.poll() is None:
                sp.run([*shell, "am", "force-stop", APP], timeout=8, check=True)
            sp.run([*shell, private + "rm -f files/windows-firewall-input files/windows-firewall-ready files/windows-firewall-done"],
                   timeout=8, check=True)
        finally:
            if vm.poll() is None:
                send(vm, "done")
            wait_for(output, "PASS same Core process after direct TLS handoff", "Core check failed", 30)
            wait_for(output, "PASS removed temporary Windows account and profile", "Verify Windows cleanup", 35)
            if vm.wait(10):
                raise RuntimeError("Windows host failed")
            print("PASS Core unchanged, temporary Windows account and profile removed")


def android_result(proc):
    log = proc.communicate(timeout=55)[0].decode(errors="replace")
    if proc.returncode or "OK (1 test)" not in log:
        # No login, native contents, arbitrary exception text or instrumentation arguments in output.
        print("Android failed at", re.findall(r"\b\w+\.kt:\d+\b", log)[:8])
        raise RuntimeError("Android instrumentation failed")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for opt in ("config", "ssh-host", "installation", "staging", "ip", "pin", "device"):
        parser.add_argument("--" + opt, required=True)
    parser.add_argument("--port", type=int, required=True)
    run(parser.parse_args())
