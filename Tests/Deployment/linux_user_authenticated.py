"""Exercise a disposable User Mode installation through its real HTTP pipeline.
Called by linux_user_stateless_acceptance.sh. The test account password arrives
only on stdin. Verify the Unix peer before sending authentication material.
"""
import base64
import hashlib
import http.client
import json
import os
from pathlib import Path
import pwd
import re
import signal
import socket
import struct
import subprocess
import sys
import time
import urllib.parse
import uuid

state, data, work = map(Path, sys.argv[1:4])
server = int((state / "run/server.pid").read_text())
assert Path(f"/proc/{server}/exe").samefile(data / "server/current/server/RelaxKonOS.Server")
token = None


def request(path, method="GET", body=None, expected=200, headers=None, raw=False):
    with socket.socket(socket.AF_UNIX) as conn:
        conn.settimeout(30)
        conn.connect(str(state / "run/server.sock"))
        assert struct.unpack("3i", conn.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))[:2] == (server, os.getuid())
        client = http.client.HTTPConnection("localhost")
        client.sock = conn
        options = dict(headers or {})
        if token:
            options["Authorization"] = "Bearer " + token
        if body is not None:
            options.setdefault("Content-Type", "application/json")
        client.request(method, path, body, options)
        response = client.getresponse()
        content = response.read(4194304)
        if response.status not in (expected if isinstance(expected, tuple) else (expected,)):
            raise RuntimeError(f"{method} {path.split('?')[0]} HTTP {response.status}, expected {expected}")
        if path.startswith(("/api/v1.0/databases/", "/api/v1.0/git/worktrees/", "/api/v1.0/git/favorites", "/api/v1.0/git/credential-accounts", "/api/v1.0/git/engine/status")) and 200 <= response.status < 300:
            assert "no-store" in response.getheader("Cache-Control", "").lower().split(",")
        if (path.startswith("/api/v1.0/event-alerts/") or "/uninstall/" in path or "/browser/history/removal/" in path or
                "/git/builds/" in path and "/removal/" in path) and 200 <= response.status < 300:
            assert "no-store" in response.getheader("Cache-Control", "").lower().split(",")
            assert response.getheader("Referrer-Policy", "").lower() == "no-referrer"
        if raw or not content or response.status >= 400:
            return content
        return json.loads(content)


def api(route, method="GET", body=None, expected=200, headers=None, raw=False):
    return request("/api/v1.0/" + route, method, None if body is None else json.dumps(body), expected, headers, raw)


def remove_reviewed_history(count):
    path = "browser/history"
    api(path, "DELETE", expected=405)
    review = api(path + "/removal/review", "POST")
    assert review["count"] == count and review["dataId"] == "browser.history"
    assert set(review) == {"planId", "dataId", "count", "expiresAt", "proof"}
    apply = path + "/removal/apply"
    request = dict(review=review, confirmedDataId="browser.history")
    api(apply, "POST", dict(request, confirmedDataId="browser.bookmarks"), 409)
    receipt = dict(planId=review["planId"], dataId="browser.history", removed=count)
    assert api(apply, "POST", request) == receipt
    api(apply, "POST", request, 409)
    assert not api(path) and api(path + "/removal/receipts/" + review["planId"]) == receipt
    print("PASS reviewed history removal, retired bulk DELETE, wrong target, replay and receipt", count, flush=True)


def remove_reviewed_bookmarks(count):
    path = "browser/bookmarks"
    review = api(path + "/removal/review", "POST")
    assert review["count"] == count and review["dataId"] == "browser.bookmarks"
    assert set(review) == {"planId", "dataId", "count", "expiresAt", "proof"}
    apply = path + "/removal/apply"
    request = dict(review=review, confirmedDataId="browser.bookmarks")
    api(apply, "POST", dict(request, confirmedDataId="proxy.subscriptions"), 409)
    assert api(apply, "POST", request) == dict(planId=review["planId"], dataId="browser.bookmarks", removed=count)
    api(apply, "POST", request, 409)
    assert not api(path)
    print("PASS reviewed bookmark removal, unrelated confirmation refused and replay blocked", count, flush=True)


class Terminal:
    """SignalR JSON over long polling. All requests use the verified local socket."""
    def __init__(self, root="/hubs/terminals"):
        negotiation = request(root + "/negotiate?negotiateVersion=1", "POST")
        self.path = root + "?" + urllib.parse.urlencode({"id": negotiation["connectionToken"]})
        self.output = bytearray()

    def __enter__(self):
        assert request(self.path, raw=True) == b""
        self.send(dict(protocol="json", version=1))
        assert self.receive() == [{}]
        return self

    def __exit__(self, *args):
        request(self.path, "DELETE", expected=(200, 202), raw=True)

    def send(self, value):
        payload = json.dumps(value).encode() + b"\x1e"
        request(self.path, "POST", payload, headers={"Content-Type": "text/plain;charset=UTF-8"}, raw=True)

    def receive(self):
        raw = request(self.path, raw=True)
        messages = [json.loads(part) for part in raw.split(b"\x1e") if part]
        for item in messages:
            if item.get("type") == 1 and item["target"] == "OnOutput":
                self.output.extend(base64.b64decode(item["arguments"][0], validate=True))
        return messages

    def invoke(self, name, *args):
        tag = uuid.uuid4().hex
        self.send(dict(type=1, invocationId=tag, target=name, arguments=args))
        end = time.monotonic() + 30
        while time.monotonic() < end:
            for item in self.receive():
                if item.get("type") == 3 and item["invocationId"] == tag:
                    if "error" in item:
                        reason = re.sub(r"[^a-zA-Z0-9._: -]", " ", item["error"])
                        reason = re.sub(r"[a-zA-Z0-9_-]{24,}", "[filtered]", reason)
                        raise RuntimeError(f"Terminal {name} invocation failed: {reason[:220]}")
                    return item.get("result")
        raise TimeoutError(name)

    def verify_output(self, marker):
        end = time.monotonic() + 30
        while marker not in self.output and time.monotonic() < end:
            self.receive()
        assert marker in self.output


def check_terminal(folder):
    # Print split strings so that terminal input echo cannot satisfy the check.
    suffix = uuid.uuid4().hex
    marker = ("rk_recovery_" + suffix).encode()
    with Terminal() as first:
        started = first.invoke("Start", dict(columns=80, rows=24, widthPixels=0, heightPixels=0,
                                             shell=None, workingDirectory=str(folder)), None)
        sid = started["sessionId"]
        assert sid and started["created"]
        first.invoke("Input", base64.b64encode(f"printf '%s%s\\n' rk_recovery_ {suffix}\n".encode()).decode())
        first.verify_output(marker)
    with Terminal() as resumed:
        assert any(s["sessionId"] == sid and not s["hasExited"] for s in resumed.invoke("ListSessions"))
        attached = resumed.invoke("AttachExisting", sid)
        assert attached["sessionId"] == sid and not attached["created"]
        resumed.verify_output(marker)
        resumed.invoke("Resize", 90, 30, 0, 0)
        resumed.invoke("Input", base64.b64encode(f"printf '%s%s\\n' rk_resumed_ {suffix}\n".encode()).decode())
        resumed.verify_output(("rk_resumed_" + suffix).encode())
        resumed.invoke("CloseSession", sid)
        assert all(s["sessionId"] != sid for s in resumed.invoke("ListSessions"))
    print("PASS Terminal PTY disconnect, reattach, output replay, resize, input and close", flush=True)


user = pwd.getpwuid(os.getuid()).pw_name
restoring = sys.argv[4] == "restore"
if sys.argv[4] == "desktop-fresh":
    os.lseek(8, 0, os.SEEK_SET)
    token = os.read(8, 65536).decode()
    os.ftruncate(8, 0)
    os.close(8)
    assert token
    api("auth/me", expected=401)
    token = None
if restoring:
    os.lseek(8, 0, os.SEEK_SET)
    token, old_workspace, initial_language, old_tree = json.loads(os.read(8, 65536))
    os.ftruncate(8, 0)
    os.close(8)
    assert token
    api("auth/me", expected=401)
    token = None


def authenticate(name):
    print("Ready for private PAM input", flush=True)
    return api("auth/login", "POST", dict(identifier=user, password=sys.stdin.readline().rstrip("\r\n"),
                                           clientPlatform="linux", deviceName=name, clientVersion="1.0"))


