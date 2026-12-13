"""Disposable P2-02 inputs and independent expectations. No nginx or application invocation."""
from dataclasses import dataclass
import hashlib
import os
from pathlib import Path
import stat
import tempfile
import unittest


@dataclass(frozen=True)
class Block:
    source: str
    start: int
    end: int
    names: tuple
    listeners: tuple
    root_span: tuple
    includes: tuple


class ConfigSamples:
    """Pass a new, empty temporary directory. All input paths are synthetic."""

    def __init__(self, root):
        self.root = root.resolve()
        if any(self.root.iterdir()):
            raise ValueError("Use an empty fixture directory")
        self.primary = self.root / "实例 A"
        self.secondary = self.root / "instance-b"
        self.blocks = []
        self.edges = []
        self.write("nginx.conf", b"events {}\nhttp {\n    include conf.d/*.conf;\n    include empty/*.conf;\n}\n"
                   b"stream { server { listen 127.0.0.1:19443; proxy_pass 127.0.0.1:19444; } }\n")
        (self.primary / "empty").mkdir()
        self.write("snippets/tls.conf", b"ssl_certificate synthetic.pem;\nssl_certificate_key synthetic.key;\n"
                   b"include snippets/headers.inc;\n")
        self.write("snippets/headers.inc", b'add_header X-Example "quoted # ; { } and \\"quote\\"";\n')
        # Relative include resolution against the containing snippet would pick this decoy.
        self.write("snippets/snippets/headers.inc", b"invalid_decoy;\n")
        self.write("orphan.conf", b"server { listen 127.0.0.1:19999; }\n")
        self.write("conf.d/a.conf.bak", b"server { listen 127.0.0.1:19998; }\n")
        self.legacy = self.write("conf.d/sites.json", b'[{"name":"orphan","enabled":true}]\n')
        self.write("conf.d/a.conf", "# 中文 server { root \"www/one\"; }\r\n".encode())
        self.site("conf.d/a.conf", ("duplicate.invalid",), ("127.0.0.1:18081 ssl", "[::1]:18081 ssl"),
                  "www/one", tls=True, newline=b"\r\n")
        self.site("conf.d/a.conf", ("duplicate.invalid",), ("127.0.0.1:18082 ssl",),
                  "www/two", tls=True, newline=b"\r\n")
        self.site("conf.d/b.conf", (), ("127.0.0.1:18083",), "www/three")
        self.secondary.mkdir()
        (self.secondary / "nginx.conf").write_bytes(b"events {}\nhttp { include site.conf; }\n")
        (self.secondary / "site.conf").write_bytes(b"server { listen 127.0.0.1:18084; server_name duplicate.invalid; }\n")
        self.write("www/one/index.html", b"one")
        self.write("www/two/index.html", b"two")
        self.write("www/three/index.html", b"three")
        # Parser inputs only. No real keys, certificates or remote endpoints.
        self.write("cases/unknown.conf", b'http { server { vendor_option "literal ; # }"; } }\n')
        self.write("cases/broken.conf", b'http { server { root "unterminated; }\n')
        self.write("cases/missing.conf", b"http { include missing.conf.inc; }\n")
        self.write("cases/empty.conf", b"events {}\nhttp { include empty/*.conf; }\n")
        (self.primary / "cases/empty").mkdir()
        self.write("cases/cycle.conf", b"http { include recursive.inc; }\n")
        self.write("cases/recursive.inc", b"include cycle.conf;\n")
        self.write("cases/outside.conf", b"http { include ../outside.inc; }\n")
        self.write("outside.inc", b"server { listen 127.0.0.1:19997; }\n")
        for i in range(34):
            self.write(f"cases/depth-{i}.conf", (f"include depth-{i + 1}.conf;\n" if i < 33 else "# end\n").encode())
        self.write("cases/repeated.conf", b"include shared.inc;\n" * 2049)
        self.write("cases/shared.inc", b"# shared\n")

    def write(self, name, payload):
        path = self.primary / name
        if not path.resolve().is_relative_to(self.primary):
            raise ValueError("Outside fixture")
        path.parent.mkdir(parents=True, exist_ok=True)
        with path.open("xb") as stream:
            stream.write(payload)
        return path

    def site(self, source, names, listeners, document_root, tls=False, newline=b"\n"):
        path = self.primary / source
        start = path.stat().st_size if path.exists() else 0
        lines = ["server {", *("    listen " + item + ";" for item in listeners)]
        if names:
            lines.append("    server_name " + " ".join(names) + ";")
        if tls:
            lines.append("    include snippets/tls.conf;")
        prefix = newline.join(line.encode() for line in lines) + newline + b'    root "'
        value = document_root.encode()
        tail = b'";' + newline + br'    location ~ "^/v[0-9]{1,3}/" { return 200 "$uri"; }' + newline + b"}"
        with path.open("ab") as stream:
            stream.write(prefix + value + tail + newline)
        offset = start + len(prefix)
        self.blocks.append(Block(source, start, offset + len(value) + len(tail), names, listeners,
                                 (offset, offset + len(value)), ("snippets/tls.conf",) if tls else ()))
        if not any(block.source == source for block in self.blocks[:-1]):
            self.edges.append(("nginx.conf", "conf.d/*.conf", source))
        if tls:
            self.edges.extend([(source, "snippets/tls.conf", "snippets/tls.conf"),
                               ("snippets/tls.conf", "snippets/headers.inc", "snippets/headers.inc")])

    def snapshot(self):
        result = {}
        for path in self.root.rglob("*"):
            info = path.lstat()
            if not (stat.S_ISDIR(info.st_mode) or stat.S_ISREG(info.st_mode)):
                raise ValueError("Unexpected fixture entry")
            digest = hashlib.sha256(path.read_bytes()).digest() if stat.S_ISREG(info.st_mode) else None
            result[path.relative_to(self.root)] = (info.st_dev, info.st_ino, info.st_mode, info.st_mtime_ns, digest)
        return result

    def dependencies(self):
        # Known graph only. Never parse untrusted directives or follow their paths.
        files = ["nginx.conf", "snippets/tls.conf", "snippets/headers.inc"]
        matches = []
        for directory in ("conf.d", "empty"):
            names = sorted(p.relative_to(self.primary).as_posix() for p in (self.primary / directory).glob("*.conf"))
            matches.append((directory, tuple(names)))
            files.extend(names)
        state = {}
        for name in files:
            path = self.primary / name
            info = path.lstat()
            if not stat.S_ISREG(info.st_mode) or not path.resolve().is_relative_to(self.primary):
                raise ValueError("Unexpected dependency")
            state[name] = (info.st_dev, info.st_ino, hashlib.sha256(path.read_bytes()).digest())
        return matches, state


