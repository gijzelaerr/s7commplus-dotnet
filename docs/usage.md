# Usage guide

All operations are async methods of `S7CommPlusClient`. A client holds one session, and any number of tasks may use it at
the same time: the PLC gets one request after the other. Dispose the client when you are done with it.

> Test only against an isolated, non-safety-critical controller. On real PLCs it
> has been tested with reads only.

## Connecting

```csharp
await using var client = new S7CommPlusClient("192.168.1.10");
await client.ConnectAsync();
Console.WriteLine(client.DeviceInfo); // order number, firmware, module name
```

The client picks the session type from what the PLC offers:

| PLC firmware | Session |
| --- | --- |
| S7-1200 before V4.3, S7-1500 before V2.9 | V1 with the SessionKey handshake (frames sealed with HMAC-SHA256) |
| S7-1200 from V4.3, S7-1500 from V2.9 | TLS 1.3 (V2/V3), when you set `Tls` |

`S7CommPlusClientOptions` sets everything else:

```csharp
var options = new S7CommPlusClientOptions {
    ConnectTimeout = TimeSpan.FromSeconds(5),
    RequestTimeout = TimeSpan.FromSeconds(10),
    BrowseTimeout = TimeSpan.FromSeconds(30), // for large programs, which the PLC describes slowly
    ConnectionType = ConnectionType.Hmi,
};
await using var client = new S7CommPlusClient("192.168.1.10", options);
```

### TLS

```csharp
var options = new S7CommPlusClientOptions {
    Tls = new TlsOptions { CaCertificateFile = "plc-ca.pem" },
};
```

The certificate must chain to that CA and name the host or IP address you connect to. A PLC with a self-signed certificate
is checked by its fingerprint instead:

```csharp
Tls = new TlsOptions { CertificateFingerprint = "3A5F..." } // SHA-256, in hexadecimal
```

To learn the fingerprint, connect once over a network you trust with `AllowUntrustedCertificate = true` and read
`client.CertificateFingerprint`. The client refuses `TlsOptions` that set none of the three. `ClientCertificateFile` and
`ClientKeyFile` add a client certificate.

TLS runs inside the COTP data frames, so it is BouncyCastle's TLS 1.3 client rather than `SslStream`, which cannot export
the RFC 8446 keying material the password legitimation needs.

### Passwords

```csharp
new S7CommPlusClientOptions { Password = "secret" };                          // access-level password
new S7CommPlusClientOptions { Password = "secret", Username = "operator", Tls = tls }; // user management (UMAC), TLS only
await client.AuthenticateAsync("secret");                                     // later, on a TLS session
```

On a V1 session the password goes with the SessionKey legitimation; on TLS the client picks the legacy or the newer
legitimation from the PLC's firmware. A PLC that refuses the password raises `S7CommPlusAuthenticationException`.

## Cancellation and errors

Every method takes a `CancellationToken`. Canceling a call that waits its turn does nothing to the session; canceling one
while the PLC has its request, or letting it time out, closes the session, because the reply would arrive later. A wait
for a notification can be canceled freely.

| Exception | When |
| --- | --- |
| `S7CommPlusException` | The base of all below: the connection or the PLC failed |
| `S7CommPlusConnectionLostException` | The connection is gone; connect again |
| `S7CommPlusTimeoutException` | The PLC did not answer, or no notification came, in time |
| `S7CommPlusAuthenticationException` | The PLC refused the password |
| `S7CommPlusReturnValueException` | The PLC refused a request; `ReturnValue` is its code |
| `S7CommPlusWriteException` | The PLC refused items of a write; `Errors` lists them, the others were written |
| `S7CommPlusWriteInterruptedException` | A write that took several requests failed after the first |
| `S7CommPlusUnknownTagException` | The program has no tag of that name |

A bad argument raises an `ArgumentException`, and a call before `ConnectAsync` an `InvalidOperationException`.

## Data blocks and areas

```csharp
byte[] bytes = await client.ReadDbAsync(1, 0, 16);
await client.WriteDbAsync(1, 4, [0, 42]);

IReadOnlyList<byte[]?> many = await client.ReadDbAsync([
    new DbRange(1, 0, 4),
    new DbRange(2, 10, 2),
]); // null for a range the PLC could not read

byte[] markers = await client.ReadAreaAsync(PlcArea.Markers, 0, 8);
```

This works for data blocks with standard access; the others are read by tag name.