login = authenticate("Acceptance")
device = login["device"]["id"]
session = login["session"]["id"]
token = login["tokens"]["accessToken"]
workspace = login["workspace"]["id"]
subject = login["user"]["id"]
if sys.argv[4] in ("git-history-remove", "git-history-receipt"):
    route = "git/builds"
    checkpoint = work / "git-history-receipt"
    if sys.argv[4] == "git-history-remove":
        item, = api(route)
        assert item["state"] == "cancelled" and item["logs"] == ["fixture-output"]
        path = route + "/" + item["id"] + "/removal/"
        review = api(path + "review", "POST")
        assert review["dataId"] == "git.history" and review["operationId"] == item["id"]
        approval = dict(review=review, confirmedDataId="git.history", confirmedOperationId=item["id"])
        api(path + "apply", "POST", dict(approval, confirmedDataId="git.credentials"), 409)
        assert api(route) == [item]
        receipt = {field: review[field] for field in ("operationId", "dataId", "planId")}
        assert api(path + "apply", "POST", approval) == receipt
        assert api(path + "apply", "POST", approval) == receipt and api(route) == []
        with checkpoint.open("x") as stream:
            json.dump(receipt, stream)
        print("PASS LinuxUser rejected credential category, removed only seeded build history and replayed its receipt")
        sys.exit(0)
    receipt = json.loads(checkpoint.read_bytes())
    assert api(route + "/history/removal/receipts/" + receipt["planId"]) == receipt
    assert api(route) == []
    api(route + "/" + receipt["operationId"], expected=404)
    body = dict(repositoryUrl="https://github.com/example/project.git", reference="refs/heads/main",
                commitSha="a"*40, contextDirectory=".", dockerfile="Dockerfile")
    conflict = api(route, "POST", body, 409, {"Idempotency-Key": "removed-build-test"})
    assert json.loads(conflict)["problemCode"] == "git-build.idempotency-conflict" and api(route) == []
    print("PASS LinuxUser history receipt reopened and original key rejected after retained reinstall")
    sys.exit(0)


if sys.argv[4] in ("git-remove", "git-receipts", "git-authorize"):
    import secrets
    route = "git/builds/credentials"
    receipts = route + "/removal/receipts/"
    ledger = state / "server/git-builds/builds.json"
    checkpoint = work / "git-removals"
    if sys.argv[4] == "git-receipts":
        assert api(route) == []
        for item in json.loads(checkpoint.read_bytes()):
            assert api(receipts + item["planId"]) == item
        assert json.loads(ledger.read_bytes())["credentials"] == []
        print("PASS LinuxUser Git build credential receipts reopened after retained reinstall", flush=True)
        sys.exit(0)

    def create(name):
        return api(route, "POST", dict(name=name, token=secrets.token_urlsafe(40)))

    def removal(credential):
        path = route + "/" + credential["id"] + "/removal/"
        review = api(path + "review", "POST")
        assert set(review) == {"planId", "dataId", "credentialId", "expiresAt", "proof"}
        assert review["credentialId"] == credential["id"] and review["dataId"] == "git.credentials"
        assert credential["name"] not in json.dumps(review)
        return path + "apply", dict(review=review, confirmedDataId="git.credentials", confirmedCredentialId=credential["id"])

    def apply(path, body):
        receipt = {key: body["review"][key] for key in ("planId", "dataId", "credentialId")}
        assert api(path, "POST", body) == receipt
        assert api(path, "POST", body) == receipt
        assert api(receipts + receipt["planId"]) == receipt
        return receipt

    assert api(route) == []
    if sys.argv[4] == "git-authorize":
        base = "git/builds/uninstall/"
        history, = api("git/builds")
        target = dict(dataId="git.history", recordId=history["id"])
        old = api(base + "review", "POST", target)
        secret = create("fixture-uninstall")
        api(base + "authorize", "POST", dict(review=old, confirmedTarget=target), 409)
        codes = []
        for current, field in [(target, "operationId"),
                               (dict(dataId="git.credentials", recordId=secret["id"]), "credentialId")]:
            review = api(base + "review", "POST", current)
            assert review["target"] == current
            body = dict(review=review, confirmedTarget=current)
            api(base + "authorize", "POST", dict(body, review=dict(review, proof="invalid")), 409)
            granted = api(base + "authorize", "POST", body)
            assert granted["planId"] == review["planId"] and granted["target"] == current
            codes.append(granted["authorizationId"])
            receipt = {"dataId": current["dataId"], "planId": review["planId"], field: current["recordId"]}
            if field == "operationId":
                with (work / "git-history-receipt").open("x") as stream:
                    json.dump(receipt, stream)
            else:
                checkpoint.write_text(json.dumps(json.loads(checkpoint.read_bytes()) + [receipt]))
        with (work / "git-codes").open("x") as stream:
            os.fchmod(stream.fileno(), 0o600)
            stream.write(",".join(codes))
        print("PASS LinuxUser Git stale ledger and tampering refused, history then credential authorized")
        sys.exit(0)

    first = create("fixture-selected")
    path, stale = removal(first)
    second = create("fixture-preserved")
    snapshot = ledger.read_bytes()
    api(path, "POST", stale, 409)
    api(receipts + stale["review"]["planId"], expected=404)
    path, body = removal(first)
    api(path, "POST", dict(body, confirmedCredentialId=second["id"]), 409)
    api(path, "POST", dict(body, confirmedDataId="git.history"), 409)
    api(path, "POST", dict(body, review=dict(body["review"], proof="invalid")), 409)
    api(path + "?extra=1", "POST", body, 400)
    assert snapshot == ledger.read_bytes()
    print("PASS LinuxUser Git stale review, wrong ID or target, tampering and extra query rejected without ledger change", flush=True)
    saved = [apply(path, body)]
    assert api(route) == [second]
    replacement = create(first["name"])
    assert replacement["id"] != first["id"] and apply(path, body) == saved[0]
    assert api(route) == [second, replacement]
    saved += [apply(*removal(credential)) for credential in (replacement, second)]
    assert api(route) == [] and len(json.loads(ledger.read_bytes())["credentialRemovals"]) == 3
    checkpoint.write_text(json.dumps(saved))
    print("PASS LinuxUser three reviewed Git credential removals, preserved sibling and same-name replacement on replay", flush=True)
    sys.exit(0)

if sys.argv[4] in ("git-create", "git-reset", "git-reopen"):
    import secrets
    route = "git/builds/credentials"
    ledger = state / "server/alternate/git/builds.json"
    if sys.argv[4] == "git-create":
        assert api(route) == [] and not ledger.exists()
        value = secrets.token_urlsafe(40)
        credential = api(route, "POST", dict(name="fixture", token=value))
        assert set(credential) == {"id", "name"} and api(route) == [credential]
        raw = ledger.read_bytes()
        assert value.encode() not in raw
        (work / "credential-id").write_text(credential["id"])
    expected = (work / "credential-id").read_text()
    stored, = json.loads(ledger.read_bytes())["credentials"]
    assert stored["id"] == expected and stored["owner"] == subject and stored["protectedToken"]
    assert api(route) == ([] if sys.argv[4] == "git-reset" else [{"id": expected, "name": "fixture"}])
    print("PASS LinuxUser authenticated Git build credential", sys.argv[4], flush=True)
    sys.exit(0)
desktop = sys.argv[4] in ("desktop-first", "desktop-fresh")
for route, method, payload in (
    ("proxy/profiles/" + str(uuid.uuid4()) + "/removal/review", "POST", None),
    ("proxy/profiles/" + str(uuid.uuid4()) + "/removal/apply", "POST", {}),
    ("proxy/profiles/removal/receipts/uplan-" + uuid.uuid4().hex, "GET", None),
    ("tunnels/uninstall/review", "POST", {}),
    ("tunnels/uninstall/authorize", "POST", {}),
    ("tunnels/uninstall/revoke", "POST", {"authorizationId": "tpf-" + uuid.uuid4().hex + "-" + "0"*64}),
    ("proxy/profiles/" + str(uuid.uuid4()) + "/uninstall/review", "POST", None),
    ("proxy/profiles/" + str(uuid.uuid4()) + "/uninstall/authorize", "POST", {}),
    ("proxy/subscriptions/" + str(uuid.uuid4()) + "/uninstall/review", "POST", None),
    ("proxy/subscriptions/" + str(uuid.uuid4()) + "/uninstall/authorize", "POST", {}),
    ("proxy/uninstall/revoke", "POST", {"authorizationId": "prf-" + uuid.uuid4().hex + "-" + "0"*64}),
):
    refusal = json.loads(api(route, method, payload, 403))
    assert refusal["type"] == "https://relaxkonos.app/problems/privileged-feature-unavailable"
