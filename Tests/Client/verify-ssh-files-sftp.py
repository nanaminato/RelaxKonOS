"""Run the official SSH Files or Code Editor check against a loopback SFTP server.

Requires Paramiko and a Release build of the preview test runner. Pass the test
runner executable or DLL and the built .roapp with its companion .sha256 file.
"""

import argparse
import base64
import hashlib
import io
import os
import posixpath
import secrets
import socket
import stat
import subprocess
from collections import Counter
from concurrent.futures import ThreadPoolExecutor
from threading import Event

import paramiko


SIZES = (0, 1, 262143, 262144, 262145, 524288, 1048576)


def sample(size, changed):
    prefix = ("新" if changed else "旧").encode() if size >= 3 else (b"B" if changed else b"A")[:size]
    line = b"x" * 126 + b"\r\n"
    lines, tail = divmod(size - len(prefix), len(line))
    return prefix + lines * line + b"x" * tail


class UploadHandle(paramiko.SFTPHandle):
    def __init__(self, flags, files, name, connection=None):
        self.connection = connection
        super().__init__(flags)
        self.files = files
        self.name = name
        self.writefile = io.BytesIO()

    def write(self, offset, data):
        if self.connection is not None:
            self.writefile.write(data[:2] if self.name == "/cut.txt" else data)
            self.files[self.name] = self.writefile.getvalue()
            self.connection.shutdown(socket.SHUT_RDWR)
            return paramiko.SFTP_FAILURE
        if self.name in {"/partial.txt", "/lost.txt"}:
            self.writefile.write(data[:2] if self.name == "/partial.txt" else data)
            return paramiko.SFTP_FAILURE
        return super().write(offset, data)

    def close(self):
        self.files[self.name] = self.writefile.getvalue()
        if self.name in {"/altered.txt", "/copy-altered.txt"}:
            self.files[self.name] = b"x" * len(self.files[self.name])
        super().close()


class Directory(paramiko.SFTPServerInterface):
    def __init__(self, server, files, directories, opens, connection):
        self.connection = connection
        super().__init__(server)
        self.files = files
        self.directories = directories
        self.opens = opens

    def canonicalize(self, path):
        return "/" + super().canonicalize(path).lstrip("/")

    def stat(self, path):
        path = self.canonicalize(path)
        if path in self.files:
            return self.file_attributes(path)
        if path not in self.directories:
            return paramiko.SFTP_NO_SUCH_FILE
        directory = paramiko.SFTPAttributes()
        directory.filename = posixpath.basename(path)
        directory.st_mode = stat.S_IFDIR | 0o555
        return directory

    lstat = stat

    def list_folder(self, path):
        path = self.canonicalize(path)
        if path not in self.directories:
            return paramiko.SFTP_NO_SUCH_FILE
        return [self.stat(child) for child in sorted(self.files.keys() | self.directories)
                if child != path and posixpath.dirname(child) == path]

    def mkdir(self, path, attr):
        path = self.canonicalize(path)
        if path not in {"/tree", "/tree/nested", "/tree/empty"}:
            return paramiko.SFTP_PERMISSION_DENIED
        if path in self.directories or posixpath.dirname(path) not in self.directories:
            return paramiko.SFTP_FAILURE
        self.directories.add(path)
        return paramiko.SFTP_OK

    def open(self, path, flags, attr):
        path = self.canonicalize(path)
        self.opens[path, flags] += 1
        if path == "/gone.txt" and flags & os.O_WRONLY:
            self.files.pop(path, None)
            if flags & os.O_CREAT:
                self.files["/unsafe-request"] = b"recreate"
            return paramiko.SFTP_NO_SUCH_FILE
        if (path in {"/safe.txt", "/raced.txt"} or path.startswith("/copy-")) and flags & os.O_CREAT:
            if path == "/raced.txt":
                self.files.setdefault(path, b"native winner")
            if not flags & os.O_EXCL:
                self.files["/unsafe-request"] = b"overwrite"
            if path in self.files or not flags & os.O_EXCL:
                return paramiko.SFTP_FAILURE
            return UploadHandle(flags, self.files, path)
        if path in {"/cut.txt", "/committed.txt"} and flags == os.O_WRONLY | os.O_TRUNC:
            return UploadHandle(flags, self.files, path, self.connection)
        if ((path.startswith("/size-") or path in {"/partial.txt", "/lost.txt", "/altered.txt"})
                and path in self.files and flags == os.O_WRONLY | os.O_TRUNC):
            return UploadHandle(flags, self.files, path)
        if path == "/fixture.txt" and flags == os.O_WRONLY | os.O_TRUNC:
            return UploadHandle(flags, self.files, path)
        if (path in {"/upload.txt", "/tree/root.txt", "/tree/nested/child.txt", "/tree/fixture.txt"}
                and flags & os.O_CREAT and flags & os.O_EXCL
                and path not in self.files and posixpath.dirname(path) in self.directories):
            return UploadHandle(flags, self.files, path)
        if flags != os.O_RDONLY:
            return paramiko.SFTP_PERMISSION_DENIED
        if path not in self.files:
            return paramiko.SFTP_NO_SUCH_FILE
        handle = paramiko.SFTPHandle(flags)
        handle.readfile = io.BytesIO(self.files[path])
        return handle

    def file_attributes(self, path):
        file = paramiko.SFTPAttributes()
        file.filename = posixpath.basename(path)
        file.st_mode = stat.S_IFREG | 0o644
        file.st_size = len(self.files[path])
        file.st_mtime = 1
        return file

    def rename(self, oldpath, newpath):
        oldpath, newpath = map(self.canonicalize, (oldpath, newpath))
        if (oldpath, newpath) not in {("/upload.txt", "/renamed.txt"), ("/tree/fixture.txt", "/tree/empty/fixture.txt")}:
            return paramiko.SFTP_PERMISSION_DENIED
        if oldpath not in self.files:
            return paramiko.SFTP_NO_SUCH_FILE
        if newpath in self.files:
            return paramiko.SFTP_FAILURE
        self.files[newpath] = self.files.pop(oldpath)
        return paramiko.SFTP_OK

    def remove(self, path):
        path = self.canonicalize(path)
        if path != "/renamed.txt":
            return paramiko.SFTP_PERMISSION_DENIED
        if self.files.pop(path, None) is None:
            return paramiko.SFTP_NO_SUCH_FILE
        return paramiko.SFTP_OK


