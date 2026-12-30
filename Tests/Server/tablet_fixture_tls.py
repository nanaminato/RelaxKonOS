"""One private HTTPS identity for an isolated Linux Core running as uid 1101."""
import hashlib
import os
from pathlib import Path
import secrets
import ssl
import subprocess


def configure(env):
    if Path('/run/systemd/container').read_text().strip() != 'systemd-nspawn' or not Path('/opt/nginx-clients').is_dir():
        raise RuntimeError('Expected the private tablet fixture')
    # Keep the private identity outside any catalog reset by the exercise.
    tls_dir = Path('/opt/tablet-tls')
    tls_dir.mkdir(mode=0o700)
    leaf = tls_dir / 'leaf.crt'
    private_key = tls_dir / 'leaf.key'
    subprocess.run(['openssl', 'req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-days', '1',
                    '-subj', '/CN=localhost', '-addext', 'subjectAltName=IP:127.0.0.1,DNS:localhost',
                    '-out', leaf, '-keyout', private_key], capture_output=True, check=True, timeout=20)
    bundle = tls_dir / 'bootstrap.pfx'
    passphrase = secrets.token_hex(32)
    subprocess.run(['openssl', 'pkcs12', '-export', '-in', leaf, '-inkey', private_key, '-out', bundle,
                    '-passout', 'stdin'], input=passphrase + '\n', text=True, capture_output=True,
                   check=True, timeout=20)
    private_key.unlink()
    public = leaf.read_text()
    leaf.unlink()
    bundle.chmod(0o600)
    os.chown(bundle, 1101, 1101)
    os.chown(tls_dir, 1101, 1101)
    tablet_pin = hashlib.sha256(ssl.PEM_cert_to_DER_cert(public)).hexdigest().upper()
    tablet_tls = ssl.create_default_context(cadata=public)
    env.update(ASPNETCORE_URLS='https://127.0.0.1:15514', Kestrel__Certificates__Default__Path=str(bundle),
               Kestrel__Certificates__Default__Password=passphrase)
    return tablet_tls, tablet_pin