print("PASS LinuxUser refused profile review, apply, receipts, five proxy and three tunnel uninstall routes at host mode boundary", flush=True)

if sys.argv[4] in ("bookmark-logout", "bookmark-retain", "bookmark-purge"):
    phase = sys.argv[4]
    path = "browser/bookmarks"
    engine = str(work / "bundle/deployment/user/relaxkon")
    saved = work / "bookmark-plan"
    visits = "browser/history"
    history_plan = work / "history-plan"
    if phase == "bookmark-purge":
        prior = history_plan.read_text()
        assert api(visits + "/removal/receipts/" + prior) == dict(planId=prior, dataId="browser.history", removed=2)
        assert not api(visits)
        print("PASS reinstalled LinuxUser read the account history receipt and empty history", flush=True)
    if phase == "bookmark-retain":
        assert sorted(item["title"] for item in api(visits)) == ["First", "Second"]
    else:
        assert not api(visits)
        first = dict(title="First", url="https://first.example/")
        api(visits, "POST", first, 201)
        if phase == "bookmark-logout":
            stale = api(visits + "/removal/review", "POST")
            api(visits, "POST", first, 201)
            api(visits + "/removal/apply", "POST", dict(review=stale, confirmedDataId="browser.history"), 409)
            assert api(visits)[0]["visitCount"] == 2
            print("PASS LinuxUser same URL visit invalidated history review at unchanged count", flush=True)
            remove_reviewed_history(1)
            api(visits, "POST", first, 201)
            denied = subprocess.run([engine, "uninstall", "--delete-data", "--confirm-delete-data"],
                                    capture_output=True, text=True, timeout=60)
            assert denied.returncode == 66 and "purge-blocked retained=browser.history. Data was preserved." in denied.stderr
            assert api(visits)[0]["visitCount"] == 1
            print("PASS LinuxUser history alone blocked purge before Core stopped", flush=True)
        api(visits, "POST", dict(title="Second", url="https://second.example/"), 201)
    history_endpoint = visits + "/uninstall/"
    online = api(visits + "/removal/review", "POST")
    api(history_endpoint + "authorize", "POST", dict(review=online, confirmedDataId="browser.history"), 409)
    revoke = dict(review=api(history_endpoint + "review", "POST"), confirmedDataId="browser.history")
    api(visits + "/removal/apply", "POST", revoke, 409)
    revoked = api(history_endpoint + "authorize", "POST", revoke)
    code = dict(authorizationId=revoked["authorizationId"])
    api(path + "/uninstall/revoke", "POST", code, 400)
    api(history_endpoint + "revoke", "POST", code, 204)
    api(history_endpoint + "authorize", "POST", revoke, 409)
    chosen = api(history_endpoint + "review", "POST")
    assert chosen["count"] == 2 and chosen["dataId"] == "browser.history"
    confirmed = dict(review=chosen, confirmedDataId="browser.history")
    approved = api(history_endpoint + "authorize", "POST", confirmed)
    assert approved["planId"] == chosen["planId"] and approved["count"] == 2
    assert approved["authorizationId"].startswith("hst-")
    print("PASS LinuxUser history purpose separation, wrong revoke route, revocation and replay refusal", flush=True)
    if phase == "bookmark-purge":
        plan = saved.read_text()
        assert api(path + "/removal/receipts/" + plan) == dict(planId=plan, dataId="browser.bookmarks", removed=1)
        print("PASS reinstalled LinuxUser read the account bookmark receipt", flush=True)
    if phase == "bookmark-retain":
        assert [item["title"] for item in api(path)] == ["Test"]
    else:
        assert api(path) == []
        api(path, "POST", dict(title="Test", url="https://one.example/"), 201)
    cancelled = api(path + "/uninstall/review", "POST")
    draft = dict(review=cancelled, confirmedDataId="browser.bookmarks")
    grant = api(path + "/uninstall/authorize", "POST", draft)
    body = dict(authorizationId=grant["authorizationId"])
    api(path + "/uninstall/revoke?extra=1", "POST", body, 400)
    api(path + "/uninstall/revoke", "POST", body, 204)
    api(path + "/uninstall/revoke", "POST", body, 404)
    api(path + "/uninstall/authorize", "POST", draft, 409)
    print("PASS LinuxUser bookmark POST revoke, query rejected and approval replay refused", flush=True)
    review = api(path + "/uninstall/review", "POST")
    assert review["count"] == 1 and review["planId"] != cancelled["planId"]
    confirmation = dict(review=review, confirmedDataId="browser.bookmarks")
    approval = api(path + "/uninstall/authorize", "POST", confirmation)
    assert approval["planId"] == review["planId"]
    flags = ["--retain-data"]
    if phase == "bookmark-logout":
        api("auth/logout", "POST", dict(refreshToken=login["tokens"]["refreshToken"]), 204)
    elif phase == "bookmark-retain":
        saved.write_text(review["planId"])
        history_plan.write_text(chosen["planId"])
    else:
        flags = ["--delete-data", "--confirm-delete-data"]
    result = subprocess.run([engine, "uninstall", "--history-authorization", approved["authorizationId"],
                             "--bookmark-authorization", approval["authorizationId"], *flags],
                            capture_output=True, text=True, timeout=80)
    assert all(item["authorizationId"] not in result.stdout + result.stderr for item in (approval, approved))
    rows = [json.loads(line.removeprefix("uninstall-execution ")) for line in result.stdout.splitlines()
            if line.startswith("uninstall-execution ")]
    assert len(rows) == 1, (phase, result.returncode, len(rows))
    receipt = rows[0]
    if phase == "bookmark-logout":
        assert result.returncode == 66 and not receipt["succeeded"]
        assert [row["stage"] for row in receipt["failed"]] == ["ReverifyPlanRevision"]
        assert [row["stage"] for row in receipt["notExecuted"]] == [
            "VerifyRetainedIndependence", "ProcessExplicitBusinessData", "ProcessExplicitBusinessData", "RemovePrograms"]
        assert [row["targetId"] for row in receipt["notExecuted"][1:3]] == ["browser.bookmarks", "browser.history"]
        assert (data / "server").exists() and not (state / "run/server.pid").exists()
        print("PASS LinuxUser logout blocked the stopped plan before destruction", flush=True)
    else:
        assert result.returncode == 0 and receipt["succeeded"]
        assert [row["stage"] for row in receipt["completed"]] == [
            "FreezeConflictingWrites", "ReverifyPlanRevision", "VerifyRetainedIndependence",
            "ProcessExplicitBusinessData", "ProcessExplicitBusinessData", "RemovePrograms"] + (["CleanPlatformData"] if phase == "bookmark-purge" else [])
        assert [row["targetId"] for row in receipt["completed"][3:5]] == ["browser.bookmarks", "browser.history"]
        print("PASS LinuxUser stage six committed bookmarks then history", flush=True)
        print("PASS LinuxUser", phase, receipt["planId"], len(receipt["completed"]), "steps", flush=True)
    sys.exit(0)

if desktop:
    refresh = login["tokens"]["refreshToken"]
del login
assert token and api("auth/me")
print("PASS authenticated User Mode session", flush=True)

def check_database_session(status):
    for engine in ("postgresql", "mysql"):
        route = "databases/" + engine
        rows = api(route + "/instances", expected=status)
        if status == 200:
            print("SQL inventory", engine, len(rows["items"]), [row["serviceState"] for row in rows["items"]], flush=True)
            if engine == "mysql" and not Path("/usr/bin/systemctl").exists():
                assert rows["summary"]["outcome"] == "partial"
                assert any(issue["code"] == "database.unitDiscoveryUnavailable"
                           for source in rows["summary"]["sources"] for issue in source["issues"])
                if not any(Path(path).exists() for path in ("/etc/mysql", "/etc/systemd/system/mysql.service",
                        "/lib/systemd/system/mysql.service", "/usr/lib/systemd/system/mysql.service")):
                    assert all(row["displayName"] != "MySQL (mysql.service)" for row in rows["items"])
            for row in rows["items"]:
                assert row["credentialRef"] is None and row["maintenanceEvidence"] == "none"
                assert all(row[action]["availability"] == "denied" for action in ("maintenance", "testConnection", "observeObjects"))
        api(route + "/credentials", "POST", dict(reference=str(uuid.uuid4()), instanceId=str(uuid.uuid4()),
            password=str(uuid.uuid4()) + "Aa!"), 401 if status == 401 else 403)
    if status == 401:
        for suffix in ("mysql", "postgresql", "postgresql/maintenance-plan", "postgresql/migration-plan"):
            api("databases/" + suffix, expected=401)


