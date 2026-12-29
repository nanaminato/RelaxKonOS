"""Exercise just the selection prefix. No service discovery or uninstall commands run."""
from pathlib import Path
import subprocess
import sys


def main():
    source = (Path(__file__).resolve().parents[2] / "deployment/bootstrap/uninstall-relaxkonos.sh").read_text(encoding="utf-8")
    prefix, marker, _ = source.partition("pending_selection=$business_selection")
    assert marker and "business_csv=" in prefix
    parser = prefix + 'printf "%s\\n%s\\n" "$business_selection" "$business_csv"\n'
    key = "a" * 32
    grant = f"inc-{key}-" + "b" * 64
    cert = f"crt-{key}-" + "c" * 64
    flag = "--inbound-authorization"

    def parse(*args):
        return subprocess.run([sys.argv[1] if len(sys.argv) > 1 else "bash", "-s", "--", *args],
                              input=parser, capture_output=True, text=True, timeout=10)

    valid = parse(flag, grant, "--certificate-authorization", cert)
    assert valid.returncode == 0, valid.stderr
    assert valid.stdout.splitlines() == [cert + "," + grant, f"certificates.leaves.{key},proxy.inbound.{key}"]
    principal = f"inp-{key}-" + "d" * 64
    ordered = ["bkm-" + "a" * 64, "hst-" + "b" * 64] + [
        f"{kind}-{key}-" + "b" * 64 for kind in ("sub", "prf", "tpf", "tdf", "bdf", "cps", "crt", "inp")]
    combined = parse(flag, ordered[9], "--certificate-authorization", ordered[8],
                     "--compose-authorizations", ordered[7], "--backup-authorization", ordered[6],
                     "--tunnel-authorizations", ",".join(ordered[4:6]), "--proxy-authorizations", ",".join(ordered[2:4]),
                     "--history-authorization", ordered[1], "--bookmark-authorization", ordered[0])
    assert combined.returncode == 0 and combined.stdout.splitlines()[0] == ",".join(ordered)
    sources = [f"cps-{i:032x}-" + "a" * 64 for i in range(16)]
    option = "--compose-authorizations"
    batch = parse(option, ",".join(sources))
    assert batch.returncode == 0 and batch.stdout.splitlines() == [
        ",".join(sources), ",".join("docker.compose-sources." + s[4:36] for s in sources)]
    for bad in (sources[0] + ",", sources[0] + "," + sources[0][:37] + "b" * 64,
                ",".join(sources + ["cps-" + key + "-" + "c"*64])):
        assert parse(option, bad).returncode == 64
    assert parse(option, ",".join(sources), "--backup-authorization", ordered[6]).returncode == 64
    print("PASS Linux Compose batch order, duplicate project and shared limit")
    print("PASS Linux canonical selection across all business categories with caller order within each batch")
    selected = parse(flag, principal)
    assert selected.returncode == 0 and selected.stdout.splitlines() == [principal, f"proxy.principals.{key}"]
    for options in [(flag, grant), ("--remove-data",), ("--resume-plan", "uplan-" + key)]:
        assert parse(flag, principal, *options).returncode == 64
    subscription = f"ins-{key}-" + "e" * 64
    selected = parse(flag, subscription, "--certificate-authorization", cert)
    assert selected.returncode == 0 and selected.stdout.splitlines() == [
        cert + "," + subscription, f"certificates.leaves.{key},proxy.inbound-subscriptions.{key}"]
    for options in [(flag, principal), (flag, grant), ("--remove-data",), ("--resume-plan", "uplan-" + key)]:
        assert parse(flag, subscription, *options).returncode == 64
    assert parse("--proxy-authorizations", subscription).returncode == 64
    print("PASS Linux revoked subscription selection, cross-kind rejection and retention rules")
    draft = f"ind-{key}-" + "e" * 64
    selected = parse(flag, draft, "--certificate-authorization", cert)
    assert selected.returncode == 0 and selected.stdout.splitlines() == [
        cert + "," + draft, f"certificates.leaves.{key},proxy.inbound-drafts.{key}"]
    for options in [(flag, subscription), (flag, principal), (flag, grant), ("--remove-data",), ("--resume-plan", "uplan-" + key)]:
        assert parse(flag, draft, *options).returncode == 64
    assert parse("--proxy-authorizations", draft).returncode == 64
    print("PASS Linux disabled draft selection, cross-kind rejection and retention rules")
    retirement = f"inr-{key}-" + "b" * 64
    selected = parse(flag, retirement, "--certificate-authorization", cert)
    assert selected.returncode == 0 and selected.stdout.splitlines() == [
        cert + "," + retirement, f"certificates.leaves.{key},proxy.inbound-retirement.{key}"]
    for options in [(flag, draft), ("--remove-data",), ("--resume-plan", "uplan-" + key)]:
        assert parse(flag, retirement, *options).returncode == 64
    assert parse("--proxy-authorizations", retirement).returncode == 64
    print("PASS Linux empty inbound retirement selection, ordering and retention rules")
    profiles = ",".join(f"prf-{i:032x}-" + "b" * 64 for i in range(16))
    for options in [(flag, grant), ("--remove-data",), ("--resume-plan", "uplan-" + key),
                    ("--proxy-authorizations", profiles)]:
        assert parse(flag, grant, *options).returncode == 64
    for malformed in [retirement.upper(), retirement[:-1], draft.upper(), draft[:-1], subscription.upper(), subscription[:-1], principal.upper(), principal[:-1], grant.upper(), grant + "," + grant, cert, grant[:-1]]:
        assert parse(flag, malformed).returncode == 64
    print("PASS Linux inbound principal and credential selection, order, grammar, duplicate, shared limit and retention rules.")


if __name__ == "__main__":
    main()
