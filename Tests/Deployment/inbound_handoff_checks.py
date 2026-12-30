"""Verify that Windows tablet receipts match the reviewed plan without logging IDs."""
from android_system_handoff import INBOUND_RECEIPT, INBOUND_STAGE, inbound_evidence


def main():
    platform = "uplan-" + "a" * 32
    record = "uplan-" + "b" * 32
    assert inbound_evidence(f"{INBOUND_STAGE} {platform}", record) == INBOUND_STAGE
    assert inbound_evidence(f"{INBOUND_RECEIPT} {record}", record) == INBOUND_RECEIPT
    assert inbound_evidence("other " + record, record) is None
    for message, plan in ((INBOUND_STAGE, "invalid"), (INBOUND_RECEIPT, platform),
                          (INBOUND_RECEIPT, record + "0"), (INBOUND_RECEIPT, "inc-" + "0" * 64)):
        try:
            inbound_evidence(f"{message} {plan}", record)
        except RuntimeError as error:
            assert plan not in str(error)
            continue
        raise AssertionError("Unrelated or malformed plan was accepted")
    print("PASS Windows inbound stage evidence redacted, approved receipt matched and foreign plans rejected")


if __name__ == "__main__":
    main()
