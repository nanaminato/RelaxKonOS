"""P2-01 native Git fixture. No application calls, real repositories or network remotes."""
import hashlib
import os
from pathlib import Path
import stat
import subprocess
import tempfile
import unittest


class NativeSamples:
    """All paths, identity facts and file contents stay in the disposable fixture."""

    def __init__(self, root):
        self.root = root.resolve()
        self.home = self.directory("home")
        self.env = {k: v for k, v in os.environ.items() if not k.upper().startswith("GIT_")}
        self.env.update(HOME=str(self.home), USERPROFILE=str(self.home), XDG_CONFIG_HOME=str(self.home),
                        GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL=os.devnull, GIT_TERMINAL_PROMPT="0",
                        GIT_ALLOW_PROTOCOL="file", GIT_CEILING_DIRECTORIES=str(self.root),
                        GIT_AUTHOR_DATE="2020-01-01T00:00:00Z", GIT_COMMITTER_DATE="2020-01-01T00:00:00Z",
                        GIT_AUTHOR_NAME="Fixture", GIT_COMMITTER_NAME="Fixture",
                        GIT_AUTHOR_EMAIL="fixture@example.invalid", GIT_COMMITTER_EMAIL="fixture@example.invalid",
                        LC_ALL="C")
        self.plain = self.directory("plain")
        self.unborn = self.init("unborn")
        self.main = self.init("主 工作树")
        self.folder = self.main / "中文 folder"
        self.folder.mkdir()
        (self.folder / "empty.txt").write_bytes(b"")
        (self.main / "bom.txt").write_bytes(b"\xef\xbb\xbfline\r\n")
        (self.main / "stage.txt").write_bytes(b"initial\n")
        (self.main / "merge.txt").write_bytes(b"base\n")
        self.commit(self.main, "initial")
        self.first = self.read(self.main, "rev-parse", "HEAD")
        self.remote = self.root / "local.git"
        self.git(self.root, "clone", "--bare", "--no-hardlinks", str(self.main), str(self.remote))
        self.git(self.main, "remote", "add", "origin", str(self.remote))
        self.git(self.main, "submodule", "add", "--", str(self.remote), "module")
        self.module = self.main / "module"
        (self.main / "merge.txt").write_bytes(b"main\n")
        self.commit(self.main, "second")
        self.second = self.read(self.main, "rev-parse", "HEAD")
        self.linked = self.root / "linked"
        self.detached = self.root / "detached"
        self.git(self.main, "worktree", "add", "-b", "topic", str(self.linked), self.first)
        self.git(self.main, "worktree", "add", "--detach", str(self.detached), self.second)
        (self.linked / "merge.txt").write_bytes(b"topic\n")
        self.commit(self.linked, "topic")
        self.topic = self.read(self.linked, "rev-parse", "HEAD")
        self.git(self.linked, "merge", "--no-edit", "main", code=1)
        (self.main / "stage.txt").write_bytes(b"staged\n")
        self.git(self.main, "add", "--", "stage.txt")
        (self.main / "bom.txt").write_bytes(b"\xef\xbb\xbfchanged\r\n")
        self.nested = self.init(self.main / "nested")
        self.commit(self.nested, "nested")
        self.external = self.directory("external")
        self.metadata = self.root / "outside.git"
        self.git(self.external, "init", "-b", "main", "--separate-git-dir", str(self.metadata))
        self.commit(self.external, "external")
        self.broken = self.init("broken")
        (self.broken / ".git" / "config").write_bytes(b"[broken\n")

    def directory(self, name):
        path = self.root / name
        path.mkdir()
        return path

    def init(self, name):
        path = self.directory(name)
        self.git(path, "init", "-b", "main")
        return path

    def git(self, path, *args, code=0):
        if not path.resolve().is_relative_to(self.root):
            raise ValueError("Outside fixture")
        result = subprocess.run(["git", "-c", "core.autocrlf=false", "-c", "core.fsmonitor=false",
                                 "-c", "core.hooksPath=" + os.devnull, *args],
                                cwd=path, env=self.env, stdin=subprocess.DEVNULL, capture_output=True, timeout=30)
        if result.returncode != code:
            raise AssertionError(f"Unexpected Git exit {result.returncode} for {args[0]}")
        return result.stdout.decode("utf-8").rstrip("\n")

    def commit(self, path, message):
        self.git(path, "add", "--all")
        self.git(path, "commit", "--allow-empty", "-m", message)

    def read(self, path, *args, code=0):
        return self.git(path, "--no-optional-locks", *args, code=code)

    def snapshot(self):
        # Omit access time, which a read itself can change. Include directories and all Git internals.
        result = {}
        for path in self.root.rglob("*"):
            info = path.lstat()
            if not (stat.S_ISDIR(info.st_mode) or stat.S_ISREG(info.st_mode)):
                raise ValueError("Unexpected entry type")
            digest = hashlib.sha256(path.read_bytes()).digest() if path.is_file() else None
            result[path.relative_to(self.root)] = (info.st_dev, info.st_ino, info.st_mode, info.st_size,
                                                   info.st_mtime_ns, digest)
        return result


