"""System checks. Docker mutation and restart fixtures require explicit flags. No credentials in argv or output."""
import http.client
import uuid
import json
import os
import re
from pathlib import Path
import subprocess
import sys
from collections import Counter

version, user = sys.argv[1:3]
pid = int(subprocess.check_output(["systemctl", "show", "relaxkonos-server", "-p", "MainPID", "--value"]))
assert Path(f"/proc/{pid}/exe").samefile(f"/opt/relaxkonos/versions/{version}/server/RelaxKonOS.Server")
token = None
draft_key = None
management = None


def bootstrap_context(cfg):
    import ssl
    bootstrap = subprocess.run(["openssl", "pkcs12", "-in", cfg["Kestrel__Certificates__Default__Path"],
                                "-nokeys", "-clcerts", "-passin", "stdin"], check=True, capture_output=True,
                               input=cfg["Kestrel__Certificates__Default__Password"] + "\n", text=True).stdout
    return ssl.create_default_context(cadata=bootstrap[bootstrap.index("-----BEGIN CERTIFICATE-----"):])


# Even anonymous route checks before the login prompt use this bootstrap.
if any(Path(f"/opt/test-{kind}-tablet").is_file() for kind in ("compose", "backup", "deployment", "records", "guardian")):
    if Path("/opt/test-guardian-tablet").is_file():
        assert sys.argv[3:] in (["--guardian-mobile"], ["--guardian-reinstall"], ["--guardian-restart"])
    elif Path("/opt/test-records-tablet").is_file():
        assert sys.argv[3:] in (["--tunnel-client"], ["--proxy-client"])
    elif Path("/opt/test-deployment-tablet").is_file():
        assert sys.argv[3:] == ["--deployment-uninstall"]
    elif Path("/opt/test-backup-tablet").is_file():
        assert sys.argv[3:] == ["--backup-removal"]
    else:
        assert sys.argv[3:] in (["--compose-retain"], ["--compose-discard"])
    assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
    cfg = dict(line.split("=", 1) for line in Path("/etc/relaxkonos/server.env").read_text().splitlines() if "=" in line)
    management = bootstrap_context(cfg)
    del cfg


def api(route, payload=None, expected=200, method=None, expected_problem=None, *, return_wire=False):
    client = (http.client.HTTPSConnection("127.0.0.1", 5000, timeout=60, context=management) if management else
              http.client.HTTPConnection("127.0.0.1", 5000, timeout=60))
    client.connect()
    try:
        port = client.sock.getsockname()[1]
        # Bind the already connected TCP peer to a socket held by the installed Core.
        def owned():
            rows = [line.split() for line in Path("/proc/net/tcp").read_text().splitlines()[1:]]
            sockets = {"socket:[" + row[9] + "]" for row in rows
                       if row[1] == "0100007F:1388" and row[2] == f"0100007F:{port:04X}" and row[3] == "01"}
            for path in Path(f"/proc/{pid}/fd").iterdir():
                try:
                    if os.readlink(path) in sockets:
                        return True
                except FileNotFoundError:
                    pass
            return False
        import time
        for attempt in range(101):
            if owned():
                break
            if attempt == 100:
                raise RuntimeError("Could not verify Core socket")
            time.sleep(.01)
        headers = {"Content-Type": "application/json"}
        if draft_key and (route in ("git/builds", "application-deployments/applications") or (route == "proxy-server/principals" and payload) or expected == 202 or route in ("proxy-server/runtime/actions/restart", "proxy-server/subscriptions") or route.endswith("/apply") or route.startswith("certificates/")):
            headers["Idempotency-Key"] = draft_key
        if token:
            headers["Authorization"] = "Bearer " + token
        client.request(method or ("POST" if payload else "GET"), "/api/v1.0/" + route,
                       json.dumps(payload) if payload else None, headers)
        resp = client.getresponse()
        raw = resp.read(8388608)
        if route.startswith("file-services/smb/") and resp.status in (200, 403):
            assert "no-store" in resp.getheader("Cache-Control", "").lower()
        if ("/uninstall/" in route or route.startswith(("browser/history/removal/", "proxy-server/ledger/retirement/"))) and 200 <= resp.status < 300:
            assert "no-store" in resp.getheader("Cache-Control", "").lower().split(",")
            assert resp.getheader("Referrer-Policy", "").lower() == "no-referrer"
        if (route in ("tailscale/status", "tailscale/control", "tunnels/profiles", "tunnels/frps") or route.startswith(("docker/image-imports/", "webservers/native", "docker/compose/projects/", "docker/container-changes/", "docker/network-removals/", "docker/network-creations/", "docker/volume-changes/", "docker/image-removals/", "docker/image-pulls/", "docker/container-creations/"))) and resp.status == 200:
            assert "no-store" in resp.getheader("Cache-Control", "").lower()
        if resp.status not in (expected if isinstance(expected, tuple) else (expected,)):
            if sys.argv[3:] == ["--backup-removal"]:
                code = json.loads(raw or b"{}").get("problemCode")
                if code and re.fullmatch("[a-z0-9_.-]{1,80}", code):
                    print("FAIL backup check", code)
            if route == "privileged/elevation":
                raise RuntimeError(f"Elevation failed: {json.loads(raw).get('problemCode')}")
            if route.startswith("proxy-subscriptions/"):
                raise RuntimeError(f"Anonymous subscription response {resp.status}, expected {expected}")
            raise RuntimeError(f"{route} status {resp.status}, expected {expected}")
        if route.startswith(("browser/bookmarks/removal/", "browser/bookmarks/uninstall/", "tunnels/uninstall/")) and resp.status == 200:
            assert "no-store" in resp.getheader("Cache-Control", "").lower()
        if re.fullmatch("certificates/[0-9a-f-]{36}", route) and method is None and not payload and resp.status == 200:
            assert "no-store" in resp.getheader("Cache-Control", "").lower()
        if route.startswith("git/builds/") and "/removal/" in route and resp.status == 200:
            assert "no-store" in resp.getheader("Cache-Control", "").lower()
            assert resp.getheader("Referrer-Policy", "").lower() == "no-referrer"
        if return_wire:
            return resp.status, raw
        if expected_problem:
            assert json.loads(raw)["problemCode"] == expected_problem
        if route.startswith("proxy-server/credentials/") and route.endswith("/export") and resp.status == 200:
            assert "no-store" in resp.getheader("Cache-Control", "").lower()
        if route.startswith("proxy/subscriptions/") and expected == 409 and "/removal/" not in route and "/uninstall/" not in route:
            assert json.loads(raw)["problemCode"] == "proxy.subscription_recovery_unavailable"
        if route.endswith(("/export-descriptor", "/restore-descriptor")) and expected in (400, 409):
            expected_problem = "backup-recovery." + ("key_unavailable" if expected == 409 else "restore_confirmation_required")
            assert json.loads(raw)["problemCode"] == expected_problem
        if expected not in (200, 202):
            return None
        return json.loads(raw)
    finally:
        client.close()


if sys.argv[3:] == ["--samba-host"]:
    import socket
    assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
    assert {item[1] for item in socket.if_nameindex()} == {"lo"}
    assert Path("/opt/linux_system_samba_live.py").is_file()
    route = "file-services/smb/"
    reads = ("status", "capabilities", "connection", "users")
    for path in reads:
        api(route + path, expected=401)
    password = sys.stdin.readline().strip()
    login = api("auth/login", dict(identifier=user, password=password, clientPlatform="linux",
                                   deviceName="Private Samba", clientVersion="1.0"))["tokens"]
    del password
    token = login["accessToken"]
    assert api(route + "status")["serviceActive"]
    capabilities = api(route + "capabilities")
    assert capabilities["serviceControlSupported"] and capabilities["sambaCredentialsSupported"]
    assert api(route + "connection")["port"] == 445
    assert any(item["username"] == user and item["enabled"] for item in api(route + "users"))

    def samba_pid():
        return int(subprocess.check_output(["systemctl", "show", "smbd.service", "-p", "MainPID", "--value"]))

    old = samba_pid()
    for path in ("stop", "start", "restart", "users/" + user + "/disable"):
        api(route + path, method="POST", expected=403, expected_problem="file-services.smb.elevation_required")
    assert old > 1 and samba_pid() == old
    print("PASS LinuxSystem Samba PAM four uncached reads, anonymous denied and four operations require elevation")
    helper = Path("/usr/local/lib/relaxkonos/privileged-helper/RelaxKonOS.PrivilegedHelper")
    assert helper.is_file() and user == "rktest"
    rule = Path("/etc/sudoers.d/rk-samba-fixture")

    def allow_helper():
        with rule.open("x") as policy:
            os.fchmod(policy.fileno(), 0o440)
            policy.write(f"rktest ALL=(root) {helper}\n")

    # System administrators get automatic SMB authorization, recomputed on every request.
    allow_helper()
    for action in ("stop", "start", "restart"):
        assert api(route + action, method="POST")["succeeded"]
        active = action != "stop"
        assert api(route + "status")["serviceActive"] == active
        current = samba_pid()
        assert (current > 1 and current != old) if active else current == 0
        old = current
    for action in ("disable", "enable"):
        assert api(route + "users/" + user + "/" + action, method="POST")["succeeded"]
        entry, = [item for item in api(route + "users") if item["username"] == user]
        assert entry["enabled"] == (action == "enable")
        test = subprocess.run(["smbclient", "//127.0.0.1/External$", "-m", "SMB3", "-A", "/opt/smb.auth", "-c", "ls"],
                              capture_output=True, timeout=10)
        if action == "enable":
            assert test.returncode == 0
        else:
            assert test.returncode != 0 and b"NT_STATUS_ACCOUNT_DISABLED" in test.stdout + test.stderr
    rule.unlink()
    api(route + "stop", method="POST", expected=403, expected_problem="file-services.smb.elevation_required")
    assert samba_pid() == old and api(route + "status")["serviceActive"]
    print("PASS LinuxSystem Samba account disable and enable matched SMB3, revoked Helper permission blocked stop")
    allow_helper()
    api("auth/logout", dict(refreshToken=login["refreshToken"]), expected=204)
    for path in reads:
        api(route + path, expected=401)
    api(route + "stop", method="POST", expected=401)
    assert samba_pid() == old
    rule.unlink()
    print("PASS LinuxSystem Samba elevated stop, start and restart matched systemd, logout blocked four reads and stop")
    sys.exit(0)


if sys.argv[3:] in (["--git-store"], ["--git-reset"], ["--git-remove"], ["--git-receipt"],
                    ["--git-history"], ["--git-history-receipt"], ["--git-authorize"]):
    assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
    assert Path("/opt/test-storage-only").is_file()
    route = "git/builds/credentials"
    api(route, expected=401)
    token = api("auth/login", dict(identifier=user, password=sys.stdin.readline().strip(), clientPlatform="linux",
                                   deviceName="Private Git storage", clientVersion="1.0"))["tokens"]["accessToken"]
    checkpoint = Path("/run/private-git-review.json")
    if sys.argv[3:] == ["--git-authorize"]:
        assert Path("/opt/test-git-uninstall").is_file()
        base = "git/builds/uninstall/"
        secret, = api(route)
        item, = api("git/builds")
        first = dict(dataId="git.credentials", recordId=secret["id"])
        second = dict(dataId="git.history", recordId=item["id"])
        api(base + "review?x=1", first, 400)
        api(base + "review", dict(first, path="untrusted"), 400)
        api(base + "review", dict(first, dataId="git.builds"), 400)
        online = api(route + "/" + secret["id"] + "/removal/review", method="POST")
        copied = {k: online[k] for k in ("planId", "expiresAt", "proof")}
        api(base + "authorize", dict(review=dict(copied, target=first), confirmedTarget=first), 409)

        def issue(target, prefix):
            review = api(base + "review", target)
            assert review["target"] == target
            body = dict(review=review, confirmedTarget=target)
            api(base + "authorize", dict(body, confirmedTarget=second if target == first else first), 400)
            grant = api(base + "authorize", body)
            assert grant["planId"] == review["planId"] and grant["target"] == target
            assert re.fullmatch(prefix + "-" + target["recordId"].replace("-", "") + "-[a-f0-9]{64}", grant["authorizationId"])
            api(base + "authorize", body, 409)
            return grant

        cancelled = issue(first, "gcr")["authorizationId"]
        api(base + "revoke", dict(authorizationId=cancelled), 204)
        grants = [issue(first, "gcr"), issue(second, "ghr")]
        assert api(route) == [secret] and api("git/builds") == [item]
        with checkpoint.open("w") as stream:
            os.fchmod(stream.fileno(), 0o600)
            json.dump(dict(cancelled=cancelled, grants=grants), stream)
        sys.exit(0)
    if sys.argv[3:] == ["--git-history"]:
        item, = api("git/builds")
        assert item["state"] == "cancelled" and item["logs"] == ["fixture-output"]
        path = "git/builds/" + item["id"] + "/removal/"
        review = api(path + "review", method="POST")
        assert review["dataId"] == "git.history" and review["operationId"] == item["id"]
        body = dict(review=review, confirmedDataId="git.history", confirmedOperationId=item["id"])
        api(path + "apply", dict(body, confirmedDataId="git.credentials"), 409)
        api(path + "apply?extra=1", body, 400)
        assert api("git/builds") == [item]
        receipt = {field: review[field] for field in ("operationId", "dataId", "planId")}
        assert api(path + "apply", body) == receipt and api(path + "apply", body) == receipt
        assert api("git/builds") == []
        api(route + "/removal/receipts/" + receipt["planId"], expected=404)
        with checkpoint.open("x") as stream:
            os.fchmod(stream.fileno(), 0o600)
            json.dump(receipt, stream)
        sys.exit(0)
    if sys.argv[3:] == ["--git-history-receipt"]:
        receipt = json.loads(checkpoint.read_bytes())
        assert api("git/builds/history/removal/receipts/" + receipt["planId"]) == receipt
        api("git/builds/" + receipt["operationId"], expected=404)
        draft_key = "removed-build-test"
        api("git/builds", dict(repositoryUrl="https://github.com/example/project.git", reference="refs/heads/main",
                               commitSha="a"*40, contextDirectory=".", dockerfile="Dockerfile"), 409,
            expected_problem="git-build.idempotency-conflict")
        assert api("git/builds") == []
        checkpoint.unlink()
        sys.exit(0)
    if sys.argv[3:] == ["--git-remove"]:
        old = json.loads(checkpoint.read_bytes())
        credential, = api(route)
        assert credential["id"] == old["credentialId"]
        path = route + "/" + credential["id"] + "/removal/"
        body = dict(review=old, confirmedDataId="git.credentials", confirmedCredentialId=credential["id"])
        api(path + "apply", body, 409)
        assert api(route) == [credential]
        review = api(path + "review", method="POST")
        receipt = {field: review[field] for field in ("credentialId", "dataId", "planId")}
        assert api(path + "apply", dict(body, review=review)) == receipt
        checkpoint.write_text(json.dumps(receipt))
        assert api(route) == []
        sys.exit(0)
    assert api(route) == []
    if sys.argv[3:] == ["--git-receipt"]:
        receipt = json.loads(checkpoint.read_bytes())
        assert api(route + "/removal/receipts/" + receipt["planId"]) == receipt
        checkpoint.unlink()
    if sys.argv[3:] == ["--git-store"]:
        import secrets
        value = secrets.token_urlsafe(40)
        created = api(route, dict(name="fixture", token=value))
        assert set(created) == {"id", "name"} and api(route) == [created]
        file = Path("/var/lib/relaxkonos/server/custom/git/builds.json")
        stored = file.read_bytes()
        assert value.encode() not in stored and json.loads(stored)["credentials"][0]["id"] == created["id"]
        review = api(route + "/" + created["id"] + "/removal/review", method="POST")
        with checkpoint.open("x") as stream:
            os.fchmod(stream.fileno(), 0o600)
            json.dump(review, stream)
    sys.exit(0)


if sys.argv[3:] == ["--deployment-uninstall"]:
    import runpy
    assert user == "rktest" and Path(__file__) == Path("/opt/recovery-roles.py")
    assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
    import stat
    response_fd = int(os.environ["RK_PRIVATE_DEPLOYMENT_FD"])
    assert response_fd > 2 and stat.S_ISFIFO(os.fstat(response_fd).st_mode)
    params = json.load(sys.stdin)
    token = api("auth/login", dict(identifier=user, password=params.pop("password"), clientPlatform="linux",
                                   deviceName="Deployment uninstall", clientVersion="1.0"))["tokens"]["accessToken"]

    def deployment_api(*args, **kwargs):
        global draft_key
        draft_key = uuid.uuid4().hex
        return api(*args, **kwargs)

    # Only the private parent process receives this response through a pipe.
    with os.fdopen(response_fd, "w") as response:
        json.dump(runpy.run_path("/opt/linux_system_deployment_live.py")["exercise"](deployment_api, params), response)
    sys.exit(0)

if sys.argv[3:] in (["--tailscale-disabled"], ["--tailscale-reviewed"]):
    assert user == "rktest" and Path(__file__) == Path("/opt/recovery-roles.py")
    assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
    enabled = sys.argv[3] == "--tailscale-reviewed"
    op = str(uuid.uuid4())
    reads = ["tailscale/status", "tailscale/control", "tailscale/login/operations/" + op + "/challenge"]
    writes = {}
    for login in (False, True):
        base = "tailscale/login/operations" if login else "tailscale/operations"
        operation = base + "/" + op
        reads.extend((operation, operation + "/recovery"))
        writes[base] = dict(operationId=op)
        if not login:
            writes[base].update(expectedRevision="A"*64, action="Disconnect")
        writes[operation + "/execute"] = dict(confirmed=True)
        writes[operation + "/recovery/close"] = dict(operationId=op, expectedRevision="A"*64, confirmed=True)

    def reject_writes(code):
        for route, body in writes.items():
            api(route, body, expected=code)

    anonymous = 401 if enabled else 404
    for route in reads:
        api(route, expected=anonymous)
    reject_writes(anonymous)
    print("PASS LinuxSystem Tailscale seven GET and six POST routes, HTTP", anonymous)
    if not enabled:
        raise SystemExit(0)
    password = sys.stdin.readline().rstrip("\r\n")

    def controller(name):
        return api("auth/login", dict(identifier=user, password=password, clientPlatform="linux",
                                      deviceName=name, clientVersion="1.0"))["tokens"]["accessToken"]

    token = controller("Tailscale review")
    assert api("privileged/elevation", dict(capability="HostNetworkChange",
               target="host/tailscale", password=password))["elevated"]
    reject_writes(400)
    print("PASS LinuxSystem PAM controller rejected obsolete Tailscale prepare, execute and close for control and login")
    observer = token
    token = controller("Tailscale takeover")
    api("tailscale/status")
    token = observer
    api("tailscale/status")
    reject_writes(403)
    print("PASS LinuxSystem Tailscale observer retained status, all six writes denied after takeover")
    raise SystemExit(0)


if sys.argv[3:] not in (["--nginx-component"], ["--nginx-retention"], ["--nginx-receipt"], ["--inbound-runtime"], ["--inbound-runtime-replay"], ["--inbound-orphan"], ["--inbound-handoff"], ["--inbound-receipt"], ["--inbound-retired"], ["--inbound-retire-start"], ["--inbound-retire-check"], ["--certificate-create"], ["--certificate-handoff"], ["--certificate-receipt"], ["--certificate-remove"], ["--certificate-import"], ["--proxy-activation"], ["--external-mihomo"], ["--foreign-ledger"], ["--empty-ledger"]):
    squid_listener = "gateway-proxy/squid/native/listener/"
    squid_unknown = dict(operationId="00000000-0000-0000-0000-000000000001")
    api(squid_listener + "apply", {"confirmed": False}, 401)
    api(squid_listener + "receipt", squid_unknown, 401)
    api("docker/compose/sources/fixture/uninstall/review", method="POST", expected=401)
    api("docker/compose/sources/fixture/uninstall/authorize", {"confirmed": False}, 401)
    api("docker/compose/sources/uninstall/revoke", {"authorizationId": "invalid"}, 401)
    api("docker/compose/projects/fixture/discard/review", method="POST", expected=401)
    api("docker/compose/projects/fixture/discard/apply", {"confirmed": True}, expected=401)
    api("docker/compose/projects/fixture/delete/review", method="POST", expected=401)
    api("docker/compose/projects/fixture/delete/apply", {"confirmed": True}, expected=401)
    api("tailscale/status", expected=401)
    api("webservers/native", expected=401)
    api("tailscale/control", expected=401)
    descriptor = "backup-recovery/applications/00000000-0000-0000-0000-000000000001/"
    api(descriptor + "export-descriptor", method="POST", expected=401)
    api(descriptor + "restore-descriptor", {"data": "AA==", "confirmed": True}, expected=401)
    subscription_backup = "proxy/subscriptions/00000000-0000-0000-0000-000000000001/backup"
    subscription_restore = "proxy/subscriptions/restore"
    invalid_backup = dict(data="AA==", sourceUrl="https://fixture.invalid/feed", confirmed=True)
    api(subscription_backup, method="POST", expected=401)
    api(subscription_restore, invalid_backup, expected=401)
    print("Ready for private PAM input", flush=True)
