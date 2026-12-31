#!/usr/bin/env bash
# Generated standalone launcher. Edit deployment/launcher/src/linux/ fragments.
# RelaxKonOS remote deployment launcher (Linux).
#
# This is the only thing a client executes over SSH. It accepts a fixed action set and a
# structured request; it never accepts an arbitrary command, script path, service name or
# delete path. The package and this launcher are uploaded into one private staging directory,
# and package paths are derived from its own location. The journal has a fixed account-wide path
# so reconnects and two separately staged clients see the same operation records and write lock.
#
# It validates the request, takes a per-installation write lock, keeps a persistent operation
# record and event stream, invokes the existing deployment engine, and prints machine-readable
# JSON Lines on stdout. Engine stdout/stderr is captured as a restricted diagnostic attachment.
set -euo pipefail

protocol_version=1
sudo_requested=false
sudo_password=
elevation_method=sudo
run_privileged() {
  # Neither authentication method passes the password to the engine, even with NOPASSWD.
  #
  # The elevated command must also reach the host's administrative tools by name. util-linux `su` keeps
  # the caller's environment, and a non-login SSH session's PATH routinely stops before `sbin` (Debian:
  # /usr/local/bin:/usr/bin:/bin:/usr/games); the engine would then run as root without `/usr/sbin` and
  # its `command -v` probe would report installed tools such as `visudo` as missing. sudoers need not set
  # `secure_path` either, so both methods are given the standard directories in front of whatever the
  # account already had — the standard ones keep precedence, and a tool installed elsewhere is kept.
  local privileged_path='/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin'
  local script='export PATH='"$privileged_path"':"$PATH"; exec "$@" </dev/null'
  if [[ ${elevation_method:-sudo} == su ]]; then
    local command
    printf -v command '%q ' bash -c "$script" bash "$@"
    su --shell /bin/bash --command "exec $command" root <<< "$sudo_password"
  else
    sudo -S -k -p '' -- bash -c "$script" bash "$@" <<< "$sudo_password"
  fi
}
authenticate_sudo() {
  [[ $sudo_requested == true ]] || return 0
  [[ $options_mode == linuxSystem || $operation_kind == probe ]] || launcher_fail invalid_request "Privilege elevation is only supported for Linux System Mode"
  elevation_method=sudo
  if command -v sudo >/dev/null && run_privileged true >/dev/null 2>&1; then
    return 0
  fi
  elevation_method=su
  if command -v su >/dev/null && run_privileged true >/dev/null 2>&1; then
    return 0
  fi
  launcher_fail elevation_required "管理员提权失败：请提供有 sudo 权限的当前账号密码，或可通过 su 提权的 root 密码。"
}
script_raw=${BASH_SOURCE[0]}
staging_root=$(cd -- "$(dirname -- "$script_raw")" && pwd -P)
request_path=$staging_root/request.json
package_root=$staging_root/package
if (( EUID == 0 )); then
  journal_root=/var/lib/relaxkonos-deployment
else
  journal_root=${XDG_STATE_HOME:-$HOME/.local/state}/relaxkonos-deployment
fi
operations_root=$journal_root/operations
lock_path=$journal_root/deploy.lock

# --- journal -----------------------------------------------------------------------------------
# stdout carries only JSON Lines; every human-readable message goes to stderr so a client can
# parse the stream without filtering engine noise.
launcher_stdout() { printf '%s\n' "$1"; }
launcher_note() { printf '%s\n' "$*" >&2; }
launcher_fail() { # problemCode safeMessage exitCode
  local code=$1 message=$2 code_exit=${3:-2}
  emit_rejection "$code" "$message"
  exit "$code_exit"
}

json_escape() { local s=$1; s=${s//\\/\\\\}; s=${s//\"/\\\"}; s=${s//$'\n'/ }; printf '%s' "$s"; }
json_string_or_null() { [[ -n ${1:-} ]] && printf '"%s"' "$(json_escape "$1")" || printf 'null'; }
json_or_null() { [[ -n ${1:-} ]] && printf '%s' "$1" || printf 'null'; }
json_number_or_null() { [[ -n ${1:-} ]] && printf '%s' "$1" || printf 'null'; }
now_utc() { date -u +%Y-%m-%dT%H:%M:%SZ; }

operation_id=
operation_kind=
installation_id=
sequence=0
record_state=queued
record_phase=queued
record_progress=
record_problem=
record_message=
record_cancellable=false
record_result=
record_snapshot=
record_probe=
started_at=
completed_at=
owns_request=false

ensure_journal() {
  [[ ! -L $staging_root ]] || launcher_fail invalid_request "staging directory must not be a symbolic link"
  [[ -d $staging_root && -O $staging_root ]] || launcher_fail invalid_request "staging directory must be owned by the invoking account"
  local mode
  mode=$(stat -c %a -- "$staging_root")
  (( mode % 100 / 10 == 0 && mode % 10 == 0 )) || launcher_fail invalid_request "staging directory must not be group- or world-writable"
  [[ ! -L $journal_root ]] || launcher_fail invalid_request "deployment journal must not be a symbolic link"
  (umask 077; mkdir -p -- "$operations_root")
  [[ -O $journal_root && -O $operations_root && ! -L $operations_root ]] \
    || launcher_fail invalid_request "deployment journal must be owned by the invoking account"
  chmod 700 -- "$journal_root" "$operations_root"
}
events_path() { printf '%s/%s.jsonl' "$operations_root" "$operation_id"; }
record_path() { printf '%s/%s.json' "$operations_root" "$operation_id"; }
digest_path() { printf '%s/%s.digest' "$operations_root" "$operation_id"; }
diagnostics_path() { printf '%s/%s.log' "$operations_root" "$operation_id"; }

write_record() {
  local temporary; temporary="$(record_path).new"
  umask 077
  printf '{"schemaVersion":%s,"operationId":"%s","installationId":%s,"kind":"%s","phase":"%s","state":"%s","sequence":%s,"timestampUtc":"%s","progress":%s,"problemCode":%s,"safeMessage":%s,"cancellable":%s,"startedAtUtc":%s,"completedAtUtc":%s,"result":%s,"snapshot":%s,"probe":%s}\n' \
    "$protocol_version" "$operation_id" "$(json_string_or_null "$installation_id")" "$operation_kind" \
    "$record_phase" "$record_state" "$sequence" "$(now_utc)" "$(json_number_or_null "$record_progress")" \
    "$(json_string_or_null "$record_problem")" "$(json_string_or_null "$record_message")" \
    "$record_cancellable" "$(json_string_or_null "$started_at")" "$(json_string_or_null "$completed_at")" \
    "$(json_or_null "$record_result")" "$(json_or_null "$record_snapshot")" "$(json_or_null "$record_probe")" > "$temporary"
  chmod 600 "$temporary"; mv -f -- "$temporary" "$(record_path)"
}

# Cancellable phases mirror ServerDeploymentLifecycle: only the safe points before the critical
# section may be cancelled, so a client can rely on the flag rather than guessing.
phase_is_cancellable() {
  case "$1" in queued|validatingRequest|acquiringLock|preflight|staging|transferring|verifyingPackage|snapshotting) printf 'true';; *) printf 'false';; esac
}
# Phase transitions are monotonic by ordinal, so a client that reconnects can trust the record
# even when it missed intermediate events.
emit_event() { # phase state progress problemCode safeMessage
  local phase=$1 state=$2 progress=$3 problem=$4 message=$5
  [[ -z $problem || $problem == server-deployment.* ]] || problem=server-deployment.$problem
  sequence=$((sequence + 1))
  record_phase=$phase; record_state=$state; record_progress=$progress; record_problem=$problem; record_message=$message
  record_cancellable=$(phase_is_cancellable "$phase")
  case "$state" in succeeded|failed|cancelled|interrupted) record_cancellable=false;; esac
  local line
  line=$(printf '{"schemaVersion":%s,"operationId":"%s","installationId":%s,"kind":"%s","phase":"%s","state":"%s","sequence":%s,"timestampUtc":"%s","progress":%s,"problemCode":%s,"safeMessage":%s}' \
    "$protocol_version" "$operation_id" "$(json_string_or_null "$installation_id")" "$operation_kind" \
    "$phase" "$state" "$sequence" "$(now_utc)" "$(json_number_or_null "$progress")" \
    "$(json_string_or_null "$problem")" "$(json_string_or_null "$message")")
  printf '%s\n' "$line" >> "$(events_path)"
  launcher_stdout "$line"
  write_record
}
emit_rejection() { # problemCode safeMessage
  local problem=$1
  [[ $problem == server-deployment.* ]] || problem=server-deployment.$problem
  record_phase=failed; record_state=failed; record_problem=$problem; record_message=$2; record_cancellable=false
  completed_at=$(now_utc)
  if [[ $owns_request == true && $operation_id =~ ^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$ ]]; then
    write_record
  fi
  launcher_stdout "$(record_json_only)"
}
record_json_only() {
  printf '{"schemaVersion":%s,"operationId":"%s","installationId":%s,"kind":"%s","phase":"%s","state":"%s","sequence":%s,"timestampUtc":"%s","progress":%s,"problemCode":%s,"safeMessage":%s,"cancellable":%s,"startedAtUtc":%s,"completedAtUtc":%s,"result":%s,"snapshot":%s,"probe":%s}' \
    "$protocol_version" "$operation_id" "$(json_string_or_null "$installation_id")" "$operation_kind" \
    "$record_phase" "$record_state" "$sequence" "$(now_utc)" "$(json_number_or_null "$record_progress")" \
    "$(json_string_or_null "$record_problem")" "$(json_string_or_null "$record_message")" \
    "$record_cancellable" "$(json_string_or_null "$started_at")" "$(json_string_or_null "$completed_at")" \
    "$(json_or_null "$record_result")" "$(json_or_null "$record_snapshot")" "$(json_or_null "$record_probe")"
}

