@echo off
rem ============================================================================
rem System.UI.Skia C shim build: src/Cocoa.UI.Skia/native/skia_shim.c
rem   x64 -> native/win-x64/libCocoaUISkia.dll  (MinGW-w64 gcc)
rem   x86 -> native/win-x86/libCocoaUISkia.dll  (zig cc -target x86-windows-gnu,
rem          or i686 MinGW via MINGW32_BIN)
rem Only Windows SDK headers (windows.h) are required; the shim resolves
rem libSkiaSharp.dll at runtime via LoadLibraryW + GetProcAddress.
rem Optional environment variables:
rem   MINGW_BIN   MinGW x64 bin directory (contains gcc.exe)
rem   MINGW32_BIN MinGW x86 bin directory (contains gcc.exe)
rem   ZIG         full path to zig.exe (otherwise PATH / python -m ziglang)
rem ============================================================================
setlocal enableextensions

set "ROOT=%~dp0.."
set "SRC=%ROOT%\src\Cocoa.UI.Skia\native\skia_shim.c"
set "DEF=%ROOT%\src\Cocoa.UI.Skia\native\skia_shim.def"
set "OUT64=%ROOT%\src\Cocoa.UI.Skia\native\win-x64\libCocoaUISkia.dll"
set "OUT32=%ROOT%\src\Cocoa.UI.Skia\native\win-x86\libCocoaUISkia.dll"

if not exist "%SRC%" (
    echo error: shim source not found: %SRC%
    exit /b 1
)

rem ---------------------------------------------------------------- x64
set "GCC64="
if defined MINGW_BIN if exist "%MINGW_BIN%\gcc.exe" set "GCC64=%MINGW_BIN%\gcc.exe"
if not defined GCC64 for /f "delims=" %%I in ('where gcc 2^>nul') do if not defined GCC64 set "GCC64=%%I"

if defined GCC64 (
    echo [x64] "%GCC64%" -O2 -shared ...
    "%GCC64%" -O2 -Wall -Wextra -shared -o "%OUT64%" "%SRC%" -lgdi32 -luser32 -lcomdlg32 -lshell32 -lole32
    if errorlevel 1 (
        echo error: x64 shim build failed
        exit /b 1
    )
    echo [x64] ok: %OUT64%
) else (
    echo warning: x64 gcc not found ^(set MINGW_BIN or add MinGW-w64 to PATH^) -- skipped
)

rem ---------------------------------------------------------------- x86
set "GCC32="
if defined MINGW32_BIN if exist "%MINGW32_BIN%\gcc.exe" set "GCC32=%MINGW32_BIN%\gcc.exe"

set "ZIGEXE="
if defined ZIG if exist "%ZIG%" set "ZIGEXE=%ZIG%"
if not defined ZIGEXE for /f "delims=" %%I in ('where zig 2^>nul') do if not defined ZIGEXE set "ZIGEXE=%%I"

if defined GCC32 (
    echo [x86] "%GCC32%" -O2 -shared ...
    "%GCC32%" -O2 -Wall -Wextra -shared -o "%OUT32%" "%SRC%" "%DEF%" -lgdi32 -luser32 -lcomdlg32 -lshell32 -lole32
    if errorlevel 1 (
        echo error: x86 shim build failed
        exit /b 1
    )
    echo [x86] ok: %OUT32%
    goto :done
)

if defined ZIGEXE (
    echo [x86] "%ZIGEXE%" cc -target x86-windows-gnu ...
    "%ZIGEXE%" cc -target x86-windows-gnu -O2 -Wall -Wextra -shared -o "%OUT32%" "%SRC%" "%DEF%" -lgdi32 -luser32 -lcomdlg32 -lshell32 -lole32
    if errorlevel 1 (
        echo error: x86 shim build failed ^(zig^)
        exit /b 1
    )
    echo [x86] ok: %OUT32%
    goto :done
)

rem pip-installed zig (python -m ziglang)
python -m ziglang version >nul 2>nul
if not errorlevel 1 (
    echo [x86] python -m ziglang cc -target x86-windows-gnu ...
    python -m ziglang cc -target x86-windows-gnu -O2 -Wall -Wextra -shared -o "%OUT32%" "%SRC%" "%DEF%" -lgdi32 -luser32 -lcomdlg32 -lshell32 -lole32
    if errorlevel 1 (
        echo error: x86 shim build failed ^(python -m ziglang^)
        exit /b 1
    )
    echo [x86] ok: %OUT32%
    goto :done
)

echo warning: no 32-bit toolchain found -- x86 shim skipped
echo   install one of:
echo     python -m pip install --user ziglang      ^(recommended^)
echo     winget install zig.zig
echo     i686 MinGW-w64, then set MINGW32_BIN=...\bin

:done
endlocal
