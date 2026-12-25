#!/usr/bin/env bash
set -euo pipefail

INSTALL_ROOT=/opt/relaxkonos
DATA_ROOT=/var/lib/relaxkonos
REMOVE_DATA=false
REMOVE_COMPONENTS=
components_seen=false
KEEP_GUARDIAN=false
NON_INTERACTIVE=false
EXPECTED_INSTALLATION_ID=
ORIGINAL_ARGUMENTS=("$@")

usage() {
  echo 'usage: uninstall-relaxkonos.sh [--install-root PATH] [--data-root PATH] [--remove-components LIST] [--remove-data] [--keep-guardian] [--expected-installation-id rki-...] [--non-interactive]' >&2
  exit 64
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --install-root) INSTALL_ROOT="${2:-}"; shift 2 ;;
    --data-root) DATA_ROOT="${2:-}"; shift 2 ;;
    --remove-components)
      [[ $components_seen == false && ${2:-} =~ ^[a-z]+(,[a-z]+)*$ ]] || usage
      components_seen=true
      REMOVE_COMPONENTS="$2"; shift 2 ;;
    --remove-data) REMOVE_DATA=true; shift ;;
    --keep-guardian) KEEP_GUARDIAN=true; shift ;;
    --expected-installation-id) EXPECTED_INSTALLATION_ID="${2:-}"; shift 2 ;;
    --non-interactive) NON_INTERACTIVE=true; shift ;;
    -h|--help) usage ;;
    *) usage ;;
  esac
done

IFS=, read -ra requested_components <<< "$REMOVE_COMPONENTS"
declare -A selected_components=()
for component in "${requested_components[@]}"; do
  case "$component" in smb|nginx|frp|mihomo) ;; *) echo 'Invalid component selection.' >&2; exit 64 ;; esac
  [[ ! ${selected_components[$component]+present} ]] || { echo 'Duplicate component.' >&2; exit 64; }
  selected_components[$component]=1
done
[[ "$REMOVE_COMPONENTS" != *, ]] || { echo 'Invalid component selection.' >&2; exit 64; }
REMOVE_COMPONENTS=
for component in smb nginx frp mihomo; do
  if [[ ${selected_components[$component]+present} ]]; then REMOVE_COMPONENTS="${REMOVE_COMPONENTS:+$REMOVE_COMPONENTS,}$component"; fi
