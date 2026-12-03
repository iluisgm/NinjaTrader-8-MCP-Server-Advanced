using System.Security.Cryptography;
using System.Text;

namespace AgentBridge.Core.Http
{
    /// <summary>Per-start bearer token (API.md §2, D-013).</summary>
    public static class TokenAuth
    {
        /// <summary>32 random bytes as 64 lowercase hex chars.</summary>
        public static string NewToken()
        {
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var sb = new StringBuilder(64);
            foreach (var b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        /// <summary>Constant-time comparison (time does not depend on where the strings differ).</summary>
        public static bool Equal(string a, string b)
        {
            if (a == null || b == null) return false;
            var x = Encoding.UTF8.GetBytes(a);
            var y = Encoding.UTF8.GetBytes(b);
            int diff = x.Length ^ y.Length;
            int n = x.Length < y.Length ? x.Length : y.Length;
            for (int i = 0; i < n; i++) diff |= x[i] ^ y[i];
            return diff == 0;
        }

        /// <summary>Checks an Authorization header value of the form "Bearer &lt;token&gt;".</summary>
        public static bool CheckBearer(string header, string token)
        {
            const string prefix = "Bearer ";
            if (header == null || !header.StartsWith(prefix, System.StringComparison.Ordinal)) return false;
            return Equal(header.Substring(prefix.Length).Trim(), token);
        }
    }
}
