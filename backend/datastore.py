import json
import os
import re
import uuid
from datetime import datetime, timezone
from threading import RLock
from typing import Any, Dict, List, Optional

import pandas as pd

from backend.auth import generate_salt, hash_password
from backend.posters import ensure_poster_file


def now_iso() -> str:
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def to_public_user(user: Dict[str, Any]) -> Dict[str, Any]:
    return {
        "User_ID": user["User_ID"],
        "Name": user["Name"],
        "Email": user["Email"],
        "DateOfBirth": user.get("DateOfBirth", ""),
        "PreferredGenres": user.get("PreferredGenres", []),
        "PreferredLanguages": user.get("PreferredLanguages", []),
        "NotificationPrefs": user.get(
            "NotificationPrefs", {"NewMovieAlerts": True, "RecommendationAlerts": True}
        ),
        "Role": user.get("Role", "User"),
        "Active": user.get("Active", True),
        "CreatedAt": user.get("CreatedAt", ""),
    }


class DataStore:
    def __init__(self, data_dir: str, dataset_path: str, posters_dir: Optional[str] = None) -> None:
        self.data_dir = data_dir
        self.dataset_path = dataset_path
        base_dir = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
        self.posters_dir = posters_dir or os.path.join(base_dir, "public", "posters")
        self.lock = RLock()
        os.makedirs(self.data_dir, exist_ok=True)

        self.users: List[Dict[str, Any]] = []
        self.movies: List[Dict[str, Any]] = []
        self.reviews: List[Dict[str, Any]] = []
        self.behavior: Dict[str, List[Dict[str, Any]]] = {
            "Watchlist": [],
            "ViewingHistory": [],
            "SearchHistory": [],
            "Likes": [],
        }
        self.rec_store: Dict[str, List[Dict[str, Any]]] = {
            "Recommendations": [],
            "Notifications": [],
        }
        self._load_or_seed()

    def next_id(self, prefix: str) -> str:
        return f"{prefix}-{uuid.uuid4().hex[:8].upper()}"

    def _path(self, name: str) -> str:
        return os.path.join(self.data_dir, name)

    def _load_json(self, name: str, fallback: Any) -> Any:
        p = self._path(name)
        if not os.path.exists(p):
            return fallback
        try:
            with open(p, "r", encoding="utf-8-sig") as f:
                return json.load(f)
        except Exception:
            return fallback

    def _save_json(self, name: str, data: Any) -> None:
        p = self._path(name)
        tmp = p + ".tmp"
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump(data, f, ensure_ascii=False, indent=2)
        os.replace(tmp, p)

    def save_d1(self) -> None:
        with self.lock:
            self._save_json("D1_UserDatabase.json", self.users)

    def save_d2(self) -> None:
        with self.lock:
            self._save_json("D2_MovieDatabase.json", self.movies)

    def save_d3(self) -> None:
        with self.lock:
            self._save_json("D3_RatingReviewDatabase.json", self.reviews)

    def save_d4(self) -> None:
        with self.lock:
            self._save_json("D4_WatchlistHistoryDatabase.json", self.behavior)

    def save_d5(self) -> None:
        with self.lock:
            self._save_json("D5_RecommendationDatabase.json", self.rec_store)

    def save_all(self) -> None:
        with self.lock:
            self.save_d1()
            self.save_d2()
            self.save_d3()
            self.save_d4()
            self.save_d5()

    @staticmethod
    def _normalize_genre(raw_genre: str) -> str:
        tokens = [t.strip().lower() for t in (raw_genre or "").split(",") if t.strip()]
        mapping = {
            "sci-fi": "Sci-Fi",
            "science fiction": "Sci-Fi",
            "action": "Action",
            "adventure": "Action",
            "comedy": "Comedy",
            "horror": "Horror",
            "romance": "Romance",
            "thriller": "Thriller",
            "mystery": "Thriller",
            "crime": "Thriller",
            "drama": "Drama",
            "biography": "Drama",
            "animation": "Drama",
        }
        for t in tokens:
            if t in mapping:
                return mapping[t]
        return raw_genre.split(",")[0].strip() if raw_genre else "Drama"

    @staticmethod
    def _normalize_poster(url: str) -> str:
        u = (url or "").strip()
        if "m.media-amazon.com" in u and "._V1_" in u:
            u = re.sub(r"\._V1_.*\.jpg$", "._V1_FMjpg_UX500_.jpg", u)
        return u

    def load_movies_from_dataset(
        self, merge_existing: bool = True, csv_path: Optional[str] = None, limit: int = 0
    ) -> int:
        target_csv = csv_path or self.dataset_path
        if not os.path.exists(target_csv):
            return 0
        df = pd.read_csv(target_csv).fillna("")
        if limit > 0:
            df = df.head(limit)
        added = 0
        existing_by_id = {m["Movie_ID"]: m for m in self.movies}
        existing_by_name = {m["Name"].strip().lower(): m for m in self.movies}

        for _, row in df.iterrows():
            name = str(row.get("Name") or row.get("Series_Title") or row.get("title") or "").strip()
            if not name:
                continue
            mid = str(row.get("Movie_ID") or row.get("id") or "").strip() or self.next_id("MOV")
            keywords = str(row.get("Keywords") or row.get("keywords") or row.get("Genre") or "").strip()

            # Support Kaggle Poster_Link (IMDB Top 1000) and poster_path (TMDB 5000)
            poster_url = self._normalize_poster(str(row.get("PosterURL") or row.get("Poster_Link") or ""))
            if not poster_url and row.get("poster_path"):
                pp = str(row.get("poster_path")).strip()
                if pp.startswith("/"):
                    poster_url = "https://image.tmdb.org/t/p/w500" + pp
                elif pp.startswith("http"):
                    poster_url = pp

            if (mid in existing_by_id or name.lower() in existing_by_name) and merge_existing:
                target = existing_by_id.get(mid) or existing_by_name.get(name.lower())
                if target:
                    if keywords and not target.get("Keywords"):
                        target["Keywords"] = keywords
                    # Upgrade local fallback SVG to real http poster URL when dataset provides one
                    if poster_url.startswith("http") and not str(target.get("PosterURL", "")).startswith("http"):
                        target["PosterURL"] = poster_url
                    elif poster_url and not target.get("PosterURL"):
                        target["PosterURL"] = poster_url
                    if not target.get("PosterURL"):
                        target["PosterURL"] = ensure_poster_file(target, self.posters_dir)
                continue

            raw_rating = row.get("BaseRating") or row.get("IMDB_Rating") or row.get("vote_average") or 4.0
            try:
                base_rating = float(raw_rating)
                if base_rating > 5.0:
                    base_rating = base_rating / 2.0
            except Exception:
                base_rating = 4.0

            raw_year = str(row.get("Year") or row.get("Released_Year") or "2024").strip()
            year = int(raw_year[:4]) if raw_year[:4].isdigit() else 2024

            raw_genre = self._normalize_genre(str(row.get("Genre") or "Drama"))
            raw_cast = str(row.get("Cast") or "").strip()
            if not raw_cast:
                stars = [str(row.get(k, "")).strip() for k in ("Star1", "Star2", "Star3", "Star4") if row.get(k)]
                raw_cast = ", ".join(stars) if stars else "Ensemble Cast"

            raw_dur = str(row.get("DurationMinutes") or row.get("Runtime") or "120").strip()
            dur_digits = re.findall(r"\d+", raw_dur)
            duration = int(dur_digits[0]) if dur_digits else 120

            watch_count = int(float(row.get("WatchCount") or 0))
            if watch_count == 0 and row.get("No_of_Votes"):
                try:
                    watch_count = max(10, min(65, int(int(float(row["No_of_Votes"])) / 35000)))
                except Exception:
                    watch_count = 15

            movie = {
                "Movie_ID": mid,
                "Name": name,
                "Genre": raw_genre,
                "Language": str(row.get("Language") or row.get("original_language") or "English").strip(),
                "Year": year,
                "Director": str(row.get("Director") or "Unknown").strip(),
                "Cast": raw_cast,
                "Keywords": keywords,
                "Description": str(row.get("Description") or row.get("Overview") or row.get("overview") or "").strip(),
                "BaseRating": round(max(1.0, min(5.0, base_rating)), 1),
                "Rating": round(max(1.0, min(5.0, base_rating)), 1),
                "RatingCount": 0,
                "WatchCount": watch_count,
                "DurationMinutes": duration,
                "AccentColor": str(row.get("AccentColor") or "#38bdf8").strip() or "#38bdf8",
                "PosterURL": poster_url,
                "CreatedAt": now_iso(),
            }
            if not movie["PosterURL"]:
                movie["PosterURL"] = ensure_poster_file(movie, self.posters_dir)

            self.movies.append(movie)
            existing_by_id[mid] = movie
            existing_by_name[name.lower()] = movie
            added += 1

        for m in self.movies:
            if not m.get("PosterURL"):
                m["PosterURL"] = ensure_poster_file(m, self.posters_dir)
            self.recalculate_movie_rating(m["Movie_ID"])
        self.save_d2()
        return added

    def recalculate_movie_rating(self, movie_id: str) -> None:
        movie = self.find_movie(movie_id)
        if not movie:
            return
        revs = [r for r in self.reviews if r["Movie_ID"] == movie_id]
        base = float(movie.get("BaseRating", movie.get("Rating", 4.0)))
        if not revs:
            movie["Rating"] = round(base, 1)
            movie["RatingCount"] = 0
            return
        total = sum(int(r["Rating"]) for r in revs)
        weighted = (base + total) / (1.0 + len(revs))
        movie["Rating"] = round(weighted, 1)
        movie["RatingCount"] = len(revs)

    def find_movie(self, movie_id: str) -> Optional[Dict[str, Any]]:
        for m in self.movies:
            if m["Movie_ID"] == movie_id:
                return m
        return None

    def find_user_by_id(self, user_id: str) -> Optional[Dict[str, Any]]:
        for u in self.users:
            if u["User_ID"] == user_id:
                return u
        return None

    def find_user_by_email(self, email: str) -> Optional[Dict[str, Any]]:
        low = email.strip().lower()
        for u in self.users:
            if u["Email"].lower() == low:
                return u
        return None

    def _make_user(
        self,
        uid: str,
        name: str,
        email: str,
        password: str,
        dob: str,
        role: str,
        genres: List[str],
        langs: List[str],
    ) -> Dict[str, Any]:
        salt = generate_salt()
        return {
            "User_ID": uid,
            "Name": name,
            "Email": email.lower(),
            "Salt": salt,
            "PasswordHash": hash_password(password, salt),
            "DateOfBirth": dob,
            "PreferredGenres": genres,
            "PreferredLanguages": langs,
            "NotificationPrefs": {"NewMovieAlerts": True, "RecommendationAlerts": True},
            "Role": role,
            "Active": True,
            "CreatedAt": now_iso(),
        }

    def _load_or_seed(self) -> None:
        with self.lock:
            d1_exists = os.path.exists(self._path("D1_UserDatabase.json"))
            d2_exists = os.path.exists(self._path("D2_MovieDatabase.json"))

            if not d1_exists or not d2_exists:
                self._seed_initial()
                self.save_all()
                return

            self.users = self._load_json("D1_UserDatabase.json", [])
            self.movies = self._load_json("D2_MovieDatabase.json", [])
            self.reviews = self._load_json("D3_RatingReviewDatabase.json", [])
            self.behavior = self._load_json(
                "D4_WatchlistHistoryDatabase.json",
                {"Watchlist": [], "ViewingHistory": [], "SearchHistory": [], "Likes": []},
            )
            self.rec_store = self._load_json(
                "D5_RecommendationDatabase.json",
                {"Recommendations": [], "Notifications": []},
            )

            # Merge movies from datasets/movies_dataset.csv and Kaggle datasets/imdb_top_1000.csv into D2
            self.load_movies_from_dataset(merge_existing=True)
            kaggle_csv = os.path.join(os.path.dirname(self.dataset_path), "imdb_top_1000.csv")
            if os.path.exists(kaggle_csv):
                self.load_movies_from_dataset(merge_existing=True, csv_path=kaggle_csv, limit=80)

    def _seed_initial(self) -> None:
        self.users = [
            self._make_user(
                "USR-ADMIN1",
                "System Administrator",
                "admin@cinerec.local",
                "Admin@123",
                "1990-01-15",
                "Admin",
                ["Sci-Fi", "Thriller"],
                ["English", "Hindi"],
            ),
            self._make_user(
                "USR-DEMO01",
                "Swarnava Dutta",
                "swarnava@cinerec.local",
                "User@123",
                "2004-06-12",
                "User",
                ["Sci-Fi", "Thriller", "Action"],
                ["English", "Hindi"],
            ),
            self._make_user(
                "USR-DEMO02",
                "Ananya Sen",
                "ananya@cinerec.local",
                "User@123",
                "2003-09-24",
                "User",
                ["Drama", "Romance", "Comedy"],
                ["Hindi", "English"],
            ),
        ]

        self.movies = []
        self.load_movies_from_dataset(merge_existing=False)
        kaggle_csv = os.path.join(os.path.dirname(self.dataset_path), "imdb_top_1000.csv")
        if os.path.exists(kaggle_csv):
            self.load_movies_from_dataset(merge_existing=True, csv_path=kaggle_csv, limit=80)

        self.behavior = {
            "ViewingHistory": [
                {"History_ID": "HIS-1001", "User_ID": "USR-DEMO01", "Movie_ID": "MOV-1001", "Date": "2026-11-20T18:30:00Z"},
                {"History_ID": "HIS-1002", "User_ID": "USR-DEMO01", "Movie_ID": "MOV-1003", "Date": "2026-11-22T20:15:00Z"},
                {"History_ID": "HIS-1003", "User_ID": "USR-DEMO02", "Movie_ID": "MOV-1004", "Date": "2026-11-21T19:00:00Z"},
                {"History_ID": "HIS-1004", "User_ID": "USR-DEMO02", "Movie_ID": "MOV-1010", "Date": "2026-11-25T21:00:00Z"},
            ],
            "Watchlist": [
                {"User_ID": "USR-DEMO01", "Movie_ID": "MOV-1015", "Status": "Plan to Watch", "AddedAt": "2026-11-24T12:00:00Z"},
                {"User_ID": "USR-DEMO01", "Movie_ID": "MOV-1022", "Status": "Plan to Watch", "AddedAt": "2026-11-24T12:05:00Z"},
                {"User_ID": "USR-DEMO02", "Movie_ID": "MOV-1011", "Status": "Plan to Watch", "AddedAt": "2026-11-25T15:00:00Z"},
            ],
            "SearchHistory": [],
            "Likes": [],
        }

        self.reviews = [
            {
                "Review_ID": "REV-1001",
                "User_ID": "USR-DEMO01",
                "UserName": "Swarnava Dutta",
                "Movie_ID": "MOV-1001",
                "MovieName": "Inception",
                "Rating": 5,
                "Review": "Mind-bending layered storytelling with an unforgettable score by Hans Zimmer.",
                "Reported": False,
                "ReportReason": "",
                "CreatedAt": "2026-11-20T21:00:00Z",
                "UpdatedAt": "2026-11-20T21:00:00Z",
            },
            {
                "Review_ID": "REV-1002",
                "User_ID": "USR-DEMO01",
                "UserName": "Swarnava Dutta",
                "Movie_ID": "MOV-1003",
                "MovieName": "The Dark Knight",
                "Rating": 5,
                "Review": "Peak superhero crime thriller. Heath Ledger's performance remains iconic.",
                "Reported": False,
                "ReportReason": "",
                "CreatedAt": "2026-11-22T23:00:00Z",
                "UpdatedAt": "2026-11-22T23:00:00Z",
            },
            {
                "Review_ID": "REV-1003",
                "User_ID": "USR-DEMO02",
                "UserName": "Ananya Sen",
                "Movie_ID": "MOV-1004",
                "MovieName": "3 Idiots",
                "Rating": 5,
                "Review": "Warm, hilarious, and deeply inspiring. A timeless classic.",
                "Reported": False,
                "ReportReason": "",
                "CreatedAt": "2026-11-21T22:00:00Z",
                "UpdatedAt": "2026-11-21T22:00:00Z",
            },
            {
                "Review_ID": "REV-1004",
                "User_ID": "USR-DEMO02",
                "UserName": "Ananya Sen",
                "Movie_ID": "MOV-1010",
                "MovieName": "La La Land",
                "Rating": 4,
                "Review": "Gorgeous cinematography, bittersweet ending, and mesmerizing music.",
                "Reported": False,
                "ReportReason": "",
                "CreatedAt": "2026-11-25T23:15:00Z",
                "UpdatedAt": "2026-11-25T23:15:00Z",
            },
        ]

        for m in self.movies:
            self.recalculate_movie_rating(m["Movie_ID"])

        self.rec_store = {
            "Recommendations": [],
            "Notifications": [
                {
                    "Notif_ID": "NTF-1001",
                    "User_ID": "USR-DEMO01",
                    "Type": "Recommendation",
                    "Title": "Fresh Sci-Fi & Thriller Picks Ready",
                    "Message": "Because you watched Inception and The Dark Knight, Interstellar and The Prestige are top matches for you.",
                    "Movie_ID": "MOV-1002",
                    "Read": False,
                    "CreatedAt": now_iso(),
                }
            ],
        }
