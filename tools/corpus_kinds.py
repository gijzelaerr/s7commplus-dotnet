"""Per-kind pass/fail counts of a decoder oracle against the s7commplus-lean corpus.

Usage: python tools/corpus_kinds.py CORPUS_CHECKOUT ORACLE [ARGS...]
"""

import collections
import sys
from pathlib import Path

corpus = Path(sys.argv[1]).resolve()
sys.path.insert(0, str(corpus / "integration"))
import conformance  # noqa: E402

cases = conformance.load_cases()
kinds = set(Path("CORPUS_KINDS").read_text().strip().split(","))
cases = [c for c in cases if c["kind"] in kinds]
answers = conformance.run_oracle(sys.argv[2:], [(str(c["kind"]), bytes.fromhex(str(c["input_hex"]))) for c in cases])
totals: collections.Counter[str] = collections.Counter()
failed: dict[str, list[tuple[dict[str, object], str]]] = collections.defaultdict(list)
for case, answer in zip(cases, answers):
    kind = str(case["kind"])
    totals[kind] += 1
    if answer != conformance.answer_of(case["expected"]):
        failed[kind].append((case, answer))
for kind in sorted(totals):
    print(f"{kind:16} {totals[kind] - len(failed[kind]):5} / {totals[kind]}")
for kind, items in sorted(failed.items()):
    for case, answer in items[:3]:
        print(f"FAIL {case['id']}: {str(case['input_hex'])[:160]}\n  expected {conformance.answer_of(case['expected'])[:200]!r}\n  got      {answer[:200]!r}")