password = sys.stdin.readline().rstrip("\r\n")


def revoke_grant(root, code):
    path = root + "/uninstall/revoke"
    body = dict(authorizationId=code)
    api(path, dict(authorizationId="invalid"), 400)
    api(path, dict(authorizationId="tpf-" + uuid.uuid4().hex + "-" + "a" * 64), 400)
    api(path + "?extra=1", body, 400)
    api(path, dict(body, extra=True), 400)
    api(path, body, 204)
    api(path, body, 404)
    print("PASS", root, "private POST revoke, malformed, wrong type, query, extra field and reuse refused", flush=True)


def sign_in(device):
    return api("auth/login", dict(identifier=user, password=password, clientPlatform="linux",
                                  deviceName=device, clientVersion="1.0"))["tokens"]


if sys.argv[3:] in (["--nginx-component"], ["--nginx-retention"], ["--nginx-receipt"]):
    import runpy
    assert user == "rktest" and Path(__file__) == Path("/opt/recovery-roles.py")
    assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
    cfg = dict(line.split("=", 1) for line in Path("/etc/relaxkonos/server.env").read_text().splitlines() if "=" in line)
    management = bootstrap_context(cfg)
    token = sign_in("Nginx retention")["accessToken"]
    fixture = runpy.run_path("/opt/linux_nginx_retention_live.py")
    if sys.argv[3] == "--nginx-component":
        draft_key = str(uuid.uuid4())
        assert api("privileged/elevation", dict(capability="NginxInstall", target="nginx", password=password))["elevated"]
        fixture["uninstall_component"](api, draft_key)
    else:
        fixture["authorize"](api, sys.argv[3] == "--nginx-receipt")
    sys.exit(0)

if sys.argv[3:4] == ["--history-client"]:
    assert user == "rktest" and Path(__file__) == Path("/opt/recovery-roles.py")
    assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
    plan, retained = sys.argv[4:]
    assert re.fullmatch("uplan-[a-f0-9]{32}", plan) and re.fullmatch("[a-f0-9]{32}", retained)
    login = sign_in("Desktop history receipt")
    token = login["accessToken"]
    assert api("browser/history/removal/receipts/" + plan) == dict(planId=plan, dataId="browser.history", removed=2)
    assert api("browser/history") == []
    item, = api("browser/bookmarks")
    assert uuid.UUID(item["id"]).hex == retained and item["title"] == "Retained" and item["url"] == "https://retained.example/"
    api("browser/bookmarks/" + item["id"], method="DELETE", expected=204)
    assert not api("browser/bookmarks")
    api("auth/logout", dict(refreshToken=login["refreshToken"]), expected=204)
    print("PASS LinuxSystem desktop history receipt, empty history, retained bookmark ID and content after reinstall")
    sys.exit(0)


if sys.argv[3:4] == ["--bookmark-client"]:
    assert user == "rktest" and Path(__file__) == Path("/opt/recovery-roles.py")
    assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
    plan, = sys.argv[4:]
    assert re.fullmatch("uplan-[a-f0-9]{32}", plan)
    login = sign_in("Desktop bookmark receipt")
    token = login["accessToken"]
    assert api("browser/bookmarks/removal/receipts/" + plan) == dict(planId=plan, dataId="browser.bookmarks", removed=2)
    assert api("browser/bookmarks") == []
    api("auth/logout", dict(refreshToken=login["refreshToken"]), expected=204)
    print("PASS LinuxSystem desktop receipt for two bookmarks and empty account after reinstall")
    sys.exit(0)


if sys.argv[3:] == ["--proxy-client"]:
    assert user == "rktest" and Path(__file__) == Path("/opt/recovery-roles.py")
    assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
    control = Path("/opt/test-proxy-rows")
    saved = json.loads(control.read_text())
    login = sign_in("Proxy handoff verification")
    token = login["accessToken"]
    if "plans" not in saved:
        if Path("/opt/test-proxy-client").read_text() == "--proxy-retained-android":
            registration = api("managed-runtimes/mihomo/installation")["installation"]
            assert uuid.UUID(registration["installationId"]).int and registration["runtimeId"] == "mihomo"
        assert not api("proxy/profiles")
        for field, name in (("selected", "Selected"), ("keep", "Other")):
            _, raw = api("proxy/profiles", dict(name=name, engineId="mihomo"), 201, return_wire=True)
            profile = json.loads(raw)
            assert not profile["isActive"]
            saved[field] = profile["id"]
        assert saved["selected"] != saved["keep"]
        control.write_text(json.dumps(saved))
        print("PASS two distinct inactive Mihomo profiles created over HTTP")
    else:
        sub, draft = saved["plans"]
        receipt = api("proxy/subscriptions/removal/receipts/" + sub)
        assert receipt["planId"] == sub and receipt["subscriptionId"] == saved["orphan"] and receipt["profileMissing"]
        receipt = api("proxy/profiles/removal/receipts/" + draft)
        assert receipt["planId"] == draft and receipt["profileId"] == saved["selected"]
        assert not api("proxy/subscriptions/removal/orphans")
        keep, = api("proxy/profiles")
        assert keep["id"] == saved["keep"] and keep["name"] == "Other"
        path = "proxy/profiles/" + saved["keep"] + "/removal/"
        review = api(path + "review", method="POST")
        api(path + "apply", dict(review=review, confirmedProfileId=saved["keep"]))
        assert not api("proxy/profiles")
        print("PASS reinstalled LinuxSystem matched both receipts, neighbour retained and removed separately")
    api("auth/logout", dict(refreshToken=login["refreshToken"]), expected=204)
    sys.exit(0)


if sys.argv[3:] == ["--tunnel-client"]:
    import hashlib
    assert user == "rktest" and Path(__file__) == Path("/opt/recovery-roles.py")
    assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
    kind = Path("/opt/test-tunnel-client").read_text().strip()
    assert kind in ("profile", "definition")
    profile_only = kind == "profile"
    route = "tunnels/profiles"
    control = Path("/opt/tunnel-client.json")
    login = sign_in("Tunnel handoff verification")
    token = login["accessToken"]

    def add_profile(name, port):
        _, body = api(route, dict(name=name, host="127.0.0.1", port=port, authKind="token", tlsMode="default",
                                 runtimeMode="managed", externalExecutablePath=None), 201, return_wire=True)
        profile = json.loads(body)["id"]
        value = uuid.uuid4().hex
        api(route + "/" + profile + "/secret", dict(token=value, expectedRevision=1), 204, "PUT")
        return profile, hashlib.sha256(value.encode()).hexdigest()

    if not control.exists():
        assert not api(route) and not api("tunnels")
        profile, digest = add_profile("Selected", 17099)
        if profile_only:
            keep, digest = add_profile("Other", 17098)
            selected, remaining = profile, None
        else:
            keep = profile
            drafts = []
            for index in (1, 2):
                _, wire = api("tunnels", dict(serverProfileId=profile, name="Draft" + str(index), protocol="tcp",
                    localHost="127.0.0.1", localPort=2020+index, remotePort=2200+index, domain=None,
                    enabled=False, encryption=False, compression=False), 201, return_wire=True)
                drafts.append(json.loads(wire)["id"])
            selected, remaining = drafts
        with control.open("x") as out:
            os.fchmod(out.fileno(), 0o600)
            json.dump(dict(profile=profile, record=selected, remaining=remaining, keep=keep, digest=digest), out)
        api("auth/logout", dict(refreshToken=login["refreshToken"]), expected=204)
        print("PASS seeded distinct tunnel " + kind + " and neighbour through HTTP, preparation session ended")
    else:
        saved = json.loads(control.read_text())
        operation = str(uuid.UUID(saved["operation"]))
        expected = "tunnels.profiles" if profile_only else "tunnels.definitions"
        assert api("tunnels/removals/" + operation) == dict(operationId=operation, recordId=saved["record"],
            dataId=expected, revision=2 if profile_only else 1)
        assert [row["id"] for row in api(route)] == [saved["keep"]]
        assert [row["id"] for row in api("tunnels")] == ([] if profile_only else [saved["remaining"]])
        retained = api(route + "/" + saved["keep"])
        assert retained["tokenConfigured"] and retained["revision"] == 2
        assert hashlib.sha256(retained["token"].encode()).hexdigest() == saved["digest"]
        print("PASS reinstalled Core read Android " + kind + " receipt, neighbour and original profile authentication")

        def discard(record, profile, revision, target):
            review = api("tunnels/removals/review", dict(recordId=record, profileId=profile,
                                                        revision=revision, dataId=target))
            result = api("tunnels/removals/apply", dict(review=review, confirmedDataId=target))
            assert result["recordId"] == record and result["operationId"] == review["operationId"]
        if not profile_only:
            discard(saved["remaining"], saved["keep"], 1, "tunnels.definitions")
        discard(saved["keep"], saved["keep"], 2, "tunnels.profiles")
        assert not api(route) and not api("tunnels")
        print("PASS remaining records explicitly removed online before purge")
    sys.exit(0)


if sys.argv[3:] == ["--backup-removal"]:
    assert user == "rktest" and Path("/opt/test-backup-removal").is_file()
    control = Path("/opt/backup-receipt")
    store = "custom/backups" if Path("/opt/test-backup-custom").is_file() else "backup-recovery"
    api("backup-recovery/backups/" + str(uuid.uuid4()) + "/removal/review", expected=401, method="POST")
    batch = Path("/opt/test-backup-batch").is_file()
    multiple = batch or (Path("/opt/test-backup-custom").is_file() and Path("/opt/test-backup-client").is_file())
    backup_session = sign_in("Definition backup")
    token = backup_session["accessToken"]
    applications = "application-deployments/applications"
    if control.exists():
        state = json.loads(control.read_text())
        assert api(state["lookup"]) == state["receipt"]
        removed = api(state["offlineLookup"])
        assert removed["backupId"] == state["offlineId"] and removed["cleanupPending"] is False
        assert removed["planId"] == state["offlinePlan"]
        api("backup-recovery/backups/" + state["offlineId"], expected=404)
        if batch:
            additional = api(state["firstLookup"])
            assert additional["planId"] == state["firstPlan"] != state["offlinePlan"]
            assert additional["backupId"] == state["firstId"] and additional["cleanupPending"] is False
            api("backup-recovery/backups/" + state["firstId"], expected=404)
            print("PASS two independent backup receipts without pending cleanup after reinstall")
        print("PASS LinuxSystem sealed offline removal receipt available after reinstall")
        assert api(applications + "/" + state["application"])["application"]["name"] == "backup-fixture"
        assert not api("backup-recovery/availability")["available"]
        if multiple:
            sibling = state["otherManifest"]
            assert api("backup-recovery/backups/" + sibling["backupId"]) == sibling
            assert api("backup-recovery/applications/" + state["application"] + "/backups") == [sibling]
            print("PASS original secondary manifest remained intact and listed alone without the recovery key")
        print("PASS LinuxSystem reinstalled without recovery key, original controller account read receipt and source")
        sys.exit(0)
    assert api("backup-recovery/availability")["available"]
    draft_key = str(uuid.uuid4())
    app_id = api(applications, dict(name="backup-fixture", sourceKind="image", workloadKind="worker",
                                    readinessLevel="process", healthCheckPath=None))["id"]
    base = "backup-recovery/applications/" + app_id
    def create_backup():
        global draft_key
        draft_key = str(uuid.uuid4())
        item = api(base + "/definition-backups", expected=202, method="POST")
        assert item["state"].lower() == "verified"
        return str(uuid.UUID(item["backupId"]))
    def path(identity):
        return Path("/var/lib/relaxkonos/server") / store / "objects" / uuid.UUID(identity).hex / "definition.rkbr"
    first = create_backup()
    assert path(first).read_bytes().startswith(b"RKBR1")
    interim = [create_backup() for _ in range(2 if batch else 1)] if multiple else []
    selected = create_backup()
    assert not path(first).exists() and b"backup-fixture" not in path(selected).read_bytes()
    assert sorted(entry["backupId"] for entry in api(base + "/backups")) == sorted([selected] + interim)
    print("PASS LinuxSystem encrypted backup creation and automatic retention, limit", 1 + len(interim))
    draft_key = None
    route = "backup-recovery/backups/" + selected
    preflight = api(route + "/restore-preflight")
    assert preflight["canRestore"] and preflight["createsNewInstance"] and not preflight["blockers"]
    assert isinstance(preflight["restoreProof"], str) and 0 < len(preflight["restoreProof"]) <= 4096
    review = api(route + "/removal/review", method="POST")
    assert review["backupId"] == selected and review["applicationId"] == app_id
    request = dict(confirmedBackupId=selected, review=review)
    api(route + "/removal/apply", dict(request, confirmedBackupId=first), 409)
    assert path(selected).is_file()
    receipt = api(route + "/removal/apply", request)
    assert receipt["cleanupPending"] is False and receipt["backupId"] == selected and not path(selected).exists()
    assert receipt["planId"] == review["planId"]
    lookup = route + "/removal/receipts/" + receipt["planId"]
    assert api(lookup) == receipt
    api(route + "/removal/apply", request, 409)
    api(route, expected=404)
    assert sorted(entry["backupId"] for entry in api(base + "/backups")) == sorted(interim)
    assert api(applications + "/" + app_id)["application"]["name"] == "backup-fixture"
    offline = create_backup()
    sibling = None
    if multiple:
        newer = create_backup()
        extra = create_backup() if batch else None
        assert not any(path(item).exists() for item in interim) and path(offline).exists()
        sibling = api("backup-recovery/backups/" + newer)
        assert sibling["backupId"] == newer and sibling["applicationId"] == app_id
        expected = [offline, newer, extra] if batch else [offline, newer]
        assert sorted(entry["backupId"] for entry in api(base + "/backups")) == sorted(expected)
        print("PASS LinuxSystem three verified backups, selecting newest then oldest" if batch else
              "PASS LinuxSystem two verified backups for the same application, selected older backup")
    draft_key = None
    base = "backup-recovery/backups/" + offline
    immediate = api(base + "/removal/review", method="POST")
    api(base + "/uninstall/authorize", dict(review=immediate, confirmedBackupId=offline), 409)
    def approve(identity):
        base = "backup-recovery/backups/" + identity
        review = api(base + "/uninstall/review", method="POST")
        body = dict(review=review, confirmedBackupId=identity)
        api(base + "/removal/apply", body, 409)
        granted = api(base + "/uninstall/authorize", body)
        assert granted["backupId"] == identity and granted["planId"] == review["planId"]
        assert re.fullmatch("bdf-" + uuid.UUID(identity).hex + "-[0-9a-f]{64}", granted["authorizationId"])
        api(base + "/uninstall/authorize", body, 409)
        return granted
    revoked = approve(offline)["authorizationId"]
    revoke_grant("backup-recovery", revoked)
    grant = approve(offline)
    additional = {}
    if batch:
        first_grant = approve(extra)
        additional = dict(firstId=extra, firstPlan=first_grant["planId"], firstApproval=first_grant["authorizationId"],
                          firstLookup="backup-recovery/backups/" + extra + "/removal/receipts/" + first_grant["planId"])
    print("PASS backup uninstall review, authorize and revoke replies disallow storage and referrer disclosure")
    assert path(offline).exists()
    with control.open("x") as saved:
        os.fchmod(saved.fileno(), 0o600)
        json.dump(dict(lookup=lookup, receipt=receipt, application=app_id, otherManifest=sibling,
            offlineId=offline, offlineLookup=base + "/removal/receipts/" + grant["planId"], offlinePlan=grant["planId"],
            revoked=revoked, authorization=grant["authorizationId"], **additional), saved)
    if Path("/opt/test-backup-client").is_file():
        revoke_grant("backup-recovery", grant["authorizationId"])
        if batch:
            revoke_grant("backup-recovery", first_grant["authorizationId"])
        api("auth/logout", dict(refreshToken=backup_session["refreshToken"]), expected=204)
    print("PASS LinuxSystem separate online and uninstall purposes, approval replay refused and authorization revoked")
    print("PASS LinuxSystem preflight, mismatched confirmation rejected, deletion, replay rejected, source preserved")
    sys.exit(0)


if sys.argv[3:] in (["--guardian-mobile"], ["--guardian-reinstall"], ["--guardian-restart"]):
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    script = Path('/opt/linux_guardian_mobile.py')
    exec(compile(script.read_bytes(), script.name, 'exec'))
    raise SystemExit(0)

def tunnel_approvals():
    import hashlib
    fixed = Path("/opt/tunnel-handoff")
    route = "tunnels/profiles"
    def select(target):
        kind = target["dataId"]
        def confirm(path):
            response = api("tunnels/" + path + "/review", target)
            assert all(response[k] == v for k, v in target.items())
            return dict(review=response, confirmedDataId=kind)
        authorize = "tunnels/uninstall/authorize"
        api(authorize, confirm("removals"), 409)
        request = confirm("uninstall")
        api("tunnels/removals/apply", request, 409)
        revoked = api(authorize, request)
        revoke = "tunnels/uninstall/revoke"
        api(revoke, dict(authorizationId="invalid"), 400)
        api(revoke + "?extra=test", dict(authorizationId=revoked["authorizationId"]), 400)
        api(revoke, dict(authorizationId=revoked["authorizationId"]), 204)
        api(revoke, dict(authorizationId=revoked["authorizationId"]), 404)
        print("PASS protected tunnel review, grant and POST revoke with malformed, query and repeated approval refused")
        api(authorize, request, 409)
        grant = api(authorize, confirm("uninstall"))
        prefix = "tdf-" if kind == "tunnels.definitions" else "tpf-"
        assert grant["recordId"] == target["recordId"] and grant["dataId"] == kind
        assert re.fullmatch(prefix + uuid.UUID(target["recordId"]).hex + "-[0-9a-f]{64}", grant["authorizationId"])
        return grant
    if fixed.exists():
        saved = json.loads(fixed.read_text())
        for expected in saved["receipts"]:
            assert api("tunnels/removals/" + expected["operationId"]) == expected
        current = api(route + "/" + saved["id"])
        assert current["tokenConfigured"] and hashlib.sha256(current["token"].encode()).hexdigest() == saved["digest"]
        print("PASS reinstalled Core read both tunnel receipts and retained the original profile token", flush=True)
        return [select(dict(recordId=saved["id"], profileId=saved["id"], revision=current["revision"],
                            dataId="tunnels.profiles"))]
    assert not api(route)
    _, body = api(route, dict(name="Offline", host="127.0.0.1", port=17099, authKind="token", tlsMode="default",
                              runtimeMode="managed", externalExecutablePath=None), 201, return_wire=True)
    identity = json.loads(body)["id"]
    value = uuid.uuid4().hex
    api(route + "/" + identity + "/secret", dict(token=value, expectedRevision=1), 204, "PUT")
    grants, receipts = [], []
    for index in (1, 2):
        _, wire = api("tunnels", dict(serverProfileId=identity, name="Draft" + str(index), protocol="tcp",
            localHost="127.0.0.1", localPort=2020+index, remotePort=2200+index, domain=None,
            enabled=False, encryption=False, compression=False), 201, return_wire=True)
        draft = json.loads(wire)
        target = dict(recordId=draft["id"], profileId=identity, revision=draft["revision"], dataId="tunnels.definitions")
        grant = select(target)
        receipts.append(dict(operationId=grant["operationId"], dataId=grant["dataId"], recordId=grant["recordId"],
                             revision=draft["revision"]))
        grants.append(grant)
    api("tunnels/uninstall/review", dict(recordId=identity, profileId=identity, revision=2, dataId="tunnels.profiles"), 409)
    fixed.write_text(json.dumps(dict(id=identity, digest=hashlib.sha256(value.encode()).hexdigest(), receipts=receipts)))
    print("PASS live tunnel review purpose, replay and non-empty profile refusal", flush=True)
    return grants


def history_uninstall(state=None):
    path = "browser/history"
    endpoint = path + "/uninstall/"
    visit = dict(title="Visit", url="https://visit.example.test/")
    if state is not None:
        assert not api(path)
        if state:
            plan = state["history"]["planId"]
            assert api(path + "/removal/receipts/" + plan) == dict(planId=plan, dataId="browser.history", removed=1)
            print("PASS LinuxSystem restored identity read history receipt and empty history", flush=True)
        api(path, visit, 201)
    else:
        assert api(path)[0]["visitCount"] == 2
    api(path, method="DELETE", expected=405)
    online = dict(review=api(path + "/removal/review", method="POST"), confirmedDataId="browser.history")
    api(endpoint + "authorize", online, 409)
    pending = dict(review=api(endpoint + "review", method="POST"), confirmedDataId="browser.history")
    api(path + "/removal/apply", pending, 409)
    approval = api(endpoint + "authorize", pending)
    assert approval["planId"] == pending["review"]["planId"] and approval["count"] == 1
    assert re.fullmatch("hst-[a-f0-9]{64}", approval["authorizationId"])
    if state == {}:
        revoke_grant(path, approval["authorizationId"])
        api(endpoint + "authorize", pending, 409)
        pending["review"] = api(endpoint + "review", method="POST")
        approval = api(endpoint + "authorize", pending)
        api(path, visit, 201)
        api(path + "/removal/apply", online, 409)
        print("PASS LinuxSystem same URL visit invalidated history review, retired DELETE and purpose checks", flush=True)
    return approval


