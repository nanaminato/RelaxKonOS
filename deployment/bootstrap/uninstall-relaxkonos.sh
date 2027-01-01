#!/usr/bin/env bash
set -euo pipefail

INSTALL_ROOT=/opt/relaxkonos
DATA_ROOT=/var/lib/relaxkonos
REMOVE_DATA=false
bookmark_authorization=none
history_authorization=none
git_authorizations=
proxy_authorizations=
tunnel_authorizations=
backup_authorizations=
compose_authorizations=
deployment_authorization=
certificate_authorizations=
inbound_authorization=
nginx_retention_authorization=
last_business=
REMOVE_COMPONENTS=
components_seen=false
resume_plan=
plan_id=
KEEP_GUARDIAN=false
NON_INTERACTIVE=false
EXPECTED_INSTALLATION_ID=
ORIGINAL_ARGUMENTS=("$@")

usage() {
  echo 'usage: uninstall-relaxkonos.sh [--install-root PATH] [--data-root PATH] [--remove-components LIST] [--bookmark-authorization bkm-...] [--history-authorization hst-...] [--git-authorizations LIST] [--proxy-authorizations LIST] [--tunnel-authorizations LIST] [--backup-authorizations LIST] [--compose-authorizations LIST] [--deployment-authorization dpl-...] [--certificate-authorizations LIST] [--inbound-authorization inc-...|inp-...|ins-...|ind-...|inr-...] [--nginx-retention-authorization ngx-...] [--resume-plan uplan-...] [--remove-data] [--keep-guardian] [--expected-installation-id rki-...] [--non-interactive]' >&2
  exit 64
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --install-root) INSTALL_ROOT="${2:-}"; shift 2 ;;
    --data-root) DATA_ROOT="${2:-}"; shift 2 ;;
    --certificate-authorizations)
      [[ -z $certificate_authorizations && ${2:-} =~ ^crt-[0-9a-f]{32}-[0-9a-f]{64}(,crt-[0-9a-f]{32}-[0-9a-f]{64}){0,15}$ ]] || usage
      certificate_authorizations="$2"; shift 2 ;;
    --nginx-retention-authorization)
      [[ -z $nginx_retention_authorization && ${2:-} =~ ^ngx-[0-9a-f]{32}-[0-9a-f]{64}$ ]] || usage
      nginx_retention_authorization="$2"; shift 2 ;;
    --inbound-authorization)
      [[ -z $inbound_authorization && ${2:-} =~ ^(inc|inp|ins|ind|inr)-[0-9a-f]{32}-[0-9a-f]{64}$ ]] || usage
      inbound_authorization="$2"; shift 2 ;;
    --deployment-authorization)
      [[ -z $deployment_authorization && ${2:-} =~ ^dpl-[0-9a-f]{32}-[0-9a-f]{64}$ ]] || usage
      deployment_authorization="$2"; shift 2 ;;
    --compose-authorizations)
      [[ -z $compose_authorizations && ${2:-} =~ ^cps-[0-9a-f]{32}-[0-9a-f]{64}(,cps-[0-9a-f]{32}-[0-9a-f]{64}){0,15}$ ]] || usage
      compose_authorizations="$2"; shift 2 ;;
    --backup-authorizations)
      [[ -z $backup_authorizations && ${2:-} =~ ^bdf-[0-9a-f]{32}-[0-9a-f]{64}(,bdf-[0-9a-f]{32}-[0-9a-f]{64}){0,15}$ ]] || usage
      backup_authorizations="$2"; shift 2 ;;
    --tunnel-authorizations)
      [[ -z $tunnel_authorizations && ${2:-} =~ ^(tpf|tdf)-[0-9a-f]{32}-[0-9a-f]{64}(,(tpf|tdf)-[0-9a-f]{32}-[0-9a-f]{64}){0,15}$ ]] || usage
      tunnel_authorizations="$2"; shift 2 ;;
    --git-authorizations)
      [[ -z $git_authorizations && ${2:-} =~ ^(gcr|ghr)-[0-9a-f]{32}-[0-9a-f]{64}(,(gcr|ghr)-[0-9a-f]{32}-[0-9a-f]{64}){0,15}$ ]] || usage
      git_authorizations="$2"; shift 2 ;;
    --proxy-authorizations)
      [[ -z $proxy_authorizations && ${2:-} =~ ^(prf|sub)-[0-9a-f]{32}-[0-9a-f]{64}(,(prf|sub)-[0-9a-f]{32}-[0-9a-f]{64}){0,15}$ ]] || usage
      proxy_authorizations="$2"; shift 2 ;;
    --bookmark-authorization)
      [[ $bookmark_authorization == none && ${2:-} =~ ^bkm-[a-f0-9]{64}$ ]] || usage
      bookmark_authorization="$2"; shift 2 ;;
    --history-authorization)
      [[ $history_authorization == none && ${2:-} =~ ^hst-[a-f0-9]{64}$ ]] || usage
      history_authorization="$2"; shift 2 ;;
    --resume-plan)
      [[ -z $resume_plan && ${2:-} =~ ^uplan-[a-f0-9]{32}$ ]] || usage
      resume_plan="$2"; shift 2 ;;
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

[[ -z $resume_plan || ( $bookmark_authorization == none && $history_authorization == none && -z $proxy_authorizations && -z $tunnel_authorizations ) ]] || usage
[[ ( -z $git_authorizations && -z $backup_authorizations && -z $compose_authorizations && -z $deployment_authorization && -z $certificate_authorizations && -z $inbound_authorization && -z $nginx_retention_authorization ) || ( -z $resume_plan && $REMOVE_DATA == false ) ]] || usage
business_selection=$bookmark_authorization
business_targets=()
if [[ $bookmark_authorization != none ]]; then business_targets+=(browser.bookmarks); fi
if [[ $history_authorization != none ]]; then
  if [[ $business_selection == none ]]; then business_selection=$history_authorization
  else business_selection+=",$history_authorization"; fi
  business_targets+=(browser.history)
