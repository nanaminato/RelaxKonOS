"""Real SQLite competitors for the isolated Linux purge fixtures."""
from contextlib import closing
from pathlib import Path
import os
import sqlite3
import subprocess
import sys


def seed(folder):
    folder.mkdir(mode=0o700, exist_ok=True)
    for name, mode in (("relaxkonos.db", "delete"), ("event-alerts.db", "wal"),
                       ("security-audit.db", "delete")):
        file = folder / name
        file.write_bytes(b"")
        with closing(sqlite3.connect(file)) as db:
            assert db.execute("PRAGMA journal_mode=" + mode).fetchone() == (mode,)
            db.execute("CREATE TABLE witness(n INTEGER)")


def attempt(folder):
    for name in ("relaxkonos.db", "event-alerts.db", "security-audit.db"):
        with closing(sqlite3.connect((folder / name).as_uri() + "?mode=rw", uri=True, timeout=0)) as db:
            try:
                with db:
                    db.execute("CREATE TABLE unexpected_late_write(n INTEGER)")
            except sqlite3.OperationalError as error:
                if error.sqlite_errorcode != sqlite3.SQLITE_BUSY:
                    raise
            else:
                raise AssertionError("Late commit succeeded on " + name)


def active(folder, marker, stage):
    # Hold the transaction as the actual database owner. Pass the stage
    # program on stdin untouched so the released engine runs unmodified.
    path = folder / "event-alerts.db"
    owner = path.stat()
    options = {} if os.getuid() else dict(user=owner.st_uid, group=owner.st_gid, extra_groups=[])
    command = [sys.executable, "-I", __file__, "writer", str(path)]
    with subprocess.Popen(command, cwd="/", stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          text=True, **options) as writer:
        assert writer.stdout.readline() == "ready\n"
        # LinuxUser verifies the inherited launcher.lock before reading any database.
        inherited = (9,) if stage[2] == "purge" else ()
        result = subprocess.run([sys.executable, *stage], pass_fds=inherited, timeout=30)
        assert result.returncode != 0 and path.is_file()
        assert writer.communicate("commit\n", timeout=10)[0] == "committed\n" and not writer.returncode
    marker.touch(exist_ok=False)
    sys.exit(result.returncode)


if __name__ == "__main__":
    if sys.argv[1] == "reader":
        with closing(sqlite3.connect(Path(sys.argv[2]).as_uri() + "?mode=ro", uri=True)) as db:
            db.execute("BEGIN")
            assert db.execute("SELECT * FROM accepted_writer").fetchall() == [(17,)]
            print("ready", flush=True)
            assert input() == "release"
            assert db.execute("SELECT * FROM accepted_writer").fetchall() == [(17,)]
    elif sys.argv[1] == "writer":
        with closing(sqlite3.connect(Path(sys.argv[2]).as_uri() + "?mode=rw", uri=True)) as db:
            db.execute("BEGIN IMMEDIATE")
            db.execute("CREATE TABLE accepted_writer(n INTEGER)")
            db.execute("INSERT INTO accepted_writer VALUES(17)")
            print("ready", flush=True)
            assert input() == "commit"
            db.commit()
            print("committed")
    elif sys.argv[1] == "active":
        active(Path(sys.argv[2]), Path(sys.argv[3]), sys.argv[4:])
    else:
        attempt(Path(sys.argv[1]))
        Path(sys.argv[2]).touch(exist_ok=False)
