"""Run only inside run-squid-systemd-linux.sh's private transfer boot."""
import hashlib

assert transfer and Path('/run/systemd/container').read_text().strip() == 'systemd-nspawn'
assert {i[1] for i in socket.if_nameindex()} == {'lo'}
transit_file = Path('/opt/transit.key')
transit = transit_file.read_bytes()
transit_file.unlink()
target = destination_key.read_bytes()
ids = [str(uuid.UUID(fixture[k])) for k in ("source", "owner", "destination", "recipient")]
assert len(transit) == len(target) == 32 and transit != target
packet = base64.b64decode(fixture['transfer'], validate=True)
command = [server/'RelaxKonOS.Server', 'business-transfer', 'receive', 'subscription',
           *ids, hashlib.sha256(target).hexdigest().upper()]
def receive(key):
    return subprocess.run(command, input=key+target+packet, user=1101, group=1101, extra_groups=[],
                          cwd=server, env={'PATH':'/usr/bin:/bin','HOME':str(data)},
                          capture_output=True, timeout=30)

bad = receive(secrets.token_bytes(32))
assert bad.returncode == 66 and not bad.stdout
result = receive(transit)
assert not result.returncode and result.stdout
del transit, target
body = dict(data=base64.b64encode(result.stdout).decode(), sourceUrl='https://feed.example.test/new?token=secret-renewed',
            confirmed=True)
subscriptions = 'proxy/subscriptions'
profiles = 'proxy/profiles'
restore = subscriptions + '/restore'
assert not api(subscriptions)
initial = api(profiles)
for field in ('backup', 'transfer'):
    api(restore, dict(body, data=fixture[field]), 400)
api(restore, dict(body, confirmed=False), 400)
api(restore, dict(body, sourceUrl='https://other.example.test/new'), 400)
api(restore, dict(body, sourceUrl='https://feed.example.test:444/new'), 400)
assert not api(subscriptions) and api(profiles) == initial
check('invalid transfer key, foreign backup, transit envelope, missing consent and changed origin rejected')
audit = Path('/var/lib/relaxkonos/proxy/state/proxy-audit.jsonl')
held = audit.with_suffix('.held')
assert audit.is_file() and not held.exists()
audit.rename(held)
try:
    audit.mkdir()
    api(restore, body, 503)
    assert not api(subscriptions) and api(profiles) == initial
finally:
    audit.rmdir()
    held.rename(audit)
check('unwritable audit refused a valid restore before profile or subscription creation')
mobile_restore = fixture.get('androidRestore') is True
if mobile_restore:
    import runpy
    import stat
    directory = Path('/opt/nginx-clients')
    assert directory.is_dir()

    def verify_export(stage):
        assert stage == 'android'
        path = directory/'exported'
        with open(path, 'rb', opener=lambda p, f: os.open(p, f | os.O_NOFOLLOW | os.O_NONBLOCK)) as stream:
            metadata = os.fstat(stream.fileno())
            assert stat.S_ISREG(metadata.st_mode) and metadata.st_uid == directory.stat().st_uid
            assert 0 < metadata.st_size <= 16384
            exported = stream.read(16385)
        path.unlink()
        assert len(exported) == metadata.st_size and exported != result.stdout
        # Prove the exported file decrypts under the actual target key and principal.
        proof_key = secrets.token_bytes(32)
        proof = subprocess.run([server/'RelaxKonOS.Server', 'business-transfer', 'send', 'subscription',
                                *ids[2:], *ids[:2], hashlib.sha256(proof_key).hexdigest().upper()],
                               input=destination_key.read_bytes()+proof_key+exported, user=1101, group=1101,
                               extra_groups=[], cwd=server, env={'PATH':'/usr/bin:/bin','HOME':str(data)},
                               capture_output=True, timeout=10)
        assert not proof.returncode and proof.stdout
        assert json.loads(proof.stdout)['Manifest']['PayloadDigest'] == json.loads(packet)['Manifest']['PayloadDigest']
        check('Android export accepted by installed CLI under destination host, principal and key with matching payload')

    private_input = '\n'.join([password, fixture['backup'], fixture['transfer'], body['data']])
    runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](
        private_input, verify_export, by_stage=True, android_only=True)
    del private_input
    stop()
    processes = start()
    feed, = api(subscriptions)
    check('new PAM session after Android logout and Core restart observed one recovered subscription')
else:
    feed = api(restore, body, 201)
assert feed['name'] == 'Feed' and not feed['isActive'] and not feed.get('lastUpdatedAt')
assert 'secret-' not in json.dumps(feed) and 'feed.example.test' not in json.dumps(feed)
api(restore, body, 409)
assert api(subscriptions) == [feed]
draft, = [row for row in api(profiles) if row['id'] == feed['profileId']]
assert draft['name'] == 'Draft' and not draft['isActive']
check('rebound subscription inactive, no download timestamp, duplicate refused')


def check_referenced_profile():
    api(profiles + '/' + draft['id'], expected=409, method='DELETE')
    assert api(subscriptions) == [feed] and draft in api(profiles)
    last = json.loads(audit.read_text().splitlines()[-1])
    assert (last['action'], last['result']) == ('profile.delete', 'failed')


