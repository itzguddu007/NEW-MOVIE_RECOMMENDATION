using System;
using System.Collections.Generic;

namespace MovieRecSystem
{
    public class NotificationPreferences
    {
        public bool NewMovieAlerts { get; set; }
        public bool RecommendationAlerts { get; set; }

        public NotificationPreferences()
        {
            NewMovieAlerts = true;
            RecommendationAlerts = true;
        }
    }

    // D1: User Database
    public class UserRecord
    {
        public string User_ID { get; set; }
        public string Name { get; set; }
        public string Email { get; set; }
        public string PasswordHash { get; set; }
        public string Salt { get; set; }
        public string DateOfBirth { get; set; }
        public List<string> PreferredGenres { get; set; }
        public List<string> PreferredLanguages { get; set; }
        public NotificationPreferences NotificationPrefs { get; set; }
        public string Role { get; set; } // "User" or "Admin"
        public bool Active { get; set; }
        public string CreatedAt { get; set; }

        public UserRecord()
        {
            PreferredGenres = new List<string>();
            PreferredLanguages = new List<string>();
            NotificationPrefs = new NotificationPreferences();
            Role = "User";
            Active = true;
        }

        public UserPublicDto ToPublicDto()
        {
            UserPublicDto dto = new UserPublicDto();
            dto.User_ID = User_ID;
            dto.Name = Name;
            dto.Email = Email;
            dto.DateOfBirth = DateOfBirth;
            dto.PreferredGenres = PreferredGenres ?? new List<string>();
            dto.PreferredLanguages = PreferredLanguages ?? new List<string>();
            dto.NotificationPrefs = NotificationPrefs ?? new NotificationPreferences();
            dto.Role = Role;
            dto.Active = Active;
            dto.CreatedAt = CreatedAt;
            return dto;
        }
    }

    public class UserPublicDto
    {
        public string User_ID { get; set; }
        public string Name { get; set; }
        public string Email { get; set; }
        public string DateOfBirth { get; set; }
        public List<string> PreferredGenres { get; set; }
        public List<string> PreferredLanguages { get; set; }
        public NotificationPreferences NotificationPrefs { get; set; }
        public string Role { get; set; }
        public bool Active { get; set; }
        public string CreatedAt { get; set; }
    }

    // D2: Movie Database
    public class MovieRecord
    {
        public string Movie_ID { get; set; }
        public string Name { get; set; }
        public string Genre { get; set; }
        public string Language { get; set; }
        public int Year { get; set; }
        public string Director { get; set; }
        public string Cast { get; set; }
        public string Description { get; set; }
        public double Rating { get; set; }
        public double BaseRating { get; set; }
        public int RatingCount { get; set; }
        public int WatchCount { get; set; }
        public string AccentColor { get; set; }
        public int DurationMinutes { get; set; }
        public string CreatedAt { get; set; }
    }

    // D3: Rating & Review Database
    public class ReviewRecord
    {
        public string Review_ID { get; set; }
        public string User_ID { get; set; }
        public string UserName { get; set; }
        public string Movie_ID { get; set; }
        public string MovieName { get; set; }
        public int Rating { get; set; } // 1..5
        public string Review { get; set; }
        public bool Reported { get; set; }
        public string ReportReason { get; set; }
        public string CreatedAt { get; set; }
        public string UpdatedAt { get; set; }
    }

    // D4: Watchlist, Viewing History, Search History, Likes
    public class WatchlistItem
    {
        public string User_ID { get; set; }
        public string Movie_ID { get; set; }
        public string Status { get; set; } // "Plan to Watch"
        public string AddedAt { get; set; }
    }

    public class ViewingHistoryItem
    {
        public string History_ID { get; set; }
        public string User_ID { get; set; }
        public string Movie_ID { get; set; }
        public string Date { get; set; }
    }

    public class SearchHistoryItem
    {
        public string User_ID { get; set; }
        public string Name { get; set; }
        public string Genre { get; set; }
        public string Language { get; set; }
        public int Year { get; set; }
        public double MinRating { get; set; }
        public string SearchedAt { get; set; }
    }

    public class MovieLikeItem
    {
        public string User_ID { get; set; }
        public string Movie_ID { get; set; }
        public int Value { get; set; } // 1 = Like, -1 = Dislike
        public string UpdatedAt { get; set; }
    }

    public class D4Store
    {
        public List<WatchlistItem> Watchlist { get; set; }
        public List<ViewingHistoryItem> ViewingHistory { get; set; }
        public List<SearchHistoryItem> SearchHistory { get; set; }
        public List<MovieLikeItem> Likes { get; set; }

        public D4Store()
        {
            Watchlist = new List<WatchlistItem>();
            ViewingHistory = new List<ViewingHistoryItem>();
            SearchHistory = new List<SearchHistoryItem>();
            Likes = new List<MovieLikeItem>();
        }
    }

    // D5: Recommendation & Notification Database
    public class RecommendationItem
    {
        public string User_ID { get; set; }
        public string Movie_ID { get; set; }
        public string Name { get; set; }
        public double Score { get; set; }
        public List<string> Reasons { get; set; }
        public MovieRecord Movie { get; set; }

        public RecommendationItem()
        {
            Reasons = new List<string>();
        }
    }

    public class UserRecommendationSnapshot
    {
        public string User_ID { get; set; }
        public string UpdatedAt { get; set; }
        public List<RecommendationItem> Items { get; set; }

        public UserRecommendationSnapshot()
        {
            Items = new List<RecommendationItem>();
        }
    }

    public class NotificationRecord
    {
        public string Notif_ID { get; set; }
        public string User_ID { get; set; }
        public string Type { get; set; } // "NewMovie" or "Recommendation"
        public string Title { get; set; }
        public string Message { get; set; }
        public string Movie_ID { get; set; }
        public bool Read { get; set; }
        public string CreatedAt { get; set; }
    }

    public class D5Store
    {
        public List<UserRecommendationSnapshot> Recommendations { get; set; }
        public List<NotificationRecord> Notifications { get; set; }

        public D5Store()
        {
            Recommendations = new List<UserRecommendationSnapshot>();
            Notifications = new List<NotificationRecord>();
        }
    }

    public class SessionInfo
    {
        public string Token { get; set; }
        public string User_ID { get; set; }
        public string Role { get; set; }
        public DateTime ExpiresAt { get; set; }
    }

    public class RecommendationPipelineTrace
    {
        public string Step5_1_ProfileSummary { get; set; }
        public string Step5_2_BehaviorSummary { get; set; }
        public string Step5_3_RatingsSummary { get; set; }
        public int Step5_4_CandidateCount { get; set; }
        public string Step5_5_ScoringWeights { get; set; }
        public int Step5_6_RankedCount { get; set; }
        public string Step5_7_UpdatedAt { get; set; }
    }
}