done
[[ "$INSTALL_ROOT" == /* && "$INSTALL_ROOT" != / && "$DATA_ROOT" == /* && "$DATA_ROOT" != / ]] || {
  echo 'Install and data paths must be absolute, non-root paths.' >&2
  exit 64
}
if [[ $EUID -ne 0 ]]; then
  exec sudo -- bash "$0" "${ORIGINAL_ARGUMENTS[@]}"
fi

# The launcher also serializes its own requests. Direct invocations must
# exclude other system bootstrap engines, including those using custom roots.
exec {deployment_lock}>>/run/relaxkonos-bootstrap.lock
flock -n "$deployment_lock" || { echo 'System deployment lock unavailable.' >&2; exit 66; }

INSTALL_ROOT="$(realpath -m -- "$INSTALL_ROOT")"
DATA_ROOT="$(realpath -m -- "$DATA_ROOT")"
[[ "$INSTALL_ROOT" != "$DATA_ROOT" && "$INSTALL_ROOT" != "$DATA_ROOT"/* && "$DATA_ROOT" != "$INSTALL_ROOT"/* ]] || { echo 'Install and data paths must not overlap.' >&2; exit 64; }

state_file="$DATA_ROOT/install-state.json"
removal_revision=
# Only an active system installation can own the units below.

# Compare both roots, the active payload and every managed unit before stopping anything.
check_removal() {
  local observed
  observed=$(python3 -I - "$INSTALL_ROOT" "$DATA_ROOT" "$EXPECTED_INSTALLATION_ID" "$REMOVE_DATA" "$KEEP_GUARDIAN" "$REMOVE_COMPONENTS" "${1:-verify}" "$removal_revision" <<'PY'
import hashlib, json, os, re, stat, subprocess, sys
program, data, expected, purge, keep, selected, phase, previous = sys.argv[1:]
def require(ok, message="Installation identity or ownership could not be verified.", code=65):
    if not ok:
        sys.exit(fail(message, code))
def fail(message, code):
    print(message, file=sys.stderr)
    return code
def unique(pairs):
    value = dict(pairs)
    require(len(pairs) == len(value))
    return value
def read(path):
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, encoding="utf-8") as stream:
        st = os.fstat(fd)
        require(stat.S_ISREG(st.st_mode) and st.st_uid == 0 and not st.st_mode & 0o022 and st.st_size <= 16777216)
        return json.load(stream, object_pairs_hook=unique)
def guard(condition):
    require(condition, "Unresolved transaction, workload, mount or retained component dependency.", 66)
try:
    for path in (program, data, program+"/versions"):
        st = os.lstat(path)
        require(path != "/" and stat.S_ISDIR(st.st_mode) and st.st_uid == 0 and not st.st_mode & 0o022)
    # Bind stable identities only. Logs, live database contents and unit state
    # legitimately change during shutdown and are checked separately.
    def revision():
        evidence = [program, data, purge, keep, selected]
        for path in sorted(paths):
            try:
                info = os.lstat(path)
            except FileNotFoundError:
                evidence.append([path, None])
                continue
            identity = [path, info.st_dev, info.st_ino, info.st_mode, info.st_uid, info.st_gid]
            if not stat.S_ISDIR(info.st_mode):
                identity.extend([info.st_size, info.st_mtime_ns, info.st_ctime_ns])
            evidence.append(identity)
        return hashlib.sha256(json.dumps(evidence, separators=(",",":")).encode()).hexdigest()
    paths = {program, program+"/versions", program+"/current", data, data+"/server",
             data+"/install-state.json", data+"/guardian", "/usr/local/lib/relaxkonos",
             "/etc/relaxkonos/server.env", "/etc/relaxkonos/guardian.env",
             "/etc/relaxkonos/privileged-helper.json"}
    for unit in ("server", "proxy-expiry", "guardian", "privileged-helper",
                 "certificate-renewal", "postgresql-backup", "subscription-refresh"):
        paths.add("/etc/systemd/system/relaxkonos-"+unit+".service")
    for job in ("certificate-renewal", "postgresql-backup", "subscription-refresh"):
        paths.add("/etc/systemd/system/relaxkonos-"+job+".timer")
    record = read(data+"/install-state.json")
    require(record["schemaVersion"] == 2 and record["installed"] is True and record["mode"] == "linuxSystem")
    require(record["installRoot"] == program and record["dataRoot"] == data)
    if purge != "true":
        import base64, uuid
        with open("/etc/relaxkonos/server.env", encoding="utf-8") as env:
            items = [line.rstrip("\n").split("=", 1) for line in env if "=" in line]
        keys = unique(items)
        guard(len(base64.b64decode(keys["Jwt__Secret"], validate=True)) >= 32)
        guard(len(base64.b64decode(keys["Observability__AuditHmacKey"], validate=True)) >= 32)
        guard(uuid.UUID(keys["Observability__InstanceId"]).int != 0)
    require(re.fullmatch(r"rki-[0-9a-f]{32}", record["installationId"]) and (not expected or expected == record["installationId"]))
    # The installed maintenance host has no complete SMB ownership and physical
    # reference provider. Do not stop any unit for a cleanup it cannot verify.
    require("smb" not in selected.split(","), "deployment.smb_references_unknown", 66)
    version = record["version"]
    require(re.fullmatch(r"[0-9A-Za-z][0-9A-Za-z._-]{0,63}", version))
    require(os.readlink(program+"/current") == "versions/"+version)
    active = program+"/versions/"+version
    require(os.path.realpath(active) == active)
    paths.update([active, active+"/server", active+"/server/RelaxKonOS.Server",
                  active+"/server/RelaxKonOS.Server.dll", data+"/guardian/program/RelaxKonOS.Guardian.Agent",
                  "/usr/local/lib/relaxkonos/privileged-helper/RelaxKonOS.PrivilegedHelper"])
    observed = revision()
    guard(record == read(data+"/install-state.json"))
    require(not previous or observed == previous, "Deployment changed since uninstall review.", 66)
    for unit, binary in (("server", active+"/server/RelaxKonOS.Server"),
                         ("proxy-expiry", active+"/server/RelaxKonOS.Server"),
                         ("guardian", data+"/guardian/program/RelaxKonOS.Guardian.Agent"),
                         ("privileged-helper", "/usr/local/lib/relaxkonos/privileged-helper/RelaxKonOS.PrivilegedHelper")):
        name = "relaxkonos-"+unit+".service"
        fragment = "/etc/systemd/system/"+name
        actual = subprocess.check_output(["systemctl", "show", name, "-p", "FragmentPath", "--value"], text=True).strip()
        if unit == "guardian" and record["guardianEnabled"] is False and not actual:
            require(not os.path.lexists(fragment))
            continue
        require(actual == fragment and not os.path.islink(fragment) and os.path.isfile(binary))
        for key, value in (("DropInPaths", ""), ("NeedDaemonReload", "no")):
            guard(subprocess.check_output(["systemctl","show",name,"-p",key,"--value"], text=True).strip() == value)
        execution = subprocess.check_output(["systemctl","show",name,"-p","ExecStart","--value"], text=True)
        require(execution.startswith("{ path="+binary+" ;"))
        if unit == "proxy-expiry":
            require("argv[]="+binary+" proxy-expiry-worker ;" in execution)
        if unit == "guardian":
            guard(record["guardianEnabled"] is True)
    for job, marker in (("certificate-renewal", "certificate renewal"), ("postgresql-backup", "PostgreSQL backup"),
                        ("subscription-refresh", "subscription refresh")):
        for suffix in ("timer", "service"):
            name = f"relaxkonos-{job}." + suffix
            fragment = "/etc/systemd/system/"+name
            def prop(key):
                return subprocess.check_output(["systemctl", "show", name, "-p", key, "--value"], text=True).strip()
            require(prop("FragmentPath") == fragment and not os.path.islink(fragment) and not prop("DropInPaths"))
            guard(prop("NeedDaemonReload") == "no")
            st = os.lstat(fragment)
            require(stat.S_ISREG(st.st_mode) and st.st_uid == 0 and not st.st_mode & 0o022)
            with open(fragment, encoding="utf-8") as unit_file:
                require(unit_file.readline().strip() == f"# RelaxKonOS offline {marker}")
            if suffix == "timer":
                require(prop("Unit") == f"relaxkonos-{job}.service")
            else:
                binary = active+"/server/RelaxKonOS.Server"
                execution = prop("ExecStart")
                require(execution.startswith("{ path="+binary+" ;") and "argv[]="+binary+f" {job}-once ;" in execution)
                guard(prop("ActiveState") in ("inactive","failed"))
    # Keep Helper available to resume a partially detached FRP bundle.
    if "frp" not in selected.split(","):
        guard(not os.path.lexists("/var/lib/relaxkonos-components/frp-removal.json"))
    # Stop granting scheduled downloads before removing the executor. Never remove operator policy.
    guard(not os.path.lexists("/etc/relaxkonos/subscription-refresh.json"))
    # Even a stopped service could start again without the Server's credential expiry worker.
    service = "relaxkonos-sing-box.service"
    fields = subprocess.check_output(["/usr/bin/systemctl", "show", service,
        "--property=LoadState,ActiveState,MainPID,FragmentPath"], text=True)
    status = unique([line.split("=", 1) for line in fields.splitlines()])
    require(status == {"LoadState":"not-found", "ActiveState":"inactive", "MainPID":"0", "FragmentPath":""}
            and not os.path.lexists("/etc/systemd/system/"+service),
            "Resolve the managed sing-box service registration before uninstalling its credential expiry worker.", 66)
    # The primary PostgreSQL ledger is outside a custom Server data root.
    # Additional instances cannot grant scheduled backup authority.
    pg_root = "/var/lib/relaxkonos/postgresql-control"
    if os.path.lexists(pg_root):
        owner = os.lstat(pg_root)
        guard(stat.S_ISDIR(owner.st_mode) and owner.st_uid == 0 and not owner.st_mode & 0o022)
        path = pg_root + "/state.json"
        if os.path.lexists(path):
            pg = read(path)
            guard(isinstance(pg, dict) and pg["Pending"] is None)
            schedule = pg["BackupSchedule"]
            require(schedule is None or isinstance(schedule, dict) and schedule["Enabled"] is False,
                    "Revoke the PostgreSQL backup schedule before removing its executor.", 66)
    marker = "/etc/relaxkonos/guardian.detached"
    guardian = data+"/guardian"
    import tempfile
    if record["guardianEnabled"] or os.path.lexists(guardian+"/program"):
        def trusted(path, directory=False):
            st = os.lstat(path)
            guard((stat.S_ISDIR if directory else stat.S_ISREG)(st.st_mode) and st.st_uid == 0
                  and not st.st_mode & 0o022 and (directory or st.st_nlink == 1))
        def sha(path):
            trusted(path)
            result = hashlib.sha256()
            with open(path,"rb") as stream:
                for chunk in iter(lambda: stream.read(1048576), b""):
                    result.update(chunk)
            return result.hexdigest()
        def digest(directory):
            trusted(directory,True)
            entries = []
            for base, folders, files in os.walk(directory, onerror=lambda _: guard(False)):
                for folder in folders:
                    trusted(base+"/"+folder,True)
                for filename in files:
                    path = base+"/"+filename
                    entries.append([os.path.relpath(path,directory),sha(path)])
            return hashlib.sha256(json.dumps(sorted(entries),separators=(",",":")).encode()).hexdigest()
        trusted(guardian,True)
        guard(os.lstat(guardian).st_mode & 0o777 == 0o700)
        image = digest(guardian+"/program")
        trusted(guardian+"/program.sha256")
        with open(guardian+"/program.sha256") as f:
            guard(image == f.read().strip())
        if record["guardianEnabled"]:
            guard(image == digest(active+"/guardian"))
    if keep != "true":
        guard(not os.path.lexists(marker))
    else:
        guard(record["guardianEnabled"] is True and record["autoStart"] is True and not selected)
        unit = "relaxkonos-guardian.service"
        binary = guardian+"/program/RelaxKonOS.Guardian.Agent"
        def prop(key):
            return subprocess.check_output(["systemctl","show",unit,"-p",key,"--value"],text=True).strip()
        pid = prop("MainPID")
        guard(pid.isdigit() and int(pid)>1 and os.path.samefile("/proc/"+pid+"/exe",binary))
        guard(prop("ActiveState") == "active" and prop("UnitFileState") == "enabled" and
              not prop("DropInPaths") and prop("NeedDaemonReload") == "no" and
              prop("WorkingDirectory") in ("","/") and prop("User") in ("","root"))
        env = "/etc/relaxkonos/guardian.env"
        config = dict(program=program, data=data, listen=record["listenUrl"], digest=image,
                      unit=sha("/etc/systemd/system/"+unit), env=sha(env))
        trusted(guardian+"/registration.sha256")
        with open(guardian+"/registration.sha256") as f:
            guard(f.read().splitlines() == [config["env"], config["unit"]])
        guard(os.lstat(env).st_mode & 0o777 == 0o600)
        with open(env) as f:
            values = unique([line.rstrip("\n").split("=",1) for line in f])
        guard(values["RELAXKONOS_GUARDIAN_DATA_DIR"] == guardian)
        guard(values["RELAXKONOS_GUARDIAN_PIPE"] == "relaxkonos-guardian" and
              values["RELAXKONOS_GUARDIAN_SERVER_SERVICE"] == "relaxkonos-server.service")
        guard(subprocess.run([active+"/server/RelaxKonOS.Server","guardian-health","--environment-file",
                              "/etc/relaxkonos/server.env"],stdout=subprocess.DEVNULL,timeout=15).returncode == 0)
        guard(prop("MainPID") == pid)
        if os.path.lexists(marker):
            guard(read(marker) == config)
    if os.path.lexists(guardian):
        guard(stat.S_ISDIR(os.lstat(guardian).st_mode))
        for name in ("workloads.json","scripts.json"):
            try:
                tasks = read(guardian+"/"+name)
            except FileNotFoundError:
                continue
            guard(isinstance(tasks, list))
            if name == "workloads.json" and keep == "true":
                excluded = [program, data, "/usr/local/lib/relaxkonos", "/etc/relaxkonos", "/run/relaxkonos"]
                for task in tasks:
                    exe, cwd, args = task["executablePath"], task["workingDirectory"], task["arguments"]
                    guard(os.path.isabs(exe) and os.path.isfile(exe) and os.path.isabs(cwd) and os.path.isdir(cwd))
                    guard(isinstance(args,list))
                    for value in [exe,cwd,*args]:
                        guard(isinstance(value,str) and not any(root in value for root in excluded))
                        candidate = value.partition("=")[2] if value.startswith("-") and "=" in value else value
                        resolved = os.path.realpath(os.path.join(cwd,candidate))
                        guard(not any(resolved == root or resolved.startswith(root+"/") for root in excluded))
            elif name == "workloads.json":
                guard(not tasks)
            else:
                guard(all(t["state"] in ("cancelled","succeeded","failed","timedOut","interrupted") for t in tasks))
    targets = [program, "/usr/local/lib/relaxkonos", guardian]
    if selected or purge == "true":
        import pwd
        account = subprocess.check_output(["systemctl","show","relaxkonos-server.service","-p","User","--value"],
                                          text=True).strip()
        owner = pwd.getpwnam(account)
    if selected:
        # An interrupted removal must be reconciled before another selection is attempted.
        for base in (data, data+"/server"):
            directory = base+"/deployment"
            try:
                guard(stat.S_ISDIR(os.lstat(directory).st_mode))
                os.lstat(directory+"/pending-transaction.json")
            except FileNotFoundError:
                continue
            require(False, "Unresolved component transaction. Reconcile it before cleanup.", 66)
        # Observe under the Server account. The cleanup process rechecks under
        # exclusive host ownership after stop, without booting module recovery.
        with open("/etc/relaxkonos/server.env", encoding="utf-8") as env:
            module_env = unique([line.rstrip("\n").split("=", 1) for line in env
                                 if "=" in line and line.lower().startswith("modulemanagement__")])
        result = subprocess.run([active+"/server/RelaxKonOS.Server", "--contentRoot", active+"/server",
                                 "--maintenance=check-component-state", "--maintenanceDataRoot", data,
                                 "--maintenanceComponents", selected],
                                cwd="/", env={"PATH":"/usr/bin:/bin", "DOTNET_ENVIRONMENT":"Production", **module_env},
                                user=owner.pw_uid, group=owner.pw_gid, extra_groups=[] if owner.pw_uid else None,
                                capture_output=True, timeout=20)
        require(result.returncode == 0 and result.stdout.strip() == b"component-check-ok",
                "Module recovery, unreadable state or retained runtime files prevent component cleanup.", 66)
    if purge == "true":
        targets.append(data)
        result = subprocess.run([active+"/server/RelaxKonOS.Server", "check-data-purge", data+"/server"],
                                cwd="/", env={"PATH":"/usr/bin:/bin"}, user=owner.pw_uid, group=owner.pw_gid,
                                extra_groups=[] if owner.pw_uid else None, capture_output=True, timeout=20)
        require(result.returncode == 0 and result.stdout.strip() == b"purge-check-ok",
                "Pending operations or unreadable host database. Data was preserved.", 66)
        for base in (data, data+"/server"):
            # A query may leave an empty lock. Every other control artifact
            # (including additional instance ledgers) belongs to the database.
            for name in ("postgresql-control", "mysql-control"):
                control = base + "/" + name
                try:
                    info = os.lstat(control)
                except FileNotFoundError:
                    continue
                guard(stat.S_ISDIR(info.st_mode) and info.st_uid == 0 and not info.st_mode & 0o022)
                with os.scandir(control) as entries:
                    for entry in entries:
                        guard(entry.name == "lock")
                        lock = entry.stat(follow_symlinks=False)
                        guard(stat.S_ISREG(lock.st_mode) and not lock.st_size and lock.st_uid == 0 and lock.st_nlink == 1)
                        import fcntl
                        handle = os.open(entry.path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
                        with os.fdopen(handle, "rb") as stream:
                            guard(os.path.samestat(lock, os.fstat(stream.fileno())))
                            try:
                                fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)
                            except BlockingIOError:
                                guard(False)
            for child in ("deployment/pending-transaction.json","tunnels/frpc-publication.journal.json",
                          "databases","proxy-server","mysql",
                          "proxy/state/proxy-server.protected","proxy/state/proxy-server.protected.staged"):
                guard(not os.path.lexists(base+"/"+child))
            # The maintenance command can only report Mihomo remnants. Selecting
            # it cannot authorize platform purge to erase runtime-owned files.
            for child in ("managed-mihomo", "proxy/engines/mihomo", "proxy/state/mihomo-runtime.json"):
                candidate = base
                for part in child.split("/"):
                    candidate += "/" + part
                    try:
                        info = os.lstat(candidate)
                    except FileNotFoundError:
                        break
                    except OSError:
                        guard(False)
                    guard(candidate != base + "/" + child and stat.S_ISDIR(info.st_mode))
    # Inspect both mount destinations and sources. A bind outside the removed
    # tree can expose the very same directory under a different share path.
    def check_mount_scope(lines, roots, verify):
        def inside(child, parent):
            return child == parent or child.startswith(parent.rstrip("/") + "/")
        def decode(value):
            path = re.sub(r"\\([0-7]{3})", lambda m: chr(int(m[1], 8)), value)
            verify(path.startswith("/") and not path.startswith("//") and os.path.normpath(path) == path)
            return path
        table = []
        for line in lines:
            fields = line.split()
            verify(len(fields) >= 10 and "-" in fields[6:] and re.fullmatch(r"\d+:\d+", fields[2]))
            # nsfs names an in-kernel namespace rather than a directory. Its
            # destination is still a mount and must participate in the target check.
            separator = fields.index("-", 6)
            verify(separator + 3 < len(fields))
            namespace = fields[separator + 1] == "nsfs" and re.fullmatch(r"[a-z]+:\[[0-9]+\]", fields[3])
            table.append((fields[2], None if namespace else decode(fields[3]), decode(fields[4])))
        verify(any(point == "/" for _, _, point in table))
        for target in roots:
            verify(target.startswith("/") and target != "/" and os.path.normpath(target) == target)
            verify(not any(inside(point, target) for _, _, point in table))
            parents = [row for row in table if inside(target, row[2])]
            device, source, point = max(parents, key=lambda row: len(row[2]))
            verify(sum(row[2] == point for row in parents) == 1)
            verify(source is not None)
            physical = os.path.join(source, os.path.relpath(target, point))
            for other, origin, destination in table:
                if origin is None or device != other or inside(target, destination):
                    continue
                verify(not inside(origin, physical) and not inside(physical, origin))
    with open("/proc/self/mountinfo", encoding="utf-8") as mounts:
        check_mount_scope(mounts, targets, guard)
    guard(observed == revision())
    print(observed)
    if phase == "detach" and keep == "true" and not os.path.lexists(marker):
        with tempfile.NamedTemporaryFile(mode="w", dir="/etc/relaxkonos", delete=False) as f:
            json.dump(config, f)
            f.flush()
            os.fsync(f.fileno())
        os.replace(f.name,marker)
        fd = os.open("/etc/relaxkonos",os.O_RDONLY|os.O_DIRECTORY)
        try:
            os.fsync(fd)
        finally:
            os.close(fd)
except (OSError, KeyError, TypeError, ValueError, subprocess.SubprocessError):
    sys.exit(fail("Installation or retained resource state is unreadable.", 65))
PY
  ) || return $?
  [[ $observed =~ ^[0-9a-f]{64}$ ]] || return 66
  removal_revision=$observed
}
check_removal

if [[ "$NON_INTERACTIVE" == false ]]; then
  echo 'This removes RelaxKonOS services and program files.'
  printf 'Program directory %q\nRemove platform data %s at %q\nKeep Guardian %s\nRemove components %s\n' \
    "$INSTALL_ROOT" "$REMOVE_DATA" "$DATA_ROOT" "$KEEP_GUARDIAN" "${REMOVE_COMPONENTS:-none}"
  if [[ "$REMOVE_DATA" == false ]]; then echo "Data will be kept at: $DATA_ROOT"; fi
  read -r -p 'Continue? [y/N] ' confirmation
  [[ "$confirmation" =~ ^([yY]|[yY][eE][sS])$ ]] || exit 0
fi

# Keep independent services running. Recheck workload state after submission has stopped.
units=(relaxkonos-server.service relaxkonos-proxy-expiry.service relaxkonos-certificate-renewal.timer relaxkonos-postgresql-backup.timer relaxkonos-subscription-refresh.timer)
if [[ "$KEEP_GUARDIAN" != true && -f /etc/systemd/system/relaxkonos-guardian.service ]]; then units+=(relaxkonos-guardian.service); fi
units+=(relaxkonos-privileged-helper.service)
check_removal detach
systemctl stop relaxkonos-certificate-renewal.timer relaxkonos-postgresql-backup.timer relaxkonos-subscription-refresh.timer || exit 70
check_removal
systemctl stop relaxkonos-server.service || exit 70
check_removal
if [[ -n "$REMOVE_COMPONENTS" ]]; then
  # Keep Helper and ownership records available until every cleanup step succeeds.
  for unit in relaxkonos-server.service relaxkonos-guardian.service; do
    if systemctl is-active --quiet "$unit" && ! systemctl stop "$unit"; then
      echo "Could not stop $unit; preserving installation and data." >&2; exit 70
    fi
  done
  cleanup_server="$INSTALL_ROOT/current/server/RelaxKonOS.Server"
  [[ -x "$cleanup_server" ]] || { echo 'Managed component cleanup requires the installed Server executable; data was preserved.' >&2; exit 70; }
  maintenance_output=$(
    configuration=/etc/relaxkonos/server.env
    [[ -f "$configuration" ]] || exit 70
    while IFS= read -r line; do
      if [[ "$line" =~ ^([A-Za-z_][A-Za-z0-9_]*)=(.*)$ ]]; then export "${BASH_REMATCH[1]}=${BASH_REMATCH[2]}"; fi
    done < "$configuration"
    export DOTNET_ENVIRONMENT=Production ASPNETCORE_ENVIRONMENT=Production
    "$cleanup_server" --contentRoot "$(dirname "$cleanup_server")" --maintenance=remove-managed-components --maintenanceDataRoot "$DATA_ROOT" --maintenanceComponents "$REMOVE_COMPONENTS"
  ) || { echo 'Managed component cleanup failed; program files and data were preserved for repair.' >&2; exit 70; }
  receipt="$DATA_ROOT/server/deployment/component-cleanup.json"
  [[ -f "$receipt" ]] || { echo 'Managed component cleanup produced no receipt; data was preserved.' >&2; exit 70; }
  confirmation=$(printf '%s\n' "$maintenance_output" | grep -E '^cleanup-ok ' || :)
  [[ ! -e /var/lib/relaxkonos-components/frp-removal.json && ! -L /var/lib/relaxkonos-components/frp-removal.json ]] || exit 70
  python3 -I - "$receipt" "$REMOVE_COMPONENTS" "$confirmation" <<'PY' || { echo 'Managed component cleanup receipt is incomplete; data was preserved.' >&2; exit 70; }
import hashlib, json, os, re, stat, sys, tempfile, uuid
try:
    fd = os.open(sys.argv[1], os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, 'rb') as source:
        info = os.fstat(fd)
        if not stat.S_ISREG(info.st_mode) or info.st_uid or info.st_size > 65536:
            sys.exit(70)
        content = source.read(65537)
    if "cleanup-ok " + hashlib.sha256(content).hexdigest().upper() != sys.argv[3]:
        sys.exit(70)
    receipt = json.loads(content)
    components = receipt['Components']
    execution = receipt['Execution']
    plan = receipt['OperationId']
    revision = execution['planRevision']
    expected = [('FreezeConflictingWrites', plan), ('ReverifyPlanRevision', revision), ('VerifyRetainedIndependence', plan)]
    for name in sys.argv[2].split(','):
        expected.extend([('ProcessExplicitComponents', name), ('VerifyComponentReceipts', name)])
    if (execution['planId'] != plan or not re.fullmatch('[0-9A-F]{64}', revision) or
            execution['succeeded'] is not True or execution['failed'] != [] or execution['notExecuted'] != [] or
            [(item['stage'], item['targetId']) for item in execution['completed']] != expected or
            any(item['status'] != 'Completed' or item.get('errorCode') for item in execution['completed'])):
        sys.exit(70)
    if (not uuid.UUID(receipt['OperationId']).int or receipt['Succeeded'] is not True or
            [item['Component'] for item in components] != sys.argv[2].split(',') or
            any(item['Succeeded'] is not True or item.get('ProblemCode') for item in components)):
        sys.exit(70)
    directory = '/var/lib/relaxkonos-deployment'
    os.makedirs(directory, mode=0o700, exist_ok=True)
    folder = os.lstat(directory)
    if not stat.S_ISDIR(folder.st_mode) or folder.st_uid or folder.st_mode & 0o022:
        sys.exit(70)
    with tempfile.NamedTemporaryFile(dir=directory, delete=False) as saved:
        saved.write(content)
        saved.flush()
        os.fsync(saved.fileno())
    os.replace(saved.name, directory + '/component-cleanup.json')
    fd = os.open(directory, os.O_RDONLY | os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)
except (OSError, ValueError, KeyError, TypeError, AttributeError):
    sys.exit(70)
PY
fi
systemctl stop "${units[@]}" || exit 70
for unit in "${units[@]}"; do
  [[ $(systemctl show "$unit" -p ActiveState --value) == inactive ]] || exit 70
done
check_removal
if [[ "$REMOVE_DATA" == false ]]; then
  install -d -o root -g root -m 0700 "$DATA_ROOT/deployment"
  retained="$(mktemp "$DATA_ROOT/deployment/server.env.XXXXXXXX")"
  grep -E '^(Jwt__Secret|Observability__InstanceId|Observability__AuditHmacKey)=' /etc/relaxkonos/server.env > "$retained"
  [[ $(wc -l < "$retained") == 3 ]] || exit 70
  mv -fT -- "$retained" "$DATA_ROOT/deployment/server.env"
fi
systemctl disable "${units[@]}" || exit 70
rm -f -- /etc/systemd/system/relaxkonos-certificate-renewal.service /etc/systemd/system/relaxkonos-postgresql-backup.service /etc/systemd/system/relaxkonos-subscription-refresh.service
for unit in "${units[@]}"; do rm -f -- "/etc/systemd/system/$unit"; done
systemctl daemon-reload

[[ ! -e "$INSTALL_ROOT" ]] || rm -rf -- "$INSTALL_ROOT"

rm -rf -- /usr/local/lib/relaxkonos
rm -f -- /etc/sudoers.d/relaxkonos-helpers
if [[ -f /etc/pam.d/relaxkonos ]]; then
  if grep -Fqx '# Managed by RelaxKonOS PAM authentication service.' /etc/pam.d/relaxkonos; then
    rm -f -- /etc/pam.d/relaxkonos
  else
    echo 'Preserving unmanaged /etc/pam.d/relaxkonos.' >&2
  fi
fi
if [[ "$KEEP_GUARDIAN" != true ]]; then
  rm -f -- /etc/relaxkonos/guardian.env
  if [[ "$REMOVE_DATA" != true && -d "$DATA_ROOT/guardian/program" ]]; then
    rm -rf -- "$DATA_ROOT/guardian/program"
    rm -f -- "$DATA_ROOT/guardian/program.sha256" "$DATA_ROOT/guardian/registration.sha256"
  fi
fi
rm -f -- /etc/relaxkonos/{server.env,privileged-helper.json,module-host.json,privileged-services,frp-archive-root,docker-access-user}
rm -f -- /etc/relaxkonos/privileged-helper-roots{,-administrator,-root}
# /etc/relaxkonos/proxy is component data, not a Server deployment file.
# Do not erase it when removing the Server.
rmdir -- /etc/relaxkonos 2>/dev/null || true

if [[ "$REMOVE_DATA" == true ]]; then
  # Delete only the data root recorded by the installation; a caller-supplied path is never trusted.
  if [[ "$KEEP_GUARDIAN" == true ]]; then
    # The root itself and the independent Guardian subtree are not deletion targets.
    find "$DATA_ROOT" -mindepth 1 -maxdepth 1 ! -name guardian -exec rm -rf -- {} +
    [[ -f "$DATA_ROOT/guardian/program/RelaxKonOS.Guardian.Agent" ]] &&
      systemctl is-active --quiet relaxkonos-guardian.service || exit 70
    echo 'Removed platform data. Independent Guardian and its state remain active.'
  else
    [[ ! -e "$DATA_ROOT" ]] || rm -rf -- "$DATA_ROOT"
    echo 'RelaxKonOS services, program files, and data were removed.'
  fi
else
  python3 -I - "$state_file" <<'PY'
import json, os, sys, tempfile
path = sys.argv[1]
with open(path, encoding="utf-8") as source:
    state = json.load(source)
state.update(installed=False, previousVersion=None)
with tempfile.NamedTemporaryFile(mode="w", dir=os.path.dirname(path), delete=False) as out:
    json.dump(state, out, separators=(",", ":"))
    out.write("\n")
    out.flush()
    os.fsync(out.fileno())
os.replace(out.name, path)
PY
  echo "RelaxKonOS services and program files were removed. Data was kept at: $DATA_ROOT"
fi