Batches are split to fit the PLC's limits: `MaxItemsPerRequest` (50) items and `MaxRequestBytes` (900) bytes per request by
default. A batch that is split is not atomic.

## Tags and typed values

`BrowseAsync` lists the tags of the data blocks (with optimized access too) and of the inputs, outputs, markers, counters
and timers, with their types and addresses:

```csharp
foreach (Tag tag in await client.BrowseAsync()) {
    Console.WriteLine(tag.Name + " " + tag.DataType);
}
```

Read and write by name, as .NET values or as raw bytes:

```csharp
object speed = await client.ReadValueAsync("Motor.Speed"); // long, float, double, bool, string, DateTime...
await client.WriteValueAsync("Motor.Setpoint", 1500);
var recipe = (Dictionary<string, object>) await client.ReadValueAsync("Recipe"); // structures as dictionaries
IReadOnlyList<object> values = await client.ReadValuesAsync(["Motor.Speed", "Motor.Running"]);

byte[] raw = await client.ReadTagAsync("Motor.Speed");
```

| PLC type | .NET type |
| --- | --- |
| BOOL | `bool` |
| Integers, BYTE, WORD, DWORD | `long` |
| LWORD, ULINT | `ulong` |
| REAL, LREAL | `float`, `double` |
| CHAR, WCHAR, STRING, WSTRING | `string` |
| DATE | `DateOnly` |
| TIME, LTIME, S5TIME | `TimeSpan` |
| TIME_OF_DAY, LTOD | `TimeOnly` |
| DATE_AND_TIME, LDT, DTL | `DateTime` |
| Structure, UDT | `Dictionary<string, object>` |
| Array | `List<object>` |

The .NET time types count in 100 ns ticks, so nanoseconds are rounded down to whole ticks.

The client remembers the addresses that a browse found. After a download to the PLC they may belong to other tags, so call
`RefreshTagsIfProgramChangedAsync` before writing by name. With the option `AutoRefreshTags` the client does that by itself
when a name is unknown or a read fails, but not for a write.

`Tag.Retain`, `Accessible`, `Writable` and `Visible` have what TIA Portal's block editor shows for a tag.

### Snapshots

```csharp
DataBlockSnapshot snapshot = await client.TakeSnapshotAsync(1); // every value of DB1
await client.LoadSnapshotAsync(snapshot);                       // writes them back, over every value of the block
await client.ResetToStartValuesAsync(1);
```

Loading and resetting need a client with the option `SessionRole = 1`. A CPU 1511-1 PN (V2.9.9) and a CPU 1512SP F-1 PN
(V4.1.6) accept them so, a CPU 1211C (V4.7) does not. A part of a block that does not fit in one request is refused before
anything is written.

### Program information

```csharp
IReadOnlyList<ProgramObject> dbs = await client.GetDataBlocksAsync();
BlockProperties props = await client.GetBlockPropertiesAsync("Motor"); // sizes, times, title, comment
BlockProperties main = await client.GetBlockPropertiesAsync(1, BlockType.OrganizationBlock);
Comments comments = await client.GetCommentsAsync();
string? text = comments.Find("Motor.Speed", "en-US"); // TIA Portal comments, per language
uint id = await client.FindBlockAsync("Main", BlockType.OrganizationBlock); // its object id
ProgramStructure structure = await client.GetProgramStructureAsync(); // blocks and tag tables with their folders (experimental)
```

`ProgramObject` and `BlockProperties` say with `BlockType` and `IsFailsafe` what kind of block it is.

Comments and block interface descriptions arrive zlib-compressed against Siemens preset
dictionaries. Those dictionaries come from thomas-v2/S7CommPlusDriver under the LGPL-3.0, so they
are not in the `S7CommPlus` package. Add them as a second package:

```console
dotnet add package S7CommPlus.ZlibDictionaries
```

or load them from a folder with `S7CommPlusClient.LoadZlibDictionaries("zlib_dicts")`. Without them,
`GetCommentsAsync` returns no comments and logs a warning once.

## Subscriptions

```csharp
uint id = await client.SubscribeAsync(["Motor.Speed", "Motor.Running"],
        new SubscriptionOptions { CycleTime = TimeSpan.FromMilliseconds(250) });
await foreach (SubscriptionNotification n in client.ReadNotificationsAsync(id, stoppingToken)) {
    if (n.Values.TryGetValue(1, out byte[]? speed)) { // keyed by position, from 1; only what changed
        Console.WriteLine(Convert.ToHexString(speed));
    }
}
await client.UnsubscribeAsync(id);
```

