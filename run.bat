@echo off
setlocal
if not exist .venv\Scripts\python.exe (
  echo Virtual environment .venv not found. Creating...
  python -m venv .venv
  .venv\Scripts\pip.exe install -r requirements.txt
)
echo Starting CineRec FastAPI + NLP/TF-IDF Server on http://localhost:8080/ ...
start "" "http://localhost:8080/"
.venv\Scripts\python.exe -m uvicorn backend.main:app --host 127.0.0.1 --port 8080
