"""Fixed, non-interactive installation checks. Only identity expectations arrive on stdin."""
import hashlib
import json
import os
import posixpath
import re
import stat
import selectors
import subprocess
import time
import sys

LIMIT = 262144


def require(ok):
    if not ok:
        raise ValueError()


def unique(items):
    result = dict(items)
    require(len(result) == len(items))
    return result


def valid(path):
    require(isinstance(path, str) and path.startswith("/") and len(path) <= 4096)
    require(all(part not in ("", ".", "..") for part in path[1:].split("/")))
    require(all(ord(c) >= 32 and ord(c) != 127 for c in path))
    return path


def mount_boundaries():
    with open("/proc/self/mountinfo", "rb") as stream:
        raw = stream.read(LIMIT + 1)
    require(len(raw) <= LIMIT)
    def path(value):
        decoded = re.sub(r"\\([0-7]{3})", lambda m: chr(int(m[1], 8)), value)
        require(decoded.startswith("/") and not decoded.startswith("//") and posixpath.normpath(decoded) == decoded)
        return decoded

    rows = []
    for line in raw.decode().splitlines():
        fields = line.split()
        require(len(fields) >= 10 and "-" in fields[6:] and re.fullmatch(r"\d+:\d+", fields[2]))
        separator = fields.index("-", 6)
        require(separator + 3 < len(fields))
        namespace = fields[separator + 1] == "nsfs" and re.fullmatch(r"[a-z]+:\[[0-9]+\]", fields[3])
        # systemd-nspawn binds unlinked tmpfs files over proc entries.
        # Preserve that uncertainty for the whole device and the destination.
        origin = fields[3]
        if fields[separator + 1] == "tmpfs" and origin.endswith("//deleted"):
            source = path(origin[:-len("//deleted")]) + "//deleted"
        else:
            source = None if namespace else path(origin)
        rows.append((fields[2], source, path(fields[4])))
    require(any(point == "/" for _, _, point in rows))
    return sorted(rows, key=lambda row: (row[2], row[0], row[1] or ""))


def mounted_scope(rows, target):
    def inside(child, parent):
        return child == parent or child.startswith(parent.rstrip("/") + "/")

    if any(inside(point, target) for _, _, point in rows):
        return True
    parents = [row for row in rows if inside(target, row[2])]
    device, source, point = max(parents, key=lambda row: len(row[2]))
    if source is None or sum(row[2] == point for row in parents) != 1:
        return True
    if any(other == device and origin is not None and origin.endswith("//deleted") for other, origin, _ in rows):
        return True
    physical = posixpath.join(source, posixpath.relpath(target, point))
    return any(other == device and origin is not None and not inside(target, destination) and
               (inside(origin, physical) or inside(physical, origin)) for other, origin, destination in rows)


def fingerprint(info):
    return (info.st_dev, info.st_ino, info.st_mode, info.st_uid, info.st_gid,
            info.st_size, info.st_mtime_ns, info.st_ctime_ns)


