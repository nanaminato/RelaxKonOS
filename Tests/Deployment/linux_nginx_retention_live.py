"""Private systemd boot only. The host /usr and dpkg database are never writable here."""
import json
import os
from pathlib import Path
import re
import socket
import subprocess
import uuid


def require_private():
    if not __debug__:
        raise RuntimeError("The isolated test requires Python assertions")
    assert Path("/run/systemd/container").read_text().strip() == "systemd-nspawn"
    assert {v for _, v in socket.if_nameindex()} == {"lo"}
    mount, = [line for line in Path("/proc/self/mountinfo").read_text().splitlines()
              if line.split()[4] == "/usr"]
    assert " - overlay " in mount and "rw" in mount.split()[5].split(",")
    assert "upperdir=/var/tmp/rk-guardian-boot." in mount


control = Path("/opt/nginx-test-approval")
endpoint = "webservers/nginx/retained"


def authorize(api, committed):
    require_private()
    if committed:
        issued = json.loads(control.read_bytes())
        assert api(endpoint) == []
        assert api(endpoint + "/uninstall/receipts/" + issued["plan"]) == {
            "planId": issued["plan"], "id": issued["id"], "revision": issued["revision"]}
        print("PASS HTTPS original Nginx receipt read after reinstall", flush=True)
        return
    item, = api(endpoint)
    assert item["files"] == 1 and item["directories"] == 1 and item["bytes"] == 5
    record = endpoint + "/" + item["id"] + "/uninstall/"

    def grant():
        review = api(record + "review", method="POST")
        assert review["target"] == item
        api(record + "authorize", dict(review=review, confirmed=False), expected=400)
        issued = api(record + "authorize", dict(review=review, confirmed=True))
        assert issued["planId"] == review["planId"] and issued["id"] == item["id"]
        assert re.fullmatch("ngx-" + uuid.UUID(item["id"]).hex + "-[0-9a-f]{64}", issued["authorizationId"])
        return issued

    first = grant()["authorizationId"]
    api(endpoint + "/uninstall/revoke", dict(authorizationId=first), expected=204)
    fresh = grant()
    with control.open("x") as output:
        os.fchmod(output.fileno(), 0o600)
        json.dump(dict(old=first, code=fresh["authorizationId"], plan=fresh["planId"],
                       id=item["id"], revision=item["revision"]), output)
    print("PASS HTTPS Linux Nginx inventory, explicit confirmation, revocation and fresh grant", flush=True)


def exercise(install, remove, authenticate, identity, data, pid):
    require_private()
    binary = Path("/usr/sbin/nginx")
    state = Path("/var/lib/dpkg/status")
    storage = data / "webserver/nginx"
    proof = storage.parent / ".nginx-storage"
    assert binary.is_file() and state.read_text().startswith("Package: nginx\n")
    assert proof.is_file() and not list(storage.iterdir())
    conf = Path("/etc/nginx/nginx.conf")
    config = "user nobody nogroup;\npid /run/nginx.pid;\nevents {}\nhttp {server {listen 127.0.0.1:18081;return 200 'ok';}}\n"
    with conf.open("x") as out:
        out.write(config)
    subprocess.run(["systemctl", "enable", "--now", "nginx"], check=True, capture_output=True, timeout=30)
    subprocess.run(["systemctl", "is-active", "--quiet", "nginx"], check=True)
    # Seed the service's marker and retained files. Do not copy the host's
    # application data, credentials, web configuration or package database.
    marker = storage / ".relaxkonos-managed"
    marker.write_bytes(b"RelaxKonOS owns this Nginx installation. Do not move this marker.\n")
    site = storage / "site.txt"
    site.write_bytes(b"hello")
    (storage / "empty").mkdir()
    for item in storage.iterdir():
        os.chown(item, storage.stat().st_uid, storage.stat().st_gid)
    print("PASS isolated overlay and running distribution Nginx, seeded marker and site", flush=True)
    remove("--remove-components", "nginx")
    witness = storage / ".helper-retained.json"
    assert not marker.exists() and not binary.exists() and not Path("/run/nginx.pid").exists()
    assert witness.stat().st_uid == 0 and witness.stat().st_mode & 0o777 == 0o440
    assert site.read_bytes() == b"hello" and conf.read_text() == config
    assert "Status: install ok installed" not in state.read_text()
    print("PASS real dpkg removal, component receipt, retained site and protected inventory", flush=True)
    assert install(tls=True) == identity
    authenticate("--nginx-retention")
    issued = json.loads(control.read_bytes())
    flag = "--nginx-retention-authorization"
    def blocked(code):
        before = (pid("server"), pid("guardian"))
        assert all(before)
        result = remove(flag, code, expect=66)
        assert "Business approval or purge blocked." in result and "ngx-" not in result
        assert (pid("server"), pid("guardian")) == before

    blocked(issued["old"])
    site.write_bytes(b"other")
    blocked(issued["code"])
    assert site.read_bytes() == b"other" and witness.is_file()
    site.write_bytes(b"hello")
    print("PASS revoked and drifted Linux Nginx approvals blocked before shutdown", flush=True)
    remove(flag, issued["code"])
    assert not list(storage.iterdir()) and proof.is_file() and conf.read_text() == config
    print("PASS separate step six Nginx removal preserved the empty root and external configuration", flush=True)
    assert install(tls=True) == identity
    authenticate("--nginx-receipt")
    blocked(issued["code"])
    print("PASS consumed approval replay rejected before shutdown", flush=True)
    control.unlink()
    remove("--remove-data")
    assert not data.exists() and conf.read_text() == config
    print("PASS LinuxSystem Nginx package and separate retained content removal", flush=True)
