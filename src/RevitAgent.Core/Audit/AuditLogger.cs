using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RevitAgent.Contracts;

namespace RevitAgent.Core.Audit
{
    /// <summary>One append-only audit record (JSONL). Never contains secrets or geometry.</summary>
    public sealed class AuditRecord
    {
        public string RecordId { get; set; } = Guid.NewGuid().ToString("N");
        public string TimestampUtc { get; set; } =
            DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        public string User { get; set; } = Environment.UserName;
        public string Machine { get; set; } = Environment.MachineName;
        public string? DocumentTitle { get; set; }
        public string? DocumentPathHash { get; set; }
        public string Tool { get; set; } = "";
        public string CorrelationId { get; set; } = "";
        public string? PlanId { get; set; }
        /// <summary>"request" | "planCreated" | "approved" | "rejected" | "executed" | "rolledBack" | "error".</summary>
        public string EventKind { get; set; } = "request";
        public string? PermissionMode { get; set; }
        public int? AffectedElementCount { get; set; }
        /// <summary>Up to 100 ids; the count field carries the full number.</summary>
        public List<long>? ElementIds { get; set; }
        public string? Result { get; set; }
        public string? ErrorCode { get; set; }
        public long? DurationMs { get; set; }
        public string? ApprovedBy { get; set; }
        /// <summary>SHA-256 of the previous record line — tamper-evident hash chain.</summary>
        public string PrevSha256 { get; set; } = "";
    }

    /// <summary>Interface so handlers can be tested without a file system.</summary>
    public interface IAuditLogger
    {
        /// <summary>Appends a record; returns its RecordId. Throws on write failure — an unauditable operation must not proceed.</summary>
        string Append(AuditRecord record);
    }

    /// <summary>
    /// Append-only, hash-chained JSONL audit log, one file per day:
    /// {dataDir}\audit\audit-YYYYMMDD.jsonl
    /// </summary>
    public sealed class FileAuditLogger : IAuditLogger
    {
        private readonly string _directory;
        private readonly object _gate = new object();
        private string _lastLineHash = "";

        public FileAuditLogger(string dataDirectory)
        {
            _directory = Path.Combine(dataDirectory, "audit");
            Directory.CreateDirectory(_directory);
            _lastLineHash = ReadLastHash();
        }

        public string Append(AuditRecord record)
        {
            lock (_gate)
            {
                record.PrevSha256 = _lastLineHash;
                var line = JsonSerializer.Serialize(record, JsonDefaults.Wire);
                using (var stream = new FileStream(CurrentPath(), FileMode.Append, FileAccess.Write, FileShare.Read))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                {
                    writer.WriteLine(line);
                }
                _lastLineHash = Sha256Hex(line);
                return record.RecordId;
            }
        }

        private string CurrentPath() => Path.Combine(_directory,
            "audit-" + DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".jsonl");

        private string ReadLastHash()
        {
            try
            {
                var path = CurrentPath();
                if (!File.Exists(path)) return "";
                string? last = null;
                using (var reader = new StreamReader(path))
                {
                    string? line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (!string.IsNullOrWhiteSpace(line)) last = line;
                    }
                }
                return last == null ? "" : Sha256Hex(last);
            }
            catch (IOException)
            {
                return "";
            }
        }

        /// <summary>SHA-256 hex of one audit line; exposed for chain verification tooling and tests.</summary>
        public static string Sha256Hex(string content)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(content));
                var sb = new StringBuilder(bytes.Length * 2);
                foreach (var b in bytes) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }
    }
}
