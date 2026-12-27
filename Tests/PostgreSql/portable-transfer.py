"""Disposable PostgreSQL 18 Linux clusters. Also accepts a source from portable-source.ps1."""
import hashlib
import os
from pathlib import Path
import secrets
import subprocess
import sys
import uuid


phase = sys.argv[1] if len(sys.argv) > 1 else ""
if not __debug__ or not ((len(sys.argv) == 2 and phase in ("prepare", "receive", "verify")) or
                         (len(sys.argv) == 3 and phase == "send")):
    raise SystemExit("Use prepare, send <target>, receive or verify with Python assertions enabled.")
sending = phase == "send"
root = Path("source" if sending else "target").resolve()
port = "54197" if sending else "54198"
os.umask(0o077)
if phase == "prepare" or sending:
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


def send(origin, target):
    sql("""
        SET ROLE rksource;
        INSERT INTO public.items SELECT i, 'transfer-proof-' || i || chr(9) || chr(10) || chr(92) || '測試',
            decode('00ff','hex'), i / 10.0 FROM generate_series(1, 1024) i;
        INSERT INTO public.items VALUES (2000, NULL, NULL, NULL);
        INSERT INTO public.notes SELECT '2026-01-02 03:04:05+08', '{"n":13}', true FROM generate_series(1, 2);
        """)
    key = secrets.token_bytes(32)
    args = [origin, target, str(uuid.uuid4()), hashlib.sha256(key).hexdigest().upper()]
    result = subprocess.run(["./server/RelaxKonOS.Server", "postgresql-transfer", "send",
                             *args[:3], port, args[3]], input=key + bytes([len(password)]) + password,
                            capture_output=True, timeout=65)
    assert result.returncode == 0 and result.stdout and not result.stderr, result.returncode
    (root / "key").write_bytes(key)
    (root / "args").write_text(" ".join(args))
    (root / "bundle.json").write_bytes(result.stdout)
    print("sender SHA256", hashlib.sha256(result.stdout).hexdigest(), flush=True)
    sql("DELETE FROM public.items WHERE id=2000")


def check(identity, *, restarted=False):
    origin, target, batch, fingerprint = Path("args").read_text().split()
    key = Path("key").read_bytes()
    artifact = Path("bundle.json").read_bytes()
    assert len(key) == 32 and hashlib.sha256(key).hexdigest().upper() == fingerprint
    assert target == identity and origin.split("/")[0] != target.split("/")[0]
    assert b"transfer-proof-" not in artifact
    print("bundle SHA256", hashlib.sha256(artifact).hexdigest(), flush=True)

    def transfer(reason, expected=66, *, action="receive", sender=origin, destination=target,
                 token=batch, data=artifact, secret=key, credential=password):
        result = subprocess.run(["./server/RelaxKonOS.Server", "postgresql-transfer", action,
                                 sender, destination, token, port, fingerprint],
                                input=secret + bytes([len(credential)]) + credential + data,
                                capture_output=True, timeout=65)
        assert result.returncode == expected and not result.stdout, (reason, result.returncode)
        assert result.stderr.strip() == (b"postgresql.transfer_refused" if expected else b""), reason
        print(reason, result.returncode, flush=True)

    if restarted:
        transfer("read-only verify after restart", 0, action="verify")
        verify()
        return

    transfer("verify empty target", action="verify")
    assert sql("SELECT count(*) FROM public.items") == "0"
    transfer("wrong key", secret=secrets.token_bytes(32))
    transfer("wrong password", credential=secrets.token_bytes(24).hex().encode())
    transfer("wrong source", sender="1/" + origin.split("/", 1)[1])
    transfer("wrong target", destination="2/" + target.split("/", 1)[1])
    transfer("same cluster", sender=target.split("/")[0] + "/" + origin.split("/", 1)[1])
    transfer("wrong batch", token=str(uuid.uuid4()))
    damaged = bytearray(artifact)
    damaged[-20] = ord("a") if damaged[-20] != ord("a") else ord("b")
    transfer("tampering", data=damaged)
    transfer("verify tampering", action="verify", data=damaged)
    sql("ALTER TABLE public.notes ADD COLUMN extra integer")
    transfer("schema drift")
    transfer("verify schema drift", action="verify")
    sql("ALTER TABLE public.notes DROP COLUMN extra")
    # Dropped columns are unsupported, so provision a fresh matching relation.
    transfer("dropped column")
    sql("DROP TABLE public.notes; SET ROLE rktarget; " + notes)
    sql("INSERT INTO public.notes VALUES (NULL,NULL,false)")
    transfer("nonempty destination")
    assert sql("SELECT count(*) FROM public.notes WHERE NOT live") == "1"
    sql("TRUNCATE public.notes; REVOKE INSERT ON public.notes FROM rktarget")
    transfer("no INSERT on second table")
    assert sql("SELECT count(*) FROM public.items") == "0"
    sql("GRANT INSERT ON public.notes TO rktarget")
    transfer("restore", 0)
    transfer("replay")
    # Reconcile independently of the import result with writes disabled.
    sql("""
        REVOKE INSERT, UPDATE, DELETE, TRUNCATE ON public.items, public.notes FROM rktarget;
        ALTER ROLE rktarget SET default_transaction_read_only = on;
        """)
    transfer("read-only verify", 0, action="verify")
    sql("CREATE INDEX notes_live ON public.notes(live)")
    transfer("verify index-only drift", action="verify")
    sql("DROP INDEX public.notes_live")
    transfer("verify wrong batch", action="verify", token=str(uuid.uuid4()))
    transfer("verify wrong key", action="verify", secret=secrets.token_bytes(32))
    sql("UPDATE public.items SET price=1.25 WHERE id=1")
    transfer("verify changed value", action="verify")
    assert sql("SELECT price FROM public.items WHERE id=1") == "1.25"
    sql("UPDATE public.items SET price=0.10 WHERE id=1")
    sql("DELETE FROM public.notes WHERE ctid IN (SELECT ctid FROM public.notes LIMIT 1)")
    transfer("verify missing duplicate", action="verify")
    assert sql("SELECT count(*) FROM public.notes") == "1"
    sql("INSERT INTO public.notes SELECT * FROM public.notes")
    transfer("verify reordered rows", 0, action="verify")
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
    role = "rksource" if sending else "rktarget"
    if phase == "prepare" or sending:
        sql(f"""
            CREATE ROLE {role} LOGIN PASSWORD '{password.decode()}';
            GRANT EXECUTE ON FUNCTION pg_catalog.pg_control_system() TO {role};
            GRANT CREATE ON SCHEMA public TO {role};
            SET ROLE {role};
            CREATE TABLE public.items (id integer PRIMARY KEY, note text, raw bytea, price numeric(10,2));
            {notes}
            """)
    endpoint = sql(f"""
        SELECT concat_ws('/', system_identifier, d.oid, r.oid, datname, rolname)
        FROM pg_control_system(), pg_database d, pg_roles r WHERE datname='postgres' AND rolname='{role}'
        """)
    if sending:
        send(endpoint, sys.argv[2])
    elif phase == "prepare":
        print(endpoint)
    else:
        check(endpoint, restarted=phase == "verify")
finally:
    subprocess.run(ctl + ["-m", "fast", "stop"], check=True, stdout=subprocess.DEVNULL)