def inspect(path, operation="stat", *, owner=None, limit=LIMIT):
    # Descend using directory handles. Never follow a symlink or enter a nested mount.
    parts = valid(path)[1:].split("/")
    flags = os.O_NOFOLLOW | os.O_CLOEXEC
    parent = os.open("/", os.O_PATH | os.O_DIRECTORY)
    try:
        cursor = ""
        for i, name in enumerate(parts):
            cursor += "/" + name
            require(cursor not in mounts)
            if i + 1 == len(parts):
                break
            fd = os.open(name, os.O_PATH | os.O_DIRECTORY | flags, dir_fd=parent)
            os.close(parent)
            parent = fd
        info = os.stat(name, dir_fd=parent, follow_symlinks=False)
        if operation == "ledger":
            return info  # lstat only, never open the database or follow its final link.
        if operation == "link":
            require(stat.S_ISLNK(info.st_mode))
            target = os.readlink(name, dir_fd=parent)
            require(fingerprint(os.stat(name, dir_fd=parent, follow_symlinks=False)) == fingerprint(info))
            return target
        require(not stat.S_ISLNK(info.st_mode))
        if operation == "stat":
            require(stat.S_ISDIR(info.st_mode) or stat.S_ISREG(info.st_mode))
            return info
        directory = operation in ("nonempty", "proxy-artifacts", "inbound-head", "instances", "database-control", "fixed-runtime", "fixed-runtime-state", "compose")
        require(stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode))
        if owner is not None:
            require(info.st_uid == owner and not info.st_mode & 0o022)
        if not directory:
            require(info.st_size <= limit)
        try:
            fd = os.open(name, os.O_RDONLY | os.O_NONBLOCK | flags | (os.O_DIRECTORY if directory else 0), dir_fd=parent)
        except FileNotFoundError as error:
            # A disappearing locator must never trigger fallback to the default roots.
            raise ValueError() from error
        try:
            require(fingerprint(os.fstat(fd)) == fingerprint(info))
            if directory:
                with os.scandir(fd) as entries:
                    if operation == "compose":
                        # Names and metadata only. The offline installer validates the ledger itself.
                        content = False
                        for entry in entries:
                            if entry.name == "stack-operations.json":
                                ledger = entry.stat(follow_symlinks=False)
                                if stat.S_ISREG(ledger.st_mode) and ledger.st_nlink == 1:
                                    continue
                            if entry.name in ("preview", "managed") and not inspect(path + "/" + entry.name, "nonempty"):
                                continue
                            content = True
                            break
                    elif operation == "proxy-artifacts":
                        # Keep the name-only checks in sync with ProxyPurgeEvidence.Scan.
                        expected = ("proxy-server.receipts" if path.endswith("/proxy/state") else
                                    "proxy-server.receipts.seal" if path.endswith("/proxy/config") else None)
                        content = any(
                            (e.name.startswith("proxy-server.receipts") and e.name != expected)
                            or e.name.startswith(("proxy-server.protected", "proxy-server.head", "proxy-tun-recovery.json",
                                               "mihomo-publication.protected", "active.yaml", ".apply-"))
                            or e.name in ("mihomo-runtime.json", "mihomo-version-probe.pending", "proxy-operations.json.new")
                            or e.name.endswith(".publication")
                            or (e.name.startswith("backup-") and e.name.endswith(".yaml"))
                            for e in entries)
                    elif operation == "inbound-head":
                        content = any(e.name.startswith("proxy-server.head") for e in entries)
                    elif operation == "fixed-runtime":
                        # The uninstaller alone acquires the exclusive lock.
                        content = [e.name for e in entries] != ["state"]
                        if not content:
                            try:
                                content = inspect(path + "/state", "fixed-runtime-state", owner=owner)
                            except FileNotFoundError as error:
                                raise ValueError() from error
                    elif operation == "fixed-runtime-state":
                        content = [e.name for e in entries] != ["instance.lock"]
                        if not content:
                            try:
                                lock = os.stat("instance.lock", dir_fd=fd, follow_symlinks=False)
                            except FileNotFoundError as error:
                                raise ValueError() from error
                            content = not (stat.S_ISREG(lock.st_mode) and lock.st_uid == owner and lock.st_nlink == 1
                                           and lock.st_size == 0 and stat.S_IMODE(lock.st_mode) == 0o600)
                    elif operation == "database-control":
                        content = False
                        for entry in entries:
                            if entry.name != "lock":
                                content = True
                                break
                            lock = entry.stat(follow_symlinks=False)
                            if not (stat.S_ISREG(lock.st_mode) and lock.st_uid == 0 and
                                    lock.st_nlink == 1 and lock.st_size == 0):
                                content = True
                                break
                    elif operation == "nonempty":
                        content = next(entries, None) is not None
                    else:
                        ids = []
                        for index, entry in enumerate(entries):
                            if index >= 256:
                                raise OverflowError()
                            if re.fullmatch(r"[0-9a-fA-F]{32}", entry.name):
                                ids.append(entry.name)
                        content = sorted(ids)
            else:
                with os.fdopen(fd, "rb", closefd=False) as stream:
                    content = stream.read(limit + 1)
                    require(len(content) == info.st_size)
            require(fingerprint(os.fstat(fd)) == fingerprint(info))
            require(fingerprint(os.stat(name, dir_fd=parent, follow_symlinks=False)) == fingerprint(info))
            return content
        except FileNotFoundError as error:
            raise ValueError() from error
        finally:
            os.close(fd)
    finally:
        os.close(parent)


def metadata(path, uid):
    value = json.loads(inspect(path, "read", owner=uid), object_pairs_hook=unique)
    require(type(value) is dict)
    return value


