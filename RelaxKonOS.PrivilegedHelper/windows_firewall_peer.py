"""Independent TCP peer for --windows-firewall-guard. Connect over private duplex stdio."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import ipaddress
import json
import re
import socket
import sys
import uuid


def probe(source, server, port):
    try:
        with socket.create_connection((server, port), timeout=1.1, source_address=(source, 0)):
            return 'open'
    except TimeoutError:
        return 'timeout'
    except OSError:
        return 'error'


def respond(profile, line):
    nonce, expected = json.loads(line)
    fingerprint = hashlib.sha256(json.dumps(profile, separators=(',', ':')).encode()).hexdigest().upper()
    if not re.fullmatch(r'[0-9A-F]{64}', nonce) or fingerprint != expected:
        raise ValueError('Unexpected firewall challenge')
    with ThreadPoolExecutor(4) as pool:
        results = list(pool.map(lambda key: probe(profile['source'], profile['server'], profile[key]),
                                ('allowed', 'denied', 'management', 'target')))
    return json.dumps([nonce, *results], separators=(',', ':'))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('windowsId', type=lambda s: str(uuid.UUID(s)))
    for name in ('source', 'server'):
        parser.add_argument(name, type=lambda s: str(ipaddress.IPv4Address(s)))
    for name in ('allowed', 'denied', 'management', 'target'):
        parser.add_argument(name, type=int)
    for name in ('before', 'after'):
        parser.add_argument(name, choices=('allow', 'deny', 'absent'))
    profile = vars(parser.parse_args())
    for line in sys.stdin:
        print(respond(profile, line), flush=True)
