# wgctl

An F# console application for managing a WireGuard VPS over SSH.

The CLI uses [FSharp.SystemCommandLine](https://github.com/JordanMarr/FSharp.SystemCommandLine)
2.3.1 and the system OpenSSH client. The first functional command is `status`;
configuration storage and commands that change the VPN remain future work.

## Read-only status

```sh
wgctl --server home-vps status
wgctl status --server user@vpn.example.net --interface wg0
wgctl status --server home-vps --ssh-config "/path with spaces/config" --timeout 15
wgctl status --server home-vps --sudo
wgctl status --local
```

Select exactly one of `--server` (`-s`) and `--local`. With `--server`, Windows
and Linux clients use `ssh` from PATH; OpenSSH resolves the alias, host, user,
port, identity, agent and jump hosts using its normal configuration. `--ssh-config`
passes an alternative file through `ssh -F`. There is no wgctl connection-profile
file or remote agent. With `--local`, `wg` runs directly on the current machine
without a shell. The initial status format and interface validation target Linux
WireGuard tools; interface names use 1–15 ASCII letters, digits, `_`, `.` or `-`.

The Linux SSH server must have a POSIX-compatible login shell and `wg` on PATH.
An already trusted host key and noninteractive key/agent authentication are
required. `BatchMode=yes` and `StrictHostKeyChecking=yes` prevent password and
host-key prompts. SSH forwarding, `LocalCommand`, background master creation and
configured `RemoteCommand` are disabled for this invocation. Trusted SSH config
features such as `ProxyCommand`/`ProxyJump` still work. A config file is trusted
local input, not a sandboxed data file. No SSH config or known_hosts is edited.

Run with sufficient privileges or explicitly select `--sudo`, which invokes
`sudo -n -- wg ...`; password prompts and TTY-dependent sudo policies are not
supported. The tool does not install WireGuard or change sudo permissions.

`status` reads only these four commands, displaying all interfaces by default:

```sh
wg show interfaces
wg show all endpoints
wg show all latest-handshakes
wg show all transfer
```

`--interface` (`-i`) filters the displayed result after reading. The output shows
public peer keys, endpoint, last handshake in UTC (`never` for zero), and exact
unsigned 64-bit RX/TX byte counters. Empty interfaces and a system with no
interfaces are distinguished. A handshake is an observation, not proof that a
peer is currently online. These four reads are not an atomic snapshot; differing
peer sets produce a retryable error instead of invented zero values. Changes
that occur between reads without changing the peer set cannot be detected.

Neither `dump` nor `showconf` is used: those forms can expose private/preshared
keys. No configuration, services, firewall rules or VPN peers are changed.

Local arguments use `ProcessStartInfo.ArgumentList`, with `UseShellExecute=false`.
For SSH, every remote word is additionally quoted for the server's POSIX shell,
including embedded single quotes, empty values and newlines. The destination
is validated and follows `--` to prevent option injection. Arguments containing
NUL are rejected. Never pass secrets as command arguments through the transport.

`--timeout` defaults to 30 seconds (range 1–86400) and is shared across all four
command executions, including connection and output draining. Ctrl+C cancels
the operation. SIGTERM and SIGHUP also request cancellation and wait for command
cleanup on Linux. Signal registrations are removed when the command finishes.
Windows close/shutdown callbacks allow up to three seconds for cleanup, subject
to the operating system's termination limits. Timeout/cancellation attempts to
kill the local child process tree and waits up to two additional seconds for cleanup. It cannot guarantee
termination of detached descendants or commands already running on an SSH
server. Output streams are drained concurrently and limited independently to
4,194,304 UTF-16 characters. stdin is closed; the transport is noninteractive.

Exit codes: `0` success; `1` execution, parsing or command-line syntax failure;
`2` invalid target/options or missing requested interface; `124` timeout;
`130` cancellation. Failures do not print a partial status table. External
terminal control characters are removed from diagnostic output.

## Development

Install the .NET 11 SDK. `global.json` selects the latest installed stable
11.0 SDK feature band, starting at 11.0.100. Run these commands from the repository root:

```sh
dotnet build
dotnet test
dotnet run --project src/WgCtl.Cli -- --help
dotnet run --project src/WgCtl.Cli -- --version
dotnet run --project src/WgCtl.Cli -- --server home-vps status
```

The build launcher also runs wgctl through `dotnet run`: use `bash ./make.sh run`
for Debug or `bash ./make.sh run --release` for Release. On Windows, use
`.\make.bat run` or `.\make.bat run --release`.
Pass application arguments after `--`, for example:

```sh
bash ./make.sh run -- --help
bash ./make.sh run --release -- status --server home-vps
```

Options after `--` belong to wgctl; `run --help` shows the launcher's help,
while `run -- --help` shows wgctl's help. The same separator works with `make.bat`.

The logical transport and WireGuard modules share `src/WgCtl.Cli` for now:
`Transport.fs` contains process/SSH execution, `Status.fs` contains telemetry
parsing and acquisition, `StatusCommand.fs` renders results, and `Program.fs`
wires the CLI. `ICommandExecutor` is injected into `Status.read` and
`Program.mainWith` so tests never need a VPS or real WireGuard installation.

The xUnit project in `tests/WgCtl.Tests` covers argument safety, POSIX quoting,
SSH options, parsing, cancellation, deadlines, errors and CLI behavior using a
fake executor. Its `ProcessProbe.fs` entry point is a harmless helper used by
process integration tests for argument round trips, simultaneous stdout/stderr,
closed stdin, output limits, timeouts, cancellation and process-tree cleanup.
The POSIX-shell integration test runs on Unix; the other process tests also
support Windows. No test connects to SSH or modifies networking.

```sh
dotnet build -c Release --warnaserror
dotnet test wgctl.slnx -c Release
dotnet tool install --tool-path .tools fantomas --version 8.1.3
.tools/fantomas src/WgCtl.Cli tests/WgCtl.Tests
```

New F# code was formatted with Fantomas 8.1.3 defaults; this checkout has no
`.editorconfig`. Use a local tool installation outside the repository if you do
not want a `.tools` directory here.

## Native AOT

Native AOT is enabled in the project. `build` defaults to the current x64 host:
`win-x64` on Windows and `linux-x64` on Linux. Matching host targets run ordinary
`dotnet publish` using the project's AOT settings, without Zig discovery,
cross-compilation targets, or changes to `PATH`.

Helper publishes keep intermediate files and NuGet restore metadata under
`artifacts/build/<host-RID>/<target-RID>/`, separate from the projects' normal
`obj` directories used by Ionide. Windows and WSL builds therefore keep their
package paths separate. Published executables still go to `artifacts/<target-RID>/`.

If an older WSL build left Linux package paths in the normal `obj` directories,
run `dotnet restore wgctl.slnx --force` from Windows, then reload the F# projects
in Ionide if it still displays the previous loading error.

```powershell
.\make.bat build                         # Windows x64 -> artifacts/win-x64/wgctl.exe
.\make.bat build -r win-x64               # Explicit native Windows target
.\make.bat build --wsl WLinux             # Native Linux x64 build inside WLinux
```

```sh
bash ./make.sh build                     # Linux x64 -> artifacts/linux-x64/wgctl
bash ./make.sh build -r linux-x64         # Explicit native Linux target
```

Install the normal [Native AOT prerequisites](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/#prerequisites):
Visual Studio's Desktop development with C++ workload on Windows, or the native
compiler and development libraries required by your Linux distribution.
Windows targets require a Windows x64 host and cannot be built via `--wsl`.
The equivalent direct Windows publish command is:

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

### Cross-compiling for Linux

For Linux targets other than the matching native x64 host target, the build
scripts use the Zig-based cross-compilation approach ported from
`test-arm-aot`. They publish wgctl from Windows or Linux using the bundled
[PublishAotCross targets](build/PublishAotCross/README.md).

Install the .NET 11 SDK, Zig, and LLVM's `llvm-objcopy` for the **build host**.
Linux/WSL also requires Bash. No separate Clang installation is needed for this
build path. Initial restore requires NuGet access. Use tool installation paths
without spaces: the script removes entries containing spaces from the child
process's `PATH`, as in the reference project.

On Windows:

```powershell
.\make.bat tools
.\make.bat build -r linux-arm            # ARM32 with glibc
.\make.bat build -r linux-musl-arm       # ARM32 with musl
.\make.bat build -r linux-x64            # x64 Linux VPS
.\make.bat build -r linux-arm64
.\make.bat build --wsl WLinux -r linux-arm64
```

On Linux (including inside WSL):

```sh
bash ./make.sh tools
bash ./make.sh build -r linux-arm
bash ./make.sh build --runtime linux-musl-arm
```

Both launchers run `dotnet fsi --exec make.fsx -- <command>`. Use `--help` for
usage. Supported Linux target RIDs are `linux-x64`, `linux-arm`, `linux-arm64`,
`linux-musl-x64`, `linux-musl-arm`, and `linux-musl-arm64`. Options are not forwarded
to `dotnet publish`. The `--wsl` option requires a distribution name and uses the
.NET SDK and build tools installed **inside that distribution** (Zig and LLVM
for cross-compilation, the normal native toolchain for `linux-x64`). If no RID is
supplied, the distribution chooses the native default. Replace `WLinux`
with your distribution name; its default `dotnet` must resolve to a compatible
.NET 11 SDK.

`tools` reports the selected Zig and llvm-objcopy versions and paths. A valid
`ZIG_BIN` executable takes precedence for Zig. Otherwise discovery selects the
newest reported version under `~/bin` (including `_compilers` and `compilers`),
`D:/bin/_compilers` on Windows, or `/opt`, then falls back to `PATH`. Versioned
llvm-objcopy names such as `llvm-objcopy-18` are supported.

The cross-compilation path publishes Release Native AOT with trimming, single-file
publishing, symbol stripping, invariant globalization, and the existing size
optimizations. It allows ten minutes for publishing. Outputs are placed in:

```text
artifacts/<RID>/wgctl
```

For example, the ARM32 executable is `artifacts/linux-arm/wgctl`. Copy it to a
compatible target, make it executable with `chmod +x wgctl`, and run `./wgctl --help`.
No .NET runtime is required on the target. Native library and loader compatibility
still matter: `linux-arm` uses the ARM hard-float glibc ABI, while `linux-musl-arm`
selects musl. Check the resulting ELF and the target system before deployment;
successful cross-compilation alone does not verify execution on ARM hardware.

Only cross-builds opt in to the custom toolchain with `PublishAotCross=true`;
native builds explicitly disable it. Ordinary `dotnet build`, `dotnet test`, and
native publishing do not require Zig. The bundled targets bypass the SDK's
cross-OS restriction and retain the reference project's linker workarounds; see
their [notes](build/PublishAotCross/README.md) for limitations.

Validation of this port used .NET 11 and Zig 0.17.1:

| Build host | LLVM | Successfully published targets |
| --- | --- | --- |
| Windows x64 | 21.1.7 | `linux-arm`, `linux-musl-arm`, `linux-x64` |
| WSL WLinux x64 | 19.1.7 | `linux-arm64` |

The ARM outputs were inspected as ELF executables, and the Windows-built
`linux-x64` executable ran `--help` successfully in WLinux. ARM hardware execution
has not been verified. Native publishing without Zig was also verified on
Windows x64 and Linux x64 (WLinux); both executables passed a `--help` smoke check.
Publishing emits FSharp.Core 11.0.101 AOT/trim warnings
`IL3053` and `IL2104`; these remain visible and are not suppressed.

The first transport/status implementation was additionally compiled in Release
with warnings as errors and published/executed as `linux-x64` Native AOT on
.NET 11.0.100. The expanded status CLI also reaches dependency code that emits
`IL3053`/`IL2104` in FSharp.SystemCommandLine 2.3.1 (`SafeInputLists.protect`);
FSharp.Core warnings remain. These are not suppressed. A successful publish and
smoke checks verify the exercised paths, not every dependency path or platform.
Windows and ARM execution of this change still require verification on those
hosts. See [the validation report](docs/ssh-status-validation.md) for the exact limits.

See [the implementation plan](wgctl_implementation_plan_en.md) for architecture,
scope, and security requirements.
