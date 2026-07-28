using System;
using System.Collections.Generic;

namespace RevitAgent.Contracts.Plans
{
    /// <summary>Lifecycle of an operation plan. Transitions are enforced atomically by the plan store.</summary>
    public enum PlanState
    {
        PendingApproval = 0,
        Approved = 1,
        Rejected = 2,
        Executing = 3,
        Executed = 4,
        Failed = 5,
        RolledBack = 6,
        Expired = 7,
    }

    /// <summary>
    /// A deterministic, human-reviewable description of a proposed model change.
    /// This is what the dockable pane renders and what the user approves.
    /// </summary>
    public sealed class OperationPlan
    {
        public string PlanId { get; set; } = "";
        public PlanState State { get; set; }
        public string Tool { get; set; } = "";
        /// <summary>One-line intent supplied by the caller, shown to the approver.</summary>
        public string Description { get; set; } = "";
        public string DocumentTitle { get; set; } = "";
        /// <summary>Document identity captured at proposal time; re-checked at execution.</summary>
        public string DocumentPathHash { get; set; } = "";
        public DateTimeOffset CreatedUtc { get; set; }
        public DateTimeOffset ExpiresUtc { get; set; }
        public string? ApprovedBy { get; set; }
        public DateTimeOffset? ApprovedUtc { get; set; }
        public PermissionMode RequiredPermission { get; set; }
        /// <summary>Filters/selection description used to find the targets (for the report).</summary>
        public List<string> FiltersUsed { get; set; } = new List<string>();
        public List<PlannedChange> Changes { get; set; } = new List<PlannedChange>();
        public List<PlannedSkip> Skipped { get; set; } = new List<PlannedSkip>();
        public List<string> Warnings { get; set; } = new List<string>();
        public int AffectedElementCount { get; set; }
        /// <summary>True when the plan exceeds largeOperationThreshold and needs the stronger confirmation UI.</summary>
        public bool RequiresStrongConfirmation { get; set; }
        public string CorrelationId { get; set; } = "";
        /// <summary>
        /// Non-null when this plan CREATES a spool package (assembly + views + schedule + sheet)
        /// instead of changing element fields. Members are still listed in Changes so the
        /// approval pane renders them; execution routes to the spool executor.
        /// </summary>
        public SpoolPackageSpec? SpoolPackage { get; set; }
    }

    /// <summary>One element-level change inside a plan.</summary>
    public sealed class PlannedChange
    {
        public long ElementId { get; set; }
        public string UniqueId { get; set; } = "";
        public string ElementDescription { get; set; } = "";
        /// <summary>What is being changed: parameter display name or custom-data field name.</summary>
        public string FieldName { get; set; } = "";
        /// <summary>Locale-independent identifier (BuiltInParameter name / shared GUID / customData:id).</summary>
        public string? StableFieldId { get; set; }
        public string? OldValue { get; set; }
        public string? OldDisplayValue { get; set; }
        public string? NewValue { get; set; }
        public string? NewDisplayValue { get; set; }
    }

    /// <summary>An element that matched the target but will not be modified, and why.</summary>
    public sealed class PlannedSkip
    {
        public long ElementId { get; set; }
        public string ElementDescription { get; set; } = "";
        /// <summary>Stable code from ErrorCodes (e.g. PARAMETER_READ_ONLY, OWNED_BY_OTHER_USER) or "ALREADY_TARGET_VALUE".</summary>
        public string ReasonCode { get; set; } = "";
        public string Reason { get; set; } = "";
    }
}