check_database_session(200)
print("PASS LinuxUser PostgreSQL and MySQL discovery no-store, unverified actions denied, unprivileged credential staging refused", flush=True)

# Linux User Mode has no system Helper. Require the host-mode refusal, not just
# an empty inventory, a missing grant, or an unknown operation.
native = "webservers/native"
sites = native + "/ni_" + "0" * 64 + "/sites"
intent = dict(kind="update", expectedRevision="0" * 64, siteRef="ns_" + "0" * 64,
              changes=[dict(kind="certificate", fieldRef="nf_" + "0" * 64, certificateSlot="alternate")])
operation = str(uuid.uuid4())
for path, body in (
    (native, None), (sites, None), (sites + "/preview", intent),
    (sites, dict(operationId=operation, reviewId="nr_" + "0" * 80, intent=intent)),
    (native + "/operations/" + operation, None), ("webservers/fixture/publication-records", None),
    ("webservers/fixture/publication-records/operations/" + operation, None),
    ("webservers/fixture/publication-records/operations/" + operation + "/acknowledge",
     dict(confirmed=True, expectedRevision="0" * 64)),
):
    refusal = json.loads(api(path, "GET" if body is None else "POST", body, expected=403))
    assert refusal["type"] == "https://relaxkonos.app/problems/privileged-feature-unavailable"
# The User Mode guard precedes method matching. Only the enabled module route
# checks can prove removal of the discovery handler.
refusal = json.loads(api(native + "/discover", "POST", {}, expected=403))
assert refusal["type"] == "https://relaxkonos.app/problems/privileged-feature-unavailable"
print("PASS LinuxUser host guard refused discovery POST and eight Nginx observation, certificate and receipt requests", flush=True)

draft = str(uuid.uuid4())
for route, method, payload in (
    ("tunnels/removals/review", "POST", dict(recordId=draft, profileId=draft, revision=1, dataId="tunnels.profiles")),
    ("tunnels/removals/apply", "POST", {}),
    ("tunnels/removals/" + draft, "GET", None),
):
    refusal = json.loads(api(route, method, payload, 403))
    assert refusal["type"] == "https://relaxkonos.app/problems/privileged-feature-unavailable"
for route in ("tunnels/" + draft, "tunnels/profiles/" + draft):
    # UserModeRequestGuardMiddleware rejects the whole prefix before method matching.
    refusal = json.loads(api(route, "DELETE", expected=403))
    assert refusal["type"] == "https://relaxkonos.app/problems/privileged-feature-unavailable"
print("PASS LinuxUser host guard returned privileged-feature-unavailable for tunnel review, apply, receipt and both legacy DELETE requests", flush=True)
if sys.argv[4] == "profile":
    sys.exit(0)

if sys.argv[4] == "send":
    # Private stdin supplies a one-time transfer key and destination IDs, never a host key.
    print("Ready for private transfer destination", flush=True)
    destination = json.loads(sys.stdin.readline())
    transit = base64.b64decode(destination["key"], validate=True)
    source = (work / "recovery.key").read_bytes()
    assert len(transit) == len(source) == 32 and transit != source
    ids = [str(uuid.UUID(value)) for value in (os.environ["BusinessRecovery__HostId"],
           os.environ[f"BusinessRecovery__Subjects__Linux__{os.getuid()}__SubjectId"],
           destination["destination"], destination["recipient"])]
    path = "browser/bookmarks"
    assert not api(path)
    for i in range(3):
        api(path, "POST", dict(title=f"Source {i}", url=f"https://cross.example.test/{i}"), 201)
    api("browser/history", "POST", dict(title="Private", url="https://private.example.test/"), 201)
    sealed = api(path + "/backup", "POST")["data"]
    backup = base64.b64decode(sealed, validate=True)
    executable = data / "server/current/server/RelaxKonOS.Server"
    command = [str(executable), "business-transfer", "send", "bookmarks", *ids, hashlib.sha256(transit).hexdigest().upper()]
    result = subprocess.run(command, input=source + transit + backup, capture_output=True, timeout=30)
    assert result.returncode == 0 and result.stdout and b"example.test" not in backup + result.stdout
    packet = dict(source=ids[0], owner=ids[1], destination=ids[2], recipient=ids[3],
                  backup=sealed, transfer=base64.b64encode(result.stdout).decode())
    print("Encrypted bookmark fixture " + json.dumps(packet), flush=True)
    print("PASS signed-in LinuxUser sent three bookmarks", hashlib.sha256(result.stdout).hexdigest(), flush=True)
    remove_reviewed_bookmarks(3)
    remove_reviewed_history(1)
    sys.exit(0)

if sys.argv[4] in ("transfer", "subscription"):
    fixture = json.loads((work / "transfer.json").read_bytes())
    print("Ready for private transfer input", flush=True)
    transit = base64.b64decode(sys.stdin.readline().strip(), validate=True)
    target = (work / "recovery.key").read_bytes()
    assert len(transit) == len(target) == 32 and transit != target
    ids = [str(uuid.UUID(fixture[k])) for k in ("source", "owner", "destination", "recipient")]
    executable = data / "server/current/server/RelaxKonOS.Server"
    kind = "subscription" if sys.argv[4] == "subscription" else "bookmarks"
    command = [str(executable), "business-transfer", "receive", kind, *ids, hashlib.sha256(target).hexdigest().upper()]
    packet = base64.b64decode(fixture["transfer"], validate=True)
    rejected = subprocess.run(command, input=os.urandom(32) + target + packet,
                              capture_output=True, timeout=30)
    assert rejected.returncode == 66 and not rejected.stdout
    result = subprocess.run(command, input=transit + target + packet, capture_output=True, timeout=30)
    assert not result.returncode and result.stdout and b"http.test" not in result.stdout
    del target, transit
    if kind == "subscription":
        body = dict(data=base64.b64encode(result.stdout).decode(), confirmed=True,
                    sourceUrl="https://feed.example.test/new?token=secret-renewed")
        for route, method, payload in (
            ("proxy/subscriptions", "GET", None),
            ("proxy/profiles", "GET", None),
            ("proxy/subscriptions/restore", "POST", body),
            ("proxy/subscriptions/removal/orphans", "GET", None),
            ("proxy/subscriptions/removal/receipts/uplan-" + uuid.uuid4().hex, "GET", None),
            ("proxy/subscriptions/" + str(uuid.uuid4()) + "/removal/review", "POST", None),
            ("proxy/subscriptions/" + str(uuid.uuid4()) + "/removal/apply", "POST", {}),
            ("proxy/subscriptions/" + str(uuid.uuid4()) + "/backup", "POST", None),
        ):
            refusal = json.loads(api(route, method, payload, 403))
            assert refusal["type"] == "https://relaxkonos.app/problems/privileged-feature-unavailable"
        print("PASS LinuxUser refused subscription restore with valid destination envelope and seven related requests including removal")
        sys.exit(0)
    bookmarks = "browser/bookmarks"
    restore = bookmarks + "/restore"
    for field in ("backup", "transfer"):
        api(restore, "POST", dict(data=fixture[field]), 409)
    assert not api(bookmarks)
    print("PASS foreign host backup, transit file and wrong transfer key refused", flush=True)
    keep = "https://http.test/230"
    api(bookmarks, "POST", dict(title="Keep mine", url=keep), 201)
    body = dict(data=base64.b64encode(result.stdout).decode())
    assert api(restore, "POST", body) == dict(added=548, preserved=1)
    assert api(restore, "POST", body) == dict(added=0, preserved=549)
    rows = api(bookmarks + "?limit=500") + api(bookmarks + "?limit=500&offset=500")
    assert len(rows) == len({r["url"] for r in rows}) == 549
    assert next(r for r in rows if r["url"] == keep)["title"] == "Keep mine"
    assert not api("browser/history")
    print("PASS transferred 549 bookmarks across hosts, conflict preserved, replay and history isolation", flush=True)
    remove_reviewed_bookmarks(549)
    sys.exit(0)
