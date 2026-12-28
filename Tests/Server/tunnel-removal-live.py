"""Run through squid-systemd-live.py with a private Ubuntu boot and real authentication."""

profile = api('tunnels/profiles', dict(name='draft', host='127.0.0.1', port=17000, authKind='token',
              tlsMode='force', runtimeMode='external', externalExecutablePath='/opt/fixture/frpc'), 201)
pid = profile['id']
secret = secrets.token_hex(24)
token_path = 'tunnels/profiles/' + pid + '/secret'
api(token_path, dict(token=secret), 400, 'PUT')
api(token_path, dict(token=secret, expectedRevision=profile['revision'], extra=True), 400, 'PUT')
api(token_path, dict(token=secret, expectedRevision=0), 409, 'PUT')
api(token_path, dict(token=secret, expectedRevision=profile['revision']), 204, 'PUT')
profile = api('tunnels/profiles/' + pid)
assert profile['revision'] == 2 and profile['token'] == secret
check('unversioned and unknown fields rejected, first protected value advanced revision to 2')
draft = dict(serverProfileId=pid, name='ssh', protocol='tcp', localHost='127.0.0.1', localPort=22,
             remotePort=18081, domain=None, enabled=True, encryption=True, compression=False)
first = api('tunnels', draft, 201)
sibling = api('tunnels', dict(draft, name='other', remotePort=18082), 201)
path = 'tunnels/' + first['id']
api(path, expected=405, method='DELETE')
api('tunnels/profiles/' + pid, expected=405, method='DELETE')
profile_id = 'tunnels.profiles'
api('tunnels/removals/review', dict(dataId=profile_id, recordId=pid, profileId=pid, revision=profile['revision']), 409)
target = dict(dataId='tunnels.definitions', recordId=first['id'], profileId=pid, revision=first['revision'])
base = 'tunnels/removals/'
api(base + 'review', dict(target, all=True), 400)
review = api(base + 'review', target)
data_id = 'tunnels.definitions'
assert review['dataId'] == data_id and all(review[k] == v for k, v in target.items())
assert secret not in json.dumps(review)
apply_path = base + 'apply'
api(apply_path, dict(review=review, confirmedDataId='tunnels.profiles'), 409)
api(apply_path, dict(review=dict(review, recordId=sibling['id']), confirmedDataId=data_id), 409)
second = api(path, dict(draft, localPort=2222, expectedRevision=first['revision']), method='PUT')
api(apply_path, dict(review=review, confirmedDataId=data_id), 409)
api(base + review['operationId'], expected=404)
api(base + 'review', target, 409)
assert api(path)['localPort'] == 2222
check('legacy DELETE absent, unknown field, wrong confirmation, target substitution and stale revision rejected')
target['revision'] = second['revision']
review = api(base + 'review', target)
submission = dict(review=review, confirmedDataId=data_id)
receipt = api(apply_path, submission)
assert receipt == dict(operationId=review['operationId'], dataId=data_id, recordId=first['id'], revision=second['revision'])
api(apply_path, submission, 409)
assert api(base + review['operationId']) == receipt
api(path, expected=404)
assert api('tunnels/' + sibling['id'])['revision'] == sibling['revision']
check('confirmed single draft removal, replay refused, sibling intact')
managed = api('tunnels/profiles', dict(name='managed', host='127.0.0.1', port=17001, authKind='none',
              tlsMode='force', runtimeMode='managed', externalExecutablePath=None), 201)
managed_row = api('tunnels', dict(draft, serverProfileId=managed['id'], name='managed'), 201)
managed_review = api(base + 'review', dict(dataId=data_id, recordId=managed_row['id'], profileId=managed['id'],
                                          revision=managed_row['revision']))
api(apply_path, dict(review=managed_review, confirmedDataId=data_id))
api('tunnels/' + managed_row['id'], expected=404)
check('managed draft removed after Helper confirmed no active process')
stop()
processes = start()
assert api(base + review['operationId']) == receipt
assert api('tunnels/profiles/' + pid)['token'] == secret
api(path, expected=404)
assert api('tunnels/' + sibling['id'])['remotePort'] == 18082
check('Core and Helper restarted, receipt survived, protected profile value and sibling retained')

