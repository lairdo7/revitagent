using System.Collections.Generic;

namespace RevitAgent.Contracts.Plans
{
    /// <summary>Structured result of executing (or rolling back) a plan.</summary>
    public sealed class ExecutionReport
    {
        public string PlanId { get; set; } = "";
        public string CorrelationId { get; set; } = "";
        public string TransactionName { get; set; } = "";
        /// <summary>Final plan state after the attempt.</summary>
        public PlanState PlanState { get; set; }
        public List<ChangeOutcome> Succeeded { get; set; } = new List<ChangeOutcome>();
        public List<ChangeOutcome> Failed { get; set; } = new List<ChangeOutcome>();
        public List<PlannedSkip> Skipped { get; set; } = new List<PlannedSkip>();
        /// <summary>Revit failure messages observed during the transaction (never suppressed silently).</summary>
        public List<string> RevitWarnings { get; set; } = new List<string>();
        public ValidationResult Validation { get; set; } = new ValidationResult();
        /// <summary>True when validation failed and the whole TransactionGroup was rolled back — the model is unchanged.</summary>
        public bool RolledBack { get; set; }
        /// <summary>True when a compensating rollback plan can be generated from this operation.</summary>
        public bool RollbackAvailable { get; set; }
        /// <summary>Connector joins temporarily broken and restored to let a fabrication field change through.</summary>
        public int ConnectorLinksRestored { get; set; }
        /// <summary>Connector joins that could not be automatically restored and were left disconnected (details in RevitWarnings and the connectorsReconnected validation check).</summary>
        public int ConnectorLinksFailed { get; set; }
        /// <summary>Elements this operation created (assembly, views, schedules, sheets), verified to exist post-commit.</summary>
        public List<CreatedArtifact> Created { get; set; } = new List<CreatedArtifact>();
        public long DurationMs { get; set; }
        public string AuditRecordId { get; set; } = "";
    }

    /// <summary>One element created by an operation (spool assembly, view, schedule, sheet).</summary>
    public sealed class CreatedArtifact
    {
        public long ElementId { get; set; }
        /// <summary>"assembly" | "view3d" | "viewSection" | "schedule" | "sheet" | "viewport" | "scheduleInstance".</summary>
        public string Kind { get; set; } = "";
        public string Name { get; set; } = "";
    }

    /// <summary>Outcome for one element.</summary>
    public sealed class ChangeOutcome
    {
        public long ElementId { get; set; }
        public string FieldName { get; set; } = "";
        public string? OldValue { get; set; }
        public string? NewValue { get; set; }
        /// <summary>Post-execution re-read of the value, proving the change (or the failure).</summary>
        public string? ObservedValue { get; set; }
        public string? ErrorCode { get; set; }
        public string? ErrorMessage { get; set; }
    }

    /// <summary>Post-execution validation summary.</summary>
    public sealed class ValidationResult
    {
        public bool Passed { get; set; }
        public List<ValidationCheck> Checks { get; set; } = new List<ValidationCheck>();
    }

    /// <summary>One named validation check.</summary>
    public sealed class ValidationCheck
    {
        public string Name { get; set; } = "";
        public bool Passed { get; set; }
        public string? Detail { get; set; }
    }
}
