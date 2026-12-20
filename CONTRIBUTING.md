# Contributing

Thanks for helping. Please keep pull requests small and focused on one change.

- Build and test before opening a pull request: `dotnet build S7CommPlus.sln` and
  `dotnet test S7CommPlus.sln`, with the emulator installed as [docs/development.md](docs/development.md)
  describes. CI runs the same tests and the conformance corpus.
- The Python [s7commplus](https://github.com/gijzelaerr/s7commplus-python) package is the
  behavioural reference. A protocol fix starts with a test or a corpus case that fails without it.
- Decoders treat PLC data as untrusted: validate lengths, offsets and return values, and read
  only through `ByteReader`.
- Do not translate code from thomas-v2/S7CommPlusDriver (LGPL-3.0). Code derived from HarpoS7
  (MIT) keeps its licence notice.
- Never test against a production or safety-related PLC.
- Describe user-visible changes in `CHANGELOG.md` under `Unreleased`.