def roots(personal, uid):
    if personal:
        home = valid(os.environ["HOME"])
        state = os.environ.get("XDG_STATE_HOME") or home + "/.local/state"
        locator = state + "/relaxkonos-deployment/user-roots.json"
        defaults = {"Data": (os.environ.get("XDG_DATA_HOME") or home + "/.local/share") + "/relaxkonos",
                    "State": state + "/relaxkonos",
                    "Config": (os.environ.get("XDG_CONFIG_HOME") or home + "/.config") + "/relaxkonos",
                    "Cache": (os.environ.get("XDG_CACHE_HOME") or home + "/.cache") + "/relaxkonos"}
    else:
        locator = "/var/lib/relaxkonos-deployment-location/roots.json"
        defaults = {"Data": "/var/lib/relaxkonos", "Program": "/opt/relaxkonos"}
    try:
        doc = metadata(locator, uid)
    except FileNotFoundError:
        doc = {}
    return {role: valid(doc.get("installRoot" if role == "Program" else role.lower() + "Root", path))
            for role, path in defaults.items()}


def fact(kind, path):
    info = inspect(path)
    return {"kind": kind, "path": path, "volume": str(info.st_dev)}


def optional(function):
    try:
        return function()
    except (OSError, ValueError, TypeError, IndexError, KeyError):
        return None


def exists(path):
    try:
        inspect(path)
        return True
    except FileNotFoundError:
        return False


def process_identity(pid):
    require(re.fullmatch(r"[1-9][0-9]{0,8}", pid))
    base = "/proc/" + pid
    owner = os.stat(base, follow_symlinks=False).st_uid
    with open(base + "/stat", "rb") as stream:
        raw = stream.read(4096)
    # comm can contain spaces and parentheses. Field 22 is the start time.
    started = raw.rsplit(b") ", 1)[1].split()[19].decode("ascii")
    return owner, started, os.readlink(base + "/exe")


def user_process(kind, state, uid, binary):
    prefix = state + "/run/" + kind.lower()

    def token(suffix):
        path = prefix + suffix
        return inspect(path, "read", owner=uid, limit=64).decode("ascii").strip()

    pid, started = token(".pid"), token(".starttime")
    observed = process_identity(pid)
    require(observed == (uid, started, binary) and process_identity(pid) == observed)
    require(token(".pid") == pid and token(".starttime") == started)
    return True, True, True


def unit_status(unit):
    properties = "LoadState,ActiveState,MainPID,FragmentPath,DropInPaths,NeedDaemonReload"
    if unit.endswith(".timer"):
        properties += ",Unit"
    elif any(unit == "relaxkonos-" + worker + ".service" for _, worker, _ in SYSTEM_WORKERS):
        properties += ",ExecStart,User,Group"
    elif any(unit == "relaxkonos-" + job + ".service" for _, job, _ in OFFLINE_JOBS):
        properties += ",ExecStart"
    command = ["/usr/bin/systemctl", "--no-pager", "--no-ask-password", "show", "--all", "--property=" + properties, unit]
    with subprocess.Popen(command, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                          env={"LC_ALL": "C", "PATH": "/usr/bin:/bin"}) as child:
        try:
            deadline = time.monotonic() + 0.8
            data = bytearray()
            with selectors.DefaultSelector() as poll:
                poll.register(child.stdout, selectors.EVENT_READ)
                while True:
                    require(poll.select(max(0, deadline - time.monotonic())))
                    chunk = os.read(child.stdout.fileno(), 4096)
                    if not chunk:
                        break
                    data.extend(chunk)
                    require(len(data) <= 16384)
            require(child.wait(timeout=max(0, deadline - time.monotonic())) == 0)
            return unique([line.split("=", 1) for line in data.decode().splitlines()])
        except subprocess.TimeoutExpired:
            raise ValueError()
        finally:
            if child.poll() is None:
                child.kill()


def visible_smbd():
    # A standalone or still running, unlinked daemon need not have a unit.
    # Read task names only. Never expose process metadata through the preview.
    with open("/proc/self/mountinfo", "rb") as mounts:
        if any(re.search(rb"\bhidepid=(?!0\b|off\b)", line) for line in mounts if b" - proc " in line):
            return True
    for pid in os.listdir("/proc"):
        if not pid.isdecimal():
            continue
        try:
            with open("/proc/" + pid + "/comm", "rb") as task:
                if task.read(64).startswith(b"smbd"):
                    return True
        except (FileNotFoundError, ProcessLookupError):
            continue
    return False


