"""Print the Python client's session properties on an emulator, one "name<TAB>value" line each.

usage: session_info.py PORT [CA_CERT]   (with CA_CERT, connect with TLS)
"""

import sys

from s7commplus import Client


def text(value: object) -> str:
    if value is None:
        return "-"
    if isinstance(value, bool):
        return str(value).lower()
    if isinstance(value, tuple):
        return ",".join(text(item) for item in value)
    return str(value)


def main() -> None:
    client = Client()
    if len(sys.argv) > 2:
        client.connect("127.0.0.1", port=int(sys.argv[1]), use_tls=True, tls_ca=sys.argv[2])
    else:
        client.connect("127.0.0.1", port=int(sys.argv[1]))
    try:
        oms = client.session_oms_version
        info = client.device_info
        print(f"protocol_version\t{int(client.protocol_version)}")
        print(f"tls_active\t{text(client.tls_active)}")
        print(f"secured_session\t{text(client.secured_session)}")
        print(f"server_session_roles\t{text(client.server_session_roles)}")
        print(f"session_oms_version\t{text(None if oms is None else tuple(v for v in oms if v is not None))}")
        print(f"device_info\t{text(None if info is None else tuple(info))}")
        print(f"session_key_fingerprint\t{text(client.session_key_fingerprint)}")
    finally:
        client.disconnect()


if __name__ == "__main__":
    main()
