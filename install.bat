@echo off
rem Double-click to build the mount and install it into sbox. "install.bat -Uninstall" removes it.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
if errorlevel 1 echo Install failed.
pause
