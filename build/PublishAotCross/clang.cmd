@echo off
setlocal

if not defined ZIG_BIN set "ZIG_BIN=zig"
"%ZIG_BIN%" version >nul 2>&1
@if ERRORLEVEL 1 (
  echo Error: Zig was not found. Install Zig on PATH or set ZIG_BIN.
  exit /B 1
)

set args=%*

rem Works around zlib not being available with zig. This is not great.
set args=%args:-lz =%

rem Work around a .NET 8 Preview 6 issue
set args=%args:'-Wl,-rpath,$ORIGIN'=-Wl,-rpath,$ORIGIN%

rem Work around parameters unsupported by zig. Just drop them from the command line.
set args=%args:--discard-all=--as-needed%
set args=%args:-Wl,-pie =%
set args=%args:-pie =%
set args=%args:-Wl,-e0x0 =%

rem Works around zig linker dropping necessary parts of the executable.
set args=-Wl,-u,__Module %args%

rem Run zig cc
"%ZIG_BIN%" cc %args%
exit /b %errorlevel%
