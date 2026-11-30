@echo off

dotnet fsi --exec "%~dp0\build.fsx" -- %*
exit /b %errorlevel%
