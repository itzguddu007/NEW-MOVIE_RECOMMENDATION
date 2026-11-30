using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace MovieRecSystem
{
    public class DataStore
    {
        private readonly string _dataDir;
        private readonly object _lock = new object();
        private readonly JavaScriptSerializer _serializer;

        public List<UserRecord> Users { get; private set; }
        public List<MovieRecord> Movies { get; private set; }
        public List<ReviewRecord> Reviews { get; private set; }
        public D4Store Behavior { get; private set; }
        public D5Store RecStore { get; private set; }

        public DataStore(string dataDir)
        {
            _dataDir = dataDir;
            _serializer = new JavaScriptSerializer();
            _serializer.MaxJsonLength = int.MaxValue;
            if (!Directory.Exists(_dataDir))
            {
                Directory.CreateDirectory(_dataDir);
            }
            LoadOrSeed();
        }

        public object SyncRoot { get { return _lock; } }

        private string PathFor(string fileName)
        {
            return Path.Combine(_dataDir, fileName);
        }

        private T LoadJson<T>(string fileName, T fallback)
        {
            string fullPath = PathFor(fileName);
            if (!File.Exists(fullPath)) return fallback;
            string json = File.ReadAllText(fullPath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json)) return fallback;
            T result = _serializer.Deserialize<T>(json);
            return result != null ? result : fallback;
        }

        private void SaveJson(string fileName, object data)
        {
            string fullPath = PathFor(fileName);
            string tempPath = fullPath + ".tmp";
            string json = _serializer.Serialize(data);
            File.WriteAllText(tempPath, json, Encoding.UTF8);
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
            File.Move(tempPath, fullPath);
        }

        public void SaveD1() { lock (_lock) { SaveJson("D1_UserDatabase.json", Users); } }
        public void SaveD2() { lock (_lock) { SaveJson("D2_MovieDatabase.json", Movies); } }
        public void SaveD3() { lock (_lock) { SaveJson("D3_RatingReviewDatabase.json", Reviews); } }
        public void SaveD4() { lock (_lock) { SaveJson("D4_WatchlistHistoryDatabase.json", Behavior); } }
        public void SaveD5() { lock (_lock) { SaveJson("D5_RecommendationDatabase.json", RecStore); } }

        public void SaveAll()
        {
            lock (_lock)
            {
                SaveJson("D1_UserDatabase.json", Users);
                SaveJson("D2_MovieDatabase.json", Movies);
                SaveJson("D3_RatingReviewDatabase.json", Reviews);
                SaveJson("D4_WatchlistHistoryDatabase.json", Behavior);
                SaveJson("D5_RecommendationDatabase.json", RecStore);
            }
        }

        private void LoadOrSeed()
        {
            lock (_lock)
            {
                bool needsSeed = !File.Exists(PathFor("D1_UserDatabase.json")) ||
                                 !File.Exists(PathFor("D2_MovieDatabase.json"));

                if (needsSeed)
                {
                    SeedInitialData();
                    SaveAll();
                }
                else
                {
                    Users = LoadJson("D1_UserDatabase.json", new List<UserRecord>());
                    Movies = LoadJson("D2_MovieDatabase.json", new List<MovieRecord>());
                    Reviews = LoadJson("D3_RatingReviewDatabase.json", new List<ReviewRecord>());
                    Behavior = LoadJson("D4_WatchlistHistoryDatabase.json", new D4Store());
                    RecStore = LoadJson("D5_RecommendationDatabase.json", new D5Store());
                }
            }
        }

        public static string NowIso()
        {
            return DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        }

        public string NextId(string prefix)
        {
            return prefix + "-" + Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
        }

        public void RecalculateMovieRating(string movieId)
        {
            MovieRecord movie = Movies.Find(delegate(MovieRecord m) { return m.Movie_ID == movieId; });
            if (movie == null) return;

            List<ReviewRecord> movieReviews = Reviews.FindAll(delegate(ReviewRecord r) { return r.Movie_ID == movieId; });
            if (movieReviews.Count == 0)
            {
                movie.Rating = Math.Round(movie.BaseRating, 1);
                movie.RatingCount = 0;
                return;
            }

            double sum = 0;
            for (int i = 0; i < movieReviews.Count; i++)
            {
                sum += movieReviews[i].Rating;
            }
            // Blend seed base rating gently with user reviews so ratings stay meaningful
            double weighted = (movie.BaseRating + sum) / (1.0 + movieReviews.Count);
            movie.Rating = Math.Round(weighted, 1);
            movie.RatingCount = movieReviews.Count;
        }

        private UserRecord MakeUser(string id, string name, string email, string password, string dob, string role, string[] genres, string[] langs)
        {
            string salt = AuthService.GenerateSalt();
            UserRecord u = new UserRecord();
            u.User_ID = id;
            u.Name = name;
            u.Email = email.ToLowerInvariant();
            u.Salt = salt;
            u.PasswordHash = AuthService.HashPassword(password, salt);
            u.DateOfBirth = dob;
            u.Role = role;
            u.PreferredGenres = new List<string>(genres);
            u.PreferredLanguages = new List<string>(langs);
            u.Active = true;
            u.CreatedAt = NowIso();
            return u;
        }

        private MovieRecord MakeMovie(string id, string name, string genre, string lang, int year, string director, string cast, string desc, double baseRating, int watchCount, string accent, int mins)
        {
            MovieRecord m = new MovieRecord();
            m.Movie_ID = id;
            m.Name = name;
            m.Genre = genre;
            m.Language = lang;
            m.Year = year;
            m.Director = director;
            m.Cast = cast;
            m.Description = desc;
            m.BaseRating = baseRating;
            m.Rating = baseRating;
            m.RatingCount = 0;
            m.WatchCount = watchCount;
            m.AccentColor = accent;
            m.DurationMinutes = mins;
            m.CreatedAt = NowIso();
            return m;
        }

        private void SeedInitialData()
        {
            Users = new List<UserRecord>();
            Movies = new List<MovieRecord>();
            Reviews = new List<ReviewRecord>();
            Behavior = new D4Store();
            RecStore = new D5Store();

            // Seed Admin & Demo Users
            Users.Add(MakeUser("USR-ADMIN1", "System Administrator", "admin@cinerec.local", "Admin@123", "1990-01-15", "Admin",
                new string[] { "Sci-Fi", "Thriller" }, new string[] { "English", "Hindi" }));

            Users.Add(MakeUser("USR-DEMO01", "Swarnava Dutta", "swarnava@cinerec.local", "User@123", "2004-06-12", "User",
                new string[] { "Sci-Fi", "Thriller", "Action" }, new string[] { "English", "Hindi" }));

            Users.Add(MakeUser("USR-DEMO02", "Ananya Sen", "ananya@cinerec.local", "User@123", "2003-09-24", "User",
                new string[] { "Drama", "Romance", "Comedy" }, new string[] { "Hindi", "English" }));

            // Seed 24 rich movies across all 7 spec genres & multiple languages
            Movies.Add(MakeMovie("MOV-1001", "Inception", "Sci-Fi", "English", 2010, "Christopher Nolan",
                "Leonardo DiCaprio, Joseph Gordon-Levitt, Elliot Page",
                "A skilled thief who steals corporate secrets through dream-sharing technology is offered a chance to erase his past by planting an idea into a CEO's subconscious.",
                4.8, 42, "#38bdf8", 148));

            Movies.Add(MakeMovie("MOV-1002", "Interstellar", "Sci-Fi", "English", 2014, "Christopher Nolan",
                "Matthew McConaughey, Anne Hathaway, Jessica Chastain",
                "When Earth becomes uninhabitable, a team of explorers travels through a wormhole near Saturn in search of a new home for humanity.",
                4.9, 55, "#60a5fa", 169));

            Movies.Add(MakeMovie("MOV-1003", "The Dark Knight", "Action", "English", 2008, "Christopher Nolan",
                "Christian Bale, Heath Ledger, Aaron Eckhart",
                "Batman faces his greatest psychological and physical test when a chaotic criminal mastermind known as the Joker plunges Gotham into anarchy.",
                4.9, 61, "#f59e0b", 152));

            Movies.Add(MakeMovie("MOV-1004", "3 Idiots", "Comedy", "Hindi", 2009, "Rajkumar Hirani",
                "Aamir Khan, R. Madhavan, Sharman Joshi, Kareena Kapoor",
                "Two friends embark on a quest to find their lost college companion while recalling the unforgettable lessons he taught them about passion and friendship.",
                4.8, 48, "#facc15", 170));

            Movies.Add(MakeMovie("MOV-1005", "Parasite", "Thriller", "Korean", 2019, "Bong Joon-ho",
                "Song Kang-ho, Lee Sun-kyun, Cho Yeo-jeong",
                "Greed and class discrimination threaten the newly formed symbiotic relationship between the wealthy Park family and the destitute Kim clan.",
                4.7, 37, "#10b981", 132));

            Movies.Add(MakeMovie("MOV-1006", "Drishyam", "Thriller", "Hindi", 2015, "Nishikant Kamat",
                "Ajay Devgn, Tabu, Shriya Saran",
                "Desperate measures are taken by a devoted father who tries to save his family from the dark side of the law after an unexpected crime.",
                4.6, 33, "#ef4444", 163));

            Movies.Add(MakeMovie("MOV-1007", "Spirited Away", "Drama", "Japanese", 2001, "Hayao Miyazaki",
                "Rumi Hiiragi, Miyu Irino, Mari Natsuki",
                "During her family's move to the suburbs, a sullen 10-year-old girl wanders into a world ruled by gods, witches, and spirits.",
                4.8, 29, "#a78bfa", 125));

            Movies.Add(MakeMovie("MOV-1008", "The Conjuring", "Horror", "English", 2013, "James Wan",
                "Vera Farmiga, Patrick Wilson, Lili Taylor",
                "Paranormal investigators Ed and Lorraine Warren work to help a family terrorized by a dark presence in their secluded farmhouse.",
                4.4, 27, "#dc2626", 112));

            Movies.Add(MakeMovie("MOV-1009", "Tumbbad", "Horror", "Hindi", 2018, "Rahi Anil Barve",
                "Sohum Shah, Jyoti Malshe, Anita Date",
                "A mythological tale about a family in 20th-century India that builds a shrine for a cursed deity guarding immense ancestral treasure.",
                4.6, 25, "#b91c1c", 104));

            Movies.Add(MakeMovie("MOV-1010", "La La Land", "Romance", "English", 2016, "Damien Chazelle",
                "Ryan Gosling, Emma Stone, John Legend",
                "While navigating their careers in Los Angeles, a jazz pianist and an aspiring actress fall in love while attempting to reconcile their aspirations.",
                4.5, 31, "#ec4899", 128));

            Movies.Add(MakeMovie("MOV-1011", "Sita Ramam", "Romance", "Hindi", 2022, "Hanu Raghavapudi",
                "Dulquer Salmaan, Mrunal Thakur, Rashmika Mandanna",
                "An orphaned soldier's life changes after he receives a letter from a mysterious woman named Sita, sparking an unforgettable cross-border love story.",
                4.7, 30, "#f472b6", 163));

            Movies.Add(MakeMovie("MOV-1012", "Mad Max: Fury Road", "Action", "English", 2015, "George Miller",
                "Tom Hardy, Charlize Theron, Nicholas Hoult",
                "In a post-apocalyptic wasteland, a woman rebels against a tyrannical ruler in search of her homeland with the aid of a drifter named Max.",
                4.6, 34, "#fb923c", 120));

            Movies.Add(MakeMovie("MOV-1013", "Vikram", "Action", "Hindi", 2022, "Lokesh Kanagaraj",
                "Kamal Haasan, Vijay Sethupathi, Fahadh Faasil",
                "A special investigator discovers a case of serial killings is not what it seems, leading him into a shadow war against an international drug syndicate.",
                4.5, 28, "#f97316", 175));

            Movies.Add(MakeMovie("MOV-1014", "Blade Runner 2049", "Sci-Fi", "English", 2017, "Denis Villeneuve",
                "Ryan Gosling, Harrison Ford, Ana de Armas",
                "Young Blade Runner K's discovery of a long-buried secret leads him to track down former Blade Runner Rick Deckard, missing for thirty years.",
                4.5, 24, "#06b6d4", 164));

            Movies.Add(MakeMovie("MOV-1015", "Dune: Part Two", "Sci-Fi", "English", 2024, "Denis Villeneuve",
                "Timothee Chalamet, Zendaya, Rebecca Ferguson",
                "Paul Atreides unites with Chani and the Fremen while seeking revenge against the conspirators who destroyed his family.",
                4.7, 45, "#eab308", 166));

            Movies.Add(MakeMovie("MOV-1016", "The Shawshank Redemption", "Drama", "English", 1994, "Frank Darabont",
                "Tim Robbins, Morgan Freeman, Bob Gunton",
                "Over the course of several years, two convicts form a deep friendship, finding solace and eventual redemption through acts of common decency.",
                4.9, 52, "#6366f1", 142));

            Movies.Add(MakeMovie("MOV-1017", "12th Fail", "Drama", "Hindi", 2023, "Vidhu Vinod Chopra",
                "Vikrant Massey, Medha Shankr, Anant V Joshi",
                "Based on a true story, Manoj Kumar Sharma fearlessly embraces the idea of restarting his academic journey to attempt the toughest competitive exam in India.",
                4.8, 39, "#8b5cf6", 147));

            Movies.Add(MakeMovie("MOV-1018", "The Grand Budapest Hotel", "Comedy", "English", 2014, "Wes Anderson",
                "Ralph Fiennes, Tony Revolori, Saoirse Ronan",
                "A writer encounters the owner of an aging high-class hotel, who tells him of his early years serving as a lobby boy under a legendary concierge.",
                4.4, 21, "#e879f9", 99));

            Movies.Add(MakeMovie("MOV-1019", "Hera Pheri", "Comedy", "Hindi", 2000, "Priyadarshan",
                "Akshay Kumar, Suniel Shetty, Paresh Rawal",
                "Three unemployed men struggling to pay rent find the answer to all their money problems when they receive a ransom call meant for someone else.",
                4.7, 41, "#fbbf24", 156));

            Movies.Add(MakeMovie("MOV-1020", "Get Out", "Horror", "English", 2017, "Jordan Peele",
                "Daniel Kaluuya, Allison Williams, Bradley Whitford",
                "A young photographer visits his girlfriend's mysterious family estate for the weekend and uncovers a disturbing secret beneath their warm welcome.",
                4.5, 29, "#ef4444", 104));

            Movies.Add(MakeMovie("MOV-1021", "Before Sunrise", "Romance", "English", 1995, "Richard Linklater",
                "Ethan Hawke, Julie Delpy",
                "A young man and woman meet on a train in Europe and wind up spending one magical evening walking and talking together in Vienna.",
                4.6, 18, "#fb7185", 101));

            Movies.Add(MakeMovie("MOV-1022", "Shutter Island", "Thriller", "English", 2010, "Martin Scorsese",
                "Leonardo DiCaprio, Mark Ruffalo, Ben Kingsley",
                "Two U.S. Marshals investigate a psychiatric facility on a remote island after a patient vanishes, uncovering unsettling truths about the facility.",
                4.6, 36, "#14b8a6", 138));

            Movies.Add(MakeMovie("MOV-1023", "Your Name", "Romance", "Japanese", 2016, "Makoto Shinkai",
                "Ryunosuke Kamiki, Mone Kamishiraishi",
                "Two teenagers share a profound, magical connection upon discovering they are mysteriously swapping bodies across space and time.",
                4.7, 32, "#38bdf8", 106));

            Movies.Add(MakeMovie("MOV-1024", "Knives Out", "Thriller", "English", 2019, "Rian Johnson",
                "Daniel Craig, Ana de Armas, Chris Evans",
                "A renowned detective investigates the sudden death of an eccentric crime novelist at a sprawling family estate where everyone has a motive.",
                4.5, 26, "#f59e0b", 130));

            // Seed viewing history, watchlist, and reviews for demo users
            Behavior.ViewingHistory.Add(new ViewingHistoryItem { History_ID = "HIS-1001", User_ID = "USR-DEMO01", Movie_ID = "MOV-1001", Date = "2026-11-20T18:30:00Z" });
            Behavior.ViewingHistory.Add(new ViewingHistoryItem { History_ID = "HIS-1002", User_ID = "USR-DEMO01", Movie_ID = "MOV-1003", Date = "2026-11-22T20:15:00Z" });
            Behavior.ViewingHistory.Add(new ViewingHistoryItem { History_ID = "HIS-1003", User_ID = "USR-DEMO02", Movie_ID = "MOV-1004", Date = "2026-11-21T19:00:00Z" });
            Behavior.ViewingHistory.Add(new ViewingHistoryItem { History_ID = "HIS-1004", User_ID = "USR-DEMO02", Movie_ID = "MOV-1010", Date = "2026-11-25T21:00:00Z" });

            Behavior.Watchlist.Add(new WatchlistItem { User_ID = "USR-DEMO01", Movie_ID = "MOV-1015", Status = "Plan to Watch", AddedAt = "2026-11-24T12:00:00Z" });
            Behavior.Watchlist.Add(new WatchlistItem { User_ID = "USR-DEMO01", Movie_ID = "MOV-1022", Status = "Plan to Watch", AddedAt = "2026-11-24T12:05:00Z" });
            Behavior.Watchlist.Add(new WatchlistItem { User_ID = "USR-DEMO02", Movie_ID = "MOV-1011", Status = "Plan to Watch", AddedAt = "2026-11-25T15:00:00Z" });

            Reviews.Add(new ReviewRecord
            {
                Review_ID = "REV-1001",
                User_ID = "USR-DEMO01",
                UserName = "Swarnava Dutta",
                Movie_ID = "MOV-1001",
                MovieName = "Inception",
                Rating = 5,
                Review = "Mind-bending layered storytelling with an unforgettable score by Hans Zimmer.",
                Reported = false,
                ReportReason = "",
                CreatedAt = "2026-11-20T21:00:00Z",
                UpdatedAt = "2026-11-20T21:00:00Z"
            });

            Reviews.Add(new ReviewRecord
            {
                Review_ID = "REV-1002",
                User_ID = "USR-DEMO01",
                UserName = "Swarnava Dutta",
                Movie_ID = "MOV-1003",
                MovieName = "The Dark Knight",
                Rating = 5,
                Review = "Peak superhero crime thriller. Heath Ledger's performance remains iconic.",
                Reported = false,
                ReportReason = "",
                CreatedAt = "2026-11-22T23:00:00Z",
                UpdatedAt = "2026-11-22T23:00:00Z"
            });

            Reviews.Add(new ReviewRecord
            {
                Review_ID = "REV-1003",
                User_ID = "USR-DEMO02",
                UserName = "Ananya Sen",
                Movie_ID = "MOV-1004",
                MovieName = "3 Idiots",
                Rating = 5,
                Review = "Warm, hilarious, and deeply inspiring. A timeless classic.",
                Reported = false,
                ReportReason = "",
                CreatedAt = "2026-11-21T22:00:00Z",
                UpdatedAt = "2026-11-21T22:00:00Z"
            });

            Reviews.Add(new ReviewRecord
            {
                Review_ID = "REV-1004",
                User_ID = "USR-DEMO02",
                UserName = "Ananya Sen",
                Movie_ID = "MOV-1010",
                MovieName = "La La Land",
                Rating = 4,
                Review = "Gorgeous cinematography, bittersweet ending, and mesmerizing music.",
                Reported = false,
                ReportReason = "",
                CreatedAt = "2026-11-25T23:15:00Z",
                UpdatedAt = "2026-11-25T23:15:00Z"
            });

            for (int i = 0; i < Movies.Count; i++)
            {
                RecalculateMovieRating(Movies[i].Movie_ID);
            }

            RecStore.Notifications.Add(new NotificationRecord
            {
                Notif_ID = "NTF-1001",
                User_ID = "USR-DEMO01",
                Type = "Recommendation",
                Title = "Fresh Sci-Fi & Thriller Picks Ready",
                Message = "Because you watched Inception and The Dark Knight, Interstellar and Shutter Island are top matches for you.",
                Movie_ID = "MOV-1002",
                Read = false,
                CreatedAt = NowIso()
            });
        }
    }
}
