using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace MovieRecSystem
{
    public class AuthService
    {
        private readonly Dictionary<string, SessionInfo> _sessions = new Dictionary<string, SessionInfo>();
        private readonly object _sessionLock = new object();

        public static string GenerateSalt()
        {
            byte[] saltBytes = new byte[16];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(saltBytes);
            }
            return Convert.ToBase64String(saltBytes);
        }

        public static string HashPassword(string password, string saltBase64)
        {
            byte[] saltBytes = Convert.FromBase64String(saltBase64);
            using (Rfc2898DeriveBytes pbkdf2 = new Rfc2898DeriveBytes(password, saltBytes, 10000))
            {
                byte[] hash = pbkdf2.GetBytes(32);
                return Convert.ToBase64String(hash);
            }
        }

        public static bool VerifyPassword(string password, string saltBase64, string expectedHash)
        {
            if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(saltBase64) || string.IsNullOrEmpty(expectedHash))
                return false;
            string actual = HashPassword(password, saltBase64);
            return ConstantTimeEquals(actual, expectedHash);
        }

        private static bool ConstantTimeEquals(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= a[i] ^ b[i];
            }
            return diff == 0;
        }

        public string CreateSession(UserRecord user)
        {
            byte[] tokenBytes = new byte[32];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(tokenBytes);
            }
            string token = BitConverter.ToString(tokenBytes).Replace("-", "").ToLowerInvariant();
            SessionInfo info = new SessionInfo
            {
                Token = token,
                User_ID = user.User_ID,
                Role = user.Role,
                ExpiresAt = DateTime.UtcNow.AddHours(24)
            };
            lock (_sessionLock)
            {
                _sessions[token] = info;
            }
            return token;
        }

        public SessionInfo ValidateToken(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return null;
            lock (_sessionLock)
            {
                SessionInfo info;
                if (_sessions.TryGetValue(token, out info))
                {
                    if (info.ExpiresAt > DateTime.UtcNow)
                    {
                        return info;
                    }
                    _sessions.Remove(token);
                }
            }
            return null;
        }

        public bool InvalidateToken(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return false;
            lock (_sessionLock)
            {
                return _sessions.Remove(token);
            }
        }

        public void InvalidateUserSessions(string userId)
        {
            lock (_sessionLock)
            {
                List<string> toRemove = new List<string>();
                foreach (KeyValuePair<string, SessionInfo> kv in _sessions)
                {
                    if (kv.Value.User_ID == userId)
                    {
                        toRemove.Add(kv.Key);
                    }
                }
                for (int i = 0; i < toRemove.Count; i++)
                {
                    _sessions.Remove(toRemove[i]);
                }
            }
        }
    }
}
