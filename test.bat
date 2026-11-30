@echo off
setlocal
.venv\Scripts\python.exe -m pytest -v tests\test_fastapi_app.py