if desktop:
    signal.alarm(100)
    folder = work / "home/native"
    fresh = sys.argv[4] == "desktop-fresh"
    phase = "fresh" if fresh else "first"

    def image(width):
        return (f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {width} 60">'
                f'<rect width="{width}" height="60" fill="red"/></svg>').encode()

    def contents():
        return {p.name: p.read_bytes() for p in folder.iterdir()}

    previous = {"first.txt": b"", "note.txt": b"first revision", "sample.svg": image(120)}
    if fresh:
        assert contents() == previous
        (folder / "first.txt").rename(folder / "fresh.txt")
        expected = {"fresh.txt": b"", "note.txt": b"second revision", "sample.svg": image(180)}
    else:
        folder.mkdir()
        expected = previous
    for name, content in expected.items():
        (folder / name).write_bytes(content)
    print("DESKTOP", folder, phase, flush=True)
    actions = {"list": ("list", ""), "image": ("download", "sample.svg"), "text": ("content", "note.txt")}
    reads = []
    for _ in range(9):
        action = sys.stdin.readline().strip()
        if action == "done":
            break
        route, name = actions[action]
        query = urllib.parse.urlencode({"path": str(folder / name)})
        body = api("files/" + route + "?" + query, raw=True)
        if name:
            assert body == expected[name]
        else:
            directory = json.loads(body)
            assert sorted(entry["name"] for entry in directory["files"]) == sorted(expected)
            assert not directory["directories"]
        reads.append(action)
        print("BYTES", base64.b64encode(body).decode(), flush=True)
    assert action == "done" and sorted(reads) == ["image", "list", "text", "text"]
    assert contents() == expected
    api("auth/logout", "POST", dict(refreshToken=refresh), expected=204)
    api("auth/refresh", "POST", dict(refreshToken=refresh), expected=401)
    if not fresh:
        assert os.write(8, token.encode()) == len(token)
    sys.exit(0)

if sys.argv[4] in ("bookmark-keep", "bookmark-release"):
    route = "browser/bookmarks"
    fixture = {"title": "Preserve through reinstall", "url": "https://browser-retention.test/"}
    record = work / "retained-bookmark.json"
    if sys.argv[4] == "bookmark-keep":
        assert not api(route)
        created = api(route, "POST", fixture, 201)
        assert api(route) == [created]
        record.write_text(json.dumps(created))
        print("PASS single user bookmark recorded before retention", flush=True)
    else:
        created = json.loads(record.read_bytes())
        assert api(route) == [created] and created["url"] == fixture["url"]
        review = api(route + "/removal/review", "POST")
        api(route, "DELETE", expected=405)
        api(route, "POST", dict(fixture, title="Updated after review"), 201)
        api(route + "/removal/apply", "POST", dict(review=review, confirmedDataId=review["dataId"]), 409)
        assert api(route)[0]["title"] == "Updated after review"
        print("PASS stale bookmark review refused after title-only change", flush=True)
        remove_reviewed_bookmarks(1)
        assert not api(route)
        print("PASS same bookmark after retained reinstall, explicitly removed by current controller", flush=True)
    sys.exit(0)

def checked_alert_page():
    page = api("event-alerts/alerts")
    assert page["nextCursor"] is None  # The isolated fixture fits on a single page.
    items, counts = page["items"], page["summary"]
    assert all(type(row["version"]) is int and row["version"] > 0 for row in items)
    opened = [item for item in items if item["status"] == "open"]
    assert counts["openCount"] == len(opened)
    assert counts["acknowledgedCount"] == sum(item["status"] == "acknowledged" for item in items)
    assert counts["unacknowledgedCriticalCount"] == sum(item["severity"] == "critical" for item in opened)
    return page

if sys.argv[4] in ("alerts", "outage"):
    api("event-alerts/summary", expected=404)
    event_page = api("event-alerts/events?type=guardian.workload_failed")
    rows = event_page["items"]
    assert len(rows) == 2 and {row["problemCode"] for row in rows} == {
        "guardian.workload_failed", "guardian.workload_recovered"}
    page = checked_alert_page()
    assert event_page["summary"] == page["summary"]
    alerts = [row for row in page["items"] if row["type"] == "guardian.workload_failed"]
    assert len(alerts) == 1 and alerts[0]["occurrenceCount"] == 1 and alerts[0]["status"].lower() == "resolved"
    print("PASS two Guardian signals produced exactly one resolved alert after reconnect", flush=True)
    def wait_agent_alert(status):
        deadline = time.monotonic() + 65
        while time.monotonic() < deadline:
            incidents = [row for row in checked_alert_page()["items"]
                         if row["type"] == "guardian.agent_unavailable"]
            if incidents:
                assert len(incidents) == 1 and incidents[0]["occurrenceCount"] == 1
                if incidents[0]["status"].lower() == status:
                    return incidents[0]
            time.sleep(1)
        raise TimeoutError("Agent alert did not reach " + status)
    if sys.argv[4] == "outage":
        agent = int((data / "guardian/run/guardian.pid").read_text())
        handle = os.pidfd_open(agent)
        try:
            assert state.parent.parent == work and work.parent == Path("/var/tmp")
            assert work.name.startswith("rk-user-check.") and work.stat().st_uid == os.getuid()
            assert Path(f"/proc/{agent}/exe").samefile(data / "guardian/program/RelaxKonOS.Guardian.Agent")
            try:
                signal.pidfd_send_signal(handle, signal.SIGSTOP)
                incident = wait_agent_alert("open")
                assert incident["severity"] == "critical" and incident["remediationTarget"]["kind"] == "guardianOverview"
                expiry = int(time.time()) + 600
                reason = "isolated critical review"
                review = f'{incident["alertId"]}\n{incident["version"]}\n{expiry}\n{reason}'.encode()
                target = "event-alerts:suppress:" + hashlib.sha256(review).hexdigest().upper()
                refused = api("privileged/elevation", "POST", dict(capability="criticalAlertSuppress",
                              target=target, includeDescendants=False), 403)
                assert json.loads(refused)["type"].endswith("/privileged-feature-unavailable")
                endpoint = "event-alerts/alerts/" + incident["alertId"] + "/suppression?expectedVersion=" + str(incident["version"])
                refused = api(endpoint, "POST", dict(reason=reason,
                              expiresAt=time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(expiry))), 403)
                assert json.loads(refused)["problemCode"] == "elevation-required"
                print("PASS LinuxUser cannot grant or bypass critical suppression, original version available for acknowledgement", flush=True)
                route = "event-alerts/alerts/" + incident["alertId"] + "/acknowledgement"
                note = {"note": "isolated outage check"}
                api(route, "POST", note, 400)
                guarded = route + "?expectedVersion=" + str(incident["version"])
                with Terminal("/hubs/event-alerts") as channel:
                    channel.invoke("Subscribe")
                    channel.invoke("Subscribe")
                    changed = api(guarded, "POST", note)
                    assert changed["status"] == "acknowledged" and changed["version"] == incident["version"] + 1
                    assert json.loads(api(guarded, "POST", note, 409))["problemCode"] == "event-alerts.version_conflict"
                    # Flush all preceding messages through a completion on the same connection.
                    tag = uuid.uuid4().hex
                    channel.send(dict(type=1, invocationId=tag, target="Subscribe", arguments=[]))
                    updates = []
                    deadline = time.monotonic() + 20
                    while time.monotonic() < deadline:
                        messages = channel.receive()
                        updates.extend(item["arguments"][0] for item in messages
                                       if item.get("type") == 1 and item["target"] == "OnAlertChanged")
                        if any(item.get("type") == 3 and item["invocationId"] == tag and "error" not in item
                               for item in messages):
                            break
                    else:
                        raise TimeoutError("alert notification barrier")
                    assert len(updates) == 1
                    update = updates[0]
                    assert set(update) == {"alertId", "version", "status", "severity", "occurrenceCount"}
                    assert all(update[key] == changed[key] for key in ("alertId", "version", "occurrenceCount"))
                    print("PASS installed SignalR repeat subscription, one committed acknowledgement, no stale replay notification",
                          update["alertId"], update["version"], flush=True)
            finally:
                signal.pidfd_send_signal(handle, signal.SIGCONT)
        finally:
            os.close(handle)
    recovered = wait_agent_alert("resolved")
    detail = api("event-alerts/alerts/" + recovered["alertId"])
    assert detail["alert"] == recovered and len(detail["actions"]) == 1
    assert detail["actions"][0]["kind"] == "acknowledged"
    if sys.argv[4] == "outage":
        assert recovered["alertId"] == incident["alertId"] and recovered["version"] == changed["version"] + 1
        (work / "alert-check.json").write_text(json.dumps([recovered["alertId"], recovered["version"]]))
        print("PASS PAM unversioned action rejected, acknowledgement, stale replay 409 and source recovery", recovered["version"], flush=True)
    else:
        assert json.loads((work / "alert-check.json").read_text()) == [recovered["alertId"], recovered["version"]]
        print("PASS retained exact incident, revision and single acknowledgement", flush=True)
    assert len(api("event-alerts/events?type=guardian.agent_unavailable")["items"]) == 2
    print("PASS single Guardian availability incident and confirmed recovery", flush=True)
    print("PASS installed alert counts match every page, filtered history has global counts, retired summary returned 404", flush=True)
    sys.exit(0)
