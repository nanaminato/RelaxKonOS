"""Guard profile and Linux supervisor tests. No rules or host services are modified."""
import contextlib
import importlib.util
import io
import os
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from types import SimpleNamespace
import unittest
from unittest.mock import patch
import uuid

SCRIPT = Path(__file__).resolve().parents[2] / "RelaxKonOS.PrivilegedHelper/ufw_guard.py"
spec = importlib.util.spec_from_file_location("ufw_guard", SCRIPT)
guard = importlib.util.module_from_spec(spec)
spec.loader.exec_module(guard)


class RejectTests(unittest.TestCase):
    target = SimpleNamespace(source="192.0.2.2", port=18185)
    line = "-A ufw-user-input -s 192.0.2.2/32 -p tcp -m tcp --dport 18185 -j REJECT --reject-with tcp-reset"

    def test_only_one_exact_counter(self):
        row = "[17:1020] " + self.line + "\n"
        self.assertEqual(guard.kernel(self.target, "reject"), self.line)
        with patch.object(guard.subprocess, "check_output", return_value=row) as read:
            self.assertEqual(guard.reject_packets(self.target), 17)
            read.assert_called_once_with(["/usr/sbin/iptables-save", "-c", "-t", "filter"], text=True, timeout=1)
            for invalid in (row + row, row.replace("tcp-reset", "icmp-port-unreachable"),
                            row.replace("17:", "-1:"), row.replace("18185", "18186"), ""):
                read.return_value = invalid
                with self.assertRaises(ValueError):
                    guard.reject_packets(self.target)

    def test_rejection_requires_counter_and_independent_probes(self):
        def challenge(action, outcome, hits, management="open"):
            reply = guard.encode(["nonce", ["open", "timeout", management, outcome]])
            with patch.object(guard, "exchange"), patch.object(guard.secrets, "token_hex", return_value="nonce"), \
                    patch.object(guard.signal, "alarm", create=True), \
                    patch.object(sys, "stdin", SimpleNamespace(buffer=io.BytesIO(reply))), \
                    patch.object(guard, "reject_packets", side_effect=[10, hits]):
                return all(guard.challenge(self.target, action).values())

        self.assertTrue(challenge("reject", "refused", 11))
        for hits in (0, 10, 12):
            self.assertFalse(challenge("reject", "refused", hits))
        for outcome in ("error", "timeout", "open"):
            self.assertFalse(challenge("reject", outcome, 11))
        self.assertFalse(challenge("reject", "refused", 11, management="refused"))
        self.assertFalse(challenge("deny", "refused", 11))
        self.assertTrue(challenge("deny", "timeout", 10))

    def test_default_reject_counter_is_direction_specific(self):
        for direction, chain in (("incoming", "input"), ("outgoing", "output")):
            row = f"[1:60] -A ufw-reject-{chain} -j REJECT --reject-with icmp-port-unreachable\n"
            target = SimpleNamespace(direction=direction)
            with patch.object(guard.subprocess, "check_output", return_value=row) as read:
                self.assertEqual(guard.reject_packets(target), 1)
                for bad in (row + row, row.replace("icmp-", "icmp6-"), row.replace("ufw-reject", "ufw-skip-to-policy"),
                            row.replace(chain, "forward"), self.line):
                    read.return_value = bad
                    with self.assertRaises(ValueError):
                        guard.reject_packets(target)

    def test_default_policy_requires_consistent_jumps_and_builtin(self):
        for prefix, protocol in (("ufw", "icmp"), ("ufw6", "icmp6")):
            lines = []
            for chain in ("input", "output", "forward"):
                name = chain.upper()
                lines.append(f"-P {name} DROP")
                for stage in ("before-logging", "before", "after", "after-logging", "reject", "track"):
                    lines.append(f"-A {name} -j {prefix}-{stage}-{chain}")
                for key, rules in guard.generated(prefix, chain, "reject" if chain == "input" else "deny").items():
                    lines.append(f"-N {key}")
                    lines.extend(f"-A {key} {rule}" for rule in rules)
            table = "\n".join(lines)
            self.assertIn(f"-A {prefix}-reject-input -j REJECT --reject-with {protocol}-port-unreachable", table)
            with patch.object(guard.subprocess, "check_output", return_value=table) as read:
                policies, _ = guard.filter_state("tool", prefix)
                self.assertEqual(policies, dict(INPUT="REJECT", OUTPUT="DROP", FORWARD="DROP"))
                for bad in (table.replace("INPUT DROP", "INPUT ACCEPT"), table.replace(protocol + "-", "tcp-"),
                            table.replace(guard.reject_jump(prefix), "-j DROP", 1)):
                    read.return_value = bad
                    with self.assertRaises(ValueError):
                        guard.filter_state("tool", prefix)
            with patch.object(guard.subprocess, "run") as load:
                guard.replace_filter("tool", prefix, "input", "deny", "reject")
                body = load.call_args.kwargs["input"]
                self.assertIn(":INPUT DROP [0:0]", body)
                self.assertEqual(body.count(guard.reject_jump(prefix)), 2)

    def test_default_policy_rejects_absent(self):
        for role in ("defaults-guard", "defaults-peer"):
            with patch.object(sys, "argv", ["ufw_guard.py", role, "192.0.2.2", "192.0.2.1", "18181",
                                            "18182", "18183", "18185", "absent", "reject", "incoming", "allow"]), \
                    self.assertRaises(ValueError):
                guard.main()