class Server(paramiko.ServerInterface):
    def __init__(self, password):
        self.password = password

    def get_allowed_auths(self, username):
        return "password"

    def check_auth_password(self, username, password):
        if username == "preview" and secrets.compare_digest(password, self.password):
            return paramiko.AUTH_SUCCESSFUL
        return paramiko.AUTH_FAILED

    def check_channel_request(self, kind, channel_id):
        return paramiko.OPEN_SUCCEEDED if kind == "session" else paramiko.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED


def run(runner, package):
    command = ["dotnet", runner] if runner.lower().endswith(".dll") else [os.path.abspath(runner)]
    files = {"/fixture.txt": b"RelaxKonOS SFTP fixture\n"}
    if os.path.basename(package) == "relaxkonos.codeeditor.roapp":
        files.update({f"/size-{n}.txt": sample(n, False) for n in SIZES})
        for name in ("gone", "cut", "committed", "partial", "lost", "altered"):
            files[f"/{name}.txt"] = b"base"
    directories = {"/"}
    opens = Counter()
    key = paramiko.RSAKey.generate(2048)
    password = secrets.token_urlsafe(24)
    fingerprint = base64.b64encode(hashlib.sha256(key.asbytes()).digest()).decode().rstrip("=")
    stopped = Event()
    with socket.socket() as listener, ThreadPoolExecutor() as executor:
        listener.bind(("127.0.0.1", 0))
        listener.listen()
        listener.settimeout(0.25)

        def serve_connection(connection):
            with connection, paramiko.Transport(connection) as transport:
                transport.add_server_key(key)
                transport.set_subsystem_handler("sftp", paramiko.SFTPServer, Directory, files, directories, opens, connection)
                transport.start_server(server=Server(password))
                while transport.is_active() and not stopped.wait(0.1):
                    pass

        def accept_connections():
            while not stopped.is_set():
                try:
                    connection, _ = listener.accept()
                except TimeoutError:
                    continue
                executor.submit(serve_connection, connection)

        accept = executor.submit(accept_connections)
        try:
            environment = dict(os.environ, RK_TEST_SFTP_PORT=str(listener.getsockname()[1]),
                               RK_TEST_SFTP_PASSWORD=password, RK_TEST_SFTP_FINGERPRINT="SHA256:" + fingerprint,
                               RK_TEST_SFTP_ROOT="/", RK_TEST_SFTP_EXCLUSIVE_COPY="1")
            result = subprocess.run([*command, "--official-roapp-only", package],
                                    env=environment, timeout=180).returncode
            if not result and os.path.basename(package) == "relaxkonos.codeeditor.roapp":
                overwrite = os.O_WRONLY | os.O_TRUNC
                if files["/fixture.txt"] != b"RelaxKonOS SFTP edit\n" or opens["/fixture.txt", overwrite] != 1:
                    raise RuntimeError("Code Editor did not persist the expected bytes on the SFTP server")
                if (files.get("/raced.txt") != b"native winner" or files.get("/safe.txt") != b"safe copy"
                        or "/unsafe-request" in files):
                    raise RuntimeError("Save As did not protect the competing target with exclusive creation")
                for name, expected in (("cut", b"dr"), ("committed", b"draft"), ("partial", b"dr"), ("lost", b"draft"), ("altered", b"xxxxx")):
                    path = f"/{name}.txt"
                    if files[path] != expected or opens[path, overwrite] != 1 or opens[path, os.O_RDONLY] != 3:
                        raise RuntimeError(f"Unexpected SFTP fault handling for {name}: {opens}")
                if files.get("/copy-altered.txt") != b"xxxxx" or opens["/copy-altered.txt", os.O_RDONLY] != 1:
                    raise RuntimeError("Altered copy was not checked")
                if "/gone.txt" in files or opens["/gone.txt", overwrite] != 1:
                    raise RuntimeError("Missing-target test did not reach the write boundary")
                for n in SIZES:
                    expected = sample(n, True)
                    if (opens[f"/size-{n}.txt", overwrite] != 1 or opens[f"/size-{n}.txt", os.O_RDONLY] != 4
                            or opens[f"/copy-{n}.txt", os.O_RDONLY] != 2):
                        raise RuntimeError(f"Unexpected SFTP request count for {n} bytes")
                    if files.get(f"/size-{n}.txt") != expected or files.get(f"/copy-{n}.txt") != expected:
                        raise RuntimeError(f"Incorrect SFTP overwrite or copy for {n} bytes")
                print("PASS: SFTP overwrite without create, concurrent edit, deletion and seven byte-preserving copies.")
            return result
        finally:
            stopped.set()
            accept.result()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("runner")
    parser.add_argument("package")
    args = parser.parse_args()
    raise SystemExit(run(args.runner, args.package))
