"""Write the get_comments vectors CommentsTest checks, from s7commplus.

Each case is a line "case<TAB>name<TAB>max_comments<TAB>max_depth<TAB>reply in hex", where the
reply is an EXPLORE reply of the program built as s7commplus tests/test_comments.py builds it,
then either "error" (CommentCollector.add or resolve raised) or "present<TAB>languages" and one
"name<TAB>language=text|..." line per comment, sorted by name, then an empty line. Regenerate with

    python integration/comment_vectors.py > tests/S7CommPlus.Tests/Resources/comments.txt
"""

import base64
import struct
import sys
from pathlib import Path

from s7commplus.blob_decompressor import compress_blob as compress_preset_blob
from s7commplus.codec import encode_pvalue_blob
from s7commplus.comments import CommentCollector
from s7commplus.protocol import DataType, ElementID, Ids
from s7commplus.vlq import encode_uint32_vlq, encode_uint64_vlq
from s7commplus.zlib_dicts import ZLIB_DICT_IDENTITIES

sys.path.insert(0, str(Path(__file__).parent))
import comment_documents as docs  # noqa: E402

DB_CLASS, FB_CLASS, UDT_CLASS = Ids.DB_CLASS_RID, Ids.FB_CLASS_RID, Ids.UDT_CLASS_RID


def compress(xml: str, dictionary: int) -> bytes:
    return compress_preset_blob(xml, ZLIB_DICT_IDENTITIES[dictionary])


def program_reply(objects: list[tuple[int, int, str]], payloads: dict[int, bytes]) -> bytes:
    """As _program_reply in s7commplus tests/test_comments.py: every object with its name and documents."""
    names = {rid: name for rid, _, name in objects}
    classes = {rid: class_id for rid, class_id, _ in objects}

    def start(rid: int, class_id: int, name: str | None) -> bytes:
        obj = bytes([ElementID.START_OF_OBJECT]) + struct.pack(">I", rid) + encode_uint32_vlq(class_id) + b"\x00\x00"
        if name is None:  # a process area
            return obj
        encoded = name.encode("utf-16-be")
        return (
            obj
            + bytes([ElementID.ATTRIBUTE])
            + encode_uint32_vlq(Ids.OBJECT_VARIABLE_TYPE_NAME)
            + bytes([0x00, DataType.WSTRING])
            + encode_uint32_vlq(len(encoded))
            + encoded
        )

    reply = encode_uint64_vlq(0) + start(Ids.NATIVE_THE_PLC_PROGRAM_RID, Ids.PLC_PROGRAM_CLASS_RID, "PLCProgram")
    for rid in {**names, **payloads}:
        reply += start(rid, classes.get(rid, 0), names.get(rid))
        if rid in payloads:
            reply += bytes([ElementID.ATTRIBUTE]) + encode_uint32_vlq(Ids.DATA_INTERFACE_INTERFACE_DESCRIPTION)
            reply += encode_pvalue_blob(payloads[rid])
        reply += bytes([ElementID.TERMINATING_OBJECT])
    return reply + bytes([ElementID.TERMINATING_OBJECT]) + struct.pack(">I", 0)


OBJECTS = [(docs.DB1, DB_CLASS, "DB1"), (docs.DB2, DB_CLASS, "DB2"), (docs.DB3, DB_CLASS, "DB3")] + docs.PROGRAM_OBJECTS
PAYLOADS = {rid: b"\x00\x01".join(compress(xml, dictionary) for dictionary, xml in d) for rid, d in docs.DOCUMENTS.items()}

COMMENT = '<InterfaceLineComments><Comment Path="51"><DictEntry Language="en-US">{}</DictEntry></Comment></InterfaceLineComments>'
A = '<BlockInterface><Part Kind="DataTypeSource" Block="A"><Payload><Root><Member ID="51" Name="b" RID="0x91000001" Type=\'"B"\' /></Root></Payload></Part></BlockInterface>'
B = '<BlockInterface><Part Kind="DataTypeSource" Block="B"><Payload><Root><Member ID="51" Name="a" RID="0x91000001" Type=\'"A"\' /></Root></Payload></Part></BlockInterface>'
X_OF_A = '<BlockInterface><Part Kind="DBSource" Block="DB1"><Payload><Root><Member ID="51" Name="x" RID="0x91000001" Type=\'"A"\' /></Root></Payload></Part></BlockInterface>'
NESTED_OBJECTS = [(docs.DB1, DB_CLASS, "DB1"), (0x89FD0001, UDT_CLASS, "A"), (0x89FD0002, UDT_CLASS, "B")]
NESTED_PAYLOADS = {
    docs.DB1: compress(X_OF_A, docs.INTERFACE),
    0x89FD0001: compress(A, docs.INTERFACE) + compress(COMMENT.format("A.b"), docs.LINE_COMMENTS),
    0x89FD0002: compress(B, docs.INTERFACE) + compress(COMMENT.format("B.a"), docs.LINE_COMMENTS),
}

