using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;
using MovieRecSystem;

namespace MovieRecTests
{
    public class RunTests
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        private static int _passed = 0;
        private static int _failed = 0;

        public static int Main(string[] args)
        {
            string tempData = Path.Combine(Path.GetTempPath(), "cinerec_test_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string publicDir = Path.Combine(Directory.GetCurrentDirectory(), "public");
            int port = 18989;

            DataStore store = new DataStore(tempData);
            AuthService auth = new AuthService();
            RecommendationEngine recEngine = new RecommendationEngine(store);
            ApiServer server = new ApiServer(store, auth, recEngine, publicDir);

            try
            {
                server.Start(port);
                string baseUrl = "http://localhost:" + port;

                RunAll(baseUrl);
            }
            finally
            {
                server.Stop();
                try { if (Directory.Exists(tempData)) Directory.Delete(tempData, true); } catch { }
            }

            Console.WriteLine("========================================");
            Console.WriteLine(string.Format("Tests Passed: {0} | Failed: {1}", _passed, _failed));
            Console.WriteLine("========================================");
            return _failed == 0 ? 0 : 1;
        }

        private static void RunAll(string baseUrl)
        {
            // 1. Static HTML & Health check
            int code;
            string html = HttpReq("GET", baseUrl + "/", null, null, out code);
            Assert(code == 200 && html.Contains("CineRec"), "GET / serves frontend index.html");

            // 2. Auth guard (1.3)
            HttpReq("GET", baseUrl + "/api/profile", null, null, out code);
            Assert(code == 401, "Req 1.3: Unauthenticated profile request returns 401");

            // 3. Registration (1.1)
            string regPayload = Json.Serialize(new Dictionary<string, object>
            {
                { "name", "Test Viewer" },
                { "email", "viewer@test.local" },
                { "password", "Secret123" },
                { "dateOfBirth", "2002-05-10" },
                { "preferredGenres", new string[] { "Sci-Fi", "Thriller" } },
                { "preferredLanguages", new string[] { "English" } }
            });
            Dictionary<string, object> regRes = JsonReq("POST", baseUrl + "/api/auth/register", regPayload, null, out code);
            Assert(code == 201 && regRes.ContainsKey("token"), "Req 1.1: User registration returns 201 and token");
            string userToken = Convert.ToString(regRes["token"]);

            // 4. Reset & Change Password (1.4) + Login (1.2)
            string chgPayload = Json.Serialize(new Dictionary<string, object>
            {
                { "currentPassword", "Secret123" },
                { "newPassword", "Secret456" }
            });
            JsonReq("POST", baseUrl + "/api/auth/change-password", chgPayload, userToken, out code);
            Assert(code == 200, "Req 1.4: Change password succeeds");

            string rstPayload = Json.Serialize(new Dictionary<string, object>
            {
                { "email", "viewer@test.local" },
                { "dateOfBirth", "2002-05-10" },
                { "newPassword", "Secret789" }
            });
            JsonReq("POST", baseUrl + "/api/auth/reset-password", rstPayload, null, out code);
            Assert(code == 200, "Req 1.4: Reset password with DOB verification succeeds");

            string loginPayload = Json.Serialize(new Dictionary<string, object>
            {
                { "email", "viewer@test.local" },
                { "password", "Secret789" }
            });
            Dictionary<string, object> loginRes = JsonReq("POST", baseUrl + "/api/auth/login", loginPayload, null, out code);
            Assert(code == 200 && loginRes.ContainsKey("token"), "Req 1.2: Login with reset password succeeds");
            userToken = Convert.ToString(loginRes["token"]);

            // 5. Profile & Genre Preferences (2.1 - 2.3, 9.3)
            string profUpdate = Json.Serialize(new Dictionary<string, object>
            {
                { "name", "Test Viewer Updated" },
                { "preferredGenres", new string[] { "Sci-Fi", "Action", "Comedy" } },
                { "notificationPrefs", new Dictionary<string, object> { { "newMovieAlerts", true }, { "recommendationAlerts", true } } }
            });
            Dictionary<string, object> profRes = JsonReq("PUT", baseUrl + "/api/profile", profUpdate, userToken, out code);
            Assert(code == 200 && Convert.ToString(profRes["Name"]) == "Test Viewer Updated", "Req 2.1-2.3: Profile and preferences update");

            // 6. Search Movies (4.1 - 4.5)
            string searchJson = HttpReq("GET", baseUrl + "/api/movies?q=Inception&genre=Sci-Fi&language=English&year=2010&minRating=4.0", null, userToken, out code);
            object[] searchArr = Json.Deserialize<object[]>(searchJson);
            Assert(code == 200 && searchArr.Length == 1, "Req 4.1-4.5: Multi-filter movie search returns Inception");

            // 7. Movie Details & Similar Movies (3.5, 5.3)
            Dictionary<string, object> detailRes = JsonReq("GET", baseUrl + "/api/movies/MOV-1001", null, userToken, out code);
            ArrayList simArr = detailRes["similar"] as ArrayList;
            Assert(code == 200 && simArr != null && simArr.Count > 0, "Req 3.5 & 5.3: Movie details and similar movies returned");

            // 8. Watchlist (7.1 - 7.4)
            JsonReq("POST", baseUrl + "/api/watchlist", Json.Serialize(new Dictionary<string, object> { { "movieId", "MOV-1002" } }), userToken, out code);
            Assert(code == 201, "Req 7.1: Add to watchlist");
            Dictionary<string, object> wlRes = JsonReq("GET", baseUrl + "/api/watchlist", null, userToken, out code);
            ArrayList wlItems = wlRes["items"] as ArrayList;
            Assert(code == 200 && wlItems != null && wlItems.Count == 1, "Req 7.3-7.4: View watchlist");

            // 9. Review requires watched (6.2) & Viewing History (8.1 - 8.4)
            string revUnwatched = Json.Serialize(new Dictionary<string, object> { { "rating", 5 }, { "review", "Great!" }, { "markWatched", false } });
            JsonReq("POST", baseUrl + "/api/movies/MOV-1001/reviews", revUnwatched, userToken, out code);
            Assert(code == 400, "Req 6.2: Reviewing unwatched movie without markWatched is rejected");

            JsonReq("POST", baseUrl + "/api/history", Json.Serialize(new Dictionary<string, object> { { "movieId", "MOV-1001" } }), userToken, out code);
            Assert(code == 201, "Req 8.1: Record viewing history");

            string revWatched = Json.Serialize(new Dictionary<string, object> { { "rating", 5 }, { "review", "Incredible sci-fi thriller!" } });
            Dictionary<string, object> revCreated = JsonReq("POST", baseUrl + "/api/movies/MOV-1001/reviews", revWatched, userToken, out code);
            Assert(code == 201 && revCreated.ContainsKey("Review_ID"), "Req 6.1-6.2: Submit rating and review after watching");
            string revId = Convert.ToString(revCreated["Review_ID"]);

            string revEdit = Json.Serialize(new Dictionary<string, object> { { "rating", 4 }, { "review", "Edited review text" } });
            Dictionary<string, object> revEdited = JsonReq("PUT", baseUrl + "/api/reviews/" + revId, revEdit, userToken, out code);
            Assert(code == 200 && Convert.ToString(revEdited["Review"]) == "Edited review text", "Req 6.3: Edit own review");

            // 10. Recommendations Pipeline (5.1 - 5.5, 11.1 - 11.5)
            Dictionary<string, object> recBundle = JsonReq("GET", baseUrl + "/api/recommendations", null, userToken, out code);
            ArrayList pers = recBundle["Personalized"] as ArrayList;
            Dictionary<string, object> trace = recBundle["PipelineTrace"] as Dictionary<string, object>;
            Assert(code == 200 && pers != null && pers.Count > 0 && trace != null, "Req 5.1-5.5 & 11: Full DFD Level 3 recommendation bundle");

            // 11. Admin Login (10.1), Reject normal user from Admin Login, Add Movie + Notification (3.2, 9.1, 10.2)
            JsonReq("POST", baseUrl + "/api/admin/login", loginPayload, null, out code);
            Assert(code == 403, "Req 10.1: Non-admin rejected on admin login endpoint");

            string adminLogin = Json.Serialize(new Dictionary<string, object> { { "email", "admin@cinerec.local" }, { "password", "Admin@123" } });
            Dictionary<string, object> adminRes = JsonReq("POST", baseUrl + "/api/admin/login", adminLogin, null, out code);
            Assert(code == 200 && adminRes.ContainsKey("token"), "Req 10.1: Admin login succeeds");
            string adminToken = Convert.ToString(adminRes["token"]);

            string newMovie = Json.Serialize(new Dictionary<string, object>
            {
                { "name", "Quantum Horizon" },
                { "genre", "Sci-Fi" },
                { "language", "English" },
                { "year", 2026 },
                { "director", "Alex Mercer" },
                { "cast", "Actor A, Actor B" },
                { "description", "Test sci-fi release" },
                { "rating", 4.5 }
            });
            Dictionary<string, object> addedMovieRes = JsonReq("POST", baseUrl + "/api/admin/movies", newMovie, adminToken, out code);
            Assert(code == 201 && Convert.ToInt32(addedMovieRes["notifiedUsers"]) >= 1, "Req 3.2, 9.1, 10.2: Admin adds Sci-Fi movie and triggers notifications");
            string addedMovieId = Convert.ToString(((Dictionary<string, object>)addedMovieRes["movie"])["Movie_ID"]);

            Dictionary<string, object> notifRes = JsonReq("GET", baseUrl + "/api/notifications", null, userToken, out code);
            ArrayList notifItems = notifRes["items"] as ArrayList;
            Assert(code == 200 && notifItems != null && notifItems.Count >= 1, "Req 9.1: User receives new movie notification");

            // Update & Delete Movie (3.3, 3.4)
            JsonReq("PUT", baseUrl + "/api/admin/movies/" + addedMovieId, Json.Serialize(new Dictionary<string, object> { { "year", 2027 } }), adminToken, out code);
            Assert(code == 200, "Req 3.3: Admin updates movie");

            // Report & Admin Review Moderation (10.4)
            JsonReq("POST", baseUrl + "/api/reviews/" + revId + "/report", Json.Serialize(new Dictionary<string, object> { { "reason", "Spam test" } }), adminToken, out code);
            Assert(code == 200, "Req 10.4: Review reported");
            JsonReq("DELETE", baseUrl + "/api/admin/reviews/" + revId, null, adminToken, out code);
            Assert(code == 200, "Req 10.4: Admin deletes reported review");

            // Admin Reports (10.5)
            Dictionary<string, object> reportRes = JsonReq("GET", baseUrl + "/api/admin/reports", null, adminToken, out code);
            Assert(code == 200 && reportRes.ContainsKey("mostWatchedMovies") && reportRes.ContainsKey("popularGenres") && reportRes.ContainsKey("userSummary"),
                "Req 10.5: Admin reports generated");

            // Admin Delete Movie (3.4)
            JsonReq("DELETE", baseUrl + "/api/admin/movies/" + addedMovieId, null, adminToken, out code);
            Assert(code == 200, "Req 3.4: Admin deletes movie");

            // Clear Watchlist & History (7.2, 8.3)
            JsonReq("DELETE", baseUrl + "/api/watchlist/MOV-1002", null, userToken, out code);
            Assert(code == 200, "Req 7.2: Remove from watchlist");
            JsonReq("DELETE", baseUrl + "/api/history", null, userToken, out code);
            Assert(code == 200, "Req 8.3: Clear viewing history");

            // Logout (12.1, 12.2)
            JsonReq("POST", baseUrl + "/api/auth/logout", "{}", userToken, out code);
            Assert(code == 200, "Req 12.1: User logout");
            JsonReq("GET", baseUrl + "/api/profile", null, userToken, out code);
            Assert(code == 401, "Req 12.1: Logged-out user token rejected");
            JsonReq("POST", baseUrl + "/api/auth/logout", "{}", adminToken, out code);
            Assert(code == 200, "Req 12.2: Admin logout");
            JsonReq("GET", baseUrl + "/api/admin/reports", null, adminToken, out code);
            Assert(code == 401, "Req 12.2: Logged-out admin token rejected");
        }

        private static Dictionary<string, object> JsonReq(string method, string url, string body, string token, out int statusCode)
        {
            string raw = HttpReq(method, url, body, token, out statusCode);
            if (string.IsNullOrWhiteSpace(raw)) return new Dictionary<string, object>();
            return Json.Deserialize<Dictionary<string, object>>(raw);
        }

        private static string HttpReq(string method, string url, string body, string token, out int statusCode)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            if (!string.IsNullOrEmpty(token)) req.Headers["Authorization"] = "Bearer " + token;
            if (body != null)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(body);
                req.ContentType = "application/json";
                req.ContentLength = bytes.Length;
                using (Stream s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
            }
            try
            {
                using (HttpWebResponse res = (HttpWebResponse)req.GetResponse())
                {
                    statusCode = (int)res.StatusCode;
                    using (StreamReader sr = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
                        return sr.ReadToEnd();
                }
            }
            catch (WebException wex)
            {
                HttpWebResponse errRes = wex.Response as HttpWebResponse;
                if (errRes != null)
                {
                    statusCode = (int)errRes.StatusCode;
                    using (StreamReader sr = new StreamReader(errRes.GetResponseStream(), Encoding.UTF8))
                        return sr.ReadToEnd();
                }
                statusCode = 0;
                return wex.Message;
            }
        }

        private static void Assert(bool cond, string label)
        {
            if (cond)
            {
                _passed++;
                Console.WriteLine("[PASS] " + label);
            }
            else
            {
                _failed++;
                Console.WriteLine("[FAIL] " + label);
            }
        }
    }
}