fi
declare -A selected_records=()
for batch in "$git_authorizations" "$proxy_authorizations" "$tunnel_authorizations" "$backup_authorizations" "$compose_authorizations" "$deployment_authorization" "$certificate_authorizations" "$inbound_authorization" "$nginx_retention_authorization"; do
  [[ -n $batch ]] || continue
  if [[ $business_selection == none ]]; then business_selection=$batch
  else business_selection+=",$batch"; fi
  IFS=, read -ra approvals <<< "$batch"
  for approval in "${approvals[@]}"; do
    case $approval in
      gcr-*) kind=git.credentials ;;
      ghr-*) kind=git.history ;;
      prf-*) kind=proxy.profiles ;;
      sub-*) kind=proxy.subscriptions ;;
      tpf-*) kind=tunnels.profiles ;;
      tdf-*) kind=tunnels.definitions ;;
      bdf-*) kind=application-deployments.definition-backup ;;
      cps-*) kind=docker.compose-sources ;;
      dpl-*) kind=application-deployments.instances ;;
      crt-*) kind=certificates.leaves ;;
      inc-*) kind=proxy.inbound ;;
      inp-*) kind=proxy.principals ;;
      ins-*) kind=proxy.inbound-subscriptions ;;
      ind-*) kind=proxy.inbound-drafts ;;
      inr-*) kind=proxy.inbound-retirement ;;
      ngx-*) kind=webserver.nginx-retained ;;
      *) usage ;;
    esac
    target=$kind.${approval:4:32}
    [[ ! ${selected_records[$target]+present} ]] || usage
    selected_records[$target]=1
    (( ${#selected_records[@]} <= 16 )) || usage
    business_targets+=("$target")
  done
done
business_csv=$(IFS=,; echo "${business_targets[*]}")
pending_selection=$business_selection
# After the first Git or backup removal only the live coordinator can
# verify the remaining approvals for that ledger
# against its own committed ledger before each unlink. Keep preflighting all
# later categories in the separate host process.
advance_business_preflight() {
  # Use the same selected targets as the plan. Rechecking an already
  # consumed grant would block the subsequent Guardian and program steps.
  [[ $1 == bookmarks || $1 == browser.history || -n ${selected_records[$1]+present} ]] || return 0
  last_business=$1
  if [[ $1 == git.* ]]; then
    while [[ $pending_selection == gcr-* || $pending_selection == ghr-* ]]; do
      if [[ $pending_selection == *,* ]]; then pending_selection=${pending_selection#*,}; else pending_selection=none; fi
    done
  elif [[ $1 == application-deployments.definition-backup.* ]]; then
    while [[ $pending_selection == bdf-* ]]; do
      if [[ $pending_selection == *,* ]]; then pending_selection=${pending_selection#*,}; else pending_selection=none; fi
    done
  elif [[ $pending_selection == *,* ]]; then
    pending_selection=${pending_selection#*,}
  else
    pending_selection=none
  fi
}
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
platform_revision=
remaining_revision=
# Only an active system installation can own the units below.

# Independent of the installation and Helper: the last check runs after program removal.
# Only static, root-controlled Samba disk definitions can establish disjoint paths.
samba_scope() {
  python3 -I - "$INSTALL_ROOT" "$DATA_ROOT" "$REMOVE_DATA" "$KEEP_GUARDIAN" "$REMOVE_COMPONENTS" revision <<'SAMBA'
import hashlib, json, os, re, stat, subprocess, sys
program, data, purge, keep, selected, report = sys.argv[1:]
cleanup = "smb" in selected.split(",")
roots = [program, "/usr/local/lib/relaxkonos", "/etc/relaxkonos"]
if purge == "true" or cleanup:
    roots.append(data)
elif keep == "false":
    roots.append(data + "/guardian/program")

def verify(ok):
    if not ok:
        raise ValueError()

def check_folder(path):
    verify(path.startswith("/") and not path.startswith("//") and not re.search(r"""[%*?"'\\\x00-\x1f]""", path))
    resolved = os.path.realpath(path, strict=True)
    verify(os.path.isdir(resolved))
    for root in roots:
        for candidate in (os.path.normpath(path), resolved):
            if os.path.commonpath([candidate, root]) in (candidate, root):
                sys.exit("deployment.smb_path_in_use")
    folder = os.stat(resolved)
    return [path, resolved, folder.st_dev, folder.st_ino]

def read_config(path):
    verify(path.startswith("/etc/samba/") and path.endswith(".conf") and os.path.normpath(path) == path
           and not re.search(r"""[%*?"'\\\x00-\x1f]""", path))
    parent = os.path.dirname(path)
    while parent != "/":
        meta = os.lstat(parent)
        verify(stat.S_ISDIR(meta.st_mode) and not meta.st_uid and not meta.st_mode & 0o022)
        parent = os.path.dirname(parent)
    fd = os.open(path, os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW)
    with os.fdopen(fd, "rb") as stream:
        meta = os.fstat(fd)
        verify(stat.S_ISREG(meta.st_mode) and not meta.st_uid and not meta.st_mode & 0o022
               and meta.st_nlink == 1 and meta.st_size <= 1048576)
        raw = stream.read(1048577)
        verify(len(raw) == meta.st_size and meta.st_ctime_ns == os.fstat(fd).st_ctime_ns)
    return raw, (meta.st_dev, meta.st_ino, meta.st_ctime_ns, hashlib.sha256(raw).hexdigest())

def inspect(entry):
    stamps, shares = {}, {}
    section = "global"
    def expand(path):
        nonlocal section
        verify(len(stamps) < 32 and path not in stamps)
        raw, stamps[path] = read_config(path)
        if cleanup:
            verify(b"relaxkonos smb managed include" not in raw.lower())
        for text in raw.decode("utf-8-sig").split("\n"):
            line = text.strip(" \t\r")
            verify(not line.endswith("\\") and not re.search(r"[\x00-\x08\x0a-\x1f]", line))
            if not line or line[0] in "#;":
                continue
            if line.startswith("["):
                verify(re.fullmatch(r"\[[^\[\]%]+\]", line))
                section = line[1:-1].strip().casefold()
                verify(section and section not in ("homes", "printers") and section not in shares)
                if section != "global":
                    shares[section] = None
                continue
            key, separator, value = line.partition("=")
            key, value = re.sub(r"[ \t]", "", key).lower(), value.strip()
            verify(separator and key and key not in ("configfile", "configbackend", "copy", "registryshares",
                   "usersharepath", "usersharemaxshares", "preload", "autoservices", "rootdirectory"))
            if key == "include":
                expand(value)
            if key in ("path", "directory"):
                verify(section in shares and shares[section] is None)
                shares[section] = check_folder(value)
    expand(entry)
    verify(all(shares.values()))
    return stamps, shares

def output(args):
    # Only execute the fixed system utilities from root-controlled paths.
    path = args[0]
    while path != "/":
        meta = os.lstat(path)
        verify(not meta.st_uid and not meta.st_mode & 0o022 and
               (stat.S_ISREG(meta.st_mode) if path == args[0] else stat.S_ISDIR(meta.st_mode)))
        path = os.path.dirname(path)
    result = subprocess.run(args, cwd="/", env={"PATH":"/usr/bin:/bin", "LC_ALL":"C"},
                            stdin=subprocess.DEVNULL, capture_output=True, timeout=5, check=True)
    verify(len(result.stdout) <= 4194304)
    return result.stdout.decode()

def smbd_processes():
    # A second smbd can use another config and port even with a healthy unit.
    # No command lines, paths or account information leave this check.
    with open("/proc/self/mountinfo", "rb") as mounts:
        verify(not any(re.search(rb"\bhidepid=(?!0\b|off\b)", line)
                       for line in mounts if b" - proc " in line))
    for pid in os.listdir("/proc"):
        if not pid.isdecimal():
            continue
        base = "/proc/" + pid
        try:
            try:
                image = os.readlink(base + "/exe")
            except PermissionError:
                # A non-dumpable task may hide its image. Do not ignore a
                # protected Samba process or require access to unrelated images.
                with open(base + "/comm", "rb") as task:
                    verify(not task.read(64).startswith(b"smbd"))
                continue
            if os.path.basename(image.removesuffix(" (deleted)")) != "smbd":
                continue
            verify(image == "/usr/sbin/smbd" and os.path.isfile(image) and os.path.samefile(base + "/exe", image))
            with open(base + "/stat", "rb") as task:
                fields = task.read(4096).rpartition(b") ")[2].split()
            verify(len(fields) >= 2 and fields[1].isdigit())
            yield pid, fields[1].decode(), os.readlink(base + "/ns/mnt")
        except (FileNotFoundError, ProcessLookupError):
            # A vanished worker or a kernel thread has no executable.
            continue

def verify_smbd_tree(unit):
    main = unit["MainPID"]
    parents = {}
    for pid, parent, namespace in smbd_processes():
        verify(main != "0" and namespace == unit["MountNamespace"] and pid not in parents)
        parents[pid] = parent
    if main == "0":
        return
    verify(main in parents)
    known = {main}
    for pid in parents:
        chain = set()
        while pid not in known:
            verify(pid in parents and pid not in chain)
            chain.add(pid)
            pid = parents[pid]
        known.update(chain)

def service():
    lines = output(["/usr/bin/systemctl","show","smbd.service","-p",
                    "LoadState,NeedDaemonReload,ActiveState,SubState,MainPID,InvocationID,ExecStart"])
    state = dict(line.split("=", 1) for line in lines.splitlines())
    binary = "/usr/sbin/smbd"
    if state["LoadState"] == "not-found":
        verify(state["ActiveState"] == "inactive" and state["MainPID"] == "0" and not os.path.lexists(binary))
        verify_smbd_tree(state)
        return None
    verify(state["LoadState"] == "loaded" and state["NeedDaemonReload"] == "no")
    command = state["ExecStart"]
    verify(command.startswith("{ path=" + binary + " ; argv[]=") and command.count("{") == 1)
    args = command.split("argv[]=", 1)[1].split(" ; ", 1)[0].split()
    pid = int(state["MainPID"])
    def config(argv):
        verify(argv and argv[0] == binary)
        path = None
        rest = iter(argv[1:])
        for value in rest:
            if value in ("-F", "-D", "--daemon", "--foreground", "--no-process-group"):
                continue
            verify(not path)
            if value in ("-s", "--configfile"):
                path = next(rest, None)
            elif value.startswith("--configfile="):
                path = value.split("=", 1)[1]
            else:
                raise ValueError()
            verify(path)
        return path
    if pid > 1:
        verify((state["ActiveState"],state["SubState"]) == ("active","running"))
        if args[-1:] == ["$SMBDOPTIONS"]:
            args.pop()
        proc = f"/proc/{pid}"
        verify(os.readlink(proc + "/exe") == binary and os.path.samefile(proc + "/exe", binary)
               and os.path.samefile(proc + "/root", "/"))
        state["MountNamespace"] = os.readlink(proc + "/ns/mnt")
        with open(proc + "/cmdline", "rb") as stream:
            actual = stream.read(32769)
        verify(len(actual) <= 32768 and actual.endswith(b"\0") and config(actual[:-1].decode().split("\0")) == config(args))
    else:
        verify((pid,state["ActiveState"],state["SubState"]) == (0,"inactive","dead"))
    verify_smbd_tree(state)
    path = config(args)
    if not path:
        verify(re.findall(r"(?m)^\s*CONFIGFILE:\s*(\S+)", output([binary,"--build-options"])) == ["/etc/samba/smb.conf"])
    # daemon-reload clears ExecStart's last-run timestamps and child pid.
    # Keep the command definition, MainPID and InvocationID across that reload.
    state["ExecStart"] = command.split(" ; start_time=", 1)[0]
    return path or "/etc/samba/smb.conf", state

def mount_view(lines, paths):
    # Mount IDs differ across cloned namespaces. Compare device, bind source and
    # destination for every enclosing mount and every nested mount in scope.
    def parents(path):
        while path != "/":
            yield path
            path = os.path.dirname(path)
        yield "/"
    ancestors = {p for path in paths for p in parents(path)}
    view = {}
    for line in lines:
        fields = line.split()
        verify(len(fields) >= 10 and "-" in fields[6:] and re.fullmatch(r"\d+:\d+", fields[2]))
        point = re.sub(r"\\([0-7]{3})", lambda m: chr(int(m[1], 8)), fields[4])
        verify(point.startswith("/") and not point.startswith("//") and os.path.normpath(point) == point)
        if point in ancestors or any(p in paths for p in parents(point)):
            verify(point not in view)
            view[point] = (fields[2], fields[3])
    verify("/" in view)
    return view

def service_view(unit, stamps, shares, users):
    if not int(unit["MainPID"]) or unit["MountNamespace"] == os.readlink("/proc/self/ns/mnt"):
        return None
    proc = "/proc/" + unit["MainPID"]
    # In a private mount namespace the same root inode and the same visible
    # share directory do not rule out a bind beneath it or a redirected include.
    paths = set(roots) | set(stamps) | {"/usr/sbin/smbd", users}
    for path, resolved, _, _ in shares.values():
        # An intermediate symlink can be redirected in the other namespace.
        verify(os.path.normpath(path) == resolved and ".." not in path.split("/"))
        paths.add(resolved)
    for path in paths:
        verify(path.startswith("/") and not path.startswith("//") and os.path.normpath(path) == path)
    with open("/proc/self/mountinfo", encoding="utf-8") as table:
        local = mount_view(table, paths)
    with open(proc + "/mountinfo", encoding="utf-8") as table:
        verify(local == mount_view(table, paths))
    def identity(filename):
        try:
            info = os.stat(filename)
            return info.st_dev, info.st_ino
        except FileNotFoundError:
            return None
    for path in paths:
        verify(identity(path) == identity(proc + "/root" + path))
    return local

def snapshot():
    instance = service()
    users = "/var/lib/samba/usershares"
    if cleanup:
        # Linux has no creator of managed shares. Never infer ownership from
        # a dedicated include, even if it is detached from the active graph.
        reserved = ["/etc/samba/relaxkonos.conf"]
        if not instance:
            # A dangling parent link must not look like an absent configuration.
            for parent in ("/etc", "/etc/samba", "/var", "/var/lib", "/var/lib/samba"):
                try:
                    meta = os.lstat(parent)
                except FileNotFoundError:
                    continue
                verify(stat.S_ISDIR(meta.st_mode) and not meta.st_uid and not meta.st_mode & 0o022)
            reserved.extend(["/etc/samba/smb.conf", users])
        for path in reserved:
            try:
                os.lstat(path)
            except FileNotFoundError:
                continue
            raise ValueError()
    if not instance:
        return None
    entry, unit = instance
    def check_usershares():
        if os.path.lexists(users):
            verify(not os.path.islink(users) and not os.listdir(users))
    check_usershares()
    stamps, shares = inspect(entry)
    view = service_view(unit, stamps, shares, users)
    # Cross-check the static projection against Samba's own effective section list.
    native = output(["/usr/bin/testparm", "-s", entry])
    observed = {}
    for text in native.splitlines():
        if text.startswith("[") and text.endswith("]"):
            section = text[1:-1].casefold()
            if section != "global":
                verify(section not in observed)
                observed[section] = None
        elif text.strip().startswith("path = "):
            verify(section in observed and observed[section] is None)
            observed[section] = check_folder(text.split("=", 1)[1].strip())
    verify(observed == shares and (stamps, shares) == inspect(entry) and instance == service())
    verify(view == service_view(unit, stamps, shares, users))
    check_usershares()
    return unit, stamps, shares, view

try:
    native = snapshot()
    targets = [program, "/usr/local/lib/relaxkonos", data + "/guardian"]
    if purge == "true" or cleanup:
        targets.append(data)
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
            # systemd-nspawn binds unlinked tmpfs files over proc entries.
            # Preserve that uncertainty for the whole device and the destination.
            origin = fields[3]
            if fields[separator + 1] == "tmpfs" and origin.endswith("//deleted"):
                source = decode(origin[:-len("//deleted")]) + "//deleted"
            else:
                source = None if namespace else decode(origin)
            table.append((fields[2], source, decode(fields[4])))
        verify(any(point == "/" for _, _, point in table))
        for target in roots:
            verify(target.startswith("/") and target != "/" and os.path.normpath(target) == target)
            verify(not any(inside(point, target) for _, _, point in table))
            parents = [row for row in table if inside(target, row[2])]
            device, source, point = max(parents, key=lambda row: len(row[2]))
            verify(sum(row[2] == point for row in parents) == 1)
            verify(source is not None and not any(other == device and origin is not None and origin.endswith("//deleted")
                                                  for other, origin, _ in table))
            physical = os.path.join(source, os.path.relpath(target, point))
            for other, origin, destination in table:
                if origin is None or device != other or inside(target, destination):
                    continue
                verify(not inside(origin, physical) and not inside(physical, origin))
    def guard_mount(ok):
        if not ok:
            sys.exit("Unresolved transaction, workload, mount or retained component dependency.")
    with open("/proc/self/mountinfo", encoding="utf-8") as mounts:
        check_mount_scope(mounts, targets, guard_mount)
    revision = hashlib.sha256(json.dumps(native, sort_keys=True).encode()).hexdigest()
    if report == "references":
        verify(cleanup and os.path.realpath(data, strict=True) == data)
        rows = [] if not native else [
            dict(Identity=key, Snapshot=revision, Path=item[0], PhysicalPath=item[1])
            for key, item in sorted(native[2].items())]
        payload = json.dumps(dict(Revision=revision, PhysicalDataRoot=data, Items=rows), ensure_ascii=True)
        verify(len(payload) <= 1048576)
        print(payload)
    else:
        verify(report == "revision")
        print(revision)
except (OSError, ValueError, KeyError, subprocess.SubprocessError, UnboundLocalError):
    sys.exit("deployment.smb_references_unknown")
SAMBA
}
samba_revision=
check_samba_scope() {
  local current
  current=$(samba_scope) || return 66
  if [[ ! $current =~ ^[0-9a-f]{64}$ || ( -n $samba_revision && $samba_revision != "$current" ) ]]; then
    echo 'deployment.smb_references_unknown' >&2
    return 66
  fi
  samba_revision=$current
}

# The fixed Linux sing-box host leaves only its instance lock behind. Bind
# that exact empty shell to the first check and never recursively erase it.
fixed_proxy_revision=
check_fixed_proxy() {
  [[ $REMOVE_DATA == true && $DATA_ROOT == /var/lib/relaxkonos ]] || return 0
  local snapshot
  snapshot=$(python3 -I - "$DATA_ROOT" "$fixed_proxy_revision" "${1:-verify}" <<'PY'
import contextlib, fcntl, hashlib, os, stat, sys
root, expected, action = sys.argv[1:]

def require(condition):
    if not condition:
        raise ValueError()

def inspect(stack):
    evidence = []
    def directory(path, parent=None):
        fd = os.open(path, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=parent)
        stack.callback(os.close, fd)
        info = os.fstat(fd)
        require(info.st_uid == 0 and not info.st_mode & 0o022)
        evidence.append((info.st_dev, info.st_ino, info.st_mode, info.st_ctime_ns if parent is not None else None))
        return fd

    data = directory(root)
    try:
        runtime = directory("proxy-server", data)
    except FileNotFoundError:
        require(expected in ("", "absent"))
        return "absent"
    require(os.listdir(runtime) == ["state"])
    state = directory("state", runtime)
    require(os.listdir(state) == ["instance.lock"])
    info = os.stat("instance.lock", dir_fd=state, follow_symlinks=False)
    require(stat.S_ISREG(info.st_mode) and info.st_uid == 0 and info.st_nlink == 1 and
            info.st_size == 0 and stat.S_IMODE(info.st_mode) == 0o600)
    fd = os.open("instance.lock", os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=state)
    stack.callback(os.close, fd)
    fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
    require(os.path.samestat(info, os.fstat(fd)))
    evidence.append((info.st_dev, info.st_ino, info.st_mode, info.st_ctime_ns))
    revision = hashlib.sha256(repr(evidence).encode("ascii")).hexdigest()
    require(expected == revision or (not expected and action == "verify"))
    if action == "remove":
        for parent, name, opened in ((data, "proxy-server", runtime), (runtime, "state", state), (state, "instance.lock", fd)):
            require(os.path.samestat(os.stat(name, dir_fd=parent, follow_symlinks=False), os.fstat(opened)))
        require(os.fstat(fd).st_size == 0 and os.fstat(fd).st_nlink == 1)
        os.unlink("instance.lock", dir_fd=state)
        os.rmdir("state", dir_fd=runtime)
        os.rmdir("proxy-server", dir_fd=data)
        os.fsync(data)
    return revision

try:
    require(root == "/var/lib/relaxkonos" and action in ("verify", "remove"))
    with contextlib.ExitStack() as stack:
        print(inspect(stack))
except (OSError, ValueError):
    print("Runtime files, ownership change or active sing-box lock prevent data removal.", file=sys.stderr)
    sys.exit(66)
PY
  ) || return $?
  [[ $snapshot =~ ^(absent|[0-9a-f]{64})$ ]] || return 66
  fixed_proxy_revision=$snapshot
}

# Compare both roots, the active payload and every managed unit before stopping anything.
check_removal() {
  local observed
  check_samba_scope || return 66
  observed=$(python3 -I - "$samba_revision" "$INSTALL_ROOT" "$DATA_ROOT" "$EXPECTED_INSTALLATION_ID" "$REMOVE_DATA" "$KEEP_GUARDIAN" "$REMOVE_COMPONENTS" "${1:-verify}" "$removal_revision" "$platform_revision" "$remaining_revision" "$business_selection" "$pending_selection" <<'PY'
import hashlib, json, os, re, stat, subprocess, sys
samba_revision, program, data, expected, purge, keep, selected, phase, previous, platform_revision, remaining_revision, authorization, remaining_approvals = sys.argv[1:]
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
def require_inbound_detached():
    message = "Detach inbound recovery policy and relay before removing Core and the expiry worker."
    require(not os.path.lexists("/run/relaxkonos-inbound-checkpoint.sock"), message, 66)
    for unit in ("server", "proxy-expiry"):
        # Never forward systemd environment contents to logs or the uninstall receipt.
        settings = subprocess.check_output(["systemctl", "show", "relaxkonos-"+unit+".service",
            "-p", "Environment,PassEnvironment"], stderr=subprocess.DEVNULL, timeout=5)
        require(b"RELAXKONOS_INBOUND_RECOVERY_" not in settings, message, 66)

def verify_worker(unit, fragment, binary, execution):
    import pwd
    marker = {"proxy-expiry": b"# RelaxKonOS proxy credential expiry",
              "docker-watch": b"# RelaxKonOS offline Docker watch",
              "guardian-watch": b"# RelaxKonOS offline Guardian watch",
              "tunnel-watch": b"# RelaxKonOS offline FRPC watch"}[unit]
    fd = os.open(fragment, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, "rb") as stream:
        info = os.fstat(fd)
        require(stat.S_ISREG(info.st_mode) and not info.st_uid and not info.st_mode & 0o022 and info.st_size <= 16384)
        require(stream.read(16385).splitlines()[:1] == [marker])
    image = os.lstat(binary)
    require(stat.S_ISREG(image.st_mode) and not image.st_uid and image.st_mode & 0o111 and not image.st_mode & 0o022)
    require(execution.startswith("{ path="+binary+" ; argv[]="+binary+" "+unit+"-worker ;")
            and execution.count("argv[]=") == 1)
    query = ["systemctl", "show", "relaxkonos-"+unit+".service", "-p", "LoadState,User,Group,ActiveState,MainPID"]
    def status():
        rows = subprocess.check_output(query, text=True).splitlines()
        return unique([row.split("=", 1) for row in rows])
    state = status()
    require(state["LoadState"] == "loaded" and state["User"] == state["Group"] == "relaxkonos-server")
    pid = state["MainPID"]
    if state["ActiveState"] in ("inactive", "failed"):
        require(pid == "0")
        return
    require(state["ActiveState"] == "active" and re.fullmatch("[1-9][0-9]*", pid))
    # Both roles use the same executable. Bind the service to the running
    # image as well as its account and exact worker argument.
    proc = "/proc/"+pid
    owner = os.stat(proc)
    require(0 < owner.st_uid == pwd.getpwnam(state["User"]).pw_uid)
    require(os.path.samestat(image, os.stat(proc+"/exe")))
    with open(proc+"/cmdline", "rb") as args:
        require(args.read(8192) == os.fsencode(binary+"\0"+unit+"-worker\0"))
    require(status() == state and os.path.samestat(owner, os.stat(proc)))
try:
    installed = phase != "remaining"
    detached = phase in ("platform", "remaining") and keep == "false"
    guard(phase in ("verify", "detach", "platform", "remaining"))
    guard(phase == "verify" or (previous and platform_revision and remaining_revision))
    if not installed:
        guard(not os.path.lexists(program) and not os.path.lexists("/usr/local/lib/relaxkonos"))
    for path in ((program, data, program+"/versions") if installed else (data,)):
        st = os.lstat(path)
        require(path != "/" and stat.S_ISDIR(st.st_mode) and st.st_uid == 0 and not st.st_mode & 0o022)
    # Bind stable identities only. Logs, live database contents and unit state
    # legitimately change during shutdown and are checked separately.
    def revision(removed=()):
        evidence = [program, data, purge, keep, selected, authorization, recovery_identity, samba_revision]
        for path in sorted(paths):
            try:
                if path in removed:
                    raise FileNotFoundError()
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
    for unit in ("server", "proxy-expiry", "docker-watch", "guardian-watch", "tunnel-watch", "guardian", "privileged-helper",
                 "certificate-renewal", "postgresql-backup", "subscription-refresh"):
        paths.add("/etc/systemd/system/relaxkonos-"+unit+".service")
    for job in ("certificate-renewal", "postgresql-backup", "subscription-refresh"):
        paths.add("/etc/systemd/system/relaxkonos-"+job+".timer")
    record = read(data+"/install-state.json")
    require(record["schemaVersion"] == 2 and record["installed"] is True and record["mode"] == "linuxSystem")
    require(record["installRoot"] == program and record["dataRoot"] == data)
    # Keep a recovery identity until the data step is actually approved.
    # Its directory must never redirect a privileged write.
    guard(not os.path.lexists(data+"/.purge-sqlite"))
    deployment = data+"/deployment"
    if os.path.lexists(deployment):
        folder = os.lstat(deployment)
        guard(stat.S_ISDIR(folder.st_mode) and not folder.st_uid and not folder.st_mode & 0o022)
    def identity_digest(path):
        import base64, uuid
        info = os.lstat(path)
        guard(stat.S_ISREG(info.st_mode) and not info.st_uid and not info.st_mode & 0o077 and info.st_nlink == 1)
        with open(path, encoding="utf-8") as env:
            items = [line.rstrip("\n").split("=", 1) for line in env if "=" in line]
        require(not any(key.strip().startswith("RELAXKONOS_INBOUND_RECOVERY_") for key, _ in items),
                "Detach inbound recovery settings from the environment file before uninstall.", 66)
        keys = unique(items)
        guard(len(base64.b64decode(keys["Jwt__Secret"], validate=True)) >= 32)
        guard(len(base64.b64decode(keys["Observability__AuditHmacKey"], validate=True)) >= 32)
        guard(uuid.UUID(keys["Observability__InstanceId"]).int != 0)
        return hashlib.sha256(json.dumps([keys[n] for n in ("Jwt__Secret","Observability__InstanceId","Observability__AuditHmacKey")]).encode()).hexdigest()
    recovery_identity = identity_digest("/etc/relaxkonos/server.env" if installed else deployment+"/server.env")
    require(re.fullmatch(r"rki-[0-9a-f]{32}", record["installationId"]) and (not expected or expected == record["installationId"]))
    version = record["version"]
    require(re.fullmatch(r"[0-9A-Za-z][0-9A-Za-z._-]{0,63}", version))
    if installed:
        require(os.readlink(program+"/current") == "versions/"+version)
    active = program+"/versions/"+version
    require(os.path.realpath(active) == active)
    paths.update([active, active+"/server", active+"/server/RelaxKonOS.Server",
                  active+"/server/RelaxKonOS.Server.dll", data+"/guardian/program/RelaxKonOS.Guardian.Agent",
                  "/usr/local/lib/relaxkonos/privileged-helper/RelaxKonOS.PrivilegedHelper"])
    agent_paths = {"/etc/systemd/system/relaxkonos-guardian.service", "/etc/relaxkonos/guardian.env",
                   data+"/guardian/program", data+"/guardian/program.sha256", data+"/guardian/registration.sha256",
                   data+"/guardian/program/RelaxKonOS.Guardian.Agent"}
    paths.update(agent_paths)
    # Precompute the only two allowed changes. The data root, active
    # installation record and any retained Agent keep their original identity.
    removed = agent_paths if keep == "false" else set()
    preserved = {data, data+"/server", data+"/install-state.json", data+"/guardian"}
    if keep == "true":
        preserved.update(agent_paths)
    observed = revision()
    platform = revision(removed)
    remaining = revision(paths - preserved)
    guard(record == read(data+"/install-state.json"))
    expected_revision = remaining_revision if not installed else platform_revision if phase == "platform" else previous
    require(not expected_revision or observed == expected_revision, "Deployment changed since uninstall review.", 66)
    guard(not platform_revision or not installed or platform_revision == platform)
    guard(not remaining_revision or remaining_revision == remaining)
    for unit, binary in (("server", active+"/server/RelaxKonOS.Server"),
                         ("proxy-expiry", active+"/server/RelaxKonOS.Server"),
                         ("docker-watch", active+"/server/RelaxKonOS.Server"),
                         ("guardian-watch", active+"/server/RelaxKonOS.Server"),
                         ("tunnel-watch", active+"/server/RelaxKonOS.Server"),
                         ("guardian", data+"/guardian/program/RelaxKonOS.Guardian.Agent"),
                         ("privileged-helper", "/usr/local/lib/relaxkonos/privileged-helper/RelaxKonOS.PrivilegedHelper")):
        name = "relaxkonos-"+unit+".service"
        fragment = "/etc/systemd/system/"+name
        if (unit == "guardian" and detached) or (not installed and unit != "guardian"):
            guard(not os.path.lexists(fragment))
            continue
        actual = subprocess.check_output(["systemctl", "show", name, "-p", "FragmentPath", "--value"], text=True).strip()
        if unit == "guardian" and record["guardianEnabled"] is False and not actual:
            require(not os.path.lexists(fragment))
            continue
        require(actual == fragment and not os.path.islink(fragment) and os.path.isfile(binary))
        for key, value in (("DropInPaths", ""), ("NeedDaemonReload", "no")):
            guard(subprocess.check_output(["systemctl","show",name,"-p",key,"--value"], text=True).strip() == value)
        execution = subprocess.check_output(["systemctl","show",name,"-p","ExecStart","--value"], text=True)
        require(execution.startswith("{ path="+binary+" ;"))
        if unit in ("proxy-expiry", "docker-watch", "guardian-watch", "tunnel-watch"):
            verify_worker(unit, fragment, binary, execution)
        if unit == "guardian":
            guard(record["guardianEnabled"] is True)
    for job, marker in (("certificate-renewal", "certificate renewal"), ("postgresql-backup", "PostgreSQL backup"),
                        ("subscription-refresh", "subscription refresh")):
        for suffix in ("timer", "service"):
            name = f"relaxkonos-{job}." + suffix
            fragment = "/etc/systemd/system/"+name
            if not installed:
                guard(not os.path.lexists(fragment))
                continue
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
    if installed:
        require_inbound_detached()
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
        require(os.path.lexists(path) or not os.path.lexists(path + ".authority-key"),
                "Recover the PostgreSQL control record before removing its backup executor.", 66)
        if os.path.lexists(path):
            pg = read(path)
            guard(isinstance(pg, dict) and pg["Pending"] is None)
            schedule = pg["BackupSchedule"]
            require(schedule is None or isinstance(schedule, dict) and schedule["Enabled"] is False,
                    "Revoke the PostgreSQL backup schedule before removing its executor.", 66)
    marker = "/etc/relaxkonos/guardian.detached"
    guardian = data+"/guardian"
    import tempfile
    if not detached and (record["guardianEnabled"] or os.path.lexists(guardian+"/program")):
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
        if installed and record["guardianEnabled"]:
            guard(image == digest(active+"/guardian"))
    if keep != "true":
        guard(not os.path.lexists(marker))
    else:
        guard(record["guardianEnabled"] is True and record["autoStart"] is True and not selected and authorization == "none")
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
        guard(not installed or subprocess.run([active+"/server/RelaxKonOS.Server","guardian-health","--environment-file",
                              "/etc/relaxkonos/server.env"],stdout=subprocess.DEVNULL,timeout=15).returncode == 0)
        guard(prop("MainPID") == pid)
        if not installed:
            guard(os.path.lexists(marker))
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
        # The coordinator runs as the Server identity and cannot inspect the
        # root-only Agent journals. Use only the verified Guardian image.
        evidence = any(n.startswith(("workload-", "script-claims.", ".run-")) or
                       n in (".owner.lock", "scripts.json", "workloads.json") for n in os.listdir(guardian))
        required = not detached and record["guardianEnabled"] and (
            record["autoStart"] or subprocess.check_output(
                ["systemctl","show","relaxkonos-guardian.service","-p","MainPID","--value"],text=True).strip() != "0")
        if not detached and (evidence or required or keep == "true"):
            guard(record["guardianEnabled"] or os.path.lexists(guardian+"/program"))
            check = subprocess.run([guardian+"/program/RelaxKonOS.Guardian.Agent", "--check-uninstall",
                                    "keep" if keep == "true" else "remove", guardian],
                                   cwd="/", env={"PATH":"/usr/bin:/bin"}, stdin=subprocess.DEVNULL,
                                   capture_output=True, timeout=15)
            guard(check.returncode == 0 and check.stdout == b"guardian-uninstall-ok\n")
    if installed and (selected or authorization != "none" or purge == "true"):
        import pwd
        account = subprocess.check_output(["systemctl","show","relaxkonos-server.service","-p","User","--value"],
                                          text=True).strip()
        owner = pwd.getpwnam(account)
    if installed and selected:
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
        # Require positive ledger verification from the installed maintenance host.
        token = b"component-check-ok smb-ledgers-empty" if "smb" in selected.split(",") else b"component-check-ok"
        require(result.returncode == 0 and result.stdout.strip() == token,
                "Module recovery, unreadable state or retained runtime files prevent component cleanup.", 66)
    pending = remaining_approvals != "none"
    if pending:
        guard(installed)
        groups = [] if owner.pw_uid else None
        if any(item.startswith(("cps-", "dpl-")) for item in remaining_approvals.split(",")):
            import grp
            guard(record.get("dockerAccess") is True and owner.pw_uid > 0)
            policy = os.open("/etc/relaxkonos/docker-access-user", os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
            with os.fdopen(policy, "rb") as stream:
                info = os.fstat(stream.fileno())
                guard(stat.S_ISREG(info.st_mode) and info.st_nlink == 1 and info.st_uid == 0 and
                      stat.S_IMODE(info.st_mode) == 0o600 and stream.read(256) == (account+"\n").encode())
            docker = grp.getgrnam("docker")
            guard(docker.gr_gid > 0 and account in docker.gr_mem)
            groups = [docker.gr_gid]
        result = subprocess.run([active+"/server/RelaxKonOS.Server", "check-business-uninstall", data+"/server",
                                 remaining_approvals, "delete" if purge == "true" else "retain", "linuxSystem"],
                                cwd="/", env={"PATH":"/usr/bin:/bin"}, user=owner.pw_uid, group=owner.pw_gid,
                                extra_groups=groups, capture_output=True, timeout=20)
        require(result.returncode == 0 and result.stdout == b"business-check-ok\n", "Business approval or purge blocked.", 66)
    if purge == "true":
        if installed and not pending:
            result = subprocess.run([active+"/server/RelaxKonOS.Server", "check-data-purge", data+"/server"],
                                    cwd="/", env={"PATH":"/usr/bin:/bin"}, user=owner.pw_uid, group=owner.pw_gid,
                                    extra_groups=[] if owner.pw_uid else None, capture_output=True, timeout=20)
            if result.returncode != 0 or result.stdout != b"purge-check-ok\n":
                message = "Purge check failed. Data was preserved."
                if result.returncode == 66 and re.fullmatch(rb"purge-blocked( (retained|unresolved)=[a-z.-]{1,64}){1,64}\n", result.stdout):
                    message = result.stdout[:-1].decode("ascii") + ". Data was preserved."
                sys.exit(fail(message, 66))
        # The root-scoped purge CLI cannot inspect the separate system authority.
        # Removing the installation identity would strand even a lone sealed head.
        try:
            authority = os.open("/etc/relaxkonos/proxy", os.O_DIRECTORY | os.O_NOFOLLOW | os.O_RDONLY)
        except FileNotFoundError:
            pass
        except OSError:
            guard(False)
        else:
            try:
                require(not any(name.startswith("proxy-server.head") for name in os.listdir(authority)),
                        "purge-blocked retained=proxy.inbound. Data was preserved.", 66)
            finally:
                os.close(authority)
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
            if base != "/var/lib/relaxkonos" or base != data:
                guard(not os.path.lexists(base+"/proxy-server"))
            for child in ("deployment/pending-transaction.json","tunnels/frpc-publication.journal.json",
                          "databases","mysql",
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
    guard(observed == revision())
    print(observed, platform, remaining)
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
  check_samba_scope || return 66
  [[ $observed =~ ^[0-9a-f]{64}\ [0-9a-f]{64}\ [0-9a-f]{64}$ ]] || return 66
  check_fixed_proxy || return $?
  if [[ -z $removal_revision ]]; then
    read -r removal_revision platform_revision remaining_revision <<< "$observed"
  fi
}
check_removal

if [[ "$NON_INTERACTIVE" == false ]]; then
  if [[ -n $business_csv ]]; then printf 'Permanently delete approved records %s\n' "$business_csv"; fi
  echo 'This removes RelaxKonOS services and program files.'
  printf 'Program directory %q\nRemove platform data %s at %q\nKeep Guardian %s\nRemove components %s\n' \
    "$INSTALL_ROOT" "$REMOVE_DATA" "$DATA_ROOT" "$KEEP_GUARDIAN" "${REMOVE_COMPONENTS:-none}"
  if [[ "$REMOVE_DATA" == false ]]; then echo "Data will be kept at: $DATA_ROOT"; fi
  read -r -p 'Continue? [y/N] ' confirmation
  [[ "$confirmation" =~ ^([yY]|[yY][eE][sS])$ ]] || exit 0
fi

# The component operation has its own plan, Helper lease and durable receipt.
# Require its verified outcome before removing any platform executors.
cleanup_selected_components() {
  check_removal
  require_stopped "${frozen_units[@]}"
  confirm_purge_step components
  check_removal
  require_stopped "${frozen_units[@]}"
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
  confirmation=$(printf '%s\n' "$maintenance_output" | grep -E '^cleanup-ok ' || :)
  [[ $confirmation =~ ^cleanup-ok\ [A-F0-9]{64}$ ]] || exit 70
  printf '%s\n' "$confirmation"
}

verify_component_batch() {
  local receipt="$DATA_ROOT/server/deployment/component-cleanup.json"
  [[ -f "$receipt" ]] || { echo 'Managed component cleanup produced no receipt; data was preserved.' >&2; exit 70; }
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
    temporary = tempfile.NamedTemporaryFile(dir=directory, delete=False)
    try:
        with temporary as saved:
            saved.write(content)
            saved.flush()
            os.fsync(saved.fileno())
        os.replace(saved.name, directory + '/component-cleanup.json')
    except OSError:
        os.unlink(temporary.name)
        raise
    fd = os.open(directory, os.O_RDONLY | os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)
except (OSError, ValueError, KeyError, TypeError, AttributeError):
    sys.exit(70)
PY
  systemctl stop relaxkonos-privileged-helper.service || exit 70
  require_stopped "${stopping[@]}"
  check_removal
}

units=(relaxkonos-server.service relaxkonos-proxy-expiry.service relaxkonos-docker-watch.service relaxkonos-guardian-watch.service relaxkonos-tunnel-watch.service relaxkonos-certificate-renewal.timer relaxkonos-postgresql-backup.timer relaxkonos-subscription-refresh.timer relaxkonos-privileged-helper.service)
choice=absent
if [[ $KEEP_GUARDIAN == true ]]; then
  choice=keep
elif [[ -f /etc/systemd/system/relaxkonos-guardian.service || -d $DATA_ROOT/guardian/program ]]; then
  choice=remove
fi
stopping=("${units[@]}")
if [[ $choice == remove && -f /etc/systemd/system/relaxkonos-guardian.service ]]; then
  stopping+=(relaxkonos-guardian.service)
fi

# Only the registered Helper may remain available for privileged maintenance.
frozen_units=()
for unit in "${stopping[@]}"; do
  if [[ -n $REMOVE_COMPONENTS && $unit == relaxkonos-privileged-helper.service ]]; then continue; fi
  frozen_units+=("$unit")
done

freeze_system() {
  check_removal detach
  systemctl stop relaxkonos-docker-watch.service relaxkonos-guardian-watch.service relaxkonos-tunnel-watch.service relaxkonos-certificate-renewal.timer relaxkonos-postgresql-backup.timer relaxkonos-subscription-refresh.timer || exit 70
  check_removal
  systemctl stop relaxkonos-server.service || exit 70
  check_removal
  systemctl stop "${frozen_units[@]}" || exit 70
}

require_stopped() {
  local unit
  for unit in "$@"; do
    [[ $(systemctl show "$unit" -p ActiveState --value) == inactive ]] || exit 70
  done
}

confirm_purge_step() {
  local response
  [[ $REMOVE_DATA == true ]] || return 0
  printf '%s ready\n' "$1" >&"$writer"
  IFS= read -r -t 30 -n 64 -u "$reader" response && [[ $response == "$1 approved" ]] || exit 66
}

remove_system_guardian() {
  [[ $choice == remove ]] || exit 66
  check_removal
  require_stopped "${stopping[@]}"
  confirm_purge_step guardian
  check_samba_scope
  if [[ -f /etc/systemd/system/relaxkonos-guardian.service ]]; then
    systemctl disable relaxkonos-guardian.service || exit 70
    rm -f -- /etc/systemd/system/relaxkonos-guardian.service
    systemctl daemon-reload
  fi
  rm -f -- /etc/relaxkonos/guardian.env
  rm -rf -- "$DATA_ROOT/guardian/program"
  rm -f -- "$DATA_ROOT/guardian/program.sha256" "$DATA_ROOT/guardian/registration.sha256"
}

remove_system_programs() {
  check_removal platform
  require_stopped "${units[@]}"
  confirm_purge_step programs
  # The coordinator can wait for approval. Reject registration drift before disabling units.
  if [[ $REMOVE_DATA == true ]]; then
    check_removal platform
    require_stopped "${units[@]}"
  fi
  # A refused data step must still allow reinstall with the original keys.
  install -d -o root -g root -m 0700 "$DATA_ROOT/deployment"
  retained="$(mktemp "$DATA_ROOT/deployment/server.env.XXXXXXXX")"
  grep -E '^(Jwt__Secret|Observability__InstanceId|Observability__AuditHmacKey)=' /etc/relaxkonos/server.env > "$retained"
  [[ $(wc -l < "$retained") == 3 ]] || exit 70
  mv -fT -- "$retained" "$DATA_ROOT/deployment/server.env"
  systemctl disable "${units[@]}" || exit 70
  rm -f -- /etc/systemd/system/relaxkonos-certificate-renewal.service /etc/systemd/system/relaxkonos-postgresql-backup.service /etc/systemd/system/relaxkonos-subscription-refresh.service
  for unit in "${units[@]}"; do rm -f -- "/etc/systemd/system/$unit"; done
  systemctl daemon-reload

  check_samba_scope
  # Detach the verified release first. If removing its payload fails,
  # leave an inactive installation that the same bundle can replace.
  local recovery_stamp
  recovery_stamp=$(stat -c '%d:%i:%f:%u:%g:%s:%z' -- "$DATA_ROOT" "$state_file" "$DATA_ROOT/deployment/server.env")
  [[ -L $INSTALL_ROOT/current ]] || exit 66
  unlink -- "$INSTALL_ROOT/current" || exit 70
  if ! rm -rf -- "$INSTALL_ROOT"; then
    [[ ! -e $INSTALL_ROOT/current && ! -L $INSTALL_ROOT/current &&
       $(stat -c '%d:%i:%f:%u:%g:%s:%z' -- "$DATA_ROOT" "$state_file" "$DATA_ROOT/deployment/server.env") == "$recovery_stamp" ]] || exit 66
    mark_uninstalled
    exit 70
  fi

  rm -rf -- /usr/local/lib/relaxkonos
  rm -f -- /etc/sudoers.d/relaxkonos-helpers
  if [[ -f /etc/pam.d/relaxkonos ]]; then
    if grep -Fqx '# Managed by RelaxKonOS PAM authentication service.' /etc/pam.d/relaxkonos; then
      rm -f -- /etc/pam.d/relaxkonos
    else
      echo 'Preserving unmanaged /etc/pam.d/relaxkonos.' >&2
    fi
  fi
  rm -f -- /etc/relaxkonos/{server.env,privileged-helper.json,module-host.json,privileged-services,frp-archive-root,docker-access-user}
  rm -f -- /etc/relaxkonos/privileged-helper-roots{,-administrator,-root}
  # /etc/relaxkonos/proxy is component data, not a Server deployment file.
  # Do not erase it when removing the Server.
  rmdir -- /etc/relaxkonos 2>/dev/null || true

  check_removal remaining
  if [[ $REMOVE_DATA == false ]]; then mark_uninstalled; fi
}

mark_uninstalled() {
  python3 -I - "$state_file" "${1:-mark}" <<'PY'
import hashlib, json, os, pwd, stat, sys, tempfile
path, action = sys.argv[1:]
def stage(root, state):
    import fcntl
    # Store one ordered stream in a root-owned directory. No path in the
    # input or in the resulting receipt can extend this list of members.
    account = pwd.getpwnam("relaxkonos-server")
    owner = [account.pw_uid, account.pw_gid]
    flags = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW
    parent = os.open(root, flags)
    server = os.open("server", flags, dir_fd=parent)
    folder = os.fstat(server)
    def check(ok):
        if not ok:
            raise ValueError()
    check(os.fstat(parent).st_uid == 0 and not os.fstat(parent).st_mode & 0o022)
    check([folder.st_uid, folder.st_gid] == owner and not folder.st_mode & 0o022)
    def mount(fd):
        with open("/proc/self/fdinfo/%d" % fd, encoding="ascii") as meta:
            for line in meta:
                if line.startswith("mnt_id:"):
                    return int(line.split()[1])
        raise ValueError()
    check(mount(server) == mount(parent))
    def stamp(name):
        try:
            item = os.stat(name, dir_fd=server, follow_symlinks=False)
        except FileNotFoundError:
            return None
        check(stat.S_ISREG(item.st_mode) and item.st_nlink == 1 and item.st_dev == folder.st_dev
              and [item.st_uid, item.st_gid] == owner and not item.st_mode & 0o022)
        return item.st_ino, item.st_ctime_ns, item.st_size
    names = [base + suffix for base in ("relaxkonos.db", "security-audit.db", "event-alerts.db")
             for suffix in ("", "-wal", "-journal")]
    entries = {name: stamp(name) for name in names}
    check(entries["relaxkonos.db"] is not None)
    def verify_sources():
        check(os.path.samestat(os.fstat(parent), os.lstat(root)))
        check(os.path.samestat(folder, os.stat("server", dir_fd=parent, follow_symlinks=False)))
        check(entries == {name: stamp(name) for name in names})
    fd = os.open(".", os.O_TMPFILE | os.O_RDWR, 0o600, dir_fd=parent)
    files = {}
    with os.fdopen(fd, "wb") as output:
        output.write((state["installationId"] + state["retainedIdentitySha256"]).encode("ascii"))
        for name, meta in entries.items():
            if meta is None or (not name.endswith(".db") and not meta[2]):
                continue
            check(entries[name.removesuffix("-wal").removesuffix("-journal")] is not None)
            # Open only a checked regular inode, even if the service directory changes.
            handle = os.open(name, os.O_PATH | os.O_NOFOLLOW, dir_fd=server)
            info = os.fstat(handle)
            check(stat.S_ISREG(info.st_mode) and (info.st_ino, info.st_ctime_ns, info.st_size) == meta
                  and info.st_dev == folder.st_dev and info.st_nlink == 1 and mount(handle) == mount(server))
            part = hashlib.sha256()
            with open("/proc/self/fd/%d" % handle, "rb") as source:
                for block in iter(lambda: source.read(1024 * 1024), b""):
                    part.update(block)
                    output.write(block)
                check(source.tell() == meta[2])
            os.close(handle)
            files[name] = [meta[2], part.hexdigest()]
        output.flush()
        os.fsync(fd)
        # A POSIX byte-range lock conflicts with SQLite's shared database
        # lock in both rollback and WAL mode. Acquire after all reads:
        # closing any descriptor for the same inode drops process locks.
        for name, meta in entries.items():
            if meta is None or not name.endswith(".db"):
                continue
            handle = os.open(name, os.O_PATH | os.O_NOFOLLOW, dir_fd=server)
            info = os.fstat(handle)
            check(stat.S_ISREG(info.st_mode) and info.st_nlink == 1 and info.st_dev == folder.st_dev
                  and mount(handle) == mount(server) and (info.st_ino, info.st_ctime_ns, info.st_size) == meta)
            locked = os.open("/proc/self/fd/%d" % handle, os.O_RDWR)
            os.close(handle)
            fcntl.lockf(locked, fcntl.LOCK_EX | fcntl.LOCK_NB)
            os.set_inheritable(locked, True)
        verify_sources()
        # Reinstall can verify intact originals against a durable claim even
        # without a snapshot. It must never find a snapshot without a claim.
        state["purgeDatabase"] = dict(owner=owner, files=files)
        registration = publish(state)
        os.link("/proc/self/fd/%d" % fd, ".purge-sqlite", dst_dir_fd=parent)
        linked = os.fstat(fd)
        os.fsync(parent)
        current = os.stat(".purge-sqlite", dir_fd=parent, follow_symlinks=False)
        check(os.path.samestat(linked, current) and current.st_nlink == 1 and
              current.st_ctime_ns == linked.st_ctime_ns and current.st_size == linked.st_size)
        verify_registration(*registration)
        verify_sources()

def private(name, expected=None):
    with os.fdopen(os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), "rb") as stream:
        info = os.fstat(stream.fileno())
        if (not stat.S_ISREG(info.st_mode) or info.st_uid or info.st_nlink != 1 or info.st_mode & 0o077 or
                (expected is not None and not os.path.samestat(info, expected))):
            raise ValueError()
        raw = stream.read(65537)
        if len(raw) > 65536 or not os.path.samestat(info, os.lstat(name)):
            raise ValueError()
        return raw

def verify_registration(written, encoded):
    if private(path, written) != encoded or hashlib.sha256(private(identity)).hexdigest() != digest:
        raise ValueError()

def publish(document):
    encoded = (json.dumps(document, separators=(",", ":")) + "\n").encode("ascii")
    if len(encoded) > 65536:
        raise ValueError()
    with tempfile.NamedTemporaryFile(dir=root, delete=False) as out:
        out.write(encoded)
        out.flush()
        os.fsync(out.fileno())
        written = os.fstat(out.fileno())
    os.replace(out.name, path)
    os.fsync(os.open(root, os.O_DIRECTORY | os.O_RDONLY | os.O_NOFOLLOW))
    verify_registration(written, encoded)
    return written, encoded

root = os.path.dirname(path)
identity = os.path.join(root, "deployment", "server.env")
try:
    state = json.loads(private(path))
    digest = hashlib.sha256(private(identity)).hexdigest()
    if action == "stage":
        if state["installed"] is not False or state["retainedIdentitySha256"] != digest or state["purgeDatabase"] is not None:
            sys.exit(70)
        stage(root, state)
        # Keep the same PID and inherited locks until removal finishes.
        os.execvp("rm", ["rm", "-rf", "--", os.path.join(root, "server")])
    else:
        state.update(installed=False, previousVersion=None, retainedIdentitySha256=digest, purgeDatabase=None)
        publish(state)
except (KeyError, ValueError, TypeError, RecursionError, OSError):
    sys.exit("Stopped database files or registration could not be secured. Database removal refused.")
PY
}

# Keep the next recovery material until the preceding directory change is
# durable. A global sync cannot report an error on this particular directory.
sync_purge_directory() {
  python3 -I - "$1" <<'PY'
import os, sys
fd = os.open(sys.argv[1], os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
try:
    os.fsync(fd)
finally:
    os.close(fd)
PY
}

remove_system_data() {
  [[ $REMOVE_DATA == true ]] || exit 66
  check_removal remaining
  # If the last ledger check refuses deletion, the verified binaries
  # are already gone. A normal reinstall must be able to reuse this data.
  mark_uninstalled
  confirm_purge_step data
  # Report the approval even if the first local purge action subsequently fails.
  printf approved >&3 || exit 66
  check_samba_scope
  check_fixed_proxy remove || exit 70
  # Do not delete the reinstallation identity as a side effect of a
  # failed directory walk. Stop at the first failed target, and never
  # include an independent Guardian in the final removal.
  [[ -d $DATA_ROOT && ! -L $DATA_ROOT && -d $DATA_ROOT/deployment && ! -L $DATA_ROOT/deployment ]] || exit 70
  local entry
  shopt -s dotglob nullglob
  for entry in "$DATA_ROOT"/*; do
    case "$entry" in
      "$DATA_ROOT/.purge-sqlite"|"$DATA_ROOT/proxy-server") exit 70 ;;
      "$DATA_ROOT/install-state.json"|"$DATA_ROOT/deployment"|"$DATA_ROOT/server") continue ;;
      "$DATA_ROOT/guardian") if [[ $KEEP_GUARDIAN == true ]]; then continue; fi ;;
    esac
    rm -rf -- "$entry" || exit 70
  done
  for entry in "$DATA_ROOT/deployment"/*; do
    [[ $entry == "$DATA_ROOT/deployment/server.env" ]] && continue
    rm -rf -- "$entry" || exit 70
  done
  mark_uninstalled stage || exit 70
  [[ ! -e $DATA_ROOT/server && ! -L $DATA_ROOT/server ]] || exit 70
  if [[ $KEEP_GUARDIAN == true ]]; then
    [[ -f "$DATA_ROOT/guardian/program/RelaxKonOS.Guardian.Agent" ]] &&
      systemctl is-active --quiet relaxkonos-guardian.service || exit 70
  fi
  for entry in "$DATA_ROOT"/*; do
    [[ $entry == "$DATA_ROOT/install-state.json" || $entry == "$DATA_ROOT/deployment" || $entry == "$DATA_ROOT/.purge-sqlite" ||
       ( $KEEP_GUARDIAN == true && $entry == "$DATA_ROOT/guardian" ) ]] || exit 70
  done
  for entry in "$DATA_ROOT/deployment"/*; do
    [[ $entry == "$DATA_ROOT/deployment/server.env" ]] || exit 70
  done
  sync_purge_directory "$DATA_ROOT" || exit 70
  rm -- "$DATA_ROOT/.purge-sqlite" || exit 70
  sync_purge_directory "$DATA_ROOT" || exit 70
  rm -- "$DATA_ROOT/deployment/server.env" || exit 70
  sync_purge_directory "$DATA_ROOT/deployment" || exit 70
  rmdir -- "$DATA_ROOT/deployment" || exit 70
  sync_purge_directory "$DATA_ROOT" || exit 70
  rm -- "$DATA_ROOT/install-state.json" || exit 70
  sync_purge_directory "$DATA_ROOT" || exit 70
  if [[ $KEEP_GUARDIAN == false ]]; then
    rmdir -- "$DATA_ROOT" || exit 70
    sync_purge_directory "$(dirname -- "$DATA_ROOT")" || exit 70
  fi
}

system_uninstall_step() {
  case "$1" in
    freeze) freeze_system ;;
    revision) check_removal ;;
    independence|bookmarks|browser.history|git.credentials.*|git.history.*|proxy.profiles.*|proxy.subscriptions.*|proxy.inbound.*|proxy.principals.*|proxy.inbound-subscriptions.*|proxy.inbound-drafts.*|proxy.inbound-retirement.*|tunnels.definitions.*|tunnels.profiles.*|application-deployments.definition-backup.*|docker.compose-sources.*|application-deployments.instances.*|certificates.leaves.*|webserver.nginx-retained.*) require_stopped "${frozen_units[@]}"; check_removal ;;
    components) cleanup_selected_components ;;
    verify-components) verify_component_batch ;;
    guardian) remove_system_guardian ;;
    programs) remove_system_programs ;;
    data) remove_system_data ;;
    *) exit 66 ;;
  esac
}

# The installed coordinator runs as the service account. Only this locked,
# privileged engine may persist a grant, supply a prior receipt or consume it.
# A running record is deliberately never sufficient to skip maintenance.
platform_journal() {
  python3 -I - "$1" "$INSTALL_ROOT" "$DATA_ROOT" "$removal_revision" "$retention" "$choice" \
    "$REMOVE_COMPONENTS" "$business_csv" "${plan_id:-$resume_plan}" "${2:-}" "${3:-}" <<'PY'
import hashlib, json, os, re, stat, sys, tempfile

action, program, data, revision, retention, guardian, components, targets, plan, proof, payload = sys.argv[1:]
scope = dict(planId=plan, revision=revision, retention=retention, guardian=guardian, components=components, businessTargets=targets.split(",") if targets else [])
directory = '/var/lib/relaxkonos-deployment'
path = directory + '/uninstall.json'

def require(condition):
    if not condition:
        raise ValueError()

def regular(file, private):
    fd = os.open(file, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, 'rb') as stream:
        info = os.fstat(fd)
        require(stat.S_ISREG(info.st_mode) and not info.st_uid and info.st_nlink == 1 and
                not info.st_mode & (0o077 if private else 0o022) and info.st_size <= 65536)
        content = stream.read(65537)
        require(len(content) == info.st_size and os.path.samestat(info, os.lstat(file)))
        return content

try:
    require(re.fullmatch(r'uplan-[a-f0-9]{32}', plan))
    for root in (program, data):
        require(os.path.commonpath([root, directory]) not in (directory, root))
    for parent in ('/var', '/var/lib', directory):
        if parent == directory and action == 'begin' and not os.path.lexists(parent):
            os.mkdir(parent, 0o700)
        info = os.lstat(parent)
        require(stat.S_ISDIR(info.st_mode) and not info.st_uid and not info.st_mode & 0o022)
    record = dict(scope=scope, state='running')
    if action != 'begin':
        content = regular(path, True)
        last = json.loads(content)
        require(last['scope'] == scope)
    if action in ('load', 'claim'):
        require(components in ('','mihomo','smb','smb,mihomo') and not targets and last['state'] == 'finished')
        prior = last['receipt']
        require(prior['planId'] == plan and prior['planRevision'] == revision and prior['succeeded'] is False
                and prior['recoveryMaterialPreserved'] is True and len(prior['failed']) == 1)
        failure = prior['failed'][0]
        verification = (components and failure['stage'] == 'VerifyComponentReceipts'
                        and failure['targetId'] == 'batch.' + components
                        and failure['errorCode'] == 'uninstall.system_verify-components_failed')
        # A purge refusal precedes the very first program approval. A generic
        # I/O failure, a missing receipt or a partial program removal cannot resume.
        refused = (retention == 'delete' and guardian in ('absent', 'remove')
                   and failure['stage'] == 'RemovePrograms' and failure['errorCode'] == 'uninstall.system_purge_drift'
                   and failure['targetId'] == ('executor.guardian' if guardian == 'remove' else 'platform.binaries')
                   and len(prior['completed']) == (5 if components else 3)
                   and all(row['stage'] != 'RemovePrograms' for row in prior['completed']))
        require(verification or refused)
        if components:
            folder = data + '/server/deployment'
            require(stat.S_ISDIR(os.lstat(folder).st_mode))
            local = regular(folder + '/component-cleanup.json', False)
            require(last['proof'] == 'cleanup-ok ' + hashlib.sha256(local).hexdigest().upper())
        else:
            require(last['proof'] == '')
        stamp = hashlib.sha256(content).hexdigest()
        if action == 'load':
            print(stamp, last['proof'].split()[1] if components else 'none', json.dumps(prior, separators=(',', ':')))
            sys.exit(0)
        require(stamp == proof)
    elif action == 'finish':
        require(last == record)
        completed = json.loads(payload)
        require(completed['planId'] == plan and completed['planRevision'] == revision)
        record.update(state='finished', receipt=completed, proof=proof)
    else:
        require(action == 'begin')
        if os.path.lexists(path):
            regular(path, True)
    temporary = tempfile.NamedTemporaryFile(dir=directory, delete=False)
    try:
        with temporary as out:
            out.write(json.dumps(record, separators=(',', ':')).encode())
            out.flush()
            os.fsync(out.fileno())
        os.replace(out.name, path)
    except OSError:
        os.unlink(temporary.name)
        raise
    fd = os.open(directory, os.O_RDONLY | os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)
except (OSError, ValueError, KeyError, TypeError, IndexError):
    print('Uninstall authorization or previous receipt could not be verified.', file=sys.stderr)
    sys.exit(66)
PY
}

# Recheck before executing the installed coordinator. Drop to the service
# account with no inherited descriptors, deployment environment or secrets.
check_removal
retention=retain
if [[ $REMOVE_DATA == true ]]; then retention=delete; fi
steps=(freeze revision independence)
action=coordinate-system-uninstall
confirmation=
if [[ -n $resume_plan ]]; then
  prior=$(platform_journal load) || exit 66
  read -r stamp digest prior_receipt <<< "$prior"
  action=resume-system-uninstall
  if [[ -n $REMOVE_COMPONENTS ]]; then
    [[ $digest =~ ^[0-9A-F]{64}$ ]] || exit 66
    confirmation="cleanup-ok $digest"
    steps+=(verify-components)
  else
    [[ $digest == none ]] || exit 66
  fi
elif [[ -n $REMOVE_COMPONENTS ]]; then
  steps+=(components verify-components)
fi
for target in "${business_targets[@]}"; do
  if [[ $target == browser.bookmarks ]]; then steps+=(bookmarks); else steps+=("$target"); fi
done
if [[ $choice == remove ]]; then steps+=(guardian); fi
steps+=(programs)
if [[ $REMOVE_DATA == true ]]; then steps+=(data); fi
coproc SYSTEM_PLAN {
  exec python3 -I -c '
import os,pwd,subprocess,sys
account = subprocess.check_output(["systemctl","show","relaxkonos-server.service","-p","User","--value"], text=True).strip()
owner = pwd.getpwnam(account)
os.chdir("/")
os.closerange(3, 1048576)
# The installed policy, account and membership were checked before freeze.
groups = []
if any(item.startswith(("cps-", "dpl-")) for item in sys.argv[7].split(",")):
    import grp
    docker = grp.getgrnam("docker")
    if owner.pw_uid == 0 or docker.gr_gid <= 0 or account not in docker.gr_mem:
        sys.exit(66)
    groups.append(docker.gr_gid)
if owner.pw_uid:
    os.setgroups(groups)
os.setgid(owner.pw_gid)
os.setuid(owner.pw_uid)
binary = os.path.realpath(sys.argv[4]+"/current/server/RelaxKonOS.Server")
os.execve(binary, [binary,sys.argv[8],*sys.argv[1:8]], {"PATH":"/usr/bin:/bin"})
' "$removal_revision" "$retention" "$choice" "$INSTALL_ROOT" "$DATA_ROOT" "${REMOVE_COMPONENTS:-none}" "$business_selection" "$action"
}
coordinator=$SYSTEM_PLAN_PID
exec {reader}<&"${SYSTEM_PLAN[0]}" {writer}>&"${SYSTEM_PLAN[1]}"
if [[ -n $resume_plan ]]; then printf '%s\n' "$prior_receipt" >&"$writer"; fi
status=0
result=0
data_approval=
IFS= read -r -t 30 -n 16384 -u "$reader" line || exit 66
[[ $line == "plan "* ]] || exit 66
plan_id=$(python3 -I - "$removal_revision" "$retention" "$choice" "${REMOVE_COMPONENTS:-none}" "$business_csv" "${line#plan }" <<'PY'
import json, re, sys
revision, retention, guardian, components, targets, line = sys.argv[1:]
plan = json.loads(line)
identifier = plan["planId"]
if not re.fullmatch("uplan-[0-9a-f]{32}", identifier) or plan != dict(
        planId=identifier, revision=revision, retention=retention, guardian=guardian, components=components, businessTargets=targets.split(",") if targets else []):
    sys.exit(66)
print(identifier)
PY
) || exit 66
if [[ -n $resume_plan ]]; then
  [[ $plan_id == "$resume_plan" ]] || exit 66
else
  platform_journal begin || exit 66
fi
for step in "${steps[@]}"; do
  IFS= read -r -t 30 -n 16384 -u "$reader" line || exit 66
  # A blocked post-stop ledger inspection fails revision even when the
  # engine confirmed the system installation. No independence request follows.
  if [[ $step == independence && ( $retention == delete || $business_selection != none ) && $line == "receipt "* ]]; then
    result=66
    step=revision
    break
  fi
  if [[ -n $last_business && $line == "receipt "* ]]; then
    result=66
    step=$last_business
    break
  fi
  last_business=
  [[ $line == "$step" ]] || exit 66
  # Keep errexit inside the action. An if-condition around a shell
  # function would suppress errexit even inside nested calls.
  set +e
  if [[ $step == components ]]; then
    confirmation=$(set -e; system_uninstall_step "$step")
    result=$?
  elif [[ $step == data ]]; then
    data_approval=$(set -e; system_uninstall_step data 3>&1 >&2)
    result=$?
  else
    (set -e; system_uninstall_step "$step")
    result=$?
  fi
  set -e
  if (( result == 0 )); then
    if [[ $step == freeze && -n $resume_plan ]]; then
      platform_journal claim "$stamp" || exit 66
    fi
    if [[ $step == revision ]]; then
      printf 'revision %s\n' "$removal_revision" >&"$writer"
    else
      advance_business_preflight "$step"
      printf '%s ok\n' "$step" >&"$writer"
    fi
  else
    printf '%s failed\n' "$step" >&"$writer"
    break
  fi
done
if [[ $line != "receipt "* ]]; then
  IFS= read -r -t 30 -n 16384 -u "$reader" line && [[ $line == "receipt "* ]] || exit 66
fi
wait "$coordinator" || status=$?
(( (result == 0 && status == 0) || (result != 0 && status == 66) )) || exit 66
python3 -I - "$plan_id" "$removal_revision" "$choice" "$retention" "$REMOVE_COMPONENTS" "$resume_plan" "$result" "$step" "$business_csv" "$data_approval" "${line#receipt }" <<'PY' || exit 66
import json, sys
plan, revision, guardian, retention, components, resume, result, last, targets, data_approval, line = sys.argv[1:]
receipt = json.loads(line)
expected = [("freeze","FreezeConflictingWrites",plan), ("revision","ReverifyPlanRevision",revision),
            ("independence","VerifyRetainedIndependence",plan)]
if components:
    expected.extend([("components","ProcessExplicitComponents","batch."+components),
                     ("verify-components","VerifyComponentReceipts","batch."+components)])
for target in targets.split(",") if targets else []:
    expected.append(("bookmarks" if target == "browser.bookmarks" else target, "ProcessExplicitBusinessData",target))
if guardian == "remove":
    expected.append(("guardian","RemovePrograms","executor.guardian"))
expected.append(("programs","RemovePrograms","platform.binaries"))
if retention == "delete":
    expected.append(("data","CleanPlatformData","platform.data"))
def require(ok):
    if not ok:
        sys.exit(66)
require(receipt["planId"] == plan and receipt["planRevision"] == revision and receipt["succeeded"] is (result == "0"))
require(data_approval in ("", "approved") and receipt.get("recoveryMaterialPreserved") is (not data_approval))
require(result != "0" or bool(data_approval) == (retention == "delete"))
groups = {"Completed":[], "Failed":[], "NotExecuted":[]}
status = "Completed"
for name, stage, target in expected:
    if resume and name == "components":
        groups["Completed"].append((stage, target, "SkippedAlreadyCompleted"))
        continue
    if result != "0" and name == last:
        status = "Failed"
    groups[status].append((stage, target, status))
    if status == "Failed":
        status = "NotExecuted"
for key, group in (("completed","Completed"),("failed","Failed"),("notExecuted","NotExecuted")):
    require([(row["stage"], row["targetId"], row["status"]) for row in receipt[key]] == groups[group])
print("uninstall-execution " + json.dumps(receipt,separators=(",",":")))
PY
if [[ -z $resume_plan || $step != freeze ]]; then
  platform_journal finish "$confirmation" "${line#receipt }" || exit 66
fi
if (( result != 0 )); then exit "$result"; fi
if [[ $REMOVE_DATA == false ]]; then
  echo "RelaxKonOS services and program files were removed. Data was kept at: $DATA_ROOT"
elif [[ $choice == keep ]]; then
  echo 'Removed platform data. Independent Guardian and its state remain active.'
else
  echo 'RelaxKonOS services, program files, and data were removed.'
fi
