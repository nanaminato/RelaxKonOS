"""Disposable MySQL 8.4 data only. Never run against a registered instance."""
import hashlib
import json
import os
from pathlib import Path
import secrets
import shutil
import subprocess
import sys
import time
import uuid


work = Path.cwd()
if (not __debug__ or not os.getuid() or work.stat().st_mode & 0o777 != 0o700 or
        len(sys.argv) != 4 or sys.argv[1] not in ("export", "restore")):
    raise SystemExit("Use export <target> <mysql-prefix> or restore <source> <mysql-prefix> in a new private directory")
os.umask(0o077)
engine = Path(sys.argv[3]).resolve(strict=True)
mysqld = engine / "sbin/mysqld"
client = engine / "bin/mysql"
server = work / "server/RelaxKonOS.Server"
archive = work / "cluster.bin"
admin = work / "admin.cnf"
sock = work / "mysql.sock"
tool_hash = hashlib.sha256(mysqld.read_bytes() + (engine / "bin/innochecksum").read_bytes()).hexdigest().upper()
host = hashlib.sha256(Path("/etc/machine-id").read_bytes().strip()).hexdigest().upper()
assert host != sys.argv[2] and len(sys.argv[2]) == 64
options = [mysqld, "--no-defaults", f"--basedir={engine}", "--skip-networking", "--mysqlx=OFF",
           "--skip-log-bin", "--skip-replica-start", "--event-scheduler=OFF", "--secure-file-priv=NULL",
           "--persisted-globals-load=OFF", "--innodb-fast-shutdown=0", "--innodb-redo-log-capacity=16M",
           "--innodb-buffer-pool-size=32M", f"--socket={sock}", f"--pid-file={work}/fixture.pid",
           f"--log-error={work}/mysqld.log"]


def sql(query):
    result = subprocess.run([client, f"--defaults-file={admin}", "--no-login-paths", "--protocol=SOCKET",
                             f"--socket={sock}", "--user=root", "--batch", "--raw", "--skip-column-names",
                             "--default-character-set=utf8mb4"], input=query.encode(), capture_output=True, timeout=25)
    assert result.returncode == 0, "fixture SQL failed"
    return result.stdout.decode().strip()


