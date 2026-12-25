# Development

## Build and test

```console
dotnet build S7CommPlus.sln -c Release
dotnet test S7CommPlus.sln -c Release
```

The build treats warnings as errors. CI builds and tests on .NET 8 and .NET 10, on Linux and
Windows for pull requests and also on macOS for pushes to `main`.

### Emulator tests

`EmulatorTest` runs the client against the emulator of the Python
[s7commplus](https://github.com/gijzelaerr/s7commplus-python) package
(`integration/emulator.py`), installed at the commit in `EMULATOR_PIN`:

```console
python -m pip install "s7commplus @ git+https://github.com/gijzelaerr/s7commplus-python@$(cat EMULATOR_PIN)"
S7COMMPLUS_PYTHON=python S7COMMPLUS_REQUIRE_EMULATOR=1 dotnet test S7CommPlus.sln
```

Without `S7COMMPLUS_REQUIRE_EMULATOR` those tests are skipped when Python or the package is
missing. Several tests compare this client's output with the Python client's output for the same
emulator session (`integration/*.py`). SessionKey sessions use a fixed key2 that only the
emulator knows (`S7CommPlusClientOptions.SessionKeyKey2ForTesting`, which is internal), because the emulator cannot open
the client's blob.

### Known-answer vectors

Some test resources are generated from the Python package, so that the .NET code is checked
byte for byte against it. Regenerate them after moving `EMULATOR_PIN`:

| Resource (`tests/S7CommPlus.Tests/Resources`) | Script |
| --- | --- |
| `sessionkey_vectors.txt` | `integration/sessionkey_vectors.py` |
| `values.tsv` | `integration/value_vectors.py` |
| `block_properties.txt` | `integration/block_property_vectors.py` |
| `comments.txt` | `integration/comment_vectors.py` |
| `request_plans.txt` | `integration/request_plan_vectors.py` |
| `src/S7CommPlus/devices.tsv` | `integration/device_table.py` |

## Conformance corpus

`CORPUS_PIN` is the [s7commplus-lean](https://github.com/gijzelaerr/s7commplus-lean) commit whose
`conformance/v1` corpus this library must pass; `CORPUS_KINDS` lists the decoder kinds it
implements (all 44). CI runs the decoder oracle, `src/S7CommPlus.Oracle`:

```console
git clone https://github.com/gijzelaerr/s7commplus-lean .corpus
git -C .corpus checkout "$(cat CORPUS_PIN)"
python .corpus/integration/conformance.py check-oracle --kinds "$(cat CORPUS_KINDS)" \
    dotnet src/S7CommPlus.Oracle/bin/Release/net10.0/s7commplus-dotnet-decode.dll
```

`python tools/corpus_kinds.py .corpus dotnet <oracle dll>` prints pass counts per kind and the
first failures of each, which helps while porting a kind. Setting `S7COMMPLUS_ORACLE_DEBUG`
makes the oracle print the exception behind each `err` answer to stderr.

The `Corpus bump` workflow opens a pull request each day the corpus changes. A protocol bug is
fixed by adding a corpus case in s7commplus-lean first: it then fails here, in the other ports and
in s7commplus until each is fixed. The oracle holds the Lean model's strictness where it differs
from the library, which stays as lenient as the Python client.

## Code layout

- `S7CommPlusClient`: the public operations, in one file per subject; `DataModel` and `Tag`: what they take and return
- `SubscriptionRouter`: sorts the notifications that arrive into a queue per subscription, without I/O
- `Connection`, `IsoTcpTransport`, `PlainLink`, `TlsLink`: the session, TPKT/COTP,
  TLS inside COTP (BouncyCastle, which exports the OMS secret), and V3 integrity
- `Vlq`, `PValue`, `ObjectTree`, `TypeInfo`, `Notification`, `RawAlarmNotification`, ...: wire
  codecs over the bounded `ByteReader`, which never reads past its end
- `V1SessionKey`: the V1 SessionKey handshake, ported from s7commplus (HarpoS7-derived)
- `Internal`: helpers with the semantics of the Java port this code was translated from
- `src/S7CommPlus.ZlibDictionaries`: the LGPL preset dictionaries, as embedded resources

## Stress test

`integration/stress.py` puts the client behind a proxy that delays, drops, repeats and damages the replies of the
s7commplus emulator, and checks that it never hangs, crashes or returns data of the wrong size, and that it recovers
(CI runs it once a week, not on pull requests). `--session` is `plain`, `sessionkey` or `tls`:

```console
dotnet build -c Release tools/S7CommPlus.Stress
python integration/stress.py --session tls -- dotnet tools/S7CommPlus.Stress/bin/Release/net8.0/s7commplus-stress.dll
```
