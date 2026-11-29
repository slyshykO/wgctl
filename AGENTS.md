# Repository Guidelines

## Project Structure & Module Organization

This repository currently contains only `wgctl_implementation_plan_en.md`; implementation, tests, assets, and build configuration have not been added. Read that plan before changing scope.

The planned application is an F# Native AOT CLI for managing one WireGuard VPS over SSH. Organize future code under `src/` into these logical modules, which may initially share one project:

- `Wgctl.Core`: peer/network models, validation, and IP allocation.
- `Wgctl.WireGuard`: configuration parsing/generation and key handling.
- `Wgctl.Transport`: SSH and local command execution.
- `Wgctl.Cli`: arguments, prompts, errors, and tables.

Place automated tests under `tests/`. Keep the MVP focused on standard WireGuard tools; avoid adding a daemon, HTTP API, GUI, or client agent.

## Build, Test, and Development Commands

No build or test commands work yet because no solution or project exists. After scaffolding, document exact project paths and the selected SDK. Expected commands, run from the relevant project directory, are:

- `dotnet build`: compile the project.
- `dotnet test`: run the test project once configured.
- `dotnet run -- --help`: inspect CLI usage once implemented.
- `dotnet publish -c Release -r linux-x64 -p:PublishAot=true`: validate a Linux Native AOT build with the required toolchain.

The plan's `wgctl init`, `add`, and other commands are proposed interfaces, not existing functionality.

## Coding Style & Naming Conventions

Use four-space indentation for F#. Prefer PascalCase for modules, types, and union cases; camelCase for functions and values. Keep validation and configuration transformations separate from transport side effects. No formatter or linter is configured; document tooling when introduced.

Do not use printf-style functions (printf, printfn, sprintf, failwithf, etc.) or placeholder format strings. Use F# interpolated strings instead, for example Console.WriteLine($"Server: {server}").

## Testing Guidelines

No test framework or coverage threshold is established. Use descriptive behavior-based test names, such as `duplicate peer names are rejected`. Prioritize IP allocation, configuration generation/parsing, telemetry parsing, safe argument construction, and persistence recovery. Use isolated environments for integration tests that modify networking.

## Commit & Pull Request Guidelines

No Git history is available to establish conventions. Use concise imperative subjects, such as `Add peer name validation`. PRs should explain behavior changes, reference relevant plan sections or issues, and report validation performed and remaining limitations.

## Security & Configuration

Never commit or log private keys, exported client configurations, or SSH credentials. Validate and quote command arguments. Back up configurations, serialize writes, and use atomic replacement. Preserve existing SSH access and unrelated VPN connections.
