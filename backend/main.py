import os
from typing import Any, Dict, List, Optional

from fastapi import Depends, FastAPI, Header, HTTPException, Query, Request
from fastapi.middleware.cors import CORSMiddleware
from fastapi.responses import FileResponse, JSONResponse
from pydantic import BaseModel

from backend.auth import AuthService, generate_salt, hash_password, verify_password
from backend.datastore import DataStore, now_iso, to_public_user
from backend.posters import ensure_poster_file
from backend.recommender import RecommendationEngine


BASE_DIR = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DEFAULT_DATA_DIR = os.environ.get("CINEREC_DATA_DIR", os.path.join(BASE_DIR, "data"))
DEFAULT_DATASET_PATH = os.environ.get(
    "CINEREC_DATASET_PATH", os.path.join(BASE_DIR, "datasets", "movies_dataset.csv")
)
PUBLIC_DIR = os.environ.get("CINEREC_PUBLIC_DIR", os.path.join(BASE_DIR, "public"))


class RegisterRequest(BaseModel):
    name: str
    email: str
    password: str
    dateOfBirth: str
    preferredGenres: List[str] = []
    preferredLanguages: List[str] = []


class LoginRequest(BaseModel):
    email: str
    password: str


class ChangePasswordRequest(BaseModel):
    currentPassword: str
    newPassword: str


class ResetPasswordRequest(BaseModel):
    email: str
    dateOfBirth: str
    newPassword: str


class ProfileUpdateRequest(BaseModel):
    name: Optional[str] = None
    dateOfBirth: Optional[str] = None
    preferredGenres: Optional[List[str]] = None
    preferredLanguages: Optional[List[str]] = None
    notificationPrefs: Optional[Dict[str, bool]] = None


class ReviewCreateRequest(BaseModel):
    rating: int
    review: str = ""
    markWatched: bool = False


class ReviewEditRequest(BaseModel):
    rating: int
    review: str = ""


class ReportRequest(BaseModel):
    reason: str = "Inappropriate content"


class LikeRequest(BaseModel):
    value: int = 0


class WatchlistAddRequest(BaseModel):
    movieId: str
    status: str = "Plan to Watch"


class HistoryAddRequest(BaseModel):
    movieId: str


class MovieUpsertRequest(BaseModel):
    name: str
    genre: str
    language: str
    year: int = 2025
    director: str = "Unknown"
    cast: str = "Ensemble Cast"
    keywords: str = ""
    description: str = ""
    rating: float = 4.0
    durationMinutes: int = 120
    accentColor: str = "#38bdf8"
    posterUrl: str = ""


class MoviePatchRequest(BaseModel):
    name: Optional[str] = None
    genre: Optional[str] = None
    language: Optional[str] = None
    year: Optional[int] = None
    director: Optional[str] = None
    cast: Optional[str] = None
    keywords: Optional[str] = None
    description: Optional[str] = None
    rating: Optional[float] = None
    durationMinutes: Optional[int] = None
    accentColor: Optional[str] = None
    posterUrl: Optional[str] = None


class AdminUserUpdateRequest(BaseModel):
    active: Optional[bool] = None
    role: Optional[str] = None


