"""Two disposable Linux/PostgreSQL 18 instances. Never use against an installed cluster."""
import hashlib
import json
import os
from pathlib import Path
import pwd
import secrets
import shutil
import subprocess
import sys
import uuid


work = Path.cwd()
os.umask(0o077)
if not __debug__ or not os.getuid() or work.stat().st_mode & 0o777 != 0o700:
    raise SystemExit("Require an unprivileged user and a private directory")
server = work / "server/RelaxKonOS.Server"
tools = Path(shutil.which("postgres")).parent
host = hashlib.sha256(Path("/etc/machine-id").read_bytes().strip()).hexdigest().upper()
tool_hash = hashlib.sha256(b"".join((tools / name).read_bytes() for name in
                                    ("postgres", "pg_controldata", "pg_checksums"))).hexdigest().upper()
archive = work / "cluster.bin"
root = work / "original"
port = "54249"


def sql(database, text):
    result = subprocess.run([tools / "psql", "-XqAtw", "-h", work, "-p", port, "-U", "postgres",
                             "-v", "ON_ERROR_STOP=1", "-d", database], input=text.encode(),
                            capture_output=True, timeout=30)
    assert result.returncode == 0, "Fixture SQL failed"
    return result.stdout.decode().strip()


def settings():
    # Only map the OS identity performing the rehearsal. Never load source HBA.
    (work / "hba").write_text("local all postgres peer map=recovery\nlocal all all reject\n")
    (work / "ident").write_text("recovery " + pwd.getpwuid(os.getuid()).pw_name + " postgres\n")
    (work / "postgresql.conf").write_text(f"""
listen_addresses = ''
unix_socket_directories = '{work}'
unix_socket_permissions = 0700
port = {port}
hba_file = '{work}/hba'
ident_file = '{work}/ident'
jit = off
""")


def ctl(data, start):
    args = [tools / "pg_ctl", "-w", "-D", data]
    args += ["-l", work / "pg.log", "-o", f"-c config_file={work}/postgresql.conf", "start"] if start else ["-m", "fast", "stop"]
    subprocess.run(args, check=True, stdout=subprocess.DEVNULL, timeout=75)


def witness():
    result = sql("postgres", """
        SELECT system_identifier FROM pg_control_system();
        SHOW listen_addresses;
        SELECT current_setting('listen_addresses') = '';
        SELECT count(*) FROM pg_database WHERE datname IN ('warehouse','reports') AND datdba='cold_owner'::regrole;
        SELECT count(*) FROM pg_auth_members WHERE member='cold_owner'::regrole AND roleid='cold_read'::regrole;
        """)
    identity, _, offline, dbs, membership = result.splitlines()
    assert (offline, dbs, membership) == ("t", "2", "1")
    assert sql("warehouse", """
        SELECT count(*), sum(id), count(*) FILTER (WHERE detail='cold-value-' || id || '-資料') FROM shop.sales;
        SELECT last_value FROM shop.sales_id_seq;
        SELECT count(*) FROM shop.links JOIN shop.sales ON sale=id;
        SELECT count(*) FROM pg_constraint WHERE conrelid='shop.links'::regclass AND contype='f';
        SELECT has_table_privilege('cold_read','shop.sales','SELECT');
        """) == "4096|8390656|4096\n4096\n2\n1\nt"
    assert sql("reports", """
        SELECT n, exact::text FROM summary;
        SELECT count(*) FROM pg_indexes WHERE tablename='facts' AND indexname='lookup';
        """) == "2|100.25\n1"
    return identity