class ConfigurationBaseline(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix="rk-nginx-")
        self.addCleanup(temporary.cleanup)
        self.s = ConfigSamples(Path(temporary.name))

    def test_graph_inputs(self):
        s = self.s
        before = s.snapshot()
        for _ in range(2):
            matches, files = s.dependencies()
            self.assertEqual(matches, [("conf.d", ("conf.d/a.conf", "conf.d/b.conf")), ("empty", ())])
            self.assertEqual(len(files), 5)
            self.assertEqual(len(s.blocks), 3)
            self.assertEqual(s.blocks[0].names, s.blocks[1].names)
            self.assertFalse(s.blocks[2].names)
            self.assertEqual(sum(edge[2] == "snippets/headers.inc" for edge in s.edges), 2)
            self.assertFalse((s.secondary / "nginx.conf").samefile(s.primary / "nginx.conf"))
            for block in s.blocks:
                raw = (s.primary / block.source).read_bytes()[block.start:block.end]
                self.assertTrue(raw.startswith(b"server {") and raw.endswith(b"}"))
                for listener in block.listeners:
                    self.assertIn(("listen " + listener + ";").encode(), raw)
                for include in block.includes:
                    self.assertIn(("include " + include + ";").encode(), raw)
            self.assertTrue(before == s.snapshot(), "Observation changed native inputs")

    def test_membership(self):
        s = self.s
        before = s.dependencies()
        s.legacy.unlink()
        self.assertEqual(before, s.dependencies())
        s.write("conf.d/sites.json", b"invalid")
        self.assertEqual(before, s.dependencies())
        extra = s.write("conf.d/c.conf", b"server { listen 127.0.0.1:18085; }\n")
        self.assertNotEqual(before, s.dependencies())
        extra.unlink()
        self.assertEqual(before, s.dependencies())
        s.write("empty/first.conf", b"# first match\n")
        self.assertNotEqual(before, s.dependencies())

    def test_preserved_bytes_and_revision(self):
        s = self.s
        before = s.dependencies()
        first, second = s.blocks[:2]
        path = s.primary / first.source
        info = path.stat()
        original = path.read_bytes()
        start, end = first.root_span
        self.assertEqual(original[start:end], b"www/one")
        candidate = original[:start] + b"www/new" + original[end:]
        path.write_bytes(candidate)
        os.utime(path, ns=(info.st_atime_ns, info.st_mtime_ns))
        self.assertEqual(path.stat().st_mtime_ns, info.st_mtime_ns)
        self.assertEqual(path.stat().st_size, info.st_size)
        self.assertNotEqual(before, s.dependencies())
        self.assertEqual(candidate[second.start:second.end], original[second.start:second.end])
        self.assertEqual(candidate.count(b"\r\n"), original.count(b"\r\n"))
        self.assertIn(b'root "www/one";', candidate[:first.start])
        self.assertEqual(candidate[:start] + original[start:end] + candidate[end:], original)

    def test_shared_fragment_and_replacement(self):
        s = self.s
        before = s.dependencies()
        shared = s.primary / "snippets/tls.conf"
        original = shared.read_bytes()
        shared.write_bytes(original + b"# changed\n")
        self.assertNotEqual(before, s.dependencies())
        self.assertEqual([b.source for b in s.blocks if "snippets/tls.conf" in b.includes],
                         ["conf.d/a.conf", "conf.d/a.conf"])
        shared.write_bytes(original)
        self.assertEqual(before, s.dependencies())
        displaced = shared.with_suffix(".previous")
        shared.rename(displaced)
        s.write("snippets/tls.conf", original)
        self.assertFalse(displaced.samefile(shared))
        self.assertNotEqual(before, s.dependencies())

    def test_remove_one_block(self):
        s = self.s
        first, second = s.blocks[:2]
        source = s.primary / first.source
        original = source.read_bytes()
        before = s.snapshot()
        source.write_bytes(original[:first.start] + original[first.end:])
        after = s.snapshot()
        self.assertEqual([p for p in before if before[p] != after[p]], [source.relative_to(s.root)])
        remaining = source.read_bytes()
        self.assertIn(original[second.start:second.end], remaining)
        self.assertNotIn(original[first.start:first.end], remaining)
        self.assertTrue(remaining.startswith(original[:first.start]))
        self.assertEqual(remaining[:first.start] + original[first.start:first.end] + remaining[first.start:], original)

    def test_budget_and_boundary_inputs(self):
        cases = self.s.primary / "cases"
        self.assertEqual(len(list(cases.glob("depth-*.conf"))), 34)
        self.assertEqual((cases / "repeated.conf").read_bytes().count(b"include shared.inc;"), 2049)
        self.assertFalse((cases / "missing.conf.inc").exists())
        self.assertFalse(any((cases / "empty").glob("*.conf")))
        self.assertFalse((cases / "../outside.inc").resolve().is_relative_to(cases))


if __name__ == "__main__":
    unittest.main()
