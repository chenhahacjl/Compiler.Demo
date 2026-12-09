@echo off
setlocal
set ROOT=%~dp0..\..\..\..
echo === 1. Build System.UI (.coa library) ===
cocoa build -p "%ROOT%\src\Cocoa.UI\System.UI.coproj"
if errorlevel 1 exit /b 1

echo.
echo === 2. Build System.UI.Skia (.coa library) ===
cocoa build -p "%ROOT%\src\Cocoa.UI.Skia\System.UI.Skia.coproj"
if errorlevel 1 exit /b 1

echo.
echo === 3. Build DeclarativeUI (IL backend, net48; Skia default, GDI fallback) ===
cd /d "%~dp0"
cocoa build -p DeclarativeUI.coproj
if errorlevel 1 exit /b 1

echo.
echo === 4. Run (ESC to quit) ===
"%~dp0bin\Debug\managed\net48\DeclarativeUI.exe"
endlocal
