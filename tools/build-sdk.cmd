@echo off
REM Build the Cocoa SDK (src\Cocoa.SDK\Cocoa.SDK.cosln) -> *.coa (with top-level `(source ...)` payload)
REM entirely via the self-host CLI: the full .co corpus is compiled by the frozen bootstrap into a fresh
REM cli.dll, which then builds the SDK (OutputType=Cocoa). No C# Cocoa.Cli is built or called.
REM Outputs are collected into tools\cocoa-sdk. src\Cocoa.Cs\libs\*.coa are C#-track fixtures and are
REM deliberately left untouched.
REM Usage: tools\build-sdk.cmd
setlocal
set "ROOT=%~dp0.."

powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%\tools\build-sdk.ps1"
if errorlevel 1 exit /b 1

endlocal
