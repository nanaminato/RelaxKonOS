"""Drive --compose-android or --compose-desktop through the operator's SSH session."""
from contextlib import ExitStack
import hashlib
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


def android_client(stack, device, port, project, password):
    adb = ["adb", "-s", device]
    package = "app.relaxkonos.mobile.statelesscheck"
    runner = package + ".test/androidx.test.runner.AndroidJUnitRunner"

    def android(*args):
        result = subprocess.run(adb + list(args), capture_output=True, timeout=20)
        require(result.returncode == 0, "ADB command failed")
        return result.stdout.decode().strip()

    require(android("shell", "getprop", "ro.kernel.qemu") == "1" and
            runner in android("shell", "pm", "list", "instrumentation"), "Use the isolated emulator APK pair")
    name = "rk-compose-" + secrets.token_hex(16)
    local = android("forward", "tcp:0", "localabstract:" + name)
    require(local.isdigit() and 1024 <= int(local) <= 65535, "No Android control socket")
    stack.callback(android, "forward", "--remove", "tcp:" + local)
    case = "app.relaxkonos.mobile.ui.manage.docker.ComposeHandoffReviewTest"
    process = subprocess.Popen(adb + ["shell", "am", "instrument", "-w", "-r", "-e", "class", case,
                                 "-e", "composePipe", name, runner], stdout=subprocess.PIPE, stderr=subprocess.STDOUT)

    finished = False
    def stop():
        if finished:
            return
        try:
            report = process.communicate(timeout=6)[0]
            # A UI failure can include the complete text tree. Emit only test line numbers.
            frames = re.findall(rb"ComposeHandoffReviewTest\.kt:(\d+)", report)
            if frames:
                print("FAIL Android test frames", [int(line) for line in frames[:5]], flush=True)
        except subprocess.TimeoutExpired:
            try:
                android("shell", "am", "force-stop", package)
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
    sock.settimeout(90)
    sock.sendall(str(port).encode() + b" " + project + b" " + password + b"\n")

    def finish():
        nonlocal finished
        report = process.communicate(timeout=20)[0].replace(b"\r", b"")
        finished = True
        require(process.returncode == 0 and b"OK (1 test)" in report and b"INSTRUMENTATION_CODE: -1" in report
                and b"FAILURES" not in report, "Mobile instrumentation failed")
    return stream, sock.sendall, finish


def desktop_client(stack, assembly, port, project, password):
    require(Path(assembly).name == "RelaxKonOS.WindowPreviews.Tests.dll" and Path(assembly).is_file(),
            "Missing desktop preview runner")
    process = subprocess.Popen(["dotnet", str(assembly), "--compose-uninstall-handoff", "http://127.0.0.1:" + str(port)],
                               stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, bufsize=0)
    timeout = threading.Timer(160, process.kill)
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

    send(project + b"\n" + password + b"\n")
    return process.stdout, send, finish


def exercise(ssh, root, boot, *, device=None, desktop=None):
    """boot is the running isolated boot future. The caller owns its private root."""
    require((device is None) != (desktop is None), "Select a single client")
    stage = "android" if device else "desktop"
    require(re.fullmatch(r"/var/tmp/rk-nginx-clients\.[a-zA-Z0-9]+", root)
            and (desktop or re.fullmatch(r"emulator-[0-9]+", device)), "Invalid fixture configuration")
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
            info = wait_for("login", 220)
            require(info.st_uid == directory.st_uid and stat.S_IMODE(info.st_mode) == 0o600, "Unsafe login file")
            with sftp.open(root + "/login", "rb") as login:
                payload = login.read(128)
            sftp.remove(root + "/login")
            require(re.fullmatch(rb"[a-zA-Z0-9_-]{43} rkhttp[a-f0-9]{32}", payload), "Invalid login file")
            password, project = payload.split()
            relay = stack.enter_context(socketserver.ThreadingTCPServer(("127.0.0.1", 0), stream_handler(ssh, root)))
            relay.daemon_threads = True
            threading.Thread(target=relay.serve_forever, daemon=True).start()
            stack.callback(relay.shutdown)
            client = android_client if device else desktop_client
            stream, send, finish = client(stack, device or desktop, relay.server_address[1], project, password)
            for expected in ("LOGIN", "INVENTORY", "REVOKED"):
                require(stream.readline(100).strip() == expected.encode(), stage + " failed at " + expected)
                print("PASS", stage, "LinuxSystem Compose", expected, flush=True)
            pair = stream.readline(216).strip()
            prefix = b"cps-" + hashlib.sha256(project).hexdigest()[:32].encode() + b"-"
            codes = pair.split(b" ")
            require(len(set(codes)) == len(codes) == 2 and all(re.fullmatch(prefix + b"[a-f0-9]{64}", c) for c in codes),
                    "Invalid project approval")
            with sftp.open(root + "/pending", "wx") as pending:
                pending.chmod(0o600)
                pending.write(pair)
            sftp.rename(root + "/pending", root + "/" + stage)
            wait_for(stage + ".verified", 15)
            sftp.remove(root + "/" + stage)
            wait_for("removed", 100)
            send(b"REMOVED\n")
            require(stream.readline(64).strip() == b"CLOSED", "Grant remained visible after removal")
            with sftp.open(root + "/closed", "wx"):
                pass
            finish()
            print("PASS", stage, "held second grant through stage 6 and reported uncertain revoke after shutdown")
        except Exception:
            with sftp.open(root + "/abort", "wx"):
                pass
            raise
    print("PASS temporary client transport and SSH loopback relay closed")
