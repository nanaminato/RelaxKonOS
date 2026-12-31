"""Use only a disposable API 35 emulator with both isolated APKs already installed."""
from pathlib import Path
import re
import subprocess
import sys


def run(serial, avd, folder, kinds):
    reviews = {
        'guardian': (['--guardian-recovery-review', folder/'RelaxKonOS.Guardian.Agent.exe', '--emulator-picker'],
                     'guardian.GuardianCancellationFlowTest', 'encryptedDocumentPickerRestoresToFreshAgent',
                     'guardianAgents', 'restored once and stopped'),
        'subscription': (['--subscription-picker-review'], 'proxy.ProxyTaskFlowTest',
                         'encryptedDocumentPickerRestoresInactiveSubscription', 'subscriptionHosts',
                         'device subscription recovery across separate databases and protection rings.')
    }
    if not kinds or len(set(kinds)) != len(kinds) or not set(kinds) <= reviews.keys():
        raise ValueError('Supply distinct picker cases: ' + ', '.join(reviews))
    if not re.fullmatch(r'emulator-\d+', serial) or not avd:
        raise ValueError('Expected a disposable emulator and its AVD name.')

    def adb(*args, data=None, timeout=10):
        return subprocess.check_output(['adb', '-s', serial, *args], input=data, timeout=timeout)

    package = 'app.relaxkonos.mobile.statelesscheck'
    if (adb('emu', 'avd', 'name').splitlines()[0] != avd.encode() or
            adb('shell', 'getprop', 'ro.hardware').strip() != b'ranchu' or
            adb('shell', 'getprop', 'ro.build.version.sdk').strip() != b'35'):
        raise RuntimeError('Unexpected emulator.')
    if adb('shell', 'ls', '-A', '/sdcard/Download').strip():
        raise RuntimeError('Expected empty local Downloads.')
    adb('shell', 'run-as', package, 'mkdir', '-p', 'files')
    for kind in kinds:
        exercise(adb, package, folder, kind, *reviews[kind])


def exercise(adb, package, folder, kind, options, suite, case, flag, expected):
    test = 'app.relaxkonos.mobile.ui.manage.' + suite
    with subprocess.Popen([folder/'RelaxKonOS.Server.Tests.exe', *options],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL) as host:
        try:
            line = host.stdout.readline().strip()
            if not re.fullmatch(rb'READY [a-f0-9-]{36} \d+ \d+ [a-f0-9]{32}', line):
                raise RuntimeError(kind + ' review host did not start.')
            # Never put the ephemeral test grant in command arguments, test results or shared storage.
            adb('shell', '-T', 'run-as', package, f"sh -c 'umask 077; cat > files/{kind}-picker'",
                data=line.removeprefix(b'READY '))
            output = adb('shell', 'am', 'instrument', '-w', '-r', '-e', 'disposablePicker', 'true',
                         '-e', flag, 'true', '-e', 'class', test+'#'+case,
                         package+'.test/androidx.test.runner.AndroidJUnitRunner', timeout=100)
            if (b'OK (1 test)' not in output or b'INSTRUMENTATION_STATUS_CODE: 0' not in output
                    or case.encode() not in output):
                for frame in re.findall(rb'\b\w+\.kt:\d+', output)[:12]:
                    print(frame.decode())
                raise RuntimeError('Picker test failed or skipped.')
            print('PASS API 35 DocumentsUI ' + case)
            host.stdin.write(b'DONE\n')
            host.stdin.flush()
            result, _ = host.communicate(timeout=15)
            if host.returncode or expected.encode() not in result:
                raise RuntimeError(kind + ' receiver verification failed.')
            print('PASS ' + kind + ' receiver: ' + expected)
        finally:
            if host.poll() is None:
                host.stdin.close()
                host.wait(timeout=20)


if __name__ == '__main__':
    name, expected, directory, *cases = sys.argv[1:]
    run(name, expected, Path(directory).resolve(strict=True), cases)