# The second profile is empty. Replacing only its stored value invalidates a review.
managed_path = 'tunnels/profiles/' + managed['id']
changed = api(managed_path, dict(name='managed', host='127.0.0.1', port=17001, authKind='token',
              tlsMode='force', runtimeMode='managed', externalExecutablePath=None,
              expectedRevision=managed['revision']), method='PUT')
api(managed_path + '/secret', dict(token=secrets.token_hex(24), expectedRevision=changed['revision']), 204, 'PUT')
changed = api(managed_path)
assert changed['revision'] == 3
selection = dict(recordId=managed['id'], profileId=managed['id'], dataId=profile_id, revision=changed['revision'])
api(base + 'review', dict(selection, profileId=pid), 409)
before = api(base + 'review', selection)
rotated = secrets.token_hex(24)
api(managed_path + '/secret', dict(token=rotated, expectedRevision=changed['revision']), 204, 'PUT')
api(managed_path + '/secret', dict(token=secrets.token_hex(24), expectedRevision=changed['revision']), 409, 'PUT')
api(managed_path, dict(name='managed', host='127.0.0.1', port=17001, authKind='none', tlsMode='force',
                      runtimeMode='managed', externalExecutablePath=None, expectedRevision=changed['revision']), 409, 'PUT')
api(base + 'review', selection, 409)
api(apply_path, dict(review=before, confirmedDataId=profile_id), 409)
changed = api(managed_path)
assert changed['token'] == rotated and changed['revision'] == 4 and changed['authKind'] == 'token'
selection['revision'] = changed['revision']
check('rotation fenced stale replacement, auth disable, removal review and apply at revision 4')
api(base + before['operationId'], expected=404)
fresh = api(base + 'review', selection)
api(apply_path, dict(review=fresh, confirmedDataId=data_id), 409)
api(apply_path, dict(review=dict(fresh, dataId=data_id), confirmedDataId=data_id), 409)
check('legacy profile DELETE, linked profile, switched target, rotation and wrong confirmation refused')
approved = dict(review=fresh, confirmedDataId=profile_id)
removed = api(apply_path, approved)
assert removed == dict(operationId=fresh['operationId'], recordId=managed['id'], dataId=profile_id, revision=changed['revision'])
api(apply_path, approved, 409)
stop()
processes = start()
api(managed_path, expected=404)
assert api(base + removed['operationId']) == removed and api(base + receipt['operationId']) == receipt
assert api('tunnels/profiles/' + pid)['token'] == secret
import sqlite3
with sqlite3.connect('file:' + str(data/'relaxkonos.db') + '?mode=ro', uri=True) as db:
    assert db.execute("SELECT COUNT(*) FROM tunnel_secrets WHERE lower(ServerProfileId)=?", (managed['id'],)).fetchone() == (0,)
    assert db.execute("SELECT COUNT(*) FROM tunnel_profile_removal_receipts r JOIN tunnel_audit_entries a "
                      "ON r.ProfileId=a.TargetId WHERE a.Action='profile.delete' AND lower(r.OperationId)=?",
                      (removed['operationId'],)).fetchone() == (1,)
check('profile and encrypted value removed atomically, second restart retained both receipts and other profile')


def purge_status(retain):
    assert all(process.poll() is not None for process in processes)
    run = subprocess.run([server/'RelaxKonOS.Server', 'check-data-purge', data], cwd=server, env=env,
                         user=1101, group=1101, extra_groups=[], text=True, capture_output=True, timeout=20)
    expected = 'purge-blocked retained=tunnels.definitions' if retain else 'purge-check-ok'
    assert run.returncode == (66 if retain else 0) and run.stdout.strip() == expected, (run.returncode, run.stdout[:150])


stop()
purge_status(True)
processes = start()
last = api(base + 'review', dict(dataId=data_id, recordId=sibling['id'], profileId=pid, revision=sibling['revision']))
api(apply_path, dict(review=last, confirmedDataId=data_id))
assert not api('tunnels')
stop()
purge_status(True)
processes = start()
assert api('tunnels/profiles/' + pid)['token'] == secret
last = api(base + 'review', dict(dataId=profile_id, recordId=pid, profileId=pid, revision=profile['revision']))
api(apply_path, dict(review=last, confirmedDataId=profile_id))
assert not api('tunnels/profiles')
assert api(base + receipt['operationId']) == receipt
stop()
purge_status(False)
check('real offline purge probe blocked with drafts then profile alone, passed after both explicit removals despite retained receipts')
