using System.Collections.Generic;

namespace RevitAgent.Contracts.Dtos
{
    /// <summary>Snapshot of the active Revit document.</summary>
    public sealed class DocumentInfo
    {
        public string Title { get; set; } = "";
        /// <summary>Null under DataPolicy.MetadataOnly.</summary>
        public string? PathName { get; set; }
        /// <summary>Stable SHA-256 (first 16 hex) of the full path; safe to send under any policy.</summary>
        public string PathHash { get; set; } = "";
        public bool IsWorkshared { get; set; }
        public bool IsDetached { get; set; }
        public bool IsCloudModel { get; set; }
        public bool IsFamilyDocument { get; set; }
        public bool IsModified { get; set; }
        public string RevitVersionBuild { get; set; } = "";
        public string? ActiveViewName { get; set; }
        public long? ActiveViewId { get; set; }
        /// <summary>Display unit for lengths in this document (e.g. "feetFractionalInches").</summary>
        public string LengthDisplayUnit { get; set; } = "";
        public int LoadedLinkCount { get; set; }
        public bool HasFabricationConfiguration { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }

    /// <summary>Result of revit_health_check.</summary>
    public sealed class HealthInfo
    {
        public bool RevitConnected { get; set; }
        public string? RevitVersion { get; set; }
        public string? AddinVersion { get; set; }
        public string McpServerVersion { get; set; } = "";
        public bool DocumentOpen { get; set; }
        public string? DocumentTitle { get; set; }
        public PermissionMode PermissionMode { get; set; }
        public bool WritesEnabled { get; set; }
        public string? Message { get; set; }
    }

    /// <summary>Result of revit_get_permission_state.</summary>
    public sealed class PermissionState
    {
        public PermissionMode EffectiveMode { get; set; }
        public PermissionMode MachineCeiling { get; set; }
        public bool WritesEnabled { get; set; }
        public int MaxElementsPerOperation { get; set; }
        public int LargeOperationThreshold { get; set; }
        public int PlanExpiryMinutes { get; set; }
        public DataPolicy DataPolicy { get; set; }
        public List<string>? AllowedWriteTools { get; set; }
        public List<string> DisabledTools { get; set; } = new List<string>();
    }
}
