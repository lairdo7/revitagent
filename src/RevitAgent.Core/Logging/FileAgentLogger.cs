using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace RevitAgent.Core.Logging
{
    /// <summary>Thread-safe rolling (per-day) file logger.</summary>
    public sealed class FileAgentLogger : IAgentLogger, IDisposable
    {
        private readonly string _directory;
        private readonly string _prefix;
        private readonly string _minLevel;
        private readonly object _gate = new object();
        private static readonly string[] LevelOrder = { "DBG", "INF", "WRN", "ERR" };

        public FileAgentLogger(string directory, string filePrefix, string minLevel = "INF")
        {
            _directory = directory;
            _prefix = filePrefix;
            _minLevel = minLevel;
            Directory.CreateDirectory(directory);
        }

        public void Debug(string message, string? correlationId = null) => Write("DBG", message, null, correlationId);
        public void Info(string message, string? correlationId = null) => Write("INF", message, null, correlationId);
        public void Warn(string message, string? correlationId = null) => Write("WRN", message, null, correlationId);
        public void Error(string message, Exception? exception = null, string? correlationId = null)
            => Write("ERR", message, exception, correlationId);

        private void Write(string level, string message, Exception? ex, string? correlationId)
        {
            if (Array.IndexOf(LevelOrder, level) < Array.IndexOf(LevelOrder, _minLevel)) return;
            var sb = new StringBuilder();
            sb.Append(DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
            sb.Append(' ').Append(level);
            if (!string.IsNullOrEmpty(correlationId)) sb.Append(" [").Append(correlationId).Append(']');
            sb.Append(' ').Append(message.Replace('\n', ' ').Replace('\r', ' '));
            if (ex != null) sb.Append(" | ").Append(ex.GetType().Name).Append(": ").Append(ex.Message);

            var path = Path.Combine(_directory,
                _prefix + "-" + DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log");
            lock (_gate)
            {
                try
                {
                    using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
                    using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                    {
                        writer.WriteLine(sb.ToString());
                    }
                }
                catch (IOException)
                {
                    // Diagnostic logging must never take down the host process.
                }
            }
        }

        public void Dispose() { }
    }
}
