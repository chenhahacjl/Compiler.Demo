@echo off
REM 独立自举构建（脱离 Cs 前端）：self-host bootstrap 编译器编译全量 Co 源码 + fixpoint 验证
REM 用法：tools\build-selfhost.cmd
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-selfhost.ps1"
exit /b %ERRORLEVEL%
