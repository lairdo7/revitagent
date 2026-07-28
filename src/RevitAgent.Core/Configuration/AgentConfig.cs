using System.Collections.Generic;
using RevitAgent.Contracts;

namespace RevitAgent.Core.Configuration
{
    /// <summary>
    /// Agent configuration. Two layers exist on disk:
    ///  - machine: %ProgramData%\RevitAgent\config.json (admin-controlled; security ceiling)
    ///  - user:    %LOCALAPPDATA%\RevitAgent\config.user.json (may only lower privileges)
    /// See ConfigLoader for merge rules.
    /// </summary>
    public sealed class AgentConfig
    {
        public int SchemaVersion { get; set; } = 1;

        /// <summary>Requested permission mode. Effective mode = min(user, machine ceiling).</summary>
        public PermissionMode PermissionMode { get; set; } = PermissionMode.Preview;

        /// <summary>Machine-level kill switch for every write tool.</summary>
        public bool WritesEnabled { get; set; } = true;

        /// <summary>Hard cap of elements a single plan may modify.</summary>
        public int MaxElementsPerOperation { get; set; } = 200;

        /// <summary>Plans above this size require the stronger (type-the-count) confirmation UI.</summary>
        public int LargeOperationThreshold { get; set; } = 50;

        public int PlanExpiryMinutes { get; set; } = 15;

        /// <summary>Null = all write tools permitted (subject to mode); otherwise an explicit allowlist.</summary>
        public List<string>? AllowedWriteTools { get; set; }

        /// <summary>Tools disabled outright regardless of anything else.</summary>
        public List<string> DisabledTools { get; set; } = new List<string>();

        public DataPolicy DataPolicy { get; set; } = DataPolicy.MetadataOnly;

        /// <summary>"DBG" | "INF" | "WRN" | "ERR".</summary>
        public string LogLevel { get; set; } = "INF";

        /// <summary>Override log/audit directory; default %LOCALAPPDATA%\RevitAgent.</summary>
        public string? DataDirectory { get; set; }

        /// <summary>Maximum queued bridge commands before REVIT_BUSY.</summary>
        public int MaxQueueDepth { get; set; } = 16;

        /// <summary>Default per-request timeouts (ms).</summary>
        public int ReadTimeoutMs { get; set; } = 30_000;
        public int ExecuteTimeoutMs { get; set; } = 120_000;
    }
}
