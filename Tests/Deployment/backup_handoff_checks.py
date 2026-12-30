"""Exercise the isolated Windows definition backup handoff parser without an installer."""
from android_system_handoff import validate_backup


def main():
    a = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
    b = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"
    targets = f"{b},{a}"
    p, q = "uplan-" + "a" * 32, "uplan-" + "b" * 32
    x = "bdf-" + a.replace("-", "") + "-" + "1" * 64
    y = "bdf-" + b.replace("-", "") + "-" + "2" * 64
    validate_backup(f"{p} {x}", a)
    validate_backup(f"{p},{q} {y},{x}", targets)
    for reply, ids in [(f"{p},{q} {x},{y}", targets), (f"{p},{q} {y},{x}", f"{b},{b}"),
                       (f"{p},{p} {y},{x}", targets), (f"{p} {y},{x}", targets),
                       (f"{p},{q} {y}", targets), (f"{p},{q} {y},{x},", targets),
                       (f"{p},{q} {y},{x.upper()}", targets), (f"{p} {x}", b),
                       (f"{p},{q} {y},{x}", b), (f"{p} {x}", a + ",")]:
        try:
            validate_backup(reply, ids)
        except RuntimeError:
            continue
        raise AssertionError("Invalid backup handoff was accepted")
    print("PASS Windows backup handoff distinct plans, exact order, item count and code scope")


if __name__ == "__main__":
    main()