@unittest.skipUnless(sys.platform == "linux", "Linux guard process required")
class SupervisorTests(unittest.TestCase):
    def setUp(self):
        stack = contextlib.ExitStack()
        self.addCleanup(stack.close)
        root = Path(stack.enter_context(TemporaryDirectory()))
        stack.enter_context(patch.object(guard, "STORE", root))
        # Treat the test user's private directory and private receipts as
        # root-owned. Keep actual inode, mode, link count, bytes and timestamps.
        class TestOS:
            def __getattr__(self, key):
                return getattr(os, key)

            def fstat(self, fd):
                info = os.fstat(fd)
                return SimpleNamespace(**{k: getattr(info, k) for k in
                    ("st_dev", "st_ino", "st_size", "st_mode", "st_nlink", "st_ctime_ns")}, st_uid=0)
        stack.enter_context(patch.object(guard, "os", TestOS()))
        stack.enter_context(patch.object(guard, "safe_dir", lambda p: self.assertEqual(p, root)))
        self.lease = stack.enter_context((root / "active").open("w"))
        self.actor = guard.Guard(SimpleNamespace(before="allow", after="absent"), self.lease)
        self.actor.row = 0
        self.before = dict(rows=["allowed", "management"], references="original")
        self.after = dict(rows=["allowed"], references="original")
        self.actor.proposal = dict(native=guard.digest(self.before), expected=guard.digest(self.after), recovery="review")
        self.path = root / str(uuid.uuid4())
        self.pending = dict(operationId=self.path.name, outcome="Unknown", nativeRevision="",
                            profile=self.actor.profile, recoveryRevision="review")
        self.stamp = guard.save(self.path, self.pending)
        self.written = root / "written"
        stack.enter_context(patch.object(guard, "locked", contextlib.nullcontext))
        stack.enter_context(patch.object(guard, "rule", lambda *args: SimpleNamespace(
            set_position=lambda position: self.assertEqual(1, position))))
        # A second write would fail. A different predicted state must fail
        # before this method is called.
        def mutate(_):
            self.written.touch(exist_ok=False)
        backend = SimpleNamespace(set_rule=mutate)

        def snapshot(_):
            current, action = (self.before, "allow") if self.written.exists() else (self.after, "absent")
            return backend, current, action, None, None
        stack.enter_context(patch.object(guard, "snapshot", snapshot))

    def arm(self, channel):
        channel.sendall(b"W")
        self.assertEqual(b"+", channel.recv(1))

    def test_fork_failure_is_rejected_before_dispatch(self):
        self.path.unlink()
        request = dict(id=self.path.name, phase="apply", recovery="review", deadline=1)
        with patch.object(guard, "challenge", return_value={"ready": True}), patch.object(
                guard.os, "fork", side_effect=OSError()):
            result = self.actor.handle(request)
        self.assertEqual(result["outcome"], "Rejected")
        self.assertEqual(result, guard.read_receipt(self.path))
        self.assertFalse(self.actor.dispatched)
        self.assertFalse(self.written.exists())

    def test_unarmed_exit_cannot_mutate(self):
        with self.actor.supervise(self.path, self.pending, self.stamp):
            pass
        self.assertFalse(self.written.exists())

    def test_confirmed_exit_preserves_edit(self):
        with self.actor.supervise(self.path, self.pending, self.stamp) as channel:
            self.arm(channel)
            channel.sendall(b"D")
        self.assertFalse(self.written.exists())

    def test_channel_loss_restores_once(self):
        with self.actor.supervise(self.path, self.pending, self.stamp) as channel:
            self.arm(channel)
        self.assertTrue(self.written.exists())
        self.assertEqual(guard.read_receipt(self.path), dict(self.pending, outcome="Restored",
                                                          nativeRevision=guard.digest(self.before)))

    def test_saved_confirmation_wins_if_console_exits_before_disarming(self):
        applied = dict(self.pending, outcome="Applied", nativeRevision=guard.digest(self.after))
        with self.assertRaises(ValueError):
            with self.actor.supervise(self.path, self.pending, self.stamp) as channel:
                self.arm(channel)
                guard.save(self.path, applied)
        self.assertFalse(self.written.exists())
        self.assertEqual(guard.read_receipt(self.path), applied)

    def test_unexpected_readback_never_confirms_restoration(self):
        self.before["rows"].append("unreviewed")
        with self.assertRaises(ValueError):
            with self.actor.supervise(self.path, self.pending, self.stamp) as channel:
                self.arm(channel)
        self.assertTrue(self.written.exists())
        self.assertEqual(guard.read_receipt(self.path), self.pending)

    def test_replaced_or_changed_receipt_blocks(self):
        for replacement in ("same-bytes", "changed", "link", "hardlink", "permissions"):
            with self.subTest(replacement=replacement):
                self.stamp = guard.save(self.path, self.pending)
                with self.assertRaises(ValueError):
                    with self.actor.supervise(self.path, self.pending, self.stamp) as channel:
                        self.arm(channel)
                        if replacement == "same-bytes":
                            guard.save(self.path, self.pending)
                        elif replacement == "changed":
                            self.path.write_bytes(guard.encode(dict(self.pending, outcome="Applied")))
                        elif replacement == "permissions":
                            self.path.chmod(0o644)
                        elif replacement == "hardlink":
                            os.link(self.path, self.path.with_suffix(".copy"))
                        else:
                            self.path.rename(self.path.with_suffix(".orig"))
                            self.path.symlink_to(self.path.with_suffix(".orig"))
                self.assertFalse(self.written.exists())

    def test_rule_and_installation_drift_block_rollback(self):
        for field in ("rows", "references"):
            with self.subTest(field=field):
                original = self.after[field]
                self.after[field] = "changed"
                with self.assertRaises(ValueError):
                    with self.actor.supervise(self.path, self.pending, self.stamp) as channel:
                        self.arm(channel)
                self.assertFalse(self.written.exists())
                self.assertEqual(guard.read_receipt(self.path), self.pending)
                self.after[field] = original

    def defaults_guard(self):
        actor = guard.DefaultsGuard(SimpleNamespace(before="deny", after="allow", direction="incoming"), self.lease)
        actor.steps = [(guard.digest(i + 1), (name, 0o644, i, i + 1)) for i, name in enumerate(guard.POLICY_FILES)]
        actor.steps.extend((guard.digest(i + 1), (command, prefix, "input"))
                           for i, (command, prefix) in enumerate(guard.FAMILIES, 3))
        actor.proposal = dict(native=guard.digest(0), expected=guard.digest(5), recovery="review")
        self.pending["profile"] = actor.profile
        self.stamp = guard.save(self.path, self.pending)
        return actor

    def test_defaults_supervisor_reverses_only_the_exact_prefix(self):
        for interrupted in range(6):
            with self.subTest(interrupted=interrupted):
                actor = self.defaults_guard()
                current = interrupted

                def file_step(name, mode, old):
                    nonlocal current
                    self.assertEqual(name, guard.POLICY_FILES[current - 1])
                    self.assertEqual(old, current - 1)
                    current = old

                def filter_step(command, prefix, chain, before, after):
                    nonlocal current
                    self.assertEqual((command, prefix), guard.FAMILIES[current - 4])
                    self.assertEqual((chain, before, after), ("input", "allow", "deny"))
                    current -= 1

                with patch.object(guard, "defaults_state", lambda: current), \
                        patch.object(guard, "replace_file", file_step), patch.object(guard, "replace_filter", filter_step):
                    actor.rollback_if_pending(self.path, self.pending, self.stamp)
                self.assertEqual(current, 0)
                self.assertEqual(guard.read_receipt(self.path)["outcome"], "Restored")

    def test_defaults_drift_or_late_partial_state_cannot_authorize_restore(self):
        actor = self.defaults_guard()
        for state, checkpoint in [("unrelated", self.stamp), (3, None)]:
            with patch.object(guard, "defaults_state", return_value=state), \
                    patch.object(guard, "replace_file") as file_step, patch.object(guard, "replace_filter") as filter_step:
                with self.assertRaises(ValueError):
                    actor.change(True, self.path, self.pending, checkpoint)
                file_step.assert_not_called()
                filter_step.assert_not_called()

    def test_defaults_direction_and_logging_must_be_exact(self):
        row = f"-A ufw-after-logging-input {guard.LOG} {guard.LIMIT}\n"
        forward = row.replace("-input", "-forward")
        header = "### LOGGING ###\n"
        for bad in [row * 2 + forward, forward + row, forward, row + forward + row]:
            with self.assertRaises(ValueError):
                guard.policy_file(1, header + bad, "input", "deny", "allow")
        for actor, phase in [(self.defaults_guard(), "inspect"), (self.actor, "inspect-defaults")]:
            with self.assertRaises(KeyError):
                actor.handle(dict(phase=phase))

    def test_incorrect_receipt_cannot_be_read_by_another_operation(self):
        guard.save(self.path, dict(self.pending, operationId=str(uuid.uuid4())))
        with self.assertRaises(ValueError):
            self.actor.handle(dict(id=self.path.name, phase="receipt", recovery="review"))


if __name__ == "__main__":
    unittest.main()
