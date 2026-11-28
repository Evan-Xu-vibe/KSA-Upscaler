@echo off
setlocal
set "KSA_DLSS_FG_2X=1"
call "%~dp0Play-DLSS.cmd"
exit /b %errorlevel%