def fixture():
    subprocess.run([tools / "initdb", "-D", root, "-U", "postgres", "--data-checksums", "-E", "UTF8",
                    "--locale=C", "--auth-local=peer", "--auth-host=scram-sha-256"],
                   stdout=subprocess.DEVNULL, check=True)
    settings()
    ctl(root, True)
    try:
        sql("postgres", f"""
            CREATE ROLE cold_read;
            CREATE ROLE cold_owner LOGIN PASSWORD '{secrets.token_hex(32)}';
            GRANT cold_read TO cold_owner;
            CREATE DATABASE warehouse OWNER cold_owner;
            CREATE DATABASE reports OWNER cold_owner;
            """)
        sql("warehouse", """
            SET ROLE cold_owner;
            CREATE SCHEMA shop;
            CREATE TABLE shop.sales (id int GENERATED ALWAYS AS IDENTITY PRIMARY KEY, detail text NOT NULL);
            INSERT INTO shop.sales(detail) SELECT 'cold-value-' || n || '-資料' FROM generate_series(1,4096) n;
            CREATE TABLE shop.links (sale int REFERENCES shop.sales(id));
            INSERT INTO shop.links VALUES(1),(4096);
            GRANT SELECT ON shop.sales TO cold_read;
            """)
        sql("reports", """
            SET ROLE cold_owner;
            CREATE TABLE facts (amount numeric(12,2));
            INSERT INTO facts VALUES (0.01),(100.24);
            CREATE INDEX lookup ON facts(amount);
            CREATE VIEW summary AS SELECT count(*) n, sum(amount) exact FROM facts;
            """)
        print("PASS source cluster", witness(), flush=True)
        relation = sql("warehouse", "SELECT pg_relation_filepath('shop.sales')")
        assert relation.startswith("base/") and ".." not in relation

        live = arguments(root)
        assert invoke("export", root, live, key, 66) == b""
        print("PASS active cluster refused", flush=True)
    finally:
        ctl(root, False)
    return root / relation


def arguments(data):
    control = hashlib.sha256((data / "global/pg_control").read_bytes()).hexdigest().upper()
    return [host, sys.argv[2], str(uuid.uuid4()), control, tool_hash, hashlib.sha256(key).hexdigest().upper()]


def invoke(mode, path, pins, stdin, status):
    result = subprocess.run([server, "postgresql-cluster", mode, *pins, tools, path], input=stdin,
                            capture_output=True, timeout=180)
    assert result.returncode == status, (mode, result.returncode, status)
    if mode == "restore":
        assert not result.stdout and not any(work.glob(".pg-recovery-*"))
    return result.stdout


if sys.argv[1] == "export":
    assert len(sys.argv) == 3 and sys.argv[2] != host and not archive.exists()
    key = secrets.token_bytes(32)
    relation = fixture()
    args = arguments(root)
    extra = root / "server.key"
    extra.write_bytes(b"fixture")
    try:
        assert not invoke("export", root, args, key, 66)
    finally:
        extra.unlink()
    print("PASS unexpected file refused")
    with relation.open("r+b", buffering=0) as data:
        data.seek(8000)
        saved = data.read(1)
        data.seek(8000)
        data.write(bytes([saved[0] ^ 1]))
        try:
            assert not invoke("export", root, args, key, 66)
        finally:
            data.seek(8000)
            data.write(saved)
    print("PASS page checksum mismatch refused")
    status = subprocess.check_output([tools / "pg_controldata", "-D", root], text=True,
                                     env=dict(os.environ, LC_ALL="C"))
    name, = [line.split(":")[1].strip() for line in status.splitlines()
             if line.startswith("Latest checkpoint's REDO WAL file:")]
    assert len(name) == 24 and all(c in "0123456789ABCDEF" for c in name)
    wal = root / "pg_wal" / name
    held = work / "held"
    assert not held.exists()
    wal.rename(held)
    try:
        assert not invoke("export", root, args, key, 66)
    finally:
        held.rename(wal)
    print("PASS missing checkpoint WAL refused")
    link = root / "pg_tblspc/11111"
    link.symlink_to(work)
    try:
        assert not invoke("export", root, args, key, 66)
    finally:
        link.unlink()
    os.link(root / "PG_VERSION", root / "global/alias")
    try:
        assert not invoke("export", root, args, key, 66)
    finally:
        (root / "global/alias").unlink()
    print("PASS symlink and hardlink refused")
    packet = invoke("export", root, args, key, 0)
    assert packet and b"cold-value-" not in packet and b"cold_owner" not in packet
    archive.write_bytes(packet)
    Path("arguments.json").write_text(json.dumps(args))
    Path("key").write_bytes(key)
    print("PASS encrypted export", args[2], args[3], len(packet), hashlib.sha256(packet).hexdigest())
