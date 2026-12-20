"""Print the Python client's browse() of an emulator, one tab-separated line per tag.

The fields: name, access sequence, datatype, optimized address and bit, standard-access
address and bit, symbol CRC, string length and the array dimensions (lower:count, comma
separated). With --read NAME... it prints, after a line "--", each tag's read_tags() value
in hex, or "-" when the read failed; with --values NAME... each name's read_value() in the
text form of value_text.py. EmulatorTest compares the .NET client with this.

usage: browse.py PORT [--read NAME... | --values NAME...]
"""

import sys
from pathlib import Path

from s7commplus import Client

sys.path.insert(0, str(Path(__file__).parent))
from value_text import text  # noqa: E402


def main() -> None:
    port = int(sys.argv[1])
    mode = sys.argv[2] if len(sys.argv) > 2 else ""
    names = sys.argv[3:]
    client = Client()
    client.connect("127.0.0.1", port=port)
    try:
        for v in client.browse():
            dimensions = ",".join(f"{lower}:{count}" for lower, count in v["array_dimensions"])
            fields = [
                v["name"], v["access_sequence"], v["data_type"], v["opt_address"], v["opt_bitoffset"],
                v["nonopt_address"], v["nonopt_bitoffset"], v["symbol_crc"], v["string_length"], dimensions,
            ]
            print("\t".join(str(field) for field in fields))
        if mode == "--read":
            print("--")
            for result in client.read_tags(names):
                print("-" if result.value is None else result.value.hex())
        elif mode == "--values":
            print("--")
            for value in client.read_values(names):
                print(text(value))
    finally:
        client.disconnect()


if __name__ == "__main__":
    main()
