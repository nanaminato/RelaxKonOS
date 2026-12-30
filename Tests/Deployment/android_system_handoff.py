"""Run isolated WindowsSystem backup, proxy, certificate, Compose, Nginx or tunnel handoffs from Android or a remote desktop test.

Uses a pinned SSH alias and a temporary APK pair in a read-only test AVD or dedicated tablet.
Neither test credentials nor live authorization codes belong in argv or logs.
"""
import argparse
import base64
from contextlib import ExitStack
import hashlib
import http.client
from pathlib import Path
import queue
import re
import secrets
import socket
import ssl
import subprocess
import threading
import time


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


GUID = r"[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}"


def record_fixture(ready, kind, tablet):
    batch = kind == "backup-batch"
    fields = r"MOBILE ([0-9]{4,5}) (rkbook[0-9a-f]{12}) "
    if tablet:
        fields += r"([A-F0-9]{64}) "
    ids = GUID + ("," + GUID if batch else "")
    match = re.fullmatch(fields + "(" + GUID + ") (" + ids + ")", ready)
    require(match is not None, "Invalid record handoff fixture")
    remote, user, *pins, owner, record = match.groups()
    pin = pins[0] if tablet else ""
    require(1024 <= int(remote) <= 65535 and len(set(record.split(","))) == (2 if batch else 1),
            "Invalid handoff port or repeated selection")
    if kind not in ("backup", "backup-batch"):
        require((owner == record) == (kind == "tunnel-profile"), "Unexpected handoff target type")
    return remote, user, pin, owner, record


def validate_compose(approval, projects):
    names = projects.split(",")
    code = ",".join("cps-" + hashlib.sha256(name.encode()).hexdigest()[:32] + "-[0-9a-f]{64}" for name in names)
    require(re.fullmatch(code + " " + code, approval) and
            len(set(approval.replace(",", " ").split())) == 2 * len(names), "Invalid Compose grants")


def validate_backup(approval, record):
    names = record.split(",")
    require(1 <= len(names) <= 2 and len(set(names)) == len(names) and
            all(re.fullmatch(GUID, name) for name in names), "Invalid backup selection")
    plans = ",".join(["uplan-[0-9a-f]{32}"] * len(names))
    codes = ",".join("bdf-" + name.replace("-", "") + "-[0-9a-f]{64}" for name in names)
    require(re.fullmatch(plans + " " + codes, approval) and
            len(set(approval.split()[0].split(","))) == len(names), "Invalid backup grants")


def validate_certificates(approval, record):
    leaves = record.split(",")
    require(len(set(leaves)) == len(leaves) == 2 and all(
        re.fullmatch("[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}", key) for key in leaves), "Invalid leaf targets")
    codes = ",".join("crt-" + key.replace("-", "") + "-[a-f0-9]{64}" for key in leaves)
    require(re.fullmatch("uplan-[a-f0-9]{32},uplan-[a-f0-9]{32} " + codes + " " + codes, approval)
            and len(set(approval.replace(",", " ").split())) == 6, "Invalid certificate approvals")


CERTIFICATE_BATCH_CHECKS = ("pinned Kestrel replacement", "remote certificate batch ordered",
                            "prior session and client revoked certificates blocked", "final directory drift refused",
                            "removed two certificates in order", "both certificate receipts verified",
                            "same identity reinstall", "online deletion by exact review followed by clean purge")


def backup_checks(batch):
    checks = ("sealed backup removed at stage six", "same identity, receipt and source",
              "isolated fixture handoff and confirmed purge")
    return checks + (("accepted ordered client backup approvals", "two ordered backup receipts") if batch else ())


def compose_checks(batch, desktop):
    checks = ("nested Compose directory",
              "remote desktop returned ordered Compose grants" if desktop else "Android queried image inventory",
              "simulated project volume blocked", "authenticated Compose review",
              "custom Compose sibling blocked", "same-identity reinstall refused replay")
    return checks + (("duplicate project and revoked final grant", "removed both Compose sources in order",
                      "replay of either Compose grant refused") if batch else ("stage 6 removed one Compose source",))


INBOUND_STAGE = "PASS WindowsSystem stage six selected only the reviewed inbound ID"
INBOUND_RECEIPT = "PASS WindowsSystem inbound same identity, sibling, replay refusal and scoped receipt"