if restoring:
    assert not api("event-alerts/events?type=guardian.agent_unavailable")["items"]
    assert not api("event-alerts/events?type=guardian.workload_failed")["items"]
    assert not any(row["type"] == "guardian.workload_failed" for row in api("event-alerts/alerts")["items"])
    print("PASS fresh alert ledger after purge", flush=True)
backup_file = work / "bookmarks.rkbookmarks"
workload_file = work / "job.rkguardian"
bookmarks = "browser/bookmarks"
history = "browser/history"
example = dict(title="Only bookmark", url="https://example.test/bookmarked")
preferences = f"workspaces/{workspace}/preferences"
registry = f"registry/users/{subject}/values"
desktop = r"Workspace\Desktop"
values = registry + "?" + urllib.parse.urlencode(dict(scope="workspace", path=desktop))


def language():
    return next(row for row in api(values) if row["name"] == "language")


initial = api(preferences)
if restoring:
    assert old_workspace != workspace
    api(f"workspaces/{old_workspace}/preferences", expected=404)
    assert initial["language"] == language()["desiredValue"] == initial_language
    print("PASS old access token and workspace rejected, preferences and registry reset", flush=True)
    assert api(bookmarks) == [] and api(history) == []
    saved = dict(data=base64.b64encode(backup_file.read_bytes()).decode())
    assert api(bookmarks + "/restore", "POST", saved) == dict(added=1, preserved=0)
    restored = api(bookmarks)
    assert len(restored) == 1 and restored[0]["url"] == example["url"] and not api(history)
    print("PASS external key and encrypted bookmark survive full purge with new user database", flush=True)
    folder = work / "home/native"
    if workload_file.exists():
        recipe = dict(data=base64.b64encode(workload_file.read_bytes()).decode())
        api("guardian/restore", "POST", saved, 409)
        api(bookmarks + "/restore", "POST", recipe, 409)
        assert api("guardian/workloads") == []
        job_id = api("guardian/restore", "POST", recipe)["workloadId"]
        api("guardian/restore", "POST", recipe, 409)
        row, = api("guardian/workloads")
        assert row["id"] == job_id and not row["enabledOnBoot"] and row["processId"] is None
        assert row["desiredState"] == "Stopped" and row["actualState"] == "Stopped"
        restored_job = api("guardian/workloads/" + job_id)["definition"]
        assert restored_job["name"] == "Restorable job" and restored_job["runAs"] == user
        assert restored_job["workingDirectory"] == str(folder) and restored_job["arguments"] == ["90"]
        assert api("guardian/workloads/" + job_id + "/start", "POST")["success"]
        row, = api("guardian/workloads")
        assert Path(f'/proc/{row["processId"]}/exe').samefile("/usr/bin/sleep")
        with Terminal("/hubs/guardian-logs") as logs:
            assert isinstance(logs.invoke("Subscribe", job_id), list)
            logs.invoke("Unsubscribe", job_id)
        assert api("guardian/workloads/" + job_id, "DELETE")["success"]
        assert not api("guardian/workloads")
        print("PASS encrypted Guardian definition restored disabled across purge, conflict and domain isolation, explicit start", flush=True)
    query = urllib.parse.urlencode({"path": str(folder / "test.txt")})
    assert api("files/content?" + query, raw=True) == b"byte edit\n"
    api("git/worktrees/" + old_tree, expected=404)
    fresh = api("git/worktrees/resolve", "POST", {"path": str(folder / "child")})["worktree"]
    assert fresh["rootPath"] == str(folder)
    assert api("git/worktrees/" + fresh["worktreeRef"] + "/status")["workspaceRevision"]
    assert fresh["worktreeRef"] != old_tree
    print("PASS new installation rejects old Git reference and reopens native edited file and repository", flush=True)

    # A random missing alert distinguishes controller access to the action
    # (404) from authorization denial (403) without mutating any alert.
    alerts = "event-alerts/alerts"
    action = alerts + "/" + str(uuid.uuid4()) + "/resolve?expectedVersion=1"
    def check_control(expected):
        checked_alert_page()
        api(action, "POST", {"reason": "Session verification"}, expected)
        if workload_file.exists():
            assert api("guardian/status")["isRunning"]
            assert not api("guardian/workloads")
            api("guardian/backups/" + str(uuid.uuid4()), "POST", expected=expected)
            api("guardian/restore", "POST", saved, 403 if expected == 403 else 409)
            if expected == 403:
                api("guardian/workloads/" + str(uuid.uuid4()), "DELETE", expected=403)
                api("guardian/scripts", "POST", {}, 403)
                api("guardian/services/example/stop", "POST", {}, 403)

    first_token = token
    first_route = "git/worktrees/" + fresh["worktreeRef"]
    api("git/repositories", expected=404)
    api("git/engine/install", "POST", expected=404)
    api("git/worktrees/" + str(uuid.uuid4()) + "/status", expected=404)
    assert api("git/engine/status")["isAvailable"]
    assert api("git/credential-accounts") == []
    revision = api(first_route + "/status")["workspaceRevision"]
    tag = "scope-" + uuid.uuid4().hex
    assert api(first_route + "/tags?expectedRevision=" + revision, "POST", dict(name=tag))["success"]
    assert subprocess.check_output(["git", "-C", str(folder), "rev-parse", "--verify", "refs/tags/" + tag]).strip()
    assert sum(tag in entry["command"] for entry in api(first_route + "/console")) == 1
    print("PASS installed Git tag, native ref, uncached console and rejection of legacy registration and ID", flush=True)
    check_control(404)
    token = None
    second = authenticate("Acceptance-Second")
    assert second["workspace"]["id"] == workspace and second["user"]["id"] == subject
    assert second["device"]["id"] != device and second["session"]["id"] != session
    token = second["tokens"]["accessToken"]
    check_control(404)
    api(first_route, expected=404)
    peer = api("git/worktrees/resolve", "POST", {"path": str(folder)})["worktree"]
    peer_route = "git/worktrees/" + peer["worktreeRef"]
    assert peer_route != first_route and api(peer_route)["rootPath"] == str(folder)
    assert not any(tag in entry["command"] for entry in api(peer_route + "/console"))
    assert any(row["name"] == tag for row in api(peer_route + "/tags"))
    favorite = api("git/favorites", "POST", dict(worktreeRef=peer["worktreeRef"], displayName="acceptance"))
    favorite_route = "git/favorites/" + favorite["favoriteId"] + "?revision=" + favorite["revision"]
    token = first_token
    assert favorite in api("git/favorites")
    api(favorite_route, "DELETE", expected=403)
    api("git/favorites", "POST", dict(worktreeRef=fresh["worktreeRef"], displayName="blocked"), 403)
    api("git/credential-accounts", expected=403)
    api("git/credential-accounts", "PUT", dict(host="example.invalid", username="fixture", password=uuid.uuid4().hex), 403)
    current = api(first_route + "/status")["workspaceRevision"]
    api(first_route + "/tags?expectedRevision=" + current, "POST", dict(name=tag + "-blocked"), 403)
    token = second["tokens"]["accessToken"]
    assert not any(row["name"] == tag + "-blocked" for row in api(peer_route + "/tags"))
    assert not api("git/credential-accounts") and favorite in api("git/favorites")
    api(favorite_route, "DELETE", expected=204)
    assert favorite not in api("git/favorites") and api(peer_route)["rootPath"] == str(folder)
    print("PASS Git former controller lost tag, credential and favorite management, peer verified native state and removed only preference", flush=True)
    print("PASS second login observes the native tag without inheriting command history", flush=True)
    browser_path = r"Workspace\Browser"
    browser_values = registry + "?" + urllib.parse.urlencode(dict(scope="workspace", path=browser_path))
    def history_field():
        return next(row for row in api(browser_values) if row["name"] == "historyEnabled")
    original = history_field()
    assert original["desiredValue"] == api("browser/settings")["historyEnabled"]
    change = dict(scope="workspace", path=browser_path, name=original["name"],
                  valueType="boolean", value=not original["desiredValue"], expectedRevision=original["revision"])
    token = first_token
    check_control(403)
    check_database_session(200)
    print("PASS former controller retained both SQL discoveries without credential authority", flush=True)
    assert history_field() == original
    api(registry, "PUT", change, 403)
    api(preferences, "PUT", api(preferences), 403)
    assert history_field() == original
    token = second["tokens"]["accessToken"]
    applied = api(registry, "PUT", change)
    assert applied["revision"] > original["revision"] and api("browser/settings")["historyEnabled"] == change["value"]
    api(registry, "PUT", change, 409)
    token = first_token
    assert history_field()["desiredValue"] == change["value"]
    assert api("browser/settings")["historyEnabled"] == change["value"]
    print("PASS Registry blocked old controller, current revision committed and visible through both settings paths", flush=True)
    assert api(bookmarks) == restored and not api(history)
    api("browser/settings", "PUT", api("browser/settings"), 403)
    api(bookmarks, "POST", example, 403)
    api(bookmarks + "/" + restored[0]["id"], "DELETE", expected=403)
    api(bookmarks + "/removal/review", "POST", expected=403)
    api(bookmarks + "/removal/apply", "POST", {}, 403)
    api(bookmarks + "/backup", "POST", expected=403)
    api(bookmarks + "/restore", "POST", saved, 403)
    api(history, "POST", example, 403)
    api(history + "/" + str(uuid.uuid4()), "DELETE", expected=403)
    api(history + "/removal/review", "POST", expected=403)
    api(history + "/removal/apply", "POST", {}, 403)
    api(history + "/removal/receipts/uplan-" + uuid.uuid4().hex, expected=403)
    assert api(bookmarks) == restored and not api(history)
    print("PASS previous controller retained three browser reads and lost twelve management actions", flush=True)
    api(peer_route, expected=404)
    assert api(first_route)["rootPath"] == str(folder)
    print("PASS takeover preserves authorized reads, denies former control and isolates Git references", flush=True)

    token = None
    again = authenticate("Acceptance")
    assert again["workspace"]["id"] == workspace and again["device"]["id"] == device
    assert again["session"]["id"] not in (session, second["session"]["id"])
    token = again["tokens"]["accessToken"]
    check_control(404)
    api(first_route, expected=404)
    api(peer_route, expected=404)
    token = first_token
    check_control(403)
    token = second["tokens"]["accessToken"]
    check_control(403)
    api("auth/logout", "POST", dict(refreshToken=second["tokens"]["refreshToken"]), expected=204)
    api(alerts, expected=401)
    check_database_session(401)
    print("PASS revoked session denied on two SQL discoveries, four managed queries and two credential routes", flush=True)
    for route in ("browser/settings", bookmarks, history, browser_values, preferences):
        api(route, expected=401)
    print("PASS browser session revocation also blocks settings, bookmarks and history", flush=True)
    if workload_file.exists():
        api("guardian/status", expected=401)
        api("guardian/workloads", expected=401)
        request("/hubs/guardian-logs/negotiate?negotiateVersion=1", "POST", expected=401)
        request("/hubs/event-alerts/negotiate?negotiateVersion=1", "POST", expected=401)
        print("PASS revoked login cannot negotiate the installed event alert hub", flush=True)
        print("PASS Guardian logs, observer reads, takeover write denial and session revocation", flush=True)
    api(peer_route, expected=401)
    token = again["tokens"]["accessToken"]
    check_control(404)
    assert api(bookmarks) == restored
    api(bookmarks + "/" + restored[0]["id"], "DELETE", expected=204)
    assert not api(bookmarks)
    print("PASS same-device login grants only the new session control, peer logout revokes named reads", flush=True)
    sys.exit(0)

