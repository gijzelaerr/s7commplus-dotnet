"""Print the Python client's block_properties() of data blocks on an emulator.

One "field<TAB>value" line per BlockProperties field for each DB number, in the form of
block_property_vectors.py, then an empty line. EmulatorTest compares the .NET client with this.

usage: block_props.py PORT DB...
"""

import sys
from pathlib import Path

from s7commplus import Client

sys.path.insert(0, str(Path(__file__).parent))
from block_property_vectors import FIELDS, text  # noqa: E402


def main() -> None:
    client = Client()
    client.connect("127.0.0.1", port=int(sys.argv[1]))
    try:
        for number in sys.argv[2:]:
            props = client.block_properties(int(number))
            for field in FIELDS:
                print(f"{field}\t{text(getattr(props, field))}")
            print()
    finally:
        client.disconnect()


if __name__ == "__main__":
    main()
