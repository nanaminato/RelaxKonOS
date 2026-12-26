"""Disposable PostgreSQL 18 Linux destination for portable-source.ps1."""
import hashlib
import os
from pathlib import Path
import secrets
import subprocess
import sys
import uuid


root = Path("target").resolve()
phase = sys.argv[1]
if phase not in ("prepare", "receive", "verify") or not __debug__:
    raise SystemExit("Use prepare, receive or verify with Python assertions enabled.")
port = "54198"
os.umask(0o077)
if phase == "prepare":
    root.mkdir(mode=0o700)
    admin = secrets.token_hex(32)
    (root / "admin").write_text(admin)
    (root / "pgpass").write_text(f"127.0.0.1:{port}:postgres:postgres:{admin}\n")
    (root / "role").write_text(secrets.token_hex(32))
    subprocess.run(["initdb", "-D", root / "data", "--no-locale", "--encoding=UTF8",
                    "-U", "postgres", "--auth=scram-sha-256", f"--pwfile={root}/admin"],
                   check=True, stdout=subprocess.DEVNULL)
password = (root / "role").read_bytes()


def sql(text):
    result = subprocess.run(["psql", "-XqAtw", "-h", "127.0.0.1", "-U", "postgres",
                             "-d", "postgres", "-p", port, "-v", "ON_ERROR_STOP=1"],
                            input=text.encode(), capture_output=True,
                            env=dict(os.environ, PGPASSFILE=str(root / "pgpass"), PGREQUIREAUTH="scram-sha-256"))
    assert result.returncode == 0, "fixture SQL failed"
    return result.stdout.decode().strip()


def check(identity):
    origin, target, batch, fingerprint = Path("args").read_text().split()
    key = Path("key").read_bytes()
    artifact = Path("bundle.json").read_bytes()
    assert len(key) == 32 and hashlib.sha256(key).hexdigest().upper() == fingerprint
    assert target == identity and origin.split("/")[0] != target.split("/")[0]
    assert b"transfer-proof-" not in artifact
    print("bundle SHA256", hashlib.sha256(artifact).hexdigest(), flush=True)

    def receive(reason, expected=66, sender=origin, destination=target, token=batch,
                data=artifact, secret=key, credential=password):
        result = subprocess.run(["./server/RelaxKonOS.Server", "postgresql-transfer", "receive",
                                 sender, destination, token, port, fingerprint],
                                input=secret + bytes([len(credential)]) + credential + data,
                                capture_output=True, timeout=65)
        assert result.returncode == expected and not result.stdout, (reason, result.returncode)
        assert result.stderr.strip() == (b"postgresql.transfer_refused" if expected else b""), reason
        print(reason, result.returncode, flush=True)

    receive("wrong key", secret=secrets.token_bytes(32))
    receive("wrong password", credential=secrets.token_bytes(24).hex().encode())
    receive("wrong source", sender="1/" + origin.split("/", 1)[1])
    receive("wrong target", destination="2/" + target.split("/", 1)[1])
    receive("same cluster", sender=target.split("/")[0] + "/" + origin.split("/", 1)[1])
    receive("wrong batch", token=str(uuid.uuid4()))
    damaged = bytearray(artifact)
    damaged[-20] = ord("a") if damaged[-20] != ord("a") else ord("b")
    receive("tampering", data=damaged)
    sql("ALTER TABLE public.notes ADD COLUMN extra integer")
    receive("schema drift")
    sql("ALTER TABLE public.notes DROP COLUMN extra")
    # Dropped columns are unsupported, so provision a fresh matching relation.
    receive("dropped column")
    sql("DROP TABLE public.notes; SET ROLE rktarget; " + notes)
    sql("INSERT INTO public.notes VALUES (NULL,NULL,false)")
    receive("nonempty destination")
    assert sql("SELECT count(*) FROM public.notes WHERE NOT live") == "1"
    sql("TRUNCATE public.notes; REVOKE INSERT ON public.notes FROM rktarget")
    receive("no INSERT on second table")
    assert sql("SELECT count(*) FROM public.items") == "0"
    sql("GRANT INSERT ON public.notes TO rktarget")
    receive("restore", 0)
    receive("replay")
    log = (root / "pg-log").read_text()
    assert "permission denied for table notes" in log and 'COPY public."notes" FROM STDIN' in log
    verify()


def verify():
    assert sql("""
        SELECT count(*), count(*) FILTER (WHERE note IS NULL AND id=2000 AND raw IS NULL AND price IS NULL),
               count(*) FILTER (WHERE note='transfer-proof-' || id || chr(9) || chr(10) || chr(92) || '測試'
                    AND raw=decode('00ff','hex') AND price=id/10.0 AND id BETWEEN 1 AND 1024)
        FROM public.items;
        SELECT count(*), count(*) FILTER (WHERE stamp='2026-01-01 19:04:05+00' AND live AND detail='{"n":13}')
        FROM public.notes;
        SELECT count(*) FROM pg_roles WHERE rolname='rksource';
        SELECT count(*) FROM pg_tables WHERE schemaname='public' AND tableowner='rktarget';
        """) == "1025|1|1024\n2|2\n0\n2"
    print("1027 rows verified, original target ownership, no source role")


notes = "CREATE TABLE public.notes (stamp timestamptz, detail jsonb, live boolean);"
ctl = ["pg_ctl", "-D", root / "data", "-w"]
subprocess.run(ctl + ["-l", root / "pg-log", "-o", f"-k {root} -h 127.0.0.1 -p {port}", "start"],
               check=True, stdout=subprocess.DEVNULL)
try:
    if phase == "prepare":
        sql(f"""
            CREATE ROLE rktarget LOGIN PASSWORD '{password.decode()}';
            GRANT EXECUTE ON FUNCTION pg_catalog.pg_control_system() TO rktarget;
            GRANT CREATE ON SCHEMA public TO rktarget;
            SET ROLE rktarget;
            CREATE TABLE public.items (id integer PRIMARY KEY, note text, raw bytea, price numeric(10,2));
            {notes}
            """)
    endpoint = sql("""
        SELECT concat_ws('/', system_identifier, d.oid, r.oid, datname, rolname)
        FROM pg_control_system(), pg_database d, pg_roles r WHERE datname='postgres' AND rolname='rktarget'
        """)
    if phase == "prepare":
        print(endpoint)
    elif phase == "receive":
        check(endpoint)
    else:
        assert endpoint == Path("args").read_text().split()[1]
        verify()
finally:
    subprocess.run(ctl + ["-m", "fast", "stop"], check=True, stdout=subprocess.DEVNULL)
