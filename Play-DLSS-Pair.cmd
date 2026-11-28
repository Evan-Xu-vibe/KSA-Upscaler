@echo off
setlocal
set "KSA_DLSS_PAIR_PREVIEW=1"
call "%~dp0Play-DLSS.cmd"
exit /b %errorlevel%