def proxy_approvals(bookmark, previous=None):
    if not Path("/opt/test-proxy-uninstall").is_file():
        bookmark["history"] = history_uninstall(previous)
        return bookmark
    filename = Path("/opt/test-proxy-rows")
    state = json.loads(filename.read_text())
    if "previous" in state:
        for target, item in state["previous"].items():
            receipt = api("proxy/" + target + "/removal/receipts/" + item["planId"])
            assert receipt["planId"] == item["planId"] and receipt[item["property"]] == item["recordId"]
        print("PASS reinstalled LinuxSystem verified both proxy receipts", flush=True)

    _, raw = api("proxy/profiles", dict(name="Uninstall fixture", engineId="mihomo"), 201, return_wire=True)
    profile = json.loads(raw)
    assert not profile["isActive"]
    approved = {}
    for kind, record, field in (("profiles", profile["id"], "ProfileId"),
                                 ("subscriptions", state["orphan"], "SubscriptionId")):
        route = "proxy/" + kind + "/" + record
        def confirm(action):
            review = api(route + "/" + action + "/review", method="POST")
            assert review[field[0].lower()+field[1:]] == record
            return {"review": review, "confirmed" + field: record}
        def authorize(request):
            result = api(route + "/uninstall/authorize", request)
            assert result["recordId"] == record and result["dataId"] == "proxy." + kind
            assert result["planId"] == request["review"]["planId"]
            prefix = "prf-" if kind == "profiles" else "sub-"
            assert re.fullmatch(prefix + uuid.UUID(record).hex + "-[a-f0-9]{64}", result["authorizationId"])
            return result
        api(route + "/uninstall/authorize", confirm("removal"), 409)
        request = confirm("uninstall")
        api(route + "/removal/apply", request, 409)
        revoked = authorize(request)
        revoke_grant("proxy", revoked["authorizationId"])
        api(route + "/uninstall/authorize", request, 409)
        approved[kind] = authorize(confirm("uninstall"))
        approved[kind]["property"] = field[0].lower()+field[1:]
    print("PASS proxy profile and orphan subscription purpose isolation, cancellation and replay refusal", flush=True)
    bookmark["proxy"] = approved
    if Path("/opt/test-tunnel-uninstall").is_file():
        bookmark["tunnels"] = tunnel_approvals()
    return bookmark


if sys.argv[3:] == ["--bookmark-uninstall"]:
    assert user == "rktest" and Path(__file__) == Path("/opt/recovery-roles.py")
    assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
    control = Path("/opt/bookmark-test")
    previous = json.loads(control.read_text()) if control.exists() else None
    bookmarks = "browser/bookmarks"
    endpoint = bookmarks + "/uninstall/"
    api(endpoint + "review", method="POST", expected=401)
    token = sign_in("Bookmark uninstall")["accessToken"]
    assert api(bookmarks) == []
    if previous:
        receipt = api(bookmarks + "/removal/receipts/" + previous["planId"])
        assert receipt == dict(planId=previous["planId"], dataId="browser.bookmarks", removed=2)
        print("PASS reinstalled Core read exact content-free step 6 receipt", flush=True)
    api(bookmarks, dict(title="First", url="https://first.example.test/"), 201)

    def review(kind="uninstall"):
        plan = api(bookmarks + "/" + kind + "/review", method="POST")
        return dict(review=plan, confirmedDataId="browser.bookmarks")

    def authorize(req):
        approval = api(endpoint + "authorize", req)
        assert approval["planId"] == req["review"]["planId"] and approval["count"] == req["review"]["count"]
        assert re.fullmatch("bkm-[a-f0-9]{64}", approval["authorizationId"])
        return approval

    api(endpoint + "authorize", review("removal"), 409)
    pending = review()
    api(bookmarks + "/removal/apply", pending, 409)
    api(endpoint + "authorize", dict(pending, confirmedDataId="platform.data"), 409)
    revoked = authorize(pending)["authorizationId"]
    revoke_grant(bookmarks, revoked)
    api(endpoint + "authorize", pending, 409)
    changed = authorize(review())["authorizationId"]
    api(bookmarks, dict(title="Second", url="https://second.example.test/"), 201)
    if not previous:
        with control.open("x") as f:
            os.fchmod(f.fileno(), 0o600)
            invalid = dict(revoked=revoked, changed=changed)
            if not Path("/opt/test-proxy-uninstall").is_file():
                invalid["history"] = history_uninstall({})["authorizationId"]
            json.dump(invalid, f)
    else:
        control.write_text(json.dumps(proxy_approvals(authorize(review()), previous)))
    print("PASS wrong purpose, wrong target and cancelled approval replay rejected", flush=True)
    sys.exit(0)

if sys.argv[3:] == ["--bookmark-refresh"]:
    assert user == "rktest" and Path(__file__) == Path("/opt/recovery-roles.py")
    assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
    token = sign_in("Bookmark refresh")["accessToken"]
    approval = api("browser/bookmarks/uninstall/review", method="POST")
    assert approval["count"] == 2
    granted = api("browser/bookmarks/uninstall/authorize", dict(review=approval, confirmedDataId="browser.bookmarks"))
    Path("/opt/bookmark-test").write_text(json.dumps(proxy_approvals(granted)))
    sys.exit(0)

if sys.argv[3:] == ["--external-mihomo"]:
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    assert Path('/opt/mihomo').is_file() and user == 'rktest'
    api("proxy/subscriptions", expected=401)
    token = sign_in("External runtime")["accessToken"]
    assert api("proxy/profiles") == []
    assert api("proxy/subscriptions") == []
    print("PASS authenticated empty profiles and subscriptions")
    sys.exit(0)


if sys.argv[3:] in (["--foreign-ledger"], ["--empty-ledger"]):
    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    assert Path('/opt/foreign').is_dir() and user == 'rktest'
    token = sign_in("Isolated recipient")["accessToken"]
    if sys.argv[3] == "--empty-ledger":
        assert api("proxy-server/credentials") == []
        sys.exit(0)
    grant = str(uuid.UUID(Path('/opt/foreign/grant-id').read_text()))
    rejected = dict(expected=409, expected_problem="proxy_server.recovery_required")
    api("proxy-server/credentials", **rejected)
    api("proxy-server/credentials/" + grant + "/export", dict(credentialId=grant, format="uri"), **rejected)
    draft_key = uuid.uuid4().hex
    api("proxy-server/subscriptions", dict(credentialId=grant, formats=["uri"]), **rejected)
    draft_key = uuid.uuid4().hex
    api("proxy-server/runtime/actions/restart", method="POST", **rejected)
    sys.exit(0)


if sys.argv[3:] == ["--proxy-activation"]:
    import time

    assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
    assert Path('/opt/expiry-private-boot').is_file() and user == 'rktest'
    actions = "proxy-server/runtime/actions/"
    api(actions + "restart", method="POST", expected=401)
    if Path("/opt/nginx-clients").is_dir():
        import runpy
        verify_clients = runpy.run_path("/opt/nginx_client_handoff.py")["verify_clients"]

        def runtime_pid():
            return int(subprocess.check_output(["systemctl", "show", "relaxkonos-sing-box", "-p", "MainPID", "--value"]))

        processes = [runtime_pid()]
        def verify_restart(_):
            processes.append(runtime_pid())
        verify_clients(password, verify_restart, core_port=5000)
        assert all(processes) and len(set(processes[:3])) == 3 and processes[2] == processes[3]
        print("PASS desktop and Android independently restarted sing-box, former controller left process unchanged")
    session = sign_in("Expiry activation")
    token = session["accessToken"]
    credentials = api("proxy-server/credentials")
    live, = [item["id"] for item in credentials if item["applied"]]
    expired = [item["id"] for item in credentials if not item["applied"]]
    assert len(expired) == 3

    def export(identity, expected):
        return api("proxy-server/credentials/" + identity + "/export", dict(credentialId=identity, format="uri"),
                   expected, expected_problem="proxy_server.credential_unavailable" if expected == 400 else None)

    def read_only(operation):
        assert api("proxy-server/operations/" + operation)["state"].lower() == "succeeded"
        api(actions + "restart", method="POST", expected=403)
        export(live, 403)

    try:
        for identity in expired:
            export(identity, 400)
        assert export(live, 200)["content"].startswith("vless://")
        for action in ("stop", "start", "restart"):
            if action == "restart":
                first = session
                token = None
                session = sign_in("Expiry successor")
                del password
                token = first["accessToken"]
                read_only(operation)
                refreshed = api("auth/refresh", dict(refreshToken=first["refreshToken"]))["tokens"]
                token = refreshed["accessToken"]
                read_only(operation)
                api("auth/logout", dict(refreshToken=refreshed["refreshToken"]), expected=204)
                api("proxy-server/operations/" + operation, expected=401)
                token = session["accessToken"]
                assert export(live, 200)["content"].startswith("vless://")
                print("PASS proxy handover, former controller and refresh denied restart and export, logout denied receipt")
            draft_key = uuid.uuid4().hex
            def dispatch():
                return api(actions + action, method="POST", expected=202)["operationId"]
            operation = dispatch()
            for _ in range(120):
                receipt = api("proxy-server/operations/" + operation)
                assert receipt["kind"] == "proxy_server.runtime.action." + action
                if receipt["state"].lower() not in ("queued", "running"):
                    break
                time.sleep(.2)
            assert receipt["state"].lower() == "succeeded", (action, receipt["state"], receipt.get("problemCode"))
            assert dispatch() == operation
            active = subprocess.check_output(["systemctl", "show", "relaxkonos-sing-box", "-p", "MainPID", "--value"])
            assert bool(int(active)) == (action != "stop")
            print("PASS authenticated proxy", action, operation, "replayed with original receipt")
        for identity in expired:
            export(identity, 400)
        assert export(live, 200)["content"].startswith("vless://")
        print("PASS three expired exports denied, authorized no-store URI export before and after restart")
    finally:
        token = session["accessToken"]
        api("auth/logout", dict(refreshToken=session["refreshToken"]), expected=204)
    raise SystemExit(0)


if sys.argv[3:4] == ["--docker-tablet"]:
    import runpy
    def use_session(session):
        global token
        token = session["accessToken"] if session else None
    verify = runpy.run_path(str(Path(__file__).with_name("linux_docker_tablet.py")))["verify"]
    verify(api, sign_in, use_session, *sys.argv[4:])
    sys.exit(0)


if sys.argv[3:] == ["--certificate-import"]:
    import hashlib
    import socket
    import sqlite3
    import ssl
    import time

    exchange = Path("/opt/exchange")
    assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
    assert exchange.stat().st_mode & 0o777 == 0o700 and exchange.stat().st_uid == 0
    cli = Path(f"/proc/{pid}/exe").resolve(strict=True)
    cfg = dict(line.split("=", 1) for line in Path("/etc/relaxkonos/server.env").read_text().splitlines() if "=" in line)
    cfg.update(PATH="/usr/bin:/bin", DOTNET_ENVIRONMENT="Production", ASPNETCORE_ENVIRONMENT="Production")
    # Trust the platform's test bootstrap only for management. Use the independent
    # private CA root and the source leaf fingerprint after the explicit deployment.
    management = bootstrap_context(cfg)
    destination = str(uuid.UUID(cfg["Observability__InstanceId"]))
    (exchange / "target").write_text(destination)
    until = time.monotonic() + 240
    while not (exchange / "incoming").exists():
        assert time.monotonic() < until, "No cross-host transfer received"
        time.sleep(.25)
    incoming = (exchange / "incoming").read_bytes()
    assert 32 < len(incoming) < 3000000
    packet = json.loads(incoming[32:])
    pins = packet["pins"]
    assert pins[1] == destination and hashlib.sha256(incoming[:32]).hexdigest().upper() == pins[7]
    cid = str(uuid.UUID(pins[2]))
    Path("/opt/pins.json").write_text(json.dumps(pins))
    server = Path("/var/lib/relaxkonos/server")
    material = server / "managed-certificates" / cid
    assert not material.exists()
    subprocess.run(["systemctl", "stop", "relaxkonos-server.service"], check=True, timeout=35)

    def restore(expected):
        result = subprocess.run([cli, "certificate-transfer", "import", *pins], cwd=cli.parent,
                                user=991, group=991, extra_groups=[], env=cfg,
                                input=incoming[:32] + packet["bundle"].encode(), capture_output=True, timeout=15)
        assert result.returncode == expected and not result.stdout, (result.returncode, expected)

    restore(0)
    restore(66)
    version_root = material / "versions" / json.loads((material / "current.json").read_bytes())["version"]
    assert (version_root / "private.key").stat().st_mode & 0o777 == 0o600
    assert (material / "nginx-private.key").stat().st_mode & 0o777 == 0o600
    chain = (version_root / "fullchain.pem").read_bytes()
    assert chain.count(b"BEGIN CERTIFICATE") >= 2 and hashlib.sha256(chain).hexdigest().upper() == pins[6]
    db = sqlite3.connect(f"file:{server}/relaxkonos.db?mode=ro", uri=True)
    assert not db.execute("SELECT 1 FROM acme_account_records").fetchone()
    assert not db.execute("SELECT 1 FROM certificate_deployment_records").fetchone()
    assert db.execute("SELECT kind, contact_email FROM certificate_records").fetchall() == [("Imported", None)]
    print("PASS full chain, private permissions, no ACME identity, no bindings and replay refused", flush=True)

    def start_core():
        subprocess.run(["systemctl", "start", "relaxkonos-server.service"], check=True, timeout=40)
        # Type=simple can report a PID before exec. Verify identity once the new listener exists.
        for _ in range(100):
            try:
                with socket.create_connection(("127.0.0.1", 5000), timeout=1):
                    current = int(subprocess.check_output(["systemctl", "show", "relaxkonos-server", "-p", "MainPID", "--value"]))
                    assert current and current != pid and Path(f"/proc/{current}/exe").samefile(cli)
                    return current
            except ConnectionRefusedError:
                time.sleep(.2)
        raise RuntimeError("No listener")

    pid = start_core()
    token = sign_in("ACME leaf recipient")["accessToken"]
    public = api("certificates/" + cid)
    assert public["kind"] == "imported" and public["fingerprintSha256"].replace(":", "") == pins[5]
    for action in ("renew", "revoke"):
        assert api("privileged/elevation", dict(capability="Certificate" + action.title(),
                   target=f"certificates/{cid}/{action}", password=password))["elevated"]
        draft_key = str(uuid.uuid4())
        api(f"certificates/{cid}/{action}", {"confirmed": True} if action == "revoke" else None,
            expected=409, method="POST", expected_problem="certificate.imported_unmanaged")
    assert not db.execute("SELECT 1 FROM certificate_operations").fetchone()
    print("PASS authorized renew and revoke refused before queuing operations", flush=True)
    assert api("privileged/elevation", dict(capability="CertificateReplaceServerHttps",
               target=f"certificates/{cid}/server-https", password=password))["elevated"]
    draft_key = str(uuid.uuid4())
    response = api(f"certificates/{cid}/deployments/kestrel", method="POST", expected=202)
    operation = str(uuid.UUID(response["operationId"]))
    for _ in range(120):
        state = db.execute("SELECT state FROM certificate_operations WHERE operation_id=?", (operation,)).fetchone()
        if state and state[0].lower() == "succeeded":
            break
        time.sleep(.25)
    assert state and state[0].lower() == "succeeded", state
    print("PASS authorized HTTPS deployment", operation, flush=True)
    trusted = ssl.create_default_context(cadata=packet["trust"] + "\n")

    def handshake():
        with socket.create_connection(("127.0.0.1", 5000), timeout=6) as channel:
            with trusted.wrap_socket(channel, server_hostname="renewal.mb05.test") as tls:
                assert hashlib.sha256(tls.getpeercert(True)).hexdigest().upper() == pins[5]
                tls.sendall(b"GET /healthz HTTP/1.1\r\nHost: renewal.mb05.test\r\nConnection: close\r\n\r\n")
                assert tls.makefile("rb").readline().startswith(b"HTTP/1.1 200 ")
        print("PASS private CA, hostname, source leaf and HTTPS health", flush=True)

    handshake()
    subprocess.run(["systemctl", "stop", "relaxkonos-server.service"], check=True, timeout=35)
    pid = start_core()
    handshake()
    if (exchange / "synchronize-revocation").is_file():
        (exchange / "deployed").write_text(cid)
        until = time.monotonic() + 65
        while not (exchange / "notice").is_file():
            assert time.monotonic() < until, "Missing source revocation"
            time.sleep(.25)
        notice = (exchange / "notice").read_bytes()
        assert 32 < len(notice) < 3000000
        message = json.loads(notice[32:])
        reviewed = message["pins"]
        assert reviewed[:7] == pins[:7] and pins[7] != reviewed[7]
        assert hashlib.sha256(notice[:32]).hexdigest().upper() == reviewed[7]

        def invalidate(key, expected):
            result = subprocess.run([cli, "certificate-transfer", "import-revocation", *reviewed],
                                    cwd=cli.parent, user=991, group=991, extra_groups=[], env=cfg,
                                    input=key + message["bundle"].encode(), capture_output=True, timeout=15)
            assert result.returncode == expected and not result.stdout, (result.returncode, expected)

        def state_and_revision():
            return db.execute("SELECT status, revision FROM certificate_records WHERE certificate_id=?", (cid,)).fetchone()

        previous = state_and_revision()
        assert previous[0] == "Active"
        assert db.execute("SELECT count(*) FROM certificate_deployment_records WHERE certificate_id=?", (cid,)).fetchone() == (2,)
        invalidate(notice[:32], 75)
        handshake()
        subprocess.run(["systemctl", "stop", "relaxkonos-server.service"], check=True, timeout=35)
        invalidate(incoming[:32], 66)
        assert state_and_revision() == previous
        invalidate(notice[:32], 0)
        revoked = ("Revoked", previous[1] + 1)
        assert state_and_revision() == revoked
        index = (material / "current.json").read_bytes()
        assert json.loads(index)["status"] == 7
        invalidate(notice[:32], 0)
        restore(66)
        assert state_and_revision() == revoked and (material / "current.json").read_bytes() == index
        assert db.execute("SELECT count(*) FROM certificate_transfer_receipts WHERE certificate_id=?", (cid,)).fetchone() == (1,)
        assert not db.execute("SELECT 1 FROM certificate_deployment_records WHERE certificate_id=?", (cid,)).fetchone()
        assert (version_root / "fullchain.pem").read_bytes() == chain
        assert (version_root / "private.key").stat().st_mode & 0o777 == 0o600
        print("PASS busy 75, wrong key 66, notice replay stable, old import 66, material retained", cid, revoked[1], flush=True)

        pid = start_core()
        token = None
        draft_key = None
        token = sign_in("Revocation recipient")["accessToken"]
        assert api("certificates/" + cid)["status"] == "revoked"
        assert not api(f"certificates/{cid}/deployments/kestrel")["registered"]
        bootstrap_der = ssl.PEM_cert_to_DER_cert(bootstrap[bootstrap.index("-----BEGIN CERTIFICATE-----"):].strip())
        # Validate the bootstrap chain and exact leaf even for the former SNI name.
        pinned = ssl.create_default_context(cadata=ssl.DER_cert_to_PEM_cert(bootstrap_der))
        pinned.check_hostname = False
        for name in ("renewal.mb05.test", "127.0.0.1"):
            with socket.create_connection(("127.0.0.1", 5000), timeout=6) as channel:
                with pinned.wrap_socket(channel, server_hostname=name) as tls:
                    assert tls.getpeercert(True) == bootstrap_der
        print("PASS revoked API, no binding, SNI and default bootstrap", hashlib.sha256(bootstrap_der).hexdigest(), flush=True)
    del password
    db.close()
    raise SystemExit(0)


