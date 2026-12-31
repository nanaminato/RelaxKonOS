"""Run only against a disposable WindowsSystem VM with the private Nginx fixture staged."""
import argparse
import base64
import hashlib
import http.client
import ipaddress
from pathlib import Path
import re
import socket
import ssl
import subprocess

STAGES = ("initial", "moved", "alternate", "restored")
HOSTS = ("first.example.test", "second.example.test", "fallback.example.test")
PORTS = (18280, 18281)


def check_routes(address, stage, pins):
    if len(pins) != 3 or len(set(pins)) != 3 or not all(re.fullmatch('[0-9a-f]{64}', pin) for pin in pins):
        raise ValueError("Expected three distinct administrator-supplied SHA-256 pins")
    selected = int(stage != "initial")
    for host in HOSTS:
        for port in PORTS:
            active = host == HOSTS[selected] and port == PORTS[selected]
            expected = pins[2 if stage == "alternate" else 1] if active else pins[0]
            # Each SNI handshake must present the exact ephemeral, self-signed
            # leaf pinned by the authenticated SSH session before sending HTTP.
            context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
            context.check_hostname = False
            context.verify_mode = ssl.CERT_NONE
            with socket.create_connection((address, port), timeout=4) as raw:
                if raw.getsockname()[0] == address:
                    raise RuntimeError("Run the peer on a different host")
                with context.wrap_socket(raw, server_hostname=host) as stream:
                    if hashlib.sha256(stream.getpeercert(binary_form=True)).hexdigest() != expected:
                        raise RuntimeError("Wrong SNI certificate")
                    stream.sendall(f"GET /relaxkonos-probe HTTP/1.0\r\nHost: {host}\r\nConnection: close\r\n\r\n".encode())
                    with http.client.HTTPResponse(stream) as response:
                        response.begin()
                        if response.status != 200 or response.read(32) != (b"site" if active else b"fallback"):
                            raise RuntimeError("Wrong route or response")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ssh-config", required=True)
    parser.add_argument("--ssh-host", required=True)
    parser.add_argument("--address", type=ipaddress.IPv4Address, required=True)
    parser.add_argument("--staging-name", required=True, help="Direct child of the remote account's TEMP")
    parser.add_argument("--installation-id", required=True)
    parser.add_argument("--confirm-machine-changes", required=True, action="store_true")
    args = parser.parse_args()
    if (not re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9_.-]*', args.ssh_host)
            or not re.fullmatch(r'rk-nginx[A-Za-z0-9-]+', args.staging_name)
            or not re.fullmatch(r'rki-[0-9a-f]{32}', args.installation_id)
            or not any(args.address in ipaddress.ip_network(net) for net in ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"))):
        parser.error("Select an explicit private VM and staging directory")
    checks = []
    for name in ("WindowsSmbServiceAcceptance.ps1", "WindowsNativeNginxAcceptance.ps1"):
        digest = hashlib.sha256(Path(__file__).with_name(name).read_bytes()).hexdigest()
        checks.append(f"if ((Get-FileHash -LiteralPath (Join-Path $root '{name}')).Hash -ine '{digest}') {{throw 'Script mismatch'}}")
    command = f"""
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$root=Join-Path $env:TEMP '{args.staging_name}'
if ((Get-Item -LiteralPath $root).Attributes -band [IO.FileAttributes]::ReparsePoint) {{throw 'Unexpected link'}}
{chr(10).join(checks)}
& "$root/WindowsSmbServiceAcceptance.ps1" -ExpectedInstallationId '{args.installation_id}' -ConfirmMachineChanges -ExerciseManagement -ExerciseNativeNginxWrites -ExerciseNativeNginxTls -NativeNginxArchive "$root/nginx-1.30.6.zip" -NativeNginxPrivateAddress '{args.address}' -VerifyNativeNginxPeer
"""
    ssh = ["ssh", "-F", args.ssh_config, "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes",
           "-o", "ConnectTimeout=8", args.ssh_host, "pwsh", "-NoProfile", "-NonInteractive", "-OutputFormat", "Text",
           "-EncodedCommand", base64.b64encode(command.encode("utf-16le")).decode()]
    checked = 0
    with subprocess.Popen(ssh, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          text=True, encoding="utf-8", errors="replace") as proc:
        try:
            for line in proc.stdout:
                if line.startswith("PEER "):
                    _, stage, *pins = line.split()
                    if checked >= len(STAGES) or stage != STAGES[checked]:
                        raise ValueError("Unexpected Nginx stage")
                    check_routes(str(args.address), stage, pins)
                    proc.stdin.write(f"checked {stage}\n")
                    proc.stdin.flush()
                    checked += 1
                    print(f"PASS peer {stage}, six direct private TLS routes, pinned leaves and bodies", flush=True)
                elif line.startswith("PASS ") or "Exception:" in line or line.startswith("Line |"):
                    print(line.strip(), flush=True)
        finally:
            # EOF releases the guest's stage barrier, allowing its own cleanup.
            proc.stdin.close()
        if proc.wait() or checked != len(STAGES):
            raise RuntimeError(f"Windows Nginx acceptance failed after {checked} peer checks")
    print("PASS WindowsSystem native private Nginx acceptance")


if __name__ == "__main__":
    main()
