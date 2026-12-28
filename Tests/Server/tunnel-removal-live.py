"""Run through squid-systemd-live.py with a private Ubuntu boot and real authentication."""

profile = api('tunnels/profiles', dict(name='draft', host='127.0.0.1', port=17000, authKind='token',
              tlsMode='force', runtimeMode='external', externalExecutablePath='/opt/fixture/frpc'), 201)
pid = profile['id']
secret = secrets.token_hex(24)
api('tunnels/profiles/' + pid + '/secret', dict(token=secret), 204, 'PUT')
draft = dict(serverProfileId=pid, name='ssh', protocol='tcp', localHost='127.0.0.1', localPort=22,
             remotePort=18081, domain=None, enabled=True, encryption=True, compression=False)
first = api('tunnels', draft, 201)
sibling = api('tunnels', dict(draft, name='other', remotePort=18082), 201)
path = 'tunnels/' + first['id']
api(path, expected=405, method='DELETE')
target = dict(definitionId=first['id'], profileId=pid, revision=first['revision'])
base = 'tunnels/removals/'
api(base + 'review', dict(target, all=True), 400)
review = api(base + 'review', target)
data_id = 'tunnels.definitions'
assert review['dataId'] == data_id and all(review[k] == v for k, v in target.items())
assert secret not in json.dumps(review)
apply_path = base + 'apply'
api(apply_path, dict(review=review, confirmedDataId='tunnels.profiles'), 409)
api(apply_path, dict(review=dict(review, definitionId=sibling['id']), confirmedDataId=data_id), 409)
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
assert receipt == dict(operationId=review['operationId'], dataId=data_id, definitionId=first['id'], revision=second['revision'])
api(apply_path, submission, 409)
assert api(base + review['operationId']) == receipt
api(path, expected=404)
assert api('tunnels/' + sibling['id'])['revision'] == sibling['revision']
check('confirmed single draft removal, replay refused, sibling intact')
managed = api('tunnels/profiles', dict(name='managed', host='127.0.0.1', port=17001, authKind='none',
              tlsMode='force', runtimeMode='managed', externalExecutablePath=None), 201)
managed_row = api('tunnels', dict(draft, serverProfileId=managed['id'], name='managed'), 201)
managed_review = api(base + 'review', dict(definitionId=managed_row['id'], profileId=managed['id'],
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
