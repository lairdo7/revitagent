using System;
using System.IO;
using System.Security.Cryptography;

namespace RevitAgent.Ipc
{
    /// <summary>
    /// Per-session handshake secret. The add-in writes it on Revit startup and deletes
    /// it on shutdown; the MCP server reads it when connecting. It lives under the
    /// user profile (%LOCALAPPDATA%\RevitAgent\bridge.secret), which Windows already
    /// ACLs to the user — defense in depth on top of PipeOptions.CurrentUserOnly.
    /// The secret must never be logged (threat model T11).
    /// </summary>
    public sealed class SecretStore
    {
        public const string FileName = "bridge.secret";
        private readonly string _path;

        public SecretStore() : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevitAgent"))
        { }

        /// <summary>Test seam: explicit directory.</summary>
        public SecretStore(string directory)
        {
            Directory.CreateDirectory(directory);
            _path = Path.Combine(directory, FileName);
        }

        /// <summary>Generates and persists a fresh 256-bit secret; returns it (base64).</summary>
        public string CreateNew()
        {
            var bytes = RandomNumberGenerator.GetBytes(32);
            var token = Convert.ToBase64String(bytes);
            File.WriteAllText(_path, token);
            return token;
        }

        /// <summary>Reads the current secret; null when the add-in is not running (file absent).</summary>
        public string? TryRead()
        {
            try
            {
                return File.Exists(_path) ? File.ReadAllText(_path).Trim() : null;
            }
            catch (IOException)
            {
                return null;
            }
        }

        public void Delete()
        {
            try
            {
                if (File.Exists(_path)) File.Delete(_path);
            }
            catch (IOException)
            {
                // Best effort; the secret is invalid next session anyway.
            }
        }
    }
}
