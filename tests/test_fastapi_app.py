import os
import tempfile
import shutil

import pytest
from fastapi.testclient import TestClient

from backend.main import create_app


@pytest.fixture
def client():
    tmp_dir = tempfile.mkdtemp(prefix="cinerec_fastapi_")
    base_dir = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    app = create_app(
        data_dir=tmp_dir,
        dataset_path=os.path.join(base_dir, "datasets", "movies_dataset.csv"),
        public_dir=os.path.join(base_dir, "public"),
    )
    with TestClient(app) as tc:
        yield tc
    shutil.rmtree(tmp_dir, ignore_errors=True)


def test_dataset_and_nlp_tfidf_health(client: TestClient):
    res = client.get("/api/health")
    assert res.status_code == 200
    data = res.json()
    assert data["engine"] == "FastAPI + NLP + TF-IDF"
    assert data["moviesLoaded"] >= 48

    stats = client.get("/api/dataset/stats")
    assert stats.status_code == 200
    sdata = stats.json()
    assert sdata["datasetFile"] == "movies_dataset.csv"
    assert sdata["tfidfVocabularySize"] > 200


def test_nlp_semantic_search_and_similar_tfidf(client: TestClient):
    # Semantic query using plot keywords rather than exact title
    res = client.get("/api/movies?q=dream+subconscious+heist")
    assert res.status_code == 200
    movies = res.json()
    assert any(m["Name"] == "Inception" for m in movies)

    # TF-IDF cosine similarity for Inception (MOV-1001) should surface Interstellar / The Prestige / Shutter Island
    det = client.get("/api/movies/MOV-1001")
    assert det.status_code == 200
    similar = det.json()["similar"]
    assert len(similar) > 0
    assert all("CosineSimilarity" in item for item in similar)


def test_full_user_and_admin_lifecycle(client: TestClient):
    # Guard unauthenticated access
    assert client.get("/api/profile").status_code == 401

    # Register user (1.1)
    reg = client.post(
        "/api/auth/register",
        json={
            "name": "NLP Tester",
            "email": "nlptester@test.local",
            "password": "Password123",
            "dateOfBirth": "2001-04-15",
            "preferredGenres": ["Sci-Fi", "Thriller"],
            "preferredLanguages": ["English"],
        },
    )
    assert reg.status_code == 201
    token = reg.json()["token"]
    headers = {"Authorization": f"Bearer {token}"}

    # Change & Reset Password (1.4) + Login (1.2)
    assert (
        client.post(
            "/api/auth/change-password",
            json={"currentPassword": "Password123", "newPassword": "Password456"},
            headers=headers,
        ).status_code
        == 200
    )
    assert (
        client.post(
            "/api/auth/reset-password",
            json={
                "email": "nlptester@test.local",
                "dateOfBirth": "2001-04-15",
                "newPassword": "Password789",
            },
        ).status_code
        == 200
    )
    login = client.post(
        "/api/auth/login",
        json={"email": "nlptester@test.local", "password": "Password789"},
    )
    assert login.status_code == 200
    token = login.json()["token"]
    headers = {"Authorization": f"Bearer {token}"}

    # Watchlist + History + Watched-gated Reviews (6.1 - 8.4)
    assert client.post("/api/watchlist", json={"movieId": "MOV-1002"}, headers=headers).status_code == 201
    assert (
        client.post(
            "/api/movies/MOV-1001/reviews",
            json={"rating": 5, "review": "Awesome", "markWatched": False},
            headers=headers,
        ).status_code
        == 400
    )
    assert client.post("/api/history", json={"movieId": "MOV-1001"}, headers=headers).status_code == 201
    rev = client.post(
        "/api/movies/MOV-1001/reviews",
        json={"rating": 5, "review": "Masterpiece"},
        headers=headers,
    )
    assert rev.status_code == 201
    rev_id = rev.json()["Review_ID"]

    # Personalized TF-IDF Recommendations
    recs = client.get("/api/recommendations", headers=headers)
    assert recs.status_code == 200
    bundle = recs.json()
    assert len(bundle["Personalized"]) > 0
    assert "CosineSimilarity" in bundle["Personalized"][0]
    assert len(bundle["WatchlistBased"]) > 0
    assert len(bundle["HistoryBased"]) > 0

    # Admin Login + Add Movie -> Triggers Notification + Reports
    assert client.post("/api/admin/login", json={"email": "nlptester@test.local", "password": "Password789"}).status_code == 403
    adm = client.post("/api/admin/login", json={"email": "admin@cinerec.local", "password": "Admin@123"})
    assert adm.status_code == 200
    adm_headers = {"Authorization": f"Bearer {adm.json()['token']}"}

    added = client.post(
        "/api/admin/movies",
        json={
            "name": "Quantum Drift",
            "genre": "Sci-Fi",
            "language": "English",
            "year": 2026,
            "director": "Elena Vance",
            "cast": "Actor X, Actor Y",
            "keywords": "wormhole quantum physics space",
            "description": "Explorers bend spacetime across parallel dimensions.",
            "rating": 4.6,
        },
        headers=adm_headers,
    )
    assert added.status_code == 201
    assert added.json()["notifiedUsers"] >= 1
    added_id = added.json()["movie"]["Movie_ID"]

    notifs = client.get("/api/notifications", headers=headers).json()
    assert notifs["unreadCount"] >= 1

    rep = client.get("/api/admin/reports", headers=adm_headers)
    assert rep.status_code == 200
    assert rep.json()["totalMovies"] >= 49

    # Cleanup review & movie, then logout
    assert client.delete(f"/api/admin/reviews/{rev_id}", headers=adm_headers).status_code == 200
    assert client.delete(f"/api/admin/movies/{added_id}", headers=adm_headers).status_code == 200
    assert client.post("/api/auth/logout", headers=headers).status_code == 200
    assert client.get("/api/profile", headers=headers).status_code == 401