class NativeBaseline(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        temp = tempfile.TemporaryDirectory(prefix="rk-git-")
        cls.addClassCleanup(temp.cleanup)
        cls.samples = NativeSamples(Path(temp.name))

    def test_native_read_window(self):
        s = self.samples
        before = s.snapshot()
        self.assertTrue(before == s.snapshot(), "Control window changed")
        for _ in range(2):
            for directory, root, head in ((s.folder, s.main, s.second), (s.linked, s.linked, s.topic),
                                          (s.detached, s.detached, s.second), (s.module, s.module, s.first),
                                          (s.nested, s.nested, None), (s.external, s.external, None)):
                top = s.read(directory, "rev-parse", "--show-toplevel")
                self.assertTrue(Path(top).samefile(root), "Incorrect worktree root")
                if head:
                    self.assertTrue(s.read(directory, "rev-parse", "HEAD") == head, "Incorrect HEAD")
                s.read(directory, "log", "-2", "--format=%H")
                s.read(directory, "status", "--porcelain=v1", "--untracked-files=no")
            self.assertTrue(before == s.snapshot(), "Read-only Git commands changed a fixture")

    def test_shared_identity(self):
        s = self.samples
        def resolve(root, option):
            return Path(s.read(root, "rev-parse", "--path-format=absolute", option)).resolve()
        for option in ("--git-dir", "--git-common-dir"):
            paths = [resolve(root, option) for root in (s.main, s.linked, s.detached)]
            self.assertEqual(len(set(paths)), 1 if option == "--git-common-dir" else 3)
        self.assertTrue(resolve(s.external, "--git-dir").samefile(s.metadata))
        self.assertTrue(resolve(s.module, "--git-dir").is_relative_to(s.main / ".git" / "modules"))
        self.assertEqual(s.read(s.main, "rev-list", "--count", "HEAD"), "2")
        self.assertEqual(s.read(s.main, "diff", "--cached", "--name-only"), "stage.txt")
        self.assertEqual(s.read(s.main, "diff", "--name-only"), "bom.txt")
        stages = s.read(s.linked, "ls-files", "--unmerged").splitlines()
        self.assertEqual([row.split()[2] for row in stages], ["1", "2", "3"])

    def test_distinct_states(self):
        s = self.samples
        before = s.snapshot()
        self.assertEqual(s.read(s.remote, "rev-parse", "--is-bare-repository"), "true")
        self.assertEqual(s.read(s.unborn, "symbolic-ref", "HEAD"), "refs/heads/main")
        s.read(s.unborn, "rev-parse", "--verify", "--quiet", "HEAD", code=1)
        s.read(s.detached, "symbolic-ref", "--quiet", "HEAD", code=1)
        s.read(s.plain, "rev-parse", "--show-toplevel", code=128)
        s.read(s.broken, "rev-parse", "--show-toplevel", code=128)
        self.assertTrue(before == s.snapshot(), "Classification changed a fixture")

    def test_existing_index_lock(self):
        s = self.samples
        lock = s.main / ".git" / "index.lock"
        with lock.open("xb") as stream:
            stream.write(b"fixture owner")
        before = s.snapshot()
        try:
            s.read(s.main, "status", "--porcelain=v1", "--untracked-files=no")
            self.assertTrue(before == s.snapshot(), "Read changed an existing index lock")
        finally:
            if lock.read_bytes() == b"fixture owner":
                lock.unlink()

    def test_native_revision_changes(self):
        s = self.samples
        # Isolate these mutations from the baseline worktrees, including their shared refs.
        target = s.root / "changes"
        s.git(s.root, "clone", "--no-hardlinks", str(s.main), str(target))
        head = s.read(target, "rev-parse", "HEAD")
        s.git(target, "switch", "-c", "same-tip")
        self.assertTrue(head == s.read(target, "rev-parse", "HEAD"))
        self.assertEqual(s.read(target, "symbolic-ref", "HEAD"), "refs/heads/same-tip")
        original = (target / ".git" / "index").read_bytes()
        (target / "stage.txt").write_bytes(b"external change")
        s.git(target, "add", "--", "stage.txt")
        self.assertTrue(original != (target / ".git" / "index").read_bytes())
        self.assertTrue(head == s.read(target, "rev-parse", "HEAD"))
        s.commit(target, "external")
        s.git(target, "merge", "--no-edit", "origin/topic", code=1)
        conflicted = s.read(target, "rev-parse", "HEAD")
        self.assertEqual(len(s.read(target, "ls-files", "--unmerged").splitlines()), 3)
        (target / "merge.txt").write_bytes(b"resolved")
        s.git(target, "add", "--", "merge.txt")
        self.assertEqual(s.read(target, "ls-files", "--unmerged"), "")
        self.assertTrue(conflicted == s.read(target, "rev-parse", "HEAD"))
        config = (target / ".git" / "config").read_bytes()
        s.git(target, "remote", "set-url", "origin", str(s.remote))
        self.assertTrue(config != (target / ".git" / "config").read_bytes())
        self.assertTrue(conflicted == s.read(target, "rev-parse", "HEAD"))

    def test_same_path_replacement(self):
        s = self.samples
        path = s.init("replace")
        s.commit(path, "same")
        old = s.read(path, "rev-parse", "HEAD")
        previous = s.root / "previous"
        path.rename(previous)
        s.init("replace")
        s.commit(path, "same")
        self.assertTrue(old == s.read(path, "rev-parse", "HEAD"), "Replacement must have an identical HEAD")
        self.assertFalse(previous.samefile(path))
        self.assertFalse((previous / ".git").samefile(path / ".git"))


if __name__ == "__main__":
    unittest.main()
