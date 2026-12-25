"""Windows release check. Never install or stop a service. Use a private pipe and random loopback endpoint."""
import ctypes
import http.server
import json
import os
from pathlib import Path
import secrets
import re
import subprocess
import sys
import tempfile
import threading
import uuid

if sys.platform != 'win32' or len(sys.argv) != 2 or not __debug__:
    raise SystemExit('Run on Windows with the extracted server bundle directory.')
bundle = Path(sys.argv[1]).resolve(strict=True)
agent = bundle/'payload/windows/guardian/RelaxKonOS.Guardian.Agent.exe'
server = bundle/'payload/windows/server/RelaxKonOS.Server.exe'
installer = bundle/'deployment/windows/Install-RelaxKonOSServices.ps1'
assert all(p.is_file() for p in (agent, server, installer))
pipe = 'rk-monitor-' + uuid.uuid4().hex
secret = secrets.token_hex(48)
seen = threading.Event()
admin = bool(ctypes.windll.shell32.IsUserAnAdmin())


class Health(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        assert self.path == '/healthz'
        self.send_response(200)
        self.send_header('Content-Length', '0')
        self.end_headers()
        seen.set()

    def log_message(self, *args):
        pass


def authorize(enable):
    # Only load the two functions from the actual release. The service installer is never invoked.
    source = r"""
$ErrorActionPreference = 'Stop'
$tokens = $errors = $null
foreach ($name in @('Enable-GuardianServerMonitor','Disable-GuardianServerMonitor')) {
    $path = if ($name -eq 'Disable-GuardianServerMonitor') {
        Join-Path (Split-Path -Parent $env:RK_INSTALLER) 'RelaxKonOSDeploymentVerification.ps1'
    } else { $env:RK_INSTALLER }
    $ast = [Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors)
    if ($errors.Count) { throw 'Invalid installer.' }
    $function = $ast.Find({ param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $false)
    if (-not $function) { throw 'Missing monitor binding.' }
    . ([scriptblock]::Create($function.Extent.Text))
}
if ($env:RK_ENABLE -eq 'yes') {
    Enable-GuardianServerMonitor $env:RK_ROOT $env:RK_SERVICE $env:RK_HEALTH
} else {
    Disable-GuardianServerMonitor $env:RK_ROOT 5000
}
"""
    subprocess.run(['powershell.exe', '-NoProfile', '-NonInteractive', '-Command', source],
                   cwd=root, check=True, env=dict(env, RK_ENABLE='yes' if enable else 'no',
                   RK_INSTALLER=str(installer), RK_ROOT=str(root), RK_SERVICE=service, RK_HEALTH=url),
                   creationflags=subprocess.CREATE_NO_WINDOW, timeout=15)


def ipc():
    if not admin:
        # Exit code 70 could also mean the Agent never created the pipe.
        kernel = ctypes.WinDLL('kernel32', use_last_error=True)
        kernel.CreateFileW.restype = ctypes.c_void_p
        handle = kernel.CreateFileW('\\\\.\\pipe\\' + pipe, 0xc0000000, 0, None, 3, 0, None)
        error = ctypes.get_last_error()
        if handle != ctypes.c_void_p(-1).value:
            kernel.CloseHandle(ctypes.c_void_p(handle))
            raise AssertionError('Unexpected unprivileged access to service pipe')
        assert error == 5, ('Expected ERROR_ACCESS_DENIED', error)
        return
    result = subprocess.run([server, 'guardian-health'], cwd=root,
                            env=dict(env, GuardianAgent__PipeName=pipe, GuardianAgent__SharedSecret=secret,
                                     GuardianAgent__Enabled='true'), timeout=10,
                            creationflags=subprocess.CREATE_NO_WINDOW)
    if child.poll() is not None:
        failures = re.findall(rb'[\w.]+Exception', child.stderr.read())
        raise AssertionError(('Agent', child.returncode, failures[:4]))
    assert result.returncode == 0, ('guardian-health', result.returncode)


with tempfile.TemporaryDirectory(prefix='rk guardian ', dir=Path.cwd()) as folder, http.server.HTTPServer(('127.0.0.1', 0), Health) as httpd:
    root = Path(folder)
    env = {k: v for k, v in os.environ.items()
           if not k.upper().startswith(('RELAXKONOS_GUARDIAN_', 'GUARDIANAGENT__'))}
    url = 'http://127.0.0.1:%d/healthz' % httpd.server_port
    service = 'rk-absent-' + uuid.uuid4().hex
    sid = re.search(rb'S-1-5-80-(?:[0-9]+-){4}[0-9]+', subprocess.check_output(
        [str(Path(os.environ['SystemRoot'])/'System32/sc.exe'), 'showsid', service], timeout=10)).group().decode()
    config = root/'guardian.json'
    config.write_text(json.dumps(dict(pipeName=pipe, sharedSecret=secret, dataDirectory=str(root),
        protectedServerMonitor=dict(serviceName=service, serverServiceSid=sid, healthUrl=url, intervalSeconds=1, timeoutSeconds=2,
                                    failureThreshold=100))), encoding='utf-8')
    worker = threading.Thread(target=httpd.serve_forever, daemon=True)
    worker.start()
    try:
        for _ in range(2):
            child = subprocess.Popen([agent, '--config', config], cwd=root, env=env,
                                     creationflags=subprocess.CREATE_NO_WINDOW, stdout=subprocess.DEVNULL,
                                     stderr=subprocess.PIPE)
            try:
                assert not seen.wait(2.5)
                ipc()
                authorize(True)
                assert seen.wait(6)
                ipc()
                authorize(False)
                seen.clear()
                assert not seen.wait(2.5)
                ipc()
            finally:
                if child.poll() is None:
                    child.terminate()
                child.wait(timeout=10)
                child.stderr.close()
    finally:
        httpd.shutdown()
        worker.join(timeout=5)
print('PASS published Windows monitor attach/revoke, detached restart and',
      'authenticated IPC continuity' if admin else 'confirmed unprivileged IPC refusal')
