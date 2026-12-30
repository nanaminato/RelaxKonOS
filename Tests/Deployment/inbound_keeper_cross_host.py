"""Join private Windows and Linux acceptance streams on the operator machine.

Pass the Windows command, a literal --, and the Linux command as argv.
Both commands must use a verified transport without terminal allocation or
session recording. Start the Linux test only at the synthetic handoff.
"""
from contextlib import contextmanager
import ipaddress
import json
import re
import subprocess
import sys
import threading
import urllib.parse
import uuid


@contextmanager
def child(command, seconds):
    # Do not relay diagnostics that could echo synthetic reference data.
    with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          stderr=subprocess.DEVNULL) as process:
        timer = threading.Timer(seconds, process.terminate)
        timer.start()
        try:
            yield process
            if process.wait(timeout=10):
                raise RuntimeError('remote test command failed')
        finally:
            timer.cancel()
            if process.poll() is None:
                process.terminate()


def send(process, data):
    process.stdin.write(data + b'\n')
    process.stdin.flush()


def receive(process):
    line = process.stdout.readline(16384)
    if not line.endswith(b'\n'):
        raise RuntimeError('unexpected end of test stream')
    return line.rstrip(b'\r\n')


def event(windows, expected):
    while True:
        line = receive(windows)
        if line.startswith(b'KEEPER '):
            if line.split(b' ', 2)[1] != expected:
                raise RuntimeError('unexpected Windows checkpoint stage')
            return line
        if line.startswith(b'PASS ') and b'RK-INBOUND-' not in line:
            print(line.decode(), flush=True)


def run(windows_command, linux_command):
    with child(windows_command, 1200) as windows:
        start = event(windows, b'INIT')
        match = re.fullmatch(rb'KEEPER INIT ([a-f0-9-]{36}) (RK-INBOUND-1-[0-9A-F]{64}) (RK-INBOUND-1-[0-9A-F]{64})', start)
        if not match or match[2] == match[3]:
            raise RuntimeError('expected two different synthetic references')
        instance = str(uuid.UUID(match[1].decode()))
        with child(linux_command, 180) as keeper:
            send(keeper, start.removeprefix(b'KEEPER INIT '))
            settings = json.loads(receive(keeper))
            url = urllib.parse.urlsplit(settings['Url'])
            if (set(settings) != {'Url', 'Pin', 'Authority'} or not url.port or
                    not ipaddress.IPv4Address(url.hostname).is_private or
                    settings['Url'] != f'https://{url.hostname}:{url.port}/v1/inbound/{instance}/latest'):
                raise RuntimeError('unexpected source')
            send(windows, json.dumps(settings).encode())
            event(windows, b'RESTORE')
            send(keeper, b'RESTORE')
            if receive(keeper) != b'RESTORED':
                raise RuntimeError('rollback checks incomplete')
            send(windows, b'RESTORED')
            event(windows, b'FINISH')
            send(keeper, b'FINISH')
            result = receive(keeper)
            if result != b'PASS Ubuntu keeper refused two rolled-back reads then served two matching Windows service requests':
                raise RuntimeError('remote reads not verified')
        print(result.decode(), flush=True)
        send(windows, b'VERIFIED')
        clean = False
        for line in windows.stdout:
            if line.startswith(b'PASS ') and b'RK-INBOUND-' not in line:
                print(line.decode().strip(), flush=True)
                if line.strip() == b'PASS removed temporary Windows account and profile':
                    clean = True
        if not clean:
            raise RuntimeError('missing final Windows account cleanup')


if __name__ == '__main__':
    split = sys.argv.index('--')
    if split < 2 or split == len(sys.argv) - 1:
        raise SystemExit('expected Windows command -- Linux command')
    run(sys.argv[1:split], sys.argv[split + 1:])
