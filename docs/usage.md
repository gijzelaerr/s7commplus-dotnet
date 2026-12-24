# Usage guide

All operations live on `S7CommPlus.Client`. A client holds one session; dispose it (or call
`Close()`) when you are done. Methods throw an `S7CommPlusException` (an `IOException`), or one of
its nested subclasses, when the connection or the PLC fails, and `ArgumentException` for a value
the PLC type cannot hold.

> Test only against an isolated, non-safety-critical controller. This library has not been run
> against a real PLC yet.

## Connecting

```csharp
using Client client = new Client();
client.Connect("192.168.1.10", 102);
Console.WriteLine(client.DeviceInfo()); // order number, firmware, module name
```

The client picks the session type from what the PLC offers:

| PLC firmware | Session |
| --- | --- |
| S7-1200 before V4.3, S7-1500 before V2.9 | V1 with the SessionKey handshake (frames sealed with HMAC-SHA256) |
| S7-1200 from V4.3, S7-1500 from V2.9 | TLS 1.3 (V2/V3), when you pass `TlsOptions` |

`Connection.Options` sets timeouts and TLS:

```csharp
Connection.Options options = new Connection.Options()
    .Timeout(5000)          // connect and session setup, milliseconds
    .RequestTimeout(10000)  // each request afterwards
    .ExploreTimeout(30000); // browsing, which large programs answer slowly
client.Connect("192.168.1.10", 102, options);
```

`client.ConnectionType(ConnectionType.PG)` connects as a programming device instead of an HMI.

### TLS

TLS runs inside the COTP data frames, so it is BouncyCastle's TLS 1.3 client rather than
`SslStream`, which cannot export the RFC 8446 keying material the password legitimation needs.

```csharp
TlsOptions tls = new TlsOptions().CaCertificates("plc-ca.pem");
client.Connect("192.168.1.10", 102, new Connection.Options().Tls(tls));
```

The certificate must chain to that CA and name the host or IP address given to `Connect`.

Without a CA or a pinned fingerprint the PLC's certificate is not verified, as in s7commplus
(PLCs present self-signed certificates). Pin it instead with
`new TlsOptions().PinnedFingerprint(hex)` (the SHA-256 of the certificate);
`client.PeerCertificateFingerprint()` returns the fingerprint of the certificate the PLC presented
on a first, trusted connection. `TlsOptions.ClientCertificate(certPem, keyPem)` adds a client
certificate.

### Passwords

```csharp
client.Connect("192.168.1.10", 102, options, "secret", "");         // access-level password
client.Connect("192.168.1.10", 102, options, "secret", "operator"); // user management (UMAC), TLS only
client.Authenticate("secret", "");                                  // later, on a TLS session
```

On a V1 session the password goes with the SessionKey legitimation; on TLS the client picks the
legacy or the newer legitimation from the PLC's firmware.

## Data blocks and areas

```csharp
byte[] bytes = client.DbRead(1, 0, 16);
client.DbWrite(1, 4, new byte[] {0, 42});

List<byte[]> many = client.DbReadMulti(new List<Client.DbRange> {
    new Client.DbRange(1, 0, 4),
    new Client.DbRange(2, 10, 2),
});

byte[] markers = client.ReadArea(Protocol.Ids.NATIVE_THE_M_AREA_RID, 0, 8);
```

Multi-item requests are split to fit the PLC's limits: `MaxItemsPerRequest()` (50) items and
`MaxRequestBytes()` (900) bytes per request by default.

## Tags and typed values

`Browse()` lists the tags of the data blocks (with optimized access too) and of the I, Q and M
areas, with their types and addresses:

```csharp
foreach (Tag tag in client.Browse()) {
    Console.WriteLine(tag.Name + " " + tag.DataType);
}
```

Read and write by name, as raw bytes or as .NET values:

