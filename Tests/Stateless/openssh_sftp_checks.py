"""Exercise the installed OpenSSH SFTP subsystem over local pipes, without starting sshd."""
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
from pathlib import Path
import os
import subprocess
import tempfile
import threading
import unittest

import paramiko


class Pipe:
    def __init__(self, process):
        self.process = process

    def get_name(self):
        return 'local-subsystem'

    def send(self, data):
        if self.process.stdin.closed:
            raise EOFError('SFTP subsystem input closed')
        count = self.process.stdin.write(data)
        self.process.stdin.flush()
        return count

    def recv(self, size):
        return self.process.stdout.read(size)

    def close(self):
        self.process.stdin.close()


class Client(paramiko.SFTPClient):
    def _read_packet(self):
        kind, data = super()._read_packet()
        if kind == paramiko.sftp.CMD_VERSION:
            packet = paramiko.Message(data)
            self.version = packet.get_int()
            self.extensions = {}
            while packet.get_remainder():
                name = packet.get_text()
                self.extensions[name] = packet.get_text()
        return kind, data


@contextmanager
def subsystem(root, *, negotiate=False):
    paths = ([Path(os.environ['ProgramFiles']) / 'OpenSSH/sftp-server.exe',
              Path(os.environ['SystemRoot']) / 'System32/OpenSSH/sftp-server.exe']
             if os.name == 'nt' else [Path('/usr/lib/openssh/sftp-server'), Path('/usr/libexec/openssh/sftp-server')])
    binary = next((path for path in paths if path.is_file()), None)
    if not binary:
        raise FileNotFoundError('OpenSSH sftp-server is required')
    # A request allowlist changes the extension advertisement. The negotiation-only
    # instance receives no file requests, just INIT and REALPATH for the private root.
    policy = [] if negotiate else ['-p', 'realpath,open,close,read,write']
    with subprocess.Popen([str(binary), '-d', str(root), *policy],
                          cwd=root, stdin=subprocess.PIPE, stdout=subprocess.PIPE) as process:
        watchdog = threading.Timer(45, process.kill)
        watchdog.start()
        try:
            with Client(Pipe(process)) as client:
                current = client.normalize('.')
                if os.name == 'nt':
                    current = current.removeprefix('/')
                if not root.samefile(current):
                    raise RuntimeError('SFTP working directory differs from the isolated root')
                yield client
            if process.wait(timeout=5):
                raise RuntimeError('SFTP subsystem did not exit cleanly')
        finally:
            watchdog.cancel()
            if process.poll() is None:
                process.kill()


class ProviderChecks(unittest.TestCase):
    def setUp(self):
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.first = self.enterContext(subsystem(self.root))
        self.second = self.enterContext(subsystem(self.root))

    def test_negotiation(self):
        with subsystem(self.root, negotiate=True) as client:
            self.assertEqual(client.version, 3)
            print('SFTP version', client.version, 'advertised extensions', sorted(client.extensions))

    def test_exclusive_race(self):
        with ThreadPoolExecutor(max_workers=2) as pool:
            for size in (0, 1, 262143, 262144, 262145, 1048576):
                with self.subTest(size=size):
                    target = f'new-{size}.txt'
                    barrier = threading.Barrier(2, timeout=5)

                    def create(client, byte):
                        barrier.wait()
                        try:
                            handle = client.open(target, 'wx')
                        except OSError:
                            return None
                        with handle:
                            handle.write(byte * size)
                        return byte

                    attempts = [pool.submit(create, self.first, b'a'), pool.submit(create, self.second, b'b')]
                    winners = [result for task in attempts if (result := task.result()) is not None]
                    self.assertEqual(len(winners), 1)
                    self.assertEqual((self.root / target).read_bytes(), winners[0] * size)

    def test_disconnect_after_partial_upload(self):
        target = self.root / 'partial.txt'
        prefix = b'x' * 65536
        with subsystem(self.root) as writer:
            handle = writer.open(target.name, 'wx', bufsize=0)
            handle.write(prefix)
            # End the pipe before SSH_FXP_CLOSE. Only the acknowledged prefix was sent.
            writer.close()
            handle.close()
        self.assertEqual(target.read_bytes(), prefix)
        with subsystem(self.root) as reconnected:
            with self.assertRaises(OSError):
                with reconnected.open(target.name, 'wx'):
                    self.fail('Reconnecting silently replaced a partial upload')
            with reconnected.open(target.name, 'r') as remote:
                self.assertEqual(remote.read(), prefix)
        self.assertEqual(target.read_bytes(), prefix)

    def test_existing_target(self):
        target = self.root / 'existing.txt'
        target.write_bytes(b'initial')
        with self.first.open(target.name, 'r') as source:
            self.assertEqual(source.read(), b'initial')
        target.write_bytes(b'changed')
        with self.assertRaises(OSError):
            with self.second.open(target.name, 'wx'):
                self.fail('Exclusive open accepted a competing native file')
        self.assertEqual(target.read_bytes(), b'changed')


if __name__ == '__main__':
    unittest.main()
