@echo off
setlocal
python -I -X utf8 -u "%~dp0release.py" %*
set "result=%ERRORLEVEL%"
if not "%result%"=="0" if "%~1"=="" pause
exit /b %result%