check_referenced_profile()
check('inactive restored subscription prevented deletion of its profile before restart')
removal = subscriptions + '/' + feed['id'] + '/removal'
review = removal + '/review'
apply = removal + '/apply'
previous = api(review, method='POST')
assert previous['subscriptionId'] == feed['id'] and previous['profileId'] == draft['id']
stop()
processes = start()
assert api(subscriptions) == [feed] and draft in api(profiles)
reexport = api(subscriptions + '/' + feed['id'] + '/backup', method='POST')
manifest = json.loads(base64.b64decode(reexport['data'], validate=True))['Manifest']
assert (manifest['Domain'],manifest['HostId'],manifest['SubjectId']) == ('mihomo.subscription',ids[2],ids[3])
assert manifest['KeyFingerprint'] == hashlib.sha256(destination_key.read_bytes()).hexdigest().upper()
assert manifest['PayloadDigest'] == json.loads(packet)['Manifest']['PayloadDigest']
for file in data.rglob('*'):
    if file.is_file() and file.stat().st_size < 67108864:
        raw = file.read_bytes()
        assert b'secret-original' not in raw and b'secret-renewed' not in raw
audit_rows = [json.loads(line) for line in audit.read_text().splitlines()]
expected_audit = [('subscription.restore', 'started'), ('subscription.restore', 'succeeded')]
if mobile_restore:
    expected_audit += [('subscription.restore', 'started'), ('subscription.restore', 'failed'),
                       ('subscription.backup', 'started'), ('subscription.backup', 'succeeded')]
expected_audit += [
    ('subscription.restore', 'started'), ('subscription.restore', 'failed'),
    ('profile.delete', 'failed'),
    ('subscription.backup', 'started'), ('subscription.backup', 'succeeded')]
assert 'secret-' not in audit.read_text() and 'feed.example.test' not in audit.read_text()
assert [(r['action'], r['result']) for r in audit_rows[-len(expected_audit):]] == expected_audit
check('paired restore, conflict and backup audit without source URLs')
check('Core and Helper restart, new PAM session and matching descriptor under destination key')

check_referenced_profile()
check('referenced profile deletion rejected and audited after Core and Helper restart')

api(apply, dict(review=previous, confirmedSubscriptionId=feed['id']), 409)
assert api(subscriptions + '/removal/orphans') == []
plan = api(review, method='POST')
assert plan['subscriptionId'] == feed['id'] and plan['profileId'] == draft['id'] and not plan['profileMissing']
assert 'secret-' not in json.dumps(plan) and 'feed.example.test' not in json.dumps(plan)
api(apply, dict(review=plan, confirmedSubscriptionId=draft['id']), 409)
confirmation = dict(review=plan, confirmedSubscriptionId=feed['id'])
policy = Path('/etc/relaxkonos/subscription-refresh.json')
policy.parent.mkdir(mode=0o755, exist_ok=True)
with policy.open('x') as stream:
    stream.write(json.dumps([feed['id']]))
try:
    policy.chmod(0o644)
    api(review, expected=409, method='POST')
    api(apply, confirmation, 409)
    assert api(subscriptions) == [feed]
finally:
    policy.unlink()
check('prior session, wrong confirmation and renewed scheduled grant blocked subscription removal')
if Path('/opt/nginx-clients').is_dir() and not mobile_restore:
    import runpy
    import sqlite3

    removed = []

    def verify_subscription(stage):
        assert draft in api(profiles)
        assert api(subscriptions) == ([feed] if stage == 'desktop' else [])
        with sqlite3.connect('file:' + str(data/'identity.db') + '?mode=ro', uri=True) as database:
            assert database.execute('SELECT count(*) FROM proxy_subscriptions').fetchone() == (int(stage == 'desktop'),)
            if stage != 'desktop':
                row, = database.execute('SELECT plan_id, subscription_id, profile_id, profile_missing FROM proxy_subscription_removal_receipts')
                assert row[1:] == (feed['id'], draft['id'], 0)
                removed.append(row[0])
        check('subscription handoff verified in SQLite and observer API after ' + stage)

    runpy.run_path('/opt/nginx_client_handoff.py')['verify_clients'](password, verify_subscription, by_stage=True)
    assert len(removed) == 2 and removed[0] == removed[1]
    assert [(r['action'], r['result']) for r in map(json.loads, audit.read_text().splitlines())][-2:] == [
        ('subscription.remove', 'started'), ('subscription.remove', 'succeeded')]
    receipt_path = subscriptions + '/removal/receipts/' + removed[0]
    api(receipt_path, expected=403)
    receipt = None
else:
    receipt_path = subscriptions + '/removal/receipts/' + plan['planId']
    api(receipt_path, expected=404)
    receipt = api(apply, confirmation)
    assert receipt['planId'] == plan['planId'] and receipt['subscriptionId'] == feed['id']
    assert receipt['profileId'] == draft['id'] and not receipt['profileMissing']
    api(apply, confirmation, 409)
    assert api(receipt_path) == receipt and not api(subscriptions) and draft in api(profiles)
    assert [(r['action'], r['result']) for r in map(json.loads, audit.read_text().splitlines())][-4:] == [
        ('subscription.remove', 'started'), ('subscription.remove', 'succeeded'),
        ('subscription.remove', 'started'), ('subscription.remove', 'failed')]
    assert 'secret-' not in audit.read_text() and plan['proof'] not in audit.read_text()
    check('single subscription removed once, profile retained, paired audit and no proof or URL in audit')
stop()
processes = start()
persisted = api(receipt_path)
if receipt is not None:
    assert persisted == receipt
else:
    assert persisted['planId'] == removed[0] and persisted['subscriptionId'] == feed['id']
    assert persisted['profileId'] == draft['id'] and not persisted['profileMissing']
assert not api(subscriptions) and draft in api(profiles)
check('subscription removal receipt and retained profile survived new PAM session after Core and Helper restart')
