"""Verify production Git build HTTP receipts using the private MB-03 Engine and HTTPS source."""
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
import json
import os
from pathlib import Path
import runpy
import secrets
import shutil
import socket
import subprocess
import sys
import time
import urllib.error
import urllib.request


def run(root, server, pam_fixture, commit):
    print("Waiting for isolated PAM login on stdin", flush=True)
    credentials = json.loads(sys.stdin.readline())
    state = root / "authenticated-server"
    state.mkdir(mode=0o700)
    with socket.socket() as reservation:
        reservation.bind(("127.0.0.1", 0))
        port = reservation.getsockname()[1]
    env = {key: value for key, value in os.environ.items() if "__" not in key}
    ipc = state / "ipc" / "helper.sock"
    env.update({
        "HOME": str(state), "DOTNET_ENVIRONMENT": "Production", "ASPNETCORE_URLS": f"http://127.0.0.1:{port}",
        "Server__Mode": "system", "Identity__LinuxPamTransport": "helper", "Privileges__Backend": "helper",
        "PrivilegedHelper__UserExecutionBackend": "disabled", "PrivilegedHelper__SocketPath": str(ipc),
        "Storage__Provider": "sqlite", "Storage__DatabasePath": str(state / "host.db"),
        "Observability__AuditDatabasePath": str(state / "audit.db"), "Observability__LogDirectory": str(state / "logs"),
        "Observability__InstanceId": "11111111-1111-1111-1111-111111111111",
        "Observability__AuditHmacKey": "YmFzZWxpbmUtb25seS1rZXktMDEyMzQ1Njc4OWFiY2RlZg==",
        "Guardian__Enabled": "false", "Jwt__Secret": secrets.token_hex(48),
        "Jwt__Issuer": "RelaxKonOS.Server", "Jwt__Audience": "RelaxKonOS.Client",
        "GitBuilds__AllowedHosts__0": "repo.mb03.test", "GitBuilds__BuilderName": "mb03-live",
        "GitBuilds__BuilderContainer": "mb03-builder", "GitBuilds__BuilderNetwork": "mb03-git",
    })
    # The PAM-only fixture cannot prove that an explicitly disabled Proxy has
    # no native work. Keep its normal recovery owner in this isolated host.
    for module in ("Terminal", "Firewall", "SystemPerformance", "Tailscale", "Certificates", "WebServer"):
        env[f"Modules__{module}__Enabled"] = "false"
    env["Modules__Git__Enabled"] = "true"
    env["Modules__Docker__Enabled"] = "true"
    if not (root / "docker.sock").samefile("/var/run/docker.sock") or not (root / "private-engine").is_file():
        raise RuntimeError("Expected the isolated Engine")
    env["DOCKER_HOST"] = "unix:///var/run/docker.sock"
    configuration = state / "helper.json"
    configuration.write_text(json.dumps({"socketPath": str(ipc), "socketGroupId": os.getegid(), "allowedUids": [os.geteuid()]}))
    configuration.chmod(0o600)
    base = f"http://127.0.0.1:{port}"
    route = "/api/v1.0/git/builds"
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    key = secrets.token_hex(16)

    @contextmanager
    def network(origin):
        if origin == peer:
            yield
            return
        assert origin == base
        # setns affects only this HTTP worker thread. The registry and Engine
        # stay in the original private network for the duration of the test.
        with open('/proc/thread-self/ns/net', 'rb') as prior:
            os.setns(build_net.fileno(), os.CLONE_NEWNET)
            try:
                yield
            finally:
                os.setns(prior.fileno(), os.CLONE_NEWNET)

    def request(path, token=None, body=None, expected=200, timeout=6, *, origin=base, method=None, request_key=key):
        headers = {"Idempotency-Key": request_key}
        if token:
            headers["Authorization"] = f"Bearer {token}"
        if body is not None:
            headers["Content-Type"] = "application/json"
        req = urllib.request.Request(origin + path, headers=headers, data=body, method=method)
        try:
            with network(origin), opener.open(req, timeout=timeout) as reply:
                assert reply.status == expected, f"Unexpected HTTP {reply.status} at {path}"
                return json.load(reply)
        except urllib.error.HTTPError as error:
            if error.code != expected:
                raise RuntimeError(f"Unexpected HTTP {error.code} at {path}") from None
            if expected == 409:
                return json.load(error)

    @contextmanager
    def start(assembly, *args, directory=state, environment=env, separate_network=False):
        command = ["dotnet", str(assembly), *args]
        if separate_network:
            command = ["unshare", "--net", "bash", "-ec", 'ip link set lo up; exec "$@"', "peer", *command]
        with (directory / (assembly.stem + ".stderr")).open("w") as error:
            process = subprocess.Popen(command, cwd=directory, env=environment,
                                       stdin=subprocess.PIPE, stdout=subprocess.DEVNULL, stderr=error)
            try:
                yield process
            finally:
                process.stdin.close()
                if process.poll() is None:
                    process.terminate()
                    try:
                        process.wait(timeout=15)
                    except subprocess.TimeoutExpired:
                        process.kill()
                        process.wait(timeout=5)
                        raise

    def wait(process, condition, stage):
        deadline = time.monotonic() + 30
        while time.monotonic() < deadline:
            if process.poll() is not None:
                raise RuntimeError(f"Process exited at {stage} with {process.returncode}")
            try:
                if result := condition():
                    return result
            except urllib.error.URLError:
                pass
            time.sleep(0.05)
        raise TimeoutError(stage)

    body = json.dumps({"repositoryUrl": "https://repo.mb03.test/mb03/source.git", "reference": "refs/heads/authenticated",
                       "commitSha": commit, "contextDirectory": ".", "dockerfile": "Dockerfile"}).encode()
    with start(pam_fixture, "--isolated-pam-helper", str(configuration)) as helper:
        wait(helper, ipc.is_socket, "PAM Helper readiness")
        # Two independent installs use the same private Engine. Keep the
        # storage, sessions and temp directories distinct, including TMPDIR.
        peer_state = root / "docker-server"
        peer_state.mkdir(mode=0o700)
        with socket.socket() as reservation:
            reservation.bind(("127.0.0.1", 0))
            peer_port = reservation.getsockname()[1]
            assert peer_port != port
        peer = f"http://127.0.0.1:{peer_port}"
        peer_env = dict(env, HOME=str(peer_state), TMPDIR=str(peer_state), ASPNETCORE_URLS=peer,
                        Storage__DatabasePath=str(peer_state / "host.db"), Jwt__Secret=secrets.token_hex(48),
                        Observability__AuditDatabasePath=str(peer_state / "audit.db"),
                        Observability__LogDirectory=str(peer_state / "logs"),
                        Observability__InstanceId="22222222-2222-2222-2222-222222222222")
        tests = Path(__file__).resolve().parents[1]
        registry = runpy.run_path(str(tests / "Deployment/linux_system_deployment_live.py"))
        worker = runpy.run_path(str(tests / "Server/deployment-site-live.py"))

        @contextmanager
        def peer_server():
            # Install the isolated test release only in the disposable peer copy.
            program = root / "catalog-server"
            shutil.copytree(server.parent, program)
            with registry["isolated_release"](worker, managed=False) as manifest:
                catalog = program / "Assets" / "ApplicationCatalog"
                catalog.mkdir(parents=True, exist_ok=True)
                with (catalog / "git-retention.json").open("x") as stream:
                    json.dump(manifest, stream)
                # The catalog publisher must probe the container's loopback port
                # in the Engine network. Isolate the Git Core instead.
                with start(program / server.name, directory=peer_state, environment=peer_env) as owner:
                    yield owner

        @contextmanager
        def build_server():
            with start(server, separate_network=True) as owner:
                net = Path(f"/proc/{owner.pid}/ns/net")
                wait(owner, lambda: not net.samefile("/proc/self/ns/net"), "separate Git network namespace")
                # Only the isolated HTTPS repository is reachable from Git.
                # BuildKit fetches the same commit via its own internal bridge.
                def ip(*args, inside=False):
                    prefix = ["nsenter", "--net=" + str(net)] if inside else []
                    return subprocess.check_output([*prefix, "ip", *args], text=True, timeout=5)
                assert not ip("route", "show", "default", inside=True)
                ip("link", "add", "rk-repo", "type", "veth", "peer", "name", "rk-git")
                try:
                    ip("link", "set", "rk-git", "netns", str(owner.pid))
                    ip("addr", "add", "10.87.9.1/30", "dev", "rk-repo")
                    ip("link", "set", "rk-repo", "up")
                    ip("addr", "add", "10.87.9.2/30", "dev", "rk-git", inside=True)
                    ip("link", "set", "rk-git", "up", inside=True)
                    ip("route", "add", "172.29.63.1/32", "via", "10.87.9.1", inside=True)
                    assert not ip("route", "show", "default", inside=True)
                    with net.open("rb") as handle:
                        yield owner, handle
                finally:
                    if Path("/sys/class/net/rk-repo").exists() or "rk-repo" in ip("-o", "link"):
                        ip("link", "del", "rk-repo")

        with build_server() as (process, build_net), peer_server() as other:
            def login(owner, origin):
                def healthy():
                    with network(origin), opener.open(origin + "/healthz", timeout=2) as response:
                        return response.status == 200
                wait(owner, healthy, "full Server readiness")
                request(route, body=body, expected=401, origin=origin)
                auth = json.dumps({**credentials, "clientPlatform": 1, "deviceName": "Isolated BuildKit acceptance",
                                   "clientVersion": "0.2.2"}).encode()
                return request("/api/v1.0/auth/login", body=auth, origin=origin)["tokens"]["accessToken"]

            token = login(process, base)
            peer_token = login(other, peer)
            assert process.pid != other.pid and token != peer_token
            assert os.path.samefile(f"/proc/{process.pid}/ns/net", build_net.fileno())
            assert not os.path.samefile(f"/proc/{other.pid}/ns/net", build_net.fileno())
            assert os.path.samefile(f"/proc/{process.pid}/root/dev/shm", f"/proc/{other.pid}/root/dev/shm")
            print("PASS authenticated Git and Docker Core processes use distinct network namespaces and shared /dev/shm")
            assert request(route, token) == []
            request(route, token, expected=401, origin=peer)

            def docker_request(path, body=None, expected=200, timeout=6, *, method=None):
                return request(path, peer_token, body, expected, timeout, origin=peer,
                               method=method, request_key=secrets.token_hex(16))
            # Hold a real Engine write at SIGTERM. Observe the signal before
            # submitting Git and release the process only after the refusal.
            def docker(*args):
                return subprocess.check_output([env["MB03_DOCKER"], *args], env=env, text=True, timeout=6).strip()

            deployments = "/api/v1.0/application-deployments/"
            apps = deployments + "applications"

            def finish(accepted, *, peer_operation=False):
                path = deployments + "operations/" + accepted["operationId"]
                result = docker_request(path) if peer_operation else request(path, token)
                if result["state"].lower() in ("queued", "running"):
                    return None
                if result["state"].lower() != "succeeded":
                    raise RuntimeError(f"Deployment {result['stage']} {result.get('problemCode')} {result.get('recoveryProblemCode')}")
                return result

            # Create a real app-owned volume, retire the instance and keep
            # the volume. No direct edits to catalog or volume evidence.
            install = dict(templateId=registry["template"], templateVersion="1.0.0", name="mb03-retained",
                           hostPort=18089, fields=[dict(id=registry["variable"], value=secrets.token_hex(24))],
                           confirmed=True)
            installed = docker_request(deployments + "catalog/install", json.dumps(install).encode(), 202)
            wait(other, lambda: finish(installed["operation"], peer_operation=True), "catalog activation")
            aid = installed["application"]["id"]
            instance = apps + "/" + aid
            reviewed = docker_request(instance)["application"]
            container = reviewed["containerId"]
            details, = json.loads(docker("inspect", "--type", "container", container))
            volume, = [v["Name"] for v in details["Mounts"] if v["Type"] == "volume" and v["Destination"] == "/state"]
            keep = json.dumps(dict(confirmed=True, deleteVolumes=False, expectedUpdatedAt=reviewed["updatedAt"])).encode()
            retained = docker_request(instance, keep, 202, method="DELETE")
            wait(other, lambda: finish(retained, peer_operation=True), "catalog retention")
            retirement = instance + "/catalog-removal/"
            retire = docker_request(retirement + "review", method="POST")
            confirm = dict(review=retire, confirmedApplicationId=aid, confirmedName=install["name"])
            retired = docker_request(retirement + "apply", json.dumps(confirm).encode())
            inventory = deployments + "catalog-removal/volumes"
            target = inventory + "/" + aid + "/content/"
            row, = docker_request(inventory)
            assert row["name"] == volume and row["instanceRemovalPlanId"] == retired["planId"]
            assert volume in docker("volume", "ls", "-q").splitlines()
            print(f"PASS real template retained volume after instance retirement {retired['planId']}")
            original_path = docker("volume", "inspect", "--format", "{{.Mountpoint}}", volume)
            for kind, source in (("volume", volume), ("bind", original_path)):
                held = docker("create", "--pull=never", "--network=none", "--entrypoint", "/bin/sh",
                              "--mount", f"type={kind},src={source},dst=/held,readonly", env["MB03_TEST_IMAGE"])
                try:
                    docker_request(target + "review", expected=409, method="POST")
                    assert volume in docker("volume", "ls", "-q").splitlines()
                finally:
                    docker("rm", held)
            print("PASS stopped volume and bind consumers both refused before review")

            gate = root / "stop-gate"
            gate.mkdir()
            gate.chmod(0o755)
            witness = "mb03-stop-" + secrets.token_hex(6)
            cid = docker("run", "-d", "--pull=never", "--name", witness, "--network=none", "--read-only",
                         "--cap-drop=ALL", "--stop-signal=SIGTERM", "--stop-timeout=12",
                         "--mount", f"type=bind,src={gate},dst=/gate,readonly", "--entrypoint", "/bin/sh",
                         env["MB03_TEST_IMAGE"], "-c",
                         "trap 'echo stopping; while [ ! -f /gate/done ]; do sleep .1; done; exit 0' TERM; "
                         "echo ready; while :; do sleep .1; done")
            try:
                wait(process, lambda: "ready" in docker("logs", cid).splitlines(), "stop witness ready")
                containers = "/api/v1.0/docker/container-changes/"
                stop = dict(containerId=cid, name=witness, state="running", action="stop", force=False)
                review_stop = docker_request(containers + "review", json.dumps(stop).encode())
                confirm = json.dumps({"review": review_stop, "confirmed": True}).encode()
                with ThreadPoolExecutor(max_workers=1) as pool:
                    pending = pool.submit(docker_request, containers + "apply", confirm, timeout=20)
                    try:
                        def stopping():
                            if pending.done():
                                pending.result()
                                raise RuntimeError("Container stop completed before Git admission")
                            return "stopping" in docker("logs", cid).splitlines()

                        wait(process, stopping, "native SIGTERM")
                        conflict = request(route, token, body, 409)["problemCode"]
                        assert conflict == "git-build.busy", conflict
                        assert request(route, token) == [] and not pending.done()
                    finally:
                        (gate / "done").touch()
                    stopped = pending.result()
                assert stopped["success"] and stopped["phase"] == "verified"
                assert stopped["operationId"] == review_stop["operationId"]
                assert docker("inspect", "--format", "{{.State.Status}} {{.State.ExitCode}}", cid) == "exited 0"
                assert docker("logs", cid).splitlines().count("stopping") == 1
                print(f"PASS AUTHENTICATED Docker stop {stopped['operationId']} held at SIGTERM, "
                      "Git 409 git-build.busy with empty history, one signal and clean exit")
            finally:
                docker("rm", "-fv", cid)
            with network(base), socket.create_connection(("127.0.0.1", port), timeout=5) as connection:
                headers = (f"POST {route} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nAuthorization: Bearer {token}\r\n"
                           f"Idempotency-Key: {key}\r\nContent-Type: application/json\r\nContent-Length: {len(body)}\r\nConnection: close\r\n\r\n")
                connection.sendall(headers.encode("ascii") + body)
                wait(process, lambda: (root / "fetch-entered").is_file(), "actual BuildKit source fetch")
            original, = request(route, token)
            operation = original["id"]
            receipt_route = f"{route}/{operation}"
            module = "/api/v1.0/server/modules/relaxkonos.git"
            assert original["state"] == "running" and request(module, token)["residency"]["activeLeases"] == 1
            assert request(route, token, body, 202)["id"] == operation
            volumes = "/api/v1.0/docker/volume-changes/"
            name = "mb03-" + secrets.token_hex(8)

            def volume_exists():
                names = subprocess.check_output([env["MB03_DOCKER"], "volume", "ls", "-q"],
                                                env=env, text=True, timeout=5).splitlines()
                return name in names

            def review(action):
                change = {"name": name, "driver": "local", "action": action}
                return docker_request(volumes + "review", json.dumps(change).encode())

            proof = review("create")
            lookup = volumes + "operations/" + proof["operationId"]
            apply = json.dumps({"review": proof, "confirmed": True}).encode()
            assert docker_request(volumes + "apply", apply, 409)["problemCode"] == "docker.engine_busy"
            docker_request(lookup, expected=404)
            assert not volume_exists() and request(receipt_route, token)["state"] == "running"
            print("PASS AUTHENTICATED Docker review while Git fetch held, apply 409 docker.engine_busy, receipt 404, no native volume")
            definition = dict(name="git-" + secrets.token_hex(5), sourceKind="image", workloadKind="worker",
                              readinessLevel="process", healthCheckPath=None, configuration=[])
            app = request(apps, token, json.dumps(definition).encode(), request_key=secrets.token_hex(16))
            app_path = apps + "/" + app["id"]
            image = f"relaxkonos-git:build-{operation.replace('-', '')}"
            deploy = json.dumps(dict(source=dict(imageReference=image, gitBuildId=operation),
                                     expectedUpdatedAt=app["updatedAt"], confirmed=True)).encode()
            deploy_key = secrets.token_hex(16)
            refused = request(app_path + "/deploy", token, deploy, 409, request_key=deploy_key)
            assert refused["problemCode"] == "application-deployment.resource_conflict"
            assert request(app_path + "/operations", token) == [] and request(receipt_route, token)["state"] == "running"
            print("PASS Git fetch allows definition, refuses deploy with 409 and empty history")
            selected = docker_request(target + "review", method="POST")
            volume_body = json.dumps(dict(review=selected, confirmedApplicationId=aid, confirmedVolumeName=volume)).encode()
            assert docker_request(target + "apply", volume_body, 409)["problemCode"] == "application-deployment.resource_conflict"
            row, = docker_request(inventory)
            assert not row.get("lastAttempt") and volume in docker("volume", "ls", "-q").splitlines()
            print("PASS independent removal refused during Git fetch, retained native volume and no pending attempt")
            (root / "release-fetch").touch()
            def terminal():
                receipt = request(receipt_route, token)
                return receipt if receipt.get("finishedAt") is not None else None
            receipt = wait(process, terminal, "durable build terminal")
            assert receipt["state"] == "succeeded" and receipt["imageId"].startswith("sha256:") and receipt["logs"]
            assert request(route, token, body, 202) == receipt
            wait(process, lambda: request(module, token)["residency"]["activeLeases"] == 0, "Git lease drain")
            done = docker_request(target + "apply", volume_body)
            assert done["outcome"].lower() == "removed" and done["planId"] == selected["planId"]
            assert docker_request(target + "apply", volume_body) == done
            assert docker_request(target + "receipts/" + done["planId"]) == done
            assert volume not in docker("volume", "ls", "-q").splitlines()
            print(f"PASS detached volume removed by original review {done['planId']}, replay returned same receipt")
            created = docker_request(volumes + "apply", apply)
            assert created["success"] and created["phase"] == "verified" and volume_exists()
            assert created["operationId"] == proof["operationId"] and docker_request(lookup) == created
            assert docker_request(volumes + "apply", apply) == created
            remove = json.dumps({"review": review("remove"), "confirmed": True}).encode()
            removed = docker_request(volumes + "apply", remove)
            assert removed["success"] and removed["phase"] == "verified" and not volume_exists()
            assert docker_request(volumes + "apply", apply) == created and not volume_exists()
            print(f"PASS AUTHENTICATED Docker {created['operationId']} original review created volume, "
                  f"{removed['operationId']} removed it, replay did not recreate it")
            assert receipt["imageReference"] == image

            accepted = request(app_path + "/deploy", token, deploy, 202, request_key=deploy_key)
            activated = wait(process, lambda: finish(accepted), "Git image deployment")
            deployed = request(app_path, token)["application"]
            active_id = deployed["containerId"]
            assert deployed["currentRevisionId"] == activated["targetRevisionId"]
            assert docker("inspect", "--format", "{{.State.Running}} {{.Image}}", active_id) == "true " + receipt["imageId"]
            assert request(app_path + "/deploy", token, deploy, 202, request_key=deploy_key)["operationId"] == accepted["operationId"]
            assert len(request(app_path + "/operations", token)) == 1
            print(f"PASS Git image activated by original key, operation {accepted['operationId']} native image ID matches, one record")
            delete = json.dumps(dict(confirmed=True, deleteVolumes=False, expectedUpdatedAt=deployed["updatedAt"])).encode()
            retired = request(app_path, token, delete, 202, method="DELETE", request_key=secrets.token_hex(16))
            wait(process, lambda: finish(retired), "Git worker removal")
            assert active_id not in docker("ps", "-aq", "--no-trunc").splitlines()
            assert docker("image", "inspect", "--format", "{{.Id}}", image) == receipt["imageId"]
            print(f"PASS application removed {retired['operationId']} without removing original Git image")
            subprocess.run([env["MB03_DOCKER"], "image", "rm", image], check=True, stdout=subprocess.DEVNULL)
            assert other.poll() is None and process.poll() is None
            print(f"PASS two authenticated Core processes Git={process.pid} Docker={other.pid}, "
                  "independent stores, separate TMPDIR and sessions, both conflict directions and retry")
            print(f"PASS AUTHENTICATED GIT BUILDKIT: {operation}; original 202 discarded, same receipt and one build")


if __name__ == "__main__":
    run(*(Path(argument).resolve(strict=True) for argument in sys.argv[1:4]), sys.argv[4])