if sys.argv[3:] in (["--inbound-runtime"], ["--inbound-runtime-replay"], ["--inbound-orphan"], ["--inbound-handoff"], ["--inbound-receipt"], ["--inbound-retired"], ["--inbound-retire-start"], ["--inbound-retire-check"], ["--certificate-create"], ["--certificate-handoff"], ["--certificate-receipt"], ["--certificate-remove"]):
    import hashlib
    import socket
    import ssl
    import time

    assert user == "rktest" and Path(__file__) == Path("/opt/recovery-roles.py")
    assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
    assert Path("/opt/test-certificate-removal").is_file()
    cfg = dict(line.split("=", 1) for line in Path("/etc/relaxkonos/server.env").read_text().splitlines() if "=" in line)
    management = bootstrap_context(cfg)
    token = sign_in("Inbound review" if sys.argv[3].startswith("--inbound-") else "Certificate deletion review")["accessToken"]

    def terminal(receipt, problem=""):
        operation = str(uuid.UUID(receipt["operationId"]))
        for _ in range(100):
            result = api("certificates/operations/" + operation)
            if result["state"] not in ("running", "queued"):
                break
            time.sleep(.2)
        assert result["state"] == ("failed" if problem else "succeeded"), (result["state"], result["problemCode"])
        assert result["problemCode"] == problem
        return operation

    if sys.argv[3].startswith("--inbound-"):
        assert Path("/opt/test-inbound-uninstall").is_file()
        base = "proxy-server/"
        credentials = base + "credentials"
        principals = base + "principals"
        record = Path("/opt/inbound-control")

        def mutation(path, body, method="POST", problem=""):
            global draft_key
            draft_key = str(uuid.uuid4())
            operation = api(path, body, 202, method)["operationId"]
            for _ in range(200):
                row = api(base + "operations/" + operation)
                if row["state"].lower() not in ("running", "queued"):
                    break
                time.sleep(.1)
            if row["state"].lower() != ("failed" if problem else "succeeded") or problem and row["problemCode"] != problem:
                code = row.get("problemCode") or "none"
                print("FAIL inbound", method, path.split("/")[-1] if method != "DELETE" else "reviewed",
                      code if re.fullmatch(r"[a-z0-9_.]{1,80}", code) else "unknown", flush=True)
                raise AssertionError("Unexpected inbound operation outcome")
            return operation

        if sys.argv[3] == "--inbound-orphan":
            draft_key = str(uuid.uuid4())
            api(credentials, expected=409, expected_problem="proxy_server.recovery_required")
            api(base + "principals", dict(displayName="Rejected"), 409, expected_problem="proxy_server.recovery_required")
            print("PASS LinuxSystem isolated authority refused reads and queued changes", flush=True)
            raise SystemExit(0)

        retirement = base + "ledger/retirement/"
        if sys.argv[3] in ("--inbound-runtime", "--inbound-runtime-replay"):
            assert Path("/opt/test-inbound-runtime").is_file()
            runtime = Path("/var/lib/relaxkonos/proxy-server")
            unit = Path("/etc/systemd/system/relaxkonos-sing-box.service")
            uninstall = base + "runtime/uninstall"
            apply = base + "configuration/apply"
            if sys.argv[3] == "--inbound-runtime-replay":
                expected = json.loads(record.read_bytes())
                assert api(retirement + "receipts/" + expected["receipt"]["planId"]) == expected["receipt"]
                for path, body, key, operation, problem in expected["requests"]:
                    draft_key = key
                    assert api(path, body, 202, "POST")["operationId"] == operation
                    row = api(base + "operations/" + operation)
                    assert row["state"] == ("failed" if problem else "succeeded") and row["problemCode"] == problem
                assert api(base + "configuration")["configuration"]["revision"] == 3 and not unit.exists()
                assert not api(credentials) and not api(principals)
                print("PASS LinuxSystem committed, rejected and compensated operations and both removals replayed original outcomes after platform reinstall")
                raise SystemExit(0)

            assert not unit.exists() and not api(credentials) and not api(principals)
            assert not api(base + "status")["installed"]
            leaf_name = "proxy.example.com"
            assert api("privileged/elevation", dict(capability="CertificateCreateSelfSigned", target="certificates/self-signed",
                                                     password=password))["elevated"]
            draft_key = str(uuid.uuid4())
            issued = api("certificates/self-signed", dict(domains=[leaf_name], validityDays=7), 202)
            terminal(issued)
            leaf_route = "certificates/" + issued["certificateId"]
            inbound = str(uuid.uuid4())
            mutation(base + "configuration", dict(expectedRevision=0, inbounds=[dict(id=inbound, name="Published",
                     protocol="trojan", listenAddress="127.0.0.1", listenPort=24443, publicHost=leaf_name,
                     publicPort=24443, serverName=leaf_name, certificateId=issued["certificateId"], enabled=True)]), "PUT")
            mutation(principals, dict(displayName="Published owner"))
            owner, = api(principals)
            mutation(credentials, dict(principalId=owner["id"], name="Published grant", inboundIds=[inbound], enabled=True))
            grant, = api(credentials)
            original = api(base + "configuration")["configuration"]
            requests = []
            journal = runtime / "publication.json"

            def publication(operation, outcome):
                for _ in range(500):
                    if journal.is_file():
                        item = json.loads(journal.read_bytes())
                        if item["OperationId"] == operation and item["Outcome"] == outcome:
                            assert journal.stat().st_uid == 0 and journal.stat().st_mode & 0o777 == 0o600
                            return item
                    time.sleep(.02)
                raise AssertionError("Expected fixed publication evidence " + outcome)

            def recover(operation, problem):
                global draft_key
                draft_key = str(uuid.uuid4())
                assert api(base + "recovery", None, 202, "POST")["operationId"] == operation
                for _ in range(200):
                    row = api(base + "operations/" + operation)
                    if row["state"] == ("failed" if problem else "succeeded") and row["problemCode"] == problem:
                        requests.append((base + "recovery", None, draft_key, operation, problem))
                        return
                    time.sleep(.1)
                raise AssertionError("Original publication did not settle")

            def service_pid(name):
                return int(subprocess.check_output(["systemctl", "show", "relaxkonos-" + name, "-p", "MainPID", "--value"]))

            def reconnect():
                global pid, token
                old_core = pid
                subprocess.run(["systemctl", "start", "relaxkonos-server"], check=True, timeout=25)
                token = None
                for _ in range(100):
                    time.sleep(.25)
                    try:
                        pid = service_pid("server")
                        if not pid or pid == old_core or not Path(f"/proc/{pid}/exe").samefile(
                                f"/opt/relaxkonos/versions/{version}/server/RelaxKonOS.Server"):
                            continue
                        api("proxy-server/status", expected=401)
                        break
                    except (OSError, http.client.HTTPException):
                        continue
                else:
                    raise AssertionError("Core listener did not rejoin")
                token = sign_in("Runtime recovery")["accessToken"]

            failed = "proxy_server.config_apply_failed"

            def interrupt_core():
                global draft_key
                import signal
                fd = os.pidfd_open(pid)
                try:
                    assert service_pid("server") == pid and Path(f"/proc/{pid}/exe").samefile(
                        f"/opt/relaxkonos/versions/{version}/server/RelaxKonOS.Server")
                    native = service_pid("sing-box")
                    draft_key = str(uuid.uuid4())
                    operation = api(apply, None, 202, "POST")["operationId"]
                    requests.append((apply, None, draft_key, operation, ""))
                    publication(operation, "InFlight")
                    signal.pidfd_send_signal(fd, signal.SIGKILL)
                finally:
                    os.close(fd)
                assert publication(operation, "Committed")["CandidateHash"] == hashlib.sha256(
                    (runtime / "config.json").read_bytes()).hexdigest().upper()
                new_native = service_pid("sing-box")
                assert new_native and native and new_native != native
                reconnect()
                recover(operation, "")
                assert service_pid("sing-box") == new_native and api(base + "status")["running"]
                print("PASS LinuxSystem Core killed during fixed publication, Helper committed and original operation recovered without republishing", flush=True)

            def fail_publication(filename, outcome):
                barrier = runtime / filename
                barrier.mkdir(mode=0o700)
                try:
                    operation = mutation(apply, None, problem="proxy.operation_interrupted")
                    requests.append((apply, None, draft_key, operation, failed))
                    publication(operation, outcome)
                finally:
                    barrier.rmdir()
                recover(operation, failed)
                receipt = publication(operation, "Rejected" if outcome == "Rejected" else "Compensated")
                if outcome == "Rejected":
                    assert receipt["PreviousHash"] is None and not (runtime / "config.json").exists()
                    print("PASS LinuxSystem initial publication rejected, no prior hash, original failure recovered", flush=True)
                else:
                    assert receipt["PreviousHash"] != receipt["CandidateHash"]
                    assert receipt["PreviousHash"] == hashlib.sha256((runtime / "config.json").read_bytes()).hexdigest().upper()
                    status = api(base + "status")
                    assert not status["running"] and status["bootEnabled"] is False and not status["recoveryRequired"]
                    print("PASS LinuxSystem interrupted fixed switch compensated by original ID, prior bytes restored with service and boot stopped", flush=True)

            for keep in (True, False):
                mutation(base + "runtime/install", None)
                assert api(base + "status")["installed"] and unit.is_file()
                if keep:
                    fail_publication("candidate.json.new", "Rejected")
                    from datetime import datetime, timedelta, timezone
                    due = datetime.now(timezone.utc) + timedelta(seconds=15)
                    mutation(credentials, dict(principalId=owner["id"], name="Temporary grant", inboundIds=[inbound],
                                               enabled=True, expiresAt=due.isoformat()))
                    temporary, = [c for c in api(credentials) if c["id"] != grant["id"]]
                operation = mutation(apply, None)
                requests.append((apply, None, draft_key, operation, ""))
                mutation(base + "runtime/actions/start", None)
                assert api(base + "status")["running"]
                with socket.create_connection(("127.0.0.1", 24443), timeout=5) as test:
                    with ssl._create_unverified_context().wrap_socket(test, server_hostname=leaf_name) as channel:
                        assert hashlib.sha256(channel.getpeercert(True)).hexdigest().upper() == api(leaf_route)["fingerprintSha256"].replace(":", "")
                if keep:
                    def grants():
                        return json.loads((runtime/"config.json").read_bytes())["inbounds"][0]["users"]

                    worker = service_pid("proxy-expiry")
                    native = service_pid("sing-box")
                    assert native and worker and len(grants()) == 2 and all(c["applied"] for c in api(credentials))
                    subprocess.run(["systemctl", "stop", "relaxkonos-server"], check=True, timeout=25)
                    assert datetime.now(timezone.utc) < due and not service_pid("server")
                    for _ in range(240):
                        if (len(grants()) == 1 and json.loads((runtime/"publication.json").read_bytes())["Outcome"] == "Committed" and
                                service_pid("sing-box") not in (0, native)):
                            break
                        time.sleep(.25)
                    else:
                        raise AssertionError("No native expiry while Core was offline")
                    assert service_pid("proxy-expiry") == worker and not service_pid("server")
                    renewed = service_pid("sing-box")
                    reconnect()
                    assert service_pid("sing-box") == renewed and len(grants()) == 1
                    print("PASS LinuxSystem Core stopped before expiry, worker removed one native grant, Core rejoined without restarting sing-box", flush=True)
                applied = {row["id"]: row["applied"] for row in api(credentials)}
                assert applied == {grant["id"]: True, temporary["id"]: False} and api(leaf_route)["deletionReview"] is None
                api(retirement + "review", method="POST", expected=409)
                if not keep:
                    interrupt_core()
                    mutation(credentials + "/" + temporary["id"] + "/rotate", dict(clearExpiry=True))
                    fail_publication("published.txt.new", "InFlight")
                body = dict(keepData=keep)
                operation = mutation(uninstall, body)
                requests.append((uninstall, body, draft_key, operation, ""))
                assert api(uninstall, body, 202)["operationId"] == operation
                assert not api(base + "status")["installed"] and not unit.exists()
                assert not journal.exists()
                assert not (runtime / "sing-box").exists() and not (runtime / "installed.json").exists()
                assert (runtime / "config.json").exists() == keep and (runtime / "runtime.archive").exists() == keep
                assert api(base + "configuration")["configuration"] == original
                saved = api(credentials)
                assert {row["id"] for row in saved} == {grant["id"], temporary["id"]}
                assert all(row["enabled"] and not row["applied"] for row in saved)
                assert api(principals)[0]["id"] == owner["id"] and api(leaf_route)["deletionReview"] is None
                api(retirement + "review", method="POST", expected=409)
                print("PASS LinuxSystem native TLS publication, runtime uninstall, draft, grant, owner and referenced leaf retained, keep files", keep, flush=True)

            for item in saved:
                path = credentials + "/" + item["id"]
                mutation(path + "/rotate", dict(enabled=False))
                row, = [c for c in api(credentials) if c["id"] == item["id"]]
                mutation(path, dict(confirmed=True, expectedRevision=row["removalRevision"]), "DELETE")
            current, = api(principals)
            mutation(principals + "/" + current["id"], dict(confirmed=True, expectedRevision=current["removalRevision"]), "DELETE")
            mutation(base + "configuration", dict(expectedRevision=1, inbounds=[]), "PUT")
            revision = api(leaf_route)["deletionReview"]["revision"]
            assert api("privileged/elevation", dict(capability="CertificateDelete", target=leaf_route + "/delete/" + revision,
                                                      password=password))["elevated"]
            draft_key = str(uuid.uuid4())
            terminal(api(leaf_route, dict(confirmed=True, expectedRevision=revision), 202, "DELETE"))
            api(leaf_route, expected=404)
            offer = api(retirement + "review", method="POST")
            assert offer["configurationRevision"] == 2 and offer["retainedReceiptCount"] >= len(requests)
            result = api(retirement + "confirm", dict(review=offer, confirmed=True))
            assert result == dict(planId=offer["planId"], configurationRevision=3, retainedReceiptCount=offer["retainedReceiptCount"])
            with record.open("x") as output:
                os.fchmod(output.fileno(), 0o600)
                json.dump(dict(receipt=result, requests=requests), output)
            print("PASS LinuxSystem separate grant, owner, configuration and certificate removal, ledger retired with queue history")
            raise SystemExit(0)

        if sys.argv[3] in ("--inbound-retire-start", "--inbound-retire-check"):
            assert Path("/opt/test-inbound-retire").is_file()
            if sys.argv[3] == "--inbound-retire-start":
                assert api(base + "configuration")["configuration"]["revision"] == 0
                save = dict(expectedRevision=0, inbounds=[])
                operation = mutation(base + "configuration", save, "PUT")
                with socket.create_connection(("127.0.0.1", 5000), timeout=6) as channel:
                    with management.wrap_socket(channel, server_hostname="127.0.0.1") as tls:
                        pin = hashlib.sha256(tls.getpeercert(True)).hexdigest().upper()
                with record.open("x") as output:
                    os.fchmod(output.fileno(), 0o600)
                    saved = dict(pin=pin, key=draft_key, operation=operation)
                    if Path("/opt/test-retire-uninstall").is_file():
                        offline = retirement + "uninstall/"
                        now = api(retirement + "review", method="POST")
                        api(offline + "authorize", dict(review=now, confirmed=True), 400)

                        def issue():
                            review = api(offline + "review", method="POST")
                            assert review["configurationRevision"] == 1 and review["retainedReceiptCount"] == 1
                            approval = dict(review=review, confirmed=True)
                            api(retirement + "confirm", approval, 400)
                            api(offline + "authorize", dict(review=review, confirmed=False), 400)
                            result = api(offline + "authorize", approval)
                            assert result["planId"] == review["planId"]
                            assert re.fullmatch("inr-" + review["planId"][6:] + "-[a-f0-9]{64}", result["authorizationId"])
                            return result["planId"], result["authorizationId"]

                        saved["cancelled"], saved["revoked"] = issue()
                        api(offline + "revoke", dict(authorizationId=saved["revoked"]), 204)
                        saved["plan"], saved["grant"] = issue()
                        api(retirement + "receipts/" + saved["plan"], expected=404)
                        print("PASS LinuxSystem distinct online and uninstall proofs, cancellation and deferred empty retirement", flush=True)
                    json.dump(saved, output)
                print("PASS LinuxSystem isolated empty configuration has one original operation", flush=True)
            else:
                expected = json.loads(record.read_bytes())
                api(retirement + "receipts/" + expected["cancelled"], expected=404)
                receipt = api(retirement + "receipts/" + expected["plan"])
                assert receipt == dict(planId=expected["plan"], configurationRevision=2, retainedReceiptCount=1)
                draft_key = expected["key"]
                replay = api(base + "configuration", dict(expectedRevision=0, inbounds=[]), 202, "PUT")
                assert replay["operationId"] == expected["operation"]
                config = api(base + "configuration")["configuration"]
                assert not config["inbounds"] and config["revision"] == 2
                api(retirement + "review", expected=409, method="POST")
                print("PASS LinuxSystem cancelled plan absent, confirmed receipt present and save returned original operation after reinstall", flush=True)
            raise SystemExit(0)

        if sys.argv[3] == "--inbound-retired":
            expected = json.loads(record.read_bytes())
            receipt = expected["retirement"]
            assert api(retirement + "receipts/" + receipt["planId"]) == receipt
            assert api(base + "drafts/uninstall/receipts/" + expected["plan"])["draftId"] == expected["removed"]
            draft_key = expected["saveKey"]
            replay = api(base + "configuration", expected["saveRequest"], 202, "PUT")
            assert replay["operationId"] == expected["saveOperation"]
            assert not api(credentials) and not api(principals)
            config = api(base + "configuration")["configuration"]
            assert not config["inbounds"] and config["revision"] == receipt["configurationRevision"]
            api(retirement + "review", expected=409, method="POST")
            print("PASS LinuxSystem retired receipt, draft receipt and original operation ID survived reinstall without recreating live state", flush=True)
            raise SystemExit(0)

        if sys.argv[3] == "--inbound-receipt":
            expected = json.loads(record.read_bytes())
            if "retainedDraft" in expected:
                rows = api(credentials)
                assert len(rows) == 2 and {row["id"] for row in rows} == {expected["retainedDraft"], expected["retained"]}
                owner, = api(principals)
                assert owner["credentialCount"] == 2 and all(row["principalId"] == owner["id"] for row in rows)
                if "keptInbound" in expected:
                    receipt = api(base + "drafts/uninstall/receipts/" + expected["plan"])
                    assert receipt == dict(planId=expected["plan"], draftId=expected["removed"])
                    for kind in (credentials, principals, base + "subscriptions"):
                        api(kind + "/uninstall/receipts/" + expected["plan"], expected=404)
                    config = api(base + "configuration")["configuration"]
                    assert config["revision"] == expected["revision"] + 1
                    assert config["subscriptionBaseUrl"] == "https://subs.example.com"
                    assert config["inbounds"] == [expected["keptInbound"]]
                    assert all(row["inboundIds"] == [expected["keptInbound"]["id"]] for row in rows)
                    leaf = api("certificates/" + expected["leaf"])
                    assert leaf["deletionReview"] and leaf["fingerprintSha256"] == expected["fingerprint"]
                    print("PASS LinuxSystem client draft receipt, revision advanced, sibling and both access records preserved, certificate intact and released", flush=True)
                    api(retirement + "review", expected=409, method="POST")
                    leaf_route = "certificates/" + leaf["id"]
                    revision = leaf["deletionReview"]["revision"]
                    assert api("privileged/elevation", dict(capability="CertificateDelete",
                               target=leaf_route + "/delete/" + revision, password=password))["elevated"]
                    draft_key = str(uuid.uuid4())
                    terminal(api(leaf_route, dict(confirmed=True, expectedRevision=revision), 202, "DELETE"))
                    api(leaf_route, expected=404)
                    for row in rows:
                        if row["enabled"]:
                            mutation(credentials + "/" + row["id"] + "/rotate", dict(enabled=False))
                    for row in api(credentials):
                        mutation(credentials + "/" + row["id"], dict(confirmed=True, expectedRevision=row["removalRevision"]), "DELETE")
                    current, = api(principals)
                    mutation(principals + "/" + current["id"], dict(confirmed=True, expectedRevision=current["removalRevision"]), "DELETE")
                    assert not api(credentials) and not api(principals)
                    api(retirement + "review", expected=409, method="POST")
                    mutation(base + "configuration", dict(expectedRevision=config["revision"], inbounds=[]), "PUT")
                    old = api(retirement + "review", method="POST")
                    save = dict(expectedRevision=old["configurationRevision"], inbounds=[])
                    operation = mutation(base + "configuration", save, "PUT")
                    expected.update(saveKey=draft_key, saveRequest=save, saveOperation=operation)
                    api(retirement + "confirm", dict(review=old, confirmed=True), 409)
                    offer = api(retirement + "review", method="POST")
                    assert offer["retainedReceiptCount"] > 0 and offer["configurationRevision"] == config["revision"] + 2
                    api(retirement + "confirm", dict(review=offer, confirmed=False), 400)
                    api(retirement + "confirm", dict(review=dict(offer, retainedReceiptCount=0), confirmed=True), 400)
                    confirmed = dict(review=offer, confirmed=True)
                    result = api(retirement + "confirm", confirmed)
                    assert result == dict(planId=offer["planId"], configurationRevision=offer["configurationRevision"] + 1,
                                          retainedReceiptCount=offer["retainedReceiptCount"])
                    api(retirement + "confirm", confirmed, 409)
                    assert api(retirement + "receipts/" + offer["planId"]) == result
                    api(retirement + "receipts/" + old["planId"], expected=404)
                    expected.update(retirement=result)
                    record.write_text(json.dumps(expected))
                    print("PASS LinuxSystem nonempty, stale, altered, unconfirmed and reused retirement denied, empty ledger retired after independent record removals", flush=True)
                    raise SystemExit(0)
                if "keptSubscription" in expected:
                    subscriptions = base + "subscriptions"
                    assert api(subscriptions) == [expected["keptSubscription"]]
                    receipt = api(subscriptions + "/uninstall/receipts/" + expected["plan"])
                    assert receipt == dict(planId=expected["plan"], subscriptionId=expected["removed"])
                    for kind in (credentials, principals):
                        api(kind + "/uninstall/receipts/" + expected["plan"], expected=404)
                    print("PASS LinuxSystem client subscription receipt confirmed, sibling, both access records and their owner preserved", flush=True)
                    raise SystemExit(0)
                receipt = api(principals + "/uninstall/receipts/" + expected["plan"])
                assert receipt == dict(planId=expected["plan"], principalId=expected["removed"])
                api(credentials + "/uninstall/receipts/" + expected["plan"], expected=404)
                print("PASS LinuxSystem client principal receipt confirmed, both access records and their owner preserved", flush=True)
                raise SystemExit(0)
            sibling, = api(credentials)
            assert sibling["id"] == expected["retained"] and sibling["enabled"] and not sibling["applied"]
            receipt = api(credentials + "/uninstall/receipts/" + expected["plan"])
            assert receipt == dict(planId=expected["plan"], credentialId=expected["removed"])
            if "certificate" in expected:
                cert = expected["certificate"]
                audit = api("certificates/uninstall/receipts/" + cert["planId"])
                assert audit == dict(planId=cert["planId"], certificateId=cert["certificateId"], removedVersions=1)
                api("certificates/" + cert["certificateId"], expected=404)
                kept = api("certificates/" + expected["linked"])
                assert kept["deletionReview"] is None and kept["fingerprintSha256"] == expected["fingerprint"]
                print("PASS LinuxSystem selected certificate receipt and retained inbound dependency", audit["planId"], flush=True)
            if "principal" in expected:
                selected = expected["principal"]
                handoff = api(principals + "/uninstall/receipts/" + selected["planId"])
                assert handoff == dict(planId=selected["planId"], principalId=selected["principalId"])
                api(credentials + "/uninstall/receipts/" + selected["planId"], expected=404)
                owner, = api(principals)
                assert owner["id"] == sibling["principalId"] and owner["credentialCount"] == 1
                subscriptions = base + "subscriptions"
                issue = dict(credentialId=sibling["id"], formats=["uri"])
                if "subscription" in expected:
                    grant = expected["subscription"]
                    receipt = api(subscriptions + "/uninstall/receipts/" + grant["planId"])
                    assert receipt == dict(planId=grant["planId"], subscriptionId=grant["subscriptionId"])
                    for kind in (credentials, principals):
                        api(kind + "/uninstall/receipts/" + grant["planId"], expected=404)
                    draft_key = expected["issueKey"]
                    api(subscriptions, issue, 400, expected_problem="proxy_server.subscription_not_found")
                    assert api(subscriptions) == [expected["untouched"]]
                    print("PASS LinuxSystem subscription receipt isolated, original issuance refused, sibling and previous receipts retained after third reinstall", flush=True)
                    raise SystemExit(0)
                print("PASS LinuxSystem principal removal receipt, credential receipt and owner survived second reinstall", flush=True)
                assert not api(subscriptions)
                issued = []
                for _ in range(3):
                    draft_key = str(uuid.uuid4())
                    _, wire = api(subscriptions, issue, 201, return_wire=True)
                    item = json.loads(wire)
                    assert item["token"] and not item["subscription"]["removalRevision"]
                    issued.append((item["subscription"], draft_key, "proxy-subscriptions/" + item["token"] + "/uri"))
                (online, key, link), (offline, offline_key, _), (untouched, _, _) = issued
                for row in (online, offline):
                    path = subscriptions + "/" + row["id"]
                    api(path + "/uninstall/review", expected=409, method="POST")
                    mutation(path, None, "DELETE")
                rows = {row["id"]: row for row in api(subscriptions)}
                assert rows[untouched["id"]] == untouched
                path = subscriptions + "/" + online["id"] + "/removal/apply"
                revision = rows[online["id"]]["removalRevision"]
                api(path, dict(confirmed=False, expectedRevision=revision), 400)
                mutation(path, dict(confirmed=True, expectedRevision=revision))
                draft_key = key
                api(subscriptions, issue, 400, expected_problem="proxy_server.subscription_not_found")
                api(link, expected=404)
                assert len(api(subscriptions)) == 2
                print("PASS LinuxSystem online deletion rejected active and unconfirmed records, old link and repeated issuance denied", flush=True)
                root = subscriptions + "/" + offline["id"] + "/uninstall/"

                def approve_subscription():
                    review = api(root + "review", method="POST")
                    assert review["subscriptionId"] == offline["id"] and review["credentialId"] == sibling["id"]
                    assert review["removalRevision"] == rows[offline["id"]]["removalRevision"]
                    api(root + "authorize", dict(confirmed=False, review=review), 400)
                    grant = api(root + "authorize", dict(confirmed=True, review=review))
                    assert grant["planId"] == review["planId"] and grant["subscriptionId"] == offline["id"]
                    assert re.fullmatch("ins-" + offline["id"].replace("-", "") + "-[a-f0-9]{64}", grant["authorizationId"])
                    return grant

                cancelled = approve_subscription()["authorizationId"]
                api(principals + "/uninstall/revoke", dict(authorizationId=cancelled), 400)
                api(subscriptions + "/uninstall/revoke", dict(authorizationId=cancelled), 204)
                expected.update(subscription=approve_subscription(), cancelled=cancelled, issueKey=offline_key, untouched=untouched)
                record.write_text(json.dumps(expected))
                raise SystemExit(0)
            if "certificate" in expected:
                api(principals + "/uninstall/receipts/" + expected["plan"], expected=404)
                owner, = api(principals)
                assert owner["id"] == sibling["principalId"]
                blocked = principals + "/" + owner["id"]
                api(blocked + "/uninstall/review", expected=409, method="POST")
                mutation(blocked, dict(confirmed=True, expectedRevision=owner["removalRevision"]),
                         "DELETE", "proxy_server.principal_has_credentials")
                mutation(principals, dict(displayName="Unused", relaxKonOSUserId="linked"))
                def unused():
                    item, = [row for row in api(principals) if row["id"] != owner["id"]]
                    return item
                item = unused()
                path = principals + "/" + item["id"]
                route = path + "/uninstall/"
                review = api(route + "review", method="POST")
                assert review["principalId"] == item["id"] and review["relaxKonOSUserId"] == "linked"
                assert review["removalRevision"] == item["removalRevision"]
                api(route + "authorize", dict(review=review, confirmed=False), 400)
                api(route + "authorize", dict(review=dict(review, displayName="Changed"), confirmed=True), 400)
                mutation(path, dict(displayName="Unused", relaxKonOSUserId="other"), "PUT")
                api(route + "authorize", dict(review=review, confirmed=True), 409)
                api(path, expected=400, method="DELETE")
                mutation(path, dict(confirmed=True, expectedRevision=item["removalRevision"]), "DELETE", "proxy_server.principal_changed")
                mutation(path, dict(confirmed=True, expectedRevision=unused()["removalRevision"]), "DELETE")
                assert [p["id"] for p in api(principals)] == [owner["id"]]
                print("PASS LinuxSystem principal in use, absent consent, changed account and stale review refused, fresh deletion confined", flush=True)
                mutation(principals, dict(displayName="Offline", relaxKonOSUserId="linked"))
                item = unused()
                route = principals + "/" + item["id"] + "/uninstall/"
                def offer():
                    review = api(route + "review", method="POST")
                    grant = api(route + "authorize", dict(review=review, confirmed=True))
                    assert grant["planId"] == review["planId"] and grant["principalId"] == item["id"]
                    assert re.fullmatch("inp-" + item["id"].replace("-", "") + "-[a-f0-9]{64}", grant["authorizationId"])
                    return grant
                cancelled = offer()
                payload = dict(authorizationId=cancelled["authorizationId"])
                api(credentials + "/uninstall/revoke", payload, 400)
                api(principals + "/uninstall/revoke", payload, 204)
                expected.update(principal=offer(), cancelled=cancelled["authorizationId"])
                record.write_text(json.dumps(expected))
            print("PASS LinuxSystem scoped inbound receipt and sibling after reinstall", receipt["planId"], flush=True)
            raise SystemExit(0)

        assert not api(credentials)
        combined = not Path("/opt/test-inbound-client").exists()
        linked_id = str(uuid.uuid4())
        extra = {}
        draft_mode = Path("/opt/test-inbound-draft").exists()
        if combined or draft_mode:
            def elevate(capability, target):
                assert api("privileged/elevation", dict(capability=capability, target=target, password=password))["elevated"]

            def issue_leaf(domain):
                global draft_key
                elevate("CertificateCreateSelfSigned", "certificates/self-signed")
                draft_key = str(uuid.uuid4())
                issued = api("certificates/self-signed", dict(domains=[domain], validityDays=7), 202)
                terminal(issued)
                return api("certificates/" + issued["certificateId"])

            def offer_leaf(leaf):
                root = "certificates/" + leaf["id"] + "/uninstall/"
                review = api(root + "review", method="POST")
                assert review["material"] == leaf["deletionReview"]
                elevate("CertificateDelete", root + review["planId"] + "/" + review["material"]["revision"])
                grant = api(root + "authorize", dict(confirmed=True, review=review))
                assert grant["planId"] == review["planId"] and grant["certificateId"] == leaf["id"]
                assert re.fullmatch("crt-" + leaf["id"].replace("-", "") + "-[0-9a-f]{64}", grant["authorizationId"])
                return grant

        if combined:
            linked = issue_leaf("proxy.example.com")
            free = issue_leaf("free.example.test")
            linked_id = linked["id"]
            stale = offer_leaf(linked)
            extra.update(linked=linked_id, fingerprint=linked["fingerprintSha256"], stale=stale["authorizationId"])
        inbound = str(uuid.uuid4())
        mutation(base + "configuration", dict(expectedRevision=0, subscriptionBaseUrl="https://subs.example.com",
                 inbounds=[dict(id=inbound, name="Draft",
                 protocol="trojan", listenAddress="127.0.0.1", listenPort=24443, publicHost="proxy.example.com",
                 publicPort=24443, serverName="proxy.example.com", certificateId=linked_id, enabled=False)]), "PUT")
        if combined:
            root = "certificates/" + linked_id
            assert api(root)["deletionReview"] is None
            api(root + "/uninstall/review", expected=409, method="POST")
            prior = linked["deletionReview"]["revision"]
            elevate("CertificateDelete", root + "/delete/" + prior)
            draft_key = str(uuid.uuid4())
            terminal(api(root, dict(confirmed=True, expectedRevision=prior), 202, "DELETE"), "certificate.material_unavailable")
            assert api(root)["fingerprintSha256"] == linked["fingerprintSha256"]
            print("PASS LinuxSystem draft refused certificate handoff and stale online deletion", flush=True)
        mutation(base + "principals", dict(displayName="P5 review"))
        owner, = api(base + "principals")
        for name in ("retained", "offline", "online"):
            mutation(credentials, dict(principalId=owner["id"], name=name, inboundIds=[inbound], enabled=name == "retained"))
        rows = {item["name"]: item for item in api(credentials)}
        assert len(rows) == 3 and all(item["subscriptionsToRevoke"] == 0 for item in rows.values())
        live = credentials + "/" + rows["online"]["id"]
        api(live, expected=400, method="DELETE")
        mutation(live + "/rotate", dict(enabled=False))
        mutation(live, dict(confirmed=True, expectedRevision=rows["online"]["removalRevision"]),
                 "DELETE", "proxy_server.credential_changed")
        changed, = [item for item in api(credentials) if item["name"] == "online"]
        mutation(live, dict(confirmed=True, expectedRevision=changed["removalRevision"]), "DELETE")
        assert len(api(credentials)) == 2
        print("PASS LinuxSystem inbound online delete refused bare and rotated reviews then removed one disabled access record", flush=True)
        selected = rows["offline"]["id"]
        other = rows["retained"]["id"]
        route = credentials + "/" + selected + "/uninstall/"
        api(credentials + "/" + other + "/uninstall/review", expected=409, method="POST")
        review = api(route + "review", method="POST")
        assert review["credentialId"] == selected and review["name"] == "offline"
        api(route + "authorize", dict(review=review, confirmed=False), 400)
        api(route + "authorize", dict(review=dict(review, name="changed"), confirmed=True), 400)
        body = dict(review=review, confirmed=True)
        revoked = api(route + "authorize", body)["authorizationId"]
        api(credentials + "/uninstall/revoke", dict(authorizationId=revoked), 204)
        api(route + "authorize", body, 409)
        review = api(route + "review", method="POST")
        approval = api(route + "authorize", dict(review=review, confirmed=True))
        assert approval["credentialId"] == selected and approval["planId"] == review["planId"]
        assert re.fullmatch("inc-" + selected.replace("-", "") + "-[a-f0-9]{64}", approval["authorizationId"])
        with socket.create_connection(("127.0.0.1", 5000), timeout=6) as channel:
            with management.wrap_socket(channel, server_hostname="127.0.0.1") as tls:
                pin = hashlib.sha256(tls.getpeercert(True)).hexdigest().upper()
        if draft_mode:
            assert not combined
            extra["retainedDraft"] = selected
            leaf = issue_leaf("retired.example.com")
            config = api(base + "configuration")["configuration"]
            kept, = config["inbounds"]
            assert kept["id"] == inbound
            selected = str(uuid.uuid4())
            change = dict(expectedRevision=config["revision"], subscriptionBaseUrl=config["subscriptionBaseUrl"],
                          inbounds=[kept, dict(kept, id=selected, name="Retired", listenPort=24444,
                                    publicHost="retired.example.com", serverName="retired.example.com", certificateId=leaf["id"])])
            temporary = dict(change["inbounds"][1], id=str(uuid.uuid4()), name="Temporary", listenPort=24445)
            mutation(base + "configuration", dict(change, inbounds=[*change["inbounds"], temporary]), "PUT")
            before = api(base + "configuration")["configuration"]
            assert [row["id"] for row in before["inbounds"]] == [inbound, selected, temporary["id"]]
            mutation(base + "configuration", change, "PUT", "proxy_server.revision_conflict")
            change["expectedRevision"] = before["revision"]
            mutation(base + "configuration", dict(change, inbounds=before["inbounds"][1:]), "PUT",
                     "proxy_server.inbound_has_credentials")
            assert api(base + "configuration")["configuration"] == before
            mutation(base + "configuration", change, "PUT")
            after = api(base + "configuration")["configuration"]
            assert after == dict(before, revision=before["revision"] + 1, inbounds=before["inbounds"][:2])
            assert {row["id"] for row in api(credentials)} == {extra["retainedDraft"], other}
            assert api("certificates/" + leaf["id"])["deletionReview"] is None
            print("PASS LinuxSystem online draft removal by configuration revision preserved siblings, both access records and certificate reference after stale and linked rejection", flush=True)
            api(base + "drafts/" + inbound + "/uninstall/review", expected=409, method="POST")
            route = base + "drafts/" + selected + "/uninstall/"
            review = api(route + "review", method="POST")
            api(route + "authorize", dict(confirmed=False, review=review), 400)
            api(route + "authorize", dict(confirmed=True, review=dict(review, removesKey=True)), 400)
            change["expectedRevision"] = review["configurationRevision"]
            mutation(base + "configuration", change, "PUT")
            api(route + "authorize", dict(confirmed=True, review=review), 409)
            review = api(route + "review", method="POST")
            assert review["draftId"] == selected and review["certificateId"] == leaf["id"] and review["removesKey"] is False
            approval = api(route + "authorize", dict(confirmed=True, review=review))
            assert approval["draftId"] == selected and approval["planId"] == review["planId"]
            assert re.fullmatch("ind-" + selected.replace("-", "") + "-[a-f0-9]{64}", approval["authorizationId"])
            extra.update(keptInbound=kept, revision=review["configurationRevision"], leaf=leaf["id"], fingerprint=leaf["fingerprintSha256"])
            print("PASS LinuxSystem referenced draft, stale and altered draft review refused with linked certificate protected", flush=True)
        elif Path("/opt/test-inbound-subscription").exists():
            assert not combined
            extra["retainedDraft"] = selected
            subscriptions = base + "subscriptions"
            issue = dict(credentialId=other, formats=["uri"])
            for _ in range(2):
                draft_key = str(uuid.uuid4())
                api(subscriptions, issue, 201)
            revoked_row, untouched = api(subscriptions)
            selected = revoked_row["id"]
            extra["keptSubscription"] = untouched
            mutation(subscriptions + "/" + selected, None, "DELETE")
            route = subscriptions + "/" + selected + "/uninstall/"
            review = api(route + "review", method="POST")
            approval = api(route + "authorize", dict(review=review, confirmed=True))
            assert approval["subscriptionId"] == selected and approval["planId"] == review["planId"]
            assert re.fullmatch("ins-" + selected.replace("-", "") + "-[a-f0-9]{64}", approval["authorizationId"])
        elif Path("/opt/test-inbound-principal").exists():
            assert not combined
            extra["retainedDraft"] = selected
            mutation(principals, dict(displayName="Offline", relaxKonOSUserId="linked"))
            unused, = [row for row in api(principals) if row["id"] != owner["id"]]
            selected = unused["id"]
            route = principals + "/" + selected + "/uninstall/"
            review = api(route + "review", method="POST")
            approval = api(route + "authorize", dict(review=review, confirmed=True))
            assert approval["principalId"] == selected and approval["planId"] == review["planId"]
            assert re.fullmatch("inp-" + selected.replace("-", "") + "-[a-f0-9]{64}", approval["authorizationId"])
        if combined:
            extra["certificate"] = offer_leaf(free)
        with record.open("x") as output:
            os.fchmod(output.fileno(), 0o600)
            json.dump(dict(**extra, plan=review["planId"], removed=selected, retained=other, pin=pin,
                           grant=approval["authorizationId"], revoked=revoked), output)
        print("PASS LinuxSystem enabled access record, altered or unconfirmed review and revoked replay refused", flush=True)
        raise SystemExit(0)


    def handshake():
        with socket.create_connection(("127.0.0.1", 5000), timeout=6) as channel:
            with management.wrap_socket(channel, server_hostname="127.0.0.1") as tls:
                return hashlib.sha256(tls.getpeercert(True)).hexdigest().upper()

    baseline = handshake()
    control = Path("/opt/leaf-control")
    if sys.argv[3] == "--certificate-receipt":
        expected = json.loads(control.read_bytes())
        cid = expected["leaf"]
        if "extra" in expected:
            extra = expected["extra"]
            extra_id = extra["certificateId"]
            api("certificates/" + extra_id, expected=404)
            assert api("certificates/uninstall/receipts/" + extra["planId"]) == dict(
                planId=extra["planId"], certificateId=extra_id, removedVersions=1)
            print("PASS LinuxSystem separate receipt for the first certificate in the ordered batch", flush=True)
        row, = api("certificates")
        assert row["id"] == expected["retained"] and row["fingerprintSha256"] == expected["fingerprint"]
        api("certificates/" + cid, expected=404)
        receipt = api("certificates/uninstall/receipts/" + expected["plan"])
        assert receipt == dict(planId=expected["plan"], certificateId=cid, removedVersions=1)
        assert not api("certificates/" + cid + "/deployments/kestrel")["registered"]
        print("PASS LinuxSystem certificate scoped receipt, retained sibling ID and fingerprint after reinstall", receipt["planId"], flush=True)
        # Explicitly remove only the sibling created in this private boot.
        route = "certificates/" + row["id"]
        revision = api(route)["deletionReview"]["revision"]
        assert api("privileged/elevation", dict(capability="CertificateDelete",
                   target=route + "/delete/" + revision, password=password))["elevated"]
        draft_key = str(uuid.uuid4())
        terminal(api(route, dict(confirmed=True, expectedRevision=revision), 202, "DELETE"))
        assert not api("certificates")
        raise SystemExit(0)

    if sys.argv[3] == "--certificate-create":
        assert not api("certificates")
        assert api("privileged/elevation", dict(capability="CertificateCreateSelfSigned",
                   target="certificates/self-signed", password=password))["elevated"]
        draft_key = str(uuid.uuid4())
        issued = api("certificates/self-signed", dict(domains=["localhost", "127.0.0.1"], validityDays=7), 202)
        terminal(issued)
        print("PASS LinuxSystem authenticated self-signed issuance under bootstrap HTTPS", flush=True)
        raise SystemExit(0)

    record, = api("certificates")
    assert record["kind"] == "selfSigned" and record["deletionReview"] is None
    cid = str(uuid.UUID(record["id"]))
    route = "certificates/" + cid
    root = Path("/var/lib/relaxkonos/server/managed-certificates") / cid
    fingerprint = record["fingerprintSha256"].replace(":", "")
    assert fingerprint != baseline
    management.load_verify_locations(cadata=(root / "nginx-fullchain.pem").read_text())
    before = api(route)["deletionReview"]
    assert not before["registered"] and before["versionCount"] == 1
    assert api("privileged/elevation", dict(capability="CertificateReplaceServerHttps",
               target=route + "/server-https", password=password))["elevated"]
    draft_key = str(uuid.uuid4())
    terminal(api(route + "/deployments/kestrel", method="POST", expected=202))
    assert handshake() == fingerprint
    after = api(route)["deletionReview"]
    assert after["registered"] and after["isDefault"] and after["revision"] != before["revision"]
    stale = dict(confirmed=True, expectedRevision=before["revision"])
    draft_key = str(uuid.uuid4())
    api(route, stale, 403, "DELETE")
    api("privileged/elevation", dict(capability="CertificateDelete", target=route + "/delete"), 400)
    def grant(review):
        assert api("privileged/elevation", dict(capability="CertificateDelete", target=route + "/delete/" + review["revision"],
                   password=password))["elevated"]
    grant(before)
    api(route, dict(confirmed=True), 400, "DELETE")
    terminal(api(route, stale, 202, "DELETE"), "certificate.removal_changed")
    assert handshake() == fingerprint and api(route)["deletionReview"] == after
    print("PASS LinuxSystem missing grant, missing revision and stale pre-deployment review denied, served TLS leaf unchanged", flush=True)

    if sys.argv[3] == "--certificate-handoff":
        assert api("privileged/elevation", dict(capability="CertificateCreateSelfSigned",
                   target="certificates/self-signed", password=password))["elevated"]
        draft_key = str(uuid.uuid4())
        issued = api("certificates/self-signed", dict(domains=["retained.example.test"], validityDays=7), 202)
        terminal(issued)
        sibling = api("certificates/" + issued["certificateId"])
        extra = {}
        batch = not Path("/opt/test-certificate-client").is_file() or Path("/opt/test-certificate-batch").is_file()
        if batch:
            assert api("privileged/elevation", dict(capability="CertificateCreateSelfSigned",
                       target="certificates/self-signed", password=password))["elevated"]
            draft_key = str(uuid.uuid4())
            issued = api("certificates/self-signed", dict(domains=["another.example.test"], validityDays=7), 202)
            terminal(issued)
            other = api("certificates/" + issued["certificateId"])

        def offer(record=record, after=after):
            cid = record["id"]
            route = "certificates/" + cid
            control_route = route + "/uninstall/"
            review = api(control_route + "review", method="POST")
            assert review["material"] == after and review["primaryDomain"] == record["primaryDomain"]
            assert review["fingerprintSha256"] == record["fingerprintSha256"]
            assert re.fullmatch("uplan-[a-f0-9]{32}", review["planId"])
            body = dict(review=review, confirmed=True)
            endpoint = control_route + "authorize"
            api(endpoint, dict(body, confirmed=False), 400)
            api(endpoint, dict(body, review=dict(review, primaryDomain="different.example.test")), 409)
            api(endpoint, body, 403)
            target = route + "/uninstall/" + review["planId"] + "/" + after["revision"]
            assert api("privileged/elevation", dict(capability="CertificateDelete", target=target, password=password))["elevated"]
            result = api(endpoint, body)
            assert result["planId"] == review["planId"] and result["certificateId"] == cid
            code = result["authorizationId"]
            assert re.fullmatch("crt-" + cid.replace("-", "") + "-[a-f0-9]{64}", code)
            api(endpoint, body, 409)
            return result

        first = offer()
        revoke = "certificates/uninstall/revoke"
        api(revoke, dict(authorizationId=first["authorizationId"]), 204)
        api(revoke, dict(authorizationId=first["authorizationId"]), 404)
        if batch:
            other_grant = offer(other, other["deletionReview"])
            extra = dict(extra=other_grant)
            assert other_grant["certificateId"] not in (cid, sibling["id"])
        accepted = offer()
        api("certificates/uninstall/receipts/" + accepted["planId"], expected=404)
        assert handshake() == fingerprint
        with control.open("xb") as output:
            os.fchmod(output.fileno(), 0o600)
            output.write(json.dumps(dict(leaf=cid, retained=sibling["id"], fingerprint=sibling["fingerprintSha256"],
                revoked=first["authorizationId"], grant=accepted["authorizationId"], plan=accepted["planId"], **extra)).encode())
        print("PASS LinuxSystem certificate purpose, plan, review tamper, cancellation, repeat and premature receipt checks", flush=True)
        raise SystemExit(0)
    marker = root / "retain.txt"
    with marker.open("xb") as out:
        out.write(b"not certificate material")
    approved = dict(confirmed=True, expectedRevision=after["revision"])
    draft_key = str(uuid.uuid4())
    api(route, approved, 403, "DELETE")
    grant(after)
    assert api(route)["deletionReview"] is None
    terminal(api(route, approved, 202, "DELETE"), "certificate.material_unavailable")
    assert marker.read_bytes() == b"not certificate material" and handshake() == fingerprint
    marker.unlink()
    assert api(route)["deletionReview"] == after
    print("PASS LinuxSystem unknown material preserved, active HTTPS unchanged", flush=True)
    draft_key = str(uuid.uuid4())
    removed = terminal(api(route, approved, 202, "DELETE"))
    assert handshake() == baseline and not root.exists()
    api(route, expected=404)
    assert not api("certificates")
    assert terminal(api(route, approved, 202, "DELETE")) == removed
    api(route, stale, 409, "DELETE", "certificate.removal_changed")
    print("PASS LinuxSystem exact removal and bootstrap TLS restored, receipt replayed, changed review rejected", removed, flush=True)

    executable = Path(f"/proc/{pid}/exe").resolve(strict=True)
    subprocess.run(["systemctl", "restart", "relaxkonos-server.service"], check=True, timeout=50)
    for _ in range(150):
        try:
            with socket.create_connection(("127.0.0.1", 5000), timeout=1):
                current = int(subprocess.check_output(["systemctl", "show", "relaxkonos-server", "-p", "MainPID", "--value"]))
                assert current and current != pid and Path(f"/proc/{current}/exe").samefile(executable)
                pid = current
                break
        except ConnectionRefusedError:
            time.sleep(.2)
    else:
        raise RuntimeError("Core did not return after removal")
    assert handshake() == baseline
    token = sign_in("Certificate receipt recovery")["accessToken"]
    api(route, expected=404)
    api(route, approved, 403, "DELETE")
    grant(after)
    assert terminal(api(route, approved, 202, "DELETE")) == removed
    grant(before)
    api(route, stale, 409, "DELETE", "certificate.removal_changed")
    assert not api("certificates") and not root.exists()
    print("PASS LinuxSystem fresh login after restart required exact grant, recovered original operation and rejected changed revision", removed, flush=True)
    raise SystemExit(0)


