"""Run the Python s7commplus emulator for the .NET integration tests.

Prints the port on the first line and the PEM certificate path (or "-") on the
second, then serves until stdin closes; see command() for what it reads there. DB1 holds the bytes 0..15, DB7 four zero
bytes, DB3 256 bytes counting up modulo 256.

With --sessionkey FINGERPRINT the emulator runs a V1 SessionKey session with
the 20-byte challenge 00..13 and the session key derived from KEY2 (the client
passes the same key2, see EmulatorTest), and writes the ServerSessionVersion
struct id as a real CPU 1214C does (as s7commplus-lean integration/sessionkey_emulator.py).
A renewal is accepted with the same key (the client draws key2 the same way
again and the emulator sends the same challenge). --advertise replaces the
fingerprint text CreateObject sends; with text that is no fingerprint, and an
S7-1500 --device, the client must probe the bundled S7-1500 keys, as for a CPU
1512SP F-1 PN on FW V1.8.4, which advertises no key.

usage: emulator.py [--version 1|2|3] [--max-pdu N] [--tls] [--device S]
                   [--protection-level N] [--password P | --password-hex HEX] [--username U]
                   [--sessionkey FINGERPRINT] [--browse] [--no-type-times] [--comments] [--rst-after-read]

With --browse the emulator also serves DB6 with typed variables and DB41, the
type information captured from an S7-1500 (integration/fixtures), for browse; its
Bool arrays aBool and aBool2d also read and write by name.

With --rst-after-read the emulator closes the connection after answering each
GetMultiVariables, as some S7-1200 firmware does (for the auto-reconnect tests).

It also holds a stored trace measurement, for GetStoredTracesAsync.

With --comments the emulator also serves DB2 and the TIA comment documents of
integration/comment_documents.py, for get_comments.
"""

import argparse
import datetime
import importlib.util
import ipaddress
import os
import sys
import tempfile

import struct

from s7commplus import StoredTrace
from s7commplus.protocol import DataType, FunctionCode, ProtocolVersion
from s7commplus.server import S7CommPlusServer
from s7commplus.v1_session_key.key_derivation import derive_session_key
from s7commplus.vlq import encode_uint32_vlq

CHALLENGE = bytes(range(20))
KEY2 = bytes(range(100, 124))


class SessionKeyServer(S7CommPlusServer):
    advertise: str | None = None
    paom = b"1;6ES7 215-1AG40-0XB0 ;V4.2"
    # Close the connection instead of answering a session setup with a wrong key, as a
    # CPU 1512SP F-1 PN FW V1.8.4 does with the first family-00 key it is offered.
    reset_wrong_key = False
    _reset_pending = False
    # Accept only a session setup that ends with the V2 ObjectQualifier: with --blob-key-signs,
    # the only one a CPU 1215C on FW V4.0 is tested with.
    v2_setup_qualifier = False

    def _is_valid_session_key_setup(self, request_data: bytes) -> bool:
        if self.v2_setup_qualifier and not request_data.endswith(bytes.fromhex("896b0004") + bytes(6)):
            return False
        return super()._is_valid_session_key_setup(request_data)

    def _handle_set_multi_variables(self, seq_num: int, session_id: int, request_data: bytes) -> bytes:
        if (
            self.reset_wrong_key
            and self._is_session_setup_write(request_data)
            and not self._is_valid_session_key_setup(request_data)
        ):
            self._reset_pending = True
        return super()._handle_set_multi_variables(seq_num, session_id, request_data)

    def _process_request(self, *args, **kwargs):  # type: ignore[no-untyped-def]
        response, rst = super()._process_request(*args, **kwargs)
        if self._reset_pending:
            self._reset_pending = False
            return None, True
        return response, rst

    def _handle_create_object(self, seq_num: int, request_data: bytes) -> bytes:
        response = super()._handle_create_object(seq_num, request_data)
        if self.advertise is None or self._public_key_fingerprint is None:
            return response
        from s7commplus.codec import encode_typed_value

        old = encode_typed_value(DataType.WSTRING, self._public_key_fingerprint)
        return response.replace(old, encode_typed_value(DataType.WSTRING, self.advertise), 1)

    def _build_server_session_version_struct(self) -> bytes:
        paom = self.paom
        return (
            bytes([0x00, DataType.STRUCT])
            + struct.pack(">I", 314)
            + encode_uint32_vlq(315)
            + bytes([0x00, DataType.UDINT])
            + encode_uint32_vlq(ProtocolVersion.V1)
            + encode_uint32_vlq(319)
            + bytes([0x00, DataType.WSTRING])
            + encode_uint32_vlq(len(paom))
            + paom
            + bytes([0x00])
        )


