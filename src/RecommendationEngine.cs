using System;
using System.Collections.Generic;

namespace MovieRecSystem
{
    public class RecommendationBundle
    {
        public List<RecommendationItem> Personalized { get; set; }
        public List<RecommendationItem> GenreBased { get; set; }
        public List<RecommendationItem> WatchlistBased { get; set; }
        public List<RecommendationItem> HistoryBased { get; set; }
        public List<MovieRecord> Popular { get; set; }
        public RecommendationPipelineTrace PipelineTrace { get; set; }
    }

    public class RecommendationEngine
    {
        private readonly DataStore _store;

        public RecommendationEngine(DataStore store)
        {
            _store = store;
        }

        private static List<string> SplitTokens(string text)
        {
            List<string> tokens = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return tokens;
            string[] parts = text.Split(new char[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string trimmed = parts[i].Trim().ToLowerInvariant();
                if (trimmed.Length > 0 && !tokens.Contains(trimmed))
                {
                    tokens.Add(trimmed);
                }
            }
            return tokens;
        }

        private static bool ContainsIgnoreCase(List<string> list, string value)
        {
            if (list == null || string.IsNullOrEmpty(value)) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public List<RecommendationItem> RefreshAndGetPersonalized(string userId, out RecommendationPipelineTrace trace, bool allowNotification)
        {
            trace = new RecommendationPipelineTrace();
            List<RecommendationItem> ranked = new List<RecommendationItem>();

            lock (_store.SyncRoot)
            {
                UserRecord user = _store.Users.Find(delegate(UserRecord u) { return u.User_ID == userId; });
                if (user == null) return ranked;

                // 5.1 Collect User Profile and Preferences (D1)
                List<string> prefGenres = user.PreferredGenres ?? new List<string>();
                List<string> prefLangs = user.PreferredLanguages ?? new List<string>();
                trace.Step5_1_ProfileSummary = string.Format("Genres: [{0}] | Languages: [{1}]",
                    prefGenres.Count > 0 ? string.Join(", ", prefGenres.ToArray()) : "None",
                    prefLangs.Count > 0 ? string.Join(", ", prefLangs.ToArray()) : "Any");

                // 5.2 Get User Behavior Data (D4)
                List<ViewingHistoryItem> history = _store.Behavior.ViewingHistory.FindAll(
                    delegate(ViewingHistoryItem h) { return h.User_ID == userId; });
                List<WatchlistItem> watchlist = _store.Behavior.Watchlist.FindAll(
                    delegate(WatchlistItem w) { return w.User_ID == userId; });
                List<SearchHistoryItem> searches = _store.Behavior.SearchHistory.FindAll(
                    delegate(SearchHistoryItem s) { return s.User_ID == userId; });
                List<MovieLikeItem> likes = _store.Behavior.Likes.FindAll(
                    delegate(MovieLikeItem l) { return l.User_ID == userId; });

                HashSet<string> watchedIds = new HashSet<string>();
                for (int i = 0; i < history.Count; i++) watchedIds.Add(history[i].Movie_ID);

                HashSet<string> watchlistIds = new HashSet<string>();
                for (int i = 0; i < watchlist.Count; i++) watchlistIds.Add(watchlist[i].Movie_ID);

                Dictionary<string, int> likeMap = new Dictionary<string, int>();
                for (int i = 0; i < likes.Count; i++) likeMap[likes[i].Movie_ID] = likes[i].Value;

                trace.Step5_2_BehaviorSummary = string.Format("Watched: {0}, Watchlist: {1}, Searches: {2}, Likes/Dislikes: {3}",
                    history.Count, watchlist.Count, searches.Count, likes.Count);

                // 5.3 Process Ratings and Reviews (D3)
                List<ReviewRecord> userReviews = _store.Reviews.FindAll(
                    delegate(ReviewRecord r) { return r.User_ID == userId; });

                Dictionary<string, double> genreAffinity = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, double> directorAffinity = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, double> castAffinity = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, string> genreSourceNote = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < prefGenres.Count; i++)
                {
                    AddAffinity(genreAffinity, prefGenres[i], 3.0);
                    genreSourceNote[prefGenres[i]] = "your preferred genre";
                }

                // Seed signals from watched movies
                for (int i = 0; i < history.Count; i++)
                {
                    MovieRecord hm = FindMovie(history[i].Movie_ID);
                    if (hm != null)
                    {
                        AddAffinity(genreAffinity, hm.Genre, 1.5);
                        if (!genreSourceNote.ContainsKey(hm.Genre))
                            genreSourceNote[hm.Genre] = "your viewing history (" + hm.Name + ")";
                        AddAffinity(directorAffinity, hm.Director, 1.8);
                        List<string> actors = SplitTokens(hm.Cast);
                        for (int a = 0; a < actors.Count; a++) AddAffinity(castAffinity, actors[a], 0.8);
                    }
                }

                // Seed signals from watchlist movies
                for (int i = 0; i < watchlist.Count; i++)
                {
                    MovieRecord wm = FindMovie(watchlist[i].Movie_ID);
                    if (wm != null)
                    {
                        AddAffinity(genreAffinity, wm.Genre, 1.3);
                        AddAffinity(directorAffinity, wm.Director, 1.4);
                        List<string> actors = SplitTokens(wm.Cast);
                        for (int a = 0; a < actors.Count; a++) AddAffinity(castAffinity, actors[a], 0.6);
                    }
                }

                // Process explicit ratings & reviews (5.3)
                int positiveCount = 0;
                int negativeCount = 0;
                for (int i = 0; i < userReviews.Count; i++)
                {
                    ReviewRecord rev = userReviews[i];
                    MovieRecord rm = FindMovie(rev.Movie_ID);
                    if (rm == null) continue;
                    if (rev.Rating >= 4)
                    {
                        positiveCount++;
                        double boost = rev.Rating == 5 ? 2.5 : 1.6;
                        AddAffinity(genreAffinity, rm.Genre, boost);
                        genreSourceNote[rm.Genre] = "your " + rev.Rating + "-star rating on " + rm.Name;
                        AddAffinity(directorAffinity, rm.Director, boost);
                        List<string> actors = SplitTokens(rm.Cast);
                        for (int a = 0; a < actors.Count; a++) AddAffinity(castAffinity, actors[a], 1.0);
                    }
                    else if (rev.Rating <= 2)
                    {
                        negativeCount++;
                        AddAffinity(genreAffinity, rm.Genre, -1.5);
                        AddAffinity(directorAffinity, rm.Director, -1.5);
                    }
                }

                // Process likes & dislikes
                foreach (KeyValuePair<string, int> kv in likeMap)
                {
                    MovieRecord lm = FindMovie(kv.Key);
                    if (lm == null) continue;
                    double delta = kv.Value > 0 ? 2.0 : -2.5;
                    AddAffinity(genreAffinity, lm.Genre, delta);
                    AddAffinity(directorAffinity, lm.Director, delta);
                }

                // Process search history signals (last 10 searches)
                int startSearch = Math.Max(0, searches.Count - 10);
                for (int i = startSearch; i < searches.Count; i++)
                {
                    SearchHistoryItem sh = searches[i];
                    if (!string.IsNullOrWhiteSpace(sh.Genre)) AddAffinity(genreAffinity, sh.Genre, 1.0);
                }

                trace.Step5_3_RatingsSummary = string.Format("Processed {0} ratings/reviews ({1} positive, {2} negative)",
                    userReviews.Count, positiveCount, negativeCount);

                // 5.4 Fetch Candidate Movies (D2)
                List<MovieRecord> candidates = new List<MovieRecord>();
                for (int i = 0; i < _store.Movies.Count; i++)
                {
                    MovieRecord m = _store.Movies[i];
                    int likeVal;
                    if (likeMap.TryGetValue(m.Movie_ID, out likeVal) && likeVal < 0)
                    {
                        continue; // exclude explicitly disliked movies
                    }
                    candidates.Add(m);
                }
                trace.Step5_4_CandidateCount = candidates.Count;

                // 5.5 Calculate Recommendation Score
                trace.Step5_5_ScoringWeights = "Genre Affinity + Language Match + Director/Cast Overlap + Search Intent + Rating/Popularity - Already Watched Adjustment";

                for (int i = 0; i < candidates.Count; i++)
                {
                    MovieRecord m = candidates[i];
                    double score = 0.0;
                    List<string> reasons = new List<string>();

                    double gScore;
                    if (genreAffinity.TryGetValue(m.Genre ?? "", out gScore) && gScore > 0)
                    {
                        double contrib = Math.Min(gScore * 4.5, 28.0);
                        score += contrib;
                        string src;
                        if (genreSourceNote.TryGetValue(m.Genre, out src))
                        {
                            reasons.Add("Matches " + src + " (" + m.Genre + ")");
                        }
                        else
                        {
                            reasons.Add("Matches your interest in " + m.Genre);
                        }
                    }

                    if (ContainsIgnoreCase(prefLangs, m.Language))
                    {
                        score += 8.0;
                        reasons.Add("Preferred language: " + m.Language);
                    }

                    double dScore;
                    if (directorAffinity.TryGetValue(m.Director ?? "", out dScore) && dScore > 0)
                    {
                        score += Math.Min(dScore * 4.0, 18.0);
                        reasons.Add("Directed by " + m.Director);
                    }

                    List<string> mCast = SplitTokens(m.Cast);
                    double castOverlap = 0;
                    for (int c = 0; c < mCast.Count; c++)
                    {
                        double cs;
                        if (castAffinity.TryGetValue(mCast[c], out cs) && cs > 0)
                        {
                            castOverlap += cs;
                        }
                    }
                    if (castOverlap > 0)
                    {
                        score += Math.Min(castOverlap * 3.0, 12.0);
                        reasons.Add("Features actors from your favorites");
                    }

                    // Search history text match
                    for (int s = startSearch; s < searches.Count; s++)
                    {
                        SearchHistoryItem sh = searches[s];
                        if (!string.IsNullOrWhiteSpace(sh.Name))
                        {
                            string q = sh.Name.Trim().ToLowerInvariant();
                            if ((m.Name ?? "").ToLowerInvariant().Contains(q) ||
                                (m.Director ?? "").ToLowerInvariant().Contains(q) ||
                                (m.Cast ?? "").ToLowerInvariant().Contains(q))
                            {
                                score += 7.0;
                                reasons.Add("Matches recent search \"" + sh.Name + "\"");
                                break;
                            }
                        }
                    }

                    if (watchlistIds.Contains(m.Movie_ID))
                    {
                        score += 4.0;
                        reasons.Add("Saved in your watchlist");
                    }

                    // Quality & Popularity factor from D2/D3
                    score += m.Rating * 3.2;
                    score += Math.Min(m.WatchCount * 0.15, 8.0);

                    if (watchedIds.Contains(m.Movie_ID))
                    {
                        // De-prioritize already watched items so fresh picks rise to the top
                        score -= 22.0;
                    }

                    if (reasons.Count == 0)
                    {
                        reasons.Add(string.Format("Highly rated ({0:0.0}/5) & popular", m.Rating));
                    }

                    RecommendationItem item = new RecommendationItem();
                    item.User_ID = userId;
                    item.Movie_ID = m.Movie_ID;
                    item.Name = m.Name;
                    item.Score = Math.Round(score, 2);
                    item.Reasons = reasons;
                    item.Movie = m;
                    ranked.Add(item);
                }

                // 5.6 Rank and Filter Recommendations
                ranked.Sort(delegate(RecommendationItem a, RecommendationItem b)
                {
                    return b.Score.CompareTo(a.Score);
                });

                List<RecommendationItem> topList = ranked.Count > 12 ? ranked.GetRange(0, 12) : ranked;
                trace.Step5_6_RankedCount = topList.Count;
                trace.Step5_7_UpdatedAt = DataStore.NowIso();

                // Persist to D5 Recommendation Database
                UserRecommendationSnapshot existing = _store.RecStore.Recommendations.Find(
                    delegate(UserRecommendationSnapshot s) { return s.User_ID == userId; });

                string prevTopMovieId = (existing != null && existing.Items.Count > 0) ? existing.Items[0].Movie_ID : null;

                List<RecommendationItem> storedSlim = new List<RecommendationItem>();
                for (int i = 0; i < topList.Count; i++)
                {
                    RecommendationItem copy = new RecommendationItem();
                    copy.User_ID = topList[i].User_ID;
                    copy.Movie_ID = topList[i].Movie_ID;
                    copy.Name = topList[i].Name;
                    copy.Score = topList[i].Score;
                    copy.Reasons = new List<string>(topList[i].Reasons);
                    storedSlim.Add(copy);
                }

                if (existing == null)
                {
                    existing = new UserRecommendationSnapshot { User_ID = userId };
                    _store.RecStore.Recommendations.Add(existing);
                }
                existing.UpdatedAt = trace.Step5_7_UpdatedAt;
                existing.Items = storedSlim;

                // 9.2 Recommendation Notification when top recommendation shifts and user enabled alerts
                if (allowNotification && topList.Count > 0 && user.NotificationPrefs != null && user.NotificationPrefs.RecommendationAlerts)
                {
                    RecommendationItem top = topList[0];
                    if (prevTopMovieId != null && prevTopMovieId != top.Movie_ID)
                    {
                        bool alreadyNotified = _store.RecStore.Notifications.Exists(delegate(NotificationRecord n)
                        {
                            return n.User_ID == userId && n.Type == "Recommendation" && n.Movie_ID == top.Movie_ID && !n.Read;
                        });
                        if (!alreadyNotified)
                        {
                            _store.RecStore.Notifications.Add(new NotificationRecord
                            {
                                Notif_ID = _store.NextId("NTF"),
                                User_ID = userId,
                                Type = "Recommendation",
                                Title = "Updated Top Pick: " + top.Name,
                                Message = string.Format("Based on your recent activity, {0} ({1}) is now your #1 recommended movie.", top.Name, top.Movie.Genre),
                                Movie_ID = top.Movie_ID,
                                Read = false,
                                CreatedAt = DataStore.NowIso()
                            });
                        }
                    }
                }

                _store.SaveD5();
                return topList;
            }
        }

        public List<RecommendationItem> GetGenreBased(string userId, string explicitGenre)
        {
            List<RecommendationItem> list = new List<RecommendationItem>();
            lock (_store.SyncRoot)
            {
                UserRecord user = _store.Users.Find(delegate(UserRecord u) { return u.User_ID == userId; });
                List<string> genres = new List<string>();
                if (!string.IsNullOrWhiteSpace(explicitGenre))
                {
                    genres.Add(explicitGenre.Trim());
                }
                else if (user != null && user.PreferredGenres != null)
                {
                    genres.AddRange(user.PreferredGenres);
                }

                for (int i = 0; i < _store.Movies.Count; i++)
                {
                    MovieRecord m = _store.Movies[i];
                    if (genres.Count == 0 || ContainsIgnoreCase(genres, m.Genre))
                    {
                        RecommendationItem item = new RecommendationItem();
                        item.User_ID = userId;
                        item.Movie_ID = m.Movie_ID;
                        item.Name = m.Name;
                        item.Score = Math.Round(m.Rating * 10 + m.WatchCount * 0.2, 2);
                        item.Reasons.Add("Genre match: " + m.Genre);
                        item.Movie = m;
                        list.Add(item);
                    }
                }
                list.Sort(delegate(RecommendationItem a, RecommendationItem b) { return b.Score.CompareTo(a.Score); });
                return list.Count > 10 ? list.GetRange(0, 10) : list;
            }
        }

        public List<RecommendationItem> GetSimilarMovies(string movieId, int limit)
        {
            List<RecommendationItem> list = new List<RecommendationItem>();
            lock (_store.SyncRoot)
            {
                MovieRecord target = FindMovie(movieId);
                if (target == null) return list;

                List<string> targetCast = SplitTokens(target.Cast);

                for (int i = 0; i < _store.Movies.Count; i++)
                {
                    MovieRecord m = _store.Movies[i];
                    if (m.Movie_ID == movieId) continue;

                    double score = 0;
                    List<string> reasons = new List<string>();

                    if (string.Equals(m.Genre, target.Genre, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 30;
                        reasons.Add("Same genre (" + m.Genre + ")");
                    }
                    if (string.Equals(m.Director, target.Director, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 25;
                        reasons.Add("Same director (" + m.Director + ")");
                    }
                    if (string.Equals(m.Language, target.Language, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 10;
                        reasons.Add("Same language (" + m.Language + ")");
                    }

                    List<string> mCast = SplitTokens(m.Cast);
                    int sharedCast = 0;
                    for (int c = 0; c < mCast.Count; c++)
                    {
                        if (targetCast.Contains(mCast[c])) sharedCast++;
                    }
                    if (sharedCast > 0)
                    {
                        score += sharedCast * 12;
                        reasons.Add("Shared cast members");
                    }

                    int yearDiff = Math.Abs(m.Year - target.Year);
                    if (yearDiff <= 5)
                    {
                        score += 6;
                    }

                    score += m.Rating * 3;
                    if (reasons.Count == 0) reasons.Add("High viewer rating (" + m.Rating + "/5)");

                    RecommendationItem item = new RecommendationItem();
                    item.Movie_ID = m.Movie_ID;
                    item.Name = m.Name;
                    item.Score = Math.Round(score, 2);
                    item.Reasons = reasons;
                    item.Movie = m;
                    list.Add(item);
                }

                list.Sort(delegate(RecommendationItem a, RecommendationItem b) { return b.Score.CompareTo(a.Score); });
                return list.Count > limit ? list.GetRange(0, limit) : list;
            }
        }

        public List<MovieRecord> GetPopularMovies(int limit)
        {
            lock (_store.SyncRoot)
            {
                List<MovieRecord> sorted = new List<MovieRecord>(_store.Movies);
                sorted.Sort(delegate(MovieRecord a, MovieRecord b)
                {
                    double scoreA = a.Rating * 15 + a.WatchCount;
                    double scoreB = b.Rating * 15 + b.WatchCount;
                    return scoreB.CompareTo(scoreA);
                });
                return sorted.Count > limit ? sorted.GetRange(0, limit) : sorted;
            }
        }

        public List<RecommendationItem> GetSeededRecommendationsFromSet(string userId, HashSet<string> seedMovieIds, string sourceLabel)
        {
            List<RecommendationItem> list = new List<RecommendationItem>();
            if (seedMovieIds.Count == 0) return list;

            lock (_store.SyncRoot)
            {
                Dictionary<string, double> genreWeights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, string> seedNameForGenre = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (string id in seedMovieIds)
                {
                    MovieRecord sm = FindMovie(id);
                    if (sm == null) continue;
                    AddAffinity(genreWeights, sm.Genre, 1.0);
                    if (!seedNameForGenre.ContainsKey(sm.Genre)) seedNameForGenre[sm.Genre] = sm.Name;
                }

                for (int i = 0; i < _store.Movies.Count; i++)
                {
                    MovieRecord m = _store.Movies[i];
                    if (seedMovieIds.Contains(m.Movie_ID)) continue;
                    double w;
                    if (genreWeights.TryGetValue(m.Genre ?? "", out w) && w > 0)
                    {
                        RecommendationItem item = new RecommendationItem();
                        item.User_ID = userId;
                        item.Movie_ID = m.Movie_ID;
                        item.Name = m.Name;
                        item.Score = Math.Round(w * 20 + m.Rating * 4, 2);
                        item.Reasons.Add(string.Format("Based on {0} ({1})", sourceLabel, seedNameForGenre[m.Genre]));
                        item.Movie = m;
                        list.Add(item);
                    }
                }

                list.Sort(delegate(RecommendationItem a, RecommendationItem b) { return b.Score.CompareTo(a.Score); });
                return list.Count > 8 ? list.GetRange(0, 8) : list;
            }
        }

        public RecommendationBundle GetFullBundle(string userId)
        {
            RecommendationBundle bundle = new RecommendationBundle();
            RecommendationPipelineTrace trace;
            bundle.Personalized = RefreshAndGetPersonalized(userId, out trace, false);
            bundle.PipelineTrace = trace;
            bundle.GenreBased = GetGenreBased(userId, null);
            bundle.Popular = GetPopularMovies(8);

            HashSet<string> wlIds = new HashSet<string>();
            HashSet<string> histIds = new HashSet<string>();
            lock (_store.SyncRoot)
            {
                for (int i = 0; i < _store.Behavior.Watchlist.Count; i++)
                {
                    if (_store.Behavior.Watchlist[i].User_ID == userId)
                        wlIds.Add(_store.Behavior.Watchlist[i].Movie_ID);
                }
                for (int i = 0; i < _store.Behavior.ViewingHistory.Count; i++)
                {
                    if (_store.Behavior.ViewingHistory[i].User_ID == userId)
                        histIds.Add(_store.Behavior.ViewingHistory[i].Movie_ID);
                }
            }

            bundle.WatchlistBased = GetSeededRecommendationsFromSet(userId, wlIds, "your watchlist");
            bundle.HistoryBased = GetSeededRecommendationsFromSet(userId, histIds, "your viewing history");
            return bundle;
        }

        // 9.1 Notify matching users when Admin adds a new movie
        public int NotifyUsersForNewMovie(MovieRecord movie)
        {
            int count = 0;
            lock (_store.SyncRoot)
            {
                for (int i = 0; i < _store.Users.Count; i++)
                {
                    UserRecord u = _store.Users[i];
                    if (u.Role == "Admin" || !u.Active) continue;
                    if (u.NotificationPrefs == null || !u.NotificationPrefs.NewMovieAlerts) continue;

                    bool genreMatch = ContainsIgnoreCase(u.PreferredGenres, movie.Genre);
                    bool langMatch = ContainsIgnoreCase(u.PreferredLanguages, movie.Language);
                    if (genreMatch || langMatch)
                    {
                        _store.RecStore.Notifications.Add(new NotificationRecord
                        {
                            Notif_ID = _store.NextId("NTF"),
                            User_ID = u.User_ID,
                            Type = "NewMovie",
                            Title = "New Movie Added: " + movie.Name,
                            Message = string.Format("{0} ({1}, {2}) has been added and matches your preferences.", movie.Name, movie.Genre, movie.Language),
                            Movie_ID = movie.Movie_ID,
                            Read = false,
                            CreatedAt = DataStore.NowIso()
                        });
                        count++;
                    }
                }
                if (count > 0) _store.SaveD5();
            }
            return count;
        }

        private MovieRecord FindMovie(string movieId)
        {
            return _store.Movies.Find(delegate(MovieRecord m) { return m.Movie_ID == movieId; });
        }

        private static void AddAffinity(Dictionary<string, double> map, string key, double delta)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            double current;
            if (!map.TryGetValue(key, out current)) current = 0;
            map[key] = current + delta;
        }
    }
}
