# SSH transport and status: implementation and validation

Date: 2026-12-01

## Baseline and delivery

Implemented against `f8d2b2559eb53a26099dda0a95640a146fe37432`, the HEAD observed
at checkout. Its only difference from the requested
`4ab854a71f2850547d8a6b917e492d07ec41cbed` is an unrelated change to `make.fsx`.
The patch does not touch that file. Patch application is checked against both
commits. During initial patch preparation, no remote Git operations that write
data, SSH connections to a VPS, WireGuard configuration changes or package
installation on a server were made. The completed changes were subsequently
committed to a separate Git branch at the user's request.

Apply from the repository root:

```sh
git apply --check /path/to/wgctl-ssh-status.patch
git apply /path/to/wgctl-ssh-status.patch
dotnet build -c Release --warnaserror
dotnet test wgctl.slnx -c Release
bash ./make.sh build
# Windows native publish: .\make.bat build
```

The ZIP contains the same patch, all changed/new source files under `files/`,
this report, and validation logs/scripts. Copy `files/` into the repository OR
apply the patch, not both. No compiled binaries, credentials or build caches
are included in the delivery.

## Implementation

- `Transport.fs`: injectable `ICommandExecutor`, bounded concurrent pipe reads,
  direct `ProcessStartInfo.ArgumentList` invocation, EOF on stdin, explicit
  timeout/cancellation results, and best-effort local process-tree termination.
- `Ssh.buildCommand`: system OpenSSH with normal configuration or `-F`, validated
  host/alias, option terminator, no PTY/password prompts, strict host-key checking,
  POSIX single-quote encoding of the entire remote command. Empty arguments,
  quotes, whitespace, Unicode and literal shell metacharacters are preserved.
- `Status.fs`: only `wg show interfaces/endpoints/latest-handshakes/transfer`;
  no dump, showconf, private keys, PSKs, setters, configuration files or storage
  decisions. Public-key joins are per interface. Reject malformed telemetry,
  duplicates, numeric overflow and inconsistent peer sets. Keep exact UInt64
  counters and distinguish no interfaces, no peers, and never-handshaken peers.
- `StatusCommand.fs` / `Program.fs`: explicit local/SSH selection, optional
  noninteractive sudo, interface display filter, shared deadline, Ctrl+C handler,
  plain table, actionable errors and exit codes. No definitive online flag.
- The existing project/package versions, global.json, Native AOT settings and
  publish-cache separation remain unchanged. No production dependencies added.

## Verification actually performed

Environment: Debian 13 x64; .NET SDK 11.0.100; F# 11 compiler 15.2.101.0;
Fantomas 8.1.3; GCC/cc 14.2.0 for the native link.

| Check | Result |
| --- | --- |
| Fantomas on all six new/changed `.fs` files | Passed, defaults (no .editorconfig exists in checkout) |
| Full solution Release build, warnings as errors | Passed through the SDK's MSBuild.dll; no compiler warnings |
| xUnit test methods, every Fact/InlineData case | 44 passed, 0 failed, executed with an in-process F# harness |
| Standard VSTest invocation | Aborted because the isolated environment forbids the TCP socket used for runner IPC; not reported as a passed `dotnet test` |
| Native AOT publish, linux-x64 | Passed, ELF x86-64 PIE, approximately 5.2 MB, no .NET runtime required |
| Native executable checks using harmless stand-in wg/ssh/sudo | 13 passed, including local/SSH status, quoted config path, sudo, filters, permission/SSH/malformed-output failures, timeout and SIGINT exit 130 |
| Process integration cases | Passed: literal argv, Unicode, simultaneous stdout/stderr, nonzero exit, EOF stdin, missing executable, cancellation, output bound, inherited pipe deadline, child-tree cleanup |
| Real POSIX shell quoting round trip | Passed using /bin/sh and the test process probe, with no network or remote shell |
| Windows and ARM publish/execution | Not performed in this Linux x64 environment |
| fslangmcp diagnostics | Not available among the session's tools; compiler checks used instead |

The initial SDK build was rejected by automatic review because it reportedly
contacted an instance-metadata endpoint. Subsequent builds, formatter runs,
tests and native checks used a kernel seccomp filter prohibiting socket creation
and outbound socket messaging, inherited by all children. Packages were fetched
separately from explicit public NuGet URLs and restored from a local feed.
The build/publish were run through the SDK's MSBuild.dll with DOTNET_HOST_PATH
set, single-node execution and node reuse disabled. This avoids any claim that
an ordinary unrestricted `dotnet build/test` completed in this environment.

The in-process harness invokes the actual compiled xUnit test methods and their
InlineData, awaits returned Tasks, and uses the real xUnit assertions. This suite
has no fixtures, MemberData or runner-dependent setup. The harness is included
for audit/reproduction; use normal `dotnet test` on your development machine.

AOT publishing used the equivalent of:

```sh
dotnet publish src/WgCtl.Cli/WgCtl.Cli.fsproj -c Release -r linux-x64 \
  --artifacts-path artifacts/build/linux-x64/linux-x64 \
  -o artifacts/linux-x64 -p:CppCompilerAndLinker=cc
```

The compiler/linker override is specific to this environment, which has GCC but
no Clang executable. It is not added to the project or build helpers.

## Remaining AOT warnings and limits

The publish retains dependency warnings `IL3053` and `IL2104` from FSharp.Core
11.0.101 and FSharp.SystemCommandLine 2.3.1. Expanded diagnostics show reflective
`SafeInputLists.protect` code in the CLI library (IL3050/IL2060/IL2090), plus
FSharp.Core dynamic formatting/reflection diagnostics. No warning suppression or
blanket reflection rooting was added. No expanded AOT warning identifies the new
transport/status source. Passing native checks establish the exercised CLI paths,
not every potential dependency code path or another OS/architecture.

SSH cancellation closes/kills the local client; it is not a protocol guarantee
that a server-side command or a detached descendant terminates. Local cleanup
has a two-second bound beyond the command deadline. The shipped status queries
are read-only and short-lived. SSH configuration remains trusted executable
configuration, especially ProxyCommand/Match directives. Remote quoting assumes
a POSIX-compatible Linux login shell, not cmd.exe, PowerShell, or csh.

The four reads are not atomic. Different peer sets fail explicitly; changes to
counters/handshakes between reads are normal. An interface filter currently
filters the complete observation instead of narrowing remote privileges/queries.
The parser deliberately accepts a conservative Linux interface-name subset.

## Reference documentation

- [OpenSSH ssh(1)](https://man.openbsd.org/ssh.1): remote words are joined into a shell command; -F and standard configuration behavior.
- [WireGuard wg(8)](https://git.zx2c4.com/wireguard-tools/about/src/man/wg.8): script-friendly field formats and secret-bearing dump output.
- [Process.WaitForExitAsync](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process.waitforexitasync?view=net-11.0): cancellable waiting; process termination is handled separately.
