@echo off
setlocal EnableExtensions DisableDelayedExpansion
pushd "%~dp0" || exit /b 1
if not exist "skills\ugreen-weekly-archive\Start.cmd" (
    echo Please extract the entire ZIP before installing.
    pause
    popd
    exit /b 1
)
call "skills\ugreen-weekly-archive\Start.cmd" --install
set "result=%errorlevel%"
popd
exit /b %result%