def create_app(
    data_dir: str = DEFAULT_DATA_DIR,
    dataset_path: str = DEFAULT_DATASET_PATH,
    public_dir: str = PUBLIC_DIR,
) -> FastAPI:
    app = FastAPI(
        title="CineRec — Online Movie Recommendation System",
        description="FastAPI + NLP (SnowballStemmer) + TF-IDF Cosine Similarity Movie Recommendation System",
        version="2.0.0",
    )

    app.add_middleware(
        CORSMiddleware,
        allow_origins=["*"],
        allow_credentials=True,
        allow_methods=["*"],
        allow_headers=["*"],
    )

    store = DataStore(
        data_dir=data_dir,
        dataset_path=dataset_path,
        posters_dir=os.path.join(public_dir, "posters"),
    )
    auth = AuthService()
    rec_engine = RecommendationEngine(store)

    @app.exception_handler(HTTPException)
    async def http_exception_handler(request: Request, exc: HTTPException):
        return JSONResponse(status_code=exc.status_code, content={"error": str(exc.detail)})

    def extract_token(authorization: Optional[str]) -> Optional[str]:
        if authorization and authorization.lower().startswith("bearer "):
            return authorization[7:].strip()
        return None

    def get_optional_user(authorization: Optional[str] = Header(default=None)) -> Optional[Dict[str, Any]]:
        token = extract_token(authorization)
        session = auth.validate_token(token)
        if not session:
            return None
        with store.lock:
            u = store.find_user_by_id(session.user_id)
            if u and u.get("Active", True):
                return u
        return None

    def require_user(authorization: Optional[str] = Header(default=None)) -> Dict[str, Any]:
        token = extract_token(authorization)
        session = auth.validate_token(token)
        if not session:
            raise HTTPException(status_code=401, detail="Authentication required. Please log in.")
        with store.lock:
            u = store.find_user_by_id(session.user_id)
        if not u or not u.get("Active", True):
            raise HTTPException(status_code=401, detail="Session invalid or account suspended.")
        return u

    def require_admin(user: Dict[str, Any] = Depends(require_user)) -> Dict[str, Any]:
        if str(user.get("Role", "")).lower() != "admin":
            raise HTTPException(status_code=403, detail="Administrator access required.")
        return user

    # ==================== HEALTH & DATASET ====================

    @app.get("/api/health")
    def health():
        return {
            "status": "ok",
            "engine": "FastAPI + NLP + TF-IDF",
            "moviesLoaded": len(store.movies),
            "time": now_iso(),
        }

    @app.get("/api/dataset/stats")
    def dataset_stats():
        rec_engine._ensure_index()
        vocab = int(rec_engine._tfidf_matrix.shape[1]) if rec_engine._tfidf_matrix is not None else 0
        return {
            "datasetFile": os.path.basename(dataset_path),
            "totalMovies": len(store.movies),
            "tfidfVocabularySize": vocab,
            "nlpPipeline": "Tokenization + Stopword Removal + SnowballStemmer + Bigram TF-IDF + Cosine Similarity",
        }

    @app.post("/api/admin/dataset/reload")
    def admin_reload_dataset(admin: Dict[str, Any] = Depends(require_admin)):
        with store.lock:
            added = store.load_movies_from_dataset(merge_existing=True)
        rec_engine.rebuild_index()
        return {"message": f"Dataset reloaded ({added} new movies added).", "totalMovies": len(store.movies)}

    # ==================== AUTH & ACCOUNT ====================

    @app.post("/api/auth/register", status_code=201)
    def register(body: RegisterRequest):
        name = body.name.strip()
        email = body.email.strip().lower()
        password = body.password
        dob = body.dateOfBirth.strip()

        if not name or not email or not password:
            raise HTTPException(status_code=400, detail="Name, email, and password are required.")
        if len(password) < 6:
            raise HTTPException(status_code=400, detail="Password must be at least 6 characters.")
        if not dob:
            raise HTTPException(status_code=400, detail="Date of birth is required.")

        with store.lock:
            if store.find_user_by_email(email):
                raise HTTPException(status_code=409, detail="An account with this email already exists.")
            salt = generate_salt()
            created = {
                "User_ID": store.next_id("USR"),
                "Name": name,
                "Email": email,
                "Salt": salt,
                "PasswordHash": hash_password(password, salt),
                "DateOfBirth": dob,
                "PreferredGenres": body.preferredGenres or ["Action", "Drama"],
                "PreferredLanguages": body.preferredLanguages or ["English"],
                "NotificationPrefs": {"NewMovieAlerts": True, "RecommendationAlerts": True},
                "Role": "User",
                "Active": True,
                "CreatedAt": now_iso(),
            }
            store.users.append(created)
            store.save_d1()

        token = auth.create_session(created["User_ID"], created["Role"])
        rec_engine.refresh_and_get_personalized(created["User_ID"], allow_notification=False)
        return {"token": token, "user": to_public_user(created)}

    def _handle_login(body: LoginRequest, admin_only: bool):
        email = body.email.strip().lower()
        password = body.password
        if not email or not password:
            raise HTTPException(status_code=400, detail="Email and password are required.")

        with store.lock:
            user = store.find_user_by_email(email)

        if not user or not verify_password(password, user.get("Salt", ""), user.get("PasswordHash", "")):
            raise HTTPException(status_code=401, detail="Invalid email or password.")
        if not user.get("Active", True):
            raise HTTPException(status_code=403, detail="Account is suspended. Please contact an administrator.")
        if admin_only and str(user.get("Role", "")).lower() != "admin":
            raise HTTPException(status_code=403, detail="Administrator privileges required for Admin Login.")

        token = auth.create_session(user["User_ID"], user["Role"])
        return {"token": token, "user": to_public_user(user)}

    @app.post("/api/auth/login")
    def login(body: LoginRequest):
        return _handle_login(body, admin_only=False)

    @app.post("/api/admin/login")
    def admin_login(body: LoginRequest):
        return _handle_login(body, admin_only=True)

    @app.post("/api/auth/logout")
    def logout(authorization: Optional[str] = Header(default=None)):
        auth.invalidate_token(extract_token(authorization))
        return {"message": "Logged out successfully."}

    @app.post("/api/auth/change-password")
    def change_password(body: ChangePasswordRequest, user: Dict[str, Any] = Depends(require_user)):
        if not verify_password(body.currentPassword, user.get("Salt", ""), user.get("PasswordHash", "")):
            raise HTTPException(status_code=400, detail="Current password is incorrect.")
        if len(body.newPassword) < 6:
            raise HTTPException(status_code=400, detail="New password must be at least 6 characters.")
        with store.lock:
            salt = generate_salt()
            user["Salt"] = salt
            user["PasswordHash"] = hash_password(body.newPassword, salt)
            store.save_d1()
        return {"message": "Password updated successfully."}

    @app.post("/api/auth/reset-password")
    def reset_password(body: ResetPasswordRequest):
        if not body.email.strip() or not body.dateOfBirth.strip() or not body.newPassword:
            raise HTTPException(status_code=400, detail="Email, date of birth, and new password are required.")
        if len(body.newPassword) < 6:
            raise HTTPException(status_code=400, detail="New password must be at least 6 characters.")
        with store.lock:
            user = store.find_user_by_email(body.email)
            if not user or user.get("DateOfBirth", "").strip().lower() != body.dateOfBirth.strip().lower():
                raise HTTPException(status_code=400, detail="Verification failed: email and date of birth do not match.")
            salt = generate_salt()
            user["Salt"] = salt
            user["PasswordHash"] = hash_password(body.newPassword, salt)
            store.save_d1()
        return {"message": "Password has been reset. You can now sign in."}

    @app.get("/api/auth/me")
    def auth_me(user: Dict[str, Any] = Depends(require_user)):
        return to_public_user(user)

    # ==================== PROFILE ====================

    @app.get("/api/profile")
    def get_profile(user: Dict[str, Any] = Depends(require_user)):
        return to_public_user(user)

    @app.put("/api/profile")
    def update_profile(body: ProfileUpdateRequest, user: Dict[str, Any] = Depends(require_user)):
        with store.lock:
            if body.name and body.name.strip():
                user["Name"] = body.name.strip()
                for r in store.reviews:
                    if r["User_ID"] == user["User_ID"]:
                        r["UserName"] = user["Name"]
                store.save_d3()
            if body.dateOfBirth and body.dateOfBirth.strip():
                user["DateOfBirth"] = body.dateOfBirth.strip()
            if body.preferredGenres is not None:
                user["PreferredGenres"] = body.preferredGenres
            if body.preferredLanguages is not None:
                user["PreferredLanguages"] = body.preferredLanguages
            if body.notificationPrefs is not None:
                prefs = user.setdefault(
                    "NotificationPrefs", {"NewMovieAlerts": True, "RecommendationAlerts": True}
                )
                if "newMovieAlerts" in body.notificationPrefs:
                    prefs["NewMovieAlerts"] = bool(body.notificationPrefs["newMovieAlerts"])
                if "recommendationAlerts" in body.notificationPrefs:
                    prefs["RecommendationAlerts"] = bool(body.notificationPrefs["recommendationAlerts"])
            store.save_d1()

        rec_engine.refresh_and_get_personalized(user["User_ID"], allow_notification=True)
        return to_public_user(user)

    # ==================== MOVIES & NLP SEARCH ====================

    @app.get("/api/movies")
    def search_movies(
        q: str = "",
        genre: str = "",
        language: str = "",
        year: Optional[str] = None,
        decade: Optional[str] = None,
        duration: Optional[str] = None,
        minRating: Optional[str] = None,
        hideWatched: bool = False,
        sort: str = "popular",
        maybe_user: Optional[Dict[str, Any]] = Depends(get_optional_user),
    ):
        q_clean = q.strip()
        genre_clean = genre.strip()
        lang_clean = language.strip()
        decade_clean = (decade or "").strip().lower()
        duration_clean = (duration or "").strip().lower()
        year_filter = int(year) if year and year.strip().isdigit() else 0
        try:
            min_rating = float(minRating) if minRating and minRating.strip() else 0.0
        except ValueError:
            min_rating = 0.0

        nlp_scores = rec_engine.search_nlp_scores(q_clean) if q_clean else {}

        with store.lock:
            watched_ids = (
                {
                    h["Movie_ID"]
                    for h in store.behavior["ViewingHistory"]
                    if h["User_ID"] == maybe_user["User_ID"]
                }
                if (hideWatched and maybe_user)
                else set()
            )
            results: List[Dict[str, Any]] = []
            ql = q_clean.lower()
            for m in store.movies:
                if hideWatched and m["Movie_ID"] in watched_ids:
                    continue
                if q_clean:
                    direct_match = (
                        ql in m.get("Name", "").lower()
                        or ql in m.get("Director", "").lower()
                        or ql in m.get("Cast", "").lower()
                        or ql in m.get("Description", "").lower()
                        or ql in m.get("Keywords", "").lower()
                    )
                    if not direct_match and nlp_scores.get(m["Movie_ID"], 0.0) < 0.06:
                        continue
                if genre_clean and m.get("Genre", "").lower() != genre_clean.lower():
                    continue
                if lang_clean and m.get("Language", "").lower() != lang_clean.lower():
                    continue
                m_year = int(m.get("Year", 0))
                if year_filter > 0 and m_year != year_filter:
                    continue
                if decade_clean:
                    if decade_clean.startswith("classic") and m_year >= 1990:
                        continue
                    elif decade_clean.startswith("1990") and not (1990 <= m_year <= 1999):
                        continue
                    elif decade_clean.startswith("2000") and not (2000 <= m_year <= 2009):
                        continue
                    elif decade_clean.startswith("2010") and not (2010 <= m_year <= 2019):
                        continue
                    elif decade_clean.startswith("2020") and m_year < 2020:
                        continue
                m_dur = int(m.get("DurationMinutes", 120) or 120)
                if duration_clean == "short" and m_dur >= 100:
                    continue
                elif duration_clean == "standard" and not (100 <= m_dur <= 140):
                    continue
                elif duration_clean == "long" and m_dur <= 140:
                    continue
                if min_rating > 0 and float(m.get("Rating", 0)) < min_rating:
                    continue
                results.append(m)

            if q_clean and nlp_scores and sort in ("popular", "relevance"):
                results.sort(
                    key=lambda m: (
                        1 if ql in m.get("Name", "").lower() else 0,
                        nlp_scores.get(m["Movie_ID"], 0.0),
                        float(m.get("Rating", 0)),
                    ),
                    reverse=True,
                )
            elif sort == "rating":
                results.sort(key=lambda m: float(m.get("Rating", 0)), reverse=True)
            elif sort == "year":
                results.sort(key=lambda m: int(m.get("Year", 0)), reverse=True)
            elif sort == "name":
                results.sort(key=lambda m: (m.get("Name", "").lower(), int(m.get("Year", 0))))
            else:
                results.sort(
                    key=lambda m: float(m.get("Rating", 0)) * 15.0 + int(m.get("WatchCount", 0)),
                    reverse=True,
                )

            if maybe_user and (
                q_clean or genre_clean or lang_clean or year_filter > 0 or decade_clean or duration_clean or min_rating > 0
            ):
                store.behavior["SearchHistory"].append(
                    {
                        "User_ID": maybe_user["User_ID"],
                        "Name": q_clean,
                        "Genre": genre_clean,
                        "Language": lang_clean,
                        "Year": year_filter,
                        "MinRating": min_rating,
                        "SearchedAt": now_iso(),
                    }
                )
                if len(store.behavior["SearchHistory"]) > 500:
                    store.behavior["SearchHistory"] = store.behavior["SearchHistory"][-500:]
                store.save_d4()

        return results

    @app.get("/api/movies/popular")
    def popular_movies():
        return rec_engine.get_popular_movies(12)

    @app.get("/api/movies/genres")
    def movie_metadata():
        genres = ["Action", "Comedy", "Drama", "Horror", "Romance", "Thriller", "Sci-Fi"]
        languages = set()
        years = set()
        title_counts: Dict[str, int] = {}
        with store.lock:
            for m in store.movies:
                if m.get("Genre") and m["Genre"] not in genres:
                    genres.append(m["Genre"])
                if m.get("Language"):
                    languages.add(m["Language"])
                if m.get("Year"):
                    years.add(int(m["Year"]))
                key = m.get("Name", "").strip().lower()
                if key:
                    title_counts[key] = title_counts.get(key, 0) + 1
        return {
            "genres": genres,
            "languages": sorted(languages),
            "years": sorted(years, reverse=True),
            "decades": ["2020s", "2010s", "2000s", "1990s", "Classic (<1990)"],
            "duplicateTitles": sorted([t for t, c in title_counts.items() if c > 1]),
        }

    @app.get("/api/movies/{movie_id}")
    def get_movie_details(movie_id: str, user: Optional[Dict[str, Any]] = Depends(get_optional_user)):
        with store.lock:
            movie = store.find_movie(movie_id)
            if not movie:
                raise HTTPException(status_code=404, detail="Movie not found.")
            title_low = movie.get("Name", "").strip().lower()
            dup_count = sum(1 for m in store.movies if m.get("Name", "").strip().lower() == title_low)
            reviews = sorted(
                [r for r in store.reviews if r["Movie_ID"] == movie_id],
                key=lambda r: r.get("UpdatedAt", ""),
                reverse=True,
            )
            in_wl = False
            watched = False
            like_val = 0
            my_rev = None
            uid = user["User_ID"] if user else None
            if user:
                in_wl = any(w["User_ID"] == uid and w["Movie_ID"] == movie_id for w in store.behavior["Watchlist"])
                watched = any(h["User_ID"] == uid and h["Movie_ID"] == movie_id for h in store.behavior["ViewingHistory"])
                for l in store.behavior["Likes"]:
                    if l["User_ID"] == uid and l["Movie_ID"] == movie_id:
                        like_val = int(l["Value"])
                        break
                for r in reviews:
                    if r["User_ID"] == uid:
                        my_rev = r
                        break

        similar = rec_engine.get_similar_movies(movie_id, 6, user_id=uid)
        return {
            "movie": movie,
            "reviews": reviews,
            "similar": similar,
            "inWatchlist": in_wl,
            "watched": watched,
            "likeValue": like_val,
            "myReview": my_rev,
            "duplicateTitleCount": dup_count,
        }

    @app.get("/api/movies/{movie_id}/similar")
    def get_similar(movie_id: str, user: Optional[Dict[str, Any]] = Depends(get_optional_user)):
        with store.lock:
            if not store.find_movie(movie_id):
                raise HTTPException(status_code=404, detail="Movie not found.")
        return rec_engine.get_similar_movies(movie_id, 6, user_id=user["User_ID"] if user else None)

    # ==================== RATINGS, REVIEWS & LIKES ====================

    @app.get("/api/movies/{movie_id}/reviews")
    def get_movie_reviews(movie_id: str):
        with store.lock:
            return sorted(
                [r for r in store.reviews if r["Movie_ID"] == movie_id],
                key=lambda r: r.get("UpdatedAt", ""),
                reverse=True,
            )

    @app.post("/api/movies/{movie_id}/reviews", status_code=201)
    def add_review(movie_id: str, body: ReviewCreateRequest, user: Dict[str, Any] = Depends(require_user)):
        if body.rating < 1 or body.rating > 5:
            raise HTTPException(status_code=400, detail="Rating must be between 1 and 5 stars.")
        text = body.review.strip()
        uid = user["User_ID"]

        with store.lock:
            movie = store.find_movie(movie_id)
            if not movie:
                raise HTTPException(status_code=404, detail="Movie not found.")

            has_watched = any(
                h["User_ID"] == uid and h["Movie_ID"] == movie_id
                for h in store.behavior["ViewingHistory"]
            )
            if text and not has_watched:
                if body.markWatched:
                    store.behavior["ViewingHistory"].append(
                        {
                            "History_ID": store.next_id("HIS"),
                            "User_ID": uid,
                            "Movie_ID": movie_id,
                            "Date": now_iso(),
                        }
                    )
                    movie["WatchCount"] = int(movie.get("WatchCount", 0)) + 1
                    store.save_d4()
                else:
                    raise HTTPException(
                        status_code=400,
                        detail="Please watch or mark this movie as watched before writing a review.",
                    )

            saved = None
            for r in store.reviews:
                if r["User_ID"] == uid and r["Movie_ID"] == movie_id:
                    saved = r
                    break

            if saved:
                saved["Rating"] = body.rating
                saved["Review"] = text
                saved["UpdatedAt"] = now_iso()
            else:
                ts = now_iso()
                saved = {
                    "Review_ID": store.next_id("REV"),
                    "User_ID": uid,
                    "UserName": user["Name"],
                    "Movie_ID": movie_id,
                    "MovieName": movie["Name"],
                    "Rating": body.rating,
                    "Review": text,
                    "Reported": False,
                    "ReportReason": "",
                    "CreatedAt": ts,
                    "UpdatedAt": ts,
                }
                store.reviews.append(saved)

            store.recalculate_movie_rating(movie_id)
            store.save_d2()
            store.save_d3()

        rec_engine.refresh_and_get_personalized(uid, allow_notification=True)
        return saved

    @app.put("/api/reviews/{review_id}")
    def edit_review(review_id: str, body: ReviewEditRequest, user: Dict[str, Any] = Depends(require_user)):
        if body.rating < 1 or body.rating > 5:
            raise HTTPException(status_code=400, detail="Rating must be between 1 and 5 stars.")
        with store.lock:
            target = next((r for r in store.reviews if r["Review_ID"] == review_id), None)
            if not target:
                raise HTTPException(status_code=404, detail="Review not found.")
            if target["User_ID"] != user["User_ID"]:
                raise HTTPException(status_code=403, detail="You can only edit your own review.")
            target["Rating"] = body.rating
            target["Review"] = body.review.strip()
            target["UpdatedAt"] = now_iso()
            store.recalculate_movie_rating(target["Movie_ID"])
            store.save_d2()
            store.save_d3()

        rec_engine.refresh_and_get_personalized(user["User_ID"], allow_notification=True)
        return target

    @app.delete("/api/reviews/{review_id}")
    def delete_own_review(review_id: str, user: Dict[str, Any] = Depends(require_user)):
        with store.lock:
            target = next((r for r in store.reviews if r["Review_ID"] == review_id), None)
            if not target:
                raise HTTPException(status_code=404, detail="Review not found.")
            if target["User_ID"] != user["User_ID"]:
                raise HTTPException(status_code=403, detail="You can only delete your own review.")
            mid = target["Movie_ID"]
            store.reviews.remove(target)
            store.recalculate_movie_rating(mid)
            store.save_d2()
            store.save_d3()

        rec_engine.refresh_and_get_personalized(user["User_ID"], allow_notification=False)
        return {"message": "Review deleted."}

    @app.post("/api/reviews/{review_id}/report")
    def report_review(review_id: str, body: ReportRequest, user: Dict[str, Any] = Depends(require_user)):
        with store.lock:
            target = next((r for r in store.reviews if r["Review_ID"] == review_id), None)
            if not target:
                raise HTTPException(status_code=404, detail="Review not found.")
            target["Reported"] = True
            target["ReportReason"] = body.reason.strip() or "Inappropriate content"
            store.save_d3()
        return {"message": "Review reported for administrator review."}

    @app.post("/api/movies/{movie_id}/like")
    def like_movie(movie_id: str, body: LikeRequest, user: Dict[str, Any] = Depends(require_user)):
        uid = user["User_ID"]
        with store.lock:
            if not store.find_movie(movie_id):
                raise HTTPException(status_code=404, detail="Movie not found.")
            existing = next(
                (l for l in store.behavior["Likes"] if l["User_ID"] == uid and l["Movie_ID"] == movie_id),
                None,
            )
            if body.value == 0:
                if existing:
                    store.behavior["Likes"].remove(existing)
            else:
                norm = 1 if body.value > 0 else -1
                if existing:
                    existing["Value"] = norm
                    existing["UpdatedAt"] = now_iso()
                else:
                    store.behavior["Likes"].append(
                        {
                            "User_ID": uid,
                            "Movie_ID": movie_id,
                            "Value": norm,
                            "UpdatedAt": now_iso(),
                        }
                    )
            store.save_d4()

        rec_engine.refresh_and_get_personalized(uid, allow_notification=True)
        return {"likeValue": body.value}

    # ==================== RECOMMENDATIONS ====================

    @app.get("/api/recommendations")
    def get_recommendations(user: Dict[str, Any] = Depends(require_user)):
        return rec_engine.get_full_bundle(user["User_ID"])

    @app.get("/api/recommendations/genre")
    def get_genre_recommendations(genre: Optional[str] = None, user: Dict[str, Any] = Depends(require_user)):
        return rec_engine.get_genre_based(user["User_ID"], genre)

    @app.post("/api/recommendations/refresh")
    def refresh_recommendations(user: Dict[str, Any] = Depends(require_user)):
        items, trace = rec_engine.refresh_and_get_personalized(user["User_ID"], allow_notification=True)
        return {"items": items, "pipelineTrace": trace}

    # ==================== WATCHLIST ====================

    @app.get("/api/watchlist")
    def get_watchlist(user: Dict[str, Any] = Depends(require_user)):
        uid = user["User_ID"]
        items: List[Dict[str, Any]] = []
        wl_ids = set()
        with store.lock:
            raw = sorted(
                [w for w in store.behavior["Watchlist"] if w["User_ID"] == uid],
                key=lambda w: w.get("AddedAt", ""),
                reverse=True,
            )
            for w in raw:
                m = store.find_movie(w["Movie_ID"])
                if m:
                    wl_ids.add(m["Movie_ID"])
                    items.append({"status": w.get("Status", "Plan to Watch"), "addedAt": w.get("AddedAt", ""), "movie": m})
        recs = rec_engine.get_seeded_recommendations(uid, wl_ids, "your watchlist")
        return {"items": items, "recommendations": recs}

    @app.post("/api/watchlist", status_code=201)
    def add_watchlist(body: WatchlistAddRequest, user: Dict[str, Any] = Depends(require_user)):
        uid = user["User_ID"]
        with store.lock:
            if not store.find_movie(body.movieId):
                raise HTTPException(status_code=404, detail="Movie not found.")
            exists = any(w["User_ID"] == uid and w["Movie_ID"] == body.movieId for w in store.behavior["Watchlist"])
            if not exists:
                store.behavior["Watchlist"].append(
                    {
                        "User_ID": uid,
                        "Movie_ID": body.movieId,
                        "Status": body.status.strip() or "Plan to Watch",
                        "AddedAt": now_iso(),
                    }
                )
                store.save_d4()
        rec_engine.refresh_and_get_personalized(uid, allow_notification=False)
        return {"message": "Added to watchlist."}

    @app.delete("/api/watchlist/{movie_id}")
    def remove_watchlist(movie_id: str, user: Dict[str, Any] = Depends(require_user)):
        uid = user["User_ID"]
        with store.lock:
            before = len(store.behavior["Watchlist"])
            store.behavior["Watchlist"] = [
                w for w in store.behavior["Watchlist"] if not (w["User_ID"] == uid and w["Movie_ID"] == movie_id)
            ]
            if len(store.behavior["Watchlist"]) != before:
                store.save_d4()
        rec_engine.refresh_and_get_personalized(uid, allow_notification=False)
        return {"message": "Removed from watchlist."}

    # ==================== VIEWING HISTORY ====================

    @app.get("/api/history")
    def get_history(user: Dict[str, Any] = Depends(require_user)):
        uid = user["User_ID"]
        items: List[Dict[str, Any]] = []
        hist_ids = set()
        with store.lock:
            raw = sorted(
                [h for h in store.behavior["ViewingHistory"] if h["User_ID"] == uid],
                key=lambda h: h.get("Date", ""),
                reverse=True,
            )
            for h in raw:
                m = store.find_movie(h["Movie_ID"])
                if m:
                    hist_ids.add(m["Movie_ID"])
                    items.append({"historyId": h.get("History_ID", ""), "watchedAt": h.get("Date", ""), "movie": m})
        recs = rec_engine.get_seeded_recommendations(uid, hist_ids, "your viewing history")
        return {"items": items, "recommendations": recs}

    @app.post("/api/history", status_code=201)
    def record_history(body: HistoryAddRequest, user: Dict[str, Any] = Depends(require_user)):
        uid = user["User_ID"]
        with store.lock:
            movie = store.find_movie(body.movieId)
            if not movie:
                raise HTTPException(status_code=404, detail="Movie not found.")
            existing = next(
                (h for h in store.behavior["ViewingHistory"] if h["User_ID"] == uid and h["Movie_ID"] == body.movieId),
                None,
            )
            if existing:
                existing["Date"] = now_iso()
            else:
                store.behavior["ViewingHistory"].append(
                    {
                        "History_ID": store.next_id("HIS"),
                        "User_ID": uid,
                        "Movie_ID": body.movieId,
                        "Date": now_iso(),
                    }
                )
            movie["WatchCount"] = int(movie.get("WatchCount", 0)) + 1
            store.save_d2()
            store.save_d4()
        rec_engine.refresh_and_get_personalized(uid, allow_notification=True)
        return {"message": "Viewing history recorded."}

    @app.delete("/api/history")
    def clear_all_history(user: Dict[str, Any] = Depends(require_user)):
        uid = user["User_ID"]
        with store.lock:
            store.behavior["ViewingHistory"] = [
                h for h in store.behavior["ViewingHistory"] if h["User_ID"] != uid
            ]
            store.save_d4()
        rec_engine.refresh_and_get_personalized(uid, allow_notification=False)
        return {"message": "Viewing history updated."}

    @app.delete("/api/history/{item_or_movie_id}")
    def remove_history_item(item_or_movie_id: str, user: Dict[str, Any] = Depends(require_user)):
        uid = user["User_ID"]
        with store.lock:
            store.behavior["ViewingHistory"] = [
                h
                for h in store.behavior["ViewingHistory"]
                if not (
                    h["User_ID"] == uid
                    and (h["Movie_ID"] == item_or_movie_id or h.get("History_ID") == item_or_movie_id)
                )
            ]
            store.save_d4()
        rec_engine.refresh_and_get_personalized(uid, allow_notification=False)
        return {"message": "Viewing history updated."}

    # ==================== NOTIFICATIONS ====================

    @app.get("/api/notifications")
    def get_notifications(user: Dict[str, Any] = Depends(require_user)):
        uid = user["User_ID"]
        with store.lock:
            items = sorted(
                [n for n in store.rec_store["Notifications"] if n["User_ID"] == uid],
                key=lambda n: n.get("CreatedAt", ""),
                reverse=True,
            )
            unread = sum(1 for n in items if not n.get("Read", False))
            return {"items": items, "unreadCount": unread}

    @app.post("/api/notifications/read-all")
    def mark_all_read(user: Dict[str, Any] = Depends(require_user)):
        uid = user["User_ID"]
        with store.lock:
            for n in store.rec_store["Notifications"]:
                if n["User_ID"] == uid:
                    n["Read"] = True
            store.save_d5()
        return {"message": "All notifications marked as read."}

    @app.post("/api/notifications/{notif_id}/read")
    def mark_read(notif_id: str, user: Dict[str, Any] = Depends(require_user)):
        uid = user["User_ID"]
        with store.lock:
            n = next(
                (item for item in store.rec_store["Notifications"] if item["Notif_ID"] == notif_id and item["User_ID"] == uid),
                None,
            )
            if not n:
                raise HTTPException(status_code=404, detail="Notification not found.")
            n["Read"] = True
            store.save_d5()
        return {"message": "Notification marked as read."}

    @app.delete("/api/notifications/{notif_id}")
    def delete_notification(notif_id: str, user: Dict[str, Any] = Depends(require_user)):
        uid = user["User_ID"]
        with store.lock:
            store.rec_store["Notifications"] = [
                n for n in store.rec_store["Notifications"] if not (n["Notif_ID"] == notif_id and n["User_ID"] == uid)
            ]
            store.save_d5()
        return {"message": "Notification deleted."}

    # ==================== ADMIN MANAGEMENT ====================

    @app.post("/api/admin/movies", status_code=201)
    def admin_add_movie(body: MovieUpsertRequest, admin: Dict[str, Any] = Depends(require_admin)):
        name = body.name.strip()
        genre = body.genre.strip()
        lang = body.language.strip()
        if not name or not genre or not lang:
            raise HTTPException(status_code=400, detail="Movie name, genre, and language are required.")
        rating = max(1.0, min(5.0, round(float(body.rating), 1)))
        movie = {
            "Movie_ID": store.next_id("MOV"),
            "Name": name,
            "Genre": genre,
            "Language": lang,
            "Year": body.year,
            "Director": body.director.strip() or "Unknown",
            "Cast": body.cast.strip() or "Ensemble Cast",
            "Keywords": body.keywords.strip(),
            "Description": body.description.strip(),
            "BaseRating": rating,
            "Rating": rating,
            "RatingCount": 0,
            "WatchCount": 0,
            "DurationMinutes": body.durationMinutes if body.durationMinutes > 0 else 120,
            "AccentColor": body.accentColor.strip() or "#38bdf8",
            "PosterURL": body.posterUrl.strip(),
            "CreatedAt": now_iso(),
        }
        with store.lock:
            dup = any(
                m.get("Name", "").strip().lower() == name.lower() and int(m.get("Year", 0)) == int(body.year)
                for m in store.movies
            )
            if dup:
                raise HTTPException(
                    status_code=400,
                    detail="A movie with this title and release year already exists.",
                )
            if not movie["PosterURL"]:
                movie["PosterURL"] = ensure_poster_file(movie, store.posters_dir)
            store.movies.append(movie)
            store.save_d2()
        rec_engine.rebuild_index()
        notified = rec_engine.notify_users_for_new_movie(movie)
        return {"movie": movie, "notifiedUsers": notified}

    @app.put("/api/admin/movies/{movie_id}")
    def admin_update_movie(movie_id: str, body: MoviePatchRequest, admin: Dict[str, Any] = Depends(require_admin)):
        with store.lock:
            movie = store.find_movie(movie_id)
            if not movie:
                raise HTTPException(status_code=404, detail="Movie not found.")
            next_name = body.name.strip() if (body.name and body.name.strip()) else movie["Name"]
            next_year = body.year if body.year is not None else int(movie.get("Year", 0))
            dup = any(
                m["Movie_ID"] != movie_id
                and m.get("Name", "").strip().lower() == next_name.lower()
                and int(m.get("Year", 0)) == int(next_year)
                for m in store.movies
            )
            if dup:
                raise HTTPException(
                    status_code=400,
                    detail="Another movie with this title and release year already exists.",
                )
            if body.name and body.name.strip():
                movie["Name"] = body.name.strip()
                for r in store.reviews:
                    if r["Movie_ID"] == movie_id:
                        r["MovieName"] = movie["Name"]
            if body.genre and body.genre.strip():
                movie["Genre"] = body.genre.strip()
            if body.language and body.language.strip():
                movie["Language"] = body.language.strip()
            if body.year is not None:
                movie["Year"] = body.year
            if body.director is not None:
                movie["Director"] = body.director.strip() or "Unknown"
            if body.cast is not None:
                movie["Cast"] = body.cast.strip() or "Ensemble Cast"
            if body.keywords is not None:
                movie["Keywords"] = body.keywords.strip()
            if body.description is not None:
                movie["Description"] = body.description.strip()
            if body.durationMinutes is not None:
                movie["DurationMinutes"] = body.durationMinutes
            if body.accentColor and body.accentColor.strip():
                movie["AccentColor"] = body.accentColor.strip()
            if body.posterUrl is not None:
                movie["PosterURL"] = body.posterUrl.strip()
            if not movie.get("PosterURL"):
                movie["PosterURL"] = ensure_poster_file(movie, store.posters_dir)
            if body.rating is not None and 1.0 <= body.rating <= 5.0:
                movie["BaseRating"] = round(float(body.rating), 1)
            store.recalculate_movie_rating(movie_id)
            store.save_d2()
            store.save_d3()
        rec_engine.rebuild_index()
        return movie

    @app.delete("/api/admin/movies/{movie_id}")
    def admin_delete_movie(movie_id: str, admin: Dict[str, Any] = Depends(require_admin)):
        with store.lock:
            movie = store.find_movie(movie_id)
            if not movie:
                raise HTTPException(status_code=404, detail="Movie not found.")
            store.movies.remove(movie)
            store.reviews = [r for r in store.reviews if r["Movie_ID"] != movie_id]
            store.behavior["Watchlist"] = [w for w in store.behavior["Watchlist"] if w["Movie_ID"] != movie_id]
            store.behavior["ViewingHistory"] = [h for h in store.behavior["ViewingHistory"] if h["Movie_ID"] != movie_id]
            store.behavior["Likes"] = [l for l in store.behavior["Likes"] if l["Movie_ID"] != movie_id]
            store.rec_store["Notifications"] = [n for n in store.rec_store["Notifications"] if n.get("Movie_ID") != movie_id]
            store.save_all()
        rec_engine.rebuild_index()
        return {"message": "Movie and associated records deleted."}

    @app.get("/api/admin/users")
    def admin_get_users(admin: Dict[str, Any] = Depends(require_admin)):
        with store.lock:
            rows = []
            for u in store.users:
                uid = u["User_ID"]
                rows.append(
                    {
                        "user": to_public_user(u),
                        "watchCount": sum(1 for h in store.behavior["ViewingHistory"] if h["User_ID"] == uid),
                        "reviewCount": sum(1 for r in store.reviews if r["User_ID"] == uid),
                        "watchlistCount": sum(1 for w in store.behavior["Watchlist"] if w["User_ID"] == uid),
                    }
                )
            return rows

    @app.put("/api/admin/users/{target_id}")
    def admin_update_user(
        target_id: str, body: AdminUserUpdateRequest, admin: Dict[str, Any] = Depends(require_admin)
    ):
        with store.lock:
            target = store.find_user_by_id(target_id)
            if not target:
                raise HTTPException(status_code=404, detail="User not found.")
            if body.active is not None:
                if target_id == admin["User_ID"] and not body.active:
                    raise HTTPException(status_code=400, detail="You cannot suspend your own administrator account.")
                target["Active"] = bool(body.active)
                if not target["Active"]:
                    auth.invalidate_user_sessions(target_id)
            if body.role in ("User", "Admin"):
                if target_id == admin["User_ID"] and body.role != "Admin":
                    raise HTTPException(status_code=400, detail="You cannot demote your own administrator account.")
                target["Role"] = body.role
            store.save_d1()
            return to_public_user(target)

    @app.delete("/api/admin/users/{target_id}")
    def admin_delete_user(target_id: str, admin: Dict[str, Any] = Depends(require_admin)):
        if target_id == admin["User_ID"]:
            raise HTTPException(status_code=400, detail="Cannot delete currently logged-in administrator.")
        with store.lock:
            target = store.find_user_by_id(target_id)
            if not target:
                raise HTTPException(status_code=404, detail="User not found.")
            auth.invalidate_user_sessions(target_id)
            store.users.remove(target)
            affected = {r["Movie_ID"] for r in store.reviews if r["User_ID"] == target_id}
            store.reviews = [r for r in store.reviews if r["User_ID"] != target_id]
            store.behavior["Watchlist"] = [w for w in store.behavior["Watchlist"] if w["User_ID"] != target_id]
            store.behavior["ViewingHistory"] = [h for h in store.behavior["ViewingHistory"] if h["User_ID"] != target_id]
            store.behavior["SearchHistory"] = [s for s in store.behavior["SearchHistory"] if s["User_ID"] != target_id]
            store.behavior["Likes"] = [l for l in store.behavior["Likes"] if l["User_ID"] != target_id]
            store.rec_store["Recommendations"] = [r for r in store.rec_store["Recommendations"] if r["User_ID"] != target_id]
            store.rec_store["Notifications"] = [n for n in store.rec_store["Notifications"] if n["User_ID"] != target_id]
            for mid in affected:
                store.recalculate_movie_rating(mid)
            store.save_all()
        return {"message": "User account deleted."}

    @app.get("/api/admin/reviews")
    def admin_get_reviews(reported: Optional[str] = Query(default=None), admin: Dict[str, Any] = Depends(require_admin)):
        rep_only = str(reported).lower() == "true"
        with store.lock:
            items = [r for r in store.reviews if (not rep_only or r.get("Reported", False))]
            items.sort(key=lambda r: (bool(r.get("Reported", False)), r.get("UpdatedAt", "")), reverse=True)
            return items

    @app.delete("/api/admin/reviews/{review_id}")
    def admin_delete_review(review_id: str, admin: Dict[str, Any] = Depends(require_admin)):
        with store.lock:
            target = next((r for r in store.reviews if r["Review_ID"] == review_id), None)
            if not target:
                raise HTTPException(status_code=404, detail="Review not found.")
            mid = target["Movie_ID"]
            store.reviews.remove(target)
            store.recalculate_movie_rating(mid)
            store.save_d2()
            store.save_d3()
        return {"message": "Review removed by administrator."}

    @app.post("/api/admin/reviews/{review_id}/dismiss")
    def admin_dismiss_review(review_id: str, admin: Dict[str, Any] = Depends(require_admin)):
        with store.lock:
            target = next((r for r in store.reviews if r["Review_ID"] == review_id), None)
            if not target:
                raise HTTPException(status_code=404, detail="Review not found.")
            target["Reported"] = False
            target["ReportReason"] = ""
            store.save_d3()
        return {"message": "Review report dismissed."}

    @app.get("/api/admin/reports")
    def admin_reports(admin: Dict[str, Any] = Depends(require_admin)):
        with store.lock:
            most_watched = sorted(store.movies, key=lambda m: int(m.get("WatchCount", 0)), reverse=True)[:8]
            highest_rated = sorted(
                store.movies,
                key=lambda m: (float(m.get("Rating", 0)), int(m.get("RatingCount", 0))),
                reverse=True,
            )[:8]

            genre_movies: Dict[str, int] = {}
            genre_watches: Dict[str, int] = {}
            genre_prefs: Dict[str, int] = {}
            for m in store.movies:
                g = m.get("Genre", "Other")
                genre_movies[g] = genre_movies.get(g, 0) + 1
                genre_watches[g] = genre_watches.get(g, 0) + int(m.get("WatchCount", 0))
            for u in store.users:
                for g in u.get("PreferredGenres", []):
                    genre_prefs[g] = genre_prefs.get(g, 0) + 1

            popular_genres = []
            for g, mc in genre_movies.items():
                wc = genre_watches.get(g, 0)
                pc = genre_prefs.get(g, 0)
                popular_genres.append(
                    {
                        "genre": g,
                        "movieCount": mc,
                        "totalWatches": wc,
                        "userPreferenceCount": pc,
                        "popularityScore": wc + pc * 10,
                    }
                )
            popular_genres.sort(key=lambda x: x["popularityScore"], reverse=True)

            total_users = len(store.users)
            active_users = sum(1 for u in store.users if u.get("Active", True))
            admins = sum(1 for u in store.users if u.get("Role") == "Admin")

            return {
                "generatedAt": now_iso(),
                "totalMovies": len(store.movies),
                "mostWatchedMovies": most_watched,
                "highestRatedMovies": highest_rated,
                "popularGenres": popular_genres,
                "userSummary": {
                    "totalRegistered": total_users,
                    "activeUsers": active_users,
                    "suspendedUsers": total_users - active_users,
                    "administrators": admins,
                    "standardUsers": total_users - admins,
                },
                "userActivity": {
                    "totalWatches": len(store.behavior["ViewingHistory"]),
                    "totalReviews": len(store.reviews),
                    "totalWatchlistItems": len(store.behavior["Watchlist"]),
                    "totalSearches": len(store.behavior["SearchHistory"]),
                    "totalLikesDislikes": len(store.behavior["Likes"]),
                    "reportedReviews": sum(1 for r in store.reviews if r.get("Reported", False)),
                    "totalNotifications": len(store.rec_store["Notifications"]),
                },
            }

    # ==================== STATIC FRONTEND ====================

    @app.get("/{full_path:path}", include_in_schema=False)
    def serve_static(full_path: str):
        rel = full_path.strip("/") or "index.html"
        full_public = os.path.abspath(public_dir)
        target = os.path.abspath(os.path.join(full_public, rel))
        if not target.startswith(full_public) or not os.path.isfile(target):
            target = os.path.join(full_public, "index.html")
        return FileResponse(target, headers={"Cache-Control": "no-store"})

    return app


app = create_app()