def inbound_evidence(line, approved):
    # The platform plan and the per-record authorization are different plans.
    # Match the latter to the client's selection before dropping both identifiers.
    message, _, plan = line.rpartition(" ")
    if message not in (INBOUND_STAGE, INBOUND_RECEIPT):
        return None
    require(approved and re.fullmatch(r"uplan-[0-9a-f]{32}", plan), "Malformed inbound plan evidence")
    require(message != INBOUND_RECEIPT or plan == approved, "Unexpected inbound receipt")
    return message


def run(args, *, session_check=None):
    desktop = args.desktop
    cert_batch = args.kind == "certificate-batch"
    batch = cert_batch or args.kind in ("compose-batch", "backup-batch")
    require(args.confirm_machine_changes and
            (batch and Path(desktop).is_file() and Path(desktop).name == "RelaxKonOS.WindowPreviews.Tests.dll"
             if desktop else args.tablet_transport is not None or re.fullmatch(r"emulator-[0-9]+", args.device))
            and re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9_-]*", args.host)
            and re.fullmatch(r"[0-9]{1,6}", args.release)
            and re.fullmatch("[0-9a-fA-F]{64}", args.sha256), "Invalid isolated test configuration")
    ssh = ["ssh", "-F", args.ssh_config, "-o", "StrictHostKeyChecking=yes", "-o", "BatchMode=yes",
           "-o", "ConnectTimeout=10", "-o", "ExitOnForwardFailure=yes", "-T"]

    tablet_records = args.tablet_transport is not None and args.kind in (
        "backup-batch", "proxy", "tunnel-profile", "tunnel-definition")
    if not desktop:
        from linux_uninstall_clients import android_target, reserve_tablet
        endpoint = args.tablet_transport if args.tablet_transport is not None else args.device
        adb, android, instrumentation, extras = android_target(endpoint, "windows-" + args.kind if tablet_records else args.kind)

    backup_case = args.kind in ("backup", "backup-batch")
    proxy_case = args.kind == "proxy"
    inbound_case = args.kind in ("inbound", "principal", "subscription", "draft", "retire", "retire-uninstall")
    nginx_case = args.kind == "nginx"
    tls_case = nginx_case or inbound_case or cert_batch or args.kind == "certificate"
    compose_case = args.kind in ("compose", "compose-batch")
    retirement = args.kind == "retire"
    deferred = args.kind == "retire-uninstall"
    scenario = ("-ExerciseNginxAndroidOnly" if nginx_case else
                "-ExerciseInboundAndroidOnly -RetirementHandoff" if deferred else
                "-ExerciseInboundAndroidOnly -InboundRetirement" if retirement else
                "-ExerciseInboundAndroidOnly -InboundDraft" if args.kind == "draft" else
                "-ExerciseInboundAndroidOnly -InboundSubscription" if args.kind == "subscription" else
                "-ExerciseInboundAndroidOnly -InboundPrincipal" if args.kind == "principal" else
                "-ExerciseInboundAndroidOnly" if inbound_case else
                "-ExerciseCertificateAndroidOnly" if tls_case else "-ExerciseComposeAndroidOnly" if compose_case else
                "-ExerciseBackupAndroidOnly" if backup_case else "-ExerciseProxyAndroidOnly" if proxy_case else
                "-ExerciseTunnelAndroid " + args.kind.split("-")[1])
    if cert_batch:
        scenario = "-ExerciseCertificateRemoteBatchOnly"
    elif batch and backup_case:
        scenario = "-ExerciseBackupRemoteBatchOnly"
    elif batch:
        scenario = "-ExerciseComposeRemoteDesktopBatchOnly" if desktop else "-ExerciseComposeAndroidBatchOnly"
    if tablet_records:
        scenario += " -TabletRecords"
    pinned = tls_case or tablet_records
    test = Path(__file__).with_name("WindowsStatelessAcceptance.ps1")
    digest = hashlib.sha256(test.read_bytes()).hexdigest()
    # The caller uploads the package, extracts it into bundle and verifies the tree on the test VM.
    script = r"""
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$root='C:\rkVERSION'
if((Get-FileHash "$root\WindowsStatelessAcceptance.ps1").Hash -ne 'SCRIPT' -or
   (Get-FileHash "$root\serverVERSION.zip").Hash -ne 'ARCHIVE' -or
   (Get-Item -LiteralPath $root).Attributes -band [IO.FileAttributes]::ReparsePoint -or
   (Get-ChildItem -LiteralPath $root -Recurse -Force -Attributes ReparsePoint)){throw 'Staging changed'}
try {
    & "$root\WindowsStatelessAcceptance.ps1" -Mode windowsSystem -Bundle "$root\bundle" SCENARIO -ConfirmMachineChanges
} catch {
    foreach ($line in $_.ScriptStackTrace.Split([char]10)) {
        if ($line -match '\.ps1:.*?([0-9]+)\s*$') { [Console]::WriteLine("FIXTURE FRAME " + $Matches[1]) }
    }
    [Console]::WriteLine("FIXTURE ERROR " + $_.InvocationInfo.ScriptLineNumber)
    exit 1
}
""".replace("VERSION", args.release).replace("SCRIPT", digest).replace("ARCHIVE", args.sha256).replace("SCENARIO", scenario)
    if pinned:
        helper = hashlib.sha256(test.with_name("WindowsCertificateFixtureClient.ps1").read_bytes()).hexdigest()
        script = script.replace("try {", r"""if ((Get-FileHash -LiteralPath "$root\WindowsCertificateFixtureClient.ps1").Hash -ne 'HELPER') {throw 'HTTPS fixture changed'}
try {""".replace("HELPER", helper), 1)
    encoded = base64.b64encode(script.encode("utf-16le")).decode("ascii")
    with ExitStack() as stack:
        if not desktop and args.tablet_transport is not None:
            reserve_tablet(stack)

        def child(command):
            p = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)

            def stop():
                if p.poll() is None:
                    p.stdin.close()
                    try:
                        p.wait(timeout=20 if p is vm else 1)
                    except subprocess.TimeoutExpired:
                        p.terminate()
                        p.wait(timeout=10)

            stack.callback(stop)
            return p

        vm = child(ssh + [args.host, "pwsh", "-NoProfile", "-NonInteractive", "-OutputFormat", "Text", "-EncodedCommand", encoded])
        events = queue.Queue()

        def capture():
            for raw in vm.stdout:
                events.put(raw.decode("ascii", "replace").strip())
            events.put(None)

        threading.Thread(target=capture, daemon=True).start()
        passed = set()

        approved_inbound = None

        def until(marker):
            deadline = time.monotonic() + 420
            while True:
                line = events.get(timeout=max(1, deadline - time.monotonic()))
                if line is None:
                    require(not marker and vm.wait(timeout=10) == 0, "Windows fixture ended prematurely")
                    return
                if marker and line.startswith(marker):
                    return line
                if re.fullmatch("FIXTURE FRAME [0-9]+", line):
                    print(line, flush=True)
                if re.fullmatch("FIXTURE ERROR [0-9]+", line):
                    raise RuntimeError(line)
                if approved_inbound:
                    safe = inbound_evidence(line, approved_inbound)
                    if safe:
                        passed.add(safe)
                        print(safe, flush=True)
                        continue
                if re.fullmatch(r"PASS (?:WindowsSystem|Windows Android retirement) [A-Za-z0-9 ,.-]+", line) and not re.search("ngx-|uplan-|inr-|inc-|inp-|ins-|ind-|crt-|cps-|bdf-|tpf-|tdf-|sub-|prf-", line):
                    print(line, flush=True)
                    passed.add(line)

        def send(value):
            vm.stdin.write((value + "\n").encode("ascii"))
            vm.stdin.flush()

        password = "Aa1!" + secrets.token_hex(30)
        send(password)
        ready = until("MOBILE ")
        if tls_case:
            target_pattern = args.kind + ":1" if retirement or deferred else "[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}"
            if cert_batch:
                target_pattern += "," + target_pattern
            require(re.fullmatch(r"MOBILE [0-9]{4,5} rkbook[0-9a-f]{12} [A-F0-9]{64} " + target_pattern, ready),
                    "Invalid TLS handoff fixture")
            _, remote, user, owner, record = ready.split()
            pin = owner
        elif compose_case:
            projects = "second,retired" if batch else "retired"
            require(re.fullmatch(r"MOBILE [0-9]{4,5} rkbook[0-9a-f]{12} " + projects, ready), "Invalid Compose target")
            _, remote, user, _ = ready.split()
            print("PASS WindowsSystem fresh Compose fixture ready", flush=True)
        else:
            remote, user, pin, owner, record = record_fixture(ready, args.kind, tablet_records)
            print("PASS WindowsSystem fresh fixture ready and prior control session closed", flush=True)

        with socket.socket() as temp:
            temp.bind(("127.0.0.1", 0))
            port = temp.getsockname()[1]
        tunnel = child(ssh + ["-N", "-L", f"127.0.0.1:{port}:127.0.0.1:{remote}", args.host])
        for _ in range(30):
            require(tunnel.poll() is None, "SSH listener failed")
            if pinned:
                # The VM reports the exact leaf digest over the pinned SSH channel.
                context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
                context.check_hostname = False
                context.verify_mode = ssl.CERT_NONE
                check = http.client.HTTPSConnection("127.0.0.1", port, timeout=3, context=context)
            else:
                check = http.client.HTTPConnection("127.0.0.1", port, timeout=3)
            try:
                if pinned:
                    check.connect()
                    require(hashlib.sha256(check.sock.getpeercert(True)).hexdigest().upper() == pin, "Unexpected TLS leaf")
                check.request("GET", "/healthz")
                if check.getresponse().status == 200:
                    break
            except OSError:
                pass
            finally:
                check.close()
            time.sleep(.5)
        else:
            raise RuntimeError("No health response")

        if session_check is not None:
            require(cert_batch and desktop, "Expected the desktop certificate pair")
            session_check.windows(port, user.encode(), f"{owner} {record}".encode(), password.encode())

        if desktop:
            from linux_uninstall_clients import desktop_client
            if cert_batch:
                stream, notify, finish = desktop_client(stack, desktop, port, f"{owner} {record}".encode(),
                                                        password.encode(), "certificate", account=user.encode())
            else:
                target = f"{user} {owner} {record}" if backup_case else f"{user} {projects}"
                stream, notify, finish = desktop_client(stack, desktop, port, target.encode(), password.encode(),
                                                        "backup" if backup_case else "compose")
            for expected in ("LOGIN", "INVENTORY", "REVOKED"):
                require(stream.readline(100).strip() == expected.encode(), "Desktop failed at " + expected)
                print("PASS remote desktop " + expected, flush=True)
            approval = stream.readline(487 if cert_batch else 410).decode("ascii").strip()
            if cert_batch:
                validate_certificates(approval, record)
            elif backup_case:
                validate_backup(approval, record)
            else:
                validate_compose(approval, projects)
            send(approval)
            require(until("MOBILE ") == "MOBILE REMOVED", "Expected offline removal")
            notify(b"REMOVED\n")
            require(stream.readline(64).strip() == b"CLOSED", "Desktop did not retire grants")
            send("CLOSED")
            finish()
            print("PASS remote desktop closed both grants after shutdown", flush=True)
            until(None)
            checks = CERTIFICATE_BATCH_CHECKS if cert_batch else backup_checks(True) if backup_case else compose_checks(True, True)
            require(all(any(prefix in line for line in passed) for prefix in checks),
                    "Missing Windows desktop evidence")
            if session_check is not None:
                session_check.assert_passed()
            return

        if pinned:
            android("reverse", "--no-rebind", f"tcp:{port}", f"tcp:{port}")
            stack.callback(android, "reverse", "--remove", f"tcp:{port}")
            print("PASS WindowsSystem pinned TLS leaf and private Android loopback", flush=True)
        name = ("rk-nginx-" if nginx_case else "rk-inbound-" if inbound_case else "rk-certificate-" if tls_case else "rk-compose-" if compose_case else "rk-backup-" if backup_case else "rk-proxy-" if proxy_case else "rk-tunnel-") + secrets.token_hex(16)
        local = android("forward", "tcp:0", "localabstract:" + name)
        require(local.isdigit(), "Invalid ADB pipe")
        stack.callback(android, "forward", "--remove", "tcp:" + local)
        if nginx_case:
            case = "app.relaxkonos.mobile.ui.manage.websites.NginxRetentionHandoffTest#windowsSystem"
            pipe = "nginxPipe"
        elif inbound_case:
            case = "app.relaxkonos.mobile.ui.manage.proxyserver.InboundHandoffReviewTest#windowsSystem"
            pipe = "inboundPipe"
        elif tls_case:
            case = "app.relaxkonos.mobile.ui.manage.certificates.CertificateHandoffReviewTest#windowsSystem"
            pipe = "certificatePipe"
        elif compose_case:
            case = "app.relaxkonos.mobile.ui.manage.docker.ComposeHandoffReviewTest#windowsSystem"
            pipe = "windowsComposePipe"
        elif backup_case:
            case = "app.relaxkonos.mobile.ui.manage.deployments.BackupHandoffReviewTest#windowsSystem"
            pipe = "backupPipe"
        elif proxy_case:
            case = "app.relaxkonos.mobile.ui.manage.proxy.ProxyUninstallHandoffReviewTest#system"
            pipe = "proxyPipe"
        else:
            case = "app.relaxkonos.mobile.ui.manage.tunnels.TunnelUninstallHandoffReviewTest#system"
            pipe = "tunnelPipe"
        runner = child(adb + ["shell", "am", "instrument", "-w", "-r", *extras, "-e", "class", case,
                             "-e", pipe, name, instrumentation])
        for _ in range(100):
            if runner.poll() is not None:
                raise RuntimeError("Mobile runner exited before connecting")
            sock = socket.create_connection(("127.0.0.1", int(local)), 3)
            stream = sock.makefile("rb")
            try:
                if stream.readline(128).strip() == name.encode("ascii"):
                    break
            except OSError:
                pass
            stream.close()
            sock.close()
            time.sleep(.2)
        else:
            raise RuntimeError("Could not verify the Android test socket")
        stack.callback(sock.close)
        stack.callback(stream.close)
        sock.settimeout(160 if pinned else 90)
        target = f"{user} {projects}" if compose_case else f"{user} {owner} {record}"
        if tablet_records:
            target = f"{user} {pin} {owner} {record}"
        sock.sendall(f"{port} {target} {password}\n".encode("ascii"))
        for expected in ("LOGIN", "INVENTORY", "CANCELLED" if retirement else "REVOKED"):
            if stream.readline(100).strip() != expected.encode("ascii"):
                if pinned or backup_case:
                    # Instrumentation can include UI content. Report only test line numbers.
                    report = runner.communicate(timeout=20)[0]
                    frames = re.findall(rb"(?:NginxRetentionHandoffTest|(?:Inbound|Certificate|Backup|ProxyUninstall|TunnelUninstall)HandoffReviewTest)\.kt:(\d+)", report)
                    print(args.kind.title(), "test frames", [int(line) for line in frames[:6]], flush=True)
                raise RuntimeError("Android step failed: " + expected)
            print("PASS Android " + expected, flush=True)
        approval = stream.readline(487 if cert_batch else 410 if batch else 190 if backup_case else 487 if proxy_case else 244 if tls_case else 242).decode("ascii").strip()
        if not compose_case:
            suffix = record.replace("-", "") + "-[0-9a-f]{64}"
        if retirement:
            require(re.fullmatch("uplan-[0-9a-f]{32} uplan-[0-9a-f]{32}", approval) and len(set(approval.split())) == 2,
                    "Invalid retirement plans")
        elif deferred:
            require(re.fullmatch(r"uplan-([0-9a-f]{32}) inr-(?!\1)[0-9a-f]{32}-[0-9a-f]{64} inr-\1-[0-9a-f]{64}", approval),
                    "Invalid deferred retirement reply")
        elif cert_batch:
            validate_certificates(approval, record)
        elif tls_case:
            code = ("ngx-" if nginx_case else "ind-" if args.kind == "draft" else "ins-" if args.kind == "subscription" else "inp-" if args.kind == "principal" else "inc-" if inbound_case else "crt-") + suffix
            require(re.fullmatch("uplan-[0-9a-f]{32} " + code + " " + code, approval) and len(set(approval.split())) == 3,
                    "Invalid TLS handoff approvals")
            if inbound_case:
                approved_inbound = approval.split()[0]
        elif compose_case:
            validate_compose(approval, projects)
        elif backup_case:
            validate_backup(approval, record)
        elif proxy_case:
            pair = ["sub-" + suffix, "prf-" + owner.replace("-", "") + "-[0-9a-f]{64}"]
            pattern = " ".join(["uplan-[a-f0-9]{32}"] * 2 + pair * 2)
            require(re.fullmatch(pattern, approval) and len(set(approval.split())) == 6, "Invalid proxy approvals")
        else:
            code = ("tpf-" if owner == record else "tdf-") + suffix
            require(re.fullmatch(GUID + " " + code + " " + code, approval) and len(set(approval.split())) == 3,
                    "Invalid tunnel grant")
        send(approval)
        if not retirement:
            require(until("MOBILE ") == "MOBILE REMOVED", "Expected offline removal")
            sock.sendall(b"REMOVED\n")
            require(stream.readline(64).strip() == b"CLOSED", "Android did not retire grant")
            send("CLOSED")
        report = runner.communicate(timeout=25)[0].replace(b"\r", b"")
        require(runner.returncode == 0 and b"OK (1 test)" in report and b"INSTRUMENTATION_CODE: -1" in report
                and b"FAILURES" not in report, "Android instrumentation failed")
        print("PASS Android confirmed retirement in the workspace, 1 instrumentation test" if retirement else
              "PASS Android controller closed handoff after shutdown, 1 instrumentation test", flush=True)
        until(None)
        if args.kind == "draft":
            require(any("inbound draft receipt, revision advanced" in line for line in passed),
                    "Missing draft receipt")
        if args.kind == "subscription":
            require(any("inbound subscription receipt kept sibling" in line for line in passed),
                    "Missing subscription receipt")
        if args.kind == "principal":
            require(any("inbound principal receipt kept both credentials" in line for line in passed),
                    "Missing principal receipt")
        checks = (("Android Nginx cancelled, revoked first grant and superseded previous selection",
                   "Android cleared displayed Nginx authorization after offline removal",
                   "only approved retained Nginx tree removed by stage six",
                   "Nginx removal receipt retained after reinstall, cancelled plan absent, spent code refused and final purge complete") if nginx_case else
                  ("empty configuration still blocked purge before retirement",
                   "Android retirement superseded previous selection and revoked first code",
                   "cancelled retirement blocked before stop and exact stage six target committed",
                   "Android retirement dialog cleared after shutdown",
                   "spent retirement grant rejected after reinstall",
                   "cancelled plan absent, confirmed receipt present and save returned original operation after reinstall",
                   "disposed isolated inbound fixtures through product retirement and final platform purge") if deferred else
                  ("empty configuration still blocked purge before retirement",
                   "client cancelled first review then confirmed a distinct retirement plan",
                   "cancelled plan absent, confirmed receipt present and save returned original operation after reinstall",
                   "disposed isolated inbound fixtures through product retirement and final platform purge") if retirement else
                  ("inbound online delete", "Android inbound manager revoked and superseded codes blocked",
                   "stage six selected only the reviewed inbound ID", "inbound same identity, sibling, replay refusal",
                   "disposed isolated inbound fixtures") if inbound_case else
                  CERTIFICATE_BATCH_CHECKS if cert_batch else
                  ("pinned Kestrel replacement", "Android certificate manager revoked and superseded codes blocked",
                   "stage 6 removed only selected Kestrel leaf", "same identity reinstall, bootstrap TLS, replay refused",
                   "online deletion by exact review followed by clean purge") if tls_case else
                  compose_checks(batch, False) if compose_case else
                  backup_checks(batch) if backup_case else
                  ("both revoked Android codes and incomplete purge blocked before stop",
                   "Android orphan then profile removed at stage six with ordered audits",
                   "same identity, both receipts and neighbour verified after reinstall, replay refused",
                   "isolated proxy cleanup and confirmed purge") if proxy_case else
                  ("revoked Android code and incomplete purge blocked before stop",
                   "Android " + args.kind.split("-")[1] + " removed at stage six, retained ciphertext unchanged",
                   "same identity, receipt and neighbour verified after reinstall, replay refused",
                   "isolated tunnel cleanup and confirmed purge"))
        require(all(any(prefix in item for item in passed) for prefix in checks), "Missing Windows execution evidence")
    print("PASS temporary ADB and SSH forwarding closed")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--desktop", help="Desktop preview runner DLL for compose-batch, certificate-batch or backup-batch")
    source.add_argument("--device")
    source.add_argument("--tablet-transport", type=int, help="Dedicated SM-X510 for pinned Nginx, certificate, inbound, backup-batch, proxy and tunnel reviews")
    for option in ("host", "ssh-config", "release", "sha256"):
        parser.add_argument("--" + option, required=True)
    parser.add_argument("--kind", required=True, choices=("backup", "backup-batch", "proxy", "compose", "compose-batch", "nginx", "certificate", "certificate-batch", "inbound", "principal", "subscription", "draft", "retire", "retire-uninstall", "tunnel-definition", "tunnel-profile"))
    parser.add_argument("--confirm-machine-changes", action="store_true")
    run(parser.parse_args())
