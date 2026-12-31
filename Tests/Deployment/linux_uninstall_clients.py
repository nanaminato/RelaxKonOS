"""Drive one Linux system uninstall handoff through the operator's SSH session."""
from contextlib import ExitStack
import hashlib
import os
from pathlib import Path
import re
import runpy
import secrets
import socket
import socketserver
import stat
import subprocess
import threading
import time


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def reserve_tablet(stack, directory=None):
    # A second am instrument for the same package kills the first test, even on a
    # different ADB transport. Use a kernel lock, released if the runner dies.
    root = directory or Path(__file__).resolve().parents[2] / "artifacts" / "android-handoff"
    root.mkdir(parents=True, exist_ok=True)
    handle = stack.enter_context((root / "physical-tablet.lock").open("a+b"))
    try:
        if os.name == "nt":
            import msvcrt
            handle.seek(0)
            msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
        else:
            import fcntl
            fcntl.flock(handle.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
    except OSError as error:
        raise RuntimeError("Cannot reserve the tablet for an exclusive handoff") from error


def android_target(device, kind):
    tablet = type(device) is int
    if tablet:
        require(device > 0 and kind in ("certificate", "certificate-batch", "compose-tablet", "backup-tablet",
                                        "deployment-tablet", "volume-tablet", "proxy-tablet", "tunnel-tablet",
                                        "guardian-recovery", "deployment-recovery", "docker-alert", "frpc-alert",
                                        "windows-backup-batch", "windows-proxy", "windows-tunnel-profile", "windows-tunnel-definition",
                                        "nginx", "inbound", "principal", "subscription",
                                        "draft", "retire", "retire-uninstall"), "Invalid tablet handoff")
    else:
        require(isinstance(device, str) and re.fullmatch(r"emulator-[0-9]+", device), "Invalid emulator")
    adb = ["adb", "-t" if tablet else "-s", str(device)]
    package = "app.relaxkonos.mobile.statelesscheck" + (".tablet" if tablet else "")
    runner = package + ".test/androidx.test.runner.AndroidJUnitRunner"

    def android(*args):
        result = subprocess.run(adb + list(args), capture_output=True, timeout=20)
        require(result.returncode == 0, "ADB command failed")
        return result.stdout.decode().strip()

    if tablet:
        require(android("shell", "getprop", "ro.kernel.qemu") == "0" and
                android("shell", "getprop", "ro.product.model") == "SM-X510" and
                android("shell", "am", "get-current-user") == "0", "Expected dedicated SM-X510 owner session")
    else:
        require(android("shell", "getprop", "ro.kernel.qemu") == "1", "Expected disposable emulator")
    require(f"instrumentation:{runner} (target={package})" in
            android("shell", "pm", "list", "instrumentation").splitlines(), "Install the isolated debug APK pair first")
    if tablet:
        print("PASS dedicated SM-X510 owner session and isolated tablet APK pair", flush=True)
    return adb, android, runner, ["--user", "0", "-e", "tabletReview", "true"] if tablet else []


def android_client(stack, device, port, target, password, kind):
    tablet_relay = type(device) is int and kind in ("compose", "backup", "deployment", "volume", "proxy", "tunnel")
    adb, android, runner, extras = android_target(device, kind + "-tablet" if tablet_relay else kind)
    name = "rk-" + ("inbound" if kind in ("principal", "subscription", "draft", "retire", "retire-uninstall") else kind) + "-" + secrets.token_hex(16)
    local = android("forward", "tcp:0", "localabstract:" + name)
    require(local.isdigit() and 1024 <= int(local) <= 65535, "No Android control socket")
    stack.callback(android, "forward", "--remove", "tcp:" + local)
    if tablet_relay or kind in ("nginx", "certificate", "inbound", "principal", "subscription", "draft", "retire", "retire-uninstall"):
        android("reverse", "--no-rebind", f"tcp:{port}", f"tcp:{port}")
        stack.callback(android, "reverse", "--remove", f"tcp:{port}")
    if kind in ("certificate", "inbound", "principal", "subscription", "draft", "retire", "retire-uninstall"):
        case = ("app.relaxkonos.mobile.ui.manage.proxyserver.InboundHandoffReviewTest#linuxSystem" if kind in ("inbound", "principal", "subscription", "draft", "retire", "retire-uninstall")
                else "app.relaxkonos.mobile.ui.manage.certificates.CertificateHandoffReviewTest#linuxSystem")
        pipe = ("inbound" if kind in ("principal", "subscription", "draft", "retire", "retire-uninstall") else kind) + "Pipe"
        target = b"rktest " + target
    elif kind == "nginx":
        case = "app.relaxkonos.mobile.ui.manage.websites.NginxRetentionHandoffTest#linuxSystem"
        pipe = "nginxPipe"
        target = b"rktest " + target
    elif kind == "proxy":
        case = "app.relaxkonos.mobile.ui.manage.proxy.ProxyUninstallHandoffReviewTest"
        pipe = "proxyPipe"
        target = b"rktest " + target
    elif kind == "tunnel":
        case = "app.relaxkonos.mobile.ui.manage.tunnels.TunnelUninstallHandoffReviewTest"
        pipe = "tunnelPipe"
        target = b"rktest " + target
    elif kind in ("deployment", "volume"):
        case = "app.relaxkonos.mobile.ui.manage.deployments.CatalogHandoffReviewTest#linuxSystem"
        pipe = "deploymentPipe"
        target = b"rktest " + target
    elif kind == "backup":
        case = "app.relaxkonos.mobile.ui.manage.deployments.BackupHandoffReviewTest#linuxSystem"
        pipe = "linuxBackupPipe"
        target = b"rktest " + target
    else:
        case = "app.relaxkonos.mobile.ui.manage.docker.ComposeHandoffReviewTest#linuxSystem"
        pipe = "composePipe"
    timeout = 160 if tablet_relay or kind in ("nginx", "certificate", "inbound", "principal", "subscription", "draft", "retire", "retire-uninstall") else 90
    stream, send, finish = instrument(stack, adb, android, runner, extras, case, pipe, name, local, timeout)
    send(str(port).encode() + b" " + target + b" " + password + b"\n")
    return stream, send, finish


def instrument(stack, adb, android, runner, extras, case, pipe, name, local, timeout):
    process = subprocess.Popen(adb + ["shell", "am", "instrument", "-w", "-r", *extras, "-e", "class", case,
                                 "-e", pipe, name, runner], stdout=subprocess.PIPE, stderr=subprocess.STDOUT)

    def report_frames(report):
        # A UI failure can include the complete text tree. Emit only source line numbers.
        frames = re.findall(rb"((?:Catalog|Backup|Compose|Certificate|Inbound|ProxyUninstall|TunnelUninstall)HandoffReviewTest|NginxRetentionHandoffTest|TunnelsViewModel|CrossHostSessionTest)\.kt:(\d+)", report)
        if frames:
            print("FAIL Android test frames", [(name.decode("ascii"), int(line)) for name, line in frames[:6]], flush=True)

    finished = False
    def stop():
        if finished:
            return
        try:
            report = process.communicate(timeout=6)[0]
            report_frames(report)
        except subprocess.TimeoutExpired:
            try:
                android("shell", "am", "force-stop", "--user", "0", runner.split(".test/")[0])
            finally:
                process.kill()
                process.wait(10)
    stack.callback(stop)
    for _ in range(100):
        require(process.poll() is None, "Instrumentation exited before connecting")
        sock = socket.create_connection(("127.0.0.1", int(local)), 3)
        stream = sock.makefile("rb")
        try:
            if stream.readline(128).strip() == name.encode():
                break
        except OSError:
            pass
        stream.close()
        sock.close()
        time.sleep(.2)
    else:
        raise RuntimeError("Missing private Android test socket")
    stack.callback(sock.close)
    stack.callback(stream.close)
    sock.settimeout(timeout)

    def finish():
        nonlocal finished
        report = process.communicate(timeout=20)[0].replace(b"\r", b"")
        finished = True
        if not (process.returncode == 0 and b"OK (1 test)" in report and b"INSTRUMENTATION_CODE: -1" in report
                and b"FAILURES" not in report):
            report_frames(report)
            raise RuntimeError("Mobile instrumentation failed")
    return stream, sock.sendall, finish


def desktop_client(stack, assembly, port, target, password, kind, *, account=b"rktest"):
    require(Path(assembly).name == "RelaxKonOS.WindowPreviews.Tests.dll" and Path(assembly).is_file(),
            "Missing desktop preview runner")
    scenario = {"nginx": "--linux-nginx-uninstall-handoff", "volume": "--linux-retained-volume", "deployment": "--linux-deployment-uninstall-handoff", "backup": "--remote-backup-uninstall-handoff", "bookmark": "--linux-bookmark-uninstall-handoff",
                "history": "--linux-history-uninstall-handoff", "certificate": "--remote-certificate-uninstall-handoff",
                "inbound": "--linux-inbound-uninstall-handoff",
                "principal": "--linux-inbound-uninstall-handoff",
                "subscription": "--linux-inbound-uninstall-handoff",
                "retire": "--linux-inbound-uninstall-handoff",
                "retire-uninstall": "--linux-inbound-uninstall-handoff",
                "draft": "--linux-inbound-uninstall-handoff",
                "proxy": "--linux-proxy-uninstall-handoff", "compose": "--compose-uninstall-handoff"}[kind]
    scheme = "https" if kind in ("nginx", "certificate", "inbound", "principal", "subscription", "draft", "retire", "retire-uninstall") else "http"
    process = subprocess.Popen(["dotnet", str(assembly), scenario, scheme + "://127.0.0.1:" + str(port)],
                               stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, bufsize=0)
    timeout = threading.Timer(240 if kind == "certificate" else 160, process.kill)
    timeout.daemon = True
    timeout.start()

    def stop():
        timeout.cancel()
        if process.poll() is None:
            process.kill()
            process.wait(10)
        process.stdin.close()
        process.stdout.close()
        if process.returncode:
            print("FAIL desktop fixture exit", process.returncode, flush=True)

    stack.callback(stop)
    def send(data):
        require(process.stdin.write(data) == len(data), "Incomplete desktop input")

    def finish():
        require(process.wait(15) == 0, "Desktop handoff failed")

    if kind in ("nginx", "certificate", "inbound", "principal", "subscription", "draft", "retire", "retire-uninstall"):
        send(account + b"\n" + password + b"\n" + target.replace(b" ", b"\n") + b"\n")
    else:
        send(target + b"\n" + password + b"\n")
    return process.stdout, send, finish


def exercise(ssh, root, boot, *, kind, device=None, desktop=None, tablet_transport=None, session_check=None, receipt_desktop=None):
    """boot is the running isolated boot future. The caller owns its private root."""
    require(kind in ("nginx", "compose", "deployment", "volume", "backup", "proxy", "certificate", "inbound", "principal", "subscription", "draft", "retire", "retire-uninstall") or (kind == "tunnel" and (device is not None or tablet_transport is not None))
            or (kind in ("bookmark", "history") and desktop is not None), "Missing handoff type")
    if tablet_transport is not None:
        require(device is None and type(tablet_transport) is int and tablet_transport > 0, "Invalid tablet selection")
        device = tablet_transport
    else:
        require(device is None or isinstance(device, str), "Use tablet_transport for physical hardware")
    if receipt_desktop is not None:
        require(kind == "nginx" and device is not None, "Nginx Android approval required")
    require((device is None) != (desktop is None), "Select a single client")
    stage = "android" if device is not None else "desktop"
    require(re.fullmatch(r"/var/tmp/rk-nginx-clients\.[a-zA-Z0-9]+", root)
            and (desktop is not None or tablet_transport is not None or re.fullmatch(r"emulator-[0-9]+", device)), "Invalid fixture configuration")
    stream_handler = runpy.run_path(str(Path(__file__).parents[1]/"Server"/"drive_nginx_handoff.py"))["stream_handler"]
    with ssh.open_sftp() as sftp, ExitStack() as stack:
        directory = sftp.lstat(root)
        require(stat.S_ISDIR(directory.st_mode) and stat.S_IMODE(directory.st_mode) == 0o700, "Unsafe handoff root")

        def wait_for(leaf, seconds):
            until = time.monotonic() + seconds
            while not boot.done() and time.monotonic() < until:
                try:
                    info = sftp.lstat(root + "/" + leaf)
                    require(stat.S_ISREG(info.st_mode), "Unexpected handoff type")
                    return info
                except FileNotFoundError:
                    time.sleep(.25)
            raise RuntimeError("Missing fixture marker " + leaf)

        try:
            if tablet_transport is not None:
                reserve_tablet(stack)
            info = wait_for("login", 220)
            require(info.st_uid == directory.st_uid and stat.S_IMODE(info.st_mode) == 0o600, "Unsafe login file")
            with sftp.open(root + "/login", "rb") as login:
                limit = {"compose": 187 if tablet_transport else 128, "backup": 220 if tablet_transport else 155,
                         "certificate": 183, "proxy": 183, "tunnel": 183}.get(kind, 146)
                payload = login.read(limit)
            sftp.remove(root + "/login")
            identifier = rb"[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}"
            pattern = identifier + b" " + identifier if kind in ("backup", "tunnel", "proxy") else rb"rkhttp[a-f0-9]{32}"
            if kind == "backup":
                pattern = (rb"[A-F0-9]{64} " + pattern + b"," + identifier if tablet_transport
                           else pattern + b"(?:," + identifier + b")?")
            elif kind in ("proxy", "tunnel") and tablet_transport:
                pattern = rb"[A-F0-9]{64} " + pattern
            elif kind == "certificate":
                pattern = rb"[A-F0-9]{64} " + identifier + b"(?:," + identifier + b")?"
            elif kind in ("nginx", "inbound", "principal", "subscription", "draft", "retire", "retire-uninstall"):
                pattern = rb"[A-F0-9]{64} " + (kind.encode() + b":1" if kind in ("retire", "retire-uninstall") else identifier)
            elif kind in ("deployment", "volume"):
                pattern = (rb"[A-F0-9]{64} " if tablet_transport else b"") + identifier
            elif kind == "compose":
                pattern = (rb"[A-F0-9]{64} rkhttp[a-f0-9]{32},rkhttp[a-f0-9]{32}" if tablet_transport
                           else rb"rkhttp[a-f0-9]{32}(?:,rkhttp[a-f0-9]{32})?")
            elif kind == "bookmark":
                pattern = rb"browser\.bookmarks"
            elif kind == "history":
                pattern = rb"browser\.history"
            require(re.fullmatch(rb"[a-zA-Z0-9_-]{43} " + pattern, payload), "Invalid login file")
            password, target = payload.split(b" ", 1)
            if kind in ("compose", "backup") and tablet_transport:
                require(len(set(target.split()[-1].split(b","))) == 2, "Repeated tablet batch target")
            relay = stack.enter_context(socketserver.ThreadingTCPServer(("127.0.0.1", 0), stream_handler(ssh, root)))
            relay.daemon_threads = True
            threading.Thread(target=relay.serve_forever, daemon=True).start()
            stack.callback(relay.shutdown)
            if session_check is not None:
                require(kind == "certificate" and desktop and b"," in target, "Expected the desktop certificate pair")
                session_check.linux(relay.server_address[1], target, password)
            client = android_client if device else desktop_client
            login_target = b"rktest " + target if kind == "backup" and not device else target
            stream, send, finish = client(stack, device or desktop, relay.server_address[1], login_target, password, kind)
            for expected in ("LOGIN", "INVENTORY", "CANCELLED" if kind in ("retire", "volume") else "REVOKED"):
                require(stream.readline(100).strip() == expected.encode(), stage + " failed at " + expected)
                print("PASS", stage, "LinuxSystem", kind, expected, flush=True)
            pair = stream.readline({"backup": 284, "compose": 410, "proxy": 487, "tunnel": 242, "bookmark": 178, "history": 211, "certificate": 487, "nginx": 244, "inbound": 244, "principal": 244, "subscription": 244, "draft": 244, "retire-uninstall": 244}.get(kind, 216)).strip()
            if kind == "volume":
                require(re.fullmatch(rb"uplan-[0-9a-f]{32}", pair), "Missing confirmed volume plan")
            elif kind == "retire":
                require(re.fullmatch(rb"uplan-[0-9a-f]{32} uplan-[0-9a-f]{32}", pair) and len(set(pair.split())) == 2,
                        "Missing distinct retirement plans")
            elif kind == "retire-uninstall":
                require(re.fullmatch(rb"uplan-([0-9a-f]{32}) inr-(?!\1)[0-9a-f]{32}-[0-9a-f]{64} inr-\1-[0-9a-f]{64}", pair),
                        "Invalid retirement approval")
            elif kind == "certificate":
                names = target.split()[1].replace(b"-", b"").split(b",")
                plans = b",".join([b"uplan-[0-9a-f]{32}"] * len(names))
                codes = b",".join(b"crt-" + name + b"-[a-f0-9]{64}" for name in names)
                require(len(set(names)) == len(names) and re.fullmatch(plans + b" " + codes + b" " + codes, pair)
                        and len(set(pair.replace(b",", b" ").split())) == 3 * len(names), "Invalid certificate approvals")
            elif kind in ("nginx", "inbound", "principal", "subscription", "draft"):
                leaf = target.split()[1].replace(b"-", b"")
                code = {"nginx": b"ngx-", "inbound": b"inc-", "principal": b"inp-", "subscription": b"ins-", "draft": b"ind-"}[kind] + leaf + b"-[a-f0-9]{64}"
                require(re.fullmatch(b"uplan-[0-9a-f]{32} " + code + b" " + code, pair) and len(set(pair.split())) == 3,
                        "Invalid single-record grant")
            elif kind == "proxy":
                profile, orphan = target.split()[-2:]
                sub = b"sub-" + orphan.replace(b"-", b"") + b"-[a-f0-9]{64}"
                draft = b"prf-" + profile.replace(b"-", b"") + b"-[a-f0-9]{64}"
                pattern = b" ".join([b"uplan-[a-f0-9]{32}"] * 2 + [sub, draft] * 2)
                require(re.fullmatch(pattern, pair) and len(set(pair.split())) == 6, "Invalid proxy approval")
            elif kind == "tunnel":
                profile, record = target.split()[-2:]
                code = (b"tpf-" if profile == record else b"tdf-") + record.replace(b"-", b"") + b"-[a-f0-9]{64}"
                require(re.fullmatch(identifier + b" " + code + b" " + code, pair) and len(set(pair.split())) == 3,
                        "Invalid tunnel approval")
            elif kind == "history":
                require(re.fullmatch(rb"[a-f0-9]{32} uplan-[a-f0-9]{32}( hst-[a-f0-9]{64}){2}", pair)
                        and len(set(pair.split())) == 4, "Invalid history approval")
            elif kind == "bookmark":
                require(re.fullmatch(rb"uplan-[a-f0-9]{32}( bkm-[a-f0-9]{64}){2}", pair)
                        and len(set(pair.split())) == 3, "Invalid bookmark approval")
            elif kind == "deployment":
                require(re.fullmatch(b"uplan-[a-f0-9]{32} dpl-" + target.split()[-1].replace(b"-", b"") + b"-[a-f0-9]{64}", pair),
                        "Invalid retained deployment approval")
            elif kind == "backup":
                names = target.split()[-1].replace(b"-", b"").split(b",")
                plans = b",".join([b"uplan-[a-f0-9]{32}"] * len(names))
                codes = b",".join(b"bdf-" + name + b"-[a-f0-9]{64}" for name in names)
                require(len(set(names)) == len(names) and re.fullmatch(plans + b" " + codes, pair)
                        and len(set(pair.split()[0].split(b","))) == len(names), "Invalid backup approval")
            else:
                names = (target.split(b" ", 1)[1] if tablet_transport else target).split(b",")
                pattern = b",".join(b"cps-" + hashlib.sha256(name).hexdigest()[:32].encode() +
                                    b"-[a-f0-9]{64}" for name in names)
                codes = pair.replace(b",", b" ").split()
                require(len(set(names)) == len(names) and len(set(codes)) == 2 * len(names)
                        and re.fullmatch(pattern + b" " + pattern, pair), "Invalid project approval")
            with sftp.open(root + "/pending", "wx") as pending:
                pending.chmod(0o600)
                pending.write(pair)
            sftp.rename(root + "/pending", root + "/" + stage)
            wait_for(stage + ".verified", 15)
            sftp.remove(root + "/" + stage)
            if kind == "volume":
                finish()
                print("PASS", stage, "confirmed retained volume removal from the production workspace", flush=True)
                return
            if kind == "retire":
                finish()
                print("PASS", stage, "confirmed empty ledger retirement from the production workspace", flush=True)
                return
            wait_for("removed", 100)
            send(b"REMOVED\n")
            require(stream.readline(64).strip() == b"CLOSED", "Grant remained visible after removal")
            with sftp.open(root + "/closed", "wx"):
                pass
            finish()
            print("PASS", stage, "held second grant through stage 6 and reported uncertain revoke after shutdown")
            if receipt_desktop is not None:
                # Start a fresh desktop session against the replacement Core.
                # Bind the lookup to the ID and plan the tablet actually used.
                info = wait_for("login", 120)
                require(info.st_uid == directory.st_uid and stat.S_IMODE(info.st_mode) == 0o600,
                        "Unsafe receipt login file")
                with sftp.open(root + "/login", "rb") as login:
                    lookup = login.read(250)
                sftp.remove(root + "/login")
                expected = re.escape(target.split()[1] + b"|" + pair.split()[0] + b"|")
                require(re.fullmatch(rb"[a-zA-Z0-9_-]{43} [A-F0-9]{64} " + expected + rb"[A-F0-9]{64}", lookup),
                        "Wrong receipt target")
                secret, record = lookup.split(b" ", 1)
                reader, _, done = desktop_client(stack, receipt_desktop, relay.server_address[1],
                                                 record, secret, kind)
                require(reader.readline(64).strip() == b"LOGIN" and reader.readline(64).strip() == b"VERIFIED",
                        "Desktop receipt did not match")
                done()
                with sftp.open(root + "/pending", "wx") as pending:
                    pending.chmod(0o600)
                    pending.write(b"VERIFIED")
                sftp.rename(root + "/pending", root + "/desktop")
                wait_for("desktop.verified", 15)
                sftp.remove(root + "/desktop")
                print("PASS independent desktop session verified the Android plan, target and revision")
        except Exception:
            with sftp.open(root + "/abort", "wx"):
                pass
            raise
    print("PASS temporary client transport and SSH loopback relay closed")
    if session_check is not None:
        session_check.assert_passed()
