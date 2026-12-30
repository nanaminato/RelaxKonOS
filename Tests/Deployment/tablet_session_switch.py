"""Join the two disposable desktop certificate fixtures before either grants its uninstall."""
from contextlib import ExitStack
import secrets
import threading

from linux_uninstall_clients import android_target, instrument, require, reserve_tablet


class TabletSessionCheck:
    def __init__(self, transport):
        require(type(transport) is int and transport > 0, "Choose a physical tablet transport")
        self.transport = transport
        self.windows_ready = threading.Event()
        self.failure = None
        self.ready = threading.Barrier(2, action=self._run_check, timeout=160)

    def _run_check(self):
        # A failed tablet assertion must not abandon either independent desktop teardown.
        try:
            self._check()
        except Exception as error:
            self.failure = type(error).__name__
            print("FAIL tablet session verification", self.failure, flush=True)

    def assert_passed(self):
        require(self.failure is None, "Tablet session verification failed")

    def linux(self, port, target, password):
        self.first = (port, b"rktest", target, password)
        try:
            self.ready.wait()
        finally:
            self.first = None

    def windows(self, port, user, target, password):
        self.second = (port, user, target, password)
        self.windows_ready.set()
        try:
            self.ready.wait()
        finally:
            self.second = None

    def _check(self):
        adb, android, runner, extras = android_target(self.transport, "certificate")
        name = "rk-session-" + secrets.token_hex(16)
        with ExitStack() as stack:
            reserve_tablet(stack)
            local = android("forward", "tcp:0", "localabstract:" + name)
            require(local.isdigit() and 1024 <= int(local) <= 65535, "Missing Android control socket")
            stack.callback(android, "forward", "--remove", "tcp:" + local)
            for port, *_ in (self.first, self.second):
                android("reverse", "--no-rebind", f"tcp:{port}", f"tcp:{port}")
                stack.callback(android, "reverse", "--remove", f"tcp:{port}")
            case = "app.relaxkonos.mobile.core.auth.CrossHostSessionTest#switchHosts"
            stream, send, finish = instrument(stack, adb, android, runner, extras, case, "sessionPipe", name, local, 90)
            for port, user, target, password in (self.first, self.second):
                send(b" ".join((str(port).encode(), user, target, password)) + b"\n")
            for step, message in (
                (b"LINUX", "separate TLS leaf pins checked and Ubuntu inventory matched"),
                (b"REVOKED", "revoked Ubuntu token denied by real service with 401"),
                (b"WINDOWS", "Windows inventory matched and Ubuntu request was not replayed"),
                (b"RECONNECTED", "Windows response discarded after Ubuntu reconnect, token refresh and inventory verified"),
                (b"DONE", "final tablet logout cleared the session"),
            ):
                require(stream.readline(40).strip() == step, "Cross-host session check stopped at " + step.decode())
                print("PASS tablet", message, flush=True)
            finish()
        print("PASS cross-host instrumentation and private transport cleanup", flush=True)
