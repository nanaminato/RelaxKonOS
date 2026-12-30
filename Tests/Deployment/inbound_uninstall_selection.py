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

    valid = parse(flag, grant, "--certificate-authorizations", cert)
    assert valid.returncode == 0, valid.stderr
    assert valid.stdout.splitlines() == [cert + "," + grant, f"certificates.leaves.{key},proxy.inbound.{key}"]
    leaves = [f"crt-{index:032x}-" + "b" * 64 for index in range(16, 0, -1)]
    batch = ",".join(leaves)
    approved = parse("--certificate-authorizations", batch)
    assert approved.returncode == 0
    assert approved.stdout.splitlines() == [batch, ",".join("certificates.leaves." + leaf[4:36] for leaf in leaves)]
    for bad in (batch + "," + cert, cert + "," + cert[:-1] + "e", cert + ",", cert.upper()):
        assert parse("--certificate-authorizations", bad).returncode == 64
    assert parse("--certificate-authorizations", batch, flag, grant).returncode == 64
    print("PASS Linux ordered certificate selection, duplicate record, malformed list and shared limit")
    git = "--git-authorizations"
    pair = f"gcr-{key}-" + "a" * 64 + f",ghr-{key}-" + "b" * 64
    combined = parse(flag, grant, git, pair)
    assert combined.returncode == 0 and combined.stdout.splitlines() == [
        pair + "," + grant, f"git.credentials.{key},git.history.{key},proxy.inbound.{key}"]
    for invalid in [(git, grant), (git, pair.upper()), (git, pair, git, pair), (git, pair, "--remove-data"),
                    (git, pair, "--resume-plan", "uplan-" + key), (git, pair, "--certificate-authorizations", batch),
                    (git, pair + f",ghr-{key}-" + "a" * 64)]:
        assert parse(*invalid).returncode == 64
    print("PASS Linux Git retain-only selection, order, invalid IDs, duplicate, retry and shared limit")
    nginx = f"ngx-{key}-" + "a" * 64
    retained = "--nginx-retention-authorization"
    final = parse(retained, nginx, flag, grant)
    assert final.returncode == 0 and final.stdout.splitlines() == [
        grant + "," + nginx, f"proxy.inbound.{key},webserver.nginx-retained.{key}"]
    for invalid in [(retained, grant), (flag, nginx), (retained, nginx.upper()),
                    (retained, nginx, retained, nginx), (retained, nginx, "--remove-data"),
                    (retained, nginx, "--resume-plan", "uplan-" + key),
                    (retained, nginx, "--certificate-authorizations", batch)]:
        assert parse(*invalid).returncode == 64
    print("PASS Linux retained Nginx selection is last, retain-only and bound to the shared limit")
    principal = f"inp-{key}-" + "d" * 64
    ordered = ["bkm-" + "a" * 64, "hst-" + "b" * 64] + [
        f"{kind}-{key}-" + "b" * 64 for kind in ("sub", "prf", "tpf", "tdf", "bdf", "cps", "crt", "inp")]
    combined = parse(flag, ordered[9], "--certificate-authorizations", ordered[8],
                     "--compose-authorizations", ordered[7], "--backup-authorizations", ordered[6],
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
    assert parse(option, ",".join(sources), "--backup-authorizations", ordered[6]).returncode == 64
    print("PASS Linux Compose batch order, duplicate project and shared limit")
    backups = [f"bdf-{i:032x}-" + "b" * 64 for i in range(16, 0, -1)]
    option = "--backup-authorizations"
    batch = parse(option, ",".join(backups))
    assert batch.returncode == 0 and batch.stdout.splitlines() == [
        ",".join(backups), ",".join("application-deployments.definition-backup." + s[4:36] for s in backups)]
    for bad in (backups[0] + ",", backups[0] + "," + backups[0][:37] + "c" * 64, ",".join(backups + [ordered[6]])):
        assert parse(option, bad).returncode == 64
    assert parse(option, ",".join(backups), "--compose-authorizations", sources[0]).returncode == 64
    assert parse(option, backups[0], "--remove-data").returncode == 64
    assert parse(option, backups[0], "--resume-plan", "uplan-" + key).returncode == 64
    print("PASS Linux backup batch order, duplicate backup, retain only and shared limit")
    advance = source.split("pending_selection=$business_selection", 1)[1].split("IFS=, read -ra requested_components", 1)[0]
    inspect = prefix + 'pending_selection=$business_selection\n' + advance + """
for target in "${business_targets[@]}"; do
  echo "$pending_selection"
  if [[ $target == browser.bookmarks ]]; then target=bookmarks; fi
  advance_business_preflight "$target"
  [[ $last_business == "$target" ]] || exit 1
done
echo "$pending_selection"
"""
    progression = prefix + 'pending_selection=$business_selection\n' + advance + """
for step in freeze independence "${business_targets[@]}" guardian programs; do
  last_business=
  advance_business_preflight "$step"
  echo "$last_business/$pending_selection"
done
"""
    result = subprocess.run([sys.argv[1] if len(sys.argv) > 1 else "bash", "-s", "--",
                             retained, nginx, flag, grant], input=progression, capture_output=True, text=True, timeout=10)
    assert result.returncode == 0 and result.stdout.splitlines() == [
        "/" + grant + "," + nginx, "/" + grant + "," + nginx, f"proxy.inbound.{key}/" + nginx,
        f"webserver.nginx-retained.{key}/none", "/none", "/none"]
    print("PASS Linux consumed Nginx authorization excluded from Guardian and program preflight")
    for later in ([], ["--compose-authorizations", sources[0]]):
        result = subprocess.run([sys.argv[1] if len(sys.argv) > 1 else "bash", "-s", "--",
                                 "--bookmark-authorization", ordered[0], option, ",".join(backups[:3]), *later],
                                input=inspect, capture_output=True, text=True, timeout=10)
        suffix = [sources[0]] if later else []
        assert result.returncode == 0 and result.stdout.splitlines() == [
            ",".join([ordered[0], *backups[:3], *suffix]), ",".join(backups[:3] + suffix),
            *([sources[0]] * 3 if later else ["none"] * 2), "none"]
    print("PASS Linux full backup preflight until first deletion and subsequent Compose preflight preserved")
    print("PASS Linux canonical selection across all business categories with caller order within each batch")
    selected = parse(flag, principal)
    assert selected.returncode == 0 and selected.stdout.splitlines() == [principal, f"proxy.principals.{key}"]
    for options in [(flag, grant), ("--remove-data",), ("--resume-plan", "uplan-" + key)]:
        assert parse(flag, principal, *options).returncode == 64
    subscription = f"ins-{key}-" + "e" * 64
    selected = parse(flag, subscription, "--certificate-authorizations", cert)
    assert selected.returncode == 0 and selected.stdout.splitlines() == [
        cert + "," + subscription, f"certificates.leaves.{key},proxy.inbound-subscriptions.{key}"]
    for options in [(flag, principal), (flag, grant), ("--remove-data",), ("--resume-plan", "uplan-" + key)]:
        assert parse(flag, subscription, *options).returncode == 64
    assert parse("--proxy-authorizations", subscription).returncode == 64
    print("PASS Linux revoked subscription selection, cross-kind rejection and retention rules")
    draft = f"ind-{key}-" + "e" * 64
    selected = parse(flag, draft, "--certificate-authorizations", cert)
    assert selected.returncode == 0 and selected.stdout.splitlines() == [
        cert + "," + draft, f"certificates.leaves.{key},proxy.inbound-drafts.{key}"]
    for options in [(flag, subscription), (flag, principal), (flag, grant), ("--remove-data",), ("--resume-plan", "uplan-" + key)]:
        assert parse(flag, draft, *options).returncode == 64
    assert parse("--proxy-authorizations", draft).returncode == 64
    print("PASS Linux disabled draft selection, cross-kind rejection and retention rules")
    retirement = f"inr-{key}-" + "b" * 64
    selected = parse(flag, retirement, "--certificate-authorizations", cert)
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