if sys.argv[3:] == ["--certificate-transfer"]:
    import hashlib
    import sqlite3
    import ssl
    import time

    assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
    data = Path("/var/lib/relaxkonos/server")
    cli = Path(f"/proc/{pid}/exe").resolve(strict=True)
    cfg = dict(line.split("=", 1) for line in Path("/etc/relaxkonos/server.env").read_text().splitlines() if "=" in line)
    cfg.update(PATH="/usr/bin:/bin", DOTNET_ENVIRONMENT="Production", ASPNETCORE_ENVIRONMENT="Production")
    transfer = Path("/opt/input.bin").read_bytes()
    assert len(transfer) == 48
    destination = str(uuid.UUID(bytes=transfer[:16]))
    secret = transfer[16:]
    token = sign_in("Certificate transfer")["accessToken"]
    grant = api("privileged/elevation", dict(capability="CertificateCreateSelfSigned",
                target="certificates/self-signed", password=password))
    assert grant["elevated"]
    del password
    draft_key = str(uuid.uuid4())
    issued = api("certificates/self-signed", dict(domains=["localhost", "127.0.0.1"], validityDays=7), 202)
    cid = str(uuid.UUID(issued["certificateId"]))
    for attempt in range(60):
        state = api("certificates/operations/" + issued["operationId"])["state"]
        if state == "succeeded":
            break
        assert state in ("running", "queued"), state
        time.sleep(.25)
    assert state == "succeeded"
    public = api("certificates/" + cid)
    assert public["kind"] == "selfSigned" and public["renewal"]["automaticEnabled"] is False
    print("PASS PAM and real self-signed issuance without automatic ACME renewal", flush=True)
    index = json.loads((data / "managed-certificates" / cid / "current.json").read_bytes())
    folder = data / "managed-certificates" / cid / "versions" / index["version"]
    chain = (folder / "fullchain.pem").read_bytes()
    with sqlite3.connect(f"file:{data}/relaxkonos.db?mode=ro", uri=True) as db:
        revision, = db.execute("SELECT revision FROM certificate_records WHERE certificate_id=?", (cid,)).fetchone()
    db.close()
    def digest(value):
        return hashlib.sha256(value).hexdigest().upper()

    pins = [cfg["Observability__InstanceId"], destination, cid, index["version"], str(revision),
            digest(ssl.PEM_cert_to_DER_cert(chain.decode())), digest(chain), digest(secret)]

    def export(expected, args=pins, key=secret):
        result = subprocess.run([cli, "certificate-transfer", "export", *args], cwd=cli.parent,
                                user=991, group=991, extra_groups=[], env=cfg, input=key, capture_output=True, timeout=15)
        assert result.returncode == expected, (result.returncode, expected)
        if expected:
            assert not result.stdout
        return result.stdout

    export(75)
    subprocess.run(["systemctl", "stop", "relaxkonos-server.service"], check=True, timeout=35)
    export(66, key=os.urandom(32))
    for index, invalid in [(0, str(uuid.uuid4())), (3, uuid.uuid4().hex), (4, str(revision + 1)),
                           (5, "0" * 64), (6, "0" * 64)]:
        export(66, pins[:index] + [invalid] + pins[index+1:])
    sealed = export(0)
    assert (folder / "private.key").read_bytes() not in sealed and b"PRIVATE KEY" not in sealed
    assert json.loads(sealed)["Manifest"]["RevocationWatermark"] == revision
    Path("/opt/transfer.bin").write_bytes(sealed)
    Path("/opt/pins.json").write_text(json.dumps(pins))
    print("PASS busy, wrong key, host, version, revision, leaf and chain refused before encrypted export", flush=True)
    subprocess.run(["systemctl", "start", "relaxkonos-server.service"], check=True, timeout=35)
    raise SystemExit(0)


