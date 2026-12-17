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
echo === 3. Build ControlsGallery (IL backend, net48; Skia) ===
cd /d "%~dp0"
cocoa build -p ControlsGallery.coproj
if errorlevel 1 exit /b 1

echo.
echo === 4. Run ===
"%~dp0bin\Debug\managed\net48\ControlsGallery.exe"
endlocal
