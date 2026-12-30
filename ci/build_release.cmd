@echo off
setlocal
cd /d %~dp0..
call "%~dp0..\vsenv.bat" || exit /b 1
set ORION_PLATFORM=x64
if /i "%ORION_ARCH%"=="arm64" set ORION_PLATFORM=ARM64
msbuild Orion.slnx -restore -p:Configuration=Release -p:Platform=%ORION_PLATFORM% -maxCpuCount || exit /b 1
