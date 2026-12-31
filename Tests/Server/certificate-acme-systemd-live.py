"""Run only within the loopback-only certificate expiry fixture."""
from contextlib import ExitStack
from datetime import datetime, timedelta, timezone
import hashlib
import ssl

assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {item[1] for item in socket.if_nameindex()} == {'lo'}
race = Path('/opt/ari-race').is_file()
domain = 'expiry.mb05.test'
work = Path('/opt/expiry-ca')
work.mkdir(mode=0o700)
challenge = data/'http01'
challenge.mkdir(mode=0o700)
os.chown(challenge, 1101, 1101)
stop()
subprocess.run(['openssl', 'req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-days', '1',
                '-subj', '/CN=localhost', '-addext', 'subjectAltName=DNS:localhost,IP:127.0.0.2',
                '-addext', 'basicConstraints=critical,CA:TRUE',
                '-keyout', 'https.key', '-out', 'https.pem'], cwd=work, check=True, stderr=log)
tls = work/'https.pem'
(work/'response-fault').touch()
(work/'pebble.json').write_text(json.dumps(dict(pebble=dict(
    listenAddress='127.0.0.2:14000', managementListenAddress='127.0.0.1:15000',
    certificate=str(tls), privateKey=str(work/'https.key'), httpPort=5002, tlsPort=5001,
    retryAfter=dict(authz=1, order=1), profiles=dict(default=dict(
        description='Test renewal timing', validityPeriod=604800 if race else 86520))))))
(work/'nginx.conf').write_text(f"""
daemon off;
user rkserver;
pid {work}/nginx.pid;
error_log {work}/nginx-error.log;
events {{}}
http {{
    access_log {work}/nginx-access.log;
    client_body_temp_path {work}/client;
    proxy_temp_path {work}/proxy;
    fastcgi_temp_path {work}/fastcgi;
    scgi_temp_path {work}/scgi;
    uwsgi_temp_path {work}/uwsgi;
    server {{
        listen 127.0.0.1:5002;
        location /.well-known/acme-challenge/ {{ alias {challenge}/; }}
        location / {{ return 404; }}
    }}
}}
""")
env.update(Certificate__DirectoryUrl='https://localhost:14000/dir',
           Certificate__DirectoryRootDer=base64.b64encode(ssl.PEM_cert_to_DER_cert(tls.read_text())).decode(),
           Certificate__ChallengeRoot=str(challenge), Certificate__RenewalFallbackDays='1')


def launch(args, **settings):
    child = subprocess.Popen(args, cwd=work, env=dict(os.environ, **settings), stdout=log, stderr=log)
    stack.callback(child.wait, timeout=10)
    stack.callback(child.terminate)
    return child


def ready(child, path, port, address='127.0.0.1'):
    for _ in range(100):
        assert child.poll() is None
        result = subprocess.run(['curl', '--noproxy', '*', '--cacert', tls, '--resolve', f'localhost:{port}:{address}',
                                 '-fsS', f'https://localhost:{port}/{path}'], capture_output=True, timeout=3)
        if result.returncode == 0:
            return result.stdout
        time.sleep(.1)
    raise AssertionError('ACME fixture startup')


def current_leaf():
    detail = api('certificates/' + identifier)
    pem = data/'certificates'/identifier/'nginx-fullchain.pem'
    subprocess.run(['openssl', 'verify', '-CAfile', work/'issuer.pem', '-untrusted', pem,
                    '-verify_hostname', domain, pem], check=True, stdout=log, stderr=log)
    der = subprocess.check_output(['openssl', 'x509', '-in', pem, '-outform', 'DER'])
    digest = hashlib.sha256(der).hexdigest()
    assert hashlib.sha256(der).digest().hex(':').upper() == detail['fingerprintSha256']
    expiry = datetime.fromisoformat(detail['notAfter'].replace('Z', '+00:00'))
    inventory, = [row for row in api('certificates') if row['id'] == identifier]
    for row in (detail, inventory):
        assert datetime.fromisoformat(row['renewalWindowStart'].replace('Z', '+00:00')) == expiry - timedelta(days=1)
        assert datetime.fromisoformat(row['renewalWindowEnd'].replace('Z', '+00:00')) == expiry
    return digest, expiry


def verify_late_advice():
    # The background worker schedules the first lookup one minute after Core starts.
    held = work/'ari-response-held'
    until = time.monotonic() + 85
    while not held.exists():
        assert time.monotonic() < until, 'No ARI response held'
        time.sleep(.05)
    schedule = data/'certificate-renewal-runs.json'
    try:
        response = json.loads(held.read_bytes())
        advised = datetime.fromisoformat(response['window']['start'].replace('Z', '+00:00'))
        assert advised > datetime.now(timezone.utc) and advised != expiry_at - timedelta(days=1)
        scan, = json.loads(schedule.read_bytes())
        assert scan['Scheduled'] and not scan['CompletedAt'] and not scan['Operations']
        target = 'certificates/' + identifier + '/renew'
        assert api('privileged/elevation', dict(capability='CertificateRenew',
                   target=target, password=password))['elevated']
        operation = api(target, {}, 202, key=uuid.uuid4().hex)
        assert finish(operation) == identifier
        replaced = current_leaf()
        assert replaced[0] != before and replaced[1] > expiry_at
        assert json.loads(schedule.read_bytes()) == [scan]
        assert advised != replaced[1] - timedelta(days=1)
    finally:
        (work/'release-ari-response').touch()
    until = time.monotonic() + 15
    while True:
        done, = json.loads(schedule.read_bytes())
        if done['CompletedAt']:
            break
        assert time.monotonic() < until, 'ARI scan did not finish'
        time.sleep(.1)
    assert done['Id'] == scan['Id'] and done['Operations'] == [] and not done['RejectedCertificates']
    assert (work/'ari-response-sent').read_text() == response['path']
    assert current_leaf() == replaced and not any(challenge.iterdir())
    check(f'held ARI during manual renewal {operation["operationId"]}, scan {scan["Id"]} completed without automatic orders')
    restart(1)
    assert current_leaf() == replaced and json.loads(schedule.read_bytes()) == [done]
    assert not api('event-alerts/events?type=certificate.renewal_failed')['items']
    check('late CA response did not replace the new leaf window in detail or inventory, including after restart')


