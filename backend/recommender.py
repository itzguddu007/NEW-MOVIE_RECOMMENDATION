import re
from typing import Any, Dict, List, Optional, Set, Tuple

import numpy as np
from nltk.stem import SnowballStemmer
from sklearn.feature_extraction.text import ENGLISH_STOP_WORDS, TfidfVectorizer
from sklearn.metrics.pairwise import cosine_similarity

from backend.datastore import DataStore, now_iso


_STEMMER = SnowballStemmer("english")
_TOKEN_RE = re.compile(r"[a-z0-9]+")
TEXT_SIMILARITY_NOTE = (
    "Score reflects plot & metadata text similarity (TF-IDF cosine), not predicted personal enjoyment."
)


def nlp_clean_and_stem(text: str) -> str:
    if not text:
        return ""
    tokens = _TOKEN_RE.findall(text.lower())
    stemmed = [
        _STEMMER.stem(tok)
        for tok in tokens
        if tok not in ENGLISH_STOP_WORDS and len(tok) > 1
    ]
    return " ".join(stemmed)


def _readable_tokens(text: str) -> List[str]:
    if not text:
        return []
    return [
        tok
        for tok in _TOKEN_RE.findall(text.lower())
        if tok not in ENGLISH_STOP_WORDS and len(tok) > 2
    ]


def _movie_has_sparse_text(movie: Dict[str, Any]) -> bool:
    """Return True when a movie lacks enough descriptive plot/keyword/cast metadata for strong NLP matching."""
    desc_tokens = _readable_tokens(str(movie.get("Description", "")))
    kw_tokens = _readable_tokens(str(movie.get("Keywords", "")))
    director = str(movie.get("Director", "")).strip().lower()
    cast = str(movie.get("Cast", "")).strip().lower()
    has_people = (director and director != "unknown") or (cast and cast != "ensemble cast")
    return (len(desc_tokens) + len(kw_tokens)) < 3 and not has_people


def _shared_readable_terms(target: Dict[str, Any], candidate: Dict[str, Any], limit: int = 3) -> List[str]:
    """Find readable shared theme/keyword terms between two movies based on stemmed overlap."""
    def _stem_map(m: Dict[str, Any]) -> Dict[str, str]:
        raw = f"{m.get('Keywords', '')} {m.get('Description', '')} {m.get('Name', '')}"
        mapping: Dict[str, str] = {}
        for tok in _readable_tokens(raw):
            st = _STEMMER.stem(tok)
            if st not in mapping:
                mapping[st] = tok
        return mapping

    t_map = _stem_map(target)
    c_map = _stem_map(candidate)
    shared = [t_map[st] for st in t_map if st in c_map]
    return shared[:limit]


def _norm_entity(prefix: str, value: str) -> str:
    cleaned = re.sub(r"[^a-z0-9]+", "", (value or "").lower())
    return f"{prefix}_{cleaned}" if cleaned else ""


def build_movie_nlp_soup(movie: Dict[str, Any]) -> str:
    genre_tok = _norm_entity("genre", movie.get("Genre", ""))
    lang_tok = _norm_entity("lang", movie.get("Language", ""))
    dir_tok = _norm_entity("dir", movie.get("Director", ""))

    cast_parts = [c.strip() for c in str(movie.get("Cast", "")).split(",") if c.strip()]
    cast_toks = [_norm_entity("cast", c) for c in cast_parts]

    kw_clean = nlp_clean_and_stem(str(movie.get("Keywords", "")))
    desc_clean = nlp_clean_and_stem(str(movie.get("Description", "")))
    title_clean = nlp_clean_and_stem(str(movie.get("Name", "")))

    parts = []
    if genre_tok:
        parts.extend([genre_tok] * 3)
    if lang_tok:
        parts.append(lang_tok)
    if dir_tok:
        parts.extend([dir_tok] * 2)
    parts.extend([t for t in cast_toks if t])
    if kw_clean:
        parts.extend([kw_clean] * 2)
    if title_clean:
        parts.append(title_clean)
    if desc_clean:
        parts.append(desc_clean)

    return " ".join(parts)


