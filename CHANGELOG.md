# Changelog

## 0.2.0 (2026-12-23)

- An S7-1200 that names no public key, as a CPU 1215C on FW V4.0 (6ES7 215-1HG40-0XB0) does, now
  connects: the client tries the bundled S7-1200 keys and signs with the key inside the SecurityKey
  blob, as s7commplus does (gijzelaerr/s7commplus-python#335). Checked on
  that CPU, read-only: the tag list and 20 tag values equal those of the Python client.
- `Browse`, `ListDatablocks` and `ProgramObject.IsDatablock` include technology-object data
  blocks (ClassId 4600), such as a SpeedAxis. New: `Protocol.Ids.TECHNOLOGY_OBJECT_CLASS_RID` and
  the block kind `technology_object`.
- A connection the PLC reset raises `ConnectionLostException` on macOS too, so auto-reconnect
  works there; it raised a bare `SocketException`.
- Fixed: a subscription still waiting to be recreated was silently forgotten when the connection
  was lost a second time, or when another lost subscription had the same old id.
- The conformance corpus is that of s7commplus-lean v0.3.0.

## 0.1.0 (2026-12-21)

First release: a .NET 8 and .NET 10 port of the s7commplus-python client.

- Plain V1, V1 SessionKey (S7-1200, S7-1500 and PLCSIM key families, with key probing and
  renewal), V3 integrity and TLS 1.3 (V2/V3) sessions; legacy and new password legitimation,
  UMAC users.
- Data block and area reads and writes, split to the PLC's request limits.
- Browsing, tags by name, typed values (structs, arrays, DTL), the tag catalog refresh.
- Data subscriptions with callbacks, alarms, CPU state, RUN/STOP, identification and clock.
- Program objects, block properties, explore XML and TIA comments; the LGPL preset dictionaries
  in the separate `S7CommPlus.ZlibDictionaries` package.
- Reconnect, resubscribe and auto-reconnect for reads.
- A decoder oracle that passes all 44 kinds of the s7commplus-lean conformance corpus.
