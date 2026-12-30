"""Opt-in SM-X510 handover against the installed Core. Run through linux_system_authenticated.py."""
from contextlib import contextmanager, nullcontext
import base64
import secrets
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
import uuid
import time
from collections import Counter


@contextmanager
def compose_fixture():
    """Use a unique stopped container and a fresh Compose file, never a user's project."""
    project = "rktablet" + secrets.token_hex(12)
    directory = Path("/var/tmp") / project
    image_id = "sha256:bdf57e528e45e4433820e045b29b4597825a1c9e38353532d90a01445013f82e"
    image = json.loads(subprocess.check_output(["docker", "image", "inspect", "busybox:1.37"], timeout=15))[0]
    if image["Id"] != image_id or image["Config"].get("Volumes"):
        raise RuntimeError("Expected the local volume-free acceptance image")
    directory.mkdir(mode=0o755)
    path = directory / "compose.yaml"
    cid = None
    try:
        directory.chmod(0o755)
        with path.open("x") as stream:
            stream.write("services:\n  cache:\n    image: busybox:1.37\n    environment:\n      ACCEPTANCE: A\n")
        path.chmod(0o644)
        cid = subprocess.check_output(["docker", "create", "--pull=never", "--network=none",
            "--name", project, "--label", "rkfixture=" + project, "--label", "com.docker.compose.project=" + project,
            "--label", "com.docker.compose.service=cache", "--label", "com.docker.compose.project.working_dir=" + str(directory),
            "--label", "com.docker.compose.project.config_files=" + str(path), image_id, "sleep", "60"],
            text=True, timeout=30).strip()
        if not re.fullmatch("[0-9a-f]{64}", cid):
            raise RuntimeError("Missing container ID")
        yield project, path
    finally:
        if cid and re.fullmatch("[0-9a-f]{64}", cid):
            record, = json.loads(subprocess.check_output(["docker", "inspect", cid], timeout=15))
            if (record["Id"] != cid or record["Name"] != "/" + project or record["State"]["Status"] != "created"
                    or record["Config"]["Labels"].get("rkfixture") != project):
                raise RuntimeError("Fixture identity or state drifted")
            subprocess.run(["docker", "rm", cid], check=True, timeout=15, capture_output=True)
        path.unlink(missing_ok=True)
        directory.rmdir()
        print("PASS disposable Compose fixture removed", flush=True)


SAMPLE = "sha256:7b761d5e2ca5e87c0390d88b162a46b03617c29de5a6a0e3eb1cf0fd018a7c9d"
DIGEST = "sha256:bab2daa25ac2a753908b9a1f16e959c1bdecc4800393ab46d9ed898dd517a4a7"


def archive_review_payload(headers, stream):
    """Accept only the fixed Android single-layer test fixture, including chunked uploads."""
    data = bytearray()
    if headers.get_all("Transfer-Encoding") == ["chunked"] and "Content-Length" not in headers:
        for _ in range(64):
            line = stream.readline(12)
            if not re.fullmatch(rb"[A-Fa-f0-9]{1,8}\r\n", line):
                raise ValueError("Invalid chunk size")
            size = int(line, 16)
            if len(data) + size > 24576:
                raise ValueError("Unexpected archive size")
            data.extend(stream.read(size))
            if stream.read(2) != b"\r\n":
                raise ValueError("Invalid chunk boundary")
            if not size:
                break
        else:
            raise ValueError("Excessive chunk count")
    elif "Transfer-Encoding" not in headers and len(headers.get_all("Content-Length", [])) == 1:
        size = int(headers["Content-Length"])
        if not 0 < size <= 24576:
            raise ValueError("Invalid archive size")
        data.extend(stream.read(size))
    body = json.loads(data)
    content = base64.b64decode(body["contentBase64"], validate=True)
    if (set(body) != {"imageId", "contentBase64"} or body["imageId"] != SAMPLE or
            "sha256:" + hashlib.sha256(content).hexdigest() != DIGEST):
        raise ValueError("Unexpected image")
    return dict(imageId=SAMPLE, contentBase64=base64.b64encode(content).decode("ascii"))


