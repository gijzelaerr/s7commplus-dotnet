# Changelog

## Unreleased

- **Security:** with `TlsOptions.CaCertificates` the PLC's certificate must also name the host or IP
  address given to `Connect` (as a subject alternative name), as in the Python client. Before, any
  certificate of that CA was accepted for any PLC. *Upgrade note:* a PLC whose certificate names
  another address no longer connects this way; pin its certificate with `PinnedFingerprint` instead.
- A wait for a subscription or alarm notification that times out no longer ends the session, and other
  threads can read, write, and close the client while one waits.
- `ReceiveSubscriptionNotification(null, ...)` returns a notification that was already queued.
- A data block number outside 1 to 65535 raises `ArgumentException`. It wrapped around before:
  a write to DB 65543 wrote to DB 7.
- `Reconnect` and auto-reconnect legitimate again with the password given as `Options.Password`, or to
  `Client.Authenticate` once the PLC accepted it; the new session had no password before.
- A connect or reconnect whose password the PLC refuses closes the session; it stayed open
  without the access that was asked for.
- `Connect` by host name tries every address of the name; on .NET 8 on Linux it failed with a
  `PlatformNotSupportedException` when the first one did not answer.
- A TLS session that the PLC ends raises `ConnectionLostException`, so auto-reconnect works there.
- A reply that cannot be read or does not belong to the request closes the session, so the next call
  reconnects or says so; before, every later request on it could fail.
- Structs nested deeper than 64 levels raise `DecodeException` instead of ending the process with a
  stack overflow.
- The timeout bounds a whole reply. It restarted with every read, so a reply that trickled in could
  hold a call for minutes.
- A reply in several fragments whose later fragments each carry only an HMAC of their own is accepted
  from an S7-1200 only. S7-1500 controllers and S7-PLCSIM chain the HMACs of a reply, so theirs must.
  `FragmentHmac` takes the key family.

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