def check_webserver_observer(denied=403):
    # Never address a real instance or operation, even if access control regresses.
    missing = "rkabsent" + uuid.uuid4().hex
    api("webservers/current-nginx", dict(serverId=missing), expected=denied, method="PUT")
    api("webservers/operations/" + str(uuid.uuid4()) + "/cancel", method="POST", expected=denied)
    api("webservers/" + missing + "/publication-records/preview",
        dict(expectedRevision="0" * 64, withdrawId=missing, withdrawUpdatedAt="2000-01-01T00:00:00Z"),
        expected=denied)
    api("webservers/native/ni_" + "0" * 64 + "/sites/preview",
        dict(kind="update", expectedRevision="0" * 64, siteRef="ns_" + "0" * 64,
             changes=[dict(kind="listenPort", fieldRef="nf_" + "0" * 64, port=18085)]), expected=denied)


if sys.argv[3:] == ["--tunnel-roles"]:
    # Only run on a system installation that already passes the read-only purge probe.
    def purge_check(code):
        cli = f"/opt/relaxkonos/versions/{version}/server/RelaxKonOS.Server"
        result = subprocess.run([cli, "check-data-purge", "/var/lib/relaxkonos/server"],
                                cwd="/", env={"PATH": "/usr/bin:/bin"}, capture_output=True, timeout=25)
        assert result.returncode == code, (result.returncode, code)
        assert result.stdout == (b"purge-check-ok\n" if code == 0 else b"purge-blocked retained=tunnels.definitions\n")

    route = "tunnels/profiles"
    def check_role(controller):
        status, body = api(route, return_wire=True)
        row, = json.loads(body)
        assert row["id"] == identity and row["tokenConfigured"] is True
        if controller:
            assert row["token"] == value and api(profile)["token"] == value
        else:
            assert row.get("token") is None and value.encode() not in body
            api(profile, expected=403)
            api(profile + "/secret", dict(token=uuid.uuid4().hex, expectedRevision=row["revision"]), 403, "PUT")
            api("tunnels/frps/editor", expected=403)
            status, body = api("tunnels/frps", return_wire=True)
            assert all(json.loads(body).get(k) is None for k in ("token", "dashboardPassword"))
        assert value.encode() not in api("tunnels/drafts", return_wire=True)[1]

    first = sign_in("Tunnel first")
    owner = first
    token = first["accessToken"]
    assert not api(route)
    purge_check(0)
    name = "Retention-" + uuid.uuid4().hex[:12]
    _, body = api(route, dict(name=name, host="127.0.0.1", port=17099, authKind="token", tlsMode="default",
                              runtimeMode="managed", externalExecutablePath=None), 201, return_wire=True)
    identity = str(uuid.UUID(json.loads(body)["id"]))
    profile = route + "/" + identity
    try:
        purge_check(66)
        value = uuid.uuid4().hex
        api(profile + "/secret", dict(token=value), 400, "PUT")
        api(profile + "/secret", dict(token=value, expectedRevision=1), 204, "PUT")
        api(profile + "/secret", dict(token=uuid.uuid4().hex, expectedRevision=1), 409, "PUT")
        check_role(True)
        purge_check(66)
        token = None
        owner = sign_in("Tunnel second")
        del password
        token = first["accessToken"]
        check_role(False)
        refreshed = api("auth/refresh", dict(refreshToken=first["refreshToken"]))["tokens"]
        token = refreshed["accessToken"]
        check_role(False)
        api("auth/logout", dict(refreshToken=refreshed["refreshToken"]), expected=204)
        api(route, expected=401)
        token = owner["accessToken"]
        check_role(True)
        print("PASS FRPC configured state without token after handover and refresh, logout revoked reads, successor retained access")
    finally:
        token = owner["accessToken"]
        current = api(profile)
        assert current["name"] == name and current["id"] == identity and current["revision"] == 2
        api(profile, method="DELETE", expected=405)
        selection = dict(recordId=identity, profileId=identity, revision=current["revision"], dataId="tunnels.profiles")
        review = api("tunnels/removals/review", selection)
        assert all(review[k] == v for k, v in selection.items())
        removed = api("tunnels/removals/apply", dict(review=review, confirmedDataId="tunnels.profiles"))
        assert removed == dict(operationId=review["operationId"], dataId="tunnels.profiles", recordId=identity,
                               revision=current["revision"])
        assert api("tunnels/removals/" + review["operationId"]) == removed
        assert not api(route)
        purge_check(0)
        api("auth/logout", dict(refreshToken=owner["refreshToken"]), expected=204)
    print("PASS tunnel profile and encrypted credential blocked real purge probe, API removal released it")
    sys.exit(0)


if sys.argv[3:] in (["--recovery-roles"], ["--recovery-roles", "--bookmark-removal"]):
    removal = "--bookmark-removal" in sys.argv
    if removal:
        import socket
        from concurrent.futures import ThreadPoolExecutor
        from threading import Barrier

        assert user == "rktest" and Path(__file__) == Path("/opt/recovery-roles.py")
        assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
        assert {name for _, name in socket.if_nameindex()} == {"lo"}
        bookmarks = "browser/bookmarks"
        review_route = bookmarks + "/removal/review"
        apply_route = bookmarks + "/removal/apply"

        def review(count):
            plan = api(review_route, method="POST")
            assert plan["dataId"] == "browser.bookmarks" and plan["count"] == count
            return dict(review=plan, confirmedDataId=plan["dataId"])

        def observer_denied():
            api(review_route, method="POST", expected=403)
            api(apply_route, pending, expected=403)
            assert api(bookmarks) == original

    # The isolated host has no business recovery binding. A controller reaches
    # the missing-key check. Observers must be rejected before it.
    def transfers(expected):
        for route, body in (
            (descriptor + "export-descriptor", None),
            (descriptor + "restore-descriptor", dict(data="AA==", confirmed=True)),
            (subscription_backup, None),
            (subscription_restore, invalid_backup),
            ("guardian/backups/" + str(uuid.uuid4()), None),
            ("guardian/restore", dict(data="AA==")),
            ("browser/bookmarks/backup", None),
            ("browser/bookmarks/restore", dict(data="AA==")),
        ):
            api(route, body, method="POST", expected=expected)

    def observe(expected=200):
        for path in ("browser/settings", "browser/bookmarks?limit=1", "browser/history?limit=1"):
            api(path, expected=expected)
        api("guardian/workloads", expected=expected)
        api("application-deployments/catalog", expected=expected)
        api("webservers/current-nginx", expected=expected)
        api("webservers/native", expected=expected)

    check_webserver_observer(401)
    transfers(401)
    login = api("auth/login", dict(identifier=user, password=password, clientPlatform="linux",
                                   deviceName="Recovery first", clientVersion="1.0"))
    first = login["tokens"]
    registry = "registry/users/" + str(uuid.UUID(login["user"]["id"]))
    workspace = "workspaces/" + str(uuid.UUID(login["workspace"]["id"]))
    del login
    app_settings = "app-settings/relaxkonos.explorer/workspace/view"
    browser = registry + "/values?scope=workspace&path=Workspace%5CBrowser"
    # Do not supply a revision, existing delete target, wallpaper or settings document.
    # A controller reaches revision validation. A former controller must not.
    change = dict(scope="workspace", path=r"Workspace\Browser", name="historyEnabled",
                  valueType="boolean", value=False)
    writes = [
        ("PUT", registry + "/values", change),
        ("POST", registry + "/keys", None),
        ("POST", registry + "/values/rename", None),
        ("DELETE", registry + "/values", None),
        ("DELETE", registry + "/keys", None),
        ("PUT", app_settings, None),
        ("DELETE", "app-settings/test.missing." + uuid.uuid4().hex, None),
        ("POST", workspace + "/wallpaper", None),
        *(("PUT", workspace + "/" + key, None)
          for key in ("preferences", "terminal-settings", "environment", "window-layouts")),
    ]

    def verify_settings(*, controller=False, revoked=False):
        denied = 401 if revoked else 403
        for route in (browser, registry + "/keys?scope=workspace&path=Workspace",
                      registry + "/summary", app_settings,
                      workspace + "/preferences", workspace + "/terminal-settings",
                      workspace + "/environment", workspace + "/window-layouts"):
            api(route, expected=denied if revoked else 200)
        # User discovery is a read with an independent host privilege check.
        info = api("registry/context", expected=denied if revoked else 200)
        visible = api("registry/check-elevation", dict(users=True, serverRuntime=False, owners=[]),
                      expected=denied if revoked else 200)
        if not revoked:
            assert isinstance(visible, bool) and info["canDiscoverUsers"] is visible
        api("registry/users", expected=200 if visible else denied)
        api(workspace + "/wallpaper/" + uuid.uuid4().hex, expected=denied if revoked else 404)
        if controller:
            api(registry + "/values", change, method="PUT", expected=428)
        else:
            for verb, path, payload in writes:
                api(path, payload, method=verb, expected=denied)
    token = first["accessToken"]
    observe()
    verify_settings(controller=True)
    transfers(409)
    if removal:
        assert api(bookmarks) == []
        api(bookmarks, dict(title="First", url="https://first.example.test/"), 201)
        original = api(bookmarks)
        assert len(original) == 1
        pending = review(1)
    token = None
    second = sign_in("Recovery second")
    del password
    token = first["accessToken"]
    observe()
    verify_settings()
    check_webserver_observer()
    transfers(403)
    if removal:
        observer_denied()
    print("PASS eight recovery routes rejected a superseded controller while reads survived")
    refreshed = api("auth/refresh", dict(refreshToken=first["refreshToken"]))["tokens"]
    token = refreshed["accessToken"]
    observe()
    verify_settings()
    check_webserver_observer()
    transfers(403)
    if removal:
        observer_denied()
    api("auth/logout", dict(refreshToken=refreshed["refreshToken"]), expected=204)
    observe(401)
    verify_settings(revoked=True)
    check_webserver_observer(401)
    transfers(401)
    print("PASS refreshed observer denied all eight transfers, logout revoked reads")
    token = second["accessToken"]
    observe()
    verify_settings(controller=True)
    transfers(409)
    if removal:
        api(apply_route, pending, expected=409)
        assert api(bookmarks) == original
        stale = review(1)
        api(bookmarks, dict(title="Second", url="https://second.example.test/"), 201)
        both = api(bookmarks)
        assert len(both) == 2 and original[0] in both
        api(apply_route, stale, expected=409)
        assert api(bookmarks) == both
        print("PASS bookmark review denied after handoff and observer refresh, cross-session and stale plans refused")
        approved = review(2)
        barrier = Barrier(2, timeout=10)

        def confirm():
            barrier.wait()
            return api(apply_route, approved, expected=(200, 409), return_wire=True)

        with ThreadPoolExecutor(max_workers=2) as pool:
            results = [pool.submit(confirm) for _ in range(2)]
            (success, receipt), (conflict, _) = sorted(task.result() for task in results)
        assert (success, conflict) == (200, 409)
        assert json.loads(receipt) == dict(planId=approved["review"]["planId"], dataId="browser.bookmarks", removed=2)
        api(apply_route, approved, expected=409)
        assert api(bookmarks + "/removal/receipts/" + approved["review"]["planId"]) == json.loads(receipt)
        assert api(bookmarks) == []
        print("PASS concurrent bookmark confirmations returned 200 and 409, two removed once and replay rejected")
    api("auth/logout", dict(refreshToken=second["refreshToken"]), expected=204)
    observe(401)
    verify_settings(revoked=True)
    check_webserver_observer(401)
    transfers(401)
    print("PASS active controller reached recovery key checks and lost access after logout")
    print("PASS Browser settings, bookmarks and history followed handoff, refresh and both logouts")
    print("PASS Web Server observations survived handoff and refresh, management and both previews forbidden, both logouts revoked access")
    print("PASS registry, workspace and app settings reads and twelve writes across handover, refresh and logout")
    sys.exit(0)


