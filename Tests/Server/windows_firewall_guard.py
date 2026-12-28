"""Windows system acceptance on a disposable VM. Requires a pinned SSH host,
HTTPS pin, matching test scripts and the WindowsGuard opt-in on the test Core.
"""
import argparse
import base64
import concurrent.futures
import hashlib
import http.client
import ipaddress
import json
from pathlib import Path
import queue
import re
import runpy
import secrets
import ssl
import subprocess
import threading
import time
import uuid

from windows_firewall_handoff import lines, send, wait_for

ROOT = Path(__file__).resolve().parents[2]
PEER = runpy.run_path(str(ROOT / 'RelaxKonOS.PrivilegedHelper/windows_firewall_peer.py'))


def run(args):
    source, host = str(ipaddress.IPv4Address(args.source)), str(ipaddress.IPv4Address(args.ip))
    if not (source != host and all(ipaddress.IPv4Address(ip).is_private for ip in (host, source)) and
            re.fullmatch(r'rki-[a-f0-9]{32}', args.installation) and re.fullmatch(r'[A-F0-9]{64}', args.pin) and
            re.fullmatch(r'C:\\[a-zA-Z0-9_-]+', args.staging) and re.fullmatch(r'[a-zA-Z0-9-]+', args.machine) and
            re.fullmatch(r'[a-zA-Z0-9.-]+', args.ssh_host) and 1024 <= args.port <= 65535):
        raise ValueError('Invalid isolated test configuration')
    rule = uuid.uuid4()

    def remote(script, parameters):
        digest = hashlib.sha256((ROOT / 'Tests/Deployment' / script).read_bytes()).hexdigest()
        target = args.staging + '\\' + script
        ps = f"""$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
if ($env:COMPUTERNAME -ine '{args.machine}' -or (Get-FileHash -LiteralPath '{target}').Hash -ne '{digest}' -or
    !(Get-NetIPAddress -IPAddress '{host}' -ErrorAction SilentlyContinue)) {{throw 'Unexpected fixture'}}
& '{target}' {parameters}
"""
        return subprocess.Popen(['ssh', '-F', args.config, '-T', '-o', 'StrictHostKeyChecking=yes',
                                 '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=10', args.ssh_host, 'pwsh',
                                 '-NoProfile', '-NonInteractive', '-EncodedCommand',
                                 base64.b64encode(ps.encode('utf-16le')).decode()],
                                stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)

    hold = False
    token = None
    tls = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    tls.check_hostname = False
    tls.verify_mode = ssl.CERT_NONE

    def api(route, body=None, expected=200):
        client = http.client.HTTPSConnection(host, args.port, context=tls, timeout=75)
        try:
            client.connect()
            if hashlib.sha256(client.sock.getpeercert(binary_form=True)).hexdigest().upper() != args.pin:
                raise RuntimeError('Unexpected HTTPS identity')
            headers = {'Content-Type': 'application/json'}
            if token:
                headers['Authorization'] = 'Bearer ' + token
            client.request('GET' if body is None else 'POST', '/api/v1.0/' + route,
                           json.dumps(body) if body is not None else None, headers)
            response = client.getresponse()
            data = response.read()
            if response.status != expected:
                raise RuntimeError(f'Unexpected status {response.status} at {route}')
            return json.loads(data) if data and expected == 200 else None
        finally:
            client.close()

    def check_target(expected):
        with concurrent.futures.ThreadPoolExecutor(4) as pool:
            observed = list(pool.map(lambda port: PEER['probe'](source, host, port),
                                     (48581, 48582, args.port, 48585)))
        assert observed == ['open', 'timeout', 'open', 'open' if expected == 'allow' else 'timeout'], observed
        send(guard, 'observe')
        wait_for(messages, 'OBSERVED ' + expected, 'independent registry check', 12)
        print('PASS native', expected, 'TCP', *observed, flush=True)

    def intent(action):
        state = api('firewall/rules')
        assert state['ruleSetRevision'] and state['rules']['summary']['outcome'] == 'complete'
        found = [r for r in state['rules']['items'] if r['value']['displayName'] == 'RelaxKonOS TCP 48585']
        value = dict(kind='remove' if action == 'absent' else 'update' if found else 'create',
                     expectedRuleSetRevision=state['ruleSetRevision'])
        if found:
            row, = found
            assert row['origin'] == 'local' and row['revision'] and row['value']['action'] == profile['before']
            assert all(a['availability'] == 'requiresConfirmation' for a in row['actions'])
            value.update(ruleRef=row['resourceKey'], expectedRevision=row['revision'])
        if action != 'absent':
            value['desired'] = dict(action=action, direction='in', protocol='tcp', source=source,
                                    destination='any', port='48585')
        return value

    def exercise(before, after, interrupt=False):
        nonlocal profile, kill_after
        profile = dict(windowsId=str(rule), source=source, server=host, allowed=48581, denied=48582,
                       management=args.port, target=48585, before=before, after=after)
        send(guard, 'start ' + before + ' ' + after)
        wait_for(messages, 'GUARD ready', 'start guard', 15)
        check_target(before)
        change = intent(after)
        if after != 'absent':
            wrong = dict(change, desired=dict(change['desired'], port='48584'))
            denial = api('firewall/rules/preview', wrong)
            assert not denial['reviewId'] and denial['blockers']
        review = api('firewall/rules/preview', change)
        if not review['reviewId']:
            raise RuntimeError('Preview blocked: ' + str(review['blockers']))
        op = uuid.uuid4()
        request = dict(operationId=str(op), reviewId=review['reviewId'], change=change)
        api('firewall/rules/apply', request, 403)
        key = 'firewall:rule:' + hashlib.sha256((op.hex + '\n' + request['reviewId']).encode()).hexdigest().upper()
        assert api('privileged/elevation', dict(capability='FirewallRuleApply', target=key))['elevated']
        kill_after = interrupt
        result = api('firewall/rules/apply', request)
        lookup = 'firewall/operations/' + str(op)
        if interrupt:
            wait_for(messages, 'STOPPED', 'kill after dispatch', 15)
            assert result['phase'] == 'unconfirmed', result['phase']
            for _ in range(25):
                send(guard, 'observe')
                action, = wait_for(messages, 'OBSERVED (absent|allow|deny)', 'rollback observation', 10)
                if action == before:
                    break
                time.sleep(.5)
            assert action == before
            assert api(lookup)['phase'] == 'unconfirmed'
            send(guard, 'start ' + before + ' ' + after)
            wait_for(messages, 'GUARD ready', 'fresh guard', 15)
            result = api(lookup)
        assert result['phase'] == ('restored' if interrupt else 'verified'), result['phase']
        assert all(result['checks'].values()) and api(lookup) == result
        assert api('firewall/rules/apply', request) == result
        check_target(before if interrupt else after)
        send(guard, 'stop')
        wait_for(messages, 'STOPPED', 'stop guard', 10)
        print('PASS reviewed', before, after, result['phase'], op, 'exact grant, readback and replay', flush=True)

    guard = remote('WindowsFirewallGuardLive.ps1',
                   f'-Installation {args.installation} -TestMachine {args.machine} -Source {source} -Server {host} '
                   f'-Management {args.port} -RuleId {rule}')
    messages = queue.Queue()
    profile = None
    kill_after = False

    def relay():
        nonlocal kill_after
        try:
            for line in guard.stdout:
                text = line.decode(errors='replace').strip()
                if text.startswith('["'):
                    reply = PEER['respond'](profile, text)
                    if kill_after and json.loads(reply)[-1] == 'open':
                        kill_after = False
                        print('PASS observed applied allow before killing guard', flush=True)
                        send(guard, 'stop')
                    else:
                        send(guard, reply)
                else:
                    if re.fullmatch(r'Guard refused request: \w+|Firewall guard stopped: \w+', text):
                        print(text, flush=True)
                    messages.put(text)
        finally:
            messages.put(None)

    threading.Thread(target=relay, daemon=True).start()
    try:
        wait_for(messages, 'PROFILE ready', 'Public profile fixture', 55)
        print('PASS Public profile and timed recovery armed', flush=True)
        account = remote('WindowsSmbServiceAcceptance.ps1',
                         f'-ExerciseFirewallHandoff -ConfirmMachineChanges -ExpectedInstallationId {args.installation}')
        output = lines(account)
        try:
            secret = 'Aa1!' + base64.b64encode(secrets.token_bytes(42)).decode()
            send(account, secret)
            name, = wait_for(output, r'READY (rksmb[a-f0-9]{12})', 'temporary account', 60)
            token = api('auth/login', dict(identifier=name, password=secret, clientPlatform='windows',
                                           deviceName='Firewall guard acceptance', clientVersion='1.0'))['tokens']['accessToken']
            del secret
            print('PASS pinned TLS, Windows account and active controller', flush=True)
            exercise('absent', 'allow')
            exercise('allow', 'deny')
            if not args.hold_deny_for_purge:
                exercise('deny', 'absent')
                exercise('absent', 'allow', interrupt=True)
        finally:
            if account.poll() is None:
                send(account, 'done')
            wait_for(output, 'PASS same Core process after direct TLS handoff', 'Core changed', 25)
            wait_for(output, 'PASS removed temporary Windows account and profile', 'account cleanup', 35)
            assert account.wait(10) == 0
            print('PASS same Core, temporary user and profile removed')
        hold = args.hold_deny_for_purge
    finally:
        if guard.poll() is None:
            send(guard, 'retain-deny' if hold else 'done')
        expected = 'retained only selected deny' if hold else 'removed fixture rules and task'
        wait_for(messages, 'PASS restored Public status, ' + expected, 'profile cleanup', 45)
        assert guard.wait(10) == 0
        print('PASS original Public profile, temporary controls and scheduled task removed')
        if hold:
            print('PASS retained native deny for purge', rule.hex)


if __name__ == '__main__':
    if not __debug__:
        raise RuntimeError('Acceptance requires Python assertions')
    parser = argparse.ArgumentParser()
    parser.add_argument('--hold-deny-for-purge', action='store_true',
                        help='Retain the exact test deny for a separate purge check and manual cleanup')
    for field in ('config', 'ssh-host', 'machine', 'ip', 'source', 'staging', 'installation', 'pin'):
        parser.add_argument('--' + field, required=True)
    parser.add_argument('--port', type=int, required=True)
    run(parser.parse_args())