# --- request -----------------------------------------------------------------------------------
# The Linux host uses its standard Python 3 runtime for JSON and safe ZIP handling.
# No RID-specific client executable is uploaded or required.
deployment_python() {
  python3 - "$@" <<'PY'
import errno, hashlib, json, os, re, shutil, stat, sys, urllib.request, zipfile
from pathlib import Path
import datetime, ssl, subprocess, uuid, tempfile, time

def recovery_trusted(path):
    # Every ancestor must prevent non-root replacement, including symlink targets.
    resolved = path.resolve(strict=True)
    for item in [resolved, *resolved.parents]:
        info = item.stat()
        if info.st_uid != 0 or info.st_mode & 0o022:
            raise ValueError('Untrusted installation path: ' + str(item))
    return resolved

def recovery_state(root=Path("/opt/relaxkonos"), data=Path("/var/lib/relaxkonos"), config=Path("/etc/relaxkonos")):
    """Reconstruct only a verified, live installation at the fixed system paths."""
    if os.geteuid() != 0: raise ValueError('Recovery requires root or authenticated sudo')
    trusted = recovery_trusted
    state = data/'install-state.json'
    if state.exists() or state.is_symlink(): raise ValueError('An installation record already exists; use repair')
    trusted(root)
    if (root/'current').lstat().st_uid != 0: raise ValueError('Current version link is not root-owned')
    current = trusted(root/'current')
    if current.parent != root/'versions' or not re.fullmatch(r'[0-9A-Za-z][0-9A-Za-z.+_-]{0,127}', current.name):
        raise ValueError('Current version does not point to a managed version directory')
    def show(unit, field):
        return subprocess.check_output(['systemctl','show',unit,'--property='+field,'--value'],text=True).strip()
    environment = dict(line.split('=',1) for line in trusted(config/'server.env').read_text().splitlines() if line and not line.startswith('#') and '=' in line)
    enabled = environment.get('GuardianAgent__Enabled')
    if enabled not in ('true','false'): raise ValueError('Guardian selection is missing from host configuration')
    for unit, folder, executable, user in (
        ('relaxkonos-server.service','server','RelaxKonOS.Server','relaxkonos-server'),
        ('relaxkonos-guardian.service','guardian','RelaxKonOS.Guardian.Agent','')):
        if folder == 'guardian' and enabled == 'false': continue
        binary = trusted(current/folder/executable)
        with binary.open('rb') as binary_stream: magic = binary_stream.read(4)
        if magic != b'\x7fELF': raise ValueError('Invalid deployed executable: ' + executable)
        trusted(Path(show(unit,'FragmentPath')))
        if show(unit,'ActiveState') != 'active' or show(unit,'User') not in ({user} if user else {'','root'}):
            raise ValueError('Service is inactive or has an unexpected account: ' + unit)
        if ('path='+str(binary)+' ;') not in show(unit,'ExecStart'):
            raise ValueError('Unexpected service executable: ' + unit)
    trusted(current/'privileged-helper/RelaxKonOS.PrivilegedHelper')
    if Path(show('relaxkonos-server.service','WorkingDirectory')).resolve() != current/'server':
        raise ValueError('Unexpected server working directory')
    environment = dict(line.split('=',1) for line in trusted(config/'server.env').read_text().splitlines() if line and not line.startswith('#') and '=' in line)
    if environment.get('Storage__DatabasePath') != str(data/'server/relaxkonos.db'):
        raise ValueError('Server database is outside the managed data directory')
    if not (data/'server/relaxkonos.db').is_file() or (current/'server/data').resolve() != data/'server':
        raise ValueError('Managed database or server data link is missing')
    listen = re.findall(r'(?:^|\s)ASPNETCORE_URLS=(https?://(?:127\.0\.0\.1|0\.0\.0\.0):[0-9]+)(?:\s|$)',show('relaxkonos-server.service','Environment'))
    if len(listen) != 1: raise ValueError('Unsupported or ambiguous server listening address')
    url = listen[0]; scheme, port = url.split('://')[0], int(url.rsplit(':',1)[1])
    if not 1 <= port <= 65535: raise ValueError('Invalid server port')
    certificate = 'none'
    if scheme == 'https':
        certificate_path = Path(environment.get('Kestrel__Certificates__Default__Path',''))
        if certificate_path != data/'server/certificates/bootstrap.pfx': raise ValueError('Unexpected TLS certificate path')
        # The server data directory is deliberately owned by the service account.
        # Validate the fixed TLS files themselves rather than demanding root ownership
        # of that writable parent, which would reject every normal installation.
        for item in (certificate_path.parent, certificate_path):
            info = item.lstat()
            if item.is_symlink() or info.st_uid != 0 or info.st_mode & 0o022:
                raise ValueError('Unexpected TLS file ownership or permissions')
        if not environment.get('Kestrel__Certificates__Default__Password'): raise ValueError('TLS credential is missing')
        certificate = 'custom' # Preserve the actual installed certificate; never rotate it during recovery.
    with urllib.request.urlopen(f'{scheme}://127.0.0.1:{port}/healthz',timeout=15,context=ssl._create_unverified_context()) as response:
        if response.status != 200: raise ValueError('Server health check failed')
    def access(suffix):
        lines = trusted(config/('privileged-helper-roots'+suffix)).read_text().splitlines()
        if not lines or any(not line.startswith('/') for line in lines): raise ValueError('Invalid file access policy')
        if lines == ['/']: return 'full'
        expected = ['/etc/relaxkonos',str(data)] + (['/root'] if suffix == '-root' else [])
        return 'restricted' if lines == expected else 'whitelist'
    docker = config/'docker-access-user'
    if docker.exists() and trusted(docker).read_text().strip() != 'relaxkonos-server': raise ValueError('Unexpected Docker access account')
    value = dict(schemaVersion=2,installed=True,mode='linuxSystem',installationId="rki-"+uuid.uuid4().hex,version=current.name,
                 previousVersion=None,installedAtUtc=datetime.datetime.now(datetime.timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ'),
                 installRoot=str(root),dataRoot=str(data),networkProfile='lan' if '0.0.0.0' in url else 'local',listenUrl=url,
                 certificateMode=certificate,fileAccess=access(''),administratorFileAccess=access('-administrator'),
                 rootFileAccess=access('-root'),dockerAccess=docker.exists(),guardianEnabled=enabled=='true',
                 autoStart=show('relaxkonos-server.service','UnitFileState')=='enabled')
    trusted(data)
    # Publish atomically without overwriting a record created by another operation.
    descriptor, temporary = tempfile.mkstemp(prefix='.recovery-',dir=data)
    try:
        with os.fdopen(descriptor,'w') as output:
            json.dump(value,output); output.flush(); os.fsync(output.fileno())
        os.link(temporary,state)
    finally: os.unlink(temporary)
    print('Verified installation recovered: '+current.name)

def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result: raise ValueError('duplicate JSON field')
        result[key] = value
    return result

def load(text): return json.loads(text, object_pairs_hook=unique)

def stream_digest(stream):
    digest = hashlib.sha256()
    while chunk := stream.read(1024*1024): digest.update(chunk)
    return digest.hexdigest()

def request(path):
    raw = Path(path).read_bytes()
    if not 0 < len(raw) <= 65536 or b'\n' in raw or b'\r' in raw: raise ValueError('request size/line')
    value = load(raw)
    root = {'schemaVersion', 'operationId', 'kind', 'options'}
    keys = {'source','network','retention','mode','version','packageUri','stagedPackageName',
            'packageDigest','remotePackagePath','expectedInstallationId','serverPort','fileAccess',
            'certificateMode','selfSignedIdentities','confirmed','language','releaseCatalogBaseUri','installRoot','dataRoot','configRoot','stateRoot','cacheRoot','fileRoots','administratorFileAccess','administratorFileRoots','rootFileAccess','rootFileRoots','dockerAccess','allowUnsupportedSystem','addFirewallRule','removeComponents','guardianEnabled','autoStart','removeFirewallRules'}
    if type(value) is not dict or set(value) - root: raise ValueError('request fields')
    if type(value.get('schemaVersion')) is not int or value['schemaVersion'] != 1: raise ValueError('schema')
    if not isinstance(value.get('operationId'), str) or not re.fullmatch(r'[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}',value['operationId']): raise ValueError('id')
    if value.get('kind') not in {'probe','install','upgrade','repair','configure','firewall','uninstall','status','rollback'}: raise ValueError('kind')
    options = value.get('options')
    if options is not None:
        if type(options) is not dict or set(options) - keys: raise ValueError('options fields')
        for key in ('source','network'):
            if type(options.get(key)) is not str: raise ValueError('required string')
        for key, item in options.items():
            if key in ('confirmed','dockerAccess','allowUnsupportedSystem','addFirewallRule','removeFirewallRules'): valid = type(item) is bool
            elif key in ('fileRoots','administratorFileRoots','rootFileRoots'): valid = item is None or type(item) is list and len(item) <= 128 and all(type(p) is str and p.startswith('/') and not any(ord(c)<32 for c in p) for p in item)
            elif key in ('guardianEnabled','autoStart'): valid = item is None or type(item) is bool
            elif key == 'serverPort': valid = item is None or type(item) is int
            elif key in ('source','network','retention'): valid = type(item) is str
            else: valid = item is None or type(item) is str
            if not valid or isinstance(item,str) and any(ord(c)<32 for c in item): raise ValueError('option type')
    return value

class HttpsRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, url):
        if not url.startswith('https://'): raise ValueError('HTTPS required')
        return super().redirect_request(req, fp, code, msg, headers, url)

def download(url, path, limit, request_path=None):
    if not isinstance(url,str) or not url.startswith('https://'): raise ValueError('HTTPS required')
    opener = urllib.request.build_opener(HttpsRedirect)
    with opener.open(url, timeout=60) as source, open(path,'xb') as target:
        total = 0
        length = source.headers.get('Content-Length')
        length = int(length) if length and length.isdigit() and 0 <= int(length) <= limit else None
        last_report = 0
        def report(force=False, active=True):
            nonlocal last_report
            now = time.monotonic()
            if request_path and (force or now - last_report >= 0.25):
                progress_path = Path(request_path).parent / 'transfer.json'
                temporary = progress_path.with_suffix('.tmp')
                try:
                    temporary.write_text(json.dumps({'operationId': request(request_path)['operationId'], 'bytes': total, 'total': length, 'active': active}), encoding='utf-8')
                    os.replace(temporary, progress_path)
                except OSError:
                    pass  # Advisory progress must never abort the package download.
                last_report = now
        report(True)
        while chunk := source.read(1024*1024):
            total += len(chunk)
            if total > limit: raise ValueError('download too large')
            target.write(chunk)
            report()
        report(True, False)

def extract(source, runtime, kind, destination, archive, request_path=None):
    options = (request(request_path).get('options') or {}) if request_path else {}
    if source == 'directUrl':
        archive = str(destination) + '.zip'
        download(options['packageUri'], archive, 8*1024**3, request_path)
        with open(archive,'rb') as stream: digest = stream_digest(stream)
        if digest != options['packageDigest'].lower(): raise ValueError('release checksum mismatch')
    if source == 'officialStable':
        descriptor_path = str(destination) + '.json'
        suffix = runtime + '.json'
        download((options.get('releaseCatalogBaseUri') or 'https://downloads.relaxkon.com/relaxkonos/stable/latest').rstrip('/') + '/' + suffix, descriptor_path, 1024*1024)
        descriptor = load(Path(descriptor_path).read_text())
        if descriptor.get('schemaVersion') != 1 or descriptor.get('runtime') != runtime or descriptor.get('packageKind') != kind or not re.fullmatch('[0-9a-fA-F]{64}',descriptor.get('sha256','')): raise ValueError('descriptor')
        archive = str(destination) + '.zip'
        download(descriptor['url'],archive,8*1024**3,request_path)
        with open(archive,'rb') as stream: digest = stream_digest(stream)
        if digest != descriptor['sha256'].lower(): raise ValueError('official checksum mismatch')
    path = Path(archive)
    if not path.is_file() or path.is_symlink(): raise ValueError('ZIP file missing or unsafe')
    destination = Path(destination)
    if destination.exists() or destination.is_symlink(): raise ValueError('destination exists')
    with zipfile.ZipFile(path) as package:
        entries = package.infolist()
        if len(entries) > 20000 or sum(e.file_size for e in entries) > 8*1024**3: raise ValueError('package limits')
        if shutil.disk_usage(destination.parent).free < sum(e.file_size for e in entries) + 64*1024**2:
            raise OSError(errno.ENOSPC, 'Insufficient space for extracted package')
        seen = set()
        for entry in entries:
            name = entry.filename.rstrip('/')
            if not re.fullmatch(r'[A-Za-z0-9._/+\-]+',name) or any(p in ('','.', '..') for p in name.split('/')) or name.startswith('/') or name.casefold() in seen: raise ValueError('unsafe/duplicate ZIP path')
            seen.add(name.casefold())
            mode = (entry.external_attr >> 16) & 0o170000
            if mode not in (0, stat.S_IFREG,stat.S_IFDIR): raise ValueError('unsupported ZIP entry')
        manifest_entry = package.getinfo('manifest.json')
        if manifest_entry.file_size > 1024*1024: raise ValueError('manifest too large')
        manifest = load(package.read(manifest_entry))
        if manifest.get('schemaVersion') != 1 or manifest.get('runtime') != runtime or manifest.get('packageKind') != kind or not re.fullmatch(r'[0-9A-Za-z][0-9A-Za-z._-]{0,63}',manifest.get('version','')): raise ValueError('package kind/runtime/version')
        if source == 'officialStable' and manifest['version'] != descriptor.get('version'): raise ValueError('official version mismatch')
        required = ['payload/linux/server/RelaxKonOS.Server','payload/linux/guardian/RelaxKonOS.Guardian.Agent','deployment/verify-release-inventory.py']
        if kind == 'server': required += ['payload/linux/privileged-helper/RelaxKonOS.PrivilegedHelper','deployment/bootstrap/install-relaxkonos.sh','deployment/bootstrap/uninstall-relaxkonos.sh','deployment/linux/install-relaxkonos-services.sh','deployment/linux/install-relaxkonos-module-host.sh','payload/linux/server/module-host/RelaxKonOS.ServerModuleHost']
        required += ['deployment/user/relaxkon']
        files = {e.filename:e for e in entries if not e.is_dir()}
        missing = [name for name in required if name not in files]
        if missing: raise FileNotFoundError(errno.ENOENT, 'incomplete package: missing ' + ', '.join(missing))
        if source == 'officialStable':
            listed = manifest.get('files',[])
            if len({f['path'] for f in listed}) != len(listed) or set(files) != {'manifest.json'} | {f['path'] for f in listed}: raise ValueError('file inventory')
            for item in listed:
                entry = files[item['path']]
                with package.open(entry) as stream: digest = stream_digest(stream)
                if entry.file_size != item['length'] or digest != item['sha256'].lower(): raise ValueError('file checksum')
        destination.mkdir(mode=0o700)
        try:
            for name,entry in files.items():
                target = destination / name
                target.parent.mkdir(parents=True,exist_ok=True)
                with package.open(entry) as src, target.open('xb') as dst: shutil.copyfileobj(src,dst)
                target.chmod(0o700 if name.endswith('.sh') or name in required else 0o600)
        except BaseException:
            shutil.rmtree(destination, ignore_errors=True)
            raise

try:
    action, *args = sys.argv[1:]
    if action == 'validate': request(args[0])
    elif action == 'text':
        value = request(args[0]); key = args[1]
        item = value.get(key, (value.get('options') or {}).get(key))
        print(item if isinstance(item,str) else '',end='')
    elif action == 'token':
        value = request(args[0]); key = args[1]
        print(json.dumps(value.get(key, (value.get('options') or {}).get(key)),separators=(',',':')),end='')
    elif action == 'extract': extract(*args)
    elif action == 'recover': recovery_state(Path(args[0]), Path(args[1])) if args else recovery_state()
    else: raise ValueError('unsupported helper action')
except Exception as error:
    print('Deployment input rejected: ' + str(error),file=sys.stderr)
    sys.exit(75 if isinstance(error, FileNotFoundError) and 'incomplete package' in str(error) else
             73 if isinstance(error, OSError) and error.errno == errno.EDQUOT else
             74 if isinstance(error, OSError) and error.errno == errno.ENOSPC else 1)
PY
}

request_text=
read_request() {
  [[ -f $request_path && ! -L $request_path ]] || launcher_fail invalid_request "request file is missing"
  local size
  size=$(stat -c %s -- "$request_path")
  (( size > 0 && size <= 65536 )) || launcher_fail invalid_request "request file size is out of range"
  request_text=$(<"$request_path")
  [[ $request_text != *$'\n'* ]] || launcher_fail invalid_request "request must be a single line of JSON"
  [[ $request_text == \{*\} ]] || launcher_fail invalid_request "request must be a JSON object"
  command -v python3 >/dev/null || launcher_fail not_supported "Python 3 is required on the Linux server for JSON and ZIP handling"
  deployment_python validate "$request_path" >/dev/null 2>&1 \
    || launcher_fail invalid_request "request fields, types or JSON structure are invalid"
}
json_token() {
  deployment_python token "$request_path" "$1"
}
json_text() { deployment_python text "$request_path" "$1"; }
json_literal() { local token; token=$(json_token "$1"); printf '%s' "${token:-null}"; }

