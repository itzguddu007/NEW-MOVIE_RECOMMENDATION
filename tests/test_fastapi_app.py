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
