@echo off
rem vMac-M by SvenGDK. Copyright (C) 2026 SvenGDK. SPDX-License-Identifier: GPL-2.0-or-later
setlocal
set PSModulePath=
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\install.ps1" %*
set result=%errorlevel%
pause
exit /b %result%
