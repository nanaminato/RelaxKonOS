"""Verify certificate expiry using public APIs and a private Linux system installation."""
assert Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {item[1] for item in socket.if_nameindex()} == {'lo'}
kind = 'certificate.expiring_soon'
domain = 'short-lived.example.com'


def finish(operation):
    until = time.monotonic() + 20
    while True:
        result = api('certificates/operations/' + operation['operationId'])
        if result['state'].lower() == 'succeeded':
            return result['certificateId']
        assert result['state'].lower() in ('running', 'queued') and time.monotonic() < until, result.get('problemCode')
        time.sleep(.1)


def verify(count, state, original=None):
    until = time.monotonic() + 15
    while True:
        rows = [r for r in api('event-alerts/alerts')['items'] if r['type'] == kind]
        if rows and rows[0]['status'].lower() == state and rows[0]['occurrenceCount'] == count:
            break
        assert time.monotonic() < until, (count, state, len(rows))
        time.sleep(.2)
    alert, = rows
    assert alert['occurrenceCount'] == count and alert['severity'].lower() == 'warning'
    assert alert['remediationTarget']['resourceId'] == identifier
    assert original is None or alert['alertId'] == original
    events = api('event-alerts/events?type=' + kind)['items']
    assert [e['problemCode'] for e in reversed(events)] == [kind, 'certificate.expiry_cleared'] * (count - 1) + (
        [kind] if state == 'open' else [kind, 'certificate.expiry_cleared'])
    assert domain not in json.dumps([events, alert]) and all(not e.get('evidence') for e in events)
    return alert['alertId']


def restart(days):
    global processes
    stop()
    env['Certificate__RenewalFallbackDays'] = str(days)
    processes = start()


assert not api('event-alerts/events?type=' + kind)['items']
acme = Path('/opt/certificate-acme-systemd-live.py')
if acme.is_file():
    exec(compile(acme.read_bytes(), acme.name, 'exec'))
else:
    assert api('privileged/elevation', dict(capability='CertificateCreateSelfSigned',
               target='certificates/self-signed', password=password))['elevated']
    identifier = finish(api('certificates/self-signed', dict(domains=[domain], validityDays=7), 202, key=uuid.uuid4().hex))
    incident = verify(1, 'open')
    check('seven-day self-signed leaf issued via PAM and Core, one live expiry warning, no domain or evidence')
    restart(30)
    verify(1, 'open', incident)
    restart(1)
    verify(1, 'resolved', incident)
    check('Core restart deduplicated and 1-day threshold cleared the alert')
    stop()
    offline = dict(env, Certificate__RenewalFallbackDays='30')
    for name in list(offline):
        if name.startswith(('Jwt__', 'Observability__', 'PrivilegedHelper__')):
            del offline[name]
    with socket.socket() as client:
        assert client.connect_ex(('127.0.0.1', 15514)) != 0
    worker = subprocess.run([server/'RelaxKonOS.Server', 'certificate-renewal-once'], env=offline, user=1101, group=1101,
                            extra_groups=[], cwd=server, capture_output=True, timeout=30)
    assert worker.returncode == 0 and b'certificate.renewal_scan_completed' in worker.stdout, worker.returncode
    run, = json.loads((data/'certificate-renewal-runs.json').read_bytes())
    assert run['ExecutorId'] == 'certificate.offline' and run['CompletedAt'] and not run['Operations']
    sample = run['OfflineExpiry']
    assert set(sample) == {'At', 'Warning', 'Expired'} and sample['Warning'] == [identifier] and not sample['Expired']
    assert domain not in json.dumps(run)
    check('Core stopped, listener-free renewal pass without JWT or audit keys recorded only expiry time, class and leaf ID')
    processes = start()
    verify(2, 'resolved', incident)
    events = api('event-alerts/events?type=' + kind)['items']
    assert events[1]['correlationId'] == run['Id']
    restart(1)
    verify(2, 'resolved', incident)
    check('offline warning and current recovery replayed in order, matched scan ID and no duplicates on second restart')
    restart(30)
    verify(3, 'open', incident)
    leaf = 'certificates/' + identifier
    revision = api(leaf)['deletionReview']['revision']
    assert api('privileged/elevation', dict(capability='CertificateDelete',
               target=leaf + '/delete/' + revision, password=password))['elevated']
    assert finish(api(leaf, dict(confirmed=True, expectedRevision=revision), 202, 'DELETE', key=uuid.uuid4().hex)) == identifier
    verify(3, 'resolved', incident)
    restart(30)
    verify(3, 'resolved', incident)
    check('reviewed leaf deletion cleared the warning online, six events after restart, one stable alert')
