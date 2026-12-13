"""Verify native WebView navigation in the official Windows Browser package."""

import argparse
import os
import subprocess
import tempfile
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from threading import Thread


def run(runner, package, shells=None):
    completed = []

    class Page(BaseHTTPRequestHandler):
        def do_GET(self):
            if self.path == "/":
                content = b"<script>location.replace('/complete')</script>"
            elif self.path == "/complete":
                completed.append(self.path)
                content = b"<title>RelaxKonOS native browser acceptance</title><style>body{background:#00ff00}</style>"
            else:
                self.send_error(404)
                return
            self.send_response(200)
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.send_header("Content-Length", str(len(content)))
            self.end_headers()
            self.wfile.write(content)

    with (ThreadingHTTPServer(("127.0.0.1", 0), Page) as server,
          tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as profile):
        worker = Thread(target=server.serve_forever)
        worker.start()
        try:
            address = f"http://127.0.0.1:{server.server_port}/"
            options = (["--native-browser-shells", address, shells] if shells
                       else ["--official-browser-native", package, address])
            result = subprocess.run(
                [os.path.abspath(runner), *options],
                env=dict(os.environ, WEBVIEW2_USER_DATA_FOLDER=profile),
                timeout=105 if shells else 60,
            )
            expected = 4 if shells else 1
            if result.returncode == 0 and len(completed) != expected:
                raise RuntimeError(f"Expected {expected} page loads, observed {len(completed)}")
            return result.returncode
        finally:
            server.shutdown()
            worker.join()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("runner", help="Windows Release test executable with its embedded application manifest")
    parser.add_argument("package", nargs="?")
    parser.add_argument("--shells", choices=["light", "dark"])
    args = parser.parse_args()
    if bool(args.package) == bool(args.shells):
        parser.error("Supply either a browser package or --shells light|dark")
    raise SystemExit(run(args.runner, args.package, args.shells))
