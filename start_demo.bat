@echo off
rem One-click demo start: launches the detection + LLM server in its own window, then checks
rem that everything answers (server on the GPU, YOLO, LLM planner, RL policy present).
rem Afterwards: open the project in Unity, open Assets/Scenes/TestTown.unity, press Play and pick
rem Manual / Heuristic / LLM / RL on the on-screen panel (H toggles the debug panel).
cd /d "%~dp0"
netstat -ano | findstr /R /C:":8000 .*LISTENING" >nul
if errorlevel 1 (
    echo Starting the detection/LLM server...
    start "Capstone server (keep open)" cmd /k "DetectionServer\run_server.bat"
) else (
    echo Server already running on port 8000.
)
"DetectionServer\venv-gpu\Scripts\python.exe" "DetectionServer\demo_check.py"
pause
