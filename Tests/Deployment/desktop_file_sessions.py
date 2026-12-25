"""Bridge linux_user_stateless_acceptance.sh ZIP SHA false --desktop-files to Windows.

Build RelaxKonOS.WindowPreviews.Tests in Release. Call drive(stdin, stdout,
password_callback) on the authenticated SSH command (no PTY, bounded channel
timeout, separate stderr). Check its exit status afterwards. Session tokens
remain on Linux. Only three read commands and synthetic payloads cross the pipe.
"""
import base64
from pathlib import Path
import re
import subprocess
from threading import Timer


def check_window(remote_in, remote_out, folder, phase):
    project = Path(__file__).resolve().parents[1] / "Client/RelaxKonOS.WindowPreviews.Tests"
    runner = project / "bin/Release/net10.0/RelaxKonOS.WindowPreviews.Tests.dll"
    with subprocess.Popen(["dotnet", str(runner), "--native-file-session"],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8") as window:
        timer = Timer(75, window.kill)
        timer.start()
        try:
            window.stdin.write(f"{folder}\n{phase}\n")
            window.stdin.flush()
            passed = False
            for line in window.stdout:
                command = line.strip()
                if command in ("READ list", "READ image", "READ text"):
                    remote_in.write(command[5:] + "\n")
                    remote_in.flush()
                    response = remote_out.readline().strip()
                    if not response.startswith("BYTES ") or len(response) > 65536:
                        raise ValueError("Missing file response")
                    base64.b64decode(response[6:], validate=True)
                    window.stdin.write(response[6:] + "\n")
                    window.stdin.flush()
                elif command == "PASS native file session":
                    passed = True
            if window.wait(timeout=5) or not passed:
                raise RuntimeError("Native desktop checks failed")
        finally:
            timer.cancel()
            if window.poll() is None:
                window.kill()


def drive(remote_in, remote_out, password_callback):
    phases = iter(["first", "fresh"])
    phase = folder = None
    complete = False
    for line in remote_out:
        if line.strip() == "Ready for private PAM input":
            if phase is not None:
                raise RuntimeError("Duplicate PAM prompt")
            phase = next(phases)
            remote_in.write(password_callback() + "\n")
            remote_in.flush()
        elif line.startswith("DESKTOP "):
            _, path, step = line.split()
            if step != phase or (folder and folder != path) or not re.fullmatch(
                    r"/var/tmp/rk-user-check\.[A-Za-z0-9]{8}/home/native", path):
                raise ValueError("Unexpected session")
            folder = path
            check_window(remote_in, remote_out, folder, phase)
            print("PASS Windows native directory, SVG and both editors", phase, flush=True)
            remote_in.write("done\n")
            remote_in.flush()
            phase = None
            complete = step == "fresh"
        elif line.strip() == "PASS desktop sessions across purge" and complete:
            print(line.strip(), flush=True)
            return
    raise RuntimeError("Incomplete Linux installation or file checks")
