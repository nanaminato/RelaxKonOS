"""Check the private Windows Compose handoff parser without running an installer."""
import hashlib

from android_system_handoff import validate_compose


def code(name, nonce):
    key = hashlib.sha256(name.encode()).hexdigest()[:32]
    return f"cps-{key}-" + nonce * 64


def main():
    a, b = code("second", "a"), code("retired", "b")
    c, d = code("second", "c"), code("retired", "d")
    projects = "second,retired"
    validate_compose(f"{b} {d}", "retired")
    validate_compose(f"{a},{b} {c},{d}", projects)
    for invalid in (f"{b},{a} {c},{d}", f"{a},{b} {d},{c}", f"{a},{b} {a},{d}",
                    f"{a},{b} {c},{b}", f"{a},{b} {c}", f"{a},{b} {c},{d},",
                    f"{a},{b} {c},{code('untouched', 'e')}", f"{a},{b} {c},{d.upper()}"):
        try:
            validate_compose(invalid, projects)
        except RuntimeError as error:
            assert str(error) == "Invalid Compose grants"
        else:
            raise AssertionError("Malformed or reused Compose handoff was accepted")
    print("PASS Windows Compose client handoff order, fresh grants, exact project scope and response grammar")


if __name__ == "__main__":
    main()