def share_conflict():
    # Never import Samba tools into this read-only probe.
    state = unit_status("smbd.service")
    if (state["LoadState"] == "not-found" and state["ActiveState"] == "inactive"
            and state["MainPID"] == "0" and not exists("/usr/sbin/smbd") and not visible_smbd()):
        return False
    return None


# These units run the same binary as Core. Its path alone proves neither role.
SYSTEM_WORKERS = (
    ("ProxyExpiry", "proxy-expiry", b"# RelaxKonOS proxy credential expiry"),
    ("DockerWatch", "docker-watch", b"# RelaxKonOS offline Docker watch"),
    ("GuardianWatch", "guardian-watch", b"# RelaxKonOS offline Guardian watch"),
    ("TunnelWatch", "tunnel-watch", b"# RelaxKonOS offline FRPC watch"),
)


def worker_evidence(active):
    def observe(name, marker):
        unit = "relaxkonos-" + name + ".service"
        fragment = "/etc/systemd/system/" + unit
        binary = active + "/server/RelaxKonOS.Server"
        command = binary + " " + name + "-worker"
        status = unit_status(unit)
        require(status["LoadState"] == "loaded" and status["FragmentPath"] == fragment
                and not status["DropInPaths"] and status["NeedDaemonReload"] == "no")
        content = inspect(fragment, "read", owner=0, limit=16384)
        require(content.splitlines()[:1] == [marker])
        image = inspect(binary)
        require(stat.S_ISREG(image.st_mode) and image.st_uid == 0 and image.st_mode & 0o111 and not image.st_mode & 0o022)
        require(status["User"] == "relaxkonos-server" and status["Group"] == "relaxkonos-server")
        execution = status["ExecStart"]
        require(execution.startswith("{ path=" + binary + " ; argv[]=" + command + " ;")
                and execution.count("argv[]=") == 1)
        running = {"active": True, "inactive": False, "failed": False}[status["ActiveState"]]
        process = None
        if running:
            import pwd
            pid = status["MainPID"]
            process = process_identity(pid)
            require(0 < process[0] == pwd.getpwnam(status["User"]).pw_uid and process[2] == binary)
            require(os.path.samestat(image, os.stat("/proc/" + pid + "/exe")))
            with open("/proc/" + pid + "/cmdline", "rb") as args:
                require(args.read(8192) == os.fsencode(binary + "\0" + name + "-worker\0"))
            require(process_identity(pid) == process)
        else:
            require(status["MainPID"] == "0")
        return running, status, hashlib.sha256(content).digest(), fingerprint(image), process

    return {kind: optional(lambda: observe(name, marker)) for kind, name, marker in SYSTEM_WORKERS}


def system_service(unit, binary):
    status = unit_status(unit)
    if status["LoadState"] == "not-found":
        return False, None, None
    require(status["LoadState"] == "loaded")
    running = {"active": True, "inactive": False, "failed": False}.get(status["ActiveState"])
    associated = None
    if (status["FragmentPath"] == "/etc/systemd/system/" + unit and not status["DropInPaths"]
            and status["NeedDaemonReload"] == "no" and running):
        identity = optional(lambda: process_identity(status["MainPID"]))
        if identity and identity[2] == binary:
            associated = True
    return True, associated, running


OFFLINE_JOBS = (
    ("CertificateRenewal", "certificate-renewal", "certificate renewal"),
    ("PostgreSqlSchedule", "postgresql-backup", "PostgreSQL backup"),
    ("SubscriptionRefresh", "subscription-refresh", "subscription refresh"),
)


def scheduled_jobs(active):
    def observe(job, marker):
        base = "relaxkonos-" + job
        binary = active + "/server/RelaxKonOS.Server"
        for suffix in (".timer", ".service"):
            name = base + suffix
            unit = unit_status(name)
            fragment = "/etc/systemd/system/" + name
            if (unit["LoadState"] != "loaded" or unit["FragmentPath"] != fragment
                    or unit["DropInPaths"] or unit["NeedDaemonReload"] != "no"):
                return False, None
            header = inspect(fragment, "read", owner=0, limit=16384).splitlines()[:1]
            if header != [("# RelaxKonOS offline " + marker).encode()]:
                return False, None
            if suffix == ".timer":
                if unit["Unit"] != base + ".service":
                    return False, None
                running = {"active": True, "inactive": False, "failed": False}.get(unit["ActiveState"])
            elif (unit["ActiveState"] not in ("inactive", "failed") or unit["MainPID"] != "0"
                  or not unit["ExecStart"].startswith("{ path=" + binary + " ;")
                  or "argv[]=" + binary + " " + job + "-once ;" not in unit["ExecStart"]):
                return False, None
        return True, running

    jobs = []
    for kind, job, marker in OFFLINE_JOBS:
        owned, running = optional(lambda: observe(job, marker)) or (None, None)
        jobs.append(dict(kind=kind, installed=True if owned else None, associated=True if owned else None,
                         running=running, blocked=None if owned is None else not owned))
    return jobs


