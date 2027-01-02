"""Print what the Python client reads of the program and the CPU of an emulator.

Each part starts with its name in brackets. EmulatorTest compares the .NET client with this.

usage: program_info.py PORT
"""

import dataclasses
import sys
from collections.abc import Iterable
from typing import Any

from s7commplus import Client


def row(*fields: Any) -> str:
    def text(field: Any) -> str:
        if field is None:
            return "-"
        if isinstance(field, bool):
            return "yes" if field else "no"
        if isinstance(field, bytes):
            return field.hex() or "-"
        return str(field).replace("\\", "\\\\").replace("\t", "\\t").replace("\n", "\\n").replace("\r", "\\r")

    return "\t".join(text(field) for field in fields)


def fields(found: Any, scale: int = 1) -> list[str]:
    """``NAME VALUE`` of the fields of a dataclass that are not None."""
    return [
        f"{field.name.replace('_', '-')} {round(value * scale)}"
        for field in dataclasses.fields(found)
        if (value := getattr(found, field.name)) is not None
    ]


def alarm_text_rows(alarm_id: int, language: int, text: Any) -> Iterable[str]:
    kinds = [("info", text.info_text), ("alarm", text.alarm_text)]
    kinds += [(f"additional{number}", extra) for number, extra in enumerate(text.additional_texts, 1)]
    return [row(alarm_id, language, kind, shown) for kind, shown in kinds if shown]


def expected_lines(client: Client) -> dict[tuple[str, ...], list[str]]:
    """What the read-only commands print, from the Python client's answers."""
    lists, one = client.get_text_lists(), client.get_text_lists([1033])
    texts = client.get_alarm_texts()
    memory = client.get_memory_usage()
    structure = client.get_program_structure()
    snapshot = client.take_snapshot(1)
    network = client.get_network_parameters()

    def list_rows(found: Any) -> list[str]:
        return [row("name", name, number) for name, number in found.names.items()] + [
            row(entry.number, entry.language_id, value, text) for entry in found.lists for value, text in entry.texts.items()
        ]

    return {
        ("languages",): [str(language) for language in client.get_languages()],
        ("text-lists",): list_rows(lists),
        ("text-lists", "1033"): list_rows(one),
        ("alarm-texts",): [
            line
            for language in client.get_languages()
            for alarm_id, by_language in texts.items()
            if language in by_language
            for line in alarm_text_rows(alarm_id, language, by_language[language])
        ],
        ("alarm-classes",): [
            line
            for entry in client.get_alarm_classes()
            for line in [
                row("class", entry.id, entry.name, entry.priority, entry.acknowledge),
                *(row("display-name", entry.id, lcid, text) for lcid, text in entry.display_names.items()),
                *(row("short-name", entry.id, lcid, text) for lcid, text in entry.short_names.items()),
            ]
        ],
        ("limits",): fields(client.get_communication_limits()),
        ("station-name",): [row(client.get_station_name())],
        ("network-parameters",): [
            f"address {network.ip_address}",
            f"mask {network.subnet_mask}",
            f"router {network.router}",
            f"device-name {network.device_name}",
        ],
        ("cycle-time",): fields(client.get_cycle_time(), 1_000_000),
        ("memory-usage",): [
            f"{name} {area.total} {area.used}"
            for name in ("load", "work", "code", "data", "retain")
            if (area := getattr(memory, name)) is not None
        ],
        ("program-structure",): [
            row("block", b.relation_id, b.block_type, b.number, b.name, b.subtype, b.language, b.modified, "/".join(b.folder))
            for b in structure.blocks
        ]
        + [row("tag-table", table.name, table.modified, "/".join(table.folder)) for table in structure.tag_tables],
        ("tag-details",): [
            row(tag["name"], tag["retain"], tag["accessible"], tag["writable"], tag["visible"]) for tag in client.browse()
        ],
        ("snapshot", "1"): [
            f"type-info 0x{snapshot.type_info_rid:X}",
            f"layout-stamp 0x{snapshot.layout_stamp:X}",
            *(f"{part} {getattr(snapshot, part).hex() or '-'}" for part in ("classic", "retain", "volatile")),
        ],
        ("stored-traces",): [
            row(f"0x{t.object_id:X}", t.name, None, None, t.sequence_number, t.buffer_size, t.request, t.trigger, t.interpretation,
                t.samples)
            for t in client.get_stored_traces(with_results=True)
        ],
        ("traces",): [],
        ("alarm-messages",): [],
    }


def main() -> None:
    client = Client()
    client.connect("127.0.0.1", port=int(sys.argv[1]))
    try:
        for command, lines in expected_lines(client).items():
            print(f"[{' '.join(command)}]")
            for line in lines:
                print(line)
    finally:
        client.disconnect()


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8", newline="\n")  # type: ignore[union-attr]
    main()