# A client may only send the fields of ServerDeploymentRequest/ServerDeploymentOptions. Anything
# else is rejected outright instead of being ignored, so a client cannot smuggle in a path, a
# command or a service name through an unrecognised key.
assert_request_keys() {
  local keys key
  keys=$(printf '%s' "$request_text" | grep -oE '"[A-Za-z][A-Za-z0-9]*"[[:space:]]*:' | sed -E 's/^"([^"]+)".*/\1/' | sort -u || true)
  while IFS= read -r key; do
    [[ -n $key ]] || continue
    case "$key" in
      schemaVersion|operationId|kind|options|source|network|retention|mode|version|packageUri|stagedPackageName|packageDigest|remotePackagePath|expectedInstallationId|serverPort|fileAccess|certificateMode|selfSignedIdentities|confirmed|language|releaseCatalogBaseUri|installRoot|dataRoot|configRoot|stateRoot|cacheRoot|fileRoots|administratorFileAccess|administratorFileRoots|rootFileAccess|rootFileRoots|dockerAccess|allowUnsupportedSystem|addFirewallRule|removeComponents|guardianEnabled|autoStart|removeFirewallRules) ;;
      *) launcher_fail invalid_request "unsupported request field: $key" ;;
    esac
  done <<< "$keys"
}

request_digest() { printf '%s' "$request_text" | sha256sum | cut -d' ' -f1; }

options_source=officialStable
options_add_firewall=false
firewall_status=null
options_network=loopback
options_retention=retain
options_remove_components=
options_mode=
options_version=
options_package_uri=
options_staged_name=
options_package_digest=
options_remote_path=
options_expected_installation_id=
options_server_port=
options_file_access=
options_certificate_mode=
options_self_signed_identities=
options_confirmed=false
options_language=auto
options_catalog=
options_install_root=
options_data_root=
options_config_root=
options_state_root=
options_cache_root=
options_administrator_access=
options_root_access=
options_docker=false
options_allow_unsupported=false