def start(data):
    assert not sock.exists() and not (work / "fixture.pid").exists()
    process = subprocess.Popen([*options, f"--datadir={data}"], stdout=subprocess.DEVNULL,
                               stdin=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        for _ in range(300):
            assert process.poll() is None, "server did not start"
            if sock.exists() and (work / "fixture.pid").exists():
                assert int((work / "fixture.pid").read_text()) == process.pid
                if sql("SELECT @@skip_networking,@@log_bin,@@innodb_fast_shutdown,@@datadir") == f"1\t0\t0\t{data}/":
                    return process
                raise AssertionError("unexpected instance")
            time.sleep(.1)
        raise AssertionError("server startup timeout")
    except BaseException:
        stop(process)
        raise


def stop(process):
    if process.poll() is None:
        process.terminate()
        process.wait(timeout=90)
    assert process.returncode == 0 and not sock.exists() and not (work / "fixture.pid").exists()


def change_password():
    value = secrets.token_hex(32)
    sql(f"ALTER USER 'root'@'localhost' IDENTIFIED BY '{value}'")
    admin.write_text(f"[client]\npassword={value}\n")


def witness():
    result = sql("""
        SELECT @@server_uuid;
        SELECT COUNT(*), SUM(id), SUM(detail=CONCAT('mysql-cold-',id,'-資料')) FROM shop.items;
        SELECT COUNT(*) FROM shop.links JOIN shop.items ON item=id;
        SELECT COUNT(*) FROM information_schema.referential_constraints
            WHERE constraint_schema='shop' AND table_name='links';
        SELECT n,total FROM reports.summary;
        SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema='reports'
            AND table_name='facts' AND index_name='lookup';
        SELECT COUNT(*) FROM information_schema.table_privileges
            WHERE table_schema='shop' AND table_name='items' AND privilege_type='SELECT'
            AND grantee LIKE '%cold_reader%';
        SELECT COUNT(*) FROM mysql.role_edges WHERE from_user='cold_reader' AND to_user='cold_user';
        """).splitlines()
    assert result[1:] == ["1024\t524800\t1024", "2", "1", "2\t100.25", "1", "1", "1"]
    tables = sql("CHECK TABLE shop.items, shop.links, reports.facts").splitlines()
    assert len(tables) == 3 and all(row.endswith("\tstatus\tOK") for row in tables)
    return str(uuid.UUID(result[0]))


def inspect(data, expected=0):
    result = subprocess.run([server, "mysql-cluster", "inspect", tool_hash, engine, data],
                            timeout=120, capture_output=True)
    assert result.returncode == expected, ("inspect", result.returncode, expected)
    if expected:
        assert not result.stdout
    return result.stdout.decode().strip()


def transfer(action, path, pins, key, expected, packet=None):
    import tempfile
    with tempfile.TemporaryFile(dir=work) as stream:
        stream.write(key)
        if packet:
            with packet.open("rb") as incoming:
                shutil.copyfileobj(incoming, stream)
        stream.seek(0)
        with (archive.open("xb") if action == "export" and not expected else
              tempfile.TemporaryFile(dir=work)) as output:
            result = subprocess.run([server, "mysql-cluster", action, *pins, engine, path],
                                    stdin=stream, stdout=output, stderr=subprocess.PIPE, timeout=300)
            assert result.returncode == expected, (action, result.returncode, expected)
            if expected or action == "restore":
                assert output.tell() == 0
    assert not any(work.glob(".mysql-recovery-*"))


def packet_hash():
    with archive.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


if sys.argv[1] == "export":
    source = work / "original"
    assert not source.exists() and not archive.exists()
    subprocess.run([*options, "--initialize-insecure", f"--datadir={source}"], timeout=90, check=True,
                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    source.chmod(0o700)
    admin.write_text("[client]\n")
    proc = start(source)
    try:
        change_password()
        sql(f"""
            CREATE DATABASE shop;
            CREATE DATABASE reports;
            CREATE TABLE shop.items (id INT PRIMARY KEY AUTO_INCREMENT, detail VARCHAR(64) NOT NULL);
            INSERT INTO shop.items(detail) SELECT CONCAT('mysql-cold-',1+a.n+32*b.n,'-資料')
              FROM (WITH RECURSIVE seq(n) AS (SELECT 0 UNION ALL SELECT n+1 FROM seq WHERE n<31)
                    SELECT n FROM seq) a
              CROSS JOIN (WITH RECURSIVE seq(n) AS (SELECT 0 UNION ALL SELECT n+1 FROM seq WHERE n<31)
                          SELECT n FROM seq) b ORDER BY b.n,a.n;
            CREATE TABLE shop.links (item INT, FOREIGN KEY (item) REFERENCES shop.items(id));
            INSERT INTO shop.links VALUES (1),(1024);
            CREATE TABLE reports.facts (amount DECIMAL(12,2), INDEX lookup(amount));
            INSERT INTO reports.facts VALUES (0.01),(100.24);
            CREATE VIEW reports.summary AS SELECT COUNT(*) n, SUM(amount) total FROM reports.facts;
            CREATE ROLE 'cold_reader';
            CREATE USER 'cold_user'@'localhost' IDENTIFIED BY '{secrets.token_hex(32)}';
            GRANT SELECT ON shop.items TO 'cold_reader';
            GRANT 'cold_reader' TO 'cold_user'@'localhost';
            """)
        origin = witness()
        (work / "original.id").write_text(origin)
        print("PASS source", origin, flush=True)
        inspect(source, 66)
        print("PASS refused running instance", flush=True)
    finally:
        stop(proc)

    control = inspect(source)
    key = secrets.token_bytes(32)
    pins = [host, sys.argv[2], str(uuid.uuid4()), control, tool_hash, hashlib.sha256(key).hexdigest().upper()]
    datafile = source / "shop/items.ibd"
    held = work / "held"
    datafile.rename(held)
    try:
        transfer("export", source, pins, key, 66)
    finally:
        held.rename(datafile)
    print("PASS refused missing file against approved digest", flush=True)
    with datafile.open("r+b", buffering=0) as data:
        data.seek(1000)
        saved = data.read(1)
        try:
            data.seek(1000)
            data.write(bytes([saved[0] ^ 1]))
            inspect(source, 66)
        finally:
            data.seek(1000)
            data.write(saved)
    print("PASS refused page checksum error", flush=True)
    alias = source / "shop/alias.ibd"
    for link in (alias.symlink_to, alias.hardlink_to):
        link(datafile)
        try:
            inspect(source, 66)
        finally:
            alias.unlink()
    print("PASS refused symlink and hardlink", flush=True)
    assert inspect(source) == control
    transfer("export", source, pins, key, 0)
    Path("arguments.json").write_text(json.dumps(pins))
    Path("key").write_bytes(key)
    print("PASS export", pins[2], control, archive.stat().st_size, packet_hash(), flush=True)
else:
    pins = json.loads(Path("arguments.json").read_bytes())
    key = Path("key").read_bytes()
    assert pins[0] == sys.argv[2] and pins[1] == host and pins[4] == tool_hash
    assert hashlib.sha256(key).hexdigest().upper() == pins[5]
    print("PASS received", packet_hash(), flush=True)
    destination = work / "recovered"
    assert not destination.exists()
    for i, label in enumerate(("source", "target", "batch", "inventory", "tools", "fingerprint")):
        changed = pins.copy()
        changed[i] = str(uuid.uuid4()) if i == 2 else "A" * 64
        transfer("restore", destination, changed, key, 66, archive)
        assert not destination.exists()
        print("PASS refused", label, flush=True)
    transfer("restore", destination, pins, secrets.token_bytes(32), 66, archive)
    assert not destination.exists()
    print("PASS refused wrong key", flush=True)
    broken = work / "broken"
    # Change a single base64 character inside the ciphertext of a complete, well-formed frame.
    shutil.copyfile(archive, broken)
    with broken.open("r+b") as stream:
        length = int.from_bytes(stream.read(4), "little")
        frame = stream.read(length)
        marker = b'"Ciphertext":"'
        pos = frame.index(marker) + len(marker)
        stream.seek(4 + pos)
        stream.write(b"A" if frame[pos] != ord("A") else b"B")
        stream.seek(4)
        assert json.loads(stream.read(length))["Ciphertext"] != json.loads(frame)["Ciphertext"]
    assert broken.stat().st_size == archive.stat().st_size
    transfer("restore", destination, pins, key, 66, broken)
    assert not destination.exists()
    print("PASS refused same-length ciphertext change", flush=True)
    with archive.open("rb") as stream:
        first = int.from_bytes(stream.read(4), "little")
        broken.write_bytes(first.to_bytes(4, "little") + stream.read(first))
    transfer("restore", destination, pins, key, 66, broken)
    assert not destination.exists()
    print("PASS refused partial packet", flush=True)
    transfer("restore", destination, pins, key, 0, archive)
    transfer("restore", destination, pins, key, 66, archive)
    data = destination / "data"
    isolated = destination / "source-settings"
    for name in ("server-key.pem", "ca-key.pem", "auto.cnf", "private_key.pem"):
        assert not (data / name).exists() and (isolated / name).is_file()
    assert all((p.stat().st_mode & 0o777) == (0o700 if p.is_dir() else 0o600) for p in destination.rglob("*"))
    print("PASS private restore, identity and keys isolated, no overwrite", flush=True)
    for i in range(2):
        proc = start(data)
        try:
            if i == 0:
                change_password()
                sql("ALTER USER 'cold_user'@'localhost' ACCOUNT LOCK")
                identity = witness()
                assert identity != Path("original.id").read_text()
            assert sql("SELECT account_locked FROM mysql.user WHERE user='cold_user'") == "Y"
            assert witness() == identity
            print("PASS two databases, roles, CHECK TABLE, locked old login, start", i+1, identity, flush=True)
        finally:
            stop(proc)
