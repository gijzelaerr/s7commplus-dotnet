"""Write the typed-value vectors ValuesTest checks: s7commplus values.encode and values.decode.

Each line: softdatatype id, declared string length, raw bytes in hex, 1 when
s7commplus.values.encode made those bytes (so encoding the value gives them back), then the
value s7commplus.values.decode gives for them in the text form of integration/value_text.py.
A raw that does not decode is listed with the value "bytes:<hex>". Regenerate with

    python integration/value_vectors.py > tests/S7CommPlus.Tests/Resources/values.tsv
"""

import datetime
import math
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))

from s7commplus import values  # noqa: E402
from s7commplus.typeinfo import Softdatatype as S  # noqa: E402
from value_text import text  # noqa: E402

D = datetime
CASES: list[tuple[S, int, object]] = [
    (S.BOOL, 0, True), (S.BOOL, 0, False), (S.BBOOL, 0, True),
    (S.BYTE, 0, 0xA5), (S.WORD, 0, 0xBEEF), (S.DWORD, 0, 0xDEADBEEF), (S.LWORD, 0, 2**64 - 1),
    (S.SINT, 0, -128), (S.INT, 0, -12345), (S.DINT, 0, -(2**31)), (S.LINT, 0, -(2**63)), (S.LINT, 0, 2**63 - 1),
    (S.USINT, 0, 255), (S.UINT, 0, 65535), (S.UDINT, 0, 2**32 - 1), (S.ULINT, 0, 2**63 + 5),
    (S.REAL, 0, 1.5), (S.REAL, 0, -0.1), (S.REAL, 0, math.inf), (S.LREAL, 0, math.pi), (S.LREAL, 0, -1e300),
    (S.OB_ANY, 0, -2), (S.HW_IO, 0, 260), (S.CONN_R_ID, 0, 70000), (S.DB_ANY, 0, 41),
    (S.CHAR, 0, "A"), (S.CHAR, 0, "é"), (S.WCHAR, 0, "€"),
    (S.STRING, 10, "hello"), (S.STRING, 3, ""), (S.STRING, 254, "x" * 254), (S.STRING, 4, "über"[:4]),
    (S.WSTRING, 8, "grüß"), (S.WSTRING, 1, "中"), (S.WSTRING, 2, ""),
    (S.DATE, 0, D.date(1990, 1, 1)), (S.DATE, 0, D.date(2026, 12, 14)), (S.DATE, 0, D.date(2168, 12, 31)),
    (S.TIME, 0, D.timedelta(milliseconds=-1500)), (S.TIME, 0, D.timedelta(days=24, hours=20, milliseconds=647)),
    (S.LTIME, 0, D.timedelta(microseconds=-7)), (S.LTIME, 0, D.timedelta(days=100000, microseconds=3)),
    (S.TIMEOFDAY, 0, D.time(0, 0)), (S.TIMEOFDAY, 0, D.time(23, 59, 59, 999000)),
    (S.LTOD, 0, D.time(12, 34, 56, 789012)),
    (S.LDT, 0, D.datetime(1970, 1, 1)), (S.LDT, 0, D.datetime(2026, 12, 14, 17, 30, 1, 123456)),
    (S.DATEANDTIME, 0, D.datetime(1990, 1, 1)), (S.DATEANDTIME, 0, D.datetime(2026, 12, 14, 17, 30, 1, 123000)),
    (S.DATEANDTIME, 0, D.datetime(2089, 12, 31, 23, 59, 59, 999000)),
    (S.S5TIME, 0, D.timedelta(0)), (S.S5TIME, 0, D.timedelta(milliseconds=9990)),
    (S.S5TIME, 0, D.timedelta(milliseconds=12300)), (S.S5TIME, 0, D.timedelta(seconds=9990)),
]

# Raw bytes that are not a value of the type (decode returns them unchanged), or need care.
RAWS: list[tuple[S, int, str]] = [
    (S.BOOL, 0, "02"), (S.BOOL, 0, "0001"), (S.INT, 0, "01"), (S.REAL, 0, "7fc00000"), (S.LREAL, 0, "fff0000000000000"),
    (S.CHAR, 0, ""), (S.WCHAR, 0, "d800"), (S.STRING, 0, "ff00"), (S.STRING, 0, "0203616263"), (S.STRING, 0, "05066162"),
    (S.STRING, 0, "0a02616263"), (S.WSTRING, 0, "00020001d800"), (S.WSTRING, 0, "3fff0000"), (S.WSTRING, 0, "40000000"),
    (S.DATE, 0, "ffff"), (S.TIMEOFDAY, 0, "05265c00"), (S.LTOD, 0, "00004e94914f0000"),
    (S.LTOD, 0, "00000a7a3a0ad3e7"), (S.LTIME, 0, "fffffffffffffc17"), (S.LDT, 0, "8000000000000000"),
    (S.LDT, 0, "7fffffffffffffff"), (S.DATEANDTIME, 0, "9013010000000001"), (S.DATEANDTIME, 0, "8902300000000001"),
    (S.DATEANDTIME, 0, "260214000000a001"), (S.S5TIME, 0, "3999"), (S.S5TIME, 0, "00aa"), (S.DTL, 0, "00"),
    (S.POINTER, 0, "0102"),
]


def main() -> None:
    rows = [(sdt, length, values.encode(sdt, value, string_length=length), 1) for sdt, length, value in CASES]
    rows += [(sdt, length, bytes.fromhex(raw), 0) for sdt, length, raw in RAWS]
    for sdt, length, raw, encoded in rows:
        print(f"{sdt.value}\t{length}\t{raw.hex()}\t{encoded}\t{text(values.decode(sdt, raw))}")


if __name__ == "__main__":
    main()
