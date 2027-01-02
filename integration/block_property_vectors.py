"""Write the block-properties vectors BlockPropertiesTest checks, from s7commplus.

For each EXPLORE reply captured from a CPU 1512SP F-1 PN FW V1.8.4
(integration/fixtures/block_properties_1512sp_v184.py), a line "name, RID in hex, reply in
hex", then one "field<TAB>value" line per BlockProperties field as
s7commplus.block_properties.parse_block_properties gives it ("-" for None; title and comment
as "tag=text" joined by "|"), then an empty line. Regenerate with

    python integration/block_property_vectors.py > tests/S7CommPlus.Tests/Resources/block_properties.txt
"""

import importlib.util
from pathlib import Path

from s7commplus.block_properties import parse_block_properties

FIELDS = [
    "name", "number", "language", "load_memory", "work_memory", "block_modified_ns", "interface_modified_ns",
    "data_modified_ns", "last_loaded_ns", "title", "comment", "author", "family", "user_defined_id", "version",
    "block_type", "db_kind", "db_type_name", "db_type_number", "datablock_type", "type_info_rid",
    "is_failsafe",
]
REPLIES = {
    "global_db10": 0x8A0E000A,
    "udt_db52": 0x8A0E0034,
    "instance_db60": 0x8A0E003C,
    "fb60": 0x8A12003C,
    "fc60": 0x8A13003C,
}


def text(value: object) -> str:
    if value is None:
        return "-"
    if isinstance(value, dict):
        return "|".join(f"{key}={item}" for key, item in value.items())
    if isinstance(value, bool):
        return str(value).lower()
    return str(value)


def main() -> None:
    path = Path(__file__).parent / "fixtures" / "block_properties_1512sp_v184.py"
    spec = importlib.util.spec_from_file_location("captured", path)
    assert spec is not None and spec.loader is not None
    captured = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(captured)
    for name, rid in REPLIES.items():
        reply = getattr(captured, name)
        print(f"{name}\t{rid:08x}\t{reply.hex()}")
        props = parse_block_properties(reply, rid)
        for field in FIELDS:
            print(f"{field}\t{text(getattr(props, field))}")
        print()


if __name__ == "__main__":
    main()
