"""Write the request-splitting vectors RequestPlannerTest checks, from s7commplus.

For each case a line "case<TAB>name<TAB>kind<TAB>max_items<TAB>max_request_bytes<TAB>overhead<TAB>items",
then one line per request with its payload in hex as s7commplus's _request_chunks and payload builders
make it (or "error" when it raises ValueError), then an empty line. Items: "db:start:size" for DB reads,
"db:start:size" (zero bytes) for DB writes, "AREA.LID.LID" access sequences for symbolic reads and
subscriptions. Regenerate with

    python integration/request_plan_vectors.py > tests/S7CommPlus.Tests/Resources/request_plans.txt
"""

from s7commplus.client import (
    _build_multi_symbolic_read_payload,
    _build_read_payload,
    _build_write_payload,
    _plan_subscription_groups,
    _request_chunks,
)
from s7commplus.protocol import DataType, ProtocolVersion
from s7commplus.subscription import build_subscription_request

V2 = ProtocolVersion.V2


def db_ranges(spec: str) -> list[tuple[int, int, int]]:
    return [tuple(int(part) for part in item.split(":")) for item in spec.split(",")]  # type: ignore[misc]


def symbolic(spec: str) -> list[tuple[int, list[int], int]]:
    out = []
    for item in spec.split(","):
        parts = item.split(".")
        out.append((int(parts[0], 16), [int(lid, 16) for lid in parts[1:]], 0))
    return out


def plans(kind: str, max_items: int, max_bytes: int, overhead: int, spec: str) -> list[bytes]:
    if kind == "db-read":
        return [p for _, p in _request_chunks(db_ranges(spec), max_items, max_bytes, overhead, lambda c: _build_read_payload(c, V2))]
    if kind == "db-write":
        items = [(db, start, bytes(size), DataType.BLOB) for db, start, size in db_ranges(spec)]
        return [p for _, p in _request_chunks(items, max_items, max_bytes, overhead, lambda c: _build_write_payload(c, V2))]
    if kind == "symbolic-read":
        build = lambda c: _build_multi_symbolic_read_payload(c, V2)  # noqa: E731
        return [p for _, p in _request_chunks(symbolic(spec), max_items, max_bytes, overhead, build)]
    if kind == "subscriptions":
        groups = _plan_subscription_groups(spec.split(","), 0x3C2, 100, 10, max_bytes, overhead)
        return [build_subscription_request(0x3C2, group, cycle_ms=100, credit_limit=10)[0] for group in groups]
    raise ValueError(kind)


def many(template: str, count: int) -> str:
    return ",".join(template.format(i) for i in range(count))


CASES = [
    ("db_reads_120", "db-read", 50, 900, 27, many("1:{}:4", 120)),
    ("db_reads_bytes_only", "db-read", 0, 120, 27, many("3:{}:2", 30)),
    ("db_reads_no_limits", "db-read", 0, 0, 27, many("1:{}:1", 7)),
    ("db_writes_big", "db-write", 50, 900, 27, "1:0:400,1:400:400,1:800:100,2:0:8"),
    ("db_write_too_big", "db-write", 50, 900, 27, "1:0:1000"),
    ("db_writes_session_key", "db-write", 50, 900, 60, many("1:{}:30", 40)),
    ("symbolic_reads_deep", "symbolic-read", 50, 900, 27, many("8A0E0001.{:X}.1.2.3.4.5.6.7.8", 90)),
    ("symbolic_reads_200", "symbolic-read", 50, 900, 22, many("8A0E0007.{:X}", 200)),
    ("subscriptions_100", "subscriptions", 0, 900, 27, many("8A0E0007.{:X}", 100)),
    ("subscriptions_deep", "subscriptions", 0, 900, 27, many("8A0E0007.{:X}.1.2.3.4.5.6.7.8.9.A", 40)),
]


def main() -> None:
    for name, kind, max_items, max_bytes, overhead, spec in CASES:
        print(f"case\t{name}\t{kind}\t{max_items}\t{max_bytes}\t{overhead}\t{spec}")
        try:
            payloads = plans(kind, max_items, max_bytes, overhead, spec)
        except ValueError:
            print("error")
        else:
            for payload in payloads:
                print(payload.hex())
        print()


if __name__ == "__main__":
    main()
