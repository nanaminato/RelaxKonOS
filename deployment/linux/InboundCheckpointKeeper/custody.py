"""Independent Linux custody of inbound checkpoint digests. Never open the registry or the export."""
import argparse
import fcntl
import os
import re
import stat
import sys
import uuid


def read_record(directory, instance, revision):
    name = f'{revision:019d}.receipt'
    fd = os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=directory)
    with os.fdopen(fd, 'rb') as stream:
        info = os.fstat(fd)
        if (not stat.S_ISREG(info.st_mode) or info.st_uid != os.geteuid() or
                info.st_nlink != 1 or stat.S_IMODE(info.st_mode) != 0o400):
            raise PermissionError()
        data = stream.read(123)
    if (len(data) != 122 or not data.startswith(f'{instance} {revision:019d} '.encode()) or
            not re.fullmatch(rb'[0-9a-f]{64}\n', data[57:])):
        raise ValueError()
    return data


def custody(directory, instance, revision, action):
    info = os.fstat(directory)
    if info.st_uid != os.geteuid() or stat.S_IMODE(info.st_mode) != 0o700:
        raise PermissionError()
    writing = action != 'deliver'
    incoming = sys.stdin.buffer.read(131) if writing else b''
    if writing and not re.fullmatch(rb'[0-9a-f]{64}\n' * (2 if action == 'advance' else 1), incoming):
        raise ValueError()
    # All operators must agree on the next ordinal. An interrupted write,
    # a missing record or an unexpected file stops both reads and advances.
    fcntl.flock(directory, fcntl.LOCK_EX if writing else fcntl.LOCK_SH)
    count = len(os.listdir(directory))
    if count != revision - int(writing) or (action == 'enroll') != (writing and revision == 1):
        raise ValueError()
    seen = set()
    for ordinal in range(1, count + 1):
        record = read_record(directory, instance, ordinal)
        if record[57:] in seen:
            raise ValueError()
        seen.add(record[57:])
    if not writing:
        sys.stdout.buffer.write(record)
        sys.stdout.buffer.flush()
        return
    if incoming[-65:] in seen or (action == 'advance' and incoming[:65] != record[57:]):
        raise ValueError()
    name = f'{revision:019d}.receipt'
    data = f'{instance} {revision:019d} '.encode() + incoming[-65:]
    fd = os.open(name, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o400, dir_fd=directory)
    with os.fdopen(fd, 'wb') as stream:
        stream.write(data)
        stream.flush()
        os.fsync(fd)
    os.fsync(directory)
    if read_record(directory, instance, revision) != data:
        raise ValueError()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=['enroll', 'advance', 'deliver'])
    parser.add_argument('directory')
    parser.add_argument('instance')
    parser.add_argument('revision', type=int)
    args = parser.parse_args()
    try:
        if (sys.platform != 'linux' or os.geteuid() == 0 or os.getuid() != os.geteuid() or
                not 1 <= args.revision <= 9223372036854775807 or
                args.action == 'deliver' and sys.stdout.isatty()):
            return 64
        identity = uuid.UUID(args.instance)
        if not identity.int or str(identity) != args.instance or not os.path.isabs(args.directory):
            return 64
        # Walk each component by descriptor. The path must be controlled by
        # root or the separate custody account, never the registry writer.
        flags = os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW
        fd = os.open('/', flags)
        try:
            for part in args.directory.split('/')[1:]:
                if part in ('', '.', '..'):
                    return 64
                child = os.open(part, flags, dir_fd=fd)
                os.close(fd)
                fd = child
                info = os.fstat(fd)
                if info.st_uid not in (0, os.geteuid()) or info.st_mode & 0o022:
                    return 66
            custody(fd, args.instance, args.revision, args.action)
        finally:
            os.close(fd)
        return 0
    except (OSError, ValueError):
        return 66


if __name__ == '__main__':
    sys.exit(main())
