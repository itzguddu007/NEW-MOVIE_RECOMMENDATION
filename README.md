# CineRec — Online Movie Recommendation System

A full-stack **FastAPI + NLP + TF-IDF** movie recommendation web application implementing all functional requirements (1.1–12.2), Data Dictionary entities, and persistent D1–D5 JSON data stores seeded from a CSV movie dataset.

## Tech Stack
- **Backend**: FastAPI + Uvicorn (`backend/main.py`)
- **Dataset**: CSV dataset loaded with `pandas` (`datasets/movies_dataset.csv`, 48 movies across 7 genres & 6 languages with keywords, cast, director, and plot descriptions)
- **NLP & Recommendation Engine** (`backend/recommender.py`):
  - **NLP preprocessing**: Tokenization, English stopword removal, `nltk.SnowballStemmer`, and entity normalization for directors/cast/genres
  - **TF-IDF & Cosine Similarity**: `scikit-learn` `TfidfVectorizer` (unigrams + bigrams, sublinear TF) + `cosine_similarity` for personalized user-profile vector matching, similar-movie recommendations, watchlist/history centroid matching, and semantic search
- **Frontend** (`public/`): Clean consumer UI with Home, Browse, My Library (Watchlist & Watched History), Profile & Preferences, Notifications, White/Dark mode toggle, and Admin Dashboard.
- **API Docs**: Interactive FastAPI Swagger UI available at `http://localhost:8080/docs`.

## Quick Start
Run the FastAPI server:
```bat
run.bat
```
Run the automated pytest suite:
```bat
test.bat
```

## Demo Credentials
- **Demo User**: `swarnava@cinerec.local` / `User@123`
- **Second User**: `ananya@cinerec.local` / `User@123`
- **Administrator**: `admin@cinerec.local` / `Admin@123`