class RecommendationEngine:
    def __init__(self, store: DataStore) -> None:
        self.store = store
        self._vectorizer: Optional[TfidfVectorizer] = None
        self._tfidf_matrix = None
        self._movie_ids: List[str] = []
        self._id_to_idx: Dict[str, int] = {}
        self._signature: Optional[Tuple[int, str]] = None
        self.rebuild_index()

    def _compute_signature(self) -> Tuple[int, str]:
        movies = self.store.movies
        sig_str = "|".join(
            f"{m['Movie_ID']}:{m.get('Name','')}:{m.get('Genre','')}:{m.get('Language','')}:{m.get('Keywords','')}:{m.get('Director','')}:{m.get('Cast','')}:{m.get('Description','')}"
            for m in movies
        )
        return (len(movies), sig_str)

    def _ensure_index(self) -> None:
        with self.store.lock:
            sig = self._compute_signature()
            if self._tfidf_matrix is None or sig != self._signature:
                self.rebuild_index()

    def rebuild_index(self) -> None:
        with self.store.lock:
            movies = self.store.movies
            self._movie_ids = [m["Movie_ID"] for m in movies]
            self._id_to_idx = {mid: i for i, mid in enumerate(self._movie_ids)}
            corpus = [build_movie_nlp_soup(m) for m in movies]

            if not corpus:
                self._vectorizer = None
                self._tfidf_matrix = None
                self._signature = self._compute_signature()
                return

            self._vectorizer = TfidfVectorizer(
                ngram_range=(1, 2),
                sublinear_tf=True,
                min_df=1,
            )
            self._tfidf_matrix = self._vectorizer.fit_transform(corpus)
            self._signature = self._compute_signature()

    def search_nlp_scores(self, query: str) -> Dict[str, float]:
        """Compute TF-IDF cosine similarity between a natural language query and every movie."""
        self._ensure_index()
        if not query or self._vectorizer is None or self._tfidf_matrix is None:
            return {}
        stemmed_q = nlp_clean_and_stem(query)
        raw_q = query.strip().lower()
        combined_q = f"{stemmed_q} {raw_q}".strip()
        if not combined_q:
            return {}
        q_vec = self._vectorizer.transform([combined_q])
        sims = cosine_similarity(q_vec, self._tfidf_matrix).ravel()
        return {
            self._movie_ids[i]: float(sims[i])
            for i in range(len(self._movie_ids))
            if sims[i] > 0.01
        }

    def get_similar_movies(
        self, movie_id: str, limit: int = 6, user_id: Optional[str] = None
    ) -> List[Dict[str, Any]]:
        self._ensure_index()
        with self.store.lock:
            target = self.store.find_movie(movie_id)
            if not target or movie_id not in self._id_to_idx:
                return []

            idx = self._id_to_idx[movie_id]
            target_vec = self._tfidf_matrix[idx]
            sims = cosine_similarity(target_vec, self._tfidf_matrix).ravel()
            target_sparse = _movie_has_sparse_text(target)

            like_map: Dict[str, int] = {}
            watchlist_ids: Set[str] = set()
            watched_ids: Set[str] = set()
            if user_id:
                like_map = {
                    l["Movie_ID"]: int(l["Value"])
                    for l in self.store.behavior["Likes"]
                    if l["User_ID"] == user_id
                }
                watchlist_ids = {
                    w["Movie_ID"]
                    for w in self.store.behavior["Watchlist"]
                    if w["User_ID"] == user_id
                }
                watched_ids = {
                    h["Movie_ID"]
                    for h in self.store.behavior["ViewingHistory"]
                    if h["User_ID"] == user_id
                }

            target_cast = {c.strip().lower() for c in str(target.get("Cast", "")).split(",") if c.strip()}
            results: List[Dict[str, Any]] = []

            for i, mid in enumerate(self._movie_ids):
                if mid == movie_id:
                    continue
                if like_map.get(mid, 0) < 0:
                    continue
                m = self.store.movies[i]
                cos = max(0.0, float(sims[i]))
                sim_pct = int(round(cos * 100))
                cand_sparse = _movie_has_sparse_text(m)
                sparse_text = target_sparse or cand_sparse
                shared_terms = _shared_readable_terms(target, m, limit=3)
                reasons: List[str] = []

                if m.get("Genre", "").lower() == target.get("Genre", "").lower():
                    reasons.append(f"Same genre ({m['Genre']})")
                target_dir = str(target.get("Director", "")).strip()
                cand_dir = str(m.get("Director", "")).strip()
                if cand_dir and cand_dir.lower() != "unknown" and cand_dir.lower() == target_dir.lower():
                    reasons.append(f"Same director ({cand_dir})")

                m_cast = {
                    c.strip().lower()
                    for c in str(m.get("Cast", "")).split(",")
                    if c.strip() and c.strip().lower() != "ensemble cast"
                }
                if target_cast & m_cast:
                    reasons.append("Shared cast")

                if shared_terms:
                    reasons.append("Shared themes: " + ", ".join(shared_terms))
                elif cos > 0.05:
                    reasons.append(f"Match ({sim_pct}%)")

                if sparse_text:
                    reasons.append("Limited plot/keyword text — matched using available metadata")
                elif not reasons:
                    reasons.append(f"Highly rated ({m['Rating']}/5)")

                if mid in watchlist_ids:
                    reasons.append("In your watchlist")
                elif like_map.get(mid, 0) > 0:
                    reasons.append("You liked this")

                score = round(cos * 100.0 + float(m.get("Rating", 0)) * 2.5, 2)
                results.append(
                    {
                        "User_ID": user_id or "",
                        "Movie_ID": mid,
                        "Name": m["Name"],
                        "Score": score,
                        "CosineSimilarity": round(cos, 4),
                        "SimilarityPercent": sim_pct,
                        "ScoreNote": TEXT_SIMILARITY_NOTE,
                        "SharedTerms": shared_terms,
                        "SparseText": sparse_text,
                        "InWatchlist": mid in watchlist_ids,
                        "Watched": mid in watched_ids,
                        "Liked": like_map.get(mid, 0),
                        "Reasons": reasons,
                        "Movie": m,
                    }
                )

            results.sort(key=lambda x: x["Score"], reverse=True)
            return results[:limit]

    def get_popular_movies(self, limit: int = 12) -> List[Dict[str, Any]]:
        with self.store.lock:
            ordered = sorted(
                self.store.movies,
                key=lambda m: float(m.get("Rating", 0)) * 15.0 + int(m.get("WatchCount", 0)),
                reverse=True,
            )
            return ordered[:limit]

    def get_genre_based(self, user_id: str, explicit_genre: Optional[str] = None) -> List[Dict[str, Any]]:
        with self.store.lock:
            user = self.store.find_user_by_id(user_id)
            genres: List[str] = []
            if explicit_genre and explicit_genre.strip():
                genres = [explicit_genre.strip().lower()]
            elif user and user.get("PreferredGenres"):
                genres = [g.lower() for g in user["PreferredGenres"]]

            items: List[Dict[str, Any]] = []
            for m in self.store.movies:
                if not genres or m.get("Genre", "").lower() in genres:
                    score = round(float(m.get("Rating", 0)) * 10.0 + int(m.get("WatchCount", 0)) * 0.2, 2)
                    items.append(
                        {
                            "User_ID": user_id,
                            "Movie_ID": m["Movie_ID"],
                            "Name": m["Name"],
                            "Score": score,
                            "Reasons": [f"Genre match: {m['Genre']}"],
                            "Movie": m,
                        }
                    )
            items.sort(key=lambda x: x["Score"], reverse=True)
            return items[:10]

    def get_seeded_recommendations(
        self, user_id: str, seed_ids: Set[str], source_label: str
    ) -> List[Dict[str, Any]]:
        if not seed_ids:
            return []
        self._ensure_index()
        with self.store.lock:
            if self._tfidf_matrix is None:
                return []
            indices = [self._id_to_idx[mid] for mid in seed_ids if mid in self._id_to_idx]
            if not indices:
                return []

            centroid = np.asarray(self._tfidf_matrix[indices].mean(axis=0))
            sims = cosine_similarity(centroid, self._tfidf_matrix).ravel()

            like_map = {
                l["Movie_ID"]: int(l["Value"])
                for l in self.store.behavior["Likes"]
                if l["User_ID"] == user_id
            }
            seed_names = {
                m.get("Genre", "").lower(): m["Name"]
                for m in self.store.movies
                if m["Movie_ID"] in seed_ids
            }

            items: List[Dict[str, Any]] = []
            for i, mid in enumerate(self._movie_ids):
                if mid in seed_ids or like_map.get(mid, 0) < 0:
                    continue
                m = self.store.movies[i]
                cos = float(sims[i])
                sim_pct = max(0, int(round(cos * 100)))
                sparse_text = _movie_has_sparse_text(m)
                score = round(cos * 80.0 + float(m.get("Rating", 0)) * 4.0, 2)
                g_low = m.get("Genre", "").lower()
                if g_low in seed_names:
                    reason = f"Based on {source_label} ({seed_names[g_low]})"
                elif sparse_text:
                    reason = f"Limited plot text — matched via {source_label} metadata"
                else:
                    reason = f"Matches themes in {source_label}"
                items.append(
                    {
                        "User_ID": user_id,
                        "Movie_ID": mid,
                        "Name": m["Name"],
                        "Score": score,
                        "CosineSimilarity": round(cos, 4),
                        "SimilarityPercent": sim_pct,
                        "ScoreNote": TEXT_SIMILARITY_NOTE,
                        "SparseText": sparse_text,
                        "Reasons": [reason],
                        "Movie": m,
                    }
                )
            items.sort(key=lambda x: x["Score"], reverse=True)
            return items[:8]

    def refresh_and_get_personalized(
        self, user_id: str, allow_notification: bool = False
    ) -> Tuple[List[Dict[str, Any]], Dict[str, Any]]:
        self._ensure_index()
        with self.store.lock:
            user = self.store.find_user_by_id(user_id)
            if not user or self._tfidf_matrix is None or self._vectorizer is None:
                return [], {}

            pref_genres = user.get("PreferredGenres", []) or []
            pref_langs = user.get("PreferredLanguages", []) or []
            pref_langs_low = {l.lower() for l in pref_langs}

            history = [h for h in self.store.behavior["ViewingHistory"] if h["User_ID"] == user_id]
            watchlist = [w for w in self.store.behavior["Watchlist"] if w["User_ID"] == user_id]
            searches = [s for s in self.store.behavior["SearchHistory"] if s["User_ID"] == user_id]
            likes = [l for l in self.store.behavior["Likes"] if l["User_ID"] == user_id]
            user_reviews = [r for r in self.store.reviews if r["User_ID"] == user_id]

            watched_ids = {h["Movie_ID"] for h in history}
            watchlist_ids = {w["Movie_ID"] for w in watchlist}
            like_map = {l["Movie_ID"]: int(l["Value"]) for l in likes}

            # Build User NLP TF-IDF Profile Vector
            n_features = self._tfidf_matrix.shape[1]
            user_vec = np.zeros((1, n_features), dtype=np.float64)

            # 1. Explicit profile genre/language tokens into TF-IDF space
            pref_tokens = []
            for g in pref_genres:
                tok = _norm_entity("genre", g)
                if tok:
                    pref_tokens.extend([tok] * 2)
            for lang in pref_langs:
                tok = _norm_entity("lang", lang)
                if tok:
                    pref_tokens.append(tok)
            if pref_tokens:
                user_vec += 1.6 * self._vectorizer.transform([" ".join(pref_tokens)]).toarray()

            # 2. Viewing history vectors
            for h in history:
                idx = self._id_to_idx.get(h["Movie_ID"])
                if idx is not None:
                    user_vec += 1.3 * self._tfidf_matrix[idx].toarray()

            # 3. Watchlist vectors
            for w in watchlist:
                idx = self._id_to_idx.get(w["Movie_ID"])
                if idx is not None:
                    user_vec += 1.1 * self._tfidf_matrix[idx].toarray()

            # 4. Ratings & Reviews
            pos_reviews = 0
            neg_reviews = 0
            top_rated_movie_by_genre: Dict[str, str] = {}
            for rev in user_reviews:
                idx = self._id_to_idx.get(rev["Movie_ID"])
                if idx is None:
                    continue
                rating = int(rev["Rating"])
                rm = self.store.movies[idx]
                if rating >= 4:
                    pos_reviews += 1
                    weight = 2.0 if rating == 5 else 1.4
                    user_vec += weight * self._tfidf_matrix[idx].toarray()
                    top_rated_movie_by_genre[rm.get("Genre", "").lower()] = f"your {rating}-star rating on {rm['Name']}"
                elif rating <= 2:
                    neg_reviews += 1
                    user_vec -= 1.0 * self._tfidf_matrix[idx].toarray()

            # 5. Likes & Dislikes
            liked_movie_by_genre: Dict[str, str] = {}
            liked_count = 0
            disliked_count = 0
            for mid, val in like_map.items():
                idx = self._id_to_idx.get(mid)
                if idx is None:
                    continue
                lm = self.store.movies[idx]
                if val > 0:
                    liked_count += 1
                    user_vec += 1.6 * self._tfidf_matrix[idx].toarray()
                    liked_movie_by_genre[lm.get("Genre", "").lower()] = lm["Name"]
                elif val < 0:
                    disliked_count += 1
                    user_vec -= 1.8 * self._tfidf_matrix[idx].toarray()

            # 6. Recent Search History (NLP stemmed into TF-IDF vector)
            recent_searches = searches[-10:]
            search_terms: List[str] = []
            for sh in recent_searches:
                if sh.get("Name"):
                    search_terms.append(nlp_clean_and_stem(sh["Name"]))
                if sh.get("Genre"):
                    search_terms.append(_norm_entity("genre", sh["Genre"]))
            if search_terms:
                user_vec += 0.9 * self._vectorizer.transform([" ".join(search_terms)]).toarray()

            # Compute cosine similarity across entire dataset
            if np.linalg.norm(user_vec) > 0:
                sims = cosine_similarity(user_vec, self._tfidf_matrix).ravel()
            else:
                sims = np.zeros(len(self._movie_ids), dtype=np.float64)

            ranked: List[Dict[str, Any]] = []
            pref_genres_low = {g.lower() for g in pref_genres}
            wl_movie_by_genre = {
                m.get("Genre", "").lower(): m["Name"]
                for m in self.store.movies
                if m["Movie_ID"] in watchlist_ids
            }
            hist_movie_by_genre = {
                m.get("Genre", "").lower(): m["Name"]
                for m in self.store.movies
                if m["Movie_ID"] in watched_ids
            }

            for i, mid in enumerate(self._movie_ids):
                if like_map.get(mid, 0) < 0:
                    continue
                m = self.store.movies[i]
                cos = float(sims[i])
                sim_pct = max(0, int(round(cos * 100)))
                sparse_text = _movie_has_sparse_text(m)
                score = cos * 65.0

                reasons: List[str] = []
                g_low = m.get("Genre", "").lower()

                if g_low in liked_movie_by_genre:
                    reasons.append(f"Similar to your liked movie {liked_movie_by_genre[g_low]}")
                if g_low in top_rated_movie_by_genre:
                    reasons.append(f"Matches {top_rated_movie_by_genre[g_low]} ({m['Genre']})")
                elif g_low in pref_genres_low:
                    reasons.append(f"Matches your favorite genre ({m['Genre']})")

                if m.get("Language", "").lower() in pref_langs_low:
                    score += 5.0
                    reasons.append(f"Preferred language: {m['Language']}")

                if mid in watchlist_ids:
                    score += 3.5
                    reasons.append("Saved in your watchlist")
                elif g_low in wl_movie_by_genre:
                    reasons.append(f"Themes align with watchlist pick {wl_movie_by_genre[g_low]}")
                elif g_low in hist_movie_by_genre:
                    reasons.append(f"Based on watching {hist_movie_by_genre[g_low]}")

                score += float(m.get("Rating", 0)) * 3.0
                score += min(int(m.get("WatchCount", 0)) * 0.12, 6.0)

                if mid in watched_ids:
                    score -= 22.0

                if sparse_text:
                    reasons.append("Limited plot/keyword text — weighted by rating & genre")
                elif not reasons:
                    if cos > 0.08:
                        reasons.append(f"Match ({sim_pct}%)")
                    else:
                        reasons.append(f"Highly rated ({m['Rating']}/5) & popular")

                ranked.append(
                    {
                        "User_ID": user_id,
                        "Movie_ID": mid,
                        "Name": m["Name"],
                        "Score": round(score, 2),
                        "CosineSimilarity": round(cos, 4),
                        "SimilarityPercent": sim_pct,
                        "ScoreNote": TEXT_SIMILARITY_NOTE,
                        "SparseText": sparse_text,
                        "Reasons": reasons,
                        "Movie": m,
                    }
                )

            ranked.sort(key=lambda x: x["Score"], reverse=True)
            top_list = ranked[:12]
            updated_at = now_iso()

            # Persist D5 snapshot
            existing_snap = None
            for snap in self.store.rec_store["Recommendations"]:
                if snap["User_ID"] == user_id:
                    existing_snap = snap
                    break

            prev_top_id = (
                existing_snap["Items"][0]["Movie_ID"]
                if existing_snap and existing_snap.get("Items")
                else None
            )

            slim_items = [
                {
                    "User_ID": it["User_ID"],
                    "Movie_ID": it["Movie_ID"],
                    "Name": it["Name"],
                    "Score": it["Score"],
                    "CosineSimilarity": it["CosineSimilarity"],
                    "Reasons": it["Reasons"],
                }
                for it in top_list
            ]

            if existing_snap is None:
                existing_snap = {"User_ID": user_id, "UpdatedAt": updated_at, "Items": slim_items}
                self.store.rec_store["Recommendations"].append(existing_snap)
            else:
                existing_snap["UpdatedAt"] = updated_at
                existing_snap["Items"] = slim_items

            # 9.2 Notification if top recommendation shifted
            notif_prefs = user.get("NotificationPrefs", {})
            if allow_notification and top_list and notif_prefs.get("RecommendationAlerts", True):
                top = top_list[0]
                if prev_top_id and prev_top_id != top["Movie_ID"]:
                    already = any(
                        n["User_ID"] == user_id
                        and n["Type"] == "Recommendation"
                        and n["Movie_ID"] == top["Movie_ID"]
                        and not n["Read"]
                        for n in self.store.rec_store["Notifications"]
                    )
                    if not already:
                        self.store.rec_store["Notifications"].append(
                            {
                                "Notif_ID": self.store.next_id("NTF"),
                                "User_ID": user_id,
                                "Type": "Recommendation",
                                "Title": f"Updated Top Pick: {top['Name']}",
                                "Message": f"Based on your recent activity, {top['Name']} ({top['Movie']['Genre']}) is now your #1 recommended movie.",
                                "Movie_ID": top["Movie_ID"],
                                "Read": False,
                                "CreatedAt": now_iso(),
                            }
                        )

            self.store.save_d5()

            trace = {
                "Engine": "NLP (SnowballStemmer + Stopwords) + TF-IDF Cosine Similarity",
                "ScoreNote": TEXT_SIMILARITY_NOTE,
                "CatalogSize": len(self._movie_ids),
                "VocabularySize": int(self._tfidf_matrix.shape[1]),
                "PositiveRatings": pos_reviews,
                "NegativeRatings": neg_reviews,
                "FeedbackSummary": {
                    "Likes": liked_count,
                    "Dislikes": disliked_count,
                    "Watchlist": len(watchlist_ids),
                    "Watched": len(watched_ids),
                    "RecentSearches": len(recent_searches),
                },
                "UpdatedAt": updated_at,
            }
            return top_list, trace

    def get_full_bundle(self, user_id: str) -> Dict[str, Any]:
        personalized, trace = self.refresh_and_get_personalized(user_id, allow_notification=False)
        with self.store.lock:
            wl_ids = {
                w["Movie_ID"]
                for w in self.store.behavior["Watchlist"]
                if w["User_ID"] == user_id
            }
            hist_ids = {
                h["Movie_ID"]
                for h in self.store.behavior["ViewingHistory"]
                if h["User_ID"] == user_id
            }

        return {
            "Personalized": personalized,
            "GenreBased": self.get_genre_based(user_id),
            "WatchlistBased": self.get_seeded_recommendations(user_id, wl_ids, "your watchlist"),
            "HistoryBased": self.get_seeded_recommendations(user_id, hist_ids, "your viewing history"),
            "Popular": self.get_popular_movies(8),
            "PipelineTrace": trace,
        }

    def notify_users_for_new_movie(self, movie: Dict[str, Any]) -> int:
        count = 0
        with self.store.lock:
            for u in self.store.users:
                if u.get("Role") == "Admin" or not u.get("Active", True):
                    continue
                prefs = u.get("NotificationPrefs", {})
                if not prefs.get("NewMovieAlerts", True):
                    continue
                genres_low = {g.lower() for g in u.get("PreferredGenres", [])}
                langs_low = {l.lower() for l in u.get("PreferredLanguages", [])}
                if (
                    movie.get("Genre", "").lower() in genres_low
                    or movie.get("Language", "").lower() in langs_low
                ):
                    self.store.rec_store["Notifications"].append(
                        {
                            "Notif_ID": self.store.next_id("NTF"),
                            "User_ID": u["User_ID"],
                            "Type": "NewMovie",
                            "Title": f"New Movie Added: {movie['Name']}",
                            "Message": f"{movie['Name']} ({movie['Genre']}, {movie['Language']}) has been added and matches your preferences.",
                            "Movie_ID": movie["Movie_ID"],
                            "Read": False,
                            "CreatedAt": now_iso(),
                        }
                    )
                    count += 1
            if count > 0:
                self.store.save_d5()
        return count
