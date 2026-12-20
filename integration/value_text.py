"""One-line text form of an s7commplus value, which ValueText in the .NET tests also writes.

bool true/false; int in decimal; float "f:" and the IEEE 754 double in hex; str as JSON;
bytes "bytes:" and hex; date, time and datetime in ISO form (time and datetime with six
fraction digits when not whole seconds); timedelta "td:" and whole microseconds; list
"[a,b]"; dict "{name:value,...}" in member order.
"""

import datetime
import json
import struct
from typing import Any


def text(value: Any) -> str:
    if isinstance(value, bool):
        return "true" if value else "false"
    if isinstance(value, int):
        return str(value)
    if isinstance(value, float):
        return "f:" + struct.pack(">d", value).hex()
    if isinstance(value, str):
        return json.dumps(value)
    if isinstance(value, bytes):
        return "bytes:" + value.hex()
    if isinstance(value, datetime.timedelta):
        return f"td:{(value.days * 86_400 + value.seconds) * 1_000_000 + value.microseconds}"
    if isinstance(value, (datetime.datetime, datetime.date, datetime.time)):
        return value.isoformat()
    if isinstance(value, list):
        return "[" + ",".join(text(item) for item in value) + "]"
    if isinstance(value, dict):
        return "{" + ",".join(f"{key}:{text(item)}" for key, item in value.items()) + "}"
    raise TypeError(f"no text form for {type(value).__name__}")
