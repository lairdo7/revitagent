using System;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace RevitAgent.Ipc
{
    /// <summary>Deterministic per-user pipe name (docs/ipc-protocol.md).</summary>
    public static class PipeNames
    {
        public const int ProtocolVersion = 1;

        /// <summary>
        /// "revitagent.v1.{first 16 hex of sha256(machine|userSid)}". The hash keeps the
        /// name collision-free across users without leaking the username into a
        /// globally visible kernel object name.
        /// </summary>
        public static string ForCurrentUser()
        {
            string sid;
            using (var identity = WindowsIdentity.GetCurrent())
            {
                sid = identity.User?.Value ?? identity.Name;
            }
            return ForUser(Environment.MachineName, sid);
        }

        /// <summary>Test seam.</summary>
        public static string ForUser(string machineName, string userSid)
        {
            var input = machineName + "|" + userSid;
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
            var sb = new StringBuilder("revitagent.v" + ProtocolVersion + ".");
            for (int i = 0; i < 8; i++) sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }
    }
}
