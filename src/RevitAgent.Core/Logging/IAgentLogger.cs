using System;

namespace RevitAgent.Core.Logging
{
    /// <summary>
    /// Minimal logging abstraction used inside the Revit process. Deliberately not a
    /// third-party framework: Revit loads all add-ins into one context, and version
    /// conflicts on common logging packages are a leading cause of add-in breakage
    /// (ADR-001 D9).
    /// </summary>
    public interface IAgentLogger
    {
        void Debug(string message, string? correlationId = null);
        void Info(string message, string? correlationId = null);
        void Warn(string message, string? correlationId = null);
        void Error(string message, Exception? exception = null, string? correlationId = null);
    }

    /// <summary>No-op logger for tests.</summary>
    public sealed class NullAgentLogger : IAgentLogger
    {
        public static readonly NullAgentLogger Instance = new NullAgentLogger();
        public void Debug(string message, string? correlationId = null) { }
        public void Info(string message, string? correlationId = null) { }
        public void Warn(string message, string? correlationId = null) { }
        public void Error(string message, Exception? exception = null, string? correlationId = null) { }
    }
}
