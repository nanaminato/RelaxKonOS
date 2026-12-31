"""Exercise the production certificate HTTP routes on a full private Linux Server."""

from contextlib import contextmanager
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
import base64
import hashlib
import http.client
import json
import os
from pathlib import Path
import re
import secrets
import select
import uuid
import shutil
import socket
import sqlite3
import ssl
import struct
import subprocess
import sys
import time
import urllib.error
import urllib.request


def run(root, server, tests, mode):
    credentials = json.loads(sys.stdin.readline())
    with socket.socket() as reservation:
        reservation.bind(("127.0.0.1", 0))
        port = reservation.getsockname()[1]
    recovery = mode in ("recovery-plan", "recovery-apply", "recovery-staged")
    https = mode in ("revocation", "revocation-configured") or recovery
    base = f"{'https' if https else 'http'}://127.0.0.1:{port}"
    env = {key: value for key, value in os.environ.items() if "__" not in key}
    private_home = root / "home"
    private_home.mkdir(mode=0o700)
    revocation = mode in ("revocation", "revocation-configured")
    identity_db = root / "data" / "relaxkonos.db" if revocation else root / "identity.db"
    material_root = root / "data" / "managed-certificates" if revocation else root / "material"
    if revocation:
        material_root.mkdir(mode=0o700, parents=True)
    env.update({
        "HOME": str(private_home), "DOTNET_CLI_HOME": str(private_home),
        "DOTNET_ENVIRONMENT": "Production", "ASPNETCORE_URLS": base,
        "Server__Mode": "system", "Identity__LinuxPamTransport": "helper",
        "Privileges__Backend": "helper", "PrivilegedHelper__UserExecutionBackend": "disabled",
        "Storage__Provider": "sqlite", "Storage__DatabasePath": str(identity_db),
        "Observability__LogDirectory": str(root / "logs"),
        "Observability__AuditDatabasePath": str(root / "audit.db"),
        "Observability__InstanceId": "11111111-1111-1111-1111-111111111111",
        "Observability__AuditHmacKey": "YmFzZWxpbmUtb25seS1rZXktMDEyMzQ1Njc4OWFiY2RlZg==",
        "Guardian__Enabled": "false", "Jwt__Secret": secrets.token_hex(48),
        "Jwt__Issuer": "RelaxKonOS.Server", "Jwt__Audience": "RelaxKonOS.Client",
        "PrivilegedHelper__SocketPath": str(root / "ipc" / "helper.sock"),
        "Certificate__DirectoryUrl": "https://localhost:14000/dir",
        "Certificate__StorageRoot": str(material_root), "Certificate__ChallengeRoot": str(root / "challenge"),
    })
    if mode in ("renewal-alerts", "renewal-attempt-recovery"):
        env["Certificate__RenewalRetryMaxAttempts"] = "1"
    scheduled = mode in ("schedule", "schedule-cancel", "schedule-ownership")
    collectible = mode == "acme-execution"
    if scheduled or mode == "ari-fallback":
        env["Logging__LogLevel__RelaxKonOS.Server.Certificate.CertificateRenewalWorker"] = "Debug"
    # The isolated PAM-only helper cannot attest an inactive Mihomo owner on Core startup.
    # Keep its owner registered, with only blank private runtime directories available.
    env["Modules__Proxy__Enabled"] = "true"
    for module in ("Terminal", "Firewall", "SystemPerformance", "Git", "Tailscale", "Docker", "WebServer"):
        env[f"Modules__{module}__Enabled"] = "false"
    env["Modules__Certificates__Enabled"] = "true"
    handlers = [urllib.request.ProxyHandler({})]
    if https:
        env["Kestrel__Certificates__Default__Path"] = str(root / "kestrel.pfx")
        env["Kestrel__Certificates__Default__Password"] = ""
        if mode == "revocation-configured":
            env["ASPNETCORE_URLS"] = "http://127.0.0.1:0"
            env["Kestrel__Endpoints__Managed__Url"] = base
            env["Kestrel__Endpoints__Managed__SslProtocols__0"] = "Tls12"
        management_tls = ssl.create_default_context(cafile=str(root / "https.pem"))
        management_tls.load_verify_locations(root / "issuance-root.pem")
        # The management path uses a loopback IP. Dedicated probes below verify each DNS SNI.
        management_tls.check_hostname = False
        handlers.append(urllib.request.HTTPSHandler(context=management_tls))
    opener = urllib.request.build_opener(*handlers)
    certificates = "/api/v1.0/certificates"

    def request(path, token=None, payload=None, key=None, expected=200, expected_problem=None):
        headers = {}
        if token:
            headers["Authorization"] = "Bearer " + token
        if payload is not None:
            headers["Content-Type"] = "application/json"
        if key:
            headers["Idempotency-Key"] = key
        req = urllib.request.Request(base + path, data=None if payload is None else json.dumps(payload).encode(), headers=headers)
        try:
            with opener.open(req, timeout=20) as response:
                assert response.status == expected, f"Unexpected HTTP {response.status} at {path}"
                if path.endswith("/acme-order"):
                    assert response.headers["Cache-Control"] == "no-store"
                return json.load(response)
        except urllib.error.HTTPError as error:
            if error.code == expected and expected_problem is None:
                return None
            try:
                problem = json.load(error).get("problemCode", "")
            except (ValueError, AttributeError):
                problem = ""
            if not isinstance(problem, str) or not re.fullmatch(r"[a-zA-Z0-9._-]{1,100}", problem):
                problem = "unspecified"
            if error.code == expected and problem == expected_problem:
                return None
            raise RuntimeError(f"Unexpected HTTP {error.code} at {path} ({problem})") from None

    def login(account=credentials):
        return request("/api/v1.0/auth/login", payload={**account, "clientPlatform": "linux",
            "deviceName": "Isolated ACME acceptance", "clientVersion": "0.2.2"})["tokens"]["accessToken"]

    def verify_observation_disconnect(child, token, route, original, stop_server=False):
        def active():
            return request("/api/v1.0/server/modules/relaxkonos.certificates", token)["residency"]["activeLeases"]

        def code_events():
            prefix = "ACME EXECUTION "
            return [line.removeprefix(prefix) for line in (root / "restarted-server.stderr").read_text().splitlines()
                    if line.startswith(prefix)]

        held = root / "order-observation-held"
        release = root / "release-order-observation"
        held.unlink(missing_ok=True)
        release.unlink(missing_ok=True)
        fault = root / "response-fault"
        wait_for(child, lambda: active() == 0, "restarted-server")
        if collectible and not stop_server:
            assert not code_events(), "Idle Server resolved the ACME SDK without admitted work"
        fault.write_text("hold-observation")
        try:
            with socket.create_connection(("127.0.0.1", int(base.rsplit(":", 1)[1])), timeout=5) as connection:
                connection.setsockopt(socket.SOL_SOCKET, socket.SO_LINGER, struct.pack("ii", 1, 0))
                connection.sendall((f"GET {route} HTTP/1.1\r\nHost: {base.split('//', 1)[1]}\r\n"
                                    f"Authorization: Bearer {token}\r\nConnection: close\r\n\r\n").encode("ascii"))
                wait_for(child, held.is_file, "restarted-server", attempts=80)
                assert active() == 1, "The real CA task must hold one work lease"
                if collectible and not stop_server:
                    loaded = code_events()
                    assert len(loaded) == 2 and loaded[0].startswith("load acme:") and loaded[1] == "sdk " + loaded[0][5:]
            # The SDK call does not accept the HTTP request cancellation token.
            time.sleep(0.2)
            assert active() == 1, "A disconnected client released the still-held CA call"
            if collectible and not stop_server:
                assert code_events() == loaded, "The ACME code unloaded while its actual CA task was held"
            if stop_server:
                child.terminate()
                deadline = time.monotonic() + 6
                while healthy():
                    assert child.poll() is None and time.monotonic() < deadline, "Server listener did not enter shutdown"
                    time.sleep(0.05)
                assert child.poll() is None, "Server exited before the real order observation drained"
        finally:
            fault.write_text("")
            release.touch()
        if stop_server:
            assert child.wait(timeout=15) == 0, "Server did not complete observation shutdown"
            return
        wait_for(child, lambda: active() == 0, "restarted-server")
        if collectible:
            generation = loaded[0][5:]
            unloaded = [*loaded, f"unload {generation}"]
            wait_for(child, lambda: code_events() == unloaded, "restarted-server", attempts=450)
        assert request(route, token) == {"operation": original, "remoteStatus": "valid"}
        if collectible:
            events = code_events()
            assert events[:3] == unloaded and len(events) == 5 and events[3].startswith("load acme:") \
                and events[3][5:] != generation and events[4] == "sdk " + events[3][5:]
            print(f"PASS AUTHENTICATED ACME EXECUTION: {generation} unloaded; {events[3]}; same original CA order", flush=True)
        print(f"PASS AUTHENTICATED ACME OBSERVATION DRAIN: operation={original['operationId']}; original CA response drained after disconnect", flush=True)

    @contextmanager
    def process(arguments, name, *, prefix=(), workdir=root, settings=None):
        child_env = dict(env, DOTNET_STARTUP_HOOKS=str(tests)) if collectible and name != "helper" else env
        if settings is not None:
            child_env = dict(child_env, **settings)
        with (root / f"{name}.stderr").open("w") as errors, (root / f"{name}.stdout").open("w") as output:
            child = subprocess.Popen([*prefix, "dotnet", *map(str, arguments)], cwd=workdir, env=child_env,
                                     stdin=subprocess.PIPE, stdout=output, stderr=errors)
        try:
            yield child
        finally:
            if child.poll() is None:
                child.terminate()
                try:
                    child.wait(timeout=15)
                except subprocess.TimeoutExpired:
                    child.kill()
                    child.wait(timeout=10)
                    raise
            child.stdin.close()

    def wait_for(child, check, name, attempts=150):
        for _ in range(attempts):
            if child.poll() is not None:
                error = next((line for line in (root / f"{name}.stderr").read_text().splitlines()
                              if line.startswith("Unhandled exception.")), "no startup exception")
                raise RuntimeError(f"{name} exited: {child.returncode}: {error}")
            if check():
                return
            time.sleep(0.1)
        raise TimeoutError(f"{name} readiness check failed")

    def healthy():
        try:
            with opener.open(base + "/healthz", timeout=1) as response:
                return response.status == 200
        except OSError:
            return False

    def terminal(token, receipt, state):
        route = f"{certificates}/operations/{receipt['operationId']}"
        for _ in range(200):
            current = request(route, token)
            if current["state"] not in ("queued", "running"):
                assert current["state"] == state, f"Unexpected operation result: {current['stage']}/{current['problemCode']}"
                return current
            time.sleep(0.1)
        raise TimeoutError("ACME operation did not reach a terminal state")

    def issue(domain):
        return {"domains": [domain], "challengeType": "webRootHttp01", "contactEmail": "fixture@example.test",
                "acceptedTerms": True, "publicReachabilityConfirmed": True}

    def key_command(action, cert_id, data, status, **overrides):
        command = ["certificate-key", action, cert_id] if cert_id else ["acme-account-key", action]
        result = subprocess.run(["dotnet", str(server), *command],
                                cwd=root, env=dict(env, **overrides), input=data, capture_output=True, timeout=15)
        assert result.returncode == status, (action, result.returncode, status)
        assert result.stderr in (b"", b"certificate.key_operation_refused\n")
        if status or action != "export":
            assert not result.stdout
        return result.stdout

    def account_state():
        with sqlite3.connect(root / "identity.db") as db:
            row, = db.execute("SELECT account_id,account_url,key_reference,revision FROM acme_account_records")
        assert row[1] and re.fullmatch('[0-9A-F]{64}', row[2]) and row[3] > 0
        return row

    def verify_account_key(key, leaf_backup, cert_id):
        previous = account_state()
        folder = root / "material" / "acme" / previous[0][:24]
        target = folder / "account.key"
        original = target.read_bytes()
        assert target.stat().st_mode & 0o777 == 0o600
        sealed = key_command("export", None, key, 0)
        assert b'PRIVATE KEY' not in sealed and original not in sealed and previous[1].encode() not in sealed
        key_command("restore", None, key + sealed, 66)
        assert target.read_bytes() == original
        link = folder / "other.key"
        os.link(target, link)
        try:
            key_command("export", None, key, 66)
        finally:
            link.unlink()
        target.chmod(0o644)
        key_command("export", None, key, 66)
        target.chmod(0o600)
        # Another valid private key cannot substitute for the key witnessed by the CA.
        target.write_bytes((root / "material" / cert_id / "nginx-private.key").read_bytes())
        key_command("export", None, key, 66)
        target.unlink()

        def refused(data=key + sealed, **overrides):
            key_command("restore", None, data, 66, **overrides)
            assert not target.exists()

        refused(secrets.token_bytes(32) + sealed)
        refused(key + leaf_backup)
        refused(Observability__InstanceId="22222222-2222-2222-2222-222222222222")
        refused(Certificate__DirectoryUrl="https://localhost:14002/dir")
        damaged = json.loads(sealed)
        value = damaged["Ciphertext"]
        damaged["Ciphertext"] = ("A" if value[0] != "A" else "B") + value[1:]
        refused(key + json.dumps(damaged).encode())
        target.symlink_to(link)
        refused()
        assert target.is_symlink() and not link.exists()
        target.unlink()
        with sqlite3.connect(root / "identity.db") as db:
            for column, replacement in (("key_reference", "A" * 64), ("revision", 1000000),
                                        ("contact_email", "other@example.test"), ("account_url", "https://localhost/other")):
                old, = db.execute(f"SELECT {column} FROM acme_account_records").fetchone()
                db.execute(f"UPDATE acme_account_records SET {column}=?", (replacement,))
                db.commit()
                refused()
                db.execute(f"UPDATE acme_account_records SET {column}=?", (old,))
                db.commit()
        key_command("restore", None, key + sealed, 0)
        assert target.read_bytes() == original and target.stat().st_mode & 0o777 == 0o600
        assert account_state() == previous
        print("PASS offline account key, original CA and host scope, public fingerprint, file identity, no overwrite", flush=True)
        return previous

    def verify_key_recovery(cert_id, key):
        folder = root / "material" / cert_id
        index = folder / "current.json"
        snapshot = index.read_bytes()
        directory = folder / "versions" / json.loads(snapshot)["version"]
        version_key = directory / "private.key"
        nginx_key = folder / "nginx-private.key"
        original_key = version_key.read_bytes()
        assert original_key == nginx_key.read_bytes()
        bundle = key_command("export", cert_id, key, 0)
        assert b"PRIVATE KEY" not in bundle and original_key not in bundle
        envelope = json.loads(bundle)
        assert envelope["Manifest"]["SubjectId"] == cert_id
        for action, path in (("restore-version", version_key), ("restore-nginx", nginx_key)):
            identity = path.stat().st_ino
            key_command(action, cert_id, key + bundle, 66)
            assert path.stat().st_ino == identity
            path.unlink()

        def refused(data=key + bundle, **overrides):
            key_command("restore-version", cert_id, data, 66, **overrides)
            assert not version_key.exists() and not nginx_key.exists()

        refused(secrets.token_bytes(32) + bundle)
        refused(Observability__InstanceId="22222222-2222-2222-2222-222222222222")
        value = envelope["Ciphertext"]
        envelope["Ciphertext"] = ("A" if value[0] != "A" else "B") + value[1:]
        refused(key + json.dumps(envelope).encode())
        outside = root / "unrelated"
        version_key.symlink_to(outside)
        refused()
        assert version_key.is_symlink() and not outside.exists()
        version_key.unlink()
        index.write_text(json.dumps(dict(json.loads(snapshot), status=7)))
        refused()
        index.write_bytes(snapshot)
        with sqlite3.connect(root / "identity.db") as db:
            for column, replacement in (("revision", 1000000), ("status", "Revoked"), ("current_version", "e" * 32)):
                previous, = db.execute(f"SELECT {column} FROM certificate_records WHERE certificate_id=?", (cert_id,)).fetchone()
                db.execute(f"UPDATE certificate_records SET {column}=? WHERE certificate_id=?", (replacement, cert_id))
                db.commit()
                refused()
                db.execute(f"UPDATE certificate_records SET {column}=? WHERE certificate_id=?", (previous, cert_id))
                db.commit()
        chain = folder / "nginx-fullchain.pem"
        original_chain = chain.read_bytes()
        chain.write_bytes(original_chain + b"\n")
        key_command("restore-nginx", cert_id, key + bundle, 66)
        assert not nginx_key.exists()
        chain.write_bytes(original_chain)
        key_command("restore-version", cert_id, key + bundle, 0)
        assert not nginx_key.exists()
        key_command("restore-nginx", cert_id, key + bundle, 0)
        for path in (version_key, nginx_key):
            assert path.stat().st_mode & 0o777 == 0o600 and path.read_bytes() == original_key
        assert index.read_bytes() == snapshot
        print("PASS encrypted leaf key recovery: scope, tampering, revision, revocation, symlink, no overwrite, nginx", flush=True)
        return bundle

    def verify_revocation():
        fault = root / "response-fault"
        held = root / "revocation-response-held"
        release = root / "release-revocation-response"
        native = root / "revocation-results"
        ledger = root / "data" / "certificate-operations.json"
        database = identity_db
        first_host, second_host = "baseline.mb05.test", "missing.mb05.test"
        client_tls = ssl.create_default_context(cafile=str(root / "issuance-root.pem"))

        def stop(child):
            child.kill()
            assert child.wait(timeout=10) < 0

        def deploy(token, certificate_id):
            grant = request("/api/v1.0/privileged/elevation", token, {
                "capability": "CertificateReplaceServerHttps",
                "target": f"certificates/{certificate_id}/server-https",
                "password": credentials["password"],
            })
            assert grant["elevated"]
            terminal(token, request(f"{certificates}/{certificate_id}/deployments/kestrel", token, {},
                                    f"deploy-{certificate_id}", 202), "succeeded")

        @contextmanager
        def tls_connection(host, context=client_tls):
            with socket.create_connection(("127.0.0.1", port), timeout=5) as connection:
                with context.wrap_socket(connection, server_hostname=host) as tls:
                    if mode == "revocation-configured":
                        assert tls.version() == "TLSv1.2", "Configured endpoint TLS policy was lost"
                    yield tls

        def fingerprint(tls):
            return hashlib.sha256(tls.getpeercert(binary_form=True)).hexdigest().upper()

        def assert_leaf(host, expected):
            with tls_connection(host) as tls:
                assert fingerprint(tls) == expected.replace(":", "")

        def assert_unavailable(host, context=client_tls):
            try:
                with tls_connection(host, context):
                    raise AssertionError(f"Revoked TLS name {host} still authenticates")
            except ssl.SSLCertVerificationError as error:
                assert error.verify_code == 62, error.verify_message  # OpenSSL hostname mismatch.

        def assert_healthy_connection(tls, host):
            tls.sendall(f"GET /healthz HTTP/1.1\r\nHost: {host}\r\nConnection: keep-alive\r\n\r\n".encode("ascii"))
            with http.client.HTTPResponse(tls) as response:
                response.begin()
                assert response.status == 200 and not response.will_close
                response.read()

        def binding_exists(certificate_id):
            with sqlite3.connect(database) as connection:
                return connection.execute("SELECT 1 FROM certificate_deployment_records WHERE certificate_id=?",
                                          (certificate_id,)).fetchone() is not None

        def record_for(operation):
            return next(item for item in json.loads(ledger.read_bytes()) if item["operationId"] == operation)

        def active_leases(token):
            return request("/api/v1.0/server/modules/relaxkonos.certificates", token)["residency"]["activeLeases"]

        with process([server], "revocation-setup") as setup:
            wait_for(setup, healthy, "revocation-setup")
            token = login()
            first, second = [terminal(token, request(certificates, token, issue(domain), key, 202), "succeeded")
                             for domain, key in ((first_host, "known-issue"), (second_host, "unknown-issue"))]
            known_id, unknown_id = first["certificateId"], second["certificateId"]
            known, unknown = f"{certificates}/{known_id}", f"{certificates}/{unknown_id}"
            fingerprints = [request(path, token)["fingerprintSha256"] for path in (known, unknown)]
            deploy(token, known_id)
            deploy(token, unknown_id)
            assert_leaf(first_host, fingerprints[0])
            print("PASS KESTREL ROOT-ONLY CHAIN: listener presented a complete chain", flush=True)
            assert_leaf(second_host, fingerprints[1])
            with tls_connection(first_host) as original_tls:
                assert fingerprint(original_tls) == fingerprints[0].replace(":", "")
                assert_healthy_connection(original_tls, first_host)
                fault.write_text("hold-renewal-certificate")
                renewal = request(known + "/renew", token, {}, "tls-renewal", 202)
                try:
                    wait_for(setup, (root / "certificate-response-held").is_file, "revocation-setup")
                    assert active_leases(token) == 1
                    assert_leaf(first_host, fingerprints[0])
                    assert_leaf(second_host, fingerprints[1])
                finally:
                    fault.write_text("")
                    (root / "release-certificate-response").touch()
                final_renewal = terminal(token, renewal, "succeeded")
                renewed = request(known, token)["fingerprintSha256"]
                assert renewed != fingerprints[0]
                assert_leaf(first_host, renewed)
                assert_leaf(second_host, fingerprints[1])
                assert_healthy_connection(original_tls, first_host)
                assert fingerprint(original_tls) == fingerprints[0].replace(":", "")
                fingerprints[0] = renewed
                print(f"PASS KESTREL TLS RENEWAL: {renewal['operationId']}; original connection and independent SNI survived", flush=True)
        key = secrets.token_bytes(32)
        backups = {identifier: key_command("export", identifier, key, 0) for identifier in (known_id, unknown_id)}

        # A second production data root has a different host ID, its own metadata, keys and Kestrel bindings.
        recipient = root / "recipient"
        recipient_material = recipient / "data" / "managed-certificates"
        recipient_material.mkdir(parents=True, mode=0o700)
        recipient_db = recipient / "data" / "relaxkonos.db"
        target_env = dict(Observability__InstanceId="22222222-2222-2222-2222-222222222222",
                          Storage__DatabasePath=str(recipient_db), Certificate__StorageRoot=str(recipient_material),
                          Observability__AuditDatabasePath=str(recipient / "audit.db"),
                          Observability__LogDirectory=str(recipient / "logs"), Jwt__Secret=secrets.token_hex(48))
        with process([server], "recipient-create", workdir=recipient, settings=target_env) as child:
            wait_for(child, healthy, "recipient-create")
            login()
        with sqlite3.connect(database) as db:
            version, revision = db.execute("SELECT current_version,revision FROM certificate_records WHERE certificate_id=?",
                                           (known_id,)).fetchone()
        def digest(value):
            return hashlib.sha256(value).hexdigest().upper()

        chain = (material_root / known_id / "versions" / version / "fullchain.pem").read_bytes()
        pins = [env["Observability__InstanceId"], target_env["Observability__InstanceId"], known_id, version,
                str(revision), fingerprints[0].replace(":", "").upper(), digest(chain)]
        transfer_key, notice_key = secrets.token_bytes(32), secrets.token_bytes(32)

        def exchange(action, expected, payload=b"", review=pins, *, key=None):
            if key is None:
                key = notice_key if action.endswith("-revocation") else transfer_key
            importing = action.startswith("import")
            cmd = ["dotnet", str(server), "certificate-transfer", action, *review, digest(key)]
            result = subprocess.run(cmd, cwd=recipient if importing else root, input=key + payload,
                                    env=dict(env, **target_env) if importing else env, capture_output=True, timeout=15)
            assert result.returncode == expected, (action, expected, result.returncode)
            assert bool(result.stdout) == (not importing and not expected)
            return result.stdout

        # An opt-in driver can coordinate an additional installed recipient over two inherited
        # private pipes. The driver supplies fresh keys. Only encrypted bundles leave this process.
        peer = os.getenv("RK_TEST_CERTIFICATE_RECIPIENT")
        if peer:
            peer = str(uuid.UUID(peer))
            assert peer not in pins[:2]
            control = os.fdopen(4, "rb", buffering=0, closefd=False)
            sealed = os.fdopen(3, "wb", buffering=0, closefd=False)
            def deliver(action):
                assert select.select([control], [], [], 180)[0]
                key = bytes.fromhex(control.readline(66).decode("ascii").strip())
                assert len(key) == 32
                recipient_pins = [pins[0], peer, *pins[2:]]
                envelope = exchange(action, 0, review=recipient_pins, key=key)
                packet = dict(action=action, pins=recipient_pins + [digest(key)],
                              envelope=base64.b64encode(envelope).decode("ascii"))
                sealed.write((json.dumps(packet) + "\n").encode("ascii"))
                assert select.select([control], [], [], 180)[0] and control.readline(10) == b"accepted\n"
            deliver("export")

        exchange("export-revocation", 66)
        bundle = exchange("export", 0)
        exchange("import", 0, bundle)
        exchange("import-revocation", 66, bundle, key=transfer_key)
        with process([server], "recipient-bind", workdir=recipient, settings=target_env) as child:
            wait_for(child, healthy, "recipient-bind")
            deploy(login(), known_id)
            assert_leaf(first_host, fingerprints[0])
        print("PASS second host deployed exact transferred leaf before CA revocation", flush=True)

        def reject_key_repair(identifier, status):
            target = material_root / identifier / "nginx-private.key"
            target.unlink(missing_ok=True)
            key_command("restore-nginx", identifier, key + backups[identifier], status)
            assert not target.exists()

        with sqlite3.connect(database) as connection:
            connection.execute("""
                CREATE TRIGGER hold_revocation_cleanup BEFORE DELETE ON certificate_deployment_records
                BEGIN SELECT RAISE(ABORT, 'private fixture deployment cleanup failure'); END
                """)

        with process([server], "revocation-known") as active:
            wait_for(active, healthy, "revocation-known")
            token = login()
            assert request(known + "/deployments/kestrel", token)["registered"]
            assert request(known + "/renew", token, {}, "tls-renewal", 202) == final_renewal
            assert_leaf(first_host, fingerprints[0])
            assert_leaf(second_host, fingerprints[1])
            fault.write_text("hold-revocation")
            original = request(known + "/revoke", token, {"confirmed": True}, "known-revoke", 202)
            operation = original["operationId"]
            route = f"{certificates}/operations/{operation}"
            try:
                wait_for(active, held.is_file, "revocation-known")
                assert request(route + "/cancel", token, {})["stage"] == "revocation-dispatched"
                assert active_leases(token) == 1 and record_for(operation)["revocation"]["confirmed"] is False
                assert request(known + "/deployments/kestrel", token)["registered"]
                assert_leaf(first_host, fingerprints[0])
                assert_leaf(second_host, fingerprints[1])
            finally:
                release.touch()
                fault.write_text("")
            wait_for(active, lambda: request(route, token)["stage"] == "revocation-cleanup-required", "revocation-known")
            checkpoint = record_for(operation)["revocation"]
            assert checkpoint["confirmed"] and checkpoint["sha256"] == fingerprints[0].replace(":", "")
            assert request(known, token)["status"].lower() == "revoked" and binding_exists(known_id)
            assert not request(known + "/deployments/kestrel", token)["registered"]
            assert request(unknown + "/deployments/kestrel", token)["registered"]
            assert_unavailable(first_host)
            assert_leaf(second_host, fingerprints[1])
            assert active_leases(token) == 1
            assert native.read_text().splitlines() == ["200"]
            stop(active)

        reject_key_repair(known_id, 78)
        exchange("export-revocation", 78)
        with process([server], "revocation-blocked") as blocked:
            wait_for(blocked, healthy, "revocation-blocked")
            token = login()
            pending = request(route, token)
            assert pending["stage"] == "revocation-cleanup-required" and pending["completedAt"] is None
            assert request(known + "/revoke", token, {"confirmed": True}, "known-revoke", 202) == pending
            request(known + "/revoke", token, {"confirmed": True}, "competing-revoke", 409,
                    expected_problem="certificate.revocation_recovery_required")
            assert binding_exists(known_id) and not request(known + "/deployments/kestrel", token)["registered"]
            assert_unavailable(first_host)
            assert_leaf(second_host, fingerprints[1])
            assert active_leases(token) == 1
            assert native.read_text().splitlines() == ["200"]
        with sqlite3.connect(database) as connection:
            connection.execute("DROP TRIGGER hold_revocation_cleanup")

        with process([server], "revocation-recovered") as recovered:
            wait_for(recovered, healthy, "revocation-recovered")
            token = login()
            final = request(route, token)
            assert final["operationId"] == operation and final["state"] == "succeeded" and not binding_exists(known_id)
            assert request(known + "/revoke", token, {"confirmed": True}, "known-revoke", 202) == final
            repeat = request(known + "/revoke", token, {"confirmed": True}, "already-revoked", 202)
            terminal(token, repeat, "succeeded")
            assert request(known, token)["fingerprintSha256"] == fingerprints[0]
            assert not request(known + "/deployments/kestrel", token)["registered"]
            assert_unavailable(first_host)
            assert_leaf(second_host, fingerprints[1])
            wait_for(recovered, lambda: active_leases(token) == 0, "revocation-recovered")
            assert native.read_text().splitlines() == ["200"]
            print(f"PASS ACME REVOCATION CONFIRMED RECOVERY: {operation}; one CA dispatch, original local cleanup", flush=True)

        reject_key_repair(known_id, 66)
        notice = exchange("export-revocation", 0)
        if peer:
            deliver("export-revocation")
        assert json.loads(notice)["Manifest"]["RevocationWatermark"] > revision
        exchange("import-revocation", 66, notice, key=secrets.token_bytes(32))
        exchange("import-revocation", 66, notice, pins[:4] + [str(revision+1)] + pins[5:])
        with sqlite3.connect(recipient_db) as db:
            db.execute("UPDATE certificate_transfer_receipts SET source_revision=source_revision+1")
        exchange("import-revocation", 66, notice)
        with sqlite3.connect(recipient_db) as db:
            assert db.execute("SELECT status FROM certificate_records").fetchall() == [("Active",)]
            assert db.execute("SELECT count(*) FROM certificate_deployment_records").fetchone()[0] > 0
            db.execute("UPDATE certificate_transfer_receipts SET source_revision=source_revision-1")
        index = recipient_material / known_id / "current.json"
        old_index = index.read_bytes()
        exchange("import-revocation", 0, notice)
        with sqlite3.connect(recipient_db) as db:
            status, revoked_revision = db.execute("SELECT status,revision FROM certificate_records").fetchone()
            assert status == "Revoked"
            assert not db.execute("SELECT 1 FROM certificate_deployment_records").fetchone()
        index.write_bytes(old_index)
        exchange("import-revocation", 0, notice)
        source_status = json.loads((material_root / known_id / "current.json").read_bytes())["status"]
        assert json.loads(index.read_bytes())["status"] == source_status != json.loads(old_index)["status"]
        with sqlite3.connect(recipient_db) as db:
            assert db.execute("SELECT revision FROM certificate_records").fetchone()[0] == revoked_revision
        exchange("import", 66, bundle)
        with process([server], "recipient-revoked", workdir=recipient, settings=target_env) as child:
            wait_for(child, healthy, "recipient-revoked")
            receiver = login()
            assert request(known, receiver)["status"].lower() == "revoked"
            assert not request(known + "/deployments/kestrel", receiver)["registered"]
            # This host has no second SNI binding. Only the fixture bootstrap PFX should remain.
            bootstrap = root / "https.pem"
            pinned = ssl.create_default_context(cafile=str(bootstrap))
            assert_unavailable(first_host, pinned)
            pinned.check_hostname = False  # Inspect the exact fallback leaf after the hostname rejection.
            with socket.create_connection(("127.0.0.1", port), timeout=5) as connection:
                with pinned.wrap_socket(connection, server_hostname=first_host) as tls:
                    assert fingerprint(tls) == digest(ssl.PEM_cert_to_DER_cert(bootstrap.read_text()))
        print("PASS encrypted revocation, original receipt required, replay repaired index, TLS deactivated", known_id, flush=True)
        with process([server], "revocation-loss") as recovered:
            wait_for(recovered, healthy, "revocation-loss")
            token = login()
            fault.write_text("lose-revocation")
            lost = request(unknown + "/revoke", token, {"confirmed": True}, "unknown-revoke", 202)
            unknown_operation = lost["operationId"]
            unknown_route = f"{certificates}/operations/{unknown_operation}"
            wait_for(recovered, lambda: request(unknown_route, token)["stage"] == "revocation-recovery-required", "revocation-recovered")
            fault.write_text("")
            assert native.read_text().splitlines() == ["200", "200"]
            stop(recovered)

        reject_key_repair(unknown_id, 78)
        exchange("export-revocation", 78)
        print("PASS key repair denied during cleanup, after verified revocation and after lost CA response", flush=True)
        with process([server], "revocation-unknown") as restarted:
            wait_for(restarted, healthy, "revocation-unknown")
            token = login()
            original = request(unknown_route, token)
            assert original["operationId"] == unknown_operation and original["state"] == "running" and original["completedAt"] is None
            assert original["problemCode"] == "certificate.revocation_recovery_required"
            assert request(unknown + "/revoke", token, {"confirmed": True}, "unknown-revoke", 202) == original
            assert request(unknown_route + "/cancel", token, {}) == original
            request(unknown + "/revoke", token, {"confirmed": True}, "unknown-new-key", 409,
                    expected_problem="certificate.revocation_recovery_required")
            assert request(unknown, token)["fingerprintSha256"] == fingerprints[1]
            assert request(unknown, token)["status"].lower() == "active" and binding_exists(unknown_id)
            assert request(unknown + "/deployments/kestrel", token)["registered"]
            assert_unavailable(first_host)
            assert_leaf(second_host, fingerprints[1])
            assert active_leases(token) == 1
            assert native.read_text().splitlines() == ["200", "200"]
            print(f"PASS ACME REVOCATION UNKNOWN RECOVERY: {unknown_operation}; same receipt, zero replay", flush=True)

    def verify_ari_fallback(initial, token, certificate, fingerprint):
        fault = root / "response-fault"
        held = root / "ari-response-held"
        schedule = root / "data" / "certificate-renewal-runs.json"
        ledger = root / "data" / "certificate-operations.json"
        results = root / "ari-results"
        module = "/api/v1.0/server/modules/relaxkonos.certificates"
        fault.write_text("hold-ari")
        try:
            wait_for(initial, held.is_file, "initial-server", attempts=850)
            response = json.loads(held.read_text())
            path = response["path"]
            now = datetime.now(timezone.utc)
            window = response["window"]
            assert now < datetime.fromisoformat(window["start"]) < datetime.fromisoformat(window["end"]), window
            expires = datetime.fromisoformat(request(certificate, token)["notAfter"])
            assert 0 < (expires - now).total_seconds() <= 604800, expires
            assert results.read_text().splitlines() == [f"GET {path} 200"]
            scan, = json.loads(schedule.read_bytes())
            assert scan["Scheduled"] and scan["CompletedAt"] is None and scan["Operations"] == []
            assert all(item["kind"] != "renew" for item in json.loads(ledger.read_bytes()))
            assert request(module, token)["residency"]["activeLeases"] == 1
            assert request(certificate, token)["fingerprintSha256"] == fingerprint
            initial.kill()
            assert initial.wait(timeout=10) < 0
        finally:
            fault.write_text("ari")
            (root / "release-ari-response").touch()

        assert scan["ExecutorId"] == "certificate.core"
        original_scan = schedule.read_bytes()
        # An unverified link must not silently become a new order during recovery.
        try:
            missing = "00000000-0000-0000-0000-000000000001"
            schedule.write_text(json.dumps([dict(scan, Operations=[missing])]))
            damaged = schedule.read_bytes()
            with process([server, "certificate-renewal-once"], "ari-unverified") as denied:
                assert denied.wait(timeout=25) == 75
            assert "certificate.renewal_unverified" in (root / "ari-unverified.stdout").read_text()
            assert schedule.read_bytes() == damaged and results.read_text().splitlines() == [f"GET {path} 200"]
        finally:
            schedule.write_bytes(original_scan)
        print("PASS missing linked operation blocked handoff without a new ARI request", flush=True)

        # Stop a second, different executor before admission, keeping the same scan key.
        fault.write_text("hold-ari-offline")
        try:
            with process([server, "certificate-renewal-once"], "ari-offline") as offline:
                wait_for(offline, (root / "offline-ari-response-held").is_file, "ari-offline", attempts=300)
                taken, = json.loads(schedule.read_bytes())
                sample = taken["OfflineExpiry"]
                assert sample["Warning"] == [certificate.rsplit("/", 1)[1]] and not sample["Expired"]
                assert datetime.fromisoformat(taken["StartedAt"]) <= datetime.fromisoformat(sample["At"])
                assert taken == dict(scan, ExecutorId="certificate.offline", OfflineExpiry=sample)
                assert "certificate.renewal_handoff_offline" in (root / "ari-offline.stdout").read_text()
                assert all(item["kind"] != "renew" for item in json.loads(ledger.read_bytes()))
                offline.kill()
                assert offline.wait(timeout=10) < 0
        finally:
            fault.write_text("ari")
            (root / "offline-release-ari-response").touch()
        print("PASS live Core to offline scan handoff with unchanged key and no admitted order", flush=True)

        with process([server], "ari-resumed") as resumed:
            wait_for(resumed, healthy, "ari-resumed")
            token = login()
            wait_for(resumed, lambda: (root / "truncated-ari").is_file(), "ari-resumed", attempts=850)
            assert (root / "truncated-ari").read_text() == "200"
            wait_for(resumed, lambda: json.loads(schedule.read_bytes())[0]["CompletedAt"] is not None, "ari-resumed")
            continued, = json.loads(schedule.read_bytes())
            assert continued["Id"] == scan["Id"] and continued["StartedAt"] == scan["StartedAt"]
            assert continued["ExecutorId"] == "certificate.core" and continued["OfflineExpiry"] == sample
            assert "certificate.renewal_handoff_core" in (root / "ari-resumed.stdout").read_text()
            operation, = continued["Operations"]
            assert continued["Rejected"] == 0 and not continued["RejectedCertificates"]
            route = f"{certificates}/operations/{operation}"
            final = terminal(token, request(route, token), "succeeded")
            new_fingerprint = request(certificate, token)["fingerprintSha256"]
            assert new_fingerprint and new_fingerprint != fingerprint
            calls = results.read_text().splitlines()
            assert calls[:3] == [f"GET {path} 200"] * 3
            renewal_info = path.rsplit("/", 1)[0]
            # The private directory transport forbids redirects, including advisory updates.
            assert calls[3:] == [f"POST {renewal_info} 301"]
            assert not list((root / "challenge").iterdir())
            wait_for(resumed, lambda: request(module, token)["residency"]["activeLeases"] == 0, "ari-resumed")
            assert resumed.poll() is None

        with process([server], "ari-restarted") as restarted:
            wait_for(restarted, healthy, "ari-restarted")
            token = login()
            wait_for(restarted, lambda: "Certificate renewal scan deferred until" in
                     (root / "ari-restarted.stdout").read_text(), "ari-restarted", attempts=850)
            assert request(route, token) == final
            assert request(certificate, token)["fingerprintSha256"] == new_fingerprint
            assert json.loads(schedule.read_bytes()) == [continued]
            assert results.read_text().splitlines() == calls
            assert not list((root / "challenge").iterdir())
            print(f"PASS AUTHENTICATED ACME ARI FALLBACK: scan={scan['Id']}; renewal={operation}; "
                  "advisory 301 not followed; same scan and receipt after restart", flush=True)

    def verify_scheduled_drain(initial, token):
        marker = root / "challenge-response-held"
        release = root / "release-challenge-response"
        ledger = root / "data" / "certificate-operations.json"
        schedule = root / "data" / "certificate-renewal-runs.json"
        (root / "response-fault").write_text("hold-challenge")
        try:
            deadline = time.monotonic() + 80
            while not marker.is_file():
                assert initial.poll() is None and time.monotonic() < deadline, "Natural renewal did not reach the CA challenge"
                time.sleep(0.1)
            assert marker.read_text() == "200" and list((root / "challenge").iterdir())
            original, = (item for item in json.loads(ledger.read_bytes()) if item["kind"] == "renew")
            assert original["state"] == "running" and original["actor"] == "renewal-worker"
            operation = original["operationId"]
            deadline = time.monotonic() + 5
            while True:
                scan, = json.loads(schedule.read_bytes())
                if scan["Operations"] == [operation] and scan["CompletedAt"]:
                    break
                assert time.monotonic() < deadline, "Natural scan did not persist the original renewal association"
                time.sleep(0.05)
            route = f"{certificates}/operations/{operation}"
            if mode == "schedule-cancel":
                request(route + "/cancel", payload={}, expected=401)
                pending = request(route + "/cancel", token, {})
                assert pending["operationId"] == operation and pending["state"] == "running"
                assert pending["stage"] == "cancel-requested" and request(route, token) == pending
            else:
                initial.terminate()
                deadline = time.monotonic() + 8
                while healthy():
                    assert initial.poll() is None and time.monotonic() < deadline, "The listener did not enter shutdown"
                    time.sleep(0.05)
            current, = (item for item in json.loads(ledger.read_bytes()) if item["operationId"] == operation)
            assert initial.poll() is None and current["state"] == "running" and list((root / "challenge").iterdir()), (
                "Server released the renewal before the actual CA response and challenge cleanup")
        finally:
            release.touch()
        receipt = None
        if mode == "schedule-cancel":
            receipt = terminal(token, pending, "cancelled")
            assert receipt["operationId"] == operation and request(route + "/cancel", token, {}) == receipt
            initial.terminate()
        assert initial.wait(timeout=15) == 0, "Server did not complete graceful shutdown"
        finished, = (item for item in json.loads(ledger.read_bytes()) if item["operationId"] == operation)
        assert finished["state"] == "cancelled" and finished["completedAt"] and not list((root / "challenge").iterdir())
        action = "CANCEL" if receipt is not None else "SHUTDOWN"
        print(f"PASS NATURAL RENEWAL {action}: scan={scan['Id']}; operation={operation}; drained before Server exit", flush=True)
        return operation, schedule, receipt

    def interrupt_renewal_with_changed_challenge(initial, token, certificate):
        (root / "response-fault").write_text("hold-challenge")
        marker = root / "challenge-response-held"
        try:
            original = request(certificate + "/renew", token, {}, "ownership-original", 202)
            wait_for(initial, marker.is_file, "original-renewal-challenge")
            challenge, = (root / "challenge").iterdir()
            assert marker.read_text() == "200"
            original_content = challenge.read_bytes()
            changed = b"isolated-file-with-different-ownership"
            challenge.write_bytes(changed)
            assert not (root / "data" / "certificate-renewal-runs.json").exists()
            initial.kill()
            assert initial.wait(timeout=10) < 0
            return original["operationId"], challenge, original_content, changed
        finally:
            (root / "release-challenge-response").touch()
            (root / "response-fault").write_text("")

    def verify_schedule_ownership(operation, challenge, original_content, changed, certificate, fingerprint):
        schedule = root / "data" / "certificate-renewal-runs.json"
        route = f"{certificates}/operations/{operation}"
        with process([server], "blocked-server") as blocked:
            wait_for(blocked, healthy, "blocked-server")
            token = login()
            receipt = request(route, token)
            assert receipt["operationId"] == operation and receipt["stage"] == "challenge-cleanup-required"
            observation = request(route + "/acme-order", token)
            assert observation["operation"] == receipt and observation["remoteStatus"] in ("pending", "ready")
            wait_for(blocked, lambda: "Certificate renewal scan remains pending." in (root / "blocked-server.stdout").read_text(),
                     "natural-renewal-blocked", attempts=850)
            slot, = json.loads(schedule.read_bytes())
            assert slot["Scheduled"] and slot["CompletedAt"] is None
            assert slot["Operations"] == [] and slot["Rejected"] == 0 and not slot["RejectedCertificates"]
            assert challenge.read_bytes() == changed and request(route, token) == receipt
            assert request(certificate, token)["fingerprintSha256"] == fingerprint
            blocked.terminate()
            assert blocked.wait(timeout=15) == 0
        assert challenge.read_bytes() == changed
        challenge.write_bytes(original_content)
        with process([server], "recovered-server") as recovered:
            wait_for(recovered, healthy, "recovered-server")
            token = login()
            original = request(route, token)
            assert original["operationId"] == operation and original["problemCode"] == "certificate.operation_interrupted"
            assert not challenge.exists()
            wait_for(recovered, lambda: json.loads(schedule.read_bytes())[0]["CompletedAt"] is not None,
                     "natural-renewal-resumed", attempts=850)
            resumed, = json.loads(schedule.read_bytes())
            assert resumed["Id"] == slot["Id"] and resumed["StartedAt"] == slot["StartedAt"]
            assert resumed["Operations"] == [operation] and resumed["Rejected"] == 0 and not resumed["RejectedCertificates"]
            observation = request(route + "/acme-order", token)
            assert observation["operation"] == original and observation["remoteStatus"] in ("pending", "ready")
            assert request(certificate + "/renew", token, {}, "ownership-original", 202) == original
            assert request(certificate, token)["fingerprintSha256"] == fingerprint
            print(f"PASS NATURAL RENEWAL OWNERSHIP RECOVERY: scan={slot['Id']}; operation={operation}; same scan and original CA receipt", flush=True)

    helper_config = root / "helper.json"
    helper_config.write_text(json.dumps({"socketPath": env["PrivilegedHelper__SocketPath"],
        "socketGroupId": os.getegid(), "allowedUids": [os.geteuid()]}))
    with process([tests, "--isolated-certificate-pam-helper", helper_config], "helper") as helper:
        wait_for(helper, Path(env["PrivilegedHelper__SocketPath"]).is_socket, "helper")
        if mode in ("revocation", "revocation-configured"):
            verify_revocation()
            return
        with process([server], "initial-server") as initial:
            wait_for(initial, healthy, "initial-server")
            token = login()
            capture_baseline = root / "capture-baseline-issued"
            if mode == "key-checkpoint":
                capture_baseline.touch()
            original = terminal(token, request(certificates, token, issue("baseline.mb05.test"), "baseline", 202), "succeeded")
            capture_baseline.unlink(missing_ok=True)
            certificate = f"{certificates}/{original['certificateId']}"
            fingerprint = request(certificate, token)["fingerprintSha256"]
            assert fingerprint
            if recovery:
                terminal(token, request(certificate + "/deployments/kestrel", token, {}, "original-deploy", 202), "succeeded")
                assert request(certificate + "/deployments/kestrel", token)["registered"]
            if mode in ("renewal-alerts", "renewal-attempt-recovery"):
                center = "/api/v1.0/event-alerts"
                types = {"certificate.renewal_failed", "certificate.renewal_exhausted"}

                def rows(route):
                    result = request(center + "/" + route, token)
                    assert "synthetic-sensitive" not in json.dumps(result) and "baseline.mb05.test" not in json.dumps(result)
                    return [item for item in result["items"] if item["type"] in types]

                def verify(child, status, operations):
                    wait_for(child, lambda: len(rows("events")) == 2 * len(operations), "certificate-events")
                    alerts = rows("alerts")
                    assert len(alerts) == 2 and {item["type"] for item in alerts} == types
                    for item in alerts:
                        assert item["status"] == status and item["occurrenceCount"] == 1
                        assert item["remediationTarget"]["resourceId"] == original["certificateId"]
                    events = rows("events")
                    for op, outcome in operations.items():
                        pair = [item for item in events if item["operationId"] == op]
                        assert {item["type"] for item in pair} == types
                        assert all(item["outcome"] == outcome and not item.get("evidence") for item in pair)
                    latest = next(reversed(operations))
                    for item in alerts:
                        assert any(e["eventId"] == item["lastEventId"] and e["operationId"] == latest
                                   and e["type"] == item["type"] for e in events)
                        if status == "resolved":
                            assert item["resolutionReason"] == "source-recovered"
                    return {item["type"]: (item["alertId"], item["lastEventId"]) for item in alerts}

                assert not rows("alerts")
                initial.terminate()
                assert initial.wait(timeout=15) == 0 and not healthy()
                fault = root / "response-fault"
                fault.write_text("reject-renewal")
                interrupt = mode == "renewal-attempt-recovery"
                ledger = root / "data/certificate-operations.json"
                if interrupt:
                    # Record a witness instead of the attempt. A failed owner holds its lease
                    # until termination. Kill only this fixture's dedicated offline process.
                    with sqlite3.connect(identity_db) as db:
                        db.executescript("""
                            CREATE TABLE interrupted_attempt(operation_id TEXT);
                            CREATE TRIGGER interrupt BEFORE INSERT ON certificate_renewal_attempts
                            BEGIN
                                INSERT INTO interrupted_attempt VALUES (NEW.operation_id);
                                SELECT RAISE(IGNORE);
                            END;
                        """)
                with process([server, "certificate-renewal-once"], "offline-alerts") as worker:
                    if interrupt:
                        with sqlite3.connect(identity_db) as db:
                            wait_for(worker, lambda: db.execute("SELECT 1 FROM interrupted_attempt").fetchone(),
                                     "offline-alerts", attempts=650)
                            worker.kill()
                            assert worker.wait(timeout=10) < 0
                            witness, = db.execute("SELECT operation_id FROM interrupted_attempt").fetchall()
                            assert not db.execute("SELECT 1 FROM certificate_renewal_attempts").fetchone()
                            db.executescript("DROP TRIGGER interrupt; DROP TABLE interrupted_attempt;")
                    else:
                        assert worker.wait(timeout=65) == 0
                assert not healthy() and (root / "order-rejected").exists()
                fault.write_text("")
                scan, = json.loads((root / "data/certificate-renewal-runs.json").read_bytes())
                assert scan["ExecutorId"] == "certificate.offline" and scan["CompletedAt"]
                failed, = scan["Operations"]
                if interrupt:
                    pending, = [op for op in json.loads(ledger.read_bytes()) if op.get("pendingAttempt")]
                    assert pending["pendingAttempt"]["maximumAttempts"] == 1 and pending["operationId"] == failed == witness[0]
                    print(f"PASS offline renewal {failed} interrupted before attempt commit", flush=True)
                outcomes = {failed: "failed"}
                # Replay must honor the budget in force when the independent
                # worker failed, even if the operator changed it before restart.
                env["Certificate__RenewalRetryMaxAttempts"] = "3"
                with process([server], "replay") as replay:
                    wait_for(replay, healthy, "replay")
                    token = login()
                    assert request(f"{certificates}/operations/{failed}", token)["state"] == "failed"
                    opened = verify(replay, "open", outcomes)
                    if interrupt:
                        assert not any(op.get("pendingAttempt") for op in json.loads(ledger.read_bytes()))
                        with sqlite3.connect(identity_db) as db:
                            assert db.execute("SELECT operation_id,reached_retry_limit FROM certificate_renewal_attempts").fetchall() == [(failed, 1)]
                    print(f"PASS offline renewal {failed} projected both incidents after retry limit changed from 1 to 3", flush=True)
                    success = terminal(token, request(certificate + "/renew", token, {}, "alerts-recovery", 202), "succeeded")
                    assert request(certificate, token)["fingerprintSha256"] != fingerprint
                    outcomes[success["operationId"]] = "recovered"
                    closed = verify(replay, "resolved", outcomes)
                    assert all(closed[k][0] == opened[k][0] and closed[k][1] != opened[k][1] for k in types)
                with process([server], "repeat") as repeat:
                    wait_for(repeat, healthy, "repeat")
                    token = login()
                    assert verify(repeat, "resolved", outcomes) == closed
                print(f"PASS manual renewal {success['operationId']} resolved both, no duplicates after restart", flush=True)
                return
            if mode == "offline-renewal":
                schedule = root / "data" / "certificate-renewal-runs.json"

                def once(name, expected):
                    with process([server, "certificate-renewal-once"], name) as worker:
                        status = worker.wait(timeout=65)
                        if status:
                            error = next((line for line in (root / f"{name}.stderr").read_text().splitlines()
                                          if line.startswith("Unhandled exception.")), "no exception")
                            raise RuntimeError(f"{name} exited {status}: {error}")
                    assert expected in (root / f"{name}.stdout").read_text(), name

                recovery_key = secrets.token_bytes(32)
                key_command("export", original["certificateId"], recovery_key, 75)
                key_command("export", None, recovery_key, 75)
                once("busy", "certificate.renewal_owner_busy")
                assert not schedule.exists() and healthy()
                initial.terminate()
                assert initial.wait(timeout=15) == 0 and not healthy()
                env["Modules__Certificates__Enabled"] = "false"
                once("disabled", "certificate.renewal_not_enabled")
                assert not schedule.exists()
                env["Modules__Certificates__Enabled"] = "true"
                ledger = root / "data" / "certificate-operations.json"
                witnessed = ledger.read_bytes()
                traffic = (root / "relay.log").read_bytes()
                try:
                    for case in ("missing", "empty", "duplicate", "changed"):
                        records = json.loads(witnessed)
                        if case == "missing":
                            ledger.unlink()
                        else:
                            if case == "empty":
                                records = []
                            elif case == "duplicate":
                                records.append(records[0])
                            else:
                                records[0]["idempotencyKey"] += "-changed"
                            ledger.write_text(json.dumps(records))
                        before = ledger.read_bytes() if ledger.exists() else None
                        with process([server, "certificate-renewal-once"], "ledger-" + case) as worker:
                            assert worker.wait(timeout=15) == 75, case
                        key_command("export", original["certificateId"], recovery_key, 78)
                        key_command("export", None, recovery_key, 78)
                        assert (ledger.read_bytes() if ledger.exists() else None) == before
                        assert not schedule.exists() and (root / "relay.log").read_bytes() == traffic
                finally:
                    ledger.write_bytes(witnessed)
                print("PASS missing, empty, duplicated and substituted certificate history refused before CA or key access", flush=True)
                for path, status in ((ledger, 75), (schedule, 78)):
                    probe = root / "alias"
                    probe.write_bytes(witnessed if path == ledger else b"[]")
                    path.unlink(missing_ok=True)
                    try:
                        for kind in ("hard", "symbolic", "dangling"):
                            if kind == "hard":
                                os.link(probe, path)
                            else:
                                path.symlink_to(probe if kind == "symbolic" else root / "absent")
                            with process([server, "certificate-renewal-once"], "alias-" + kind) as worker:
                                assert worker.wait(timeout=15) == status, (kind, status)
                            assert os.path.lexists(path) and (root / "relay.log").read_bytes() == traffic
                            path.unlink()
                        assert probe.read_bytes() == (witnessed if path == ledger else b"[]")
                    finally:
                        path.unlink(missing_ok=True)
                        probe.unlink()
                        if path == ledger:
                            ledger.write_bytes(witnessed)
                for path in (ledger, schedule):
                    Path(str(path) + ".tmp").symlink_to(root / "unrelated")
                print("PASS certificate ledger and schedule aliases refused before CA traffic", flush=True)
                folder = root / "material" / original["certificateId"]
                created = json.loads((folder / "current.json").read_bytes())["createdAt"]
                backup = verify_key_recovery(original["certificateId"], recovery_key)
                account_summary = verify_account_key(recovery_key, backup, original["certificateId"])
                once("offline", "certificate.renewal_scan_completed")
                assert not healthy()
                assert not (root / "unrelated").exists()
                for path in (ledger, schedule):
                    unused = Path(str(path) + ".tmp")
                    assert unused.is_symlink() and path.stat().st_mode & 0o777 == 0o600
                    unused.unlink()
                persisted = schedule.read_bytes()
                scan, = json.loads(persisted)
                assert scan["Scheduled"] and scan["CompletedAt"] and scan["ExecutorId"] == "certificate.offline"
                operation, = scan["Operations"]
                once("repeat", "certificate.renewal_not_due")
                assert schedule.read_bytes() == persisted
                with process([server], "after-offline") as resumed:
                    wait_for(resumed, healthy, "after-offline")
                    token = login()
                    receipt = request(f"{certificates}/operations/{operation}", token)
                    assert receipt["state"] == "succeeded", receipt.get("problemCode")
                    assert receipt["certificateId"] == original["certificateId"]
                    assert request(certificate, token)["fingerprintSha256"] != fingerprint
                    assert schedule.read_bytes() == persisted
                assert account_state() == account_summary
                print("PASS restored ACME identity renewed without registering or rotating the account", flush=True)
                updated = json.loads((folder / "current.json").read_bytes())
                assert updated["createdAt"] == created and updated["lastRenewalAt"] != created
                replacement = key_command("export", original["certificateId"], recovery_key, 0)
                new_key = folder / "versions" / updated["version"] / "private.key"
                new_key.unlink()
                key_command("restore-version", original["certificateId"], recovery_key + backup, 66)
                assert not new_key.exists()
                key_command("restore-version", original["certificateId"], recovery_key + replacement, 0)
                assert new_key.read_bytes() == (folder / "nginx-private.key").read_bytes()
                print("PASS offline renewal: busy, disabled, single slot, private CA, receipt and new leaf after restart", flush=True)
                return
            if mode == "ari-fallback":
                verify_ari_fallback(initial, token, certificate, fingerprint)
                return
            if mode == "schedule-ownership":
                conflict = interrupt_renewal_with_changed_challenge(initial, token, certificate)
            elif scheduled:
                operation, schedule, original_cancelled = verify_scheduled_drain(initial, token)
                persisted = schedule.read_bytes()
                with process([server], "restarted-server") as restarted:
                    wait_for(restarted, healthy, "restarted-server")
                    token = login()
                    deadline = time.monotonic() + 80
                    while "Certificate renewal scan deferred until" not in (root / "restarted-server.stdout").read_text():
                        assert restarted.poll() is None and time.monotonic() < deadline, "Restarted worker did not read the persisted schedule"
                        time.sleep(0.25)
                    receipt = request(f"{certificates}/operations/{operation}", token)
                    assert schedule.read_bytes() == persisted and receipt["state"] == "cancelled"
                    if original_cancelled is not None:
                        route = f"{certificates}/operations/{operation}"
                        assert receipt == original_cancelled == request(route + "/cancel", token, {})
                        order = request(route + "/acme-order", token)
                        assert order["operation"] == receipt and order["remoteStatus"] in ("pending", "ready")
                        print(f"PASS NATURAL RENEWAL ORIGINAL ORDER: operation={operation}; CA {order['remoteStatus']}", flush=True)
                    assert request(certificate, token)["fingerprintSha256"] == fingerprint
                    print(f"PASS NATURAL RENEWAL RESTART: operation={operation}; original receipt and next scan preserved", flush=True)
                return
            else:
                renew = certificate + "/renew"
                fault = root / "response-fault"
                if mode == "key-checkpoint":
                    (root / "capture-order-key-proof").touch()
                fault.write_text("certificate")
                signed = terminal(token, request(renew, token, {}, "signed-loss", 202), "failed")
                fault.write_text("order")
                missing = terminal(token, request(certificates, token, issue("missing.mb05.test"), "order-loss", 202), "failed")
                fault.write_text("")
                for receipt in (signed, missing):
                    assert receipt["stage"] == "interrupted" and receipt["problemCode"] == "certificate.operation_interrupted"
                assert (root / "truncated-certificate").read_text() == "200" and (root / "truncated-order").read_text() == "201"
                assert not list((root / "challenge").iterdir()), "HTTP-01 challenge cleanup must complete before terminal recovery"
        if mode == "schedule-ownership":
            verify_schedule_ownership(*conflict, certificate, fingerprint)
            return
        if mode == "cross-ca":
            original_directory = env["Certificate__DirectoryUrl"]
            ledger = root / "data" / "certificate-operations.json"
            ledger_before = ledger.read_bytes()
            ca_evidence = tuple(root / name for name in ("relay.log", "ca.log", "alternate-ca.log"))
            traffic_before = tuple(path.read_bytes() for path in ca_evidence)
            assert b"GET /dir" in traffic_before[2], "alternate CA HTTP request log is inactive"
            observe = f"{certificates}/operations/{signed['operationId']}/acme-order"
            env["Certificate__DirectoryUrl"] = "https://localhost:14002/dir"
            try:
                with process([server], "alternate-ca-server") as switched:
                    wait_for(switched, healthy, "alternate-ca-server")
                    token = login()
                    assert request(observe, token) == {"operation": signed, "remoteStatus": "identity-unavailable"}
                    assert request(observe + "/certificate", token) == {"operation": signed, "status": "identity-unavailable"}
                    assert request(renew, token, {}, "signed-loss", 202) == signed
                    assert request(certificate, token)["fingerprintSha256"] == fingerprint
            finally:
                env["Certificate__DirectoryUrl"] = original_directory
            assert ledger.read_bytes() == ledger_before
            assert tuple(path.read_bytes() for path in ca_evidence) == traffic_before
            print(f"PASS ACME DIRECTORY SWITCH: operation={signed['operationId']}; original receipt and deployed leaf retained; zero CA traffic", flush=True)
        with process([server], "restarted-server") as restarted:
            wait_for(restarted, healthy, "restarted-server")
            token = login()
            ledger = root / "data" / "certificate-operations.json"
            before = ledger.read_bytes()
            if recovery:
                def served_fingerprint(trust=None):
                    if trust is None:
                        trust = ssl.create_default_context(cafile=str(root / "issuance-root.pem"))
                    with socket.create_connection(("127.0.0.1", port), timeout=5) as connection:
                        with trust.wrap_socket(connection, server_hostname="baseline.mb05.test") as session:
                            return hashlib.sha256(session.getpeercert(binary_form=True)).hexdigest().upper()

                plan_route = f"{certificates}/operations/{signed['operationId']}/acme-order/certificate/kestrel-plan"
                active_fingerprint = served_fingerprint()
                request(plan_route, expected=401)
                # The established harness has a private /etc overlay. Use only a standard account for the refusal.
                assert any(line.split()[4] == "/etc" and " - overlay " in line
                           for line in Path("/proc/self/mountinfo").read_text().splitlines())
                standard = {"identifier": "rk-cert-" + secrets.token_hex(5), "password": secrets.token_urlsafe(32)}
                subprocess.run(["/usr/sbin/useradd", "-M", "-s", "/bin/bash", standard["identifier"]], check=True, timeout=8)
                subprocess.run(["/usr/sbin/chpasswd"], input=f"{standard['identifier']}:{standard['password']}\n",
                               text=True, check=True, timeout=8)
                request(plan_route, login(standard), expected=403, expected_problem="elevation-required")
                proof = request(plan_route, token)
                assert proof["status"] == "ready" and proof["target"] == "kestrel" and proof["operation"] == signed, proof
                assert proof["planToken"] and proof["issuedFingerprintSha256"] != proof["expectedActiveFingerprintSha256"]
                assert proof["expectedActiveFingerprintSha256"] == active_fingerprint == fingerprint.replace(":", "").upper()

                def require_drift_refusal():
                    traffic = (root / "relay.log").read_bytes()
                    refused = request(plan_route, token)
                    assert refused["operation"] == signed and refused["status"] == "active-version-changed" and not refused.get("planToken"), refused
                    if mode == "recovery-apply":
                        request(plan_route.removesuffix("/kestrel-plan") + "/kestrel-recovery", token,
                                {"planToken": proof["planToken"], "confirmed": True}, expected=409)
                        assert ledger.read_bytes() == before
                    assert (root / "relay.log").read_bytes() == traffic

                with sqlite3.connect(root / "identity.db") as database:
                    for table in ("certificate_records", "certificate_deployment_records"):
                        predicate = "certificate_id=?" if table == "certificate_records" else "certificate_id=? AND target_type='kestrel'"
                        version, = database.execute(f"SELECT current_version FROM {table} WHERE {predicate}", (signed["certificateId"],)).fetchone()
                        assert version == proof["expectedActiveVersion"]
                        database.execute(f"UPDATE {table} SET current_version=? WHERE {predicate}", ("f" * 32, signed["certificateId"]))
                        database.commit()
                        try:
                            require_drift_refusal()
                        finally:
                            database.execute(f"UPDATE {table} SET current_version=? WHERE {predicate}", (version, signed["certificateId"]))
                            database.commit()
                index = root / "material" / signed["certificateId"] / "current.json"
                original_index = index.read_bytes()
                changed_index = json.loads(original_index)
                assert changed_index["version"] == proof["expectedActiveVersion"]
                changed_index["version"] = "f" * 32
                index.write_text(json.dumps(changed_index))
                try:
                    require_drift_refusal()
                finally:
                    index.write_bytes(original_index)
                assert request(plan_route, token)["status"] == "ready"
                assert request(renew, token, {}, "signed-loss", 202) == signed
                assert ledger.read_bytes() == before and request(certificate, token)["fingerprintSha256"] == fingerprint
                assert served_fingerprint() == active_fingerprint
                print(f"PASS ACME KESTREL RECOVERY PLAN: operation={signed['operationId']}; active={proof['expectedActiveVersion']}; "
                      f"issued={proof['issuedFingerprintSha256']}; authority and drift gates preserved", flush=True)
                if mode in ("recovery-apply", "recovery-staged"):
                    apply_route = plan_route.removesuffix("/kestrel-plan") + "/kestrel-recovery"
                    apply_payload = {"planToken": proof["planToken"], "confirmed": True}
                    request(apply_route, login(standard), apply_payload, expected=403, expected_problem="elevation-required")
                    request(apply_route, token, {**apply_payload, "confirmed": False}, expected=400,
                            expected_problem="certificate.confirmation_required")
                    request(apply_route, token, {**apply_payload, "planToken": "invalid"}, expected=409)
                    stable_paths = (index, index.with_name("nginx-fullchain.pem"), index.with_name("nginx-private.key"))
                    stable_bytes = tuple(path.read_bytes() for path in stable_paths)
                    pending_write = ledger.with_suffix(".json.tmp")

                    def checkpoint():
                        record, = [item for item in json.loads(ledger.read_bytes()) if item["operationId"] == signed["operationId"]]
                        return record.get("kestrelRecovery")

                    def recovery_leases(token):
                        return request("/api/v1.0/server/modules/relaxkonos.certificates", token)["residency"]["activeLeases"]

                    if mode == "recovery-staged":
                        with sqlite3.connect(root / "identity.db") as database:
                            database.execute("BEGIN IMMEDIATE")
                            request(apply_route, token, apply_payload, expected=409)
                            database.rollback()
                        assert not checkpoint()["completed"] and served_fingerprint() == active_fingerprint
                        wait_for(restarted, lambda: recovery_leases(token) == 1, "staged-recovery-lease")
                        traffic = (root / "relay.log").read_bytes()
                        restarted.terminate()
                        assert restarted.wait(timeout=20) == 0
                        with process([server], "kestrel-recovery-staged") as recovered:
                            wait_for(recovered, healthy, "kestrel-recovery-staged")
                            token = login()
                            assert not checkpoint()["completed"] and served_fingerprint() == active_fingerprint
                            assert recovery_leases(token) == 1 and (root / "relay.log").read_bytes() == traffic
                            assert request(renew, token, {}, "signed-loss", 202) == signed
                            request(renew, token, {}, "staged-recovery-new-key", 409,
                                    expected_problem="certificate.kestrel_recovery_pending")
                            version = signed["operationId"].replace("-", "")
                            chain = index.parent / "versions" / version / "fullchain.pem"
                            saved_chain = chain.with_suffix(".held")
                            pending_ledger = ledger.read_bytes()
                            chain.rename(saved_chain)
                            try:
                                request(apply_route, token, apply_payload, expected=409)
                                assert not chain.exists()
                                chain.write_bytes(saved_chain.read_bytes() + b"\n")
                                request(apply_route, token, apply_payload, expected=409)
                                assert served_fingerprint() == active_fingerprint and recovery_leases(token) == 1
                                assert ledger.read_bytes() == pending_ledger and (root / "relay.log").read_bytes() == traffic
                            finally:
                                saved_chain.replace(chain)
                            expected = {"operation": signed, "status": "applied", "fingerprintSha256": proof["issuedFingerprintSha256"]}
                            assert request(apply_route, token, apply_payload) == expected
                            wait_for(recovered, lambda: recovery_leases(token) == 0, "completed-staged-recovery-lease")
                            assert checkpoint()["completed"] and served_fingerprint() == proof["issuedFingerprintSha256"]
                            assert request(apply_route, token, apply_payload) == expected
                            assert tuple(path.read_bytes() for path in stable_paths) == stable_bytes
                            assert (root / "relay.log").read_bytes() == traffic
                            print(f"PASS ACME KESTREL RECOVERY STAGED: operation={signed['operationId']}; "
                                  f"served={proof['issuedFingerprintSha256']}; refused missing and changed chain before explicit apply", flush=True)
                        return

                    with sqlite3.connect(root / "identity.db") as database, ThreadPoolExecutor(max_workers=1) as executor:
                        database.execute("BEGIN IMMEDIATE")
                        application = executor.submit(request, apply_route, token, apply_payload, expected=500)
                        try:
                            wait_for(restarted, lambda: checkpoint() is not None, "recovery-checkpoint", attempts=100)
                            assert not checkpoint()["completed"]
                            pending_write.mkdir()
                        finally:
                            database.rollback()
                        try:
                            application.result(timeout=10)
                            assert served_fingerprint() == proof["issuedFingerprintSha256"] and not checkpoint()["completed"]
                            wait_for(restarted, lambda: recovery_leases(token) == 1, "retained-recovery-lease")
                            restarted.kill()
                            assert restarted.wait(timeout=10) < 0
                        finally:
                            pending_write.rmdir()

                    traffic = (root / "relay.log").read_bytes()
                    version = signed["operationId"].replace("-", "")
                    chain = index.parent / "versions" / version / "fullchain.pem"
                    original_chain = chain.read_bytes()
                    with sqlite3.connect(root / "identity.db") as database:
                        deployed, = database.execute("SELECT kestrel_chain_sha256 FROM certificate_deployment_records "
                                                     "WHERE target_type='kestrel' AND current_version=?", (version,)).fetchone()
                    assert deployed == hashlib.sha256(original_chain).hexdigest().upper() == checkpoint()["chainHash"]
                    fallback = ssl.PEM_cert_to_DER_cert((root / "https.pem").read_text())
                    pending_ledger = ledger.read_bytes()

                    def verify_unavailable_recovery(fault, *, prefix=(), executable=server):
                        name = "kestrel-recovery-startup-" + fault
                        with process([executable], name, prefix=prefix) as drifted:
                            wait_for(drifted, healthy, name)
                            token = login()
                            assert served_fingerprint(management_tls) == hashlib.sha256(fallback).hexdigest().upper()
                            assert not checkpoint()["completed"] and recovery_leases(token) == 1
                            request(apply_route, token, apply_payload, expected=409)
                            assert request(renew, token, {}, "signed-loss", 202) == signed
                            request(renew, token, {}, "startup-drift-new-key", 409,
                                    expected_problem="certificate.kestrel_recovery_pending")
                            assert ledger.read_bytes() == pending_ledger
                            assert (root / "relay.log").read_bytes() == traffic

                    saved_chain = chain.with_suffix(".held")
                    chain.rename(saved_chain)
                    try:
                        verify_unavailable_recovery("missing-chain")
                        chain.symlink_to(saved_chain.name)
                        verify_unavailable_recovery("linked-chain")
                        chain.unlink()
                        chain.write_bytes(original_chain + b"\n")
                        verify_unavailable_recovery("changed-chain")
                    finally:
                        saved_chain.replace(chain)

                    # Keep the valid chain at the exact path and drop only the Server's
                    # ability to bypass its file permissions for this restart.
                    no_dac = ("/usr/bin/setpriv", "--bounding-set=-dac_override,-dac_read_search", "--")
                    # The upload staging parent is private to the SSH user.
                    # Use a fixture-owned copy so the reduced Server can load its binaries.
                    # Installed payloads link data to the host store, intentionally absent in this namespace.
                    restricted_server = shutil.copytree(
                        server.parent, root / "restricted-server", symlinks=True,
                        ignore=lambda directory, _: {"data"} if Path(directory) == server.parent else set(),
                    ) / server.name
                    mode = chain.stat().st_mode & 0o777
                    try:
                        chain.chmod(0)
                        denied = subprocess.run([*no_dac, "/bin/cat", str(chain)], capture_output=True, env=dict(env, LC_ALL="C"))
                        assert denied.returncode != 0 and b"Permission denied" in denied.stderr and not denied.stdout
                        verify_unavailable_recovery("unreadable-chain", prefix=no_dac, executable=restricted_server)
                    finally:
                        chain.chmod(mode)
                    assert chain.read_bytes() == original_chain

                    key = chain.with_name("private.key")
                    original_key = key.read_bytes()
                    old_key = chain.parent.with_name(proof["expectedActiveVersion"]) / "private.key"
                    try:
                        key.write_bytes(old_key.read_bytes())
                        verify_unavailable_recovery("wrong-key")
                    finally:
                        key.write_bytes(original_key)
                    with process([server], "kestrel-recovery-restarted") as recovered:
                        wait_for(recovered, healthy, "kestrel-recovery-restarted")
                        token = login()
                        assert checkpoint()["completed"]
                        wait_for(recovered, lambda: recovery_leases(token) == 0, "completed-recovery-lease")
                        terminal_bytes = ledger.read_bytes()
                        expected = {"operation": signed, "status": "applied", "fingerprintSha256": proof["issuedFingerprintSha256"]}
                        assert request(apply_route, token, apply_payload) == expected
                        assert request(apply_route, token, apply_payload) == expected
                        assert request(renew, token, {}, "signed-loss", 202) == signed
                        assert served_fingerprint() == proof["issuedFingerprintSha256"]
                        assert request(certificate, token)["fingerprintSha256"] == fingerprint
                        assert tuple(path.read_bytes() for path in stable_paths) == stable_bytes
                        assert ledger.read_bytes() == terminal_bytes and (root / "relay.log").read_bytes() == traffic
                        print(f"PASS ACME KESTREL RECOVERY APPLY: operation={signed['operationId']}; "
                              f"served={proof['issuedFingerprintSha256']}; missing, linked, changed and unreadable chain and wrong key refused before original recovery", flush=True)
                return
            if mode == "key-checkpoint":
                assert (root / "key-before-finalize").read_text() == signed["operationId"]
                assert b"PRIVATE KEY-----" not in before
                retained_keys = [item["operationId"] for item in json.loads(before) if item.get("protectedOrderKey")]
                assert retained_keys == [signed["operationId"]] and "protectedOrderKey" not in signed
                subprocess.run(["dotnet", str(tests), "--acme-order-key-proof", str(root), signed["operationId"]],
                               env=env, cwd=root, check=True, timeout=15)
                verify = f"{certificates}/operations/{signed['operationId']}/acme-order/certificate"
                request(verify, expected=401)
                request(f"{certificates}/operations/00000000-0000-4000-8000-000000000001/acme-order/certificate", token, expected=404)
                pem = (root / "original-issued-chain.pem").read_text().split("-----END CERTIFICATE-----", 1)[0] + "-----END CERTIFICATE-----"
                leaf = hashlib.sha256(ssl.PEM_cert_to_DER_cert(pem)).hexdigest().upper()
                assert request(verify, token) == {"operation": signed, "status": "verified", "fingerprintSha256": leaf}
                fault.write_text("replace-issued-chain")
                try:
                    assert request(verify, token) == {"operation": signed, "status": "identity-mismatch"}
                finally:
                    fault.write_text("")
                assert ledger.read_bytes() == before and request(certificate, token)["fingerprintSha256"] == fingerprint
                print(f"PASS ACME ORIGINAL CHAIN: operation={signed['operationId']}; verified={leaf}; wrong key refused", flush=True)
            for receipt, status, route, payload, key in (
                (signed, "valid", renew, {}, "signed-loss"),
                (missing, "identity-unavailable", certificates, issue("missing.mb05.test"), "order-loss"),
            ):
                observe = f"{certificates}/operations/{receipt['operationId']}/acme-order"
                request(observe, expected=401)
                if status == "valid":
                    verify_observation_disconnect(restarted, token, observe, receipt)
                assert request(observe, token) == {"operation": receipt, "remoteStatus": status}
                assert request(route, token, payload, key, 202) == receipt
                print(f"PASS AUTHENTICATED ACME RECEIPT: operation={receipt['operationId']}; observed={status}", flush=True)
            assert ledger.read_bytes() == before and request(certificate, token)["fingerprintSha256"] == fingerprint
            signed_route = f"{certificates}/operations/{signed['operationId']}/acme-order"
            verify_observation_disconnect(restarted, token, signed_route, signed, stop_server=True)
        with process([server], "drained-server") as drained:
            wait_for(drained, healthy, "drained-server")
            token = login()
            assert request(signed_route, token) == {"operation": signed, "remoteStatus": "valid"}
            assert ledger.read_bytes() == before and request(certificate, token)["fingerprintSha256"] == fingerprint
            print(f"PASS AUTHENTICATED ACME OBSERVATION SIGTERM: operation={signed['operationId']}; drained original CA task, same receipt after restart", flush=True)


run(*(Path(argument).resolve() for argument in sys.argv[1:4]), sys.argv[4])