parse_request() {
  assert_request_keys
  local schema kind operation_raw
  schema=$(json_literal schemaVersion)
  [[ $schema == "$protocol_version" ]] || launcher_fail unsupported_protocol_version "the launcher does not support protocol version ${schema}"
  operation_raw=$(json_text operationId)
  [[ $operation_raw =~ ^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$ ]] || launcher_fail invalid_request "operationId must be a UUID"
  operation_id=${operation_raw,,}
  kind=$(json_text kind)
  case "$kind" in
    probe|install|upgrade|repair|configure|firewall|uninstall|status|rollback) ;;
    '') launcher_fail unknown_action "request kind is missing" ;;
    *) launcher_fail unknown_action "unsupported action: $kind" ;;
  esac
  operation_kind=$kind

  local value
  value=$(json_text source); [[ -n $value ]] && options_source=$value
  value=$(json_text network); [[ -n $value ]] && options_network=$value
  options_remove_components=$(json_text removeComponents)
  value=$(json_text retention); [[ -n $value ]] && options_retention=$value
  options_mode=$(json_text mode)
  options_version=$(json_text version)
  options_package_uri=$(json_text packageUri)
  options_staged_name=$(json_text stagedPackageName)
  options_package_digest=$(json_text packageDigest)
  options_remote_path=$(json_text remotePackagePath)
  options_expected_installation_id=$(json_text expectedInstallationId)
  local port_raw; port_raw=$(json_literal serverPort); [[ $port_raw != null ]] && options_server_port=$port_raw
  options_remove_firewall=$(json_literal removeFirewallRules)
  [[ $options_remove_firewall != true || $kind == firewall ]] || launcher_fail invalid_request "Firewall removal requires its dedicated action"
  if [[ $kind == firewall ]]; then
    [[ -n $options_expected_installation_id && $(json_literal confirmed) == true && $options_mode != linuxUser ]] || launcher_fail invalid_request "Review a system firewall action bound to the installation"
    [[ $options_remove_firewall != true || $(json_literal addFirewallRule) != true ]] || launcher_fail invalid_request "Choose one firewall action"
    [[ $options_remove_firewall == true || $(json_literal addFirewallRule) == true ]] || launcher_fail invalid_request "Choose one firewall action"
  fi
  options_auto_start=$(json_literal autoStart)
  case "$options_auto_start" in true|false|null) ;; *) launcher_fail invalid_request "autoStart must be boolean or null";; esac
  if [[ "$options_auto_start" != null && ( $kind != install && $kind != configure || $options_mode == linuxUser ) ]]; then launcher_fail invalid_request "Automatic startup requires system install or configure"; fi
  options_guardian_enabled=$(json_literal guardianEnabled)
  case "$options_guardian_enabled" in true|false|null) ;; *) launcher_fail invalid_request "guardianEnabled must be a boolean or null" ;; esac
  if [[ "$options_guardian_enabled" != null && $kind != install && $kind != configure ]]; then
    [[ $kind == uninstall && ( $options_mode == linuxUser || $options_mode == linuxSystem ) && $options_guardian_enabled == true && -z $options_remove_components ]] ||
      launcher_fail invalid_request "Keeping Guardian requires a Linux uninstall without component removal"
  fi
  if [[ $kind == configure && ( -z $options_server_port || $(json_literal confirmed) != true ) ]]; then launcher_fail invalid_request "Configure requires port and confirmation"; fi
  options_file_access=$(json_text fileAccess)
  options_certificate_mode=$(json_text certificateMode)
  options_self_signed_identities=$(json_text selfSignedIdentities)
  options_language=$(json_text language); options_language=${options_language:-auto}
  options_catalog=$(json_text releaseCatalogBaseUri)
  options_install_root=$(json_text installRoot)
  options_data_root=$(json_text dataRoot)
  options_config_root=$(json_text configRoot)
  options_state_root=$(json_text stateRoot)
  options_cache_root=$(json_text cacheRoot)
  options_administrator_access=$(json_text administratorFileAccess)
  options_root_access=$(json_text rootFileAccess)
  [[ $(json_literal addFirewallRule) != true ]] || options_add_firewall=true
  if [[ $options_add_firewall == true && $kind != install && $kind != upgrade && $kind != repair && $kind != firewall ]]; then launcher_fail invalid_request "Firewall changes require install, upgrade or repair"; fi
  [[ $(json_literal dockerAccess) != true ]] || options_docker=true
  [[ $(json_literal allowUnsupportedSystem) != true ]] || options_allow_unsupported=true
  case "$options_language" in auto|zh-CN|en-US|ja-JP) ;; *) launcher_fail invalid_request "unsupported language" ;; esac
  [[ -z $options_catalog || $options_catalog =~ ^https://[^[:space:]]+$ ]] || launcher_fail invalid_request "HTTPS catalog required"
  local path scope
  for path in "$options_install_root" "$options_data_root" "$options_config_root" "$options_state_root" "$options_cache_root"; do
    [[ -z $path || $path == /* && $path != / && $path != *$'\n'* ]] || launcher_fail invalid_request "absolute non-root directories required"
  done
  for scope in "$options_administrator_access" "$options_root_access"; do
    case "${scope:-unset}" in unset|restricted|full|whitelist) ;; *) launcher_fail invalid_request "unsupported file access scope" ;; esac
  done
  local confirmed_raw; confirmed_raw=$(json_literal confirmed); [[ $confirmed_raw == true ]] && options_confirmed=true

  case "$options_source" in officialStable|localBundle|remoteBundle|directUrl) ;; *) launcher_fail invalid_request "unsupported package source" ;; esac
  case "$options_network" in loopback|lan) ;; *) launcher_fail invalid_request "unsupported network profile" ;; esac
  if [[ -n $options_remove_components ]]; then
    [[ $options_confirmed == true ]] || launcher_fail invalid_request "component removal requires confirmation"
    IFS=, read -ra selection <<< "$options_remove_components"
    declare -A seen_components=()
    for component in "${selection[@]}"; do
      case "$component" in smb|nginx|frp|mihomo) ;; *) launcher_fail invalid_request "invalid component selection" ;; esac
      [[ ! ${seen_components[$component]+present} ]] || launcher_fail invalid_request "duplicate component"
      seen_components[$component]=1
    done
    [[ $options_remove_components != *, && $operation_kind == uninstall ]] || launcher_fail invalid_request "invalid component selection"
    [[ $options_mode != linuxUser ]] || launcher_fail invalid_request "user mode does not own system components"
  fi
  case "$options_retention" in retain|delete) ;; *) launcher_fail invalid_request "unsupported data retention policy" ;; esac
  case "${options_file_access:-unset}" in unset|restricted|full|whitelist) ;; *) launcher_fail invalid_request "unsupported file access scope" ;; esac
  case "${options_certificate_mode:-unset}" in unset|none|custom|selfSigned) ;; *) launcher_fail invalid_request "unsupported certificate mode" ;; esac
  case "${options_mode:-unset}" in unset|linuxSystem|linuxUser|windowsSystem) ;; *) launcher_fail invalid_request "unsupported installation mode" ;; esac
  if [[ -n $options_version ]]; then
    [[ $options_version =~ ^[0-9A-Za-z][0-9A-Za-z._+-]{0,63}$ && $options_version == *[0-9]* ]] || launcher_fail invalid_request "version is invalid"
  fi
  if [[ -n $options_package_digest ]]; then
    [[ $options_package_digest =~ ^[0-9a-fA-F]{64}$ ]] || launcher_fail invalid_request "packageDigest must be a SHA-256"
    options_package_digest=${options_package_digest,,}
  fi
  if [[ -n $options_staged_name ]]; then
    [[ $options_staged_name =~ ^[A-Za-z0-9._-]{1,128}\.zip$ && $options_staged_name != *..* ]] || launcher_fail path_not_allowed "stagedPackageName must be a bare zip file name"
  fi
  if [[ -n $options_expected_installation_id ]]; then
    [[ $options_expected_installation_id =~ ^rki-[0-9a-f]{32}$ ]] || launcher_fail invalid_request "expectedInstallationId is invalid"
  fi
  if [[ -n $options_server_port ]]; then
    [[ $options_server_port =~ ^[0-9]+$ ]] && (( options_server_port >= 1 && options_server_port <= 65535 )) || launcher_fail invalid_request "serverPort is out of range"
  fi
  if [[ -n $options_package_uri ]]; then
    [[ $options_package_uri =~ ^https://[^[:space:]]+$ ]] || launcher_fail invalid_request "packageUri must be an HTTPS URL"
  fi
  if [[ $options_retention == delete && $options_confirmed != true ]]; then
    launcher_fail confirmation_required "deleting data requires explicit confirmation"
  fi
  if [[ $operation_kind == configure && $options_mode == linuxUser && -n $options_file_access ]]; then launcher_fail invalid_request "User mode has no privileged file policy"; fi
  if [[ $operation_kind == configure ]]; then
    [[ -n $options_expected_installation_id && $options_confirmed == true && ( $options_network == loopback || $options_network == lan ) ]] || launcher_fail invalid_request "Configure requires installed identity, supported network and confirmation"
    [[ -z $options_certificate_mode$options_self_signed_identities$options_administrator_access$options_root_access && $options_docker == false && $options_retention == retain ]] || launcher_fail invalid_request "Configure accepts only installation settings; certificate and elevated permission changes require their dedicated action"
  fi
  case "$operation_kind" in
    install|upgrade)
      [[ -n $options_mode ]] || launcher_fail invalid_request "installation mode is required"
      if [[ $options_mode == linuxUser ]]; then
        [[ $options_network == loopback && ${options_certificate_mode:-none} == none && $options_docker == false &&
           -z $options_install_root && ${options_file_access:-restricted} == restricted &&
           -z $options_administrator_access && -z $options_root_access ]] || launcher_fail invalid_request "system options are unavailable in User Mode"
      fi
      case "$options_source" in
      officialStable) ;;
      directUrl) [[ -n $options_package_uri && -n $options_package_digest ]] || launcher_fail invalid_request "HTTPS URL and SHA-256 required" ;;
      localBundle) [[ -n $options_staged_name ]] || launcher_fail invalid_request "a local ZIP name is required" ;;
      remoteBundle) [[ $options_remote_path == /* && $options_remote_path == *.zip ]] || launcher_fail invalid_request "an absolute server ZIP path is required" ;;
      *) launcher_fail invalid_request "unsupported installation source" ;;
    esac
      ;;
    repair|configure|firewall|rollback|uninstall|status) [[ -n $options_mode ]] || launcher_fail invalid_request "installation mode is required";;
  esac
}

# --- host facts --------------------------------------------------------------------------------
managed_root() { # mode key override default
  if [[ -n $3 ]]; then printf '%s' "$3"; return; fi
  local locator=/var/lib/relaxkonos-deployment-location/roots.json
  [[ $1 != linuxUser ]] || locator="${XDG_STATE_HOME:-$HOME/.local/state}/relaxkonos-deployment/user-roots.json"
  local resolver
  resolver=$(cat <<'ROOTS'
import json, os, stat, sys
from pathlib import Path
path,key,default,mode=sys.argv[1:]
p=Path(path)
if p.exists():
    info=p.lstat()
    if p.is_symlink() or info.st_uid != (os.getuid() if mode=='linuxUser' else 0) or info.st_mode & 0o022: raise ValueError('unsafe root locator')
    value=json.loads(p.read_text()).get(key) or default
else: value=default
if not value.startswith('/') or value=='/' or any(ord(c)<32 for c in value): raise ValueError('invalid managed root')
print(value,end='')
ROOTS
  )
  # Use the authenticated identity for protected system metadata. Privileged
  # commands isolate stdin, so pass this fixed resolver as code, not a pipe.
  if [[ $1 == linuxSystem && $sudo_requested == true && $EUID -ne 0 ]]; then
    run_privileged python3 -c "$resolver" "$locator" "$2" "$4" "$1"
  else
    python3 -c "$resolver" "$locator" "$2" "$4" "$1"
  fi
}
user_state_root() { managed_root linuxUser stateRoot "$options_state_root" "${XDG_STATE_HOME:-$HOME/.local/state}/relaxkonos"; }
user_data_root() { managed_root linuxUser dataRoot "$options_data_root" "${XDG_DATA_HOME:-$HOME/.local/share}/relaxkonos"; }
user_config_root() { managed_root linuxUser configRoot "$options_config_root" "${XDG_CONFIG_HOME:-$HOME/.config}/relaxkonos"; }
user_cache_root() { managed_root linuxUser cacheRoot "$options_cache_root" "${XDG_CACHE_HOME:-$HOME/.cache}/relaxkonos"; }
system_data_root() { managed_root linuxSystem dataRoot "$options_data_root" /var/lib/relaxkonos; }
system_install_root() { managed_root linuxSystem installRoot "$options_install_root" /opt/relaxkonos; }
save_managed_roots() {
  local locator json
  if [[ $options_mode == linuxUser ]]; then
    locator="${XDG_STATE_HOME:-$HOME/.local/state}/relaxkonos-deployment/user-roots.json"
    json=$(printf '{"dataRoot":%s,"stateRoot":%s,"configRoot":%s,"cacheRoot":%s}' "$(json_string_or_null "$(user_data_root)")" "$(json_string_or_null "$(user_state_root)")" "$(json_string_or_null "$(user_config_root)")" "$(json_string_or_null "$(user_cache_root)")")
    (umask 077; printf '%s' "$json" > "$locator")
  else
    locator=/var/lib/relaxkonos-deployment-location/roots.json
    json=$(printf '{"installRoot":%s,"dataRoot":%s}' "$(json_string_or_null "$(system_install_root)")" "$(json_string_or_null "$(system_data_root)")")
    run_engine python3 -c 'import pathlib,sys,os; p=pathlib.Path(sys.argv[1]); p.parent.mkdir(mode=0o755,exist_ok=True); assert not p.parent.is_symlink() and p.parent.stat().st_uid==0 and p.parent.stat().st_mode & 0o022==0 and not p.is_symlink(); p.write_text(sys.argv[2]); os.chmod(p,0o644)' "$locator" "$json"
  fi
}
write_roots_file() {
  local token; token=$(json_literal "$1")
  [[ $token != null ]] || return 0
  python3 -c 'import json,sys; from pathlib import Path; Path(sys.argv[2]).write_text("\n".join(json.loads(sys.argv[1]))+"\n")' "$token" "$staging_root/$1.txt"
  chmod 600 "$staging_root/$1.txt"
}

state_field() { # install-state file key
  local file=$1 key=$2
  read_state "$file" | python3 -c 'import json,sys; text=sys.stdin.read(); value=json.loads(text).get(sys.argv[1]) if text.strip() else None; print(value if isinstance(value,str) else "",end="")' "$key"
}
state_flag() { # install-state file key
  local file=$1 key=$2
  read_state "$file" | python3 -c 'import json,sys; text=sys.stdin.read(); value=json.loads(text).get(sys.argv[1]) if text.strip() else None; print(json.dumps(value) if type(value) is bool else "",end="")' "$key"
}
read_state() {
  if [[ -n ${removal_state_file:-} && $1 == "$removal_state_file" ]]; then printf '%s' "$removal_state_json"; return; fi
  if [[ -r $1 ]]; then cat -- "$1"
  elif [[ $sudo_requested == true && $1 == "$(system_data_root)/install-state.json" ]]; then
    run_privileged cat -- "$1" 2>/dev/null || true
  fi
  return 0
}
mode_install_state() {
  case "$1" in
    linuxSystem|windowsSystem) printf '%s/install-state.json' "$(system_data_root)";;
    linuxUser) printf '%s/install-state.json' "$(user_state_root)";;
  esac
}
mode_install_root() { case "$1" in linuxSystem|windowsSystem) system_install_root;; linuxUser) user_data_root;; esac; }
mode_data_root() { case "$1" in linuxSystem|windowsSystem) system_data_root;; linuxUser) user_data_root;; esac; }
mode_listen_url() {
  state_field "$(mode_install_state "$1")" listenUrl
}
mode_service_names() {
  case "$1" in
    linuxSystem)
      local file unit fragment separator=''
      local -a units=(relaxkonos-server.service relaxkonos-privileged-helper.service relaxkonos-proxy-expiry.service relaxkonos-docker-watch.service relaxkonos-guardian-watch.service relaxkonos-tunnel-watch.service
        relaxkonos-certificate-renewal.{timer,service} relaxkonos-postgresql-backup.{timer,service}
        relaxkonos-subscription-refresh.{timer,service})
      file=$(mode_install_state "$1")
      if [[ $(state_flag "$file" installed) != true ]]; then printf '[]'; return; fi
      if [[ $(state_flag "$file" guardianEnabled) == true ]]; then units+=(relaxkonos-guardian.service); fi
      # Report only observed deployment unit names. This does not authorize stopping a unit.
      printf '['
      for unit in "${units[@]}"; do
        fragment=$(systemctl --no-pager --no-ask-password show --property=FragmentPath --value "$unit" 2>/dev/null) || continue
        [[ $fragment == "/etc/systemd/system/$unit" ]] || continue
        printf '%s"%s"' "$separator" "$unit"
        separator=,
      done
      printf ']'
      ;;
    windowsSystem) printf '["RelaxKonOSServer","RelaxKonOSProxyExpiry","RelaxKonOSCertificateRenewal","RelaxKonOSSubscriptionRefresh","RelaxKonOSTunnelWatch","RelaxKonOSPrivilegedHelper","RelaxKonOSGuardian"]';;
    *) printf '[]';;
  esac
}
# The snapshot always carries the time it was verified; an offline cache must never be shown as
# live health, so the client is required to display this timestamp.
snapshot_json() { # mode stateFile healthy installed dataRetained
  local file_access file_roots=null policy
  file_access=$(state_field "$2" fileAccess)
  if [[ $file_access == whitelist && $1 == linuxSystem ]]; then
    if [[ $EUID == 0 ]]; then policy=$(cat /etc/relaxkonos/privileged-helper-roots); elif [[ $sudo_requested == true ]]; then policy=$(run_privileged cat /etc/relaxkonos/privileged-helper-roots); else policy=; fi
    if [[ -n $policy ]]; then file_roots=$(python3 -c 'import json,sys; print(json.dumps([p.strip() for p in sys.argv[1].splitlines() if p.strip() and not p.strip().startswith("#")]))' "$policy"); fi
  fi
  local startup_choice; startup_choice=$(state_flag "$2" autoStart)
  local guardian_choice guardian_running=null; guardian_choice=$(state_flag "$2" guardianEnabled)
  if [[ $guardian_choice == true && $4 == true ]]; then
    if [[ $1 == linuxSystem ]]; then
      if systemctl is-active --quiet relaxkonos-guardian.service; then guardian_running=true; else guardian_running=false; fi
    elif [[ $1 == linuxUser ]]; then
      local pid started; pid=$(cat "$(user_data_root)/guardian/run/guardian.pid" 2>/dev/null || true); started=$(cat "$(user_data_root)/guardian/run/guardian.starttime" 2>/dev/null || true)
      guardian_running=false
      if [[ $pid =~ ^[0-9]+$ && /proc/$pid/exe -ef "$(user_data_root)/guardian/program/RelaxKonOS.Guardian.Agent" && -n $started && $(stat -c %u "/proc/$pid" 2>/dev/null || true) == $UID && $(awk '{print $22}' "/proc/$pid/stat" 2>/dev/null || true) == "$started" ]]; then guardian_running=true; fi
    fi
  fi
  printf '{"installationId":%s,"installed":%s,"mode":"%s","version":%s,"previousVersion":%s,"installRoot":%s,"dataRoot":%s,"listenUrl":%s,"healthy":%s,"dataRetained":%s,"serviceNames":%s,"verifiedAtUtc":"%s","guardianEnabled":%s,"guardianRunning":%s,"autoStart":%s,"fileAccess":%s,"fileRoots":%s}' \
    "$(json_string_or_null "$(state_field "$2" installationId)")" "$4" "$1" \
    "$(json_string_or_null "$(state_field "$2" version)")" "$(json_string_or_null "$(state_field "$2" previousVersion)")" \
    "$(json_string_or_null "$(mode_install_root "$1")")" "$(json_string_or_null "$(mode_data_root "$1")")" \
    "$(json_string_or_null "$(mode_listen_url "$1")")" "$3" "$5" "$(mode_service_names "$1")" "$(now_utc)" "${guardian_choice:-null}" "$guardian_running" "${startup_choice:-null}" "$(json_string_or_null "$file_access")" "$file_roots"
}
result_json() { # mode stateFile healthy dataRetained
  printf '{"installationId":%s,"mode":"%s","version":%s,"previousVersion":%s,"installRoot":%s,"dataRoot":%s,"listenUrl":%s,"healthy":%s,"dataRetained":%s,"dataCompatible":null,"serviceNames":%s,"completedAtUtc":"%s","firewallStatus":%s}' \
    "$(json_string_or_null "$(state_field "$2" installationId)")" "$1" \
    "$(json_string_or_null "$(state_field "$2" version)")" "$(json_string_or_null "$(state_field "$2" previousVersion)")" \
    "$(json_string_or_null "$(mode_install_root "$1")")" "$(json_string_or_null "$(mode_data_root "$1")")" \
    "$(json_string_or_null "$(mode_listen_url "$1")")" "$3" "$4" "$(mode_service_names "$1")" "$(now_utc)" "$firewall_status"
}
health_probe() { # mode -> true|false
  local mode=$1
  command -v curl >/dev/null || { printf 'false'; return; }
  case "$mode" in
    linuxUser)
      local socket; socket="$(user_state_root)/run/server.sock"
      [[ -S $socket ]] || { printf 'false'; return; }
      local listen; listen=$(mode_listen_url linuxUser)
      local port; port=$(python3 -c 'import sys,urllib.parse; print(urllib.parse.urlparse(sys.argv[1]).port or "")' "$listen")
      [[ $port =~ ^[0-9]+$ ]] || { printf 'false'; return; }
      curl --unix-socket "$socket" --fail --silent --max-time 4 http://localhost/ready >/dev/null 2>&1 &&
        curl --fail --silent --max-time 4 "http://127.0.0.1:$port/healthz" >/dev/null 2>&1 && printf 'true' || printf 'false'
      ;;
    *)
      local url="http://127.0.0.1:${options_server_port:-5000}/healthz" arguments=(--fail --silent --max-time 4)
      local state; state="$(system_data_root)/install-state.json"
      if [[ -r $state || $sudo_requested == true ]]; then
        local listen; listen=$(state_field "$state" listenUrl)
        [[ -n $listen ]] && url="${listen%/}/healthz"
        [[ $url == https://* ]] && arguments+=(--insecure)
      fi
      curl "${arguments[@]}" "$url" >/dev/null 2>&1 && printf 'true' || printf 'false'
      ;;
  esac
}
existing_installation_state() {
  local candidate file
  for candidate in linuxSystem linuxUser; do
    file=$(mode_install_state "$candidate")
    [[ -r $file || $sudo_requested == true && $candidate == linuxSystem ]] || continue
    if [[ $(state_flag "$file" installed) == true ]]; then printf '%s' "$file"; return; fi
  done
  for candidate in linuxSystem linuxUser; do
    file=$(mode_install_state "$candidate")
    [[ -r $file ]] && { printf '%s' "$file"; return; }
  done
  # A fresh host has no state file. Absence is a successful lookup with an empty result;
  # returning the last failed test would make `set -e` abort action_probe before its receipt.
  return 0
}

is_supported_linux_system() {
  case "$1-$2" in
    debian-12|debian-13|linuxmint-21|linuxmint-21.1|linuxmint-21.2|linuxmint-21.3|linuxmint-22|linuxmint-22.1|linuxmint-22.2|linuxmint-22.3|ubuntu-22.04|ubuntu-24.04|ubuntu-26.04) return 0;;
    *) return 1;;
  esac
}

probe_json() {
  local machine runtime os_id= os_version= os_supported=false
  machine=$(uname -m)
  case "$machine" in x86_64|amd64) runtime=linux-x64;; aarch64|arm64) runtime=linux-arm64;; *) runtime=;; esac
  if [[ -r /etc/os-release ]]; then
    os_id=$(sed -nE 's/^ID="?([^"]*)"?$/\1/p' /etc/os-release | head -n1)
    os_version=$(sed -nE 's/^VERSION_ID="?([^"]*)"?$/\1/p' /etc/os-release | head -n1)
  fi
  if is_supported_linux_system "$os_id" "$os_version"; then os_supported=true; fi
  local elevated=false; [[ $EUID -eq 0 ]] && elevated=true
  local elevation_available=false
  if command -v sudo >/dev/null || command -v su >/dev/null; then elevation_available=true; fi
  local systemd_available=false
  command -v systemctl >/dev/null && [[ -d /run/systemd/system ]] && systemd_available=true
  local disk
  disk=$(df -Pk -- "$(mode_install_root "${options_mode:-linuxSystem}")" 2>/dev/null | awk 'NR==2 {print $4}' || true)
  [[ $disk =~ ^[0-9]+$ ]] && disk=$((disk * 1024)) || disk=

  local missing='[]'
  if [[ ${options_mode:-} == linuxSystem ]]; then
    local dependencies=() tool
    for tool in systemctl sudo visudo openssl curl unzip; do
      command -v "$tool" >/dev/null || dependencies+=("\"$tool\"")
    done
    ((${#dependencies[@]} == 0)) || missing="[$(IFS=,; printf '%s' "${dependencies[*]}")]"
  fi

  local existing_file installed=false
  existing_file=$(existing_installation_state)
  [[ -n $existing_file && $(state_flag "$existing_file" installed) == true ]] && installed=true
  local existing_mode=
  if [[ -n $existing_file ]]; then
    # The deployment mode is determined by the managed layout we discovered.
    # The engine's state mode describes its own runtime, not the wire enum.
    case "$existing_file" in
      "$(system_data_root)/install-state.json") existing_mode=linuxSystem;;
      "$(user_state_root)/install-state.json") existing_mode=linuxUser;;
    esac
  fi
  local port_available=null
  if [[ -n $options_server_port ]]; then
    port_available=true
    if (exec 3<>"/dev/tcp/127.0.0.1/$options_server_port") 2>/dev/null; then port_available=false; exec 3<&- 3>&- 2>/dev/null || true; fi
  fi

  printf '{"hostPlatform":"linux","architecture":"%s","runtimeIdentifier":%s,"osId":%s,"osVersion":%s,"osSupported":%s,"elevated":%s,"privilegeElevationAvailable":%s,"systemdAvailable":%s,"diskAvailableBytes":%s,"requestedPort":%s,"requestedPortAvailable":%s,"existingInstallationId":%s,"existingMode":%s,"existingVersion":%s,"existingInstalled":%s,"missingDependencies":%s,"verifiedAtUtc":"%s"}' \
    "$machine" "$(json_string_or_null "$runtime")" "$(json_string_or_null "$os_id")" "$(json_string_or_null "$os_version")" \
    "$os_supported" "$elevated" "$elevation_available" "$systemd_available" "$(json_number_or_null "$disk")" \
    "$(json_number_or_null "$options_server_port")" "$port_available" \
    "$(json_string_or_null "$(state_field "$existing_file" installationId)")" "$(json_string_or_null "$existing_mode")" \
    "$(json_string_or_null "$(state_field "$existing_file" version)")" "$installed" "$missing" "$(now_utc)"
}

# --- lock and idempotency ----------------------------------------------------------------------
# One write operation per account at a time. The lock and records live outside ephemeral staging
# and survive uninstall, so another client and a reconnect observe the same state.
acquire_write_lock() {
  command -v flock >/dev/null || launcher_fail not_supported "flock is required for safe deployment operations"
  exec 8>"$lock_path"
  chmod 600 -- "$lock_path" 2>/dev/null || true
  flock -n 8 || launcher_fail write_lock_held "another deployment operation is already running on this host"
}
# Only phases published after acquiring deploy.lock prove that an unlocked
# journal has lost its writer. The engine runs with fd 8 closed and may outlive it.
read_operation_receipt() {
  python3 -I - "$(record_path)" "$operation_id" "$lock_path" <<'PY'
import datetime, fcntl, json, os, stat, sys, tempfile

path, operation, lock = sys.argv[1:]
flags = os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK

def unique(pairs):
    fields = dict(pairs)
    if len(fields) != len(pairs):
        raise ValueError()
    return fields

def owned(info):
    return stat.S_ISREG(info.st_mode) and info.st_uid == os.geteuid() and info.st_nlink == 1

def read():
    # A concurrent atomic replacement may unlink the opened inode before fstat.
    for _ in range(3):
        with os.fdopen(os.open(path, flags), 'rb') as f:
            info = os.fstat(f.fileno())
            if info.st_nlink == 0:
                continue
            if not owned(info):
                raise ValueError()
            raw = f.read(1048577)
            break
    else:
        raise ValueError()
    if len(raw) > 1048576:
        raise ValueError()
    item = json.loads(raw.decode('utf-8'), object_pairs_hook=unique)
    if (not isinstance(item, dict) or item.get('operationId') != operation or
            type(item.get('schemaVersion')) is not int or item['schemaVersion'] != 1 or
            type(item.get('sequence')) is not int or not 0 <= item['sequence'] <= 2**63 - 1):
        raise ValueError()
    return raw, item, info

def unfinished(item):
    return (item.get('kind') == 'uninstall' and item.get('state') == 'running' and
            item.get('phase') in ('preflight', 'snapshotting', 'stopping', 'finalizing'))

def current():
    raw, item, _ = read()
    if not unfinished(item):
        return raw
    try:
        fd = os.open(lock, flags)
    except FileNotFoundError:
        return raw
    with os.fdopen(fd, 'rb') as lease:
        held = os.fstat(lease.fileno())
        if not owned(held):
            raise ValueError()
        try:
            fcntl.flock(lease, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            return raw
        # A final receipt may have won the race between the first read and lock.
        raw, item, info = read()
        if not unfinished(item):
            return raw
        if (item['sequence'] > 2**63 - 3 or not item.get('startedAtUtc') or item.get('completedAtUtc') is not None
                or item.get('result') is not None or item.get('problemCode') is not None):
            raise ValueError()
        now = datetime.datetime.now(datetime.timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ')
        # emit_event may have published one further event before saving its record.
        item.update(state='interrupted', phase='interrupted', sequence=item['sequence'] + 2,
                    timestampUtc=now, completedAtUtc=now, progress=None, result=None, cancellable=False,
                    problemCode='server-deployment.interrupted',
                    safeMessage='Uninstall launcher stopped. Check the engine and host state before taking further action.')
        data = (json.dumps(item, ensure_ascii=False, separators=(',', ':'), allow_nan=False) + '\n').encode()
        if len(data) > 1048576:
            raise ValueError()
        parent = os.path.dirname(path)
        temp_fd, name = tempfile.mkstemp(dir=parent, suffix='.new')
        try:
            with os.fdopen(temp_fd, 'wb') as output:
                output.write(data)
                output.flush()
                os.fsync(output.fileno())
            if not os.path.samestat(held, os.lstat(lock)) or not os.path.samestat(info, os.lstat(path)):
                raise ValueError()
            os.replace(name, path)
            directory = os.open(parent, os.O_RDONLY | os.O_DIRECTORY)
            try:
                os.fsync(directory)
            finally:
                os.close(directory)
        finally:
            if os.path.lexists(name):
                os.unlink(name)
        return data

try:
    sys.stdout.buffer.write(current())
except FileNotFoundError:
    sys.exit(66)
except (OSError, ValueError, RecursionError):
    sys.exit(65)
PY
}

# Publish a complete digest without replacing a concurrent writer's claim.
# Validation errors and replays never own the journal, even after a clear.
register_operation_request() {
  local digest_file current_digest existing_digest receipt outcome
  digest_file=$(digest_path)
  receipt=$(record_path)
  current_digest=$(request_digest)
  outcome=$(python3 -I - "$digest_file" "$current_digest" <<'PY'
import os, sys, tempfile
from pathlib import Path

path = Path(sys.argv[1])
if not os.path.lexists(path):
    for suffix in ('.json', '.jsonl', '.log'):
        if os.path.lexists(path.with_suffix(suffix)) and not os.path.lexists(path):
            sys.exit(1)
    fd, temp = tempfile.mkstemp(dir=path.parent, suffix='.new')
    try:
        with os.fdopen(fd, 'wb') as output:
            output.write(sys.argv[2].encode('ascii') + b'\n')
            output.flush()
            os.fsync(output.fileno())
        try:
            os.link(temp, path)
        except FileExistsError:
            pass
        else:
            directory = os.open(path.parent, os.O_DIRECTORY | os.O_RDONLY)
            try:
                os.fsync(directory)
            finally:
                os.close(directory)
            print('claimed')
    finally:
        os.unlink(temp)
PY
  ) || launcher_fail recovery_unknown "Cannot safely register this operation. Inspect the deployment journal."
  if [[ $outcome == claimed ]]; then
    owns_request=true
    return 0
  fi
  [[ -f $digest_file && ! -L $digest_file ]] || launcher_fail recovery_unknown "Invalid operation digest file."
  existing_digest=$(<"$digest_file")
  [[ $existing_digest =~ ^[0-9a-f]{64}$ ]] || launcher_fail recovery_unknown "Incomplete operation digest."
  [[ $existing_digest == "$current_digest" ]] || launcher_fail idempotency_conflict "operationId was already used for a different request"
  [[ -f $receipt && ! -L $receipt ]] || launcher_fail recovery_unknown "The earlier operation has no durable receipt. Inspect host state before retrying."
  read_operation_receipt
  exit 0
}
# --- engine ------------------------------------------------------------------------------------
# The launcher maps a fixed action onto the existing deployment engine. It never passes a caller
# supplied path, service name or command; only the package directory it staged itself.
require_package() {
  local archive= architecture kind
  case "$(uname -m)" in
    x86_64) architecture=linux-x64;;
    aarch64) architecture=linux-arm64;;
    *) launcher_fail package_runtime_mismatch "this Linux architecture is unsupported";;
  esac
  kind=server
  case "$options_source" in
    localBundle) archive=$staging_root/$options_staged_name;;
    remoteBundle) archive=$options_remote_path;;
  esac
  package_root=$staging_root/package-$operation_id
  local extract_status=0
  deployment_python extract "$options_source" "$architecture" "$kind" "$package_root" "$archive" "$request_path" >>"$(diagnostics_path)" 2>&1 || extract_status=$?
  case "$extract_status" in
    0) ;;
    75) launcher_fail package_manifest_invalid "服务器发布 ZIP 缺少必需的部署组件（包括 deployment/user/relaxkon）；请使用当前打包脚本重新生成完整服务器发布包。";;
    73) launcher_fail disk_quota_exceeded "服务器当前 SSH 用户的存储配额已耗尽，请清理本应用的安装暂存文件或调整配额后重试。";;
    74) launcher_fail disk_space_insufficient "服务器安装暂存分区空间不足，请释放空间后重试。";;
    *) launcher_fail package_manifest_invalid "the release could not be downloaded, checked or safely extracted";;
  esac
}

cleanup_staged_payload() {
  # Keep account-wide receipts and logs; remove only payloads from this validated staging directory.
  [[ $staging_root =~ ^/tmp/relaxkonos-deploy\.[A-Za-z0-9]{8,32}$ && -O $staging_root && ! -L $staging_root ]] || return 0
  rm -rf -- "$staging_root/package-$operation_id"
  rm -f -- "$staging_root/package-$operation_id.zip" "$staging_root/package-$operation_id.json" \
    "$staging_root/certificate.pfx" "$staging_root/certificate-password.txt"
  if [[ $options_source == localBundle && $options_staged_name == server.zip ]]; then
    rm -f -- "$staging_root/server.zip"
  fi
}

user_engine_path() {
  [[ -x $package_root/deployment/user/relaxkon ]] && { printf '%s/deployment/user/relaxkon' "$package_root"; return; }
  local installed; installed="$(user_data_root)/server/current/user/relaxkon"
  [[ -x $installed ]] && { printf '%s' "$installed"; return; }
  launcher_fail not_supported "no User Mode deployment engine is available on this host"
}
system_engine_is_readable() {
  # Engines run through bash and need read permission, not an executable bit.
  # System installation scripts may be root-readable only. Resolve them with the
  # same authenticated privileges that run_engine will use, not the SSH user's.
  if [[ $sudo_requested == true && $options_mode == linuxSystem && $EUID -ne 0 ]]; then
    run_privileged test -f "$1" && run_privileged test -r "$1"
  else
    [[ -f $1 && -r $1 ]]
  fi
}
system_engine_path() {
  [[ -f $package_root/deployment/bootstrap/install-relaxkonos.sh ]] && { printf '%s/deployment/bootstrap/install-relaxkonos.sh' "$package_root"; return; }
  # The engine publishes its own deployment scripts beside the installation, so repair and rollback
  # work over SSH without re-uploading a package.
  local installed="$(system_install_root)/current/deployment/bootstrap/install-relaxkonos.sh"
  system_engine_is_readable "$installed" && { printf '%s' "$installed"; return; }
  launcher_fail not_supported "no System Mode deployment engine is available on this host"
}
system_uninstall_engine_path() {
  [[ -f $package_root/deployment/bootstrap/uninstall-relaxkonos.sh ]] && { printf '%s/deployment/bootstrap/uninstall-relaxkonos.sh' "$package_root"; return; }
  local installed="$(system_install_root)/current/deployment/bootstrap/uninstall-relaxkonos.sh"
  system_engine_is_readable "$installed" && { printf '%s' "$installed"; return; }
  launcher_fail not_supported "no System Mode uninstall engine is available on this host"
}

run_engine() { # command...
  local diagnostics; diagnostics=$(diagnostics_path)
  umask 077
  launcher_note "running deployment engine: $1"
  set +e
  if [[ $sudo_requested == true && $options_mode == linuxSystem && $EUID -ne 0 ]]; then
    run_privileged "$@" > "$diagnostics" 2>&1 8>&-
  else
    # The launcher owns the deployment lock. Daemons started by the engine must
    # not inherit it and keep all future maintenance locked out.
    "$@" > "$diagnostics" 2>&1 8>&-
  fi
  local status=$?
  set -e
  printf '\nDeployment engine exit status: %s\n' "$status" >> "$diagnostics"
  chmod 600 -- "$diagnostics" 2>/dev/null || true
  return $status
}

# --- preflight ---------------------------------------------------------------------------------
require_expected_installation_id() {
  [[ -n $options_expected_installation_id ]] || return 0
  local file actual
  file=$(mode_install_state "$options_mode")
  actual=$(state_field "$file" installationId)
  [[ -n $actual ]] || launcher_fail not_installed "the host has no managed installation to act on"
  [[ $actual == "$options_expected_installation_id" ]] || launcher_fail installation_id_mismatch "the host installation id does not match the request"
}
preflight_install() {
  local file installed
  file=$(mode_install_state "$options_mode")
  installed=$(state_flag "$file" installed)
  case "$operation_kind" in
    install) [[ $installed != true ]] || launcher_fail already_installed "RelaxKonOS is already installed on this host; use upgrade or repair";;
    repair) [[ $installed == true || $options_mode == linuxSystem ]] || launcher_fail not_installed "RelaxKonOS is not installed on this host";;
    upgrade|configure|firewall|rollback|uninstall) [[ $installed == true ]] || launcher_fail not_installed "RelaxKonOS is not installed on this host";;
  esac
  case "$options_mode" in
    linuxSystem)
      [[ $EUID -eq 0 || $sudo_requested == true ]] || launcher_fail elevation_required "System Mode requires root or authenticated sudo access"
      local host_id host_version
      host_id=$(sed -nE 's/^ID="?([^"]*)"?$/\1/p' /etc/os-release 2>/dev/null | head -n1)
      host_version=$(sed -nE 's/^VERSION_ID="?([^"]*)"?$/\1/p' /etc/os-release 2>/dev/null | head -n1)
      [[ $options_allow_unsupported == true ]] || is_supported_linux_system "$host_id" "$host_version" || launcher_fail os_unsupported "this Linux distribution/version is not supported for System Mode"
      ;;
    linuxUser) [[ $EUID -ne 0 ]] || launcher_fail elevation_required "User Mode must not run as root";;
    *) launcher_fail not_supported "the Windows System Mode engine is not available on a Linux host";;
  esac
  [[ -n $options_server_port ]] || return 0
  if (exec 3<>"/dev/tcp/127.0.0.1/$options_server_port") 2>/dev/null; then
    exec 3<&- 3>&- 2>/dev/null || true
    local installed_url; installed_url=$(state_field "$(mode_install_state "$options_mode")" listenUrl)
    if [[ $operation_kind == install || $operation_kind == upgrade && $installed_url != *:"$options_server_port" ]]; then launcher_fail port_unavailable "the requested port is already in use"; fi
  fi
}

# --- actions -----------------------------------------------------------------------------------
action_probe() {
  emit_event validatingRequest running 5 "" "正在校验请求"
  local probe; probe=$(probe_json)
  installation_id=$(existing_installation_state)
  installation_id=$([[ -n $installation_id ]] && state_field "$installation_id" installationId || printf '')
  record_probe=$probe
  emit_event preflight running "" "" "正在读取宿主能力"
  started_at=$(now_utc); completed_at=$started_at
  emit_event completed succeeded 100 "" "宿主预检完成"
}

action_status() {
  emit_event validatingRequest running 5 "" "正在校验请求"
  local file installed healthy
  file=$(mode_install_state "$options_mode")
  installed=$(state_flag "$file" installed); [[ -n $installed ]] || installed=false
  installation_id=$(state_field "$file" installationId)
  emit_event preflight running "" "" "正在核验服务状态"
  healthy=$(health_probe "$options_mode")
  [[ $installed == true ]] || healthy=false
  record_snapshot=$(snapshot_json "$options_mode" "$file" "$healthy" "$installed" null)
  record_result=$(result_json "$options_mode" "$file" "$healthy" null)
  started_at=$(now_utc); completed_at=$started_at
  emit_event completed succeeded 100 "" "状态查询完成"
}

action_firewall() {
  acquire_write_lock
  preflight_install
  require_expected_installation_id
  local file; file=$(mode_install_state "$options_mode")
  installation_id=$(state_field "$file" installationId)
  apply_firewall_choice "$file"
  record_result=$(result_json "$options_mode" "$file" "$(health_probe "$options_mode")" null)
  completed_at=$(now_utc)
  emit_event completed succeeded 100 "" "防火墙操作完成"
}

apply_firewall_choice() { # authoritative installation state
  firewall_status='"notRequested"'
  [[ $options_mode != linuxUser ]] || { firewall_status='"notApplicable"'; return; }
  local url port result
  url=$(state_field "$1" listenUrl)
  case "$url" in *://127.0.0.1:*|*://localhost:*) [[ ${options_remove_firewall:-null} == true ]] || { firewall_status='"notApplicable"'; return; };; esac
  port=$(python3 -c 'import sys,urllib.parse; print(urllib.parse.urlparse(sys.argv[1]).port)' "$url")
  local -a firewall_command=(/usr/bin/python3 -I)
  [[ $sudo_requested != true ]] || firewall_command=(run_privileged /usr/bin/python3 -I)
  # sudo consumes stdin for authentication; pass the Python source as an argument.
  if ! result=$("${firewall_command[@]}" -c "$(cat <<'FIREWALL_PY'
import json, os, pathlib, re, shutil, subprocess, sys
remove=len(sys.argv)>3 and sys.argv[3]=='true'
port=int(sys.argv[1]); requested=sys.argv[2]=='true'
if not 1 <= port <= 65535: raise ValueError('Invalid server port')
def run(*args, check=True, input=None):
    return subprocess.run(args, text=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=check, input=input, env={**os.environ, "LC_ALL": "C"})
def active(unit):
    return run('systemctl','is-active','--quiet',unit,check=False).returncode==0
ownership=pathlib.Path('/etc/relaxkonos/firewalld-owned.json')
def owned_rules():
    if not ownership.exists(): return []
    if ownership.is_symlink() or ownership.stat().st_uid!=0 or ownership.stat().st_mode & 0o022: raise ValueError('Untrusted firewall ownership record')
    data=json.loads(ownership.read_text())
    if data.get('owner')!='relaxkonos-server': raise ValueError('Foreign firewall ownership record')
    entries=data.get('rules',[])
    for item in entries:
        if set(item)!={'zone','rule','permanent'} or not re.fullmatch(r'[A-Za-z0-9_.-]+',item['zone']) or type(item['permanent']) is not bool or not re.fullmatch(r'rule family="ipv[46]" port port="[0-9]+" protocol="tcp" accept',item['rule']): raise ValueError('Invalid firewall ownership record')
    return entries
def save_owned(entries):
    ownership.parent.mkdir(mode=0o755,exist_ok=True)
    if ownership.parent.is_symlink() or ownership.parent.stat().st_uid!=0 or ownership.parent.stat().st_mode & 0o022: raise ValueError('Untrusted firewall ownership directory')
    import tempfile
    fd,name=tempfile.mkstemp(prefix='.firewalld-',dir=ownership.parent)
    try:
        with os.fdopen(fd,'w') as stream: json.dump({'owner':'relaxkonos-server','rules':entries},stream)
        os.replace(name,ownership)
    finally:
        if os.path.exists(name): os.unlink(name)
ufw_record=pathlib.Path('/etc/relaxkonos/ufw-server.json')

def manage_ufw():
    import gettext, hashlib, secrets, stat, tempfile
    from ufw.frontend import UFWFrontend
    from ufw.common import UFWRule
    from ufw.util import create_lock, release_lock, hex_encode
    os.environ['LC_ALL']='C'
    gettext.install('ufw')
    # The frontend checks the running executable. Python -c supplies a non-path.
    sys.argv[0]=sys.executable

    def require(condition):
        if not condition:
            raise RuntimeError('UFW reference or native rule is ambiguous. Inspect the installation record and both rule families.')

    def installation(value):
        return isinstance(value,str) and re.fullmatch('rki-[0-9a-f]{32}',value)
    owner=sys.argv[4]
    require(installation(owner) and os.geteuid()==0)
    directory=ufw_record.parent
    directory.mkdir(mode=0o755,exist_ok=True)
    info=directory.lstat()
    require(stat.S_ISDIR(info.st_mode) and info.st_uid==0 and not info.st_mode & 0o022)

    def unique(pairs):
        require(len(pairs)==len(dict(pairs)))
        return dict(pairs)

    def load():
        if not os.path.lexists(ufw_record): return {}
        info=ufw_record.lstat()
        require(stat.S_ISREG(info.st_mode) and info.st_nlink==1 and info.st_uid==0 and not info.st_mode & 0o077)
        entries=json.loads(ufw_record.read_text(),object_pairs_hook=unique)
        require(type(entries) is dict)
        for key,item in entries.items():
            require(re.fullmatch('[1-9][0-9]{0,4}',key) and int(key)<=65535)
            require(set(item)=={'creator','witness','dual','revision','references','phase'})
            refs=item['references']
            require(type(refs) is list and refs and all(installation(r) for r in refs) and len(refs)==len(set(refs)))
            require(type(item['dual']) is bool and re.fullmatch('[0-9a-f]{64}',item['revision']))
            if item['creator'] is None:
                require(item['witness'] is None and item['phase']=='held')
            else:
                require(installation(item['creator']) and re.fullmatch('[0-9a-f]{32}',item['witness']))
                require(item['phase'] in ('adding','held','removing'))
                if item['phase']=='adding': require(refs==[item['creator']])
                if item['phase']=='removing': require(len(refs)==1)
        return entries

    def save():
        fd,name=tempfile.mkstemp(prefix='.ufw-',dir=directory)
        try:
            with os.fdopen(fd,'w') as stream:
                json.dump(entries,stream,sort_keys=True)
                stream.flush()
                os.fsync(stream.fileno())
            os.replace(name,ufw_record)
            parent=os.open(directory,os.O_DIRECTORY)
            try: os.fsync(parent)
            finally: os.close(parent)
        finally:
            if os.path.exists(name): os.unlink(name)

    def snapshot():
        backend=UFWFrontend(False).backend
        require(backend.get_status().splitlines()[0]=='Status: active')
        return backend

    def rule(key,v6,comment):
        value=UFWRule('allow','tcp',key,comment=hex_encode(comment))
        value.set_v6(v6)
        value.normalize()
        return value

    def revision(key,comments):
        return hashlib.sha256(json.dumps([key,comments]).encode()).hexdigest()

    def inspect(backend,key,item):
        dual=backend.use_ipv6()
        if item: require(item['dual']==dual)
        marker='RelaxKonOS-'+item['witness'] if item and item['witness'] else None
        comments=[]
        for v6 in ([False,True] if dual else [False]):
            desired=rule(key,v6,marker or '')
            rows=backend.get_rules_ipv6() if v6 else backend.get_rules_ipv4()
            matches=[]
            for row in rows:
                row.normalize()
                comparison=UFWRule.match(row,desired)
                # UFW would update an existing deny, logged rule or comment in place.
                require(comparison!=-1)
                if comparison in (0,-2): matches.append(row.get_comment())
                if marker and row.get_comment()==marker: require(comparison==0)
            require(len(matches)<=1)
            if marker and matches: require(matches==[marker])
            chain='ufw6-user-input' if v6 else 'ufw-user-input'
            lines=run('ip6tables' if v6 else 'iptables','-S',chain).stdout.splitlines()
            require(lines.count(f'-A {chain} -p tcp -m tcp --dport {key} -j ACCEPT')==len(matches))
            comments.append(matches[0] if matches else None)
        if all(c is None for c in comments): return None
        require(None not in comments)
        observed=revision(key,comments)
        if item: require(item['revision']==observed)
        return observed

    def state(backend):
        # Read both ordered UFW lists and both kernel chains. No paths or raw commands in the receipt.
        families=[]
        for v6 in (False,True):
            rows=backend.get_rules_ipv6() if v6 else backend.get_rules_ipv4()
            for row in rows: row.normalize()
            chain='ufw6-user-input' if v6 else 'ufw-user-input'
            lines=run('ip6tables' if v6 else 'iptables','-S',chain).stdout.splitlines()
            families.append(([(str(row),row.get_comment()) for row in rows],lines))
        return families,backend.get_status(verbose=True).split('\n\n',1)[0].strip()

    def compensate(key,item,deleting,prior):
        # A killed writer releases the POSIX lock. Reacquire it before trusting any evidence.
        recovery_lock=create_lock(lockfile='/run/ufw.lock')
        try:
            require(load()==entries)
            current=snapshot()
            require(current.use_ipv6())
            observed=state(current)
            if observed!=prior:
                # Only the exact intermediate state after v4 permits compensation. A complete
                # two-family operation is reconciled on the next explicit request.
                marker='RelaxKonOS-'+item['witness']
                desired=rule(key,False,marker)
                (rules,lines),v6=prior[0]
                expected_rules,expected_lines=rules.copy(),lines.copy()
                target=(str(desired),marker)
                kernel=f'-A ufw-user-input -p tcp -m tcp --dport {key} -j ACCEPT'
                if deleting:
                    position=rules.index(target)+1
                    expected_rules.remove(target)
                    expected_lines.remove(kernel)
                    if position<len(rules): desired.set_position(position)
                else:
                    expected_rules.append(target)
                    expected_lines.append(kernel)
                    desired.remove=True
                require(observed==([(expected_rules,expected_lines),v6],prior[1]))
                current.set_rule(desired)
                current=snapshot()
            require(inspect(current,key,item)==(item['revision'] if deleting else None))
            require(state(current)==prior)
            if deleting: item['phase']='held'
            else: del entries[key]
            save()
        finally:
            release_lock(recovery_lock)

    def watch(key,item,deleting,before):
        # A separate session survives loss of the launching shell. The child can only
        # compensate the in-memory plan. It accepts no commands or paths over the pipe.
        prior=state(before)
        reader,writer=os.pipe()
        ready,signal_ready=os.pipe()
        pid=os.fork()
        if pid==0:
            try:
                os.close(writer)
                os.close(ready)
                os.setsid()
                lock.close()
                os.write(signal_ready,b'1')
                os.close(signal_ready)
                if not os.read(reader,1):
                    compensate(key,item,deleting,prior)
                os._exit(0)
            except BaseException:
                os._exit(1)  # keep the protected pending record for manual inspection
        os.close(reader)
        os.close(signal_ready)
        try:
            require(os.read(ready,1)==b'1')
        finally:
            os.close(ready)
        return pid,writer

    def change(key,item,deleting):
        backend=snapshot()
        require(inspect(backend,key,item)==(item['revision'] if deleting else None))
        guard=watch(key,item,deleting,backend) if item['dual'] else None
        try:
            for v6 in ([False,True] if item['dual'] else [False]):
                target=rule(key,v6,'RelaxKonOS-'+item['witness'])
                target.remove=deleting
                backend.set_rule(target)
            require(inspect(snapshot(),key,item)==(None if deleting else item['revision']))
            if guard: os.write(guard[1],b'1')
        finally:
            if guard: os.close(guard[1])
        if guard: require(os.waitpid(guard[0],0)[1]==0)

    # Share the native CLI lock, including re-read, both address families and receipt publication.
    lock=create_lock(lockfile='/run/ufw.lock')
    try:
        entries=load()
        backend=snapshot()
        keys=[key for key,item in entries.items() if owner in item['references']] if remove else [str(port)]
        observed={key:inspect(backend,key,entries.get(key)) for key in keys}
        for key in keys:
            item=entries.get(key)
            if item and item['phase']=='held': require(observed[key] is not None)
            if item and item['phase']!='held':
                # Interrupted operations can only settle from a complete native postcondition.
                require((item['phase']=='adding')==(observed[key] is not None))
                if item['phase']=='removing':
                    del entries[key]
                    item=None
                else: item['phase']='held'
                save()
            if remove:
                if not item: continue
                refs=item['references']
                if len(refs)>1: refs.remove(owner)
                else:
                    if item['creator']:
                        item['phase']='removing'
                        save()
                        change(key,item,True)
                    del entries[key]
            elif item:
                if owner not in item['references']: item['references'].append(owner)
            else:
                dual=backend.use_ipv6()
                witness=None if observed[key] else secrets.token_hex(16)
                entries[key]=item=dict(creator=owner if witness else None,witness=witness,dual=dual,
                    revision=observed[key] or revision(key,['RelaxKonOS-'+witness]*(2 if dual else 1)),
                    references=[owner],phase='adding' if witness else 'held')
                if witness:
                    save()
                    change(key,item,False)
                    item['phase']='held'
            save()
    finally:
        release_lock(lock)

if remove:
    if os.path.lexists(ufw_record) or (shutil.which('ufw') and 'Status: active' in run('ufw','status').stdout.splitlines()):
        manage_ufw()
        print('rulesRemoved')
        sys.exit(0)
    entries=owned_rules()
    if entries:
        if not shutil.which('firewall-cmd'): raise RuntimeError('Managed firewalld rules cannot be removed without firewalld')
        for item in entries:
            args=['firewall-cmd',f"--zone={item['zone']}"]
            if item['permanent']: args.append('--permanent')
            if run(*args,'--query-rich-rule='+item['rule'],check=False).returncode==0: run(*args,'--remove-rich-rule='+item['rule'])
        save_owned([])
    if shutil.which('nft'):
        rules=json.loads(run('nft','-j','list','ruleset').stdout)['nftables']
        for entry in rules:
            rule=entry.get('rule',{})
            if re.fullmatch(r'RelaxKonOS TCP [0-9]+',rule.get('comment','')):
                run('nft','delete','rule',rule['family'],rule['table'],rule['chain'],'handle',str(rule['handle']))
        managed=pathlib.Path('/etc/relaxkonos/firewall.nft')
        if managed.exists():
            lines=managed.read_text().splitlines()
            remaining=[line for line in lines if not re.fullmatch(r'insert rule [A-Za-z0-9_.-]+ [A-Za-z0-9_.-]+ [A-Za-z0-9_.-]+ tcp dport [0-9]+ accept comment "RelaxKonOS TCP [0-9]+"',line)]
            managed.write_text('\n'.join(remaining)+'\n')
    if shutil.which('iptables'):
        import shlex
        for line in run('iptables','-S','INPUT').stdout.splitlines():
            args=shlex.split(line)
            if '--comment' in args and re.fullmatch(r'RelaxKonOS TCP [0-9]+',args[args.index('--comment')+1]):
                run('iptables','-D',*args[1:])
        if shutil.which('netfilter-persistent'): run('netfilter-persistent','save')
    # Firewalld's historical bare-port allowances lack ownership markers and are deliberately retained.
    print('rulesRemoved');sys.exit(0)
backend=None
if shutil.which('ufw') and re.search(r'^Status: active$',run('ufw','status').stdout,re.M): backend='ufw'
elif shutil.which('firewall-cmd') and run('firewall-cmd','--state',check=False).returncode==0: backend='firewalld'
elif shutil.which('nft'):
    rules=json.loads(run('nft','-j','list','ruleset').stdout)['nftables']
    chains=[o['chain'] for o in rules if 'chain' in o and o['chain'].get('hook')=='input' and o['chain'].get('family') in ('inet','ip','ip6')]
    if chains and (active('nftables') or any(c.get('policy') == 'drop' for c in chains) or any('rule' in o for o in rules)): backend='nftables'
if backend is None and shutil.which('iptables'):
    policy=run('iptables','-S','INPUT').stdout
    if '-P INPUT DROP' in policy or '-P INPUT REJECT' in policy or '-A INPUT ' in policy: backend='iptables'
if backend is None:
    print('disabled'); print('The host firewall is disabled; no firewall rule was added.',file=sys.stderr);sys.exit(0)
if not requested: print('notRequested');sys.exit(0)
if backend=='ufw': manage_ufw()
elif backend=='firewalld':
    zones=[line.strip() for line in run('firewall-cmd','--get-active-zones').stdout.splitlines() if line and not line[0].isspace()]
    if not zones: zones=[run('firewall-cmd','--get-default-zone').stdout.strip()]
    entries=owned_rules()
    for zone in zones:
        if not re.fullmatch(r'[A-Za-z0-9_.-]+',zone): raise ValueError('Invalid firewall zone')
        for family in ('ipv4','ipv6'):
            rule=f'rule family="{family}" port port="{port}" protocol="tcp" accept'
            for permanent in (True,False):
                args=['firewall-cmd',f'--zone={zone}']
                if permanent: args.append('--permanent')
                if run(*args,'--query-rich-rule='+rule,check=False).returncode==0: continue
                item={'zone':zone,'rule':rule,'permanent':permanent}
                if item not in entries:
                    entries.append(item);save_owned(entries)
                run(*args,'--add-rich-rule='+rule)
elif backend=='nftables':
    if not active('nftables') or not pathlib.Path('/etc/nftables.conf').is_file():
        raise RuntimeError('Active nftables rules have no managed persistent nftables service')
    tag=f'RelaxKonOS TCP {port}'
    commands=[]
    for c in chains:
        family,table,chain=c['family'],c['table'],c['name']
        if not all(re.fullmatch(r'[A-Za-z0-9_.-]+',x) for x in (family,table,chain)): raise ValueError('Unsupported nftables chain name')
        command=f'insert rule {family} {table} {chain} tcp dport {port} accept comment "{tag}"'
        commands.append(command)
    directory=pathlib.Path('/etc/relaxkonos');directory.mkdir(mode=0o755,exist_ok=True)
    managed=directory/'firewall.nft'
    prior=managed.read_text() if managed.exists() else ''
    for command in commands:
        if command not in prior.splitlines(): prior+=command+'\n'
    config=pathlib.Path('/etc/nftables.conf')
    include='include "/etc/relaxkonos/firewall.nft"'
    configText=config.read_text()
    if include not in configText.splitlines(): configText+='\n'+include+'\n'
    # Check the complete boot configuration before applying any new rule.
    import tempfile
    oldManaged=managed.read_bytes() if managed.exists() else None
    managed.write_text(prior)
    try:
        with tempfile.NamedTemporaryFile(mode='w',suffix='.nft') as temp:
            temp.write(configText);temp.flush();run('nft','--check','--file',temp.name)
    except Exception:
        if oldManaged is None: managed.unlink()
        else: managed.write_bytes(oldManaged)
        raise
    for c,command in zip(chains,commands):
        existing=run('nft','-j','list','chain',c['family'],c['table'],c['name']).stdout
        if not any(o.get('rule',{}).get('comment')==tag for o in json.loads(existing)['nftables']): run('nft','-f','-',input=command+'\n')
    config.write_text(configText)
elif backend=='iptables':
    if not shutil.which('netfilter-persistent'): raise RuntimeError('Active iptables rules have no netfilter-persistent save command')
    args=['INPUT','-p','tcp','--dport',str(port),'-m','comment','--comment',f'RelaxKonOS TCP {port}','-j','ACCEPT']
    if run('iptables','-C',*args,check=False).returncode: run('iptables','-I',*args)
    run('netfilter-persistent','save')
print('ruleAdded')
FIREWALL_PY
  )" "$port" "$options_add_firewall" "${options_remove_firewall:-false}" "$installation_id" 2>>"$(diagnostics_path)"); then
    launcher_fail firewall_rule_failed 'Could not verify the requested firewall operation. Inspect the host firewall and ownership records.'
  fi
  case "$result" in disabled|ruleAdded|notRequested|rulesRemoved) firewall_status=$(json_string_or_null "$result");; *) launcher_fail firewall_rule_failed 'Invalid firewall result';; esac
}

action_install_like() {
  emit_event validatingRequest running 5 "" "正在校验请求"
  emit_event acquiringLock running "" "" "正在获取独占操作锁"
  acquire_write_lock
  emit_event preflight running "" "" "正在执行权限与宿主预检"
  preflight_install
  require_expected_installation_id
  # Install and upgrade require a package; repair consumes one only when explicitly supplied.
  case "$operation_kind" in
    repair)
      if [[ -n $options_remote_path || -n $options_staged_name ]]; then require_package; fi
      ;;
    install|upgrade)
      emit_event verifyingPackage running "" "" "正在校验暂存包"
      require_package
      ;;
  esac
  emit_event activating running "" "" "正在执行部署动作"

  local status=0 engine arguments
  local package_check_args=()
  [[ $options_source == officialStable ]] || package_check_args+=(--skip-file-checks)
  case "$options_mode" in
    linuxUser)
      engine=$(user_engine_path)
      local user_env=(env "RELAXKONOS_PORT=${options_server_port:-$(state_field "$(mode_install_state linuxUser)" listenUrl | sed -nE 's/.*:([0-9]+)$/\1/p')}" "RELAXKONOS_USER_DATA_ROOT=$(user_data_root)" "RELAXKONOS_USER_STATE_ROOT=$(user_state_root)" "RELAXKONOS_USER_CONFIG_ROOT=$(user_config_root)" "RELAXKONOS_USER_CACHE_ROOT=$(user_cache_root)")
      [[ "$options_guardian_enabled" == null ]] || user_env+=("RELAXKONOS_GUARDIAN_ENABLED=$options_guardian_enabled")
      case "$operation_kind" in
        install) run_engine "${user_env[@]}" bash "$engine" install --port "${options_server_port:-5000}" --bundle "$package_root" "${package_check_args[@]}" || status=$? ;;
        upgrade) run_engine "${user_env[@]}" bash "$engine" upgrade --bundle "$package_root" "${package_check_args[@]}" || status=$? ;;
        configure) run_engine "${user_env[@]}" bash "$engine" configure --port "$options_server_port" --network "$options_network" || status=$? ;;
        repair) local user_repair_args=(); [[ -z $package_root || ! -d $package_root ]] || user_repair_args+=(--bundle "$package_root"); run_engine "${user_env[@]}" bash "$engine" repair "${user_repair_args[@]}" || status=$? ;;
        rollback) run_engine "${user_env[@]}" bash "$engine" rollback || status=$? ;;
      esac
      ;;
    linuxSystem)
      if [[ $operation_kind == repair && $(state_flag "$(mode_install_state "$options_mode")" installed) != true ]]; then
        run_engine bash "$staging_root/relaxkonos-deploy.sh" --recover-state "$(system_install_root)" "$(system_data_root)" || status=$?
      elif [[ $operation_kind == rollback ]]; then
        engine=$(system_engine_path)
        run_engine bash "$engine" --mode system --action rollback --non-interactive --install-root "$(system_install_root)" --data-root "$(system_data_root)" || status=$?
      else
        engine=$(system_engine_path)
        arguments=(bash "$engine" --mode system --non-interactive --language "$options_language" --install-root "$(system_install_root)" --data-root "$(system_data_root)")
        [[ "$options_auto_start" == null ]] || arguments+=(--auto-start "$options_auto_start")
        [[ "$options_guardian_enabled" == null ]] || arguments+=(--guardian-enabled "$options_guardian_enabled")
        [[ $options_allow_unsupported != true ]] || arguments+=(--allow-unsupported-system)
        # Upgrade and repair continue an existing installation; only install and upgrade consume the
        # staged package, so repair and rollback still work when no package was uploaded.
        case "$operation_kind" in
          install|upgrade)
            arguments+=(--bundle "$package_root" --action "$operation_kind" "${package_check_args[@]}")
            case "$options_network" in lan) arguments+=(--network lan);; *) arguments+=(--network local);; esac
            [[ -n $options_server_port ]] && arguments+=(--server-port "$options_server_port")
            if [[ -n $options_file_access ]]; then
              arguments+=(--file-access "$options_file_access")
            fi
            [[ -z $options_administrator_access ]] || arguments+=(--administrator-file-access "$options_administrator_access")
            [[ -z $options_root_access ]] || arguments+=(--root-file-access "$options_root_access")
            [[ $options_docker != true ]] || arguments+=(--docker-access)
            local roots_key flag scope
            for roots_key in fileRoots administratorFileRoots rootFileRoots; do
              case "$roots_key" in fileRoots) flag=--file-roots;; administratorFileRoots) flag=--administrator-file-roots;; rootFileRoots) flag=--root-file-roots;; esac
              write_roots_file "$roots_key"
              [[ ! -f $staging_root/$roots_key.txt ]] || arguments+=("$flag" "$staging_root/$roots_key.txt")
            done
            if [[ $options_certificate_mode == none ]]; then arguments+=(--certificate-mode none); fi
            if [[ $options_certificate_mode == custom ]]; then
              [[ -f $staging_root/certificate.pfx && -f $staging_root/certificate-password.txt ]] || launcher_fail invalid_request "custom certificate files are unavailable"
              arguments+=(--certificate-mode custom --certificate-path "$staging_root/certificate.pfx" --certificate-password-file "$staging_root/certificate-password.txt")
            fi
            if [[ $options_certificate_mode == selfSigned ]]; then
              [[ -n $options_self_signed_identities ]] || launcher_fail invalid_request "self-signed certificate names are required"
              arguments+=(--certificate-mode self-signed --self-signed-identities "$options_self_signed_identities")
            fi
            ;;
          configure)
            [[ -z $options_file_access ]] || arguments+=(--file-access "$options_file_access")
            write_roots_file fileRoots
            [[ ! -f $staging_root/fileRoots.txt ]] || arguments+=(--file-roots "$staging_root/fileRoots.txt")
            arguments+=(--action configure --server-port "$options_server_port")
            case "$options_network" in lan) arguments+=(--network lan);; *) arguments+=(--network local);; esac
            ;;
          repair)
            arguments+=(--action repair)
            [[ -z $package_root || ! -d $package_root ]] || arguments+=(--bundle "$package_root" --restore-payload)
            if [[ $options_certificate_mode == selfSigned ]]; then
              [[ -n $options_self_signed_identities ]] || launcher_fail invalid_request "self-signed certificate names are required"
              grep -Fq '"$CERTIFICATE_MODE_SET" == true && "$CERTIFICATE_MODE" == self-signed' "$engine" || launcher_fail not_supported "installed deployment scripts cannot regenerate certificates during repair; upgrade the server first"
              arguments+=(--certificate-mode self-signed --self-signed-identities "$options_self_signed_identities")
            fi
            ;;
        esac
        run_engine "${arguments[@]}" || status=$?
      fi
      ;;
  esac

  if ((status != 0)); then
    completed_at=$(now_utc)
    emit_event failed failed "" failed "部署动作未成功，请查看操作记录"
    exit 1
  fi

  save_managed_roots
  local file installed healthy
  file=$(mode_install_state "$options_mode")
  installed=$(state_flag "$file" installed); [[ -n $installed ]] || installed=false
  installation_id=$(state_field "$file" installationId)
  emit_event healthChecking running "" "" "正在核验 loopback 健康"
  healthy=$(health_probe "$options_mode")
  if [[ $installed != true || $healthy != true ]]; then
    completed_at=$(now_utc)
    emit_event failed failed "" health_check_failed "服务未通过健康核验"
    exit 1
  fi
  apply_firewall_choice "$file"
  record_snapshot=$(snapshot_json "$options_mode" "$file" "$healthy" "$installed" null)
  record_result=$(result_json "$options_mode" "$file" "$healthy" null)
  emit_event finalizing running "" "" "正在整理部署结果"
  completed_at=$(now_utc)
  emit_event completed succeeded 100 "" "部署动作完成"
}

# Never infer successful retention from an absent or unreadable installation
# record. Pass the exact verified identity down to the engine under its own lock.
uninstall_snapshot() { # phase(active|retain|delete) expectedId version
  local code
  code=$(cat <<'PY'
import json, os, re, stat, sys
path, mode, root, data, phase, expected, version = sys.argv[1:]
def require(ok):
    if not ok:
        raise ValueError()
def unique(items):
    fields = dict(items)
    require(len(fields) == len(items))
    return fields
try:
    try:
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    except FileNotFoundError:
        if phase == "delete":
            sys.exit(0)
        raise
    with os.fdopen(fd, "rb") as stream:
        info = os.fstat(fd)
        require(phase != "delete" and stat.S_ISREG(info.st_mode) and info.st_nlink == 1
                and info.st_uid == os.geteuid() and stat.S_IMODE(info.st_mode) == 0o600)
        raw = stream.read(65537)
        require(len(raw) <= 65536 and os.path.samestat(info, os.lstat(path)))
    record = json.loads(raw, object_pairs_hook=unique)
    personal = mode == "linuxUser"
    require(type(record["schemaVersion"]) is int and record["schemaVersion"] == (1 if personal else 2))
    require(record["mode"] == ("user" if personal else "linuxSystem"))
    require(record["installed"] is (phase == "active"))
    require(record["installRoot"] == os.path.realpath(root) and record["dataRoot"] == os.path.realpath(data))
    if personal:
        require(record["stateRoot"] == os.path.realpath(os.path.dirname(path)))
    require(re.fullmatch("rki-[0-9a-f]{32}", record["installationId"]))
    require(re.fullmatch("[0-9A-Za-z][0-9A-Za-z._-]{0,63}", record["version"]))
    if phase == "retain":
        require(record["installationId"] == expected and record["version"] == version)
        require(re.fullmatch("[0-9a-f]{64}", record["retainedIdentitySha256"]))
        require(record["purgeDatabaseSha256" if personal else "purgeDatabase"] is None)
    else:
        require("retainedIdentitySha256" not in record and "purgeDatabase" not in record
                and "purgeDatabaseSha256" not in record)
    print(json.dumps(record, separators=(",", ":")))
except (OSError, ValueError, TypeError, KeyError, RecursionError):
    sys.exit(65)
PY
  )
  local -a command=(python3 -I -c "$code" "$removal_state_file" "$options_mode"
    "$(mode_install_root "$options_mode")" "$(mode_data_root "$options_mode")" "$1" "$2" "$3")
  if [[ $options_mode == linuxSystem && $sudo_requested == true && $EUID -ne 0 ]]; then
    run_privileged "${command[@]}"
  else
    "${command[@]}"
  fi
}
action_uninstall() {
  emit_event validatingRequest running 5 "" "正在校验请求"
  emit_event acquiringLock running "" "" "正在获取独占操作锁"
  acquire_write_lock
  emit_event preflight running "" "" "正在执行权限与宿主预检"
  local removal_state_file removal_state_json original_id original_version
  removal_state_file=$(mode_install_state "$options_mode")
  removal_state_json=$(uninstall_snapshot active "" "") || launcher_fail uninstall_incomplete "无法确认当前安装记录"
  preflight_install
  require_expected_installation_id
  original_id=$(state_field "$removal_state_file" installationId)
  original_version=$(state_field "$removal_state_file" version)
  [[ -n $original_id && -n $original_version ]] || launcher_fail uninstall_incomplete "缺少安装身份或版本"
  emit_event snapshotting running "" "" "正在确认可保留的数据范围"
  emit_event stopping running "" "" "正在停止服务"

  local status=0 engine retained=true
  case "$options_mode" in
    linuxUser)
      engine=$(user_engine_path)
      local user_env=(env "RELAXKONOS_USER_DATA_ROOT=$(user_data_root)" "RELAXKONOS_USER_STATE_ROOT=$(user_state_root)" "RELAXKONOS_USER_CONFIG_ROOT=$(user_config_root)" "RELAXKONOS_USER_CACHE_ROOT=$(user_cache_root)")
      local guardian_args=()
      if [[ $options_guardian_enabled == true ]]; then guardian_args=(--keep-guardian); fi
      if [[ $options_retention == delete ]]; then
        run_engine "${user_env[@]}" bash "$engine" uninstall --expected-installation-id "$original_id" --delete-data --confirm-delete-data "${guardian_args[@]}" || status=$?
        retained=false
      else
        run_engine "${user_env[@]}" bash "$engine" uninstall --expected-installation-id "$original_id" --retain-data "${guardian_args[@]}" || status=$?
      fi
      ;;
    linuxSystem)
      engine=$(system_uninstall_engine_path)
      local component_args=()
      if [[ $options_guardian_enabled == true ]]; then component_args=(--keep-guardian); fi
      [[ -z $options_remove_components ]] || component_args=(--remove-components "$options_remove_components")
      if [[ $options_retention == delete ]]; then
        run_engine bash "$engine" --install-root "$(system_install_root)" --data-root "$(system_data_root)" --non-interactive --expected-installation-id "$original_id" "${component_args[@]}" --remove-data || status=$?
        retained=false
      else
        run_engine bash "$engine" --install-root "$(system_install_root)" --data-root "$(system_data_root)" --non-interactive --expected-installation-id "$original_id" "${component_args[@]}" || status=$?
      fi
      ;;
  esac
  if ((status != 0)); then
    completed_at=$(now_utc)
    emit_event failed failed "" uninstall_incomplete "卸载动作未完成，安装状态未被静默清除"
    exit 1
  fi

  local file=$removal_state_file
  removal_state_json=$(uninstall_snapshot "$options_retention" "$original_id" "$original_version") ||
    launcher_fail uninstall_incomplete "卸载后的安装记录与保留选择或原安装身份不符"
  # With retained data the receipt stays on the host so a reinstall can reuse the installation id.
  installation_id=$(state_field "$file" installationId)
  emit_event finalizing running "" "" "正在整理卸载结果"
  completed_at=$(now_utc)
  record_result=$(result_json "$options_mode" "$file" false "$retained")
  emit_event completed succeeded 100 "" "卸载完成"
}

# --- entry -------------------------------------------------------------------------------------
case "${1:-}" in
  --clear-operation)
    operation_id=${2:-}
    [[ $operation_id =~ ^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$ ]] || exit 64
    operation_id=${operation_id,,}
    ensure_journal
    exec 8>"$lock_path"
    flock -n 8 || exit 75
    [[ -f $(record_path) && ! -L $(record_path) ]] || exit 66
    if [[ -f $(record_path) ]]; then
      python3 - "$(record_path)" "$operation_id" <<'PY'
import json, sys
with open(sys.argv[1], encoding='utf-8') as f:
    receipt = json.load(f)
if receipt.get('operationId') != sys.argv[2] or receipt.get('state') not in ('succeeded', 'failed', 'cancelled', 'interrupted'):
    sys.exit(65)
PY
      [[ $? == 0 ]] || exit 65
    fi
    # Never erase the last evidence of a used operation ID.
    digest_file=$(digest_path)
    [[ -f $digest_file && ! -L $digest_file && $(<"$digest_file") =~ ^[0-9a-f]{64}$ ]] || exit 65
    # Keep the request digest to prevent a cleared operation from executing again.
    rm -f -- "$(diagnostics_path)" "$(events_path)" "$(record_path)"
    exit $?
    ;;
  --recover-state)
    deployment_python recover "${2:-/opt/relaxkonos}" "${3:-/var/lib/relaxkonos}"
    exit $?
    ;;
  --diagnostics)
    operation_id=${2:-}
    [[ $operation_id =~ ^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$ ]] || exit 64
    operation_id=${operation_id,,}
    ensure_journal
    [[ -f $(record_path) ]] || exit 66
    [[ -f $(diagnostics_path) && ! -L $(diagnostics_path) ]] || exit 0
    head -c 65536 -- "$(diagnostics_path)"
    exit 0
    ;;
  --query)
    operation_id=${2:-}
    [[ $operation_id =~ ^[0-9a-fA-F-]{36}$ ]] || { launcher_note "usage: $0 --query OPERATION_ID"; exit 64; }
    operation_id=${operation_id,,}
    ensure_journal
    [[ -f $(record_path) ]] || { launcher_note "operation not found: $operation_id"; exit 66; }
    read_operation_receipt
    exit 0
    ;;
  --list)
    ensure_journal
    [[ -d $operations_root ]] || exit 0
    find "$operations_root" -maxdepth 1 -name '*.json' -printf '%T@ %f\n' 2>/dev/null | sort -rn | head -n 20 | cut -d' ' -f2- || true
    exit 0
    ;;
  ''|--run) ;;
  --run-with-sudo)
    sudo_requested=true
    IFS= read -r sudo_password || true
    ;;
  *) launcher_note "usage: $0 [--run|--query OPERATION_ID|--list]"; exit 64;;
esac

ensure_journal
read_request
parse_request
trap cleanup_staged_payload EXIT
register_operation_request
started_at=$(now_utc)
finish_operation() {
  local status=$?
  trap - EXIT
  # An unexpected shell exit must not leave a durable running receipt.
  case "$record_state" in
    succeeded|failed|cancelled|interrupted) ;;
    *)
      completed_at=$(now_utc)
      emit_event failed failed "" failed "部署进程意外退出，请查看操作记录"
      [[ $status != 0 ]] || status=1
      ;;
  esac
  cleanup_staged_payload || true
  exit "$status"
}
trap finish_operation EXIT
authenticate_sudo
case "$operation_kind" in
  probe) action_probe;;
  status) action_status;;
  install|upgrade|repair|configure|rollback) action_install_like;;
  firewall) action_firewall;;
  uninstall) action_uninstall;;
esac
exit 0
