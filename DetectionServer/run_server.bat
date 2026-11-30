@echo off
rem Starts the detection/drive server with venv-gpu's Python (CUDA PyTorch),
rem regardless of which python/uvicorn is first on PATH.
cd /d "%~dp0"
"%~dp0venv-gpu\Scripts\python.exe" -m uvicorn server:app --host 127.0.0.1 --port 8000
