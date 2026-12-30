"""Exercise ordered, per-certificate grants before contacting an installer."""
from android_system_handoff import validate_certificates


def main():
    a = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
    b = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"
    targets = f"{b},{a}"
    p, q = "uplan-" + "a" * 32, "uplan-" + "b" * 32

    def code(key, digit):
        return "crt-" + key.replace("-", "") + "-" + digit * 64

    revoked = f"{code(b, '1')},{code(a, '2')}"
    x, y = code(b, "3"), code(a, "4")
    valid = f"{p},{q} {revoked} {x},{y}"
    validate_certificates(valid, targets)
    for reply, ids in [(valid, f"{a},{b}"), (valid, f"{b},{b}"), (valid, b),
                       (valid.replace(q, p), targets), (valid.replace(x, code(b, "1")), targets),
                       (valid.replace(revoked, f"{code(a, '1')},{code(b, '2')}"), targets),
                       (f"{p},{q} {revoked} {y},{x}", targets), (f"{p},{q} {revoked} {x}", targets),
                       (valid + ",", targets), (valid.replace(y, y.upper()), targets)]:
        try:
            validate_certificates(reply, ids)
        except RuntimeError:
            continue
        raise AssertionError("Invalid certificate handoff was accepted")
    print("PASS Windows certificate handoff distinct plans, revoked and fresh codes in exact leaf order")


if __name__ == "__main__":
    main()