def integrations(personal, state, active, uid, data):
    services = [("Server", "server", active + "/server/RelaxKonOS.Server"),
                ("Guardian", "guardian", (data + "/guardian/program") + "/RelaxKonOS.Guardian.Agent")]
    if not personal:
        services.append(("Helper", "privileged-helper", "/usr/local/lib/relaxkonos/privileged-helper/RelaxKonOS.PrivilegedHelper"))
    result = []
    for kind, name, binary in services:
        if personal:
            run_root = data + "/guardian" if kind == "Guardian" else state
            row = optional(lambda: user_process(kind, run_root, uid, binary))
        else:
            row = optional(lambda: system_service("relaxkonos-" + name + ".service", binary))
        installed, associated, running = row or (None, None, None)
        result.append(dict(kind=kind, installed=installed, associated=associated, running=running))
    return result


def main():
    global mounts
    table = mount_boundaries()
    mounts = {point for _, _, point in table}
    request = json.load(sys.stdin)
    personal = request["mode"] == "LinuxUser"
    require(personal or request["mode"] == "LinuxSystem")
    uid = os.geteuid() if personal else 0
    require(not personal or uid != 0)
    locations = roots(personal, uid)
    data = locations["Data"]
    state = locations.get("State", data)
    record = state + "/install-state.json"
    doc = metadata(record, uid)
    version = request["version"]
    require(re.fullmatch(r"[0-9A-Za-z][0-9A-Za-z._-]{0,63}", version))
    require(type(doc["schemaVersion"]) is int and doc["schemaVersion"] == (1 if personal else 2)
            and doc["installed"] is True)
    require(not personal or doc["installRoot"] == data)
    require(doc["mode"] == ("user" if personal else "linuxSystem"))
    require(doc["installationId"] == request["id"] and doc["version"] == version)
    for role, path in locations.items():
        require(doc["installRoot" if role == "Program" else role.lower() + "Root"] == path)
    require(all(stat.S_ISDIR(inspect(path).st_mode) for path in locations.values()))
    root_facts = [fact(k, v) for k, v in locations.items()]
    # Removal can traverse mounts even when no known resource refers to them.
    # Report only affected roles. Never resolve, list or return the mount paths.
    scopes = dict(locations)
    if personal:
        del scopes["Data"]
        scopes.update(UserServer=data + "/server", UserBin=data + "/bin",
                      UserGuardian=data + "/guardian", UserGuardianProgram=data + "/guardian/program")
    mounted = {role for role, root in scopes.items() if mounted_scope(table, root)}
    # System removal also checks the helper and Guardian before stopping services, even on retain.
    if not personal and any(mounted_scope(table, path) for path in ("/usr/local/lib/relaxkonos", data + "/guardian")):
        mounted.add("Program")
    program = data + "/server" if personal else locations["Program"]
    current = program + "/current"
    pointer = inspect(current, "link")
    require(pointer == "versions/" + version)
    active = program + "/" + pointer
    engine = active + ("/user/relaxkon" if personal else "/deployment/bootstrap/uninstall-relaxkonos.sh")

    def digest():
        try:
            content = inspect(engine, "read")
            if personal and not inspect(engine).st_mode & 0o111:
                return ""
            return hashlib.sha256(content).hexdigest()
        except FileNotFoundError:
            return ""

    def manifest():
        # Both Linux engines refuse any stale database recovery entry while
        # installed, including a broken link. Never open it or expose its path.
        try:
            inspect(state + "/.purge-sqlite", "ledger")
            return False
        except FileNotFoundError:
            pass
        if not personal:
            # System roots are checked against the install record in main().
            return True
        try:
            manifest_doc = metadata(state + "/install-manifest.json", uid)
        except FileNotFoundError:
            return False
        expected = dict(programRoot=program, configurationRoot=locations["Config"],
                        databaseRoot=state + "/server", secretsRoot=locations["Config"] + "/secrets",
                        logsRoot=state + "/logs", cacheRoot=locations["Cache"], stateRoot=state)
        return (type(manifest_doc.get("schemaVersion")) is int and manifest_doc["schemaVersion"] == 1
                and manifest_doc.get("mode") == "user" and manifest_doc.get("installationId") == doc["installationId"]
                and manifest_doc.get("version") == version
                and all(manifest_doc.get(key) == value for key, value in expected.items()))

    def proxy_server_registered():
        if personal:
            return None
        unit = "relaxkonos-sing-box.service"
        state = unit_status(unit)
        return (state["LoadState"] != "not-found" or state["ActiveState"] != "inactive"
                or state["MainPID"] != "0" or state["FragmentPath"] != ""
                or exists("/etc/systemd/system/" + unit))

    workers = {} if personal else worker_evidence(active)
    jobs = [] if personal else scheduled_jobs(active)

    def offline_job_blocked():
        if personal:
            return None
        if (any(job["blocked"] for job in jobs) or exists("/etc/relaxkonos/subscription-refresh.json")
                or exists("/run/relaxkonos-inbound-checkpoint.sock")):
            return True
        # Keep private server.env and systemd Environment out of remote discovery.
        for unit in ("relaxkonos-server.service", "relaxkonos-proxy-expiry.service"):
            status = unit_status(unit)
            if status["DropInPaths"] or status["NeedDaemonReload"] != "no":
                return True
        require(all(job["blocked"] is False for job in jobs))
        root = "/var/lib/relaxkonos/postgresql-control"
        try:
            directory = inspect(root)
            require(stat.S_ISDIR(directory.st_mode) and directory.st_uid == 0 and not directory.st_mode & 0o022)
            pg = json.loads(inspect(root + "/state.json", "read", owner=0, limit=2097152), object_pairs_hook=unique)
        except FileNotFoundError:
            return False
        grant = pg["BackupSchedule"]
        return pg["Pending"] is not None or (grant is not None and grant["Enabled"] is not False)

    def guardian_busy(name):
        directory = data + "/guardian/state/" if personal else data + "/guardian/"
        try:
            content = inspect(directory + name, "read", owner=uid, limit=16777216)
        except FileNotFoundError:
            content = None
        tasks = [] if content is None else json.loads(content, object_pairs_hook=unique)
        require(isinstance(tasks, list))
        if name == "workloads.json":
            return bool(tasks)
        if any(t["state"] not in ("cancelled", "succeeded", "failed", "timedOut", "interrupted") for t in tasks):
            return True
        present = 0
        for file in ("script-claims.db", "script-claims.key"):
            try:
                require(stat.S_ISREG(inspect(directory + file).st_mode))
                present += 1
            except FileNotFoundError:
                pass
        require(present == 2 or present == 0 and content is None)
        return False

    def cleanup_pending():
        for root in (state, state + "/server"):
            try:
                inspect(root + "/deployment/pending-transaction.json")
                return True
            except FileNotFoundError:
                pass
        return False

    def data_blocked():
        for name in ("proxy/state", "proxy/config", "proxy/state/inbound", "proxy/config/inbound"):
            try:
                if inspect(state + "/" + name, "proxy-artifacts"):
                    return True
            except FileNotFoundError:
                pass
        paired = 0
        for name in ("proxy/state/proxy-server.receipts", "proxy/config/proxy-server.receipts.seal"):
            try:
                entry = inspect(state + "/" + name, "ledger")
                if not stat.S_ISREG(entry.st_mode) or entry.st_nlink != 1:
                    return True
                paired += 1
            except FileNotFoundError:
                pass
        if paired == 1:
            return True
        if not personal:
            try:
                if inspect("/etc/relaxkonos/proxy", "inbound-head"):
                    return True
            except FileNotFoundError:
                pass
        for name in ("server/managed-certificates", "webserver/nginx",
                     "server/application-deployments", "server/backup-recovery",
                     "server/tunnels/frp", "server/tunnels/recovery", "server/runtimes/frp/frps",
                     "privileged-runtimes/frp", "runtimes/frp", "proxy/config/profiles"):
            try:
                if inspect(state + "/" + name, "nonempty"):
                    return True
            except FileNotFoundError:
                pass
        for name in ("docker-compose", "compose"):
            try:
                if inspect(state + "/" + name, "compose"):
                    return True
            except FileNotFoundError:
                pass
        roots = [state, state + "/server"]
        names = ["deployment/pending-transaction.json", "tunnels/frpc-publication.journal.json", "databases"]
        if personal:
            roots.extend([locations["Config"], locations["Cache"]])
            names.extend(["managed-mihomo", "proxy/engines/mihomo", "proxy/state/mihomo-runtime.json"])
        else:
            names.extend(["proxy-server", "mysql",
                          "proxy/state/proxy-server.protected", "proxy/state/proxy-server.protected.staged"])
        for root in roots:
            if not personal:
                for name in ("postgresql-control", "mysql-control"):
                    try:
                        if inspect(root + "/" + name, "database-control", owner=0):
                            return True
                    except FileNotFoundError:
                        pass
            for name in names:
                try:
                    if name == "proxy-server" and root == state == "/var/lib/relaxkonos":
                        if inspect(root + "/" + name, "fixed-runtime", owner=0):
                            return True
                        continue
                    inspect(root + "/" + name)
                    return True
                except FileNotFoundError:
                    pass
        for suffix in ("", "-wal", "-shm", "-journal"):
            try:
                entry = inspect(state + "/server/relaxkonos.db" + suffix, "ledger")
                if not stat.S_ISREG(entry.st_mode):
                    return True
            except FileNotFoundError:
                if not suffix:
                    return True
        return False

    def nested_mihomo():
        for root in (data, data + "/server"):
            for name in ("managed-mihomo", "proxy/engines/mihomo", "proxy/state/mihomo-runtime.json"):
                try:
                    inspect(root + "/" + name)
                    return True
                except FileNotFoundError:
                    pass
        return False

    def deployment_files():
        def present(path, directory=False):
            try:
                info = inspect(path)
            except FileNotFoundError:
                return False
            require(stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode))
            return True

        pam = "/etc/pam.d/relaxkonos"
        marker = b"# Managed by RelaxKonOS PAM authentication service."
        found = optional(lambda: present(pam))
        managed = optional(lambda: marker in inspect(pam, "read").split(b"\n")) if found else None
        def file(path):
            return optional(lambda: present(path))

        return dict(server=file("/etc/relaxkonos/server.env"),
                    guardian=file("/etc/relaxkonos/guardian.env"),
                    helper=file("/etc/relaxkonos/privileged-helper.json"),
                    tools=optional(lambda: present("/usr/local/lib/relaxkonos", True)),
                    policy=file("/etc/sudoers.d/relaxkonos-helpers"),
                    pam=found, pamManaged=managed, retained=file(data + "/deployment/server.env"))

    engine_hash = optional(digest)
    resources = []
    unverified = set()
    truncated = False

    def add(kind, path, directory=False):
        nonlocal truncated
        if len(resources) >= 256:
            truncated = True
            unverified.add(kind)
            return
        try:
            info = inspect(path)
            if directory:
                require(stat.S_ISDIR(info.st_mode))
            elif kind == "PlatformDatabase" or path.endswith("/script-claims.key"):
                require(stat.S_ISREG(info.st_mode))
            resources.append(dict(kind=kind, path=path, volume=str(info.st_dev)))
        except FileNotFoundError:
            pass
        except (OSError, ValueError):
            unverified.add(kind)

    add("Program", active)
    add("PlatformDatabase", state + "/server/relaxkonos.db")
    add("PlatformDatabase", state + "/server/event-alerts.db")
    guardian_state = data + ("/guardian/state" if personal else "/guardian")
    for database in ("workload-events.db", "script-claims.db", "workload-runs.db"):
        add("PlatformDatabase", guardian_state + "/" + database)
    add("Credentials", guardian_state + "/script-claims.key")
    add("Credentials", state + "/server/database-secrets")
    if personal:
        add("Credentials", locations["Config"] + "/secrets")
        add("Program", data + "/bin")
        add("Program", data + "/guardian/program")
        add("Credentials", data + "/guardian/ipc.secret")
        add("Audit", data + "/guardian/state/audit.jsonl")
        add("Cache", locations["Cache"])
        add("Certificate", state + "/server/managed-certificates", True)
        add("Audit", state + "/logs")
        add("Audit", state + "/server/security-audit.db")
    else:
        add("Program", data + "/guardian/program")
        add("Audit", data + "/guardian/audit.jsonl")
        add("Deployment", data + "/docker-compose")
        add("Frp", "/var/lib/relaxkonos-components/frp")
        add("Proxy", "/var/lib/relaxkonos/proxy")
        add("Audit", data + "/server/security-audit.db")
        add("Audit", "/var/log/relaxkonos/runtime")
        add("Certificate", data + "/server/certificates/bootstrap.pfx")
        add("Certificate", data + "/server/managed-certificates")
        add("Certificate", "/var/lib/relaxkonos/certificates")
        add("Proxy", "/etc/relaxkonos/proxy")
        for base in sorted({data, "/var/lib/relaxkonos"}):
            for kind, subdir in (("PostgreSql", "/databases"), ("DatabaseBackup", "/postgresql-control/backups"),
                                 ("MySql", "/mysql"), ("DatabaseBackup", "/mysql-control/backups")):
                parent = base + subdir
                try:
                    instances = inspect(parent, "instances")
                except FileNotFoundError:
                    continue
                except (OSError, ValueError, OverflowError) as error:
                    truncated |= isinstance(error, OverflowError)
                    unverified.add(kind)
                    if kind == "MySql":
                        unverified.add("Certificate")
                    continue
                for instance in instances:
                    if len(resources) >= 256:
                        truncated = True
                        unverified.add(kind)
                        if kind == "MySql":
                            unverified.add("Certificate")
                        break
                    folder = parent + "/" + instance
                    add(kind, folder if kind == "DatabaseBackup" else folder + "/data", True)
                    if kind == "MySql":
                        add("Certificate", folder + "/remote-tls", True)

    def leftovers():
        proxy = "/var/lib/relaxkonos/proxy"
        return (exists("/var/lib/relaxkonos/managed-mihomo") or exists(proxy + "/state/mihomo-runtime.json")
                or exists(proxy + "/engines/mihomo"))

    def cleanup():
        path = active + "/server/RelaxKonOS.Server"
        return exists(path) and stat.S_ISREG(inspect(path).st_mode) and os.access(path, os.X_OK, follow_symlinks=False)

    shares = None if personal else optional(share_conflict)
    output = dict(programShareConflict=shares, dataShareConflict=shares, mode=request["mode"], id=doc["installationId"], version=version, roots=root_facts,
                  mounted=sorted(mounted), integrations=integrations(personal, state, active, uid, data),
                  proxyServerRegistered=optional(proxy_server_registered), offlineJobBlocked=optional(offline_job_blocked),
                  cleanupPending=None if personal else optional(cleanup_pending),
                  guardianWorkloads=optional(lambda: guardian_busy("workloads.json")),
                  guardianScriptsBusy=optional(lambda: guardian_busy("scripts.json")), dataBlocked=optional(data_blocked),
                  nestedMihomo=None if personal else optional(nested_mihomo),
                  unverified=sorted(unverified), truncated=truncated,
                  deployment=None if personal else deployment_files(), windowsConfiguration=None,
                  resources=resources, payload=True, junction="None", engine=engine_hash, cleanup=None if personal else optional(cleanup),
                  manifest=optional(manifest), remnants=None if personal else optional(leftovers))
    require(table == mount_boundaries() and roots(personal, uid) == locations and metadata(record, uid) == doc)
    require(inspect(current, "link") == pointer and optional(digest) == engine_hash)
    require(root_facts == [fact(k, v) for k, v in locations.items()])
    if not personal:
        require(workers == worker_evidence(active) and jobs == scheduled_jobs(active))
        for kind, sample in workers.items():
            verified = True if sample else None
            output["integrations"].append(dict(kind=kind, installed=verified, associated=verified,
                                               running=sample[0] if sample else None))
        output["integrations"].extend({k: v for k, v in job.items() if k != "blocked"} for job in jobs)
    require(output["offlineJobBlocked"] == optional(offline_job_blocked))
    require(output["proxyServerRegistered"] == optional(proxy_server_registered))
    require(output["guardianWorkloads"] == optional(lambda: guardian_busy("workloads.json")) and
            output["guardianScriptsBusy"] == optional(lambda: guardian_busy("scripts.json")) and
            output["dataBlocked"] == optional(data_blocked))
    require(output["manifest"] == optional(manifest))
    if not personal:
        require(shares == optional(share_conflict))
        require(output["cleanupPending"] == optional(cleanup_pending))
        require(output["nestedMihomo"] == optional(nested_mihomo))
        require(output["deployment"] == deployment_files())
    print(json.dumps(output, ensure_ascii=True, separators=(",", ":")))


if __name__ == "__main__":
    try:
        main()
    except Exception:
        sys.exit(1)