```csharp
object speed = client.ReadValue("Motor.Speed");   // long, float, double, bool, string, DateTime...
client.WriteValue("Motor.Setpoint", 1500);
var recipe = (Dictionary<string, object>) client.ReadValue("Recipe"); // structs as dictionaries
List<object> values = client.ReadValues(new List<string> {"Motor.Speed", "Motor.Running"});

byte[] raw = client.ReadTag("Motor.Speed");
```

BOOL maps to `bool`; integers to `long` (`ulong` for LWORD and ULINT); REAL to `float` and LREAL
to `double`; strings to `string`; DATE to `DateOnly`; TIME, LTIME and S5TIME to `TimeSpan`;
TIME_OF_DAY and LTOD to `TimeOnly`; DATE_AND_TIME, LDT and DTL to `DateTime`; structs to
`Dictionary<string, object>` and arrays to `List<object>`. The .NET time types count in 100 ns
ticks, so nanoseconds are rounded down to whole ticks. The `Values` documentation lists every type.

After a download to the PLC, `RefreshCachesIfProgramChanged()` rebrowses; `AutoRefreshTags(true)`
does so automatically when a name is unknown or a read fails.

### Program information

```csharp
List<Client.ProgramObject> dbs = client.ListDatablocks();
BlockProperties props = client.BlockProperties("Motor");   // sizes, times, title, comment
Comments comments = client.GetComments();
string? text = comments.Find("Motor.Speed", "en-US");      // TIA Portal comments, per language
```

Comments and block interface descriptions arrive zlib-compressed against Siemens preset
dictionaries. Those dictionaries come from thomas-v2/S7CommPlusDriver under the LGPL-3.0, so they
are not in the `S7CommPlus` package. Add them as a second package:

```console
dotnet add package S7CommPlus.ZlibDictionaries
```

or load them from a folder with `Blobs.LoadDictionaries("zlib_dicts")`. Without them,
`GetComments()` returns no comments and logs a warning once.

## Subscriptions

```csharp
long id = client.SubscribeTags(new List<string> {"Motor.Speed", "Motor.Running"});
Subscriptions.Notification n = client.ReceiveSubscriptionNotification(id, 5000);
byte[] speed = n.Values[1L]; // values are keyed by item position, from 1
client.DeleteSubscription(id);
```

When nothing comes in time it raises `S7CommPlusException.TimeoutException` and the session stays
open. Other threads can use the client during the wait.

`AddSubscriptionCallback(id, callback)` delivers notifications to a callback instead.
`CreateSubscriptions(items)` spreads many items over several subscriptions.

## Alarms

```csharp
List<Alarms.Alarm> active = client.ReadAlarms(new[] {1033L}); // texts in en-US
long alarmSub = client.CreateAlarmSubscription();
Alarms.Notification alarm = client.ReceiveAlarmNotification(new[] {1033L}, 5000);
```

## CPU

```csharp
string state = client.GetCpuState();                      // "RUN", "STOP", ...
PlcInfo.Identification id = client.ReadIdentification(); // I&M data, module name
DateTimeOffset now = client.GetPlcTime();
client.SetPlcTime(DateTimeOffset.UtcNow);
client.SetPlcOperatingState(PlcInfo.STOP, 5000);          // and PlcInfo.RUN
```

## Reconnecting

`Reconnect()` opens a new session with the parameters and password of the last `Connect` (or
`Authenticate`), and
`Resubscribe()` recreates the subscriptions the old session lost. With `AutoReconnect(true)` a
read that finds the connection lost reconnects and runs once more. Writes are never retried.

## Session information

After connecting: `SessionId()`, `ProtocolVersion()`, `TlsActive()`, `SecuredSession()`,
`ServerSessionRoles`, `SessionOmsVersion()`, `DeviceInfo()`, `ProtectionLevel()` and
`SessionKeyFingerprint()`.

## Logging

The library logs through Microsoft.Extensions.Logging. Set the factory once at startup:

```csharp
S7CommPlusLogging.LoggerFactory = LoggerFactory.Create(builder => builder.AddConsole());
```

Passwords, session keys and decrypted authentication material are never logged.

## Not implemented

Block upload and download, as in s7commplus.
