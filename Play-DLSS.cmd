@echo off
setlocal
set "STARMAP_INSTANCE_PATH=%LOCALAPPDATA%\Borea\Instances\36cc21df-97fb-4e11-a089-a951d46ec67f"
set "KSA_DLSS_NGX=1"
set "KSA_DLSS_COMPARE="
set "KSA_DLSS_SEQUENCE_DIR="
set "KSA_DLSS_MOTION_CHECK="
pushd "%~dp0.deps\StarMap-runtime" || exit /b 1
StarMap.exe -InstancePath "%STARMAP_INSTANCE_PATH%"
set "gameExit=%errorlevel%"
popd
if not "%gameExit%"=="0" pause
exit /b %gameExit%
