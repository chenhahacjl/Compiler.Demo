@echo off
REM Build self-hosted Cocoa.Co CLI (native x64) with the Cs frontend CLI -> tools\cocoa-co
REM Output: cocoa.exe (renamed from Cocoa.Cli.exe) + Cocoa.Compiler.Native.dll + System*.Native.dll + *.coa
REM Usage: tools\build-co.cmd
REM
REM A smoke test at the end compiles AND runs a tiny program with cocoa.exe; on failure the
REM script prints WARNING and exits 2 (artifacts exist but are not usable for real compiles).
REM For the verified independent toolchain use tools\build-selfhost.cmd.
setlocal
set "ROOT=%~dp0.."
set "OUT=%ROOT%\tools\cocoa-co"
set "BIN=%ROOT%\src\Cocoa.Co\Cli\bin\Debug\native\x64"

dotnet build "%ROOT%\src\Cocoa.Cs\Tools\Cli\Cocoa.Cli" --nologo || exit /b 1
dotnet run --project "%ROOT%\src\Cocoa.Cs\Tools\Cli\Cocoa.Cli" --no-build -- build -p "%ROOT%\src\Cocoa.Co\Cocoa.Co.cosln" --no-incremental || exit /b 1

if not exist "%OUT%" mkdir "%OUT%"
xcopy /y /e /i "%BIN%" "%OUT%\" >nul
copy /y "%OUT%\Cocoa.Cli.exe" "%OUT%\cocoa.exe" >nul

REM Smoke test: compile + run a tiny program (classes, fields, loops, BCL Console).
set "SMOKE_DIR=%TEMP%\co-smoke"
set "SMOKE_SRC=%SMOKE_DIR%\smoke.co"
set "SMOKE_DLL=%SMOKE_DIR%\smoke.dll"
set "SMOKE_RC=%SMOKE_DIR%\smoke.runtimeconfig.json"
if exist "%SMOKE_DIR%" rmdir /s /q "%SMOKE_DIR%" >nul 2>nul
mkdir "%SMOKE_DIR%" >nul 2>nul
(
    echo class Counter
    echo {
    echo     public field Total: i32
    echo     public function Add(v: i32^): i32
    echo     {
    echo         Total = Total + v
    echo         return Total
    echo     }
    echo }
    echo.
    echo function Main^(^): i32
    echo {
    echo     let c = new Counter^(^)
    echo     var i = 0
    echo     while i ^< 3
    echo     {
    echo         c.Add^(i^)
    echo         i = i + 1
    echo     }
    echo     if c.Total ^=^= 3
    echo     {
    echo         return 0
    echo     }
    echo     return 9
    echo }
) > "%SMOKE_SRC%"
echo {"runtimeOptions":{"tfm":"net9.0","framework":{"name":"Microsoft.NETCore.App","version":"9.0.0"}}} > "%SMOKE_RC%"
"%OUT%\cocoa.exe" compile "%SMOKE_SRC%" "%SMOKE_DLL%" >nul 2>nul
if errorlevel 1 (
    echo WARNING: cocoa.exe smoke compile failed - .coa/native route is not usable.
    echo WARNING: use tools\build-selfhost.cmd for the verified independent toolchain.
    endlocal
    exit /b 2
)
pushd "%SMOKE_DIR%"
dotnet "%SMOKE_DLL%" >nul 2>nul
set "SMOKE_EXIT=%ERRORLEVEL%"
popd
if not "%SMOKE_EXIT%"=="0" (
    echo WARNING: cocoa.exe smoke run failed ^(exit %SMOKE_EXIT%^) - .coa/native route is not usable.
    echo WARNING: use tools\build-selfhost.cmd for the verified independent toolchain.
    endlocal
    exit /b 2
)
if exist "%SMOKE_DIR%" rmdir /s /q "%SMOKE_DIR%" >nul 2>nul
echo build-co OK: %OUT%\cocoa.exe
endlocal