baseline = language()
assert baseline["desiredValue"] == initial["language"] and baseline["revision"] == initial["revision"]
new_language = "ja-JP" if initial["language"] != "ja-JP" else "en-US"
saved = api(preferences, "PUT", dict(initial, language=new_language))
api(preferences, "PUT", initial, 409)
observed = language()
assert observed["desiredValue"] == new_language and observed["revision"] == saved["revision"]
update = dict(scope="workspace", path=desktop, name="language", valueType="string",
              value="zh-CN" if initial["language"] != "zh-CN" else "follow-system")
api(registry, "PUT", dict(update, expectedRevision=baseline["revision"]), 409)
api(registry, "PUT", dict(update, expectedRevision=observed["revision"]))
assert api(preferences)["language"] == language()["desiredValue"] == update["value"]
print("PASS Settings and Registry share conditional revisions and reject stale writes", flush=True)

settings = api("browser/settings")
assert settings["historyEnabled"]
api(history, "POST", dict(title="Past", url="https://past.test/"), 201)
prior = api(history + "/removal/review", "POST")
api(history, "POST", dict(title="Past", url="https://past.test/"), 201)
api(history + "/removal/apply", "POST", dict(review=prior, confirmedDataId="browser.history"), 409)
assert api(history)[0]["visitCount"] == 2
settings["historyEnabled"] = False
assert not api("browser/settings", "PUT", settings)["historyEnabled"]
api(history, "POST", dict(title="Hidden", url="https://hidden.test/"), 409)
assert [row["url"] for row in api(history)] == ["https://past.test/"]
api(bookmarks, "POST", dict(title="Bad", url="https://person@example.test/"), 400)
api(bookmarks, "POST", example, 201)
saved = api(bookmarks + "/backup", "POST")
sealed = base64.b64decode(saved["data"], validate=True)
assert b"example.test" not in sealed and b"past.test" not in sealed
backup_file.write_bytes(sealed)
remove_reviewed_bookmarks(1)
remove_reviewed_history(1)
damaged = json.loads(sealed)
damaged["Manifest"]["CreatedAtUtc"] = "2024-01-01T00:00:00Z"
api(bookmarks + "/restore", "POST", dict(data=base64.b64encode(json.dumps(damaged).encode()).decode()), 409)
key = work / "recovery.key"
key.rename(work / "saved.key")
try:
    api(bookmarks + "/restore", "POST", saved, 409)
    assert not key.exists()
    with key.open("xb") as file:
        os.fchmod(file.fileno(), 0o600)
        file.write(os.urandom(32))
    api(bookmarks + "/restore", "POST", saved, 409)
finally:
    (work / "saved.key").replace(key)
assert not api(bookmarks)
assert api(bookmarks + "/restore", "POST", saved) == dict(added=1, preserved=0)
api(bookmarks, "POST", dict(example, title="New title"), 201)
assert api(bookmarks + "/restore", "POST", saved) == dict(added=0, preserved=1)
assert api(bookmarks)[0]["title"] == "New title" and not api(history)
print("PASS Browser history disabled, tampering, missing/wrong key, restore and conflict preservation", flush=True)
# Clear only the synthetic fixture so later unrelated purge guards remain independently testable.
remove_reviewed_bookmarks(1)
for restricted in ("docker/inventory", "gateway-proxy/squid/native/status", "firewall/rules"):
    api(restricted, expected=403)
print("PASS LinuxUser denies Docker, native Squid and Firewall", flush=True)
target = dict(resource="container", operationId=str(uuid.uuid4()))
review = dict(operationId=target["operationId"], change=dict(target=target, action="rename", identity="a"*64,
              observedState="created", observedName="fixture", observedId="a"*64, effect="expected",
              beforeRevision="b"*64, currentRevision="c"*64), revision="d"*64, expiresAt=1, reviewId="e"*64)
