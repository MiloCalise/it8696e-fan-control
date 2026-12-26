@echo off
setlocal
echo Suppression de la tache planifiee GpuFanControl...
schtasks /Delete /TN "GpuFanControl" /F
if %ERRORLEVEL% EQU 0 (
    echo OK : demarrage automatique supprime.
) else (
    echo Tache introuvable ou droits administrateur requis.
)
pause