# t is typed "Alias", but the part it points at names the block Lib, which holds the comments
ALIAS_DB = (
    '<BlockInterface><Part Kind="DBSource" Block="DB1"><Payload><Root>'
    '<Member ID="51" Name="t" RID="0x91000001" Type=\'"Alias"\' SubPartIndex="0" />'
    '</Root></Payload><SubParts><Part Block="Lib" /></SubParts></Part></BlockInterface>'
)
LIB = '<BlockInterface><Part Kind="BlockSource" Block="Lib"><Payload><Root><Member ID="51" Name="x" RID="0x02000005" /></Root></Payload></Part></BlockInterface>'

# Live S7-1500 (FW V2.9) EXPLORE replies from s7commplus tests/test_comments.py, each cut to one block's
# interface stream and the LineComm stream after it. DB_StructUdt (DB 38) has m : "Struct" and
# a : Array[0..1] of "Struct", where "Struct" is a UDT with one Int x; every member's comment is its own path.
DB_STRUCT_UDT_BLOB = base64.b64decode(
    "eH1mBSsTpVfbbhMxEP2V1SLx5sbjuwOJ1CSVQAJV4vZAVSHveo2QgBRaUD6fsb272UuqUshL9uKd"
    "Gc+cOWf8MDOaOTGOC7IeKVCxyBrU1m63yYyHYM8VYohBdxjCQ+ZHfTsDhrB9s12VQmgDXCroEdBK"
    "yarcvPxwsdxtPuVB5b2/W4DnXFmhCbWhIgKqmhhqHKlp4BoCrb2vWvaJk1JzuGOrMmcUkyzizIOS"
    "kR8ZGpPfrk5IoQebysFUkuOcRcsMRr73zddV+YEhodOMpbbFWuMAPBpvMy9ML2Vxi/SwEVrJHYdu"
    "6No1N7E0LNfoVfP9c7wVmOV3P5HWsCxF/Qs7pgneWi0caTQoIiqnSSW8J5ZBLblWDCjDj158uY04"
    "KaJrSVWjq0CkpUCEtYo45hyxlbGmFsp75spYvkXnaX0kgKhIUy43Fa+1ppa4UHEihKfEeeWJ4ZVv"
    "uDNeSlEOJCJCpZtcbtejIWZCEbSDc85JV7dIl6sSp+gWIPQg6HZ3Ic9hmlRuzqncRodZwzPeJXR2"
    "v6WNjt6x7l2bhGF4g1sMvCWeiIuRxQ4pkOq+6Yjl6Y9f+7tneSf5esqINAHkMl0kSrIphKGfYXSd"
    "Hzv2kxTmip6dwXWxD8Uj3OLwk/3G1kPH7dxU3A5R+3sE+x7jCd5TLK+zMMX19xgxNN2MzeAkd+yd"
    "FMm+2K9Kzo7X0UisThtiRtH3yA2YrQj0/lCW3ADNdhYRv/jX47krZz/ZDQA5T9OssmN09nT4KfFS"
    "frwIuvK42hEO1hGBnYId6jihddVoITVn3oyhNgymn7FGbIpsH4s94VSYcyqMOdW2NQJqNONSGDvn"
    "1H8I/h46pdC+OqZodnZEikM2JQBI2O+oXnK9FPxMG8YUYx9PHEEf+qAfhf72g8vXb29iMv96/ehs"
    "8tDqkXb0uHlQLehILWJjXt7cDW7uYbmJNnAmHJWCBBOJWduGmLquiaPgfF1LoRo+1gYIPlgQDalr"
    "LfALyYiDqCaBKUmZUEE/ThuaUIeGckEYc4YILlGOg7WkAQEBhRo1CqbacJJXD333tQORPE2WM86K"
    "6doPc3fkmgFjHVOY6IVO2GXGGyfbMh+Ce6Pn9lyq7YUqBznKS/C/uMm7+70qtc7eundHL4t0in++"
    "OHprn5xy2nNAcs8Bf1ZSq/KgHWelZV77+IHpSWU1msNWn22l+M+DcLYyOAiXXXLYFVwvuxSZR6do"
    "4mj9B7k/Ovejk3JAFAEARJgAAAJ4fTxVQ2rD7g47iEMgtsIEleD+gNpkaggUwmYF2HAlu1wbfbis"
    "nY0+VDOGKUb4TUnEYYo+OOht9LF7AAClDkqhAKKhihIACpQSIACjk3AAFACFNZgAAAI="
)
UDT_STRUCT_BLOB = base64.b64decode(
    "eH1mBSsThVbJasMwEP0V47uwVksqcSAJgfZUKCXXImuBQsGlSYs/vzOW7DjNoSfZWkaaN2/mzf+V"
    "0dwXxtuAbG8UqGqyBpXY4fsQ31z3gPI5TgyY6MY1SVSeWpLawt6XA+ykRnOhpLELD4qgdPXb/ul0"
    "fMjNSpN0HwAeRwSzjkitKemlE4T6PmqptODBlPKDrVIcL7yrM6QIc1maeEFHy6bZPbxpCPGjq08c"
    "CjbNXCkpNJ9lAhumgizoCEjaZfWTdQtdoeNemB1VB8Ts9QuKFIBc+W/gP3BEOqokSaYX8HgbifHe"
    "E0eZC94r2UYBhx7fzxj1Cm2nkCyTkXivJZxQnDgWArGJt4py2SbtagxGM9+0vaYz6svfyhyTT5EK"
    "STh3hkihPDHJWhKZZEm01ivB6lXBRydKCiJmGL9MwbFk10JhNeHzjEdyxtnpYUWdq/Mau2GN3QI0"
    "QnwP4VANk010shiDL/QNhsXXRazWtMxty2J0Z3eqPRzbeoVR3gJj9Zm9++lqrfNt89r1lmbquzbN"
    "9bZ55jZ1tr/VlwVco5NyQBQBADyYAAACeH08VUNqw+4OO4hDILbCBJXg/oDaZGoIFMJmBdhwJbsK"
    "G324rJ2NPlQzkAUONBt97FYDALHHMzEAoqGKDgADlA4gAKOTcAAUAIh2mAAAAg=="
)

