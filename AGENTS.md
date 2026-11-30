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

## F# work

- Format new or modified `*.fs` F# source files with Fantomas before completing the change, using the repository's `.editorconfig` settings.
- Preserve existing null checks and null processing, including `Option.ofObj`,
  `Option.defaultValue`, `Option.defaultWith`, and null pattern matches. Do not
  remove them during upgrades or cleanup, even if the SDK compiler considers
  them redundant. Change the implementation only for a verified performance
  improvement, for example replacing `Option` with `ValueOption` where suitable.
  Preserve equivalent null handling and the existing fallback or error behavior;
  do not assume `ValueOption` is automatically faster.
- SDK and editor/FCS nullability analysis can differ. When necessary, explicitly
  annotate a .NET API result as `string | null` before handling it, for example
  `(Path.GetFileName path: string | null) |> Option.ofObj |> Option.defaultValue ""`.
  During the .NET 11 migration, removing these guards introduced 22 FCS warnings
  despite a warning-free SDK build; restoring them with explicit annotations
  cleared both checks.
- After nullability changes, run `fslangmcp` `check` with `severity="all"` and
  inspect `warningCount` and the diagnostics, as well as the Release build with
  `--warnaserror`. A `clean` verdict alone does not mean there are no warnings.
- For semantic queries on `.fs` / `.fsi` / `.fsx` source — symbols, references,
  definitions, types, signatures, diagnostics, project structure — always use
  the `fslangmcp` MCP server. Never use `rg` / `grep` (text search misses
  partial application, shadowing, aliased opens, and produces noise from
  comments / strings).
- Call `mcp__fslangmcp__set_project` once per session. Then for the two most
  common questions, reach for the consolidated entry points first:
  - **"Where is X used / defined?"** → `mcp__fslangmcp__find` (one
    multi-project symbol sweep that unions definitions, references,
    record-field set sites, and member-usage sites across every member
    project). The former aliases `workspace_symbol`,
    `fcs_find_symbol`, `fcs_project_symbol_uses`, `fcs_find_member_usages`,
    `fcs_record_field_audit`, `textDocument_references`, and
    `textDocument_definition` were removed in v0.11.0; use `find` instead.
    For exhaustive refactor counts, require both `coverage.complete=true` and
    `resolution.complete=true`; follow `nextCursor` while `truncated=true`.
  - **"Did my edit compile?"** → `mcp__fslangmcp__check` (one
    `clean` / `errors` / `unknown` verdict from a FRESH in-process
    type-check for the current FCS/check profile — no stale-`{}` false-clean).
    A `clean` verdict is not the final Release gate: configuration-specific
    diagnostics such as Release-only FS3511 require
    `dotnet build -c Release --warnaserror` before merge or release.
    The former aliases `workspace_diagnostics`, `fsharp_compile`,
    `fcs_check_file`, `fcs_parse_and_check_file`, and `fcs_validate_snippet`
    were removed in v0.11.0; use `check` instead.
  - Removed aliases are not registered. Update old prompts rather than falling
    back to a legacy tool name.
  - Other entry points as needed: `project_health`, `fcs_project_outline`,
    `fcs_symbol_at_word`.
- `rg` remains correct for non-F# files (`.fsproj`, `paket.dependencies`,
  `Directory.Packages.props`, CI YAML) and textual idiom counts.

### Boundary heuristic

Apply the tool that matches the data shape, not the calendar:

| Data shape                              | Tool                          |
|-----------------------------------------|-------------------------------|
| "Where is X used / defined?" (any symbol) | `find` — one multi-project sweep |
| "Did my edit compile?" (yes/no verdict)   | `check` — fresh in-process verdict |
| Semantic question on compiled F# source | fslangmcp                     |
| Textual scan of .fsproj XML / YAML / md | rg                            |
| NuGet third-party type enumeration      | `fcs_nuget_types` / `fcs_referenced_symbols` (shipped v0.7.0) |
| Unfiled F# snippet                      | `check` with `scope="snippet"` and `snippet` |
| Markdown design docs                    | Direct Read                   |

Three independent agent runs in this project confirmed: design-phase tasks
(research / spec / plan / data-model / analyze) have structurally low
fslangmcp yield because the source-of-truth is markdown, not F# source.
Implementation- and review-phase tasks have high yield.

## F# subagent briefs

Every subagent brief that touches F# code MUST include a "Tool discipline"
section telling the subagent to:

1. **Use `fslangmcp`** for all semantic F# queries. Spell out canonical
   entry points: `mcp__fslangmcp__set_project` once, then `check` for a
   compile verdict after edits, `find` for "where is X used / defined?"
   navigation, `fcs_project_outline` for structure, and `fcs_symbol_at_word`
   for types. Do not use the removed `workspace_symbol`,
   `textDocument_references`, or `workspace_diagnostics` aliases; route those
   requests through `find` / `check`.
2. **Use `rg` only for non-F# files** (`.fsproj`, `.md`, JSON, YAML, idiom
   counts).
3. **Deliver a 5–10 bullet end-of-run UX report on `fslangmcp`** — what
   worked well, what was slow / awkward, what felt missing, anything that
   looked like a bug. An honest "didn't need it for this task type" is a
   valid finding.

When a subagent returns with a concrete feature request, missing-tool
observation, or behaviour bug for `fslangmcp` in its UX report, **post it
as one dedicated bounded issue** within the same turn it surfaced. If an
open issue already tracks that exact behaviour, add the new reproduction
there instead. Do not batch unrelated observations — the maintainer loses
the behavior boundary and we lose the feedback signal.