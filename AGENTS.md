# Repository Guidelines

## Project Structure & Module Organization

Read `wgctl_implementation_plan_en.md` before changing scope. The CLI scaffold is in `src/WgCtl.Cli`, its xUnit tests are in `tests/WgCtl.Tests`, and both are included in `wgctl.slnx`. Cross-compilation launchers at the repository root use the vendored targets in `build/PublishAotCross`.

The planned application is an F# Native AOT CLI for managing one WireGuard VPS over SSH. Organize future code under `src/` into these logical modules, which may initially share one project:

- `Wgctl.Core`: peer/network models, validation, and IP allocation.
- `Wgctl.WireGuard`: configuration parsing/generation and key handling.
- `Wgctl.Transport`: SSH and local command execution.
- `Wgctl.Cli`: arguments, prompts, errors, and tables.

Place automated tests under `tests/`. Keep the MVP focused on standard WireGuard tools; avoid adding a daemon, HTTP API, GUI, or client agent.

## Build, Test, and Development Commands

Use the .NET 11 SDK selected by `global.json` (11.0.100 or a later stable 11.0 feature band). Run these commands from the repository root:

- `dotnet build`: compile the project.
- `dotnet test wgctl.slnx`: run `tests/WgCtl.Tests/WgCtl.Tests.fsproj`.
- `dotnet run --project src/WgCtl.Cli -- --help`: inspect CLI usage.
- `.\build.bat build` / `bash ./build.sh build`: publish natively for the current x64 host (`win-x64` or `linux-x64`) using ordinary `dotnet publish`, with no Zig dependency.
- `.\build.bat build --wsl WLinux`: publish natively for Linux x64 inside the distribution.
- `.\build.bat tools` / `bash ./build.sh tools`: discover Zig and llvm-objcopy.
- `.\build.bat build -r linux-arm` / `bash ./build.sh build -r linux-arm`: publish with Zig to `artifacts/linux-arm/`; also supports x64/ARM64 and musl variants.
- `.\build.bat build --wsl WLinux -r linux-arm64`: publish using the named WSL distribution's .NET 11 toolchain.
- `dotnet publish src/WgCtl.Cli/WgCtl.Cli.fsproj -c Release -r win-x64 -o artifacts/win-x64`: publish using the normal Windows native toolchain.

The plan's `wgctl init`, `add`, and other commands are proposed interfaces, not existing functionality.

## Coding Style & Naming Conventions

Use four-space indentation for F#. Prefer PascalCase for modules, types, and union cases; camelCase for functions and values. Keep validation and configuration transformations separate from transport side effects. No formatter or linter is configured; document tooling when introduced.

Do not use printf-style functions (printf, printfn, sprintf, failwithf, etc.) or placeholder format strings. Use F# interpolated strings instead, for example Console.WriteLine($"Server: {server}").

## Testing Guidelines

xUnit is configured; no coverage threshold is established. Use descriptive behavior-based test names, such as `duplicate peer names are rejected`. Prioritize IP allocation, configuration generation/parsing, telemetry parsing, safe argument construction, and persistence recovery. Use isolated environments for integration tests that modify networking. Validate build-tool changes with an actual cross-publish and inspect the resulting architecture; report hardware execution separately.

## Commit & Pull Request Guidelines

No Git history is available to establish conventions. Use concise imperative subjects, such as `Add peer name validation`. PRs should explain behavior changes, reference relevant plan sections or issues, and report validation performed and remaining limitations.

## Security & Configuration

Never commit or log private keys, exported client configurations, or SSH credentials. Validate and quote command arguments. Back up configurations, serialize writes, and use atomic replacement. Preserve existing SSH access and unrelated VPN connections.
