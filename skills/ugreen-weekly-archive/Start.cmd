@echo off
setlocal EnableExtensions DisableDelayedExpansion
pushd "%~dp0" || exit /b 1
set "mode="
if /i "%~1"=="--install" set "mode=--install"
set "compiler=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%compiler%" set "compiler=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%compiler%" goto missing
set "work=%TEMP%\ugreen-weekly-%RANDOM%-%RANDOM%-%RANDOM%"
mkdir "%work%" || goto fail
"%compiler%" /nologo /target:winexe /codepage:65001 /optimize+ /out:"%work%\WeeklyArchive.exe" /reference:Microsoft.CSharp.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Xml.dll /reference:System.Core.dll scripts\Installer.cs scripts\WindowsIO.cs scripts\Archive.cs scripts\Schedule.cs scripts\Window.cs
if errorlevel 1 goto fail
start "" /wait "%work%\WeeklyArchive.exe" %mode%
set "result=%errorlevel%"
del /q "%work%\WeeklyArchive.exe"
rmdir "%work%"
popd
exit /b %result%

:missing
echo Windows 10/11 and .NET Framework 4.8 are required.
:fail
echo Cannot start. Extract the complete ZIP to a local folder and try again.
popd
pause
exit /b 1