if sys.argv[3:] == ["--docker-handover"]:
    # Two test device identities for this account. No real Docker resource is a mutation target.
    missing = "rkabsent" + uuid.uuid4().hex
    invalid_action = "docker/container-changes/apply"
    engine_path = "docker/engine-changes/"
    restart = dict(action="restart", stopActivationSocket=False)
    api("docker/proxy", expected=401)
    api("docker/proxy/review", method="POST", expected=401)
    api("docker/proxy/apply", method="POST", expected=401)
    api("docker/proxy/operations/"+str(uuid.uuid4()), expected=401)
    api(engine_path + "review", restart, expected=401)
    api(engine_path + "apply", method="POST", expected=401)
    api(engine_path + "operations/" + str(uuid.uuid4()), expected=401)
    creation = "docker/network-creations/"
    network_path = "docker/network-removals/"
    operation = network_path+"operations/"+str(uuid.uuid4())
    api(invalid_action, expected=401, method="POST")
    api(network_path+"review", expected=401, method="POST")
    api(creation+"review", expected=401, method="POST")
    api("docker/volume-changes/review", expected=401, method="POST")
    api("docker/image-removals/review", expected=401, method="POST")
    api("docker/image-pulls/review", expected=401, method="POST")
    api("docker/image-imports/review", expected=401, method="POST")
    api("docker/image-exports/invalid", expected=401)
    api("docker/container-creations/review", expected=401, method="POST")
    # The stale controller token is still a valid access token. Require live workspace
    # state for native reads. Use the component observation, which cannot initialize a runtime.
    observations = ("docker/inventory", "docker/inventory/catalog", "docker/status", "firewall/rules", "firewall/policy", "tailscale/status",
                    "gateway-proxy/squid/native/status", "tunnels/instances", "file-services/smb/status",
                    "databases/mysql/instances", "event-alerts/alerts", "application-deployments/catalog",
                    "components/sing-box/state", "webservers/current-nginx", "webservers/native")

    def denied_control():
        check_webserver_observer()
        api(engine_path + "review", restart, expected=403)
        api(engine_path + "apply", dict(review=offered, confirmed=False), expected=403)
        api(engine_receipt, expected=403)
        api("firewall/rules/preview", method="POST", expected=403)
        api("firewall/policy/preview", method="POST", expected=403)
        api("firewall/operations/" + str(uuid.uuid4()), expected=403)
        api("firewall/policy/operations/" + str(uuid.uuid4()), expected=403)
        api(squid_listener + "receipt", squid_unknown, 403)

    def revoked():
        for route in observations:
            api(route, expected=401)

    first = sign_in("System acceptance observer")
    outstanding = {"first": first}
    try:
        token = first["accessToken"]
        offered = api(engine_path + "review", restart)
        engine_receipt = engine_path + "operations/" + offered["operationId"]
        api("docker/containers/" + missing, expected=404)
        token = None
        second = sign_in("System acceptance")
        outstanding["second"] = second
        del password
        token = first["accessToken"]
        denied_control()
        for route in observations:
            api(route)
        print("PASS previous controller retained scoped observations across", len(observations), "routes")
        api(invalid_action, expected=403, method="POST")
        api(network_path+"review", expected=403, method="POST")
        api(network_path+"apply", expected=403, method="POST")
        api(operation, expected=403)
        api(creation+"review", expected=403, method="POST")
        api(creation+"apply", expected=403, method="POST")
        api(creation+"operations/"+str(uuid.uuid4()), expected=403)
        api("docker/volume-changes/review", expected=403, method="POST")
        api("docker/image-removals/review", expected=403, method="POST")
        api("docker/image-pulls/review", expected=403, method="POST")
        api("docker/image-imports/review", expected=403, method="POST")
        api("docker/image-exports/invalid", expected=403)
        api("docker/container-creations/review", expected=403, method="POST")
        api("docker/volume-changes/apply", expected=403, method="POST")
        api("docker/image-removals/apply", expected=403, method="POST")
        api("docker/image-pulls/apply", expected=403, method="POST")
        api("docker/image-imports/apply", expected=403, method="POST")
        api("docker/container-creations/apply", expected=403, method="POST")
        api("docker/volume-changes/operations/"+str(uuid.uuid4()), expected=403)
        api("docker/image-removals/operations/"+str(uuid.uuid4()), expected=403)
        api("docker/image-pulls/operations/"+str(uuid.uuid4()), expected=403)
        api("docker/image-imports/operations/"+str(uuid.uuid4()), expected=403)
        api("docker/container-creations/operations/"+str(uuid.uuid4()), expected=403)
        api("docker/proxy", expected=403)
        api("docker/proxy/review", method="POST", expected=403)
        api("docker/proxy/apply", method="POST", expected=403)
        api("docker/proxy/operations/"+str(uuid.uuid4()), expected=403)
        api("docker/containers/" + missing, expected=403)
        api("docker/compose/projects/" + missing + "/stop/review", expected=403, method="POST")
        print("PASS previous controller blocked after handover, native observation retained")
        token = None
        observer = api("auth/refresh", dict(refreshToken=first["refreshToken"]))["tokens"]
        outstanding["first"] = observer
        token = observer["accessToken"]
        denied_control()
        api("docker/inventory")
        api(invalid_action, expected=403, method="POST")
        api(network_path+"review", expected=403, method="POST")
        api(network_path+"apply", expected=403, method="POST")
        api(operation, expected=403)
        api(creation+"review", expected=403, method="POST")
        api(creation+"apply", expected=403, method="POST")
        api(creation+"operations/"+str(uuid.uuid4()), expected=403)
        api("docker/volume-changes/review", expected=403, method="POST")
        api("docker/image-removals/review", expected=403, method="POST")
        api("docker/image-pulls/review", expected=403, method="POST")
        api("docker/image-imports/review", expected=403, method="POST")
        api("docker/image-exports/invalid", expected=403)
        api("docker/container-creations/review", expected=403, method="POST")
        api("docker/volume-changes/apply", expected=403, method="POST")
        api("docker/image-removals/apply", expected=403, method="POST")
        api("docker/image-pulls/apply", expected=403, method="POST")
        api("docker/image-imports/apply", expected=403, method="POST")
        api("docker/container-creations/apply", expected=403, method="POST")
        api("docker/volume-changes/operations/"+str(uuid.uuid4()), expected=403)
        api("docker/image-removals/operations/"+str(uuid.uuid4()), expected=403)
        api("docker/image-pulls/operations/"+str(uuid.uuid4()), expected=403)
        api("docker/image-imports/operations/"+str(uuid.uuid4()), expected=403)
        api("docker/container-creations/operations/"+str(uuid.uuid4()), expected=403)
        api("docker/proxy", expected=403)
        api("docker/proxy/review", method="POST", expected=403)
        api("docker/proxy/apply", method="POST", expected=403)
        api("docker/proxy/operations/"+str(uuid.uuid4()), expected=403)
        api("auth/logout", dict(refreshToken=observer["refreshToken"]), expected=204)
        del outstanding["first"]
        revoked()
        print("PASS refreshed observer restricted and logout revoked native observation")
        token = second["accessToken"]
        fresh = api(engine_path + "review", restart)
        assert fresh["revision"] == offered["revision"] and fresh["operationId"] != offered["operationId"]
        api(engine_receipt, expected=404)
        api(operation, expected=404)
        api("docker/volume-changes/operations/"+str(uuid.uuid4()), expected=404)
        api("docker/image-removals/operations/"+str(uuid.uuid4()), expected=404)
        api("docker/image-pulls/operations/"+str(uuid.uuid4()), expected=404)
        api("docker/image-imports/operations/"+str(uuid.uuid4()), expected=404)
        api("docker/container-creations/operations/"+str(uuid.uuid4()), expected=404)
        api(creation+"review", dict(name="bridge", driver="bridge"), expected=400)
        api(network_path+"review", dict(networkId="short", name="test", driver="bridge", scope="local"), expected=400)
        api("docker/containers/" + missing, expected=404)
        api("auth/logout", dict(refreshToken=second["refreshToken"]), expected=204)
        del outstanding["second"]
        revoked()
        print("PASS logout of both sessions revoked", len(observations), "observation routes")
        api("docker/containers/" + missing, expected=401)
        api(engine_path + "review", restart, expected=401)
        api(engine_receipt, expected=401)
        print("PASS engine reviews and receipt scope across control transfer, refresh and logout")
        print("PASS active controller reached Docker inspect, logout revoked management")
    finally:
        for item in outstanding.values():
            token = item["accessToken"]
            api("auth/logout", dict(refreshToken=item["refreshToken"]), expected=(204, 401))
    sys.exit(0)

restart_core = sys.argv[3:] == ["--container-live", "--confirm-restart-core"]
acceptance_session = sign_in("System acceptance")
token = acceptance_session["accessToken"]
if not restart_core:
    del password


def reviewed_compose(project, root):
    import hashlib
    import re
    assert re.fullmatch("rktest[a-f0-9]{16}", project)
    path = Path(root) / "compose.yaml"
    assert path.parent.name == project and path.parent.parent == Path("/var/tmp")
    def witness():
        return subprocess.check_output(["docker", "compose", "--project-name", project, "-f", str(path),
                                        "exec", "-T", "cache", "printenv", "ACCEPTANCE"], text=True).strip()
    assert witness() == "A"
    inventory = api("docker/inventory")
    row, = [r for r in inventory["projects"]["items"] if r["value"]["name"] == project]
    target = dict(projectRef=row["resourceKey"], expectedRevision=row["revision"])
    select = dict(target=target, selection=dict(root=root, files=[path.name], environmentFiles=[], profiles=[]))
    api("docker/compose/source", dict(select, target=dict(target, expectedRevision="A"*64)), 409)
    source = api("docker/compose/source", select)
    def review(source):
        return dict(target=target, sourceRef=source["sourceRef"])
    original = path.read_text()
    assert "ACCEPTANCE: A" in original
    path.write_text(original.replace("ACCEPTANCE: A", "ACCEPTANCE: B"))
    api("docker/compose/review", review(source), 409)
    assert witness() == "A"
    print("PASS stale project revision and changed source rejected before publish", flush=True)
    selected = review(api("docker/compose/source", select))
    preview = api("docker/compose/review", selected)
    if preview["issues"]:
        raise RuntimeError("Review blocked: " + ", ".join(preview["issues"]))
    service, = preview["services"]
    assert service["service"] == "cache" and service["existingContainers"] == 1 and service["publishedPorts"] == 0
    operation = uuid.uuid4()
    intent = dict(selected, reviewId=preview["reviewId"])
    body = dict(operationId=str(operation), intent=intent)
    api("docker/compose/apply", body, 403)
    target = "docker:compose:" + hashlib.sha256((operation.hex + "\n" + intent["reviewId"]).encode()).hexdigest().upper()
    assert api("privileged/elevation", dict(capability="DockerComposeDeploy", target=target))["elevated"]
    receipt = api("docker/compose/apply", body)
    print("Compose phase", receipt["phase"], flush=True)
    assert receipt["operationId"] == str(operation) and receipt["phase"] == "verified"
    assert api("docker/compose/operations/" + str(operation)) == receipt
    assert api("docker/compose/apply", body) == receipt and witness() == "B"
    api("docker/compose/apply", dict(body, intent=dict(intent, reviewId="invalid")), 409)
    with (Path(__file__).parent / "verified.json").open("x") as file:
        json.dump(receipt, file)
    print("PASS reviewed Compose A to B, verified receipt, idempotent replay and operation conflict", flush=True)


if restart_core or sys.argv[3:] == ["--container-live"]:

    def docker(*args):
        return subprocess.check_output(["docker", *args], text=True, timeout=30).strip()

    name = "rkstandalone" + uuid.uuid4().hex
    assert docker("image", "inspect", "redis:8-alpine", "--format", "{{len .Config.Volumes}}") == "0"
    ids = []

    def create(suffix, *extra):
        cid = docker("create", "--pull=never", "--network=none", "--name", name + suffix,
                     "--label", "rkfixture=" + name, *extra, "redis:8-alpine", "sleep", "300")
        assert re.fullmatch("[a-f0-9]{64}", cid)
        ids.append(cid)
        return cid

    def current(cid):
        return docker("inspect", "--format", "{{.Name}} {{.State.Status}} {{.State.StartedAt}}", cid).split()

    root = "docker/container-changes/"

    def intent(cid, action, **fields):
        selected, state, _ = current(cid)
        return dict(containerId=cid, name=selected[1:], state=state, action=action, force=False) | fields

    def review(action, **fields):
        proposal = intent(cid, action, **fields)
        result = api(root + "review", proposal)
        assert all(result["change"][k] == v for k, v in proposal.items())
        assert len(result["revision"]) == len(result["reviewId"]) == 64
        return dict(confirmed=True, review=result)

    def apply(commit):
        operation = commit["review"]["operationId"]
        receipt = api(root + "apply", commit)
        assert receipt["success"] and receipt["phase"] == "verified" and receipt["operationId"] == operation, receipt["phase"]
        assert api(root + "operations/" + operation) == api(root + "apply", commit) == receipt
        return receipt

    def service_pids():
        units = ["relaxkonos-guardian", "relaxkonos-privileged-helper", "docker", "nginx", "squid"]
        result = subprocess.check_output(["systemctl", "show", *units, "-p", "MainPID", "--value"], text=True)
        values = [int(value) for value in result.split()]
        assert len(values) == len(units) and min(values) > 1
        return values

    def test_restart(commit, receipt):
        global pid, token, password
        import time
        before = service_pids()
        running = current(cid)
        assert running[1] == "running"
        # Explicitly restart only the installed test Core. Never pass credentials to a replacement peer.
        previous_pid = pid
        token = None
        subprocess.run(["systemctl", "restart", "relaxkonos-server.service"], timeout=90, check=True)
        for _ in range(120):
            pid = int(subprocess.check_output(["systemctl", "show", "relaxkonos-server", "-p", "MainPID", "--value"]))
            if pid > 1 and pid != previous_pid:
                assert Path(f"/proc/{pid}/exe").samefile(f"/opt/relaxkonos/versions/{version}/server/RelaxKonOS.Server")
                try:
                    api("auth/me", expected=401)
                    break
                except (ConnectionError, http.client.RemoteDisconnected):
                    pass
            time.sleep(.5)
        else:
            raise TimeoutError("Core did not return")
        query = root + "operations/" + receipt["operationId"]
        other = sign_in("System acceptance observer")
        token = other["accessToken"]
        try:
            api(query, expected=403)
        finally:
            api("auth/logout", dict(refreshToken=other["refreshToken"]), expected=204)
            token = None
        token = sign_in("System acceptance")["accessToken"]
        del password
        assert api(query) == receipt and api(root + "apply", commit) == receipt
        assert current(cid) == running and before == service_pids()
        print("PASS Core restart, independent workload, device-scoped durable receipt and no duplicate execution", flush=True)

    try:
        cid = create("")
        project = create("compose", "--label", "com.docker.compose.project=" + name)
        api(root + "review", intent(project, "start"), expected=409)
        api(root + "review", intent(cid, "start", containerId=cid[:12]), expected=400)
        api("docker/containers/" + cid + "/start", dict(confirmed=True), expected=(404, 405))
        api("docker/containers/" + cid, dict(name=name + "unexpected"), method="PUT", expected=(404, 405))
        start = review("start")
        api(root + "apply", dict(confirmed=True), expected=428)
        api(root + "apply", dict(start, confirmed=False), expected=400)
        api(root + "apply", dict(start, review=dict(start["review"], reviewId="0"*64)), expected=409)
        assert current(cid)[:2] == ["/"+name, "created"]
        apply(start)
        assert current(cid)[1] == "running"
        rows = api("docker/inventory/catalog")["containers"]
        assert [row["id"] for row in rows if row["names"] == name] == [cid]
        assert api("docker/containers/" + cid)["id"] == cid
        assert api("docker/containers/" + cid + "/stats")["containerId"] == cid
        for alias in (name, cid[:12]):
            for suffix in ("", "/stats", "/logs"):
                api("docker/containers/" + alias + suffix, expected=404)
        print("PASS Docker catalog full ID, matching details and statistics, aliases and short IDs refused")
        before = current(cid)[2]
        stale = review("stop")
        restart = review("restart")
        api(root + "apply", dict(stale, review=dict(stale["review"], change=intent(cid, "stop", force=True))), expected=409)
        restarted = apply(restart)
        assert current(cid)[2] != before
        if restart_core:
            unused = review("pause")
            test_restart(restart, restarted)
            api(root + "apply", unused, expected=409)
            assert current(cid)[1] == "running"
        api(root + "apply", stale, expected=409)
        assert current(cid)[1] == "running"
        print("PASS isolated container start, restart, retired routes, unconfirmed, stale and altered review, Compose protection", flush=True)
        apply(review("pause"))
        assert current(cid)[1] == "paused"
        apply(review("unpause"))
        assert current(cid)[1] == "running"
        prior = current(cid)
        collision = review("rename", newName=name + "compose")
        refused = api(root + "apply", collision)
        assert refused["phase"] == "refused" and refused["success"] is False
        assert refused["operationId"] == collision["review"]["operationId"]
        assert api(root + "operations/" + refused["operationId"]) == api(root + "apply", collision) == refused
        assert current(cid) == prior and current(project)[:2] == ["/" + name + "compose", "created"]
        apply(review("rename", newName=name + "renamed"))
        assert api(root + "apply", collision) == refused
        print("PASS occupied name refused, retry stable and new reviewed rename accepted")
        assert current(cid)[0] == "/" + name + "renamed"
        apply(review("stop", force=True))
        assert current(cid)[1] == "exited"
        apply(review("delete"))
        assert current(project)[1] == "created"
        assert docker("ps", "-aq", "--no-trunc", "--filter", "label=rkfixture=" + name) == project
        print("PASS pause, resume, rename, forced stop and deletion with seven durable receipts and replay checks")
    finally:
        for owned in docker("ps", "-aq", "--no-trunc", "--filter", "label=rkfixture=" + name).splitlines():
            assert owned in ids
            docker("rm", "--force", owned)
        assert not docker("ps", "-aq", "--filter", "label=rkfixture=" + name)
    sys.exit(0)