`ReceiveNotificationAsync(id, timeout)` waits for one notification. When none comes in time it raises
`S7CommPlusTimeoutException`, and the session stays open. Other tasks can use the client during a wait.

The client keeps up to `QueueSize` unread notifications for a subscription and then drops the oldest;
`GetSubscriptionDiagnostics(id)` counts those. One subscription holds about 40 variables;
`SubscribeManyAsync` spreads more over several.

Someone has to read: the client asks the PLC for more notifications as they come in, so without a reader the PLC stops
sending after `CreditLimit` notifications.

## Alarms

```csharp
IReadOnlyList<Alarm> active = await client.GetAlarmsAsync([1033]); // texts in en-US
await client.SubscribeAlarmsAsync();
await foreach (AlarmNotification n in client.ReadAlarmNotificationsAsync(stoppingToken)) {
    foreach (Alarm alarm in n.Alarms) {
        Console.WriteLine($"{alarm.Timestamp} {alarm.State} {alarm.Texts.Values.FirstOrDefault()?.Text}");
    }
}
```

`alarm.Display` has the class, priority and producer of an alarm. The PLC also holds the texts of every alarm it can raise,
its text lists and the alarm classes:

```csharp
TextLists lists = await client.GetTextListsAsync();                  // in every language of GetLanguagesAsync
IReadOnlyList<Alarm> complete = await client.GetAlarmsAsync([1033], lists); // fills in the texts of text lists
IReadOnlyList<ConfiguredAlarm> all = await client.GetAlarmTextsAsync();
IReadOnlyList<AlarmClass> classes = await client.GetAlarmClassesAsync();
```

## CPU

```csharp
CpuState state = await client.GetCpuStateAsync();
CpuIdentification id = await client.GetIdentificationAsync(); // I&M data, module name
DateTimeOffset now = await client.GetClockAsync();
await client.SetClockAsync(DateTimeOffset.UtcNow);
await client.StopCpuAsync(waitFor: TimeSpan.FromSeconds(5)); // and StartCpuAsync
string? station = await client.GetStationNameAsync();          // "PLC_1"
NetworkParameters network = await client.GetNetworkParametersAsync(); // IP address, mask, router, PROFINET device name
CycleTime cycle = await client.GetCycleTimeAsync();
MemoryUsage memory = await client.GetMemoryUsageAsync();
CommunicationLimits limits = await client.GetCommunicationLimitsAsync();
```

## Traces and block watches

Experimental: reading them was tested on PLCs without trace jobs, and installing them never on a PLC.

```csharp
IReadOnlyList<Trace> traces = await client.GetTracesAsync(withResults: true); // trace jobs, with their recordings
IReadOnlyList<StoredTrace> stored = await client.GetStoredTracesAsync();      // measurements on the memory card
```

`CreateTraceAsync`, `SetTraceEnabledAsync`, `DeleteTraceAsync` and `DeleteStoredTraceAsync` change the PLC's trace jobs.
`CreateBlockWatchAsync`, `ReceiveBlockWatchResultAsync` and `DeleteBlockWatchAsync` report the values inside a running
block, as "Monitoring on" does in TIA Portal. What a job records is in byte strings of an unpublished format, which you take
from a trace that TIA Portal made or from a recording of it.

## Reconnecting

`ReconnectAsync` opens a new session with the password that was last accepted, and `ResubscribeAsync` makes the data
subscriptions of the old session again, with new ids. Alarm subscriptions and block watches must be made again.

With the option `AutoReconnect`, a read that finds the connection lost connects again and runs once more, unless
subscriptions depend on the session. A write is never repeated, as the lost one may have reached the PLC.

## Session information

After connecting: `SessionId`, `ProtocolVersion`, `IsTlsActive`, `IsSecuredSession`, `SessionRoles`, `OmsVersion`,
`DeviceInfo`, `ProtectionLevel`, `CertificateFingerprint` and `SessionKeyFingerprint`.

## Logging

The library logs through Microsoft.Extensions.Logging. Set the factory once at startup:

```csharp
S7CommPlusLogging.LoggerFactory = LoggerFactory.Create(builder => builder.AddConsole());
```

Passwords, session keys and decrypted authentication material are never logged.

## Not implemented

Block upload and download, as in s7commplus.
