@echo off
setlocal
py -3 -B "%~dp0build_installer.py" %*
set "result=%errorlevel%"
exit /b %result%
