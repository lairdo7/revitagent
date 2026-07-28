using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using RevitAgent.Contracts;
using RevitAgent.Core.Audit;
using Xunit;

namespace RevitAgent.UnitTests
{
    public class AuditLoggerTests : IDisposable
    {
        private readonly string _dir =
            Path.Combine(Path.GetTempPath(), "revitagent-audit-" + Guid.NewGuid().ToString("N"));

        [Fact]
        public void Records_are_appended_as_valid_hash_chained_jsonl()
        {
            var logger = new FileAuditLogger(_dir);
            var id1 = logger.Append(new AuditRecord { Tool = ToolNames.ExecuteApprovedPlan, EventKind = "executed", Result = "ok" });
            var id2 = logger.Append(new AuditRecord { Tool = ToolNames.GetPlan, EventKind = "request", Result = "ok" });
            Assert.NotEqual(id1, id2);

            var file = Directory.GetFiles(Path.Combine(_dir, "audit"), "*.jsonl").Single();
            var lines = File.ReadAllLines(file);
            Assert.Equal(2, lines.Length);

            var first = JsonSerializer.Deserialize<AuditRecord>(lines[0], JsonDefaults.Wire)!;
            var second = JsonSerializer.Deserialize<AuditRecord>(lines[1], JsonDefaults.Wire)!;
            Assert.Equal("", first.PrevSha256);
            Assert.Equal(FileAuditLogger.Sha256Hex(lines[0]), second.PrevSha256); // tamper-evident chain
            Assert.Equal(Environment.UserName, first.User);
        }

        [Fact]
        public void Chain_survives_logger_restart()
        {
            var first = new FileAuditLogger(_dir);
            first.Append(new AuditRecord { Tool = "t", Result = "ok" });

            var second = new FileAuditLogger(_dir); // simulates Revit restart same day
            second.Append(new AuditRecord { Tool = "t2", Result = "ok" });

            var file = Directory.GetFiles(Path.Combine(_dir, "audit"), "*.jsonl").Single();
            var lines = File.ReadAllLines(file);
            var record2 = JsonSerializer.Deserialize<AuditRecord>(lines[1], JsonDefaults.Wire)!;
            Assert.Equal(FileAuditLogger.Sha256Hex(lines[0]), record2.PrevSha256);
        }

        [Fact]
        public void Audit_records_never_contain_secret_material()
        {
            // Structural guarantee: AuditRecord simply has no field for tokens/keys.
            var names = typeof(AuditRecord).GetProperties().Select(p => p.Name.ToLowerInvariant());
            Assert.DoesNotContain(names, n => n.Contains("token") || n.Contains("secret") || n.Contains("key"));
        }

        public void Dispose()
        {
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        }
    }
}
