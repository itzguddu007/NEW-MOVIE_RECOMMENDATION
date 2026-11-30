using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace MovieRecSystem
{
    public class ApiServer
    {
        private readonly DataStore _store;
        private readonly AuthService _auth;
        private readonly RecommendationEngine _recEngine;
        private readonly string _publicDir;
        private readonly JavaScriptSerializer _json;
        private HttpListener _listener;
        private volatile bool _running;

        public ApiServer(DataStore store, AuthService auth, RecommendationEngine recEngine, string publicDir)
        {
            _store = store;
            _auth = auth;
            _recEngine = recEngine;
            _publicDir = publicDir;
            _json = new JavaScriptSerializer();
            _json.MaxJsonLength = int.MaxValue;
        }

        public void Start(int port)
        {
            _listener = new HttpListener();
            _listener.Prefixes.Add(string.Format("http://localhost:{0}/", port));
            _listener.Prefixes.Add(string.Format("http://127.0.0.1:{0}/", port));
            _listener.Start();
            _running = true;

            Thread acceptThread = new Thread(AcceptLoop);
            acceptThread.IsBackground = true;
            acceptThread.Start();
        }

        public void Stop()
        {
            _running = false;
            try
            {
                if (_listener != null && _listener.IsListening)
                {
                    _listener.Stop();
                    _listener.Close();
                }
            }
            catch { }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    HttpListenerContext ctx = _listener.GetContext();
                    ThreadPool.QueueUserWorkItem(delegate(object state)
                    {
                        HandleContext((HttpListenerContext)state);
                    }, ctx);
                }
                catch (HttpListenerException)
                {
                    if (!_running) break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("[Server Error] " + ex.Message);
                }
            }
        }

        private void HandleContext(HttpListenerContext ctx)
        {
            HttpListenerRequest req = ctx.Request;
            HttpListenerResponse res = ctx.Response;
            try
            {
                res.AddHeader("Access-Control-Allow-Origin", "*");
                res.AddHeader("Access-Control-Allow-Headers", "Content-Type, Authorization");
                res.AddHeader("Access-Control-Allow-Methods", "GET, POST, PUT, DELETE, OPTIONS");

                if (req.HttpMethod == "OPTIONS")
                {
                    res.StatusCode = 204;
                    res.Close();
                    return;
                }

                string path = req.Url.AbsolutePath;
                if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
                {
                    HandleApi(req, res, path);
                }
                else
                {
                    ServeStaticFile(res, path);
                }
            }
            catch (Exception ex)
            {
                WriteJson(res, 500, MakeError("Internal server error: " + ex.Message));
            }
        }

        private void HandleApi(HttpListenerRequest req, HttpListenerResponse res, string path)
        {
            string method = req.HttpMethod.ToUpperInvariant();
            string cleanPath = path.TrimEnd('/');
            string[] parts = cleanPath.Split(new char[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            // parts[0] == "api"

            // --- AUTH & ACCOUNT ---
            if (cleanPath == "/api/health" && method == "GET")
            {
                Dictionary<string, object> ok = new Dictionary<string, object>();
                ok["status"] = "ok";
                ok["time"] = DataStore.NowIso();
                WriteJson(res, 200, ok);
                return;
            }

            if (cleanPath == "/api/auth/register" && method == "POST")
            {
                HandleRegister(req, res);
                return;
            }
            if (cleanPath == "/api/auth/login" && method == "POST")
            {
                HandleLogin(req, res, false);
                return;
            }
            if (cleanPath == "/api/admin/login" && method == "POST")
            {
                HandleLogin(req, res, true);
                return;
            }
            if (cleanPath == "/api/auth/logout" && method == "POST")
            {
                string token = ExtractToken(req);
                _auth.InvalidateToken(token);
                WriteJson(res, 200, MakeMessage("Logged out successfully."));
                return;
            }
            if (cleanPath == "/api/auth/reset-password" && method == "POST")
            {
                HandleResetPassword(req, res);
                return;
            }
            if (cleanPath == "/api/auth/change-password" && method == "POST")
            {
                UserRecord user = RequireUser(req, res, false);
                if (user == null) return;
                HandleChangePassword(req, res, user);
                return;
            }
            if (cleanPath == "/api/auth/me" && method == "GET")
            {
                UserRecord user = RequireUser(req, res, false);
                if (user == null) return;
                WriteJson(res, 200, user.ToPublicDto());
                return;
            }

            // --- PROFILE ---
            if (cleanPath == "/api/profile")
            {
                UserRecord user = RequireUser(req, res, false);
                if (user == null) return;
                if (method == "GET")
                {
                    WriteJson(res, 200, user.ToPublicDto());
                    return;
                }
                if (method == "PUT")
                {
                    HandleUpdateProfile(req, res, user);
                    return;
                }
            }

            // --- MOVIES & SEARCH ---
            if (cleanPath == "/api/movies" && method == "GET")
            {
                HandleSearchMovies(req, res);
                return;
            }
            if (cleanPath == "/api/movies/popular" && method == "GET")
            {
                WriteJson(res, 200, _recEngine.GetPopularMovies(12));
                return;
            }
            if (cleanPath == "/api/movies/genres" && method == "GET")
            {
                HandleMovieMetadata(res);
                return;
            }
            if (parts.Length == 3 && parts[1] == "movies" && method == "GET")
            {
                HandleGetMovieDetails(req, res, parts[2]);
                return;
            }
            if (parts.Length == 4 && parts[1] == "movies" && parts[3] == "similar" && method == "GET")
            {
                WriteJson(res, 200, _recEngine.GetSimilarMovies(parts[2], 6));
                return;
            }
            if (parts.Length == 4 && parts[1] == "movies" && parts[3] == "reviews")
            {
                if (method == "GET")
                {
                    HandleGetMovieReviews(res, parts[2]);
                    return;
                }
                if (method == "POST")
                {
                    UserRecord user = RequireUser(req, res, false);
                    if (user == null) return;
                    HandleAddReview(req, res, user, parts[2]);
                    return;
                }
            }
            if (parts.Length == 4 && parts[1] == "movies" && parts[3] == "like" && method == "POST")
            {
                UserRecord user = RequireUser(req, res, false);
                if (user == null) return;
                HandleLikeMovie(req, res, user, parts[2]);
                return;
            }

            // --- REVIEWS (EDIT, DELETE, REPORT) ---
            if (parts.Length == 3 && parts[1] == "reviews")
            {
                UserRecord user = RequireUser(req, res, false);
                if (user == null) return;
                if (method == "PUT")
                {
                    HandleEditReview(req, res, user, parts[2]);
                    return;
                }
                if (method == "DELETE")
                {
                    HandleDeleteOwnReview(res, user, parts[2]);
                    return;
                }
            }
            if (parts.Length == 4 && parts[1] == "reviews" && parts[3] == "report" && method == "POST")
            {
                UserRecord user = RequireUser(req, res, false);
                if (user == null) return;
                HandleReportReview(req, res, parts[2]);
                return;
            }

            // --- RECOMMENDATIONS ---
            if (cleanPath == "/api/recommendations" && method == "GET")
            {
                UserRecord user = RequireUser(req, res, false);
                if (user == null) return;
                WriteJson(res, 200, _recEngine.GetFullBundle(user.User_ID));
                return;
            }
            if (cleanPath == "/api/recommendations/genre" && method == "GET")
            {
                UserRecord user = RequireUser(req, res, false);
                if (user == null) return;
                string g = req.QueryString["genre"];
                WriteJson(res, 200, _recEngine.GetGenreBased(user.User_ID, g));
                return;
            }
            if (cleanPath == "/api/recommendations/refresh" && method == "POST")
            {
                UserRecord user = RequireUser(req, res, false);
                if (user == null) return;
                RecommendationPipelineTrace trace;
                List<RecommendationItem> list = _recEngine.RefreshAndGetPersonalized(user.User_ID, out trace, true);
                Dictionary<string, object> resp = new Dictionary<string, object>();
                resp["items"] = list;
                resp["pipelineTrace"] = trace;
                WriteJson(res, 200, resp);
                return;
            }

            // --- WATCHLIST ---
            if (cleanPath == "/api/watchlist")
            {
                UserRecord user = RequireUser(req, res, false);
                if (user == null) return;
                if (method == "GET")
                {
                    HandleGetWatchlist(res, user);
                    return;
                }
                if (method == "POST")
                {
                    HandleAddWatchlist(req, res, user);
                    return;
                }
            }
            if (parts.Length == 3 && parts[1] == "watchlist" && method == "DELETE")
            {
                UserRecord user = RequireUser(req, res, false);
                if (user == null) return;
                HandleRemoveWatchlist(res, user, parts[2]);
                return;
            }

            // --- VIEWING HISTORY ---
            if (cleanPath == "/api/history")
            {
                UserRecord user = RequireUser(req, res, false);
                if (user == null) return;
                if (method == "GET")
                {
                    HandleGetHistory(res, user);
                    return;
                }
                if (method == "POST")
                {
                    HandleRecordHistory(req, res, user);
                    return;
                }
                if (method == "DELETE")
                {
                    HandleClearHistory(res, user, null);
                    return;
                }
            }
            if (parts.Length == 3 && parts[1] == "history" && method == "DELETE")
            {
                UserRecord user = RequireUser(req, res, false);
                if (user == null) return;
                HandleClearHistory(res, user, parts[2]);
                return;
            }

            // --- NOTIFICATIONS ---
            if (cleanPath == "/api/notifications" && method == "GET")
            {
                UserRecord user = RequireUser(req, res, false);
                if (user == null) return;
                HandleGetNotifications(res, user);
                return;
            }
            if (cleanPath == "/api/notifications/read-all" && method == "POST")
            {
                UserRecord user = RequireUser(req, res, false);
                if (user == null) return;
                HandleMarkAllNotificationsRead(res, user);
                return;
            }
            if (parts.Length == 4 && parts[1] == "notifications" && parts[3] == "read" && method == "POST")
            {
                UserRecord user = RequireUser(req, res, false);
                if (user == null) return;
                HandleMarkNotificationRead(res, user, parts[2]);
                return;
            }
            if (parts.Length == 3 && parts[1] == "notifications" && method == "DELETE")
            {
                UserRecord user = RequireUser(req, res, false);
                if (user == null) return;
                HandleDeleteNotification(res, user, parts[2]);
                return;
            }

            // --- ADMIN ENDPOINTS (10.1 - 10.5) ---
            if (cleanPath == "/api/admin/movies" && method == "POST")
            {
                UserRecord admin = RequireUser(req, res, true);
                if (admin == null) return;
                HandleAdminAddMovie(req, res);
                return;
            }
            if (parts.Length == 4 && parts[1] == "admin" && parts[2] == "movies")
            {
                UserRecord admin = RequireUser(req, res, true);
                if (admin == null) return;
                if (method == "PUT")
                {
                    HandleAdminUpdateMovie(req, res, parts[3]);
                    return;
                }
                if (method == "DELETE")
                {
                    HandleAdminDeleteMovie(res, parts[3]);
                    return;
                }
            }
            if (cleanPath == "/api/admin/users" && method == "GET")
            {
                UserRecord admin = RequireUser(req, res, true);
                if (admin == null) return;
                HandleAdminGetUsers(res);
                return;
            }
            if (parts.Length == 4 && parts[1] == "admin" && parts[2] == "users")
            {
                UserRecord admin = RequireUser(req, res, true);
                if (admin == null) return;
                if (method == "PUT")
                {
                    HandleAdminUpdateUser(req, res, admin, parts[3]);
                    return;
                }
                if (method == "DELETE")
                {
                    HandleAdminDeleteUser(res, admin, parts[3]);
                    return;
                }
            }
            if (cleanPath == "/api/admin/reviews" && method == "GET")
            {
                UserRecord admin = RequireUser(req, res, true);
                if (admin == null) return;
                HandleAdminGetReviews(req, res);
                return;
            }
            if (parts.Length == 4 && parts[1] == "admin" && parts[2] == "reviews" && method == "DELETE")
            {
                UserRecord admin = RequireUser(req, res, true);
                if (admin == null) return;
                HandleAdminDeleteReview(res, parts[3]);
                return;
            }
            if (parts.Length == 5 && parts[1] == "admin" && parts[2] == "reviews" && parts[4] == "dismiss" && method == "POST")
            {
                UserRecord admin = RequireUser(req, res, true);
                if (admin == null) return;
                HandleAdminDismissReviewReport(res, parts[3]);
                return;
            }
            if (cleanPath == "/api/admin/reports" && method == "GET")
            {
                UserRecord admin = RequireUser(req, res, true);
                if (admin == null) return;
                HandleAdminReports(res);
                return;
            }

            WriteJson(res, 404, MakeError("API endpoint not found: " + cleanPath));
        }

        // ==================== AUTH HANDLERS ====================

        private void HandleRegister(HttpListenerRequest req, HttpListenerResponse res)
        {
            Dictionary<string, object> body = ReadJsonBody(req);
            if (body == null) { WriteJson(res, 400, MakeError("Invalid JSON body.")); return; }

            string name = GetStr(body, "name");
            string email = GetStr(body, "email").ToLowerInvariant();
            string password = GetStr(body, "password");
            string dob = GetStr(body, "dateOfBirth");
            List<string> genres = GetStrList(body, "preferredGenres");
            List<string> langs = GetStrList(body, "preferredLanguages");

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            {
                WriteJson(res, 400, MakeError("Name, email, and password are required."));
                return;
            }
            if (password.Length < 6)
            {
                WriteJson(res, 400, MakeError("Password must be at least 6 characters."));
                return;
            }
            if (string.IsNullOrWhiteSpace(dob))
            {
                WriteJson(res, 400, MakeError("Date of birth is required."));
                return;
            }

            UserRecord created;
            lock (_store.SyncRoot)
            {
                bool exists = _store.Users.Exists(delegate(UserRecord u)
                {
                    return string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase);
                });
                if (exists)
                {
                    WriteJson(res, 409, MakeError("An account with this email already exists."));
                    return;
                }

                string salt = AuthService.GenerateSalt();
                created = new UserRecord();
                created.User_ID = _store.NextId("USR");
                created.Name = name.Trim();
                created.Email = email;
                created.Salt = salt;
                created.PasswordHash = AuthService.HashPassword(password, salt);
                created.DateOfBirth = dob.Trim();
                created.PreferredGenres = genres.Count > 0 ? genres : new List<string>(new string[] { "Action", "Drama" });
                created.PreferredLanguages = langs.Count > 0 ? langs : new List<string>(new string[] { "English" });
                created.Role = "User";
                created.Active = true;
                created.CreatedAt = DataStore.NowIso();

                _store.Users.Add(created);
                _store.SaveD1();
            }

            string token = _auth.CreateSession(created);
            RecommendationPipelineTrace trace;
            _recEngine.RefreshAndGetPersonalized(created.User_ID, out trace, false);

            Dictionary<string, object> resp = new Dictionary<string, object>();
            resp["token"] = token;
            resp["user"] = created.ToPublicDto();
            WriteJson(res, 201, resp);
        }

        private void HandleLogin(HttpListenerRequest req, HttpListenerResponse res, bool adminOnly)
        {
            Dictionary<string, object> body = ReadJsonBody(req);
            if (body == null) { WriteJson(res, 400, MakeError("Invalid JSON body.")); return; }

            string email = GetStr(body, "email").ToLowerInvariant();
            string password = GetStr(body, "password");

            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            {
                WriteJson(res, 400, MakeError("Email and password are required."));
                return;
            }

            UserRecord user;
            lock (_store.SyncRoot)
            {
                user = _store.Users.Find(delegate(UserRecord u)
                {
                    return string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase);
                });
            }

            if (user == null || !AuthService.VerifyPassword(password, user.Salt, user.PasswordHash))
            {
                WriteJson(res, 401, MakeError("Invalid email or password."));
                return;
            }

            if (!user.Active)
            {
                WriteJson(res, 403, MakeError("Account is suspended. Please contact an administrator."));
                return;
            }

            if (adminOnly && !string.Equals(user.Role, "Admin", StringComparison.OrdinalIgnoreCase))
            {
                WriteJson(res, 403, MakeError("Administrator privileges required for Admin Login."));
                return;
            }

            string token = _auth.CreateSession(user);
            Dictionary<string, object> resp = new Dictionary<string, object>();
            resp["token"] = token;
            resp["user"] = user.ToPublicDto();
            WriteJson(res, 200, resp);
        }

        private void HandleChangePassword(HttpListenerRequest req, HttpListenerResponse res, UserRecord user)
        {
            Dictionary<string, object> body = ReadJsonBody(req);
            if (body == null) { WriteJson(res, 400, MakeError("Invalid JSON body.")); return; }

            string currentPwd = GetStr(body, "currentPassword");
            string newPwd = GetStr(body, "newPassword");

            if (!AuthService.VerifyPassword(currentPwd, user.Salt, user.PasswordHash))
            {
                WriteJson(res, 400, MakeError("Current password is incorrect."));
                return;
            }
            if (string.IsNullOrWhiteSpace(newPwd) || newPwd.Length < 6)
            {
                WriteJson(res, 400, MakeError("New password must be at least 6 characters."));
                return;
            }

            lock (_store.SyncRoot)
            {
                string salt = AuthService.GenerateSalt();
                user.Salt = salt;
                user.PasswordHash = AuthService.HashPassword(newPwd, salt);
                _store.SaveD1();
            }
            WriteJson(res, 200, MakeMessage("Password updated successfully."));
        }

        private void HandleResetPassword(HttpListenerRequest req, HttpListenerResponse res)
        {
            Dictionary<string, object> body = ReadJsonBody(req);
            if (body == null) { WriteJson(res, 400, MakeError("Invalid JSON body.")); return; }

            string email = GetStr(body, "email").ToLowerInvariant();
            string dob = GetStr(body, "dateOfBirth");
            string newPwd = GetStr(body, "newPassword");

            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(dob) || string.IsNullOrWhiteSpace(newPwd))
            {
                WriteJson(res, 400, MakeError("Email, date of birth, and new password are required."));
                return;
            }
            if (newPwd.Length < 6)
            {
                WriteJson(res, 400, MakeError("New password must be at least 6 characters."));
                return;
            }

            lock (_store.SyncRoot)
            {
                UserRecord user = _store.Users.Find(delegate(UserRecord u)
                {
                    return string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase);
                });
                if (user == null || !string.Equals(user.DateOfBirth, dob.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    WriteJson(res, 400, MakeError("Verification failed: email and date of birth do not match."));
                    return;
                }

                string salt = AuthService.GenerateSalt();
                user.Salt = salt;
                user.PasswordHash = AuthService.HashPassword(newPwd, salt);
                _store.SaveD1();
            }
            WriteJson(res, 200, MakeMessage("Password has been reset. You can now sign in."));
        }

        // ==================== PROFILE HANDLERS ====================

        private void HandleUpdateProfile(HttpListenerRequest req, HttpListenerResponse res, UserRecord user)
        {
            Dictionary<string, object> body = ReadJsonBody(req);
            if (body == null) { WriteJson(res, 400, MakeError("Invalid JSON body.")); return; }

            lock (_store.SyncRoot)
            {
                if (body.ContainsKey("name") && !string.IsNullOrWhiteSpace(GetStr(body, "name")))
                {
                    user.Name = GetStr(body, "name").Trim();
                    // Keep review display names synced
                    for (int i = 0; i < _store.Reviews.Count; i++)
                    {
                        if (_store.Reviews[i].User_ID == user.User_ID)
                            _store.Reviews[i].UserName = user.Name;
                    }
                    _store.SaveD3();
                }
                if (body.ContainsKey("dateOfBirth") && !string.IsNullOrWhiteSpace(GetStr(body, "dateOfBirth")))
                {
                    user.DateOfBirth = GetStr(body, "dateOfBirth").Trim();
                }
                if (body.ContainsKey("preferredGenres"))
                {
                    user.PreferredGenres = GetStrList(body, "preferredGenres");
                }
                if (body.ContainsKey("preferredLanguages"))
                {
                    user.PreferredLanguages = GetStrList(body, "preferredLanguages");
                }
                if (body.ContainsKey("notificationPrefs"))
                {
                    Dictionary<string, object> np = body["notificationPrefs"] as Dictionary<string, object>;
                    if (np != null)
                    {
                        if (user.NotificationPrefs == null) user.NotificationPrefs = new NotificationPreferences();
                        if (np.ContainsKey("newMovieAlerts"))
                            user.NotificationPrefs.NewMovieAlerts = Convert.ToBoolean(np["newMovieAlerts"]);
                        if (np.ContainsKey("recommendationAlerts"))
                            user.NotificationPrefs.RecommendationAlerts = Convert.ToBoolean(np["recommendationAlerts"]);
                    }
                }
                _store.SaveD1();
            }

            RecommendationPipelineTrace trace;
            _recEngine.RefreshAndGetPersonalized(user.User_ID, out trace, true);
            WriteJson(res, 200, user.ToPublicDto());
        }

        // ==================== MOVIE & SEARCH HANDLERS ====================

        private void HandleSearchMovies(HttpListenerRequest req, HttpListenerResponse res)
        {
            string q = (req.QueryString["q"] ?? "").Trim();
            string genre = (req.QueryString["genre"] ?? "").Trim();
            string language = (req.QueryString["language"] ?? "").Trim();
            string yearStr = (req.QueryString["year"] ?? "").Trim();
            string minRatingStr = (req.QueryString["minRating"] ?? "").Trim();
            string sort = (req.QueryString["sort"] ?? "popular").Trim().ToLowerInvariant();

            int yearFilter = 0;
            if (!string.IsNullOrEmpty(yearStr)) int.TryParse(yearStr, out yearFilter);

            double minRatingFilter = 0;
            if (!string.IsNullOrEmpty(minRatingStr)) double.TryParse(minRatingStr, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out minRatingFilter);

            List<MovieRecord> results = new List<MovieRecord>();
            lock (_store.SyncRoot)
            {
                for (int i = 0; i < _store.Movies.Count; i++)
                {
                    MovieRecord m = _store.Movies[i];
                    if (!string.IsNullOrEmpty(q))
                    {
                        string ql = q.ToLowerInvariant();
                        bool matchText = (m.Name ?? "").ToLowerInvariant().Contains(ql) ||
                                         (m.Director ?? "").ToLowerInvariant().Contains(ql) ||
                                         (m.Cast ?? "").ToLowerInvariant().Contains(ql) ||
                                         (m.Description ?? "").ToLowerInvariant().Contains(ql);
                        if (!matchText) continue;
                    }
                    if (!string.IsNullOrEmpty(genre) && !string.Equals(m.Genre, genre, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrEmpty(language) && !string.Equals(m.Language, language, StringComparison.OrdinalIgnoreCase)) continue;
                    if (yearFilter > 0 && m.Year != yearFilter) continue;
                    if (minRatingFilter > 0 && m.Rating < minRatingFilter) continue;
                    results.Add(m);
                }
            }

            if (sort == "rating")
            {
                results.Sort(delegate(MovieRecord a, MovieRecord b) { return b.Rating.CompareTo(a.Rating); });
            }
            else if (sort == "year")
            {
                results.Sort(delegate(MovieRecord a, MovieRecord b) { return b.Year.CompareTo(a.Year); });
            }
            else if (sort == "name")
            {
                results.Sort(delegate(MovieRecord a, MovieRecord b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            }
            else
            {
                results.Sort(delegate(MovieRecord a, MovieRecord b)
                {
                    double sa = a.Rating * 15 + a.WatchCount;
                    double sb = b.Rating * 15 + b.WatchCount;
                    return sb.CompareTo(sa);
                });
            }

            // Record search history for authenticated users when filters/queries are active (5.1 & 11.1)
            UserRecord maybeUser = TryGetUser(req);
            if (maybeUser != null && (!string.IsNullOrEmpty(q) || !string.IsNullOrEmpty(genre) || !string.IsNullOrEmpty(language) || yearFilter > 0 || minRatingFilter > 0))
            {
                lock (_store.SyncRoot)
                {
                    _store.Behavior.SearchHistory.Add(new SearchHistoryItem
                    {
                        User_ID = maybeUser.User_ID,
                        Name = q,
                        Genre = genre,
                        Language = language,
                        Year = yearFilter,
                        MinRating = minRatingFilter,
                        SearchedAt = DataStore.NowIso()
                    });
                    if (_store.Behavior.SearchHistory.Count > 500)
                    {
                        _store.Behavior.SearchHistory.RemoveRange(0, _store.Behavior.SearchHistory.Count - 500);
                    }
                    _store.SaveD4();
                }
            }

            WriteJson(res, 200, results);
        }

        private void HandleMovieMetadata(HttpListenerResponse res)
        {
            List<string> genres = new List<string>(new string[] { "Action", "Comedy", "Drama", "Horror", "Romance", "Thriller", "Sci-Fi" });
            List<string> languages = new List<string>();
            List<int> years = new List<int>();

            lock (_store.SyncRoot)
            {
                for (int i = 0; i < _store.Movies.Count; i++)
                {
                    MovieRecord m = _store.Movies[i];
                    if (!string.IsNullOrWhiteSpace(m.Genre) && !genres.Contains(m.Genre)) genres.Add(m.Genre);
                    if (!string.IsNullOrWhiteSpace(m.Language) && !languages.Contains(m.Language)) languages.Add(m.Language);
                    if (m.Year > 0 && !years.Contains(m.Year)) years.Add(m.Year);
                }
            }
            languages.Sort();
            years.Sort();
            years.Reverse();

            Dictionary<string, object> meta = new Dictionary<string, object>();
            meta["genres"] = genres;
            meta["languages"] = languages;
            meta["years"] = years;
            WriteJson(res, 200, meta);
        }

        private void HandleGetMovieDetails(HttpListenerRequest req, HttpListenerResponse res, string movieId)
        {
            MovieRecord movie;
            List<ReviewRecord> reviews;
            UserRecord user = TryGetUser(req);
            bool inWatchlist = false;
            bool watched = false;
            int likeValue = 0;
            ReviewRecord myReview = null;

            lock (_store.SyncRoot)
            {
                movie = _store.Movies.Find(delegate(MovieRecord m) { return m.Movie_ID == movieId; });
                if (movie == null)
                {
                    WriteJson(res, 404, MakeError("Movie not found."));
                    return;
                }

                reviews = _store.Reviews.FindAll(delegate(ReviewRecord r) { return r.Movie_ID == movieId; });
                reviews.Sort(delegate(ReviewRecord a, ReviewRecord b) { return string.Compare(b.UpdatedAt, a.UpdatedAt, StringComparison.Ordinal); });

                if (user != null)
                {
                    inWatchlist = _store.Behavior.Watchlist.Exists(delegate(WatchlistItem w)
                    {
                        return w.User_ID == user.User_ID && w.Movie_ID == movieId;
                    });
                    watched = _store.Behavior.ViewingHistory.Exists(delegate(ViewingHistoryItem h)
                    {
                        return h.User_ID == user.User_ID && h.Movie_ID == movieId;
                    });
                    MovieLikeItem like = _store.Behavior.Likes.Find(delegate(MovieLikeItem l)
                    {
                        return l.User_ID == user.User_ID && l.Movie_ID == movieId;
                    });
                    if (like != null) likeValue = like.Value;

                    myReview = reviews.Find(delegate(ReviewRecord r) { return r.User_ID == user.User_ID; });
                }
            }

            List<RecommendationItem> similar = _recEngine.GetSimilarMovies(movieId, 6);

            Dictionary<string, object> resp = new Dictionary<string, object>();
            resp["movie"] = movie;
            resp["reviews"] = reviews;
            resp["similar"] = similar;
            resp["inWatchlist"] = inWatchlist;
            resp["watched"] = watched;
            resp["likeValue"] = likeValue;
            resp["myReview"] = myReview;
            WriteJson(res, 200, resp);
        }

        // ==================== RATING & REVIEW HANDLERS ====================

        private void HandleGetMovieReviews(HttpListenerResponse res, string movieId)
        {
            lock (_store.SyncRoot)
            {
                List<ReviewRecord> reviews = _store.Reviews.FindAll(delegate(ReviewRecord r) { return r.Movie_ID == movieId; });
                reviews.Sort(delegate(ReviewRecord a, ReviewRecord b) { return string.Compare(b.UpdatedAt, a.UpdatedAt, StringComparison.Ordinal); });
                WriteJson(res, 200, reviews);
            }
        }

        private void HandleAddReview(HttpListenerRequest req, HttpListenerResponse res, UserRecord user, string movieId)
        {
            Dictionary<string, object> body = ReadJsonBody(req);
            if (body == null) { WriteJson(res, 400, MakeError("Invalid JSON body.")); return; }

            int rating = GetInt(body, "rating", 0);
            string reviewText = GetStr(body, "review").Trim();
            bool markWatched = body.ContainsKey("markWatched") && Convert.ToBoolean(body["markWatched"]);

            if (rating < 1 || rating > 5)
            {
                WriteJson(res, 400, MakeError("Rating must be between 1 and 5 stars."));
                return;
            }

            ReviewRecord saved;
            lock (_store.SyncRoot)
            {
                MovieRecord movie = _store.Movies.Find(delegate(MovieRecord m) { return m.Movie_ID == movieId; });
                if (movie == null) { WriteJson(res, 404, MakeError("Movie not found.")); return; }

                bool hasWatched = _store.Behavior.ViewingHistory.Exists(delegate(ViewingHistoryItem h)
                {
                    return h.User_ID == user.User_ID && h.Movie_ID == movieId;
                });

                // Requirement 6.2: Users shall be able to write reviews for movies they have watched.
                if (!string.IsNullOrWhiteSpace(reviewText) && !hasWatched)
                {
                    if (markWatched)
                    {
                        _store.Behavior.ViewingHistory.Add(new ViewingHistoryItem
                        {
                            History_ID = _store.NextId("HIS"),
                            User_ID = user.User_ID,
                            Movie_ID = movieId,
                            Date = DataStore.NowIso()
                        });
                        movie.WatchCount += 1;
                        _store.SaveD4();
                    }
                    else
                    {
                        WriteJson(res, 400, MakeError("Please watch or mark this movie as watched before writing a review."));
                        return;
                    }
                }

                saved = _store.Reviews.Find(delegate(ReviewRecord r)
                {
                    return r.User_ID == user.User_ID && r.Movie_ID == movieId;
                });

                if (saved != null)
                {
                    saved.Rating = rating;
                    saved.Review = reviewText;
                    saved.UpdatedAt = DataStore.NowIso();
                }
                else
                {
                    saved = new ReviewRecord();
                    saved.Review_ID = _store.NextId("REV");
                    saved.User_ID = user.User_ID;
                    saved.UserName = user.Name;
                    saved.Movie_ID = movie.Movie_ID;
                    saved.MovieName = movie.Name;
                    saved.Rating = rating;
                    saved.Review = reviewText;
                    saved.Reported = false;
                    saved.ReportReason = "";
                    saved.CreatedAt = DataStore.NowIso();
                    saved.UpdatedAt = saved.CreatedAt;
                    _store.Reviews.Add(saved);
                }

                _store.RecalculateMovieRating(movieId);
                _store.SaveD2();
                _store.SaveD3();
            }

            RecommendationPipelineTrace trace;
            _recEngine.RefreshAndGetPersonalized(user.User_ID, out trace, true);
            WriteJson(res, 201, saved);
        }

        private void HandleEditReview(HttpListenerRequest req, HttpListenerResponse res, UserRecord user, string reviewId)
        {
            Dictionary<string, object> body = ReadJsonBody(req);
            if (body == null) { WriteJson(res, 400, MakeError("Invalid JSON body.")); return; }

            int rating = GetInt(body, "rating", 0);
            string reviewText = GetStr(body, "review").Trim();
            if (rating < 1 || rating > 5)
            {
                WriteJson(res, 400, MakeError("Rating must be between 1 and 5 stars."));
                return;
            }

            ReviewRecord target;
            lock (_store.SyncRoot)
            {
                target = _store.Reviews.Find(delegate(ReviewRecord r) { return r.Review_ID == reviewId; });
                if (target == null) { WriteJson(res, 404, MakeError("Review not found.")); return; }
                if (target.User_ID != user.User_ID) { WriteJson(res, 403, MakeError("You can only edit your own review.")); return; }

                target.Rating = rating;
                target.Review = reviewText;
                target.UpdatedAt = DataStore.NowIso();
                _store.RecalculateMovieRating(target.Movie_ID);
                _store.SaveD2();
                _store.SaveD3();
            }

            RecommendationPipelineTrace trace;
            _recEngine.RefreshAndGetPersonalized(user.User_ID, out trace, true);
            WriteJson(res, 200, target);
        }

        private void HandleDeleteOwnReview(HttpListenerResponse res, UserRecord user, string reviewId)
        {
            string movieId;
            lock (_store.SyncRoot)
            {
                ReviewRecord target = _store.Reviews.Find(delegate(ReviewRecord r) { return r.Review_ID == reviewId; });
                if (target == null) { WriteJson(res, 404, MakeError("Review not found.")); return; }
                if (target.User_ID != user.User_ID) { WriteJson(res, 403, MakeError("You can only delete your own review.")); return; }

                movieId = target.Movie_ID;
                _store.Reviews.Remove(target);
                _store.RecalculateMovieRating(movieId);
                _store.SaveD2();
                _store.SaveD3();
            }

            RecommendationPipelineTrace trace;
            _recEngine.RefreshAndGetPersonalized(user.User_ID, out trace, false);
            WriteJson(res, 200, MakeMessage("Review deleted."));
        }

        private void HandleReportReview(HttpListenerRequest req, HttpListenerResponse res, string reviewId)
        {
            Dictionary<string, object> body = ReadJsonBody(req);
            string reason = body != null ? GetStr(body, "reason") : "Inappropriate content";
            if (string.IsNullOrWhiteSpace(reason)) reason = "Inappropriate content";

            lock (_store.SyncRoot)
            {
                ReviewRecord target = _store.Reviews.Find(delegate(ReviewRecord r) { return r.Review_ID == reviewId; });
                if (target == null) { WriteJson(res, 404, MakeError("Review not found.")); return; }
                target.Reported = true;
                target.ReportReason = reason.Trim();
                _store.SaveD3();
            }
            WriteJson(res, 200, MakeMessage("Review reported for administrator review."));
        }

        private void HandleLikeMovie(HttpListenerRequest req, HttpListenerResponse res, UserRecord user, string movieId)
        {
            Dictionary<string, object> body = ReadJsonBody(req);
            if (body == null) { WriteJson(res, 400, MakeError("Invalid JSON body.")); return; }
            int val = GetInt(body, "value", 0); // 1, -1, or 0

            lock (_store.SyncRoot)
            {
                MovieRecord movie = _store.Movies.Find(delegate(MovieRecord m) { return m.Movie_ID == movieId; });
                if (movie == null) { WriteJson(res, 404, MakeError("Movie not found.")); return; }

                MovieLikeItem existing = _store.Behavior.Likes.Find(delegate(MovieLikeItem l)
                {
                    return l.User_ID == user.User_ID && l.Movie_ID == movieId;
                });
                if (val == 0)
                {
                    if (existing != null) _store.Behavior.Likes.Remove(existing);
                }
                else
                {
                    int normalized = val > 0 ? 1 : -1;
                    if (existing != null)
                    {
                        existing.Value = normalized;
                        existing.UpdatedAt = DataStore.NowIso();
                    }
                    else
                    {
                        _store.Behavior.Likes.Add(new MovieLikeItem
                        {
                            User_ID = user.User_ID,
                            Movie_ID = movieId,
                            Value = normalized,
                            UpdatedAt = DataStore.NowIso()
                        });
                    }
                }
                _store.SaveD4();
            }

            RecommendationPipelineTrace trace;
            _recEngine.RefreshAndGetPersonalized(user.User_ID, out trace, true);
            Dictionary<string, object> resp = new Dictionary<string, object>();
            resp["likeValue"] = val;
            WriteJson(res, 200, resp);
        }

        // ==================== WATCHLIST HANDLERS ====================

        private void HandleGetWatchlist(HttpListenerResponse res, UserRecord user)
        {
            List<Dictionary<string, object>> items = new List<Dictionary<string, object>>();
            HashSet<string> wlIds = new HashSet<string>();

            lock (_store.SyncRoot)
            {
                List<WatchlistItem> raw = _store.Behavior.Watchlist.FindAll(delegate(WatchlistItem w) { return w.User_ID == user.User_ID; });
                raw.Sort(delegate(WatchlistItem a, WatchlistItem b) { return string.Compare(b.AddedAt, a.AddedAt, StringComparison.Ordinal); });

                for (int i = 0; i < raw.Count; i++)
                {
                    WatchlistItem w = raw[i];
                    MovieRecord m = _store.Movies.Find(delegate(MovieRecord mv) { return mv.Movie_ID == w.Movie_ID; });
                    if (m == null) continue;
                    wlIds.Add(m.Movie_ID);
                    Dictionary<string, object> entry = new Dictionary<string, object>();
                    entry["status"] = w.Status;
                    entry["addedAt"] = w.AddedAt;
                    entry["movie"] = m;
                    items.Add(entry);
                }
            }

            List<RecommendationItem> recs = _recEngine.GetSeededRecommendationsFromSet(user.User_ID, wlIds, "your watchlist");
            Dictionary<string, object> resp = new Dictionary<string, object>();
            resp["items"] = items;
            resp["recommendations"] = recs;
            WriteJson(res, 200, resp);
        }

        private void HandleAddWatchlist(HttpListenerRequest req, HttpListenerResponse res, UserRecord user)
        {
            Dictionary<string, object> body = ReadJsonBody(req);
            if (body == null) { WriteJson(res, 400, MakeError("Invalid JSON body.")); return; }
            string movieId = GetStr(body, "movieId");
            string status = GetStr(body, "status");
            if (string.IsNullOrWhiteSpace(status)) status = "Plan to Watch";

            lock (_store.SyncRoot)
            {
                MovieRecord movie = _store.Movies.Find(delegate(MovieRecord m) { return m.Movie_ID == movieId; });
                if (movie == null) { WriteJson(res, 404, MakeError("Movie not found.")); return; }

                WatchlistItem existing = _store.Behavior.Watchlist.Find(delegate(WatchlistItem w)
                {
                    return w.User_ID == user.User_ID && w.Movie_ID == movieId;
                });
                if (existing == null)
                {
                    _store.Behavior.Watchlist.Add(new WatchlistItem
                    {
                        User_ID = user.User_ID,
                        Movie_ID = movieId,
                        Status = status,
                        AddedAt = DataStore.NowIso()
                    });
                    _store.SaveD4();
                }
            }

            RecommendationPipelineTrace trace;
            _recEngine.RefreshAndGetPersonalized(user.User_ID, out trace, false);
            WriteJson(res, 201, MakeMessage("Added to watchlist."));
        }

        private void HandleRemoveWatchlist(HttpListenerResponse res, UserRecord user, string movieId)
        {
            lock (_store.SyncRoot)
            {
                int removed = _store.Behavior.Watchlist.RemoveAll(delegate(WatchlistItem w)
                {
                    return w.User_ID == user.User_ID && w.Movie_ID == movieId;
                });
                if (removed > 0) _store.SaveD4();
            }
            RecommendationPipelineTrace trace;
            _recEngine.RefreshAndGetPersonalized(user.User_ID, out trace, false);
            WriteJson(res, 200, MakeMessage("Removed from watchlist."));
        }

        // ==================== VIEWING HISTORY HANDLERS ====================

        private void HandleGetHistory(HttpListenerResponse res, UserRecord user)
        {
            List<Dictionary<string, object>> items = new List<Dictionary<string, object>>();
            HashSet<string> histIds = new HashSet<string>();

            lock (_store.SyncRoot)
            {
                List<ViewingHistoryItem> raw = _store.Behavior.ViewingHistory.FindAll(delegate(ViewingHistoryItem h) { return h.User_ID == user.User_ID; });
                raw.Sort(delegate(ViewingHistoryItem a, ViewingHistoryItem b) { return string.Compare(b.Date, a.Date, StringComparison.Ordinal); });

                for (int i = 0; i < raw.Count; i++)
                {
                    ViewingHistoryItem h = raw[i];
                    MovieRecord m = _store.Movies.Find(delegate(MovieRecord mv) { return mv.Movie_ID == h.Movie_ID; });
                    if (m == null) continue;
                    histIds.Add(m.Movie_ID);
                    Dictionary<string, object> entry = new Dictionary<string, object>();
                    entry["historyId"] = h.History_ID;
                    entry["watchedAt"] = h.Date;
                    entry["movie"] = m;
                    items.Add(entry);
                }
            }

            List<RecommendationItem> recs = _recEngine.GetSeededRecommendationsFromSet(user.User_ID, histIds, "your viewing history");
            Dictionary<string, object> resp = new Dictionary<string, object>();
            resp["items"] = items;
            resp["recommendations"] = recs;
            WriteJson(res, 200, resp);
        }

        private void HandleRecordHistory(HttpListenerRequest req, HttpListenerResponse res, UserRecord user)
        {
            Dictionary<string, object> body = ReadJsonBody(req);
            if (body == null) { WriteJson(res, 400, MakeError("Invalid JSON body.")); return; }
            string movieId = GetStr(body, "movieId");

            lock (_store.SyncRoot)
            {
                MovieRecord movie = _store.Movies.Find(delegate(MovieRecord m) { return m.Movie_ID == movieId; });
                if (movie == null) { WriteJson(res, 404, MakeError("Movie not found.")); return; }

                // Update existing entry timestamp or insert a new entry
                ViewingHistoryItem existing = _store.Behavior.ViewingHistory.Find(delegate(ViewingHistoryItem h)
                {
                    return h.User_ID == user.User_ID && h.Movie_ID == movieId;
                });
                if (existing != null)
                {
                    existing.Date = DataStore.NowIso();
                }
                else
                {
                    _store.Behavior.ViewingHistory.Add(new ViewingHistoryItem
                    {
                        History_ID = _store.NextId("HIS"),
                        User_ID = user.User_ID,
                        Movie_ID = movieId,
                        Date = DataStore.NowIso()
                    });
                }

                movie.WatchCount += 1;
                _store.SaveD2();
                _store.SaveD4();
            }

            RecommendationPipelineTrace trace;
            _recEngine.RefreshAndGetPersonalized(user.User_ID, out trace, true);
            WriteJson(res, 201, MakeMessage("Viewing history recorded."));
        }

        private void HandleClearHistory(HttpListenerResponse res, UserRecord user, string movieIdOrNull)
        {
            lock (_store.SyncRoot)
            {
                if (string.IsNullOrWhiteSpace(movieIdOrNull))
                {
                    _store.Behavior.ViewingHistory.RemoveAll(delegate(ViewingHistoryItem h) { return h.User_ID == user.User_ID; });
                }
                else
                {
                    _store.Behavior.ViewingHistory.RemoveAll(delegate(ViewingHistoryItem h)
                    {
                        return h.User_ID == user.User_ID && (h.Movie_ID == movieIdOrNull || h.History_ID == movieIdOrNull);
                    });
                }
                _store.SaveD4();
            }

            RecommendationPipelineTrace trace;
            _recEngine.RefreshAndGetPersonalized(user.User_ID, out trace, false);
            WriteJson(res, 200, MakeMessage("Viewing history updated."));
        }

        // ==================== NOTIFICATION HANDLERS ====================

        private void HandleGetNotifications(HttpListenerResponse res, UserRecord user)
        {
            lock (_store.SyncRoot)
            {
                List<NotificationRecord> list = _store.RecStore.Notifications.FindAll(
                    delegate(NotificationRecord n) { return n.User_ID == user.User_ID; });
                list.Sort(delegate(NotificationRecord a, NotificationRecord b) { return string.Compare(b.CreatedAt, a.CreatedAt, StringComparison.Ordinal); });

                int unread = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    if (!list[i].Read) unread++;
                }

                Dictionary<string, object> resp = new Dictionary<string, object>();
                resp["items"] = list;
                resp["unreadCount"] = unread;
                WriteJson(res, 200, resp);
            }
        }

        private void HandleMarkNotificationRead(HttpListenerResponse res, UserRecord user, string notifId)
        {
            lock (_store.SyncRoot)
            {
                NotificationRecord n = _store.RecStore.Notifications.Find(delegate(NotificationRecord item)
                {
                    return item.Notif_ID == notifId && item.User_ID == user.User_ID;
                });
                if (n == null) { WriteJson(res, 404, MakeError("Notification not found.")); return; }
                n.Read = true;
                _store.SaveD5();
            }
            WriteJson(res, 200, MakeMessage("Notification marked as read."));
        }

        private void HandleMarkAllNotificationsRead(HttpListenerResponse res, UserRecord user)
        {
            lock (_store.SyncRoot)
            {
                for (int i = 0; i < _store.RecStore.Notifications.Count; i++)
                {
                    if (_store.RecStore.Notifications[i].User_ID == user.User_ID)
                        _store.RecStore.Notifications[i].Read = true;
                }
                _store.SaveD5();
            }
            WriteJson(res, 200, MakeMessage("All notifications marked as read."));
        }

        private void HandleDeleteNotification(HttpListenerResponse res, UserRecord user, string notifId)
        {
            lock (_store.SyncRoot)
            {
                _store.RecStore.Notifications.RemoveAll(delegate(NotificationRecord n)
                {
                    return n.Notif_ID == notifId && n.User_ID == user.User_ID;
                });
                _store.SaveD5();
            }
            WriteJson(res, 200, MakeMessage("Notification deleted."));
        }

        // ==================== ADMIN HANDLERS ====================

        private void HandleAdminAddMovie(HttpListenerRequest req, HttpListenerResponse res)
        {
            Dictionary<string, object> body = ReadJsonBody(req);
            if (body == null) { WriteJson(res, 400, MakeError("Invalid JSON body.")); return; }

            string name = GetStr(body, "name").Trim();
            string genre = GetStr(body, "genre").Trim();
            string lang = GetStr(body, "language").Trim();
            int year = GetInt(body, "year", 2025);
            string director = GetStr(body, "director").Trim();
            string cast = GetStr(body, "cast").Trim();
            string desc = GetStr(body, "description").Trim();
            double baseRating = GetDouble(body, "rating", 4.0);
            int duration = GetInt(body, "durationMinutes", 120);
            string accent = GetStr(body, "accentColor");
            if (string.IsNullOrWhiteSpace(accent)) accent = "#38bdf8";

            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(genre) || string.IsNullOrEmpty(lang))
            {
                WriteJson(res, 400, MakeError("Movie name, genre, and language are required."));
                return;
            }
            if (baseRating < 1.0) baseRating = 1.0;
            if (baseRating > 5.0) baseRating = 5.0;

            MovieRecord movie = new MovieRecord();
            lock (_store.SyncRoot)
            {
                movie.Movie_ID = _store.NextId("MOV");
                movie.Name = name;
                movie.Genre = genre;
                movie.Language = lang;
                movie.Year = year;
                movie.Director = string.IsNullOrEmpty(director) ? "Unknown" : director;
                movie.Cast = string.IsNullOrEmpty(cast) ? "Ensemble Cast" : cast;
                movie.Description = string.IsNullOrEmpty(desc) ? "Newly added feature film." : desc;
                movie.BaseRating = Math.Round(baseRating, 1);
                movie.Rating = movie.BaseRating;
                movie.RatingCount = 0;
                movie.WatchCount = 0;
                movie.AccentColor = accent;
                movie.DurationMinutes = duration > 0 ? duration : 120;
                movie.CreatedAt = DataStore.NowIso();

                _store.Movies.Add(movie);
                _store.SaveD2();
            }

            // Requirement 9.1: Notify matching users about newly added movie
            int notifiedCount = _recEngine.NotifyUsersForNewMovie(movie);

            Dictionary<string, object> resp = new Dictionary<string, object>();
            resp["movie"] = movie;
            resp["notifiedUsers"] = notifiedCount;
            WriteJson(res, 201, resp);
        }

        private void HandleAdminUpdateMovie(HttpListenerRequest req, HttpListenerResponse res, string movieId)
        {
            Dictionary<string, object> body = ReadJsonBody(req);
            if (body == null) { WriteJson(res, 400, MakeError("Invalid JSON body.")); return; }

            MovieRecord movie;
            lock (_store.SyncRoot)
            {
                movie = _store.Movies.Find(delegate(MovieRecord m) { return m.Movie_ID == movieId; });
                if (movie == null) { WriteJson(res, 404, MakeError("Movie not found.")); return; }

                if (body.ContainsKey("name") && !string.IsNullOrWhiteSpace(GetStr(body, "name")))
                    movie.Name = GetStr(body, "name").Trim();
                if (body.ContainsKey("genre") && !string.IsNullOrWhiteSpace(GetStr(body, "genre")))
                    movie.Genre = GetStr(body, "genre").Trim();
                if (body.ContainsKey("language") && !string.IsNullOrWhiteSpace(GetStr(body, "language")))
                    movie.Language = GetStr(body, "language").Trim();
                if (body.ContainsKey("year"))
                    movie.Year = GetInt(body, "year", movie.Year);
                if (body.ContainsKey("director"))
                    movie.Director = GetStr(body, "director").Trim();
                if (body.ContainsKey("cast"))
                    movie.Cast = GetStr(body, "cast").Trim();
                if (body.ContainsKey("description"))
                    movie.Description = GetStr(body, "description").Trim();
                if (body.ContainsKey("durationMinutes"))
                    movie.DurationMinutes = GetInt(body, "durationMinutes", movie.DurationMinutes);
                if (body.ContainsKey("accentColor") && !string.IsNullOrWhiteSpace(GetStr(body, "accentColor")))
                    movie.AccentColor = GetStr(body, "accentColor").Trim();
                if (body.ContainsKey("rating"))
                {
                    double r = GetDouble(body, "rating", movie.BaseRating);
                    if (r >= 1.0 && r <= 5.0) movie.BaseRating = Math.Round(r, 1);
                }

                // Update cached movie title on reviews
                for (int i = 0; i < _store.Reviews.Count; i++)
                {
                    if (_store.Reviews[i].Movie_ID == movieId)
                        _store.Reviews[i].MovieName = movie.Name;
                }

                _store.RecalculateMovieRating(movieId);
                _store.SaveD2();
                _store.SaveD3();
            }
            WriteJson(res, 200, movie);
        }

        private void HandleAdminDeleteMovie(HttpListenerResponse res, string movieId)
        {
            lock (_store.SyncRoot)
            {
                MovieRecord movie = _store.Movies.Find(delegate(MovieRecord m) { return m.Movie_ID == movieId; });
                if (movie == null) { WriteJson(res, 404, MakeError("Movie not found.")); return; }

                _store.Movies.Remove(movie);
                _store.Reviews.RemoveAll(delegate(ReviewRecord r) { return r.Movie_ID == movieId; });
                _store.Behavior.Watchlist.RemoveAll(delegate(WatchlistItem w) { return w.Movie_ID == movieId; });
                _store.Behavior.ViewingHistory.RemoveAll(delegate(ViewingHistoryItem h) { return h.Movie_ID == movieId; });
                _store.Behavior.Likes.RemoveAll(delegate(MovieLikeItem l) { return l.Movie_ID == movieId; });
                _store.RecStore.Notifications.RemoveAll(delegate(NotificationRecord n) { return n.Movie_ID == movieId; });

                _store.SaveAll();
            }
            WriteJson(res, 200, MakeMessage("Movie and associated records deleted."));
        }

        private void HandleAdminGetUsers(HttpListenerResponse res)
        {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            lock (_store.SyncRoot)
            {
                for (int i = 0; i < _store.Users.Count; i++)
                {
                    UserRecord u = _store.Users[i];
                    int watches = _store.Behavior.ViewingHistory.FindAll(delegate(ViewingHistoryItem h) { return h.User_ID == u.User_ID; }).Count;
                    int reviews = _store.Reviews.FindAll(delegate(ReviewRecord r) { return r.User_ID == u.User_ID; }).Count;
                    int watchlist = _store.Behavior.Watchlist.FindAll(delegate(WatchlistItem w) { return w.User_ID == u.User_ID; }).Count;

                    Dictionary<string, object> row = new Dictionary<string, object>();
                    row["user"] = u.ToPublicDto();
                    row["watchCount"] = watches;
                    row["reviewCount"] = reviews;
                    row["watchlistCount"] = watchlist;
                    list.Add(row);
                }
            }
            WriteJson(res, 200, list);
        }

        private void HandleAdminUpdateUser(HttpListenerRequest req, HttpListenerResponse res, UserRecord admin, string targetUserId)
        {
            Dictionary<string, object> body = ReadJsonBody(req);
            if (body == null) { WriteJson(res, 400, MakeError("Invalid JSON body.")); return; }

            UserRecord target;
            lock (_store.SyncRoot)
            {
                target = _store.Users.Find(delegate(UserRecord u) { return u.User_ID == targetUserId; });
                if (target == null) { WriteJson(res, 404, MakeError("User not found.")); return; }

                if (body.ContainsKey("active"))
                {
                    bool nextActive = Convert.ToBoolean(body["active"]);
                    if (target.User_ID == admin.User_ID && !nextActive)
                    {
                        WriteJson(res, 400, MakeError("You cannot suspend your own administrator account."));
                        return;
                    }
                    target.Active = nextActive;
                    if (!nextActive) _auth.InvalidateUserSessions(target.User_ID);
                }
                if (body.ContainsKey("role"))
                {
                    string role = GetStr(body, "role");
                    if (role == "User" || role == "Admin")
                    {
                        if (target.User_ID == admin.User_ID && role != "Admin")
                        {
                            WriteJson(res, 400, MakeError("You cannot demote your own administrator account."));
                            return;
                        }
                        target.Role = role;
                    }
                }
                _store.SaveD1();
            }
            WriteJson(res, 200, target.ToPublicDto());
        }

        private void HandleAdminDeleteUser(HttpListenerResponse res, UserRecord admin, string targetUserId)
        {
            if (targetUserId == admin.User_ID)
            {
                WriteJson(res, 400, MakeError("Cannot delete currently logged-in administrator."));
                return;
            }
            lock (_store.SyncRoot)
            {
                UserRecord target = _store.Users.Find(delegate(UserRecord u) { return u.User_ID == targetUserId; });
                if (target == null) { WriteJson(res, 404, MakeError("User not found.")); return; }

                _auth.InvalidateUserSessions(targetUserId);
                _store.Users.Remove(target);

                List<string> affectedMovies = new List<string>();
                for (int i = 0; i < _store.Reviews.Count; i++)
                {
                    if (_store.Reviews[i].User_ID == targetUserId && !affectedMovies.Contains(_store.Reviews[i].Movie_ID))
                        affectedMovies.Add(_store.Reviews[i].Movie_ID);
                }

                _store.Reviews.RemoveAll(delegate(ReviewRecord r) { return r.User_ID == targetUserId; });
                _store.Behavior.Watchlist.RemoveAll(delegate(WatchlistItem w) { return w.User_ID == targetUserId; });
                _store.Behavior.ViewingHistory.RemoveAll(delegate(ViewingHistoryItem h) { return h.User_ID == targetUserId; });
                _store.Behavior.SearchHistory.RemoveAll(delegate(SearchHistoryItem s) { return s.User_ID == targetUserId; });
                _store.Behavior.Likes.RemoveAll(delegate(MovieLikeItem l) { return l.User_ID == targetUserId; });
                _store.RecStore.Recommendations.RemoveAll(delegate(UserRecommendationSnapshot rec) { return rec.User_ID == targetUserId; });
                _store.RecStore.Notifications.RemoveAll(delegate(NotificationRecord n) { return n.User_ID == targetUserId; });

                for (int i = 0; i < affectedMovies.Count; i++) _store.RecalculateMovieRating(affectedMovies[i]);
                _store.SaveAll();
            }
            WriteJson(res, 200, MakeMessage("User account deleted."));
        }

        private void HandleAdminGetReviews(HttpListenerRequest req, HttpListenerResponse res)
        {
            bool reportedOnly = string.Equals(req.QueryString["reported"], "true", StringComparison.OrdinalIgnoreCase);
            lock (_store.SyncRoot)
            {
                List<ReviewRecord> list = reportedOnly
                    ? _store.Reviews.FindAll(delegate(ReviewRecord r) { return r.Reported; })
                    : new List<ReviewRecord>(_store.Reviews);

                list.Sort(delegate(ReviewRecord a, ReviewRecord b)
                {
                    if (a.Reported != b.Reported) return b.Reported.CompareTo(a.Reported);
                    return string.Compare(b.UpdatedAt, a.UpdatedAt, StringComparison.Ordinal);
                });
                WriteJson(res, 200, list);
            }
        }

        private void HandleAdminDeleteReview(HttpListenerResponse res, string reviewId)
        {
            lock (_store.SyncRoot)
            {
                ReviewRecord target = _store.Reviews.Find(delegate(ReviewRecord r) { return r.Review_ID == reviewId; });
                if (target == null) { WriteJson(res, 404, MakeError("Review not found.")); return; }
                string movieId = target.Movie_ID;
                _store.Reviews.Remove(target);
                _store.RecalculateMovieRating(movieId);
                _store.SaveD2();
                _store.SaveD3();
            }
            WriteJson(res, 200, MakeMessage("Review removed by administrator."));
        }

        private void HandleAdminDismissReviewReport(HttpListenerResponse res, string reviewId)
        {
            lock (_store.SyncRoot)
            {
                ReviewRecord target = _store.Reviews.Find(delegate(ReviewRecord r) { return r.Review_ID == reviewId; });
                if (target == null) { WriteJson(res, 404, MakeError("Review not found.")); return; }
                target.Reported = false;
                target.ReportReason = "";
                _store.SaveD3();
            }
            WriteJson(res, 200, MakeMessage("Review report dismissed."));
        }

        // Requirement 10.5: Generate Reports
        private void HandleAdminReports(HttpListenerResponse res)
        {
            lock (_store.SyncRoot)
            {
                // 1. Most watched movies
                List<MovieRecord> mostWatched = new List<MovieRecord>(_store.Movies);
                mostWatched.Sort(delegate(MovieRecord a, MovieRecord b) { return b.WatchCount.CompareTo(a.WatchCount); });
                if (mostWatched.Count > 8) mostWatched = mostWatched.GetRange(0, 8);

                // 2. Highest-rated movies
                List<MovieRecord> highestRated = new List<MovieRecord>(_store.Movies);
                highestRated.Sort(delegate(MovieRecord a, MovieRecord b)
                {
                    int c = b.Rating.CompareTo(a.Rating);
                    return c != 0 ? c : b.RatingCount.CompareTo(a.RatingCount);
                });
                if (highestRated.Count > 8) highestRated = highestRated.GetRange(0, 8);

                // 3. Most popular genres
                Dictionary<string, int> genreMovieCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, int> genreWatchCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, int> genrePrefCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < _store.Movies.Count; i++)
                {
                    MovieRecord m = _store.Movies[i];
                    int mc; genreMovieCounts.TryGetValue(m.Genre, out mc); genreMovieCounts[m.Genre] = mc + 1;
                    int wc; genreWatchCounts.TryGetValue(m.Genre, out wc); genreWatchCounts[m.Genre] = wc + m.WatchCount;
                }
                for (int i = 0; i < _store.Users.Count; i++)
                {
                    List<string> pg = _store.Users[i].PreferredGenres ?? new List<string>();
                    for (int g = 0; g < pg.Count; g++)
                    {
                        int pc; genrePrefCounts.TryGetValue(pg[g], out pc); genrePrefCounts[pg[g]] = pc + 1;
                    }
                }

                List<Dictionary<string, object>> popularGenres = new List<Dictionary<string, object>>();
                foreach (KeyValuePair<string, int> kv in genreMovieCounts)
                {
                    int wc; genreWatchCounts.TryGetValue(kv.Key, out wc);
                    int pc; genrePrefCounts.TryGetValue(kv.Key, out pc);
                    Dictionary<string, object> row = new Dictionary<string, object>();
                    row["genre"] = kv.Key;
                    row["movieCount"] = kv.Value;
                    row["totalWatches"] = wc;
                    row["userPreferenceCount"] = pc;
                    row["popularityScore"] = wc + pc * 10;
                    popularGenres.Add(row);
                }
                popularGenres.Sort(delegate(Dictionary<string, object> a, Dictionary<string, object> b)
                {
                    return Convert.ToInt32(b["popularityScore"]).CompareTo(Convert.ToInt32(a["popularityScore"]));
                });

                // 4. Number of registered users
                int totalUsers = _store.Users.Count;
                int activeUsers = _store.Users.FindAll(delegate(UserRecord u) { return u.Active; }).Count;
                int adminCount = _store.Users.FindAll(delegate(UserRecord u) { return u.Role == "Admin"; }).Count;

                // 5. User activity
                int reportedReviews = _store.Reviews.FindAll(delegate(ReviewRecord r) { return r.Reported; }).Count;
                Dictionary<string, object> activity = new Dictionary<string, object>();
                activity["totalWatches"] = _store.Behavior.ViewingHistory.Count;
                activity["totalReviews"] = _store.Reviews.Count;
                activity["totalWatchlistItems"] = _store.Behavior.Watchlist.Count;
                activity["totalSearches"] = _store.Behavior.SearchHistory.Count;
                activity["totalLikesDislikes"] = _store.Behavior.Likes.Count;
                activity["reportedReviews"] = reportedReviews;
                activity["totalNotifications"] = _store.RecStore.Notifications.Count;

                Dictionary<string, object> usersSummary = new Dictionary<string, object>();
                usersSummary["totalRegistered"] = totalUsers;
                usersSummary["activeUsers"] = activeUsers;
                usersSummary["suspendedUsers"] = totalUsers - activeUsers;
                usersSummary["administrators"] = adminCount;
                usersSummary["standardUsers"] = totalUsers - adminCount;

                Dictionary<string, object> report = new Dictionary<string, object>();
                report["generatedAt"] = DataStore.NowIso();
                report["totalMovies"] = _store.Movies.Count;
                report["mostWatchedMovies"] = mostWatched;
                report["highestRatedMovies"] = highestRated;
                report["popularGenres"] = popularGenres;
                report["userSummary"] = usersSummary;
                report["userActivity"] = activity;
                WriteJson(res, 200, report);
            }
        }

        // ==================== HELPERS ====================

        private string ExtractToken(HttpListenerRequest req)
        {
            string auth = req.Headers["Authorization"];
            if (!string.IsNullOrWhiteSpace(auth) && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                return auth.Substring(7).Trim();
            }
            return null;
        }

        private UserRecord TryGetUser(HttpListenerRequest req)
        {
            string token = ExtractToken(req);
            SessionInfo session = _auth.ValidateToken(token);
            if (session == null) return null;
            lock (_store.SyncRoot)
            {
                UserRecord u = _store.Users.Find(delegate(UserRecord item) { return item.User_ID == session.User_ID; });
                if (u != null && u.Active) return u;
            }
            return null;
        }

        private UserRecord RequireUser(HttpListenerRequest req, HttpListenerResponse res, bool adminRequired)
        {
            string token = ExtractToken(req);
            SessionInfo session = _auth.ValidateToken(token);
            if (session == null)
            {
                WriteJson(res, 401, MakeError("Authentication required. Please log in."));
                return null;
            }
            UserRecord user;
            lock (_store.SyncRoot)
            {
                user = _store.Users.Find(delegate(UserRecord u) { return u.User_ID == session.User_ID; });
            }
            if (user == null || !user.Active)
            {
                WriteJson(res, 401, MakeError("Session invalid or account suspended."));
                return null;
            }
            if (adminRequired && !string.Equals(user.Role, "Admin", StringComparison.OrdinalIgnoreCase))
            {
                WriteJson(res, 403, MakeError("Administrator access required."));
                return null;
            }
            return user;
        }

        private Dictionary<string, object> ReadJsonBody(HttpListenerRequest req)
        {
            try
            {
                using (StreamReader reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
                {
                    string raw = reader.ReadToEnd();
                    if (string.IsNullOrWhiteSpace(raw)) return new Dictionary<string, object>();
                    return _json.Deserialize<Dictionary<string, object>>(raw);
                }
            }
            catch
            {
                return null;
            }
        }

        private static string GetStr(Dictionary<string, object> dict, string key)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
            {
                return Convert.ToString(val);
            }
            return "";
        }

        private static int GetInt(Dictionary<string, object> dict, string key, int fallback)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
            {
                int parsed;
                if (int.TryParse(Convert.ToString(val), out parsed)) return parsed;
            }
            return fallback;
        }

        private static double GetDouble(Dictionary<string, object> dict, string key, double fallback)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
            {
                double parsed;
                if (double.TryParse(Convert.ToString(val), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out parsed))
                    return parsed;
            }
            return fallback;
        }

        private static List<string> GetStrList(Dictionary<string, object> dict, string key)
        {
            List<string> list = new List<string>();
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val != null)
            {
                object[] arr = val as object[];
                if (arr != null)
                {
                    for (int i = 0; i < arr.Length; i++)
                    {
                        string s = Convert.ToString(arr[i]).Trim();
                        if (!string.IsNullOrEmpty(s) && !list.Contains(s)) list.Add(s);
                    }
                }
                else
                {
                    System.Collections.ArrayList al = val as System.Collections.ArrayList;
                    if (al != null)
                    {
                        for (int i = 0; i < al.Count; i++)
                        {
                            string s = Convert.ToString(al[i]).Trim();
                            if (!string.IsNullOrEmpty(s) && !list.Contains(s)) list.Add(s);
                        }
                    }
                }
            }
            return list;
        }

        private static Dictionary<string, object> MakeError(string msg)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["error"] = msg;
            return d;
        }

        private static Dictionary<string, object> MakeMessage(string msg)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["message"] = msg;
            return d;
        }

        private void WriteJson(HttpListenerResponse res, int statusCode, object payload)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(_json.Serialize(payload));
            res.StatusCode = statusCode;
            res.ContentType = "application/json; charset=utf-8";
            res.ContentLength64 = bytes.Length;
            using (Stream output = res.OutputStream)
            {
                output.Write(bytes, 0, bytes.Length);
            }
        }

        private void ServeStaticFile(HttpListenerResponse res, string urlPath)
        {
            string rel = urlPath.TrimStart('/');
            if (string.IsNullOrEmpty(rel)) rel = "index.html";
            rel = rel.Replace('/', Path.DirectorySeparatorChar);

            string fullPublic = Path.GetFullPath(_publicDir);
            string target = Path.GetFullPath(Path.Combine(fullPublic, rel));

            if (!target.StartsWith(fullPublic, StringComparison.OrdinalIgnoreCase) || !File.Exists(target))
            {
                // Fallback to index.html for SPA routes
                target = Path.Combine(fullPublic, "index.html");
                if (!File.Exists(target))
                {
                    res.StatusCode = 404;
                    res.Close();
                    return;
                }
            }

            string ext = Path.GetExtension(target).ToLowerInvariant();
            string contentType = "application/octet-stream";
            if (ext == ".html") contentType = "text/html; charset=utf-8";
            else if (ext == ".css") contentType = "text/css; charset=utf-8";
            else if (ext == ".js") contentType = "application/javascript; charset=utf-8";
            else if (ext == ".json") contentType = "application/json; charset=utf-8";
            else if (ext == ".svg") contentType = "image/svg+xml";
            else if (ext == ".png") contentType = "image/png";

            byte[] bytes = File.ReadAllBytes(target);
            res.StatusCode = 200;
            res.ContentType = contentType;
            res.ContentLength64 = bytes.Length;
            using (Stream output = res.OutputStream)
            {
                output.Write(bytes, 0, bytes.Length);
            }
        }
    }
}