build = dict(contextDigest="d"*64, contentBase64="AA==")
api("docker/image-builds/review", "POST", build, expected=403)
api("docker/image-builds/apply", "POST", dict(confirmed=True, review=dict(review, change=build)), expected=403)
api("docker/image-builds/operations/"+target["operationId"], expected=403)
print("PASS LinuxUser denies Docker build review, apply and receipt before reading the archive", flush=True)
api("docker/resolutions/pending", expected=403)
api("docker/resolutions/review", "POST", target, expected=403)
api("docker/resolutions/apply", "POST", dict(confirmed=True, review=review), expected=403)
print("PASS LinuxUser denies Docker pending list, review and resolution before resource access", flush=True)
api("files/list?" + urllib.parse.urlencode({"path": str(work)}), expected=403)
folder = work / "home/native"
folder.mkdir()
check_terminal(folder)
file = folder / "test.txt"
file.write_bytes(b"first\r\n")
query = urllib.parse.urlencode({"path": str(file)})
assert any(row["name"] == file.name for row in api("files/list?" + urllib.parse.urlencode({"path": str(folder)}))["files"])
assert api("files/content?" + query, raw=True) == file.read_bytes()
text = api("files/text?" + query)
assert text["version"].lower() == hashlib.sha256(file.read_bytes()).hexdigest()
change = dict(content="updated\r\n", expectedVersion=text["version"], encoding=text["encoding"], bom=text["bom"])
api("files/text?" + query, "PUT", change)
assert file.read_bytes() == b"updated\r\n"
api("files/text?" + query, "PUT", change, 409)
binary = dict(path=str(file), content=base64.b64encode(b"byte edit\n").decode(),
              expectedVersion=api("files/text?" + query)["version"])
api("files/conditional-content", "PUT", binary)
assert file.read_bytes() == b"byte edit\n"
api("files/conditional-content", "PUT", binary, 409)
print("PASS Explorer list and bytes, text and byte editor writes and stale HTTP 409", flush=True)
directory = folder / "sub"
api("files/directory?" + urllib.parse.urlencode({"path": str(directory)}), "POST", expected=201)
copied = directory / "copy.txt"
api("files/copy", "POST", dict(sourcePath=str(file), destinationPath=str(copied)))
assert copied.read_bytes() == file.read_bytes()
renamed = directory / "renamed.txt"
api("files/rename", "POST", dict(sourcePath=str(copied), newName=renamed.name))
assert renamed.is_file() and not copied.exists()
moved = folder / renamed.name
api("files/move", "POST", dict(sourcePath=str(renamed), destinationPath=str(moved)))
assert not renamed.exists() and moved.read_bytes() == file.read_bytes()
for path in (moved, directory):
    api("files?" + urllib.parse.urlencode({"path": str(path)}), "DELETE", expected=204)
    assert not path.exists()
assert file.read_bytes() == b"byte edit\n"
print("PASS Explorer directory, copy, rename, move and deletion preserve source", flush=True)
subprocess.run(["git", "init", "-q", str(folder)], check=True)
sub = folder / "child"
sub.mkdir()
result = api("git/worktrees/resolve", "POST", {"path": str(sub)})
assert result["kind"] == "worktree", result.get("problem")
snapshot = result["worktree"]
assert snapshot["rootPath"] == str(folder) and snapshot["headKind"] == "unborn"
assert api("git/worktrees/" + snapshot["worktreeRef"])["revision"] == snapshot["revision"]
print("PASS native Git subdirectory resolves to unregistered worktree and revision", flush=True)
def git(*args):
    return subprocess.check_output(["git", "-C", str(folder), "-c", "user.name=Acceptance",
        "-c", "user.email=test@example.invalid", "-c", "core.hooksPath=/dev/null", *args], timeout=15)


git("add", "--", file.name)
git("commit", "--quiet", "--no-gpg-sign", "-m", "Temporary acceptance worktree")
target = api("git/worktrees/resolve", "POST", {"path": str(folder)})["worktree"]
previous = json.dumps([token, workspace, initial["language"], target["worktreeRef"]]).encode()
assert os.write(8, previous) == len(previous)
os.close(8)
del previous
base = "git/worktrees/" + target["worktreeRef"]
linked = work / "home/linked"
linked_route = base + "/linked-worktrees"
create = dict(path=str(linked), reference="HEAD", newBranch="acceptance-linked")
api(linked_route, "POST", create, 428)
revision = api(base + "/status")["workspaceRevision"]
assert revision
dirty = folder / "external"
dirty.write_bytes(b"change")
api(linked_route, "POST", dict(create, expectedRevision=revision), 409)
assert not linked.exists()
dirty.unlink()
created = api(linked_route, "POST", dict(create, expectedRevision=api(base + "/status")["workspaceRevision"]))
assert created["success"], created["operation"]
assert (linked / file.name).read_bytes() == file.read_bytes()
assert str(linked).encode() in git("worktree", "list", "--porcelain")
assert api("git/worktrees/resolve", "POST", {"path": str(linked)})["worktree"]["rootPath"] == str(linked)


def removal():
    row = next(r for r in api(linked_route) if r["path"] == str(linked))
    assert row["removalRevision"]
    return dict(path=str(linked), expectedRevision=row["removalRevision"])


review = removal()
extra = linked / "owned.txt"
extra.write_bytes(b"do not remove")
rejected = api(linked_route + "/remove", "POST", review, expected=(200, 409))
assert (isinstance(rejected, bytes) or not rejected["success"]) and extra.read_bytes() == b"do not remove"
extra.unlink()
assert api(linked_route + "/remove", "POST", removal())["success"]
assert not linked.exists() and len(api(linked_route)) == 1
print("PASS linked Git worktree, stale creation, dirty removal refusal and clean removal", flush=True)
with subprocess.Popen(["/usr/bin/sleep", "60"]) as child:
    try:
        rows = api("system/processes/query?filter=sleep")["items"]
        process = next(row for row in rows if row["id"] == child.pid)
        assert process["startTime"]
        target = "system/processes/" + str(child.pid)
        stale = api(target, "DELETE", {"expectedStartTime": "2001-01-01T00:00:00Z"})
        assert not stale["success"] and child.poll() is None
        assert api(target, "DELETE", {"expectedStartTime": process["startTime"]})["success"]
        child.wait(timeout=5)
    finally:
        if child.poll() is None:
            child.terminate()
print("PASS TaskManager refuses stale identity then terminates own confirmed test process", flush=True)
if sys.argv[4] == "true":
    assert api("guardian/status")["isRunning"]
    job_id = uuid.uuid4().hex
    definition = dict(id=job_id, name="Restorable job", executablePath="/usr/bin/sleep", arguments=["90"],
                      workingDirectory=str(folder), enabledOnBoot=True, runAs=user)
    assert api("guardian/workloads", "POST", dict(definition=definition))["success"]
    encrypted_job = api("guardian/backups/" + job_id, "POST")
    binary = base64.b64decode(encrypted_job["data"])
    assert b"Restorable job" not in binary and b"/usr/bin/sleep" not in binary and str(folder).encode() not in binary
    workload_file.write_bytes(binary)
    api("guardian/restore", "POST", encrypted_job, 409)
    assert api("guardian/workloads/" + job_id)["definition"]["enabledOnBoot"]
    assert api("guardian/workloads/" + job_id, "DELETE")["success"]
    damaged = json.loads(binary)
    field = next(k for k in damaged if k.lower() == "ciphertext")
    damaged[field] = ("A" if damaged[field][0] != "A" else "B") + damaged[field][1:]
    api("guardian/restore", "POST", dict(data=base64.b64encode(json.dumps(damaged).encode()).decode()), 409)
    assert not api("guardian/workloads")
    print("PASS Guardian owner export, tamper and overwrite rejection", flush=True)
    key = str(uuid.uuid4())
    job = dict(executablePath="/usr/bin/true", arguments=[], workingDirectory=str(folder),
               environment={}, timeoutSeconds=10, runAs=user)
    for _ in range(2):
        response = api("guardian/scripts", "POST", job, headers={"Idempotency-Key": key})
        assert response["success"] and response["scriptTask"]["id"] == key, response.get("problemCode")
    for changed in (dict(job, timeoutSeconds=11), dict(job, arguments=["other"]),
                    dict(job, environment={"RK_SCRIPT":"changed"})):
        rejected = api("guardian/scripts", "POST", changed, headers={"Idempotency-Key": key})
        assert not rejected["success"] and rejected["problemCode"] == "guardian.script_conflict"
    empty = api("guardian/scripts", "POST", job, headers={"Idempotency-Key": str(uuid.UUID(int=0))})
    assert not empty["success"] and empty["problemCode"] == "guardian.script_idempotency_required"
    print("PASS Guardian production status, idempotent script, empty key and changed requests refused", flush=True)
