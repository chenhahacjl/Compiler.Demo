@echo off
REM Build self-hosted Cocoa.Co CLI (native x64) with the Cs frontend CLI -> tools\cocoa-co
REM Output: cocoa.exe (renamed from Cocoa.Cli.exe) + Cocoa.Compiler.Native.dll + System*.Native.dll + *.coa
REM Usage: tools\build-co.cmd
REM
REM NOTE: the .coa -> native route still has a runtime defect (compiling real sources reports
REM       "array index out of range"). A smoke compile runs at the end; on failure the script
REM       prints WARNING and exits 2 (artifacts exist but are not usable for real compiles).
REM       For the verified independent toolchain use tools\build-selfhost.cmd.
setlocal
set "ROOT=%~dp0.."
set "OUT=%ROOT%\tools\cocoa-co"
set "BIN=%ROOT%\src\Cocoa.Co\Cli\bin\Debug\native\x64"

dotnet build "%ROOT%\src\Cocoa.Cs\Tools\Cli\Cocoa.Cli" --nologo || exit /b 1
dotnet run --project "%ROOT%\src\Cocoa.Cs\Tools\Cli\Cocoa.Cli" --no-build -- build -p "%ROOT%\src\Cocoa.Co\Cocoa.Co.cosln" --no-incremental || exit /b 1

if not exist "%OUT%" mkdir "%OUT%"
xcopy /y /e /i "%BIN%" "%OUT%\" >nul
copy /y "%OUT%\Cocoa.Cli.exe" "%OUT%\cocoa.exe" >nul

REM Smoke test: compile a real compiler source file (Node.co).
set "SMOKE_OUT=%TEMP%\co-smoke-node.dll"
if exist "%SMOKE_OUT%" del "%SMOKE_OUT%" >nul 2>nul
"%OUT%\cocoa.exe" compile "%ROOT%\src\Cocoa.Co\Cocoa.Compiler\Syntax\Node.co" "%SMOKE_OUT%" >nul 2>nul
if errorlevel 1 (
    echo WARNING: cocoa.exe built but smoke compile failed - .coa/native route is not usable yet.
    echo WARNING: use tools\build-selfhost.cmd for the verified independent toolchain.
    endlocal
    exit /b 2
)
if exist "%SMOKE_OUT%" del "%SMOKE_OUT%" >nul 2>nul
echo build-co OK: %OUT%\cocoa.exe
endlocal
