@echo off
setlocal
set "EXE=%~dp0bin\GpuFanControl.exe"
echo Creation de la tache planifiee GpuFanControl (demarrage auto admin sans UAC)...
schtasks /Create /TN "GpuFanControl" /TR "\"%EXE%\"" /SC ONLOGON /RL HIGHEST /F
if %ERRORLEVEL% EQU 0 (
    echo OK : GpuFanControl se lancera automatiquement au demarrage de Windows.
) else (
    echo Erreur : lance ce script en tant qu'administrateur.
)
pause
