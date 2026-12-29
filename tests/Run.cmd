@echo off
setlocal EnableExtensions DisableDelayedExpansion
pushd "%~dp0.." || exit /b 1
set "csc=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%csc%" set "csc=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
set "opt="
if /i "%~1"=="--smb" set "opt=--smb"
set "out=%TEMP%\ugw-tests-%RANDOM%-%RANDOM%-%RANDOM%"
mkdir "%out%" || exit /b 1
"%csc%" /nologo /target:exe /codepage:65001 /define:ARCHIVE_TEST /main:Checks /out:"%out%\Checks.exe" /reference:Microsoft.CSharp.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Xml.dll /reference:System.Core.dll tests\Checks.cs skills\ugreen-weekly-archive\scripts\*.cs
if errorlevel 1 exit /b 1
"%out%\Checks.exe" "skills\ugreen-weekly-archive" %opt%
set "result=%errorlevel%"
del /q "%out%\Checks.exe"
rmdir "%out%"
popd
exit /b %result%
