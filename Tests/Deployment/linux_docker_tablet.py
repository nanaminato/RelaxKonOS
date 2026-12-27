"""Opt-in SM-X510 handover against the installed Core. Run through linux_system_authenticated.py."""
import hashlib
import hmac
from http.server import BaseHTTPRequestHandler, HTTPServer
import ipaddress
import json
from pathlib import Path
import re
import select
import ssl
import subprocess
import sys
import tempfile
import time
from collections import Counter


def verify(api, sign_in, use_session, address, peer):
    """Expose only inventory and an uncommitted engine review to one tablet for this run."""
    for value in (address, peer):
        ip = ipaddress.IPv4Address(value)
        if not any(ip in ipaddress.ip_network(block) for block in ("10.0.0.0/8", "192.168.0.0/16", "172.16.0.0/12")):
            raise ValueError("Use private LAN addresses")
    if address == peer:
        raise ValueError("Expected a separate tablet")
    # The operator delivers this random one-run value to the app via USB.
    # Neither the PAM password nor any actual session token goes to the device.
    ticket = sys.stdin.readline().strip()
    if not re.fullmatch("[a-f0-9]{64}", ticket):
        raise ValueError("Missing device ticket")
    inventory = "docker/inventory"
    review = "docker/engine-changes/review"
    restart = {"action": "restart", "stopActivationSocket": False}
    sequence = [(inventory, 200), (review, 200), (inventory, 200), (review, 403), (inventory, 403)]
    sessions = {}
    received = []
    failure = []

    def cli():
        return {kind: sorted(set(subprocess.check_output(["docker", *args], text=True, timeout=15).splitlines()))
                for kind, args in {"container": ["ps", "-aq", "--no-trunc"], "image": ["image", "ls", "-q", "--no-trunc"],
                                   "network": ["network", "ls", "-q", "--no-trunc"], "volume": ["volume", "ls", "-q"]}.items()}

    def logout(name):
        use_session(sessions[name])
        payload = {"refreshToken": sessions[name]["refreshToken"]}
        api("auth/logout", payload, expected=204)
        del sessions[name]
        api("auth/refresh", payload, expected=401)
        print("PASS refresh token revoked", name, flush=True)

    class TabletServer(HTTPServer):
        def get_request(self):
            sock, source = super().get_request()
            try:
                if source[0] != peer:
                    raise OSError("Unexpected peer")
                sock.settimeout(6)
                return tls.wrap_socket(sock, server_side=True), source
            except BaseException:
                sock.close()
                raise

        def handle_error(self, request, client_address):
            error = sys.exc_info()[1]
            detail = re.fullmatch(r"docker/[a-z/-]+ status [0-9]+, expected [0-9]+", str(error))
            failure.append(detail.group() if detail else type(error).__name__)

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_GET(self):
            self.deliver(inventory)

        def do_POST(self):
            self.deliver(review)

        def deliver(self, route):
            expected, status = sequence[len(received)]
            if (self.path != "/api/v1.0/" + route or route != expected
                    or not hmac.compare_digest(self.headers.get("Authorization", "").encode(), ("Bearer " + ticket).encode())
                    or "Transfer-Encoding" in self.headers):
                self.send_error(403)
                return
            payload = None
            if route == review:
                size = int(self.headers.get("Content-Length", "0"))
                if not 0 < size <= 512 or json.loads(self.rfile.read(size)) != restart:
                    self.send_error(400)
                    return
                payload = restart
            # Never forward arbitrary paths, headers, request bodies or apply calls.
            code, raw = api(route, payload, expected=status, return_wire=True)
            if route == inventory and code == 200:
                projection = json.loads(raw)
                assert projection["resources"]["summary"]["outcome"] == "complete"
                assert Counter(r["value"]["kind"].lower() for r in projection["resources"]["items"]) == Counter(counts)
            if route == review and code == 200:
                use_session(None)
                sessions["second"] = sign_in("Tablet acceptance successor")
                use_session(sessions["first"])
            if route == review and code == 403:
                logout("first")
            self.send_response(code)
            self.send_header("Cache-Control", "no-store")
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(raw)))
            self.end_headers()
            self.wfile.write(raw)
            received.append((route, code))
            print("PASS tablet", route, code, flush=True)

    with tempfile.TemporaryDirectory(prefix="rk-docker-tablet-") as private:
        cert, key = Path(private) / "server.pem", Path(private) / "server.key"
        subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
                        "-subj", "/CN=Tablet acceptance", "-addext", "basicConstraints=critical,CA:FALSE",
                        "-addext", "subjectAltName=IP:" + address, "-addext", "extendedKeyUsage=serverAuth",
                        "-out", cert, "-keyout", key], capture_output=True, check=True, timeout=15)
        fingerprint = hashlib.sha256(ssl.PEM_cert_to_DER_cert(cert.read_text())).hexdigest()
        tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        tls.load_cert_chain(cert, key)
        before = cli()
        counts = {kind: len(ids) for kind, ids in before.items()}
        with TabletServer((address, 0), Handler) as server:
            server.timeout = 1
            sessions["first"] = sign_in("Tablet inventory acceptance")
            try:
                use_session(sessions["first"])
                print("Tablet endpoint", server.server_port, fingerprint, *counts.values(), flush=True)
                deadline = time.monotonic() + 100
                while received != sequence and not failure and time.monotonic() < deadline:
                    # EOF closes the acceptance window if instrumentation exits early.
                    if select.select([sys.stdin], [], [], 0)[0]:
                        break
                    server.handle_request()
                assert received == sequence and not failure, (received, failure)
                assert cli() == before
                print("PASS unchanged Docker IDs and volume names", counts, flush=True)
            finally:
                for name in list(sessions):
                    logout(name)
