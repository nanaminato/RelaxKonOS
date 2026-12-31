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
        if rows and rows[0]['status'].lower() == state:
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
assert api('privileged/elevation', dict(capability='CertificateCreateSelfSigned',
           target='certificates/self-signed', password=password))['elevated']
identifier = finish(api('certificates/self-signed', dict(domains=[domain], validityDays=7), 202, key=uuid.uuid4().hex))
incident = verify(1, 'open')
check('seven-day self-signed leaf issued via PAM and Core, one live expiry warning, no domain or evidence')
restart(30)
verify(1, 'open', incident)
restart(1)
verify(1, 'resolved', incident)
restart(30)
verify(2, 'open', incident)
check('Core restart deduplicated, 1-day threshold cleared, 30-day threshold reopened the same alert')
leaf = 'certificates/' + identifier
revision = api(leaf)['deletionReview']['revision']
assert api('privileged/elevation', dict(capability='CertificateDelete',
           target=leaf + '/delete/' + revision, password=password))['elevated']
assert finish(api(leaf, dict(confirmed=True, expectedRevision=revision), 202, 'DELETE', key=uuid.uuid4().hex)) == identifier
verify(2, 'resolved', incident)
restart(30)
verify(2, 'resolved', incident)
check('reviewed leaf deletion cleared the warning online, four events after restart, one stable alert')