elif sys.argv[1] == "restore":
    args = json.loads(Path("arguments.json").read_bytes())
    key = Path("key").read_bytes()
    packet = archive.read_bytes()
    assert args[0] == sys.argv[2] and args[1] == host and args[4] == tool_hash
    assert hashlib.sha256(key).hexdigest().upper() == args[5]
    print("PASS ciphertext received", hashlib.sha256(packet).hexdigest(), flush=True)
    destination = work / "recovered"
    assert not destination.exists()
    def refuse(reason, raw, pins=args, secret=key):
        invoke("restore", destination, pins, secret + raw, 66)
        assert not destination.exists()
        print("PASS refused", reason, flush=True)

    for i, label in enumerate(("source", "target", "batch", "control", "toolchain", "fingerprint")):
        changed = args.copy()
        changed[i] = str(uuid.uuid4()) if i == 2 else "A" * 64
        refuse(label, packet, changed)
    refuse("wrong key", packet, secret=secrets.token_bytes(32))
    first = 4 + int.from_bytes(packet[:4], "little")
    second = first + 4 + int.from_bytes(packet[first:first+4], "little")
    refuse("repeated frame", packet[:first] + packet)
    refuse("omitted frame", packet[:first] + packet[second:])
    refuse("truncation", packet[:-1])
    refuse("trailing bytes", packet + b"x")
    corrupted = bytearray(packet)
    corrupted[second-18] ^= 1
    refuse("corrupt payload", corrupted)
    # Hold back EOF so a local staging change happens after decryption and before publication.
    def drift(reason, change):
        with subprocess.Popen([server, "postgresql-cluster", "restore", *args, tools, destination],
                              stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE) as process:
            try:
                process.stdin.write(key + packet)
                process.stdin.flush()
                stage, = work.glob(".pg-recovery-*")
                change(stage / "data" / "pg_hba.conf")
                out, err = process.communicate(timeout=180)
                assert process.returncode == 66 and not out and err.strip() == b"postgresql.cluster_refused"
            finally:
                if process.poll() is None:
                    process.kill()
        assert not destination.exists() and not any(work.glob(".pg-recovery-*"))
        print("PASS rejected post-decryption", reason, flush=True)

    def change_bytes(path):
        content = path.read_bytes()
        path.write_bytes(bytes([content[0] ^ 1]) + content[1:])

    def replace(path):
        new = path.with_suffix(".replacement")
        new.write_bytes(path.read_bytes())
        new.replace(path)

    drift("settings content drift", change_bytes)
    drift("identical settings replacement", replace)
    drift("settings permission change", lambda path: path.chmod(0o644))
    drift("unexpected file", lambda path: (path.parent / "global" / "extra").write_bytes(b"fixture"))
    invoke("restore", destination, args, key + packet, 0)
    data = destination / "data"
    assert (destination / "source-settings/pg_hba.conf").is_file()
    assert not any((data / name).exists() for name in ("pg_hba.conf", "postgresql.conf", "postgresql.auto.conf", "pg_ident.conf"))
    assert hashlib.sha256((data / "global/pg_control").read_bytes()).hexdigest().upper() == args[3]
    assert all((f.stat().st_mode & 0o777) == (0o700 if f.is_dir() else 0o600) for f in destination.rglob("*"))
    invoke("restore", destination, args, key + packet, 66)
    print("PASS isolated restore, exact control, private permissions and no overwrite", flush=True)
    settings()
    for run in range(2):
        ctl(data, True)
        try:
            if run == 0:
                sql("postgres", "ALTER ROLE cold_owner NOLOGIN PASSWORD NULL;")
            assert sql("postgres", "SELECT count(*) FROM pg_authid WHERE rolpassword IS NOT NULL") == "0"
            assert sql("postgres", "SELECT rolcanlogin FROM pg_roles WHERE rolname='cold_owner'") == "f"
            print("PASS isolated start", run+1, witness(), "old login disabled", flush=True)
        finally:
            ctl(data, False)
else:
    raise SystemExit("Use export <target> or restore <source>")
