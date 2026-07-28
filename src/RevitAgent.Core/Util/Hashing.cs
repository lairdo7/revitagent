using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace RevitAgent.Core.Util
{
    /// <summary>Stable short hashes used for document identity and privacy-safe path references.</summary>
    public static class Hashing
    {
        /// <summary>First 16 hex chars of SHA-256. Empty input hashes to "".</summary>
        public static string ShortSha256(string? input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(input));
                var sb = new StringBuilder(16);
                for (int i = 0; i < 8; i++) sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }
    }
}