class HighOmsServer(SessionKeyServer):
    """An S7-1200 that reports SystemOMS 897 (CPU 1214C 6ES7 214-1AG40-0XB0, FW V4.7): it refuses a
    password unless the session setup echoed the legacy SystemOMS 704 (gijzelaerr/s7commplus-python#353).
    To show that a client without a password echoes the PLC's own value, this emulator refuses
    the reads of a session that echoed 704 and gave no password."""

    _echoed_legacy = False
    _legitimated = False

    def _build_server_session_version_struct(self) -> bytes:
        element = encode_uint32_vlq(315) + bytes([0x00, DataType.UDINT])
        reported = element + encode_uint32_vlq(ProtocolVersion.V1)
        struct_value = super()._build_server_session_version_struct()
        assert struct_value.count(reported) == 1
        return struct_value.replace(reported, element + encode_uint32_vlq(897))

    def _is_valid_session_key_setup(self, request_data: bytes) -> bool:
        element = encode_uint32_vlq(315) + bytes([0x00, DataType.UDINT])
        self._echoed_legacy = element + encode_uint32_vlq(704) in request_data
        self._legitimated = False
        return (self._echoed_legacy or element + encode_uint32_vlq(897) in request_data) and (
            super()._is_valid_session_key_setup(request_data)
        )

    def _handle_set_var_substreamed(self, seq_num: int, session_id: int, request_data: bytes) -> bytes:
        if not self._echoed_legacy:
            return self._build_error_response(seq_num, session_id, FunctionCode.SET_VAR_SUBSTREAMED)
        self._legitimated = True
        return super()._handle_set_var_substreamed(seq_num, session_id, request_data)

    def _handle_get_multi_variables(self, seq_num: int, session_id: int, request_data: bytes) -> bytes:
        if self._echoed_legacy and not self._legitimated:
            return self._build_error_response(seq_num, session_id, FunctionCode.GET_MULTI_VARIABLES)
        return super()._handle_get_multi_variables(seq_num, session_id, request_data)


def certificate(directory: str) -> tuple[str, str]:
    from cryptography import x509
    from cryptography.hazmat.primitives import hashes, serialization
    from cryptography.hazmat.primitives.asymmetric import rsa
    from cryptography.x509.oid import NameOID

    key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
    name = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, "localhost")])
    now = datetime.datetime.now(datetime.timezone.utc)
    cert = (
        x509.CertificateBuilder()
        .subject_name(name)
        .issuer_name(name)
        .public_key(key.public_key())
        .serial_number(x509.random_serial_number())
        .not_valid_before(now - datetime.timedelta(minutes=5))
        .not_valid_after(now + datetime.timedelta(days=1))
        .add_extension(x509.SubjectAlternativeName([x509.IPAddress(ipaddress.IPv4Address("127.0.0.1"))]), critical=False)
        .add_extension(x509.BasicConstraints(ca=True, path_length=None), critical=True)
        .sign(key, hashes.SHA256())
    )
    cert_path = os.path.join(directory, "cert.pem")
    key_path = os.path.join(directory, "key.pem")
    with open(cert_path, "wb") as f:
        f.write(cert.public_bytes(serialization.Encoding.PEM))
    with open(key_path, "wb") as f:
        f.write(key.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8, serialization.NoEncryption()))
    return cert_path, key_path


BROWSE_DB6 = {
    "speed": ("LReal", 0),
    "flag": ("Bool", 8, 5),
    "name": ("String", 10),
    "wide": ("WString", 266),
    "small": ("USInt", 778),
    "word": ("Word", 780),
    "big": ("ULInt", 782),
    "count": ("Int", 790),
    "total": ("DInt", 792),
    "ratio": ("Real", 796),
}


