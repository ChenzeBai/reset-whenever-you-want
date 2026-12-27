@echo off
setlocal
cd /d "%~dp0"
set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist build mkdir build
if not exist build exit /b 1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\New-Icon.ps1 -OutputPath build\QuotaClock.ico
if errorlevel 1 exit /b 1
set "FLAGS=/nologo /codepage:65001 /optimize+ /r:System.Web.Extensions.dll"
"%CSC%" %FLAGS% /out:build\Rules.exe src\Schedule.cs src\Codex.cs tests\Rules.cs
if errorlevel 1 exit /b 1
build\Rules.exe
if errorlevel 1 exit /b 1
"%CSC%" %FLAGS% /main:QuotaClock.Smoke /win32manifest:tools\app.manifest /win32icon:build\QuotaClock.ico /out:build\Smoke.exe src\*.cs tests\Smoke.cs
if errorlevel 1 exit /b 1
build\Smoke.exe
if errorlevel 1 exit /b 1
"%CSC%" %FLAGS% /target:winexe /win32manifest:tools\app.manifest /win32icon:build\QuotaClock.ico /out:"reset whenever I want.exe" src\*.cs
if errorlevel 1 exit /b 1
echo Built "%CD%\reset whenever I want.exe"
