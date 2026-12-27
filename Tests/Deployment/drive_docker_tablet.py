"""Drive the opt-in Docker inventory test using an already authenticated SSH channel and USB."""
import re
import secrets
import subprocess


def exercise(adb, transport, address, send, output):
    package = "app.relaxkonos.mobile.statelesscheck"
    target = "app.relaxkonos.mobile.ui.manage.docker.DockerInventoryHandoffTest"

    def shell(command, data=None, timeout=12):
        return subprocess.run([str(adb), "-t", str(transport), "shell", "-T", command],
                              input=data, capture_output=True, check=True, timeout=timeout).stdout

    if shell("getprop ro.product.model").strip() != b"SM-X510":
        raise RuntimeError("Expected the acceptance tablet")
    ticket = secrets.token_hex(32)
    send(ticket + "\n")
    scenario_arg = ""
    for line in output:
        if line.strip() == "Tablet archive":
            scenario_arg = "-e dockerTabletArchive true "
        project = re.fullmatch(r"Tablet project (rktablet[0-9a-f]{24})", line.strip())
        if project:
            scenario_arg = "-e dockerTabletProject " + project.group(1) + " "
        match = re.fullmatch(r"Tablet endpoint (\d+) ([0-9a-f]{64}) (\d+ \d+ \d+ \d+)", line.strip())
        if match:
            break
    else:
        raise RuntimeError("Missing isolated endpoint")
    port, pin, numbers = match.groups()
    if not re.fullmatch(r"[0-9.]+", address):
        raise ValueError("Invalid host")
    counts = numbers.replace(" ", ",")
    print("PASS isolated endpoint ready, CLI counts", counts, flush=True)
    shell(f"run-as {package} sh -c 'umask 077; mkdir -p files; set -C; cat > files/docker-handoff'",
          ticket.encode())
    try:
        result = shell(f"am instrument --user 0 -w -e class {target} -e dockerTabletEndpoint https://{address}:{port} "
                       f"-e dockerTabletPin {pin} -e dockerTabletCounts {counts} "
                       f"{scenario_arg}{package}.test/androidx.test.runner.AndroidJUnitRunner", timeout=115)
        if b"OK (1 test)" not in result:
            for row in result.decode(errors="replace").splitlines():
                # Only report the exception class and our source locations.
                detail = re.search(r"(?:[\w.]+(?:Exception|Error)\b|DockerInventoryHandoffTest\.kt:\d+)", row)
                if detail:
                    print(detail.group(), flush=True)
            raise RuntimeError("Tablet verification failed")
        print("PASS physical tablet: inventory, preview, Compose display, denial, logout", flush=True)
    finally:
        shell(f"run-as {package} rm -f files/docker-handoff")