def verify_offline_expiry():
    global processes
    stop()
    schedule = data/'certificate-renewal-runs.json'
    assert not schedule.exists()
    boundary = expiry_at - timedelta(days=1)
    remaining = (boundary - datetime.now(timezone.utc)).total_seconds()
    assert 0 < remaining < 150, remaining
    check(f'Pebble issued first leaf, verified issuer and name, Core down {remaining:.1f}s before warning threshold')
    time.sleep(remaining + 1)
    with socket.socket() as client:
        assert client.connect_ex(('127.0.0.1', 15514)) != 0
    offline = {k: v for k, v in env.items() if not k.startswith(('Jwt__', 'Observability__', 'PrivilegedHelper__'))}
    worker = subprocess.run([server/'RelaxKonOS.Server', 'certificate-renewal-once'], cwd=server, env=offline,
                            user=1101, group=1101, extra_groups=[], capture_output=True, timeout=60)
    assert worker.returncode == 0 and b'certificate.renewal_scan_completed' in worker.stdout, worker.returncode
    receipt = schedule.read_bytes()
    scan, = json.loads(receipt)
    operation, = scan['Operations']
    sample = scan['OfflineExpiry']
    assert scan['ExecutorId'] == 'certificate.offline' and scan['CompletedAt']
    assert sample['Warning'] == [identifier] and not sample['Expired']
    observed = datetime.fromisoformat(sample['At'].replace('Z', '+00:00'))
    assert boundary <= observed < expiry_at
    processes = start()
    result = api('certificates/operations/' + operation)
    assert result['state'] == 'succeeded' and result['certificateId'] == identifier, result.get('problemCode')
    after, new_expiry = current_leaf()
    assert before != after and new_expiry > expiry_at and new_expiry > datetime.now(timezone.utc) + timedelta(days=1)
    requests = (work/'nginx-access.log').read_text().splitlines()
    tokens = {line.split('GET ')[1].split(' HTTP/')[0] for line in requests
              if 'GET /.well-known/acme-challenge/' in line and '" 200 ' in line}
    assert len(tokens) == 2 and not any(challenge.iterdir())
    check('offline renewal replaced the leaf, two distinct HTTP-01 validations through Nginx, both chains verified')
    incident = verify(1, 'resolved')
    history = api('event-alerts/events?type=' + kind)['items']
    assert history[1]['correlationId'] == scan['Id']
    assert datetime.fromisoformat(history[1]['occurredAt'].replace('Z', '+00:00')) == observed
    assert not api('event-alerts/events?type=certificate.renewal_failed')['items']
    restart(1)
    verify(1, 'resolved', incident)
    assert api('event-alerts/events?type=' + kind)['items'] == history
    assert schedule.read_bytes() == receipt and current_leaf() == (after, new_expiry)
    check('list and detail returned the one-day renewal window before and after rotation and after restart')
    check(f'one-day threshold unchanged, matched scan {scan["Id"]} and renewal {operation}, one warning and recovery after restart')


with ExitStack() as stack:
    challenge_server = launch(['nginx', '-p', str(work) + '/', '-c', work/'nginx.conf'])
    dns = launch(['/opt/pebble-challtestsrv', '-dnsserver', '127.0.0.1:8053', '-defaultIPv4', '127.0.0.1',
                  '-defaultIPv6', '', '-http01', '', '-https01', '', '-tlsalpn01', '', '-doh', '',
                  '-management', '127.0.0.1:8055'])
    ca = launch(['/opt/pebble', '-config', work/'pebble.json', '-dnsserver', '127.0.0.1:8053', '-strict=false'],
                PEBBLE_VA_NOSLEEP='1', PEBBLE_WFE_NONCEREJECT='0', PEBBLE_AUTHZREUSE='0')
    ready(ca, 'dir', 14000, '127.0.0.2')
    (work/'issuer.pem').write_bytes(ready(ca, 'roots/0', 15000))
    if race:
        (work/'response-fault').write_text('hold-ari')
    relay = launch(['python3', '-I', '/opt/acme-response-loss-relay.py', work, 'full-server' if race else 'schedule'])
    assert ('renewalInfo' in json.loads(ready(relay, 'dir', 14000))) == race
    assert dns.poll() is None and challenge_server.poll() is None
    processes = start()
    assert api('privileged/elevation', dict(capability='CertificateIssue',
               target='certificates/issue', password=password))['elevated']
    identifier = finish(api('certificates', dict(domains=[domain], challengeType='webRootHttp01',
                            contactEmail='fixture@example.test', acceptedTerms=True,
                            publicReachabilityConfirmed=True), 202, key=uuid.uuid4().hex))
    before, expiry_at = current_leaf()
    assert not api('event-alerts/events?type=' + kind)['items']
    if race:
        verify_late_advice()
    else:
        verify_offline_expiry()