def register_browse_dbs(server: S7CommPlusServer) -> None:
    server.register_db(6, BROWSE_DB6, size=800)
    path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "fixtures", "s7_1500_db_alltypes_std.py")
    spec = importlib.util.spec_from_file_location("alltypes", path)
    assert spec is not None and spec.loader is not None
    alltypes = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(alltypes)
    data = bytearray(alltypes.RAW_OFFSET) + bytearray(alltypes.RAW)
    # Serve the Bool arrays (aBool, aBool2d) at the offsets TIA Portal shows, as
    # s7commplus-python tests/test_s7_bool_array_emulator.py does.
    symbols = {}
    for name, (offset, start, access) in alltypes.TIA.items():
        if start is not None:
            byte, bit = (int(part) for part in offset.split("."))
            symbols[tuple(int(part, 16) for part in access.split("."))] = ("Bool", byte, bit)
    server.register_symbolic_db(41, data, 0x92000029, alltypes.EXPLORE_TYPE_INFO, symbols)


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--version", type=int, default=1)
    parser.add_argument("--max-pdu", type=int)
    parser.add_argument("--tls", action="store_true")
    parser.add_argument("--device")
    parser.add_argument("--protection-level", type=int)
    parser.add_argument("--password")
    # UTF-8 hex, so that a non-ASCII password survives a parent process without a UTF-8 locale.
    parser.add_argument("--password-hex")
    parser.add_argument("--username", default="")
    parser.add_argument("--sessionkey")
    parser.add_argument("--browse", action="store_true")
    parser.add_argument("--comments", action="store_true")
    parser.add_argument("--no-type-times", action="store_true", help="answer an EXPLORE of one type object that there is none")
    parser.add_argument("--rst-after-read", action="store_true")
    parser.add_argument("--advertise", help="the fingerprint text CreateObject advertises, e.g. a bare family")
    parser.add_argument("--reset-wrong-key", action="store_true", help="close the connection on a wrong SessionKey")
    parser.add_argument("--blob-key-signs", action="store_true",
                        help="verify frames with KEY2 itself, as a CPU 1215C on FW V4.0 does (s7commplus-python#335)")
    parser.add_argument("--high-oms", action="store_true",
                        help="report SystemOMS 897 and take a password only after an echo of 704 (s7commplus-python#353)")
    args = parser.parse_args()

    options: dict[str, object] = {"protocol_version": ProtocolVersion(args.version), "max_response_pdu": args.max_pdu}
    if args.rst_after_read:
        options["rst_after_symbolic_read"] = True
    if args.device is not None and args.sessionkey is None:
        options["device_string"] = args.device
    if args.protection_level is not None:
        options["protection_level"] = args.protection_level
    if args.password_hex is not None:
        args.password = bytes.fromhex(args.password_hex).decode("utf-8")
    if args.password is not None:
        options["password"] = args.password
        options["username"] = args.username
    if args.sessionkey is not None:
        options["public_key_fingerprint"] = args.sessionkey
        options["session_challenge"] = CHALLENGE
        session_key = KEY2 if args.blob_key_signs else derive_session_key(KEY2, CHALLENGE)
        options["session_key"] = session_key
        options["renewal_session_keys"] = [session_key] * 8
        keyed = (HighOmsServer if args.high_oms else SessionKeyServer)(**options)  # type: ignore[arg-type]
        keyed.advertise = args.advertise
        keyed.reset_wrong_key = args.reset_wrong_key
        keyed.v2_setup_qualifier = args.blob_key_signs
        if args.device is not None:
            keyed.paom = args.device.encode()
        server: S7CommPlusServer = keyed
    else:
        server = S7CommPlusServer(**options)  # type: ignore[arg-type]
    server.register_raw_db(1, bytearray(range(16)))
    server.register_raw_db(3, bytearray(i % 256 for i in range(256)))
    server.register_raw_db(7, bytearray(4))
    server.stored_traces[0x71000002] = StoredTrace(
        0x71000002, "Motor", None, None, 3, 1000, b"req", b"trg", b"int", b"res", b"samples"
    )
    server._next_session_id = 0x3C0  # the 49th session would else have the id of the PROFINET interface
    if args.no_type_times:
        server._type_object = lambda explore_id: None  # type: ignore[method-assign]
    if args.browse:
        register_browse_dbs(server)
    if args.comments:
        sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
        import comment_documents

        comment_documents.register(server)
    with tempfile.TemporaryDirectory() as directory:
        if args.tls:
            cert_path, key_path = certificate(directory)
            server.start(host="127.0.0.1", port=0, use_tls=True, tls_cert=cert_path, tls_key=key_path)
        else:
            cert_path = "-"
            server.start(host="127.0.0.1", port=0)
        print(server.port, flush=True)
        print(cert_path, flush=True)
        try:
            for line in sys.stdin:
                command(server, line.split())
        finally:
            server.stop()


def command(server: S7CommPlusServer, words: list[str]) -> None:
    """Change the program while serving, as a download would; answers "ok" on stdout.

    "add-db N SIZE" registers a raw data block.
    """
    if words[:1] == ["add-db"]:
        server.register_raw_db(int(words[1]), bytearray(int(words[2])))
    elif words:
        raise SystemExit(f"unknown command {words!r}")
    print("ok", flush=True)


if __name__ == "__main__":
    main()
