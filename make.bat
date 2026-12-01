@echo off

dotnet fsi --exec "%~dp0\make.fsx" -- %*
exit /b %errorlevel%
