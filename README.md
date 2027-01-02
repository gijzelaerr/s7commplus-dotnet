# s7commplus-dotnet

[![CI](https://github.com/gijzelaerr/s7commplus-dotnet/actions/workflows/ci.yml/badge.svg)](https://github.com/gijzelaerr/s7commplus-dotnet/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

A pure .NET client for the Siemens S7CommPlus protocol, used by S7-1200 and S7-1500 PLCs.
It targets .NET 8 and .NET 10 and depends only on BouncyCastle (for TLS) and
Microsoft.Extensions.Logging.Abstractions.

It is a port of the Python [s7commplus-python](https://github.com/gijzelaerr/s7commplus-python) client,
with the same features: plain, SessionKey and TLS sessions, password legitimation, data block and
tag access, browsing, typed values, subscriptions, alarms with their text lists, program folders,
data block snapshots, trace jobs, and CPU state, identification, clock, cycle time and memory. Its decoders are checked against the
[s7commplus-lean](https://github.com/gijzelaerr/s7commplus-lean) conformance corpus.

> [!WARNING]
> This is an unofficial implementation, not a Siemens product. It has been tested against the
> s7commplus-python emulator and, for reads only, against real S7-1200 and S7-1500 CPUs. Use it only with an
> isolated, non-safety-critical controller.

## Install

```console
dotnet add package S7CommPlus
```

`S7CommPlus.ZlibDictionaries` (LGPL-3.0) adds the preset dictionaries that TIA comments and
block interface descriptions need; see the [usage guide](docs/usage.md#program-information).

## Quick start

```csharp
using S7CommPlus;

await using var client = new S7CommPlusClient("192.168.1.10");
await client.ConnectAsync();
byte[] data = await client.ReadDbAsync(1, 0, 4);
await client.WriteDbAsync(1, 0, [1, 2, 3, 4]);
object speed = await client.ReadValueAsync("Motor.Speed"); // a name that BrowseAsync lists
```

## Documentation

- [Usage guide](docs/usage.md): connecting, TLS, reading and writing, tags, subscriptions, alarms
- [Development](docs/development.md): building, the emulator tests and the conformance corpus
- [Releasing](docs/releasing.md)
- [Changelog](CHANGELOG.md)

## Feedback

Tried it on a real PLC? [Tell us how it went](https://github.com/gijzelaerr/s7commplus-dotnet/issues/new?template=plc-report.yml),
also when everything worked: it shows which CPUs and firmware versions the library works with. For anything that
fails, open a [bug report](https://github.com/gijzelaerr/s7commplus-dotnet/issues/new?template=bug.yml).

## Related projects

This project is one of a family of open-source Siemens S7 libraries and tools:

**Classic S7 (S7-300/400, and PUT/GET on S7-1200/1500)**

- [python-snap7](https://github.com/gijzelaerr/python-snap7): Python client, server emulator and tools (`pip install python-snap7`).
- [s7-lean](https://github.com/gijzelaerr/s7-lean): Lean 4 implementation with machine-checked codec properties; its conformance corpus checks the other implementations.
- [s7-c](https://github.com/gijzelaerr/s7-c): C11 client, server and tools with a header-only C++17 wrapper.
- [s7-go](https://github.com/gijzelaerr/s7-go): Go client, server and tools.
- [s7-rust](https://github.com/gijzelaerr/s7-rust): Rust client, server and tools.
- [s7-java](https://github.com/gijzelaerr/s7-java): Java client, server and tools.
- [s7-dotnet](https://github.com/gijzelaerr/s7-dotnet): C# client, server and tools for .NET.
- [s7-node](https://github.com/gijzelaerr/s7-node): TypeScript client, server and tools for Node.js.

**S7CommPlus (S7-1200/1500)**

- [s7commplus-python](https://github.com/gijzelaerr/s7commplus-python): Python client and server emulator (`pip install s7commplus`); the behavioural reference for the other implementations.
- [s7commplus-lean](https://github.com/gijzelaerr/s7commplus-lean): Lean 4 implementation with machine-checked codec properties; its conformance corpus checks the other implementations.
- [s7commplus-c](https://github.com/gijzelaerr/s7commplus-c): C11 client with a header-only C++17 wrapper.
- [s7commplus-go](https://github.com/gijzelaerr/s7commplus-go): Go client.
- [s7commplus-rust](https://github.com/gijzelaerr/s7commplus-rust): Rust client.
- [s7commplus-java](https://github.com/gijzelaerr/s7commplus-java): Java client.
- [s7commplus-node](https://github.com/gijzelaerr/s7commplus-node): TypeScript client for Node.js.

**Other S7CommPlus libraries**

- [S7CommPlusDriver](https://github.com/thomas-v2/S7CommPlusDriver) (C#, LGPL-3.0) by Thomas Wiens: much of the public knowledge of the protocol comes from it and from his Wireshark dissector, including ids and the zlib preset dictionaries that the libraries above use.
- [dotnetprojects/S7CommPlusDriver](https://github.com/dotnetprojects/S7CommPlusDriver) (C#, LGPL-3.0): a further developed version of it, with text lists, trace jobs and an online block view among its additions.
- [node-projects/s7commplus](https://github.com/node-projects/s7commplus) (TypeScript, LGPL-3.0): a port of that version to Node.js.
- [S7CommRust](https://github.com/sullibar/S7CommRust) (Rust, LGPL-3.0): a port of S7CommPlusDriver to Rust.
- [HarpoS7](https://github.com/bonk-dev/HarpoS7) (C#, MIT): the authentication of PLCs without TLS; the V1 SessionKey code of the libraries above derives from it.

**Applications, research and test material**

- [ha-s7](https://github.com/gijzelaerr/ha-s7): Home Assistant integration built on python-snap7 and s7commplus-python.
- [s7-ground-truth](https://github.com/gijzelaerr/s7-ground-truth): TIA Portal test project with expected values, for checking S7 client libraries against real PLCs.
- [s7commplus-research](https://github.com/gijzelaerr/s7commplus-research): Research behind the V1 SessionKey implementation of s7commplus-python.

## License

MIT; see [LICENSE](LICENSE). The V1 SessionKey code derives from [HarpoS7](https://github.com/bonk-dev/HarpoS7) (MIT, see
[LICENSE-HarpoS7](LICENSE-HarpoS7)).

The zlib preset dictionaries that `GetCommentsAsync` and block interface descriptions need come from
thomas-v2/S7CommPlusDriver under the LGPL-3.0, so they ship in the separate, optional package
`S7CommPlus.ZlibDictionaries`; the `S7CommPlus` package is MIT only.
