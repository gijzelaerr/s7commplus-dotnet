# Changelog

## 0.5.0 (2027-01-02)

- A V1 SessionKey session with a password echoes a SystemOMS version above 704 as 704. An S7-1200 on FW V4.7
  reports 897 and refuses the password otherwise (gijzelaerr/s7commplus-python#353, which reports it for a CPU 1214C).
  Tested against the emulator only, not on a PLC.
- `GetStationNameAsync` reads the CPU's name in the TIA project and `GetNetworkParametersAsync` the IP address, subnet mask, router and
  PROFINET device name of its interface X1, as s7commplus-python does.
- A type-safe BLOB with flags 0, which attribute 7921 of a PLC's CPU object is, decodes. It made a read of every
  attribute of that object fail.

## 0.4.0 (2027-01-02)

- The client asks the PLC for no ServerSession.Role. It asked for role 1, which TIA Portal uses, and
  an S7-1200 was reported to refuse one of the two while the other is connected
  (gijzelaerr/s7commplus-python#11). `S7CommPlusClientOptions.SessionRole` asks for a role; 1 is the old behaviour.
- `GetIdentificationAsync` works on a CPU with no project loaded. Such a CPU answers the I&M1 to I&M3 reads with empty
  records, which was an error; their fields are now null (gijzelaerr/s7commplus-python#352).
- New, as in s7commplus-python (gijzelaerr/s7commplus-python#357 to #365):
  - `Tag.Retain`, `Accessible`, `Writable` and `Visible` say whether a tag is retentive and what an HMI may do with it,
    `ProgramObject` and `BlockProperties` have `BlockType` (with SFB and SFC) and `IsFailsafe`, and `FindBlockAsync` finds a
    block by type and name or number.
  - `GetCycleTimeAsync`, `GetMemoryUsageAsync` and `GetCommunicationLimitsAsync`.
  - `TakeSnapshotAsync` reads every value of a data block at once; `LoadSnapshotAsync` and `ResetToStartValuesAsync` write a
    snapshot or the start values back. They need the option `SessionRole` 1, and no S7-1200 is known to accept them.
  - `GetTextListsAsync`, `GetLanguagesAsync`, `GetAlarmTextsAsync` and `GetAlarmClassesAsync` read the texts the PLC holds,
    `Alarm.Display` the class and priority of an alarm. `GetAlarmsAsync` and the alarm notifications take the text lists to
    fill in their texts.
  - `GetProgramStructureAsync` reads the folders the blocks are in.
  - `GetTracesAsync`, `GetStoredTracesAsync`, `CreateTraceAsync`, `SetTraceEnabledAsync`, `DeleteTraceAsync` and
    `DeleteStoredTraceAsync`, and `CreateBlockWatchAsync`, `ReceiveBlockWatchResultAsync` and `DeleteBlockWatchAsync`.
    Installing these jobs, and loading a snapshot with this library, has run on the emulator only, never on a PLC.
- Alarm texts of system diagnostics alarms, such as `@3W%d@`, are filled in, and `%x` shows a negative integer as the
  unsigned number of its bytes.
- An array with the flags 0x20 is read, as an S7-1500 sends its project languages.
- A negative SINT attribute of an object is read as negative.
- `BrowseAsync` reads the type information of all data blocks in one request per 50
  blocks, where it sent a request for each.

## 0.3.0 (2026-12-25)

**This release changes the whole public API.** The protocol code is the same; every program that uses the library needs
changes, which the table below lists.

- Every operation is an async method with a `CancellationToken`, and notifications come as an `IAsyncEnumerable`. There are
  no blocking methods and no callbacks any more.
- Properties, `TimeSpan` and enums replace Java-style getters, milliseconds and number constants. Results are read-only.
- The exceptions derive from `S7CommPlusException`, which is no longer an `IOException`, and none shares its name with
  a .NET one.
- Only the client and the types it takes and returns are public. The codecs, `Connection`, the TLS and transport classes,
  `Explore` and `RequestOperatingState` are internal.
- The public API has nullable annotations.
- **Security:** TLS needs a check of the PLC's certificate. `TlsOptions` with neither `CaCertificateFile` nor
  `CertificateFingerprint` accepted any certificate; now the client refuses it unless `AllowUntrustedCertificate` is set.
- **Security:** with `CaCertificateFile` the PLC's certificate must also name the host or IP address the client connects to
  (as a subject alternative name), as in the Python client. Before, any certificate of that CA was accepted for any PLC.
  A PLC whose certificate names another address no longer connects this way; use `CertificateFingerprint`.
- A write that the PLC refuses for some items raises `S7CommPlusWriteException`, which lists them; the methods that returned
  a dictionary of errors return nothing.

Upgrade notes, where `client` is the client:

| 0.2.0 | 0.3.0 |
| --- | --- |
| `new Client()`, `Connect(host, port, options, password, username)` | `new S7CommPlusClient(host, options)`, `ConnectAsync()` |
| `Connection.Options`: `Timeout`, `RequestTimeout`, `ExploreTimeout`, `Tls` | `S7CommPlusClientOptions`: `ConnectTimeout`, `RequestTimeout`, `BrowseTimeout`, `Tls`, and `Port`, `Password`, `Username` |
| `client.ConnectionType(...)`, `MaxItemsPerRequest(...)`, `MaxRequestBytes(...)`, `AutoReconnect(...)`, `AutoRefreshTags(...)` | Properties of `S7CommPlusClientOptions` |
| `ConnectionType.HMI`, `ES`, `PG` | `ConnectionType.Hmi`, `EngineeringStation`, `ProgrammingDevice` |
| `TlsOptions`: `CaCertificates`, `PinnedFingerprint`, `ClientCertificate` | `CaCertificateFile`, `CertificateFingerprint`, `ClientCertificateFile` and `ClientKeyFile` |
| `Dispose()`, `Close()` | `await using`, `CloseAsync()` |
| `Connected()`, `TlsActive()`, `SecuredSession()` | `IsConnected`, `IsTlsActive`, `IsSecuredSession` |
| `ServerSessionRoles`, `SessionOmsVersion()`, `PeerCertificateFingerprint()` | `SessionRoles`, `OmsVersion`, `CertificateFingerprint` (hexadecimal) |
| `DbRead`, `DbWrite`, `DbReadMulti`, `DbWriteMulti` | `ReadDbAsync`, `WriteDbAsync` |
| `Client.DbRange`, `Client.DbChunk` | `DbRange`, `DbWrite` |
| `ReadArea(rid, ...)`, `WriteArea(rid, ...)` | `ReadAreaAsync(PlcArea, ...)`, `WriteAreaAsync(PlcArea, ...)` |
| `ReadSymbolicMulti`, `WriteSymbolicMulti` | `ReadSymbolicAsync`, `WriteSymbolicAsync` |
| `Browse`, `ResolveTag`, `Members` | `BrowseAsync`, `GetTagAsync`, `GetMembersAsync` |
| `RefreshCachesIfProgramChanged`, `InvalidateTagCatalog` | `RefreshTagsIfProgramChangedAsync`, `InvalidateTags` |
| `ReadTag(s)`, `WriteTag(s)`, `ReadValue(s)`, `WriteValue(s)` | The same with `Async` |
| `Tag`: `Softdatatype`, `OptAddress`, `OptBitOffset`, `NonoptAddress`, `NonoptBitOffset` | `DataTypeId`, `OptimizedOffset`, `OptimizedBitOffset`, `StandardOffset`, `StandardBitOffset` |
| `ProgramObjects`, `ListDatablocks`, `BlockProperties(..., "FB")` | `GetProgramObjectsAsync`, `GetDataBlocksAsync`, `GetBlockPropertiesAsync(..., BlockType.FunctionBlock)` |
| `ExploreXml`, `GetComments`, `Blobs.LoadDictionaries` | `ReadObjectXmlAsync`, `GetCommentsAsync`, `S7CommPlusClient.LoadZlibDictionaries` |
| `Comments`: `Languages(name)`, `LanguagesPresent()` | `GetTexts(name)`, `Languages` |
| `CreateSubscription`, `SubscribeTags`, `CreateSubscriptions`, `DeleteSubscription` | `SubscribeAsync`, `SubscribeManyAsync`, `UnsubscribeAsync` |
| `ReceiveSubscriptionNotification(id, ms)`, `AddSubscriptionCallback` | `ReceiveNotificationAsync(id, TimeSpan)`, `ReadNotificationsAsync` |
| `CreateAlarmSubscription`, `DeleteAlarmSubscription`, `ReceiveAlarmNotification` | `SubscribeAlarmsAsync`, `UnsubscribeAlarmsAsync`, `ReceiveAlarmNotificationAsync` or `ReadAlarmNotificationsAsync` |
| `ReadAlarms`, `Resubscribe`, `Reconnect`, `Authenticate` | `GetAlarmsAsync`, `ResubscribeAsync`, `ReconnectAsync`, `AuthenticateAsync` |
| `GetCpuState()` with `"RUN"`, `SetPlcOperatingState(PlcInfo.STOP, ms)` | `GetCpuStateAsync` with `CpuState.Run`, `StopCpuAsync` and `StartCpuAsync` |
| `ReadIdentification`, `GetPlcTime`, `SetPlcTime` | `GetIdentificationAsync`, `GetClockAsync`, `SetClockAsync` |
| `S7CommPlusException.TimeoutException` and the other nested exceptions | `S7CommPlusTimeoutException` and so on |

Fixes:

- A wait for a subscription or alarm notification that times out no longer ends the session, and others can read, write and
  close the client while one waits.
- A data block number outside 1 to 65535 raises `ArgumentException`. It wrapped around before: a write to DB 65543 wrote to
  DB 7.
- A reconnect legitimates again with the password that was last accepted; the new session had no password before.
- A connect or reconnect whose password the PLC refuses closes the session; it stayed open without the access that was
  asked for.
- Connecting by host name tries every address of the name; on .NET 8 on Linux it failed with a
  `PlatformNotSupportedException` when the first one did not answer.
- A TLS session that the PLC ends raises `S7CommPlusConnectionLostException`, so auto-reconnect works there.
- A reply that cannot be read or does not belong to the request closes the session, so the next call reconnects or says so;
  before, every later request on it could fail.
- Structures nested deeper than 64 levels raise an exception instead of ending the process with a stack overflow.
- The timeout bounds a whole reply. It restarted with every read, so a reply that trickled in could hold a call for minutes.
- A read of many items or tags sends up to 8 of the requests it is split into at once instead of waiting for each reply.
  Reading 800 values from lab PLCs over a VPN went from 3348 to 759 ms on an S7-1512SP, 3086 to 456 ms on an S7-1511-1
  (TLS) and 5706 to 2718 ms on an S7-1215C. `S7CommPlusClientOptions.MaxParallelRequests` changes the number; 1 is the old behaviour.
  Writes still go one at a time.
- Connecting with a V1 SessionKey takes about 20 ms less CPU time.
- A reply in several fragments whose later fragments each carry only an HMAC of their own is accepted from an S7-1200 only.
  S7-1500 controllers and S7-PLCSIM chain the HMACs of a reply, so theirs must.
- A read of a byte range whose answer is not the size that was asked for fails with an `S7CommPlusException`
  instead of returning the bytes.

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
