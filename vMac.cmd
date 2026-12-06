@echo off
rem vMac-M by SvenGDK. Copyright (C) 2026 SvenGDK. SPDX-License-Identifier: GPL-2.0-or-later
setlocal
set PSModulePath=
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\vmac.ps1" %*
if not errorlevel 1 exit /b
pause
exit /b 1
