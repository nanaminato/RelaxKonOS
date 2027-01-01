"""Operator-side register, outside the restored installation. No network writer."""
import argparse
from contextlib import closing
import os
from pathlib import Path
import re
import sqlite3
import stat
import sys
import uuid

REFERENCE = re.compile(rb'RK-INBOUND-1-[A-F0-9]{64}\n')
SCHEMA = """
CREATE TABLE history (
    revision INTEGER PRIMARY KEY CHECK (revision > 0),
    instance TEXT NOT NULL,
    reference BLOB NOT NULL UNIQUE
) STRICT;
"""


def validate(path, instance):
    identity = uuid.UUID(instance)
    if not identity.int or str(identity) != instance:
        raise ValueError()
    # Dedicated local directory controlled by this operator. A restored
    # application account must have no access, including to SQLite journals.
    if not path.is_absolute() or path.parent.resolve(strict=True) != path.parent:
        raise ValueError()
    parent = path.parent.stat()
    if parent.st_uid != os.geteuid() or stat.S_IMODE(parent.st_mode) != 0o700:
        raise PermissionError()


def read_head(db, instance):
    result = db.execute('PRAGMA quick_check(1)').fetchall()
    if result != [('ok',)]:
        raise ValueError()
    row = db.execute('SELECT revision, instance, reference FROM history ORDER BY revision DESC LIMIT 1').fetchone()
    if row is None or row[1] != instance or not REFERENCE.fullmatch(row[2]):
        raise ValueError()
    count, foreign = db.execute(
        'SELECT count(*), count(*) FILTER (WHERE instance != ?) FROM history', (instance,)).fetchone()
    if count != row[0] or foreign:
        raise ValueError()
    return row[0], row[2]


def register(action, path, instance, data):
    validate(path, instance)
    if action not in ('enroll', 'advance', 'latest', 'at-head'):
        raise ValueError()
    if action == 'latest':
        if data:
            raise ValueError()
    elif action == 'at-head':
        if not re.fullmatch(rb'[0-9]{19}\n', data) or int(data) == 0:
            raise ValueError()
    elif (len(data) != (156 if action == 'advance' else 78) or not REFERENCE.fullmatch(data[-78:])
          or (action == 'advance' and not REFERENCE.fullmatch(data[:78]))):
        raise ValueError()
    if action == 'enroll':
        # An interrupted first enrollment leaves a blocked file for manual
        # review. Neither reads nor updates can initialize an empty register.
        os.close(os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600))
    info = path.lstat()
    if (not stat.S_ISREG(info.st_mode) or info.st_uid != os.geteuid() or info.st_nlink != 1
            or stat.S_IMODE(info.st_mode) != 0o600):
        raise PermissionError()
    mode = 'ro' if action in ('latest', 'at-head') else 'rw'
    with closing(sqlite3.connect(path.as_uri() + '?mode=' + mode, uri=True, isolation_level=None)) as db:
        db.execute('PRAGMA trusted_schema=OFF')
        if action in ('latest', 'at-head'):
            db.execute('BEGIN')
            revision, reference = read_head(db, instance)
            if action == 'at-head' and revision != int(data):
                raise ValueError()
            return reference
        db.execute('PRAGMA synchronous=EXTRA')
        db.execute('BEGIN IMMEDIATE')
        if action == 'enroll':
            db.execute(SCHEMA)
            revision = 0
        else:
            revision, current = read_head(db, instance)
            if data[:78] != current:
                raise ValueError()
        # The previous reference is the compare-and-swap condition. Keeping
        # every accepted reference UNIQUE also prevents A -> B -> A replay.
        db.execute('INSERT INTO history VALUES (?,?,?)', (revision + 1, instance, data[-78:]))
        db.execute('COMMIT')
    return b''


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=['enroll', 'advance', 'latest', 'at-head'])
    parser.add_argument('path', type=Path)
    parser.add_argument('instance')
    args = parser.parse_args()
    try:
        if sys.platform != 'linux' or (args.action == 'latest' and sys.stdout.isatty()):
            return 64
        data = b'' if args.action == 'latest' else sys.stdin.buffer.read(157)
        result = register(args.action, args.path, args.instance, data)
        sys.stdout.buffer.write(result)
        sys.stdout.buffer.flush()
        return 0
    except (OSError, ValueError, TypeError, sqlite3.Error):
        return 66


if __name__ == '__main__':
    sys.exit(main())