def test_explainability_filters_dislikes_and_edge_cases(client: TestClient):
    # Empty / whitespace search returns catalog gracefully
    all_movies = client.get("/api/movies?q=%20%20%20").json()
    assert len(all_movies) >= 48

    # Duration, decade, and relevance filters
    short_movies = client.get("/api/movies?duration=short").json()
    assert all(int(m.get("DurationMinutes", 120)) < 100 for m in short_movies)
    decade_2010 = client.get("/api/movies?decade=2010s").json()
    assert all(2010 <= int(m.get("Year", 0)) <= 2019 for m in decade_2010)
    rel_movies = client.get("/api/movies?q=dream+heist&sort=relevance").json()
    assert any(m["Name"] == "Inception" for m in rel_movies)

    # Similarity score explainability fields on movie details
    det = client.get("/api/movies/MOV-1001").json()
    first_sim = det["similar"][0]
    assert "SimilarityPercent" in first_sim
    assert "ScoreNote" in first_sim
    assert "not predicted" in first_sim["ScoreNote"].lower()
    assert len(first_sim["Reasons"]) >= 1

    # Register user and verify dislike excludes from personalized, watchlist, and similar picks
    reg = client.post(
        "/api/auth/register",
        json={
            "name": "Feedback Tester",
            "email": "feedback@test.local",
            "password": "Password123",
            "dateOfBirth": "2000-01-01",
            "preferredGenres": ["Sci-Fi"],
            "preferredLanguages": ["English"],
        },
    )
    assert reg.status_code == 201
    u_headers = {"Authorization": f"Bearer {reg.json()['token']}"}

    # Add Inception (MOV-1001) to watchlist, then dislike Interstellar (MOV-1002)
    assert client.post("/api/watchlist", json={"movieId": "MOV-1001"}, headers=u_headers).status_code == 201
    assert client.post("/api/movies/MOV-1002/like", json={"value": -1}, headers=u_headers).status_code == 200

    sim_after = client.get("/api/movies/MOV-1001/similar", headers=u_headers).json()
    assert all(item["Movie_ID"] != "MOV-1002" for item in sim_after)

    wl_recs = client.get("/api/watchlist", headers=u_headers).json()["recommendations"]
    assert all(item["Movie_ID"] != "MOV-1002" for item in wl_recs)

    # Hide watched filter
    assert client.post("/api/history", json={"movieId": "MOV-1001"}, headers=u_headers).status_code == 201
    unwatched = client.get("/api/movies?hideWatched=true", headers=u_headers).json()
    assert all(m["Movie_ID"] != "MOV-1001" for m in unwatched)

    # Admin edge cases: sparse text movie, missing poster SVG fallback, and duplicate title handling
    adm = client.post("/api/admin/login", json={"email": "admin@cinerec.local", "password": "Admin@123"})
    adm_headers = {"Authorization": f"Bearer {adm.json()['token']}"}

    sparse_res = client.post(
        "/api/admin/movies",
        json={
            "name": "Dune",
            "genre": "Sci-Fi",
            "language": "English",
            "year": 1984,
            "director": "",
            "cast": "",
            "keywords": "",
            "description": "",
            "rating": 3.5,
        },
        headers=adm_headers,
    )
    assert sparse_res.status_code == 201
    sparse_movie = sparse_res.json()["movie"]
    assert sparse_movie["PosterURL"].startswith("/posters/")

    # Duplicate exact (title, year) is rejected, while different year remake is allowed & flagged in metadata
    dup_res = client.post(
        "/api/admin/movies",
        json={"name": "Dune", "genre": "Sci-Fi", "language": "English", "year": 1984},
        headers=adm_headers,
    )
    assert dup_res.status_code == 400

    remake_res = client.post(
        "/api/admin/movies",
        json={"name": "Dune", "genre": "Sci-Fi", "language": "English", "year": 2021, "description": "Desert planet sci-fi epic."},
        headers=adm_headers,
    )
    assert remake_res.status_code == 201
    meta = client.get("/api/movies/genres").json()
    assert "dune" in meta["duplicateTitles"]

    sparse_sim = client.get(f"/api/movies/{sparse_movie['Movie_ID']}/similar").json()
    assert len(sparse_sim) > 0
    assert sparse_sim[0]["SparseText"] is True
    assert any("limited plot/keyword text" in r.lower() for r in sparse_sim[0]["Reasons"])

    # Cleanup test movies
    client.delete(f"/api/admin/movies/{sparse_movie['Movie_ID']}", headers=adm_headers)
    client.delete(f"/api/admin/movies/{remake_res.json()['movie']['Movie_ID']}", headers=adm_headers)
