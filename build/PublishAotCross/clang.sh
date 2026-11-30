#!/usr/bin/env bash
set -e

zig_bin="${ZIG_BIN:-zig}"
if ! command -v "$zig_bin" >/dev/null 2>&1; then
    echo "Error: Zig was not found. Install Zig on PATH or set ZIG_BIN." >&2
    exit 1
fi

# Match the Windows wrapper's Native AOT workarounds without losing argument boundaries.
args=(-Wl,-u,__Module)
for arg in "$@"; do
    case "$arg" in
        -lz|-pie|-Wl,-pie|-Wl,-e0x0) ;;
        # Zig supplies its own linker; do not select the host's GNU linker.
        -fuse-ld=*) ;;
        -Wl,--discard-all) args+=(-Wl,--as-needed) ;;
        *) args+=("$arg") ;;
    esac
done

exec "$zig_bin" cc "${args[@]}"