if sys.argv[3:] in (["--draft-live"], ["--compose-retain"], ["--compose-discard"], ["--compose-handoff"]):
    import time
    retain = sys.argv[3:] == ["--compose-retain"]
    handoff = sys.argv[3:] == ["--compose-handoff"]
    discard = handoff or sys.argv[3:] == ["--compose-discard"]
    control = Path("/opt/compose-review")
    if retain or discard:
        assert user == "rktest" and Path("/opt/test-compose-discard").is_file()
        assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
    previous = json.loads(control.read_bytes()) if discard else None
    name = previous["name"] if discard else "rkhttp" + uuid.uuid4().hex
    assert re.fullmatch("rkhttp[a-f0-9]{32}", name)
    root = Path("/var/lib/relaxkonos/docker-compose")
    if (retain or discard) and Path("/opt/test-compose-custom").is_file():
        root = root.parent/"server/custom-compose"
    directory = root / name
    assert directory.exists() == discard and not directory.is_symlink() and not root.is_symlink()
    source = directory / "compose.source.yaml"
    resolved = directory / "compose.resolved.yaml"
    document = "services:\n  probe:\n    image: redis:8-alpine\n    pull_policy: never\n    command: [sleep, '180']\n"
    definition = dict(name=name, composeYaml=document)

    def docker(*args):
        return subprocess.check_output(["docker", *args], text=True, timeout=30).strip()

    def members():
        return docker("ps", "-aq", "--no-trunc", "--filter", "label=com.docker.compose.project=" + name)

    def wait_for(op, expected):
        for _ in range(120):
            record = api("docker/stack-operations/" + op)
            assert record["operationId"] == op and record["projectName"] == name
            if record["state"] not in ("queued", "running"):
                assert record["state"] == expected, (record["state"], record.get("problemCode"))
                return record
            time.sleep(.25)
        raise TimeoutError("No terminal receipt")

    assert not members() and docker("image", "inspect", "redis:8-alpine", "--format", "{{len .Config.Volumes}}") == "0"
    if discard:
        prefix = "docker/compose/projects/" + name + "/discard/"
        apply = prefix + "apply"
        draft_key = uuid.uuid4().hex
        assert not members() and source.read_text() == document
        assert wait_for(previous["operationId"], "succeeded")["kind"] == "delete"
        api(apply, previous["request"], 409)
        review = api(prefix + "review", method="POST")
        assert review["action"] == "discard" and review["projectName"] == name
        assert review["containers"] == review["networks"] == review["volumes"] == 0
        request = dict(confirmed=True, expectedRevision=review["revision"], reviewId=review["reviewId"])
        api(apply, dict(request, confirmed=False), 400)
        api("docker/compose/projects/" + name + "/delete/apply", request, 409)
        marker = directory/".env"
        marker.touch(exist_ok=False)
        api(apply, request, 409)
        assert marker.exists() and source.read_text() == document
        marker.unlink()
        held = root/"held-source"
        source.rename(held)
        try:
            with source.open("xb") as stream:
                os.fchown(stream.fileno(), held.stat().st_uid, held.stat().st_gid)
                os.fchmod(stream.fileno(), held.stat().st_mode & 0o777)
                stream.write(held.read_bytes())
            assert source.stat().st_ino != held.stat().st_ino
            api(apply, request, 409)
            assert source.read_text() == document
        finally:
            held.replace(source)
        os.link(source, held)
        try:
            api(apply, request, 409)
            assert held.samefile(source)
        finally:
            held.unlink()
        print("PASS installed discard rejected equal-content replacement and hardlinked source")
        print("PASS installed discard rejected prior process grant, cross-action ticket, missing consent and folder drift")
        if handoff:
            base = "docker/compose/sources/" + name + "/uninstall/"
            def grant():
                proposal = api(base+"review", method="POST")
                assert proposal["projectName"] == name
                assert re.fullmatch("uplan-[0-9a-f]{32}", proposal["planId"])
                payload = dict(review=proposal, confirmed=True)
                api(base+"authorize", dict(payload, confirmed=False), 400)
                api(base+"authorize", dict(payload, review=dict(proposal, reviewId=review["reviewId"])), 409)
                api(apply, dict(request, expectedRevision=proposal["revision"], reviewId=proposal["reviewId"]), 409)
                issued = api(base+"authorize", payload)
                assert issued["planId"] == proposal["planId"] and issued["projectName"] == name
                assert re.fullmatch("cps-[0-9a-f]{32}-[0-9a-f]{64}", issued["authorizationId"])
                assert source.read_text() == document
                return issued["authorizationId"]
            revoked = grant()
            revoke = "docker/compose/sources/uninstall/revoke"
            api(revoke, dict(authorizationId=revoked), 204)
            api(revoke, dict(authorizationId=revoked), 404)
            prior = grant()
            active = grant()
            assert len({revoked, prior, active}) == 3
            if Path("/opt/test-compose-batch").is_file():
                second = json.loads(Path("/opt/compose-second").read_bytes())["name"]
                assert second != name and re.fullmatch("rkhttp[a-f0-9]{32}", second)
                route = "docker/compose/sources/" + second + "/uninstall/"
                offer = api(route+"review", method="POST")
                other = api(route+"authorize", dict(review=offer, confirmed=True))
                assert other["projectName"] == second and other["planId"] == offer["planId"]
                assert re.fullmatch("cps-[0-9a-f]{32}-[0-9a-f]{64}", other["authorizationId"])
                active = other["authorizationId"] + "," + active
            with Path("/opt/compose-handoff").open("x") as stream:
                os.fchmod(stream.fileno(), 0o600)
                json.dump([revoked, prior, active], stream)
            print("PASS installed source uninstall grant rejected missing confirmation and online cross-use, cancelled and superseded grants")
            sys.exit(0)
        accepted = api(apply, request, 202)
        assert accepted["kind"] == "discard" and not accepted["cancellable"]
        record = wait_for(accepted["operationId"], "succeeded")
        assert api(apply, request, 202) == record
        assert not directory.exists() and not members()
        api(prefix + "review", method="POST", expected=409)
        print("PASS PAM controller approved discard, one durable non-cancellable receipt, identical replay and no source")
        sys.exit(0)
    try:
        review = api("docker/compose/drafts/review", definition)
        assert review["projectName"] == name and len(review["definitionVersion"]) == 129
        body = dict(definition=definition, definitionVersion=review["definitionVersion"])
        apply = "docker/compose/drafts/apply"
        api(apply, dict(definition=definition), 428)
        draft_key = uuid.uuid4().hex
        operation = api(apply, body, 202)["operationId"]
        wait_for(operation, "succeeded")
        member = members()
        assert len(member) == 64 and source.read_text() == document
        assert api(apply, body, 202)["operationId"] == operation
        draft_key = uuid.uuid4().hex
        stale = wait_for(api(apply, body, 202)["operationId"], "failed")
        assert stale["problemCode"] == "docker.stack_definition_changed" and members() == member
        assert api("docker/stacks/" + name + "/definition") == definition
        draft_key = uuid.uuid4().hex
        for action in ("start", "stop", "restart", "delete"):
            api(f"docker/stacks/{name}/{action}", dict(confirmed=True), (404, 405))
        prefix = "docker/compose/projects/" + name + "/"

        def inspect(action):
            review = api(prefix + action + "/review", method="POST")
            assert review["containers"] == 1 and review["projectName"] == name and review["action"] == action
            return dict(confirmed=True, expectedRevision=review["revision"], reviewId=review["reviewId"])

        def submit(action, request):
            global draft_key
            draft_key = uuid.uuid4().hex
            path = prefix + action + "/apply"
            operation = api(path, request, 202)["operationId"]
            wait_for(operation, "succeeded")
            assert api(path, request, 202)["operationId"] == operation
            draft_key = uuid.uuid4().hex
            return operation

        if retain:
            api(prefix + "discard/review", expected=409, method="POST")
        stop = inspect("stop")
        api(prefix + "stop/apply", dict(confirmed=True), 428)
        api(prefix + "stop/apply", dict(stop, confirmed=False), 400)
        api(prefix + "delete/apply", stop, 409)
        api(prefix + "stop/apply", dict(stop, reviewId="invalid"), 409)
        assert members() == member
        submit("stop", stop)
        if retain:
            api(prefix + "discard/review", expected=409, method="POST")
        assert docker("inspect", "--format", "{{.State.Status}}", member) == "exited"
        submit("start", inspect("start"))
        assert docker("inspect", "--format", "{{.State.Status}}", member) == "running"
        api(prefix + "stop/apply", stop, 409)
        before_restart = inspect("delete")
        submit("restart", inspect("restart"))
        api(prefix + "delete/apply", before_restart, 409)
        assert members() == member
        deleted = submit("delete", inspect("delete"))
        assert not members()
        if retain:
            assert source.read_text() == document
            review = api(prefix + "discard/review", method="POST")
            with control.open("x") as stream:
                os.fchmod(stream.fileno(), 0o600)
                json.dump(dict(name=name, operationId=deleted, request=dict(confirmed=True,
                          expectedRevision=review["revision"], reviewId=review["reviewId"])), stream)
            print("PASS installed running and stopped discard refused, down retained source and issued separate review")
        print("PASS authenticated draft and four project actions, expired revision after restart, review binding, replay and retired routes", flush=True)
    finally:
        if members() and resolved.is_file() and not resolved.is_symlink():
            docker("compose", "--project-name", name, "--file", str(resolved), "down")
        assert not members()
        if not retain and directory.exists() and not directory.is_symlink() and directory.resolve() == directory:
            for path in (source, resolved, directory / "compose.receipt"):
                path.unlink(missing_ok=True)
            directory.rmdir()
    sys.exit(0)

if sys.argv[3:] == ["--verify-receipt"]:
    receipt = json.loads((Path(__file__).parent / "verified.json").read_text())
    assert receipt["phase"] == "verified" and api("docker/compose/operations/" + receipt["operationId"]) == receipt
    print("PASS same verified receipt after Core restart, new login and renderer override removal", flush=True)
    sys.exit(0)
if len(sys.argv) == 5:
    reviewed_compose(*sys.argv[3:])
    sys.exit(0)
failures = []
api("gateway-proxy/squid/configuration/apply", method="POST", expected=(404, 405))
api(squid_listener + "apply", {"confirmed": False}, 400)
assert api(squid_listener + "receipt", squid_unknown) == dict(**squid_unknown, result=dict(commit="unknown", outcome="reconcile"))
print("PASS Squid retired full write, publication authentication, invalid confirmation and absent receipt")
api(subscription_backup, method="POST", expected=409)
api(subscription_restore, invalid_backup, expected=409)
print("PASS subscription backup and restore blocked before download without authority")
api(descriptor + "export-descriptor", method="POST", expected=409)
api(descriptor + "restore-descriptor", {"data": "AA==", "confirmed": False}, expected=400)
api(descriptor + "restore-descriptor", {"data": "AA==", "confirmed": True}, expected=409)
print("PASS deployment descriptor rejected anonymous access, missing confirmation and missing recovery key")
api("tailscale/status?login=true", expected=400)
print("PASS Tailscale status rejected anonymous access and query parameters")
legacy_sites = "webservers/retired-check/sites"
api(legacy_sites, expected=404)
api(legacy_sites, {"name": "retired-check"}, expected=404)
api(legacy_sites + "/absent", {"expectedUpdatedAt": "2000-01-01T00:00:00Z"}, expected=404, method="DELETE")
records = "webservers/retired-check/publication-records"
api(records + "?unsafe=1", expected=400)
api(records + "/preview", {"expectedRevision": None}, expected=428)
api(records + "/commit", {"confirmed": False}, expected=400)
missing_publication = records + "/operations/11111111-2222-4333-8444-555555555555"
api(missing_publication, expected=404)
api(missing_publication + "?unsafe=1", expected=400)
api(missing_publication + "/acknowledge", {"confirmed": True, "expectedRevision": "0" * 64}, expected=404)
print("PASS Nginx publication record and receipt guards and three retired CRUD routes")
native = "webservers/native"
api(native + "?path=nginx.conf", expected=400)
instances = api(native)
def issues(observation):
    return [item["code"] for src in observation["summary"]["sources"] for item in src["issues"]]
print("Nginx inventory", instances["summary"]["outcome"], len(instances["items"]), issues(instances))
assert instances["summary"]["outcome"] == "complete"
api(native + "/discover", method="POST", expected=405)
assert api(native)["items"] == instances["items"]
assert len(instances["items"]) == 1
instance, = instances["items"]
assert instance["processState"] == "running"
instance_id = instance["instanceRef"]
assert re.fullmatch("ni_[0-9a-f]{64}", instance_id)
assert api(native + "/" + instance_id)["items"] == [instance]
api(native + "/ni_" + "0" * 64 + "/sites", expected=404)
sites = api(native + "/" + instance_id + "/sites")
print("Nginx sites", sites["summary"]["outcome"], len(sites["items"]), issues(sites))
assert sites["summary"]["outcome"] == "complete" and sites["items"] and sites["revision"]
assert all(row["revision"] == sites["revision"] and all(field["value"] is None for field in row["roots"])
           for row in sites["items"])
assert not any(text in json.dumps(sites) for text in ["/etc/", "/var/", "proxy_pass", "ssl_certificate", ".pem"])
assert sites["createTargetRef"] is None
assert all(row["certificate"] is None for row in sites["items"])
assert all(action["action"] == "read" or action["availability"] != "allowed"
           for row in sites["items"] for action in row["actions"])
print("PASS native Nginx service, scope, graph, redaction and read-only actions")
ufw = subprocess.check_output(["ufw", "status"], env=dict(os.environ, LC_ALL="C"), text=True, timeout=15).strip()
api("firewall/status", expected=404)
for path, method in (("enabled", "PUT"), ("defaults", "PUT"), ("rules", "POST")):
    api("firewall/" + path, expected=(404, 405), method=method)
print("PASS retired firewall routes")
for old in ("deploy", "preview"):
    api("docker/stacks/" + old, expected=(404, 405), method="POST")
print("PASS retired compose draft routes")

for route in ("auth/me", "guardian/status", "event-alerts/alerts", "docker/inventory", "firewall/rules", "firewall/policy", "gateway-proxy/squid/native/status",
              "gateway-proxy/squid/native/configuration", "tunnels/instances", "tailscale/status",
              "file-services/smb/status", "file-services/smb/shares", "webservers/current-nginx",
              "databases/postgresql/instances", "databases/mysql/instances"):
    result = api(route)
    if result is None:
        failures.append(route)
        continue
    if route == "firewall/rules":
        rules = result["rules"]
        codes = [issue["code"] for source in rules["summary"]["sources"] for issue in source["issues"]]
        print("Firewall rules", rules["summary"]["outcome"], codes)
        if ufw == "Status: inactive" and (rules["summary"]["outcome"] != "unavailable" or
                "inactive" not in codes or result["ruleSetRevision"] is not None or rules["items"]):
            failures.append(route)
    if route == "firewall/policy":
        profiles = result["profiles"]
        print("Firewall policy", len(profiles), "profiles", "can review", result["canReview"])
        if ufw == "Status: inactive" and (len(profiles) != 1 or profiles[0]["profile"] != "ufw" or
                profiles[0]["enabled"] is not False or result["canReview"] or result["revision"] is not None):
            failures.append(route)
    if isinstance(result, list):
        print(route, 200, len(result), "items", flush=True)
        continue
    fields = {k: (len(v) if isinstance(v, list) else v) for k, v in result.items()
              if isinstance(v, (list, bool)) or k in ("outcome", "kind") and isinstance(v, str)}
    for name in ("summary", "service", "directives", "resources", "projects"):
        value = result.get(name)
        if isinstance(value, dict):
            if "summary" in value:
                value = value["summary"]
            fields[name] = value.get("outcome", list(value)[:8])
    print(route, 200, fields, flush=True)
    if route == "firewall/rules":
        for prefix in ("firewall/operations/", "firewall/policy/operations/"):
            api(prefix + str(uuid.uuid4()), expected=404, expected_problem="firewall.receipt_unknown")
        print("PASS firewall missing receipts distinguished from unavailable executor", flush=True)
    if route == "docker/inventory":
        observed = Counter(row["value"]["kind"].lower() for row in result["resources"]["items"])
        expected = Counter()
        for kind, args in {"container": ["ps", "-aq"], "image": ["image", "ls", "-q"],
                           "network": ["network", "ls", "-q"], "volume": ["volume", "ls", "-q"]}.items():
            expected[kind] = len(set(subprocess.check_output(["docker", *args], text=True, timeout=15).splitlines()))
        catalog = api("docker/inventory/catalog")
        for collection in ("containers", "images", "networks", "volumes"):
            api("docker/" + collection, expected=404)
            assert isinstance(catalog[collection], list)
        ids = [network["id"] for network in catalog["networks"]]
        full = subprocess.check_output(["docker", "network", "ls", "--no-trunc", "-q"], text=True, timeout=15)
        assert sorted(ids) == sorted(full.splitlines()) and all(re.fullmatch("[a-f0-9]{64}", key) for key in ids)
        api("docker/networks/invalid?confirmed=true", expected=405, method="DELETE")
        api("docker/networks", dict(name="--invalid", driver="bridge"), expected=404)
        api("docker/network-creations/review", dict(name="bridge", driver="bridge"), expected=400)
        api("docker/network-removals/review", dict(networkId="short", name="test", driver="bridge", scope="local"), expected=400)
        invalid = dict(name="--invalid", image="--invalid", arguments=[])
        api("docker/containers", invalid, expected=404)
        api("docker/container-creations/review", invalid, expected=400)
        samples = subprocess.check_output(["docker", "image", "ls", "--no-trunc", "-q"], text=True, timeout=15).splitlines()
        if samples:
            draft = dict(name="review-only-" + os.urandom(8).hex(), image=samples[0], network="none", arguments=["/unused"])
            slot = api("docker/container-creations/review", draft)
            assert slot.pop("imageId") == samples[0] and slot.pop("networkId") in ids and "change" not in slot
            api("docker/container-creations/apply", dict(review=dict(slot, change=draft), confirmed=False), expected=400)
            api("docker/container-creations/operations/" + slot["operationId"], expected=404)
            print("PASS container creation preview, withheld confirmation and no reservation", flush=True)
        api("docker/engine/stop", dict(confirmed=False, stopActivationSocket=True), expected=404)
        api("docker/engine-changes/review", dict(action="stop", stopActivationSocket=False), expected=400)
        stop = api("docker/engine-changes/review", dict(action="stop", stopActivationSocket=True))
        api("docker/engine-changes/apply", dict(review=stop, confirmed=False), expected=400)
        api("docker/engine-changes/operations/"+stop["operationId"], expected=404)
        api("docker/installation/plan", dict(confirmed=False), expected=404)
        api("docker/installation/execute", dict(confirmed=False), expected=404)
        print("PASS engine scope, unconfirmed stop denial and retired installation routes", flush=True)
        api("docker/images/build", dict(contextDirectory="", imageReference="--invalid"), expected=404)
        api("docker/images/import", dict(imageReference="--invalid", contentBase64="AA=="), expected=404)
        api("docker/image-imports/review", dict(imageId="sha256:"+"1"*64, contentBase64="AA=="), expected=400)
        api("docker/image-imports/operations/"+str(uuid.uuid4()), expected=404)
        api("docker/images/invalid/export", expected=404)
        api("docker/image-exports/invalid", expected=400)
        print("PASS retired image build/import/export, invalid archive and short ID refusal", flush=True)
        api("docker/images/pull", dict(imageReference="--invalid"), expected=404)
        api("docker/image-pulls/review", dict(imageReference="--invalid"), expected=400)
        api("docker/image-imports/review", dict(imageReference="--invalid"), expected=400)
        api("docker/images/--invalid", expected=404, method="DELETE")
        api("docker/image-removals/review", dict(imageId="short", reference="test:tag"), expected=400)
        api("docker/volumes", dict(name="--invalid", driver="local"), expected=404)
        api("docker/volumes/--invalid?confirmed=true", expected=405, method="DELETE")
        api("docker/volume-changes/review", dict(name="--invalid", driver="local", action="create"), expected=400)
        print("PASS Docker network full IDs, retired network and volume routes and invalid target rejection", flush=True)
        print("Docker counts", dict(observed), "CLI", dict(expected), flush=True)
        if observed != expected:
            failures.append(route)
    if route == "tailscale/status":
        status = json.loads(subprocess.check_output(["tailscale", "status", "--json"], timeout=10))
        print("Tailscale native peers", len(status.get("Peer") or {}), flush=True)
        nodes = result["items"]
        peers = status.get("Peer") or {}
        state = "expired" if status["Self"].get("Expired") else (
            "connected" if status["BackendState"] == "Running" and status["Self"]["Online"] else "offline")
        if (result["summary"]["outcome"] != "complete" or len(nodes) != 1 or
                nodes[0]["service"] != "running" or nodes[0]["state"] != state or
                nodes[0]["identitiesRestricted"] or nodes[0]["self"]["id"] != status["Self"]["ID"] or
                not re.fullmatch(r"[0-9A-F]{64}", nodes[0]["scopeRef"] or "") or nodes[0]["peers"] is None or
                {p["id"] for p in nodes[0]["peers"]} != {p["ID"] for p in peers.values()} or
                "backendState" in result or "peers" in result):
            failures.append(route)
        control = api("tailscale/control")
        assert set(control) == {"scopeRef", "revision", "platform", "state", "preferences", "actions"}
        assert control["state"] == state and all(control[k] is None for k in ("scopeRef", "revision", "preferences", "platform"))
        assert len(control["actions"]) == 5
        assert {a["action"] for a in control["actions"]} == {"login", "connect", "disconnect", "preferences", "logout"}
        print("Tailscale decisions", sorted({a["reasonCode"] for a in control["actions"]}), flush=True)
        assert all(a["availability"] == "denied" and a["reasonCode"] == "recovery_unverified" for a in control["actions"])
        api("tailscale/control?login=true", expected=400)
        # Only malformed requests and non-mutating previews. No live network change or browser handoff.
        op = "00000000-0000-0000-0000-000000000001"
        for base, action in (("tailscale/operations", "disconnect"), ("tailscale/login/operations", "login")):
            api(base, {"operationId": op}, expected=400)
            api(base, dict(operationId=op, scopeRef=nodes[0]["scopeRef"], expectedRevision="0"*64, action=action),
                expected=409, expected_problem="tailscale.revision_conflict")
            api(base + "/" + op + "/execute", {"confirmed": True}, expected=400)
            api(base + "/" + op + "/recovery/close", dict(operationId=op, expectedRevision="0"*64, confirmed=True), expected=400)
        print("PASS Tailscale no-console denials, scoped previews and obsolete requests rejected")
    if route.startswith("databases/"):
        for row in result["items"]:
            item = row.get("value", row)
            print("DB", [item.get(k) for k in ("engine", "source", "serviceState", "connectionState", "credentialState")])
    if route == "guardian/status" and not result["isRunning"]:
        failures.append(route)
    if route == "event-alerts/alerts":
        import sqlite3
        for component, database, query in (
                ("server", "event-alerts.db", "SELECT count(*) FROM event_source_checkpoints WHERE source_name='guardian-heartbeat' AND sequence%2=0"),
                ("guardian", "workload-events.db", "SELECT count(*) FROM source WHERE acknowledged<=delivered AND delivered<=latest")):
            db = sqlite3.connect(f"file:/var/lib/relaxkonos/{component}/{database}?mode=ro", uri=True)
            try:
                assert db.execute(query).fetchone()[0] == 1
            finally:
                db.close()
        print("PASS system Guardian journal and Core heartbeat checkpoint", flush=True)
if not sys.argv[3:]:
    api("auth/logout", dict(refreshToken=acceptance_session["refreshToken"]), expected=204)
    api("event-alerts/alerts", expected=401)
    print("PASS system acceptance logout revoked observation", flush=True)
if failures:
    sys.exit("Failed: " + ", ".join(failures))