# Comments without a key or a text, which are skipped
SKIPPED = (
    "<InterfaceLineComments>"
    '<Comment UId="1" RefID="10"><DictEntry Language="en-US">GRAPH7_INTERLOCK_ERROR</DictEntry></Comment>'
    '<Comment Path="51"><DictEntry Language="en-US">kept</DictEntry><DictEntry Language="de-DE"/></Comment>'
    '<Comment Path="52"><DictEntry Language="en-US"></DictEntry><DictEntry Language="de-DE"> </DictEntry></Comment>'
    '<Comment Path="53"><DictEntry Language="de-DE"/></Comment>'
    "</InterfaceLineComments>"
)
THREE_INTS = (
    '<BlockInterface><Part Kind="DBSource" Block="DB1"><Payload><Root>'
    '<Member ID="51" Name="a" RID="0x02000005" /><Member ID="52" Name="b" RID="0x02000005" />'
    '<Member ID="53" Name="c" RID="0x02000005" /></Root></Payload></Part></BlockInterface>'
)
truncated_db2 = compress(docs.DB2_INTERFACE, docs.INTERFACE)
DB1_ONLY = [(docs.DB1, DB_CLASS, "DB1")]
UNLIMITED = 1_000_000

CASES: list[tuple[str, int, int, bytes]] = [
    ("documents", UNLIMITED, 64, program_reply(OBJECTS, PAYLOADS)),
    ("documents_max_comments_3", 3, 64, program_reply(OBJECTS, PAYLOADS)),
    ("documents_corrupt_db2", UNLIMITED, 64, program_reply(OBJECTS, {**PAYLOADS, docs.DB2: truncated_db2[: len(truncated_db2) // 2]})),
    ("nested", UNLIMITED, 64, program_reply(NESTED_OBJECTS, NESTED_PAYLOADS)),
    ("nested_max_depth_2", UNLIMITED, 2, program_reply(NESTED_OBJECTS, NESTED_PAYLOADS)),
    ("nested_max_depth_1", UNLIMITED, 1, program_reply(NESTED_OBJECTS, NESTED_PAYLOADS)),
    (
        "alias",
        UNLIMITED,
        64,
        program_reply(
            [(docs.DB1, DB_CLASS, "DB1"), (docs.MOTOR, FB_CLASS, "Lib")],
            {
                docs.DB1: compress(ALIAS_DB, docs.INTERFACE),
                docs.MOTOR: compress(LIB, docs.INTERFACE) + compress(COMMENT.format("From Lib"), docs.LINE_COMMENTS),
            },
        ),
    ),
    (
        "s7_1500_struct_udt",
        UNLIMITED,
        64,
        program_reply(
            [(0x8A0E0026, DB_CLASS, "DB_StructUdt"), (0x89FD0007, UDT_CLASS, "Struct")],
            {0x8A0E0026: DB_STRUCT_UDT_BLOB, 0x89FD0007: UDT_STRUCT_BLOB},
        ),
    ),
    (
        "skipped_entries",
        UNLIMITED,
        64,
        program_reply(DB1_ONLY, {docs.DB1: compress(THREE_INTS, docs.INTERFACE) + compress(SKIPPED, docs.LINE_COMMENTS)}),
    ),
    ("truncated_reply", UNLIMITED, 64, program_reply(OBJECTS, PAYLOADS)[:200]),
    ("no_documents", UNLIMITED, 64, program_reply(OBJECTS, {})),
]


def main() -> None:
    for name, max_comments, max_depth, reply in CASES:
        print(f"case\t{name}\t{max_comments}\t{max_depth}\t{reply.hex()}")
        try:
            collector = CommentCollector()
            collector.add(reply)
            comments = collector.resolve(max_comments=max_comments, max_depth=max_depth)
        except ValueError:
            print("error")
        else:
            print("present\t" + ",".join(comments.languages_present))
            for entry in sorted(comments):
                texts = "|".join(f"{language}={text}" for language, text in comments.languages(entry).items())
                print(f"{entry}\t{texts}")
        print()


if __name__ == "__main__":
    main()
