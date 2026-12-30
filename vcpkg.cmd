@echo off
rem Wrapper that runs vcpkg.exe with reproducible VS-bundled tools in PATH.

call "%~dp0scripts\ensure_vcpkg.bat" || exit /b 1

call "%~dp0vsenv.bat" || exit /b 1

rem Blink-only checkouts (ORION_NO_WEBKIT=1) have no GCS access: use vcpkg's local cache.
if defined ORION_NO_WEBKIT if not defined VCPKG_BINARY_SOURCES set "VCPKG_BINARY_SOURCES=clear;default,readwrite"
if not defined VCPKG_BINARY_SOURCES set "VCPKG_BINARY_SOURCES=clear;x-gcs,gs://kagi-orion-windows-artifacts/,readwrite"

rem Windows on ARM (Directory.Build.props): libraries for ARM64, build tools for x64.
if /i "%ORION_ARCH%"=="arm64" if not defined VCPKG_DEFAULT_TRIPLET set "VCPKG_DEFAULT_TRIPLET=arm64-windows"

set VCPKG_FORCE_DOWNLOADED_BINARIES=1

"%~dp0external\vcpkg\vcpkg.exe" %* --z-tool-data-file="%~dp0vcpkg-tools.json"
exit /b %errorlevel%
