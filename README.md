# wgctl

An F# console application for managing a WireGuard VPS over SSH.

The initial scaffold uses [FSharp.SystemCommandLine](https://github.com/JordanMarr/FSharp.SystemCommandLine)
2.3.1 for option parsing. It supports `--help`, `--version`, and `--server` (`-s`).
The server option currently only prints the selected target. VPN commands,
connection profiles, and SSH execution are not implemented yet.

## Development

Install the .NET 11 SDK. `global.json` selects the latest installed stable
11.0 SDK feature band, starting at 11.0.100. Run these commands from the repository root:

```sh
dotnet build
dotnet test
dotnet run --project src/WgCtl.Cli -- --help
dotnet run --project src/WgCtl.Cli -- --version
dotnet run --project src/WgCtl.Cli -- --server home-vps
```

Source code lives in `src/WgCtl.Cli/Program.fs`. The F# xUnit test project at
`tests/WgCtl.Tests/WgCtl.Tests.fsproj` is included in `wgctl.slnx` and targets
.NET 11. Its CLI smoke tests check help, version, and invalid arguments.
No formatter is configured yet.

## Native AOT

Native AOT is enabled in the project. Publishing requires the native compiler
and platform SDK for the target OS. For example, on Windows with the Visual
Studio C++ build tools installed:

```sh
dotnet publish src/WgCtl.Cli/WgCtl.Cli.fsproj -c Release -r win-x64 -o artifacts/win-x64
```

Release AOT builds use `OptimizationPreference=Size` to favor a smaller executable
over peak throughput, and `SatelliteResourceLanguages=en` to omit dependency
translations. Trimming, invariant globalization, and symbol stripping are also
enabled. Normal Release builds retain runtime stack traces and readable framework
exception messages.

For a smaller executable with reduced diagnostics:

```sh
dotnet publish src/WgCtl.Cli/WgCtl.Cli.fsproj -c Release -r win-x64 -p:WgctlMinimalSize=true -o artifacts/win-x64-minimal
```

`WgctlMinimalSize=true` disables runtime stack traces and debugger support, and
replaces framework exception messages with resource identifiers. Stack-dependent
APIs such as `Assembly.GetCallingAssembly()` can throw `NotSupportedException` on
.NET 11 with this option. CLI help and validation messages are retained. These
settings apply only to Release AOT builds; omit the flag for normal diagnostics.

Windows Native AOT can produce a separate `.pdb`; it is optional for deployment
and is not part of the `.exe` size. Keep it separately when debugging is needed.
See Microsoft's [AOT optimization guidance](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/optimizing)
and [trimming feature switches](https://learn.microsoft.com/en-us/dotnet/core/deploying/trimming/trimming-options#trim-framework-library-features)
for the size and diagnostics tradeoffs.

For Linux, run the equivalent command on a Linux build host with `-r linux-x64`.
See [the implementation plan](wgctl_implementation_plan_en.md) for architecture,
scope, and security requirements.