def verify(api, sign_in, use_session, address, peer, mode=None):
    """Limit one tablet to inventory and uncommitted engine or fixture reviews."""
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
    sequence = [(inventory, 200), (review, 200), (inventory, 200), (review, 403), (inventory, 401)]
    if mode not in (None, "--compose-review-fixture", "--archive-review-fixture"):
        raise ValueError("Unknown tablet scenario")
    source, preview = "docker/compose/source", "docker/compose/review"
    target = source_ref = None
    archive = mode == "--archive-review-fixture"
    upload, export = "docker/image-imports/review", "docker/image-exports/" + SAMPLE
    if archive:
        sequence[1:1] = [(upload, 200), (export, 404)]
        sequence[-2:-2] = [(upload, 403), (export, 403)]
    if mode == "--compose-review-fixture":
        sequence[1:1] = [(source, 200), (preview, 409), (source, 200), (preview, 200)]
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
            self.deliver(export if archive and self.path == "/api/v1.0/" + export else inventory)

        def do_POST(self):
            route = self.path.removeprefix("/api/v1.0/")
            if route not in (source, preview, review, upload):
                self.send_error(403)
                return
            self.deliver(route)

        def deliver(self, route):
            nonlocal target, source_ref
            expected, status = sequence[len(received)]
            if (self.path != "/api/v1.0/" + route or route != expected
                    or not hmac.compare_digest(self.headers.get("Authorization", "").encode(), ("Bearer " + ticket).encode())
                    or (route != upload and "Transfer-Encoding" in self.headers)):
                self.send_error(403)
                return
            payload = None
            if route == upload:
                payload = archive_review_payload(self.headers, self.rfile)
            elif route in (source, preview):
                size = int(self.headers.get("Content-Length", "0"))
                if not fixture or not 0 < size <= 150000 or not target:
                    self.send_error(400)
                    return
                payload = dict(target=target)
                if route == source:
                    payload["selection"] = dict(root=str(fixture[1].parent), files=["compose.yaml"],
                                                environmentFiles=[], profiles=[])
                else:
                    payload["sourceRef"] = source_ref
                if json.loads(self.rfile.read(size)) != payload:
                    self.send_error(400)
                    return
            elif route == review:
                size = int(self.headers.get("Content-Length", "0"))
                if not 0 < size <= 512 or json.loads(self.rfile.read(size)) != restart:
                    self.send_error(400)
                    return
                payload = restart
            # Never forward arbitrary paths, headers, request bodies or apply calls.
            code, raw = api(route, payload, expected=status, return_wire=True)
            if route == upload and code == 200:
                proof = json.loads(raw)
                assert proof["imageId"] == SAMPLE and proof["archiveDigest"] == DIGEST and proof["layerCount"] == 1
                assert "contentBase64" not in proof and "change" not in proof
                api("docker/image-imports/operations/" + str(uuid.UUID(proof["operationId"])), expected=404)
                print("PASS single-layer digest and no import operation", flush=True)
            if route == inventory and code == 200:
                projection = json.loads(raw)
                assert projection["resources"]["summary"]["outcome"] == "complete"
                assert Counter(r["value"]["kind"].lower() for r in projection["resources"]["items"]) == Counter(counts)
                if fixture and not received:
                    row, = [item for item in projection["projects"]["items"] if item["value"]["name"] == fixture[0]]
                    target = dict(projectRef=row["resourceKey"], expectedRevision=row["revision"])
            if route == source:
                source_ref = json.loads(raw)["sourceRef"]
                if len(received) == 1:
                    path = fixture[1]
                    path.write_text(path.read_text().replace("ACCEPTANCE: A", "ACCEPTANCE: B"))
            if route == preview and code == 200:
                report = json.loads(raw)
                assert report["issues"] == [] and report["services"] == [dict(service="cache", change="possible_replacement",
                    existingContainers=1, namedMounts=0, publishedPorts=0)] and report["reviewId"]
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

    original = cli()
    with (compose_fixture() if mode == "--compose-review-fixture" else nullcontext()) as fixture, tempfile.TemporaryDirectory(prefix="rk-docker-tablet-") as private:
        cert, key = Path(private) / "server.pem", Path(private) / "server.key"
        subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
                        "-subj", "/CN=Tablet acceptance", "-addext", "basicConstraints=critical,CA:FALSE",
                        "-addext", "subjectAltName=IP:" + address, "-addext", "extendedKeyUsage=serverAuth",
                        "-out", cert, "-keyout", key], capture_output=True, check=True, timeout=15)
        fingerprint = hashlib.sha256(ssl.PEM_cert_to_DER_cert(cert.read_text())).hexdigest()
        tls = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        tls.load_cert_chain(cert, key)
        before = cli()
        if archive:
            assert SAMPLE not in before["image"]
        counts = {kind: len(ids) for kind, ids in before.items()}
        with TabletServer((address, 0), Handler) as server:
            server.timeout = 1
            sessions["first"] = sign_in("Tablet inventory acceptance")
            try:
                use_session(sessions["first"])
                if archive:
                    print("Tablet archive", flush=True)
                if fixture:
                    print("Tablet project", fixture[0], flush=True)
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

    assert cli() == original
    print('PASS original engine inventory restored', flush=True)
