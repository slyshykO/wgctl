# Bundled PublishAotCross targets

These targets and Zig linker wrappers were ported from the local
`D:\Projects\tmp\test-arm-aot` project, which adapts
[Michal Strehovsky's PublishAotCross](https://github.com/MichalStrehovsky/PublishAotCross).
The upstream MIT license is retained in `LICENSE.TXT`. The root build script and
launchers were also adapted from test-arm-aot; their license is retained in
`../LICENSE.test-arm-aot`.

Only the build targets and wrappers are vendored here. The sample application,
NuGet packaging project, and the source repository's Git metadata are not needed.
wgctl has no build-time dependency on the original checkout.

`build.fsx` opts in with `PublishAotCross=true` only for cross-builds. Matching
native x64 host builds (`win-x64` on Windows or `linux-x64` on Linux) run ordinary
`dotnet publish` with `PublishAotCross=false`, without tool discovery or PATH
filtering. With no `-r`, the script selects that native host target.
The CLI imports these targets only
when that property and `PublishAot` are enabled. Normal builds, tests, and standard
Windows publishing continue to use the SDK toolchain.

The imported targets bypass the SDK's cross-OS check and select Zig's target
triple. Linux hosts copy `clang.sh` into the project's intermediate directory and
make that copy executable. Windows hosts prepend this directory to the tool search
path so the SDK finds `clang.cmd`. Both wrappers respect `ZIG_BIN`.

The source's linker adjustments are retained, including the ARM glibc triple
`arm-linux-gnueabihf`, retaining `__Module`, and removing flags unsupported by Zig.
The wrappers also remove `-lz`; code needing native compression may require a
target zlib library and additional integration. This is a custom toolchain
workaround, not built-in SDK support for cross-OS Native AOT.

See the root [README](../../README.md#cross-compiling-for-linux) for commands,
prerequisites, and output locations.
