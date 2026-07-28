using System;
using System.Collections.Generic;
using System.Linq;
using RevitAgent.Contracts.Plans;

namespace RevitAgent.Core.Planning
{
    /// <summary>Recorded pre-change value used to build a compensating rollback plan.</summary>
    public sealed class UndoRecord
    {
        public long ElementId { get; set; }
        public string UniqueId { get; set; } = "";
        public string FieldName { get; set; } = "";
        public string? StableFieldId { get; set; }
        /// <summary>
        /// Raw old value in Revit-internal invariant form (string content, integer, or
        /// internal-unit double). Rollback re-applies it directly, driven by the
        /// parameter's storage type — no unit conversion is repeated.
        /// </summary>
        public string? OldRawValue { get; set; }
    }

    /// <summary>A plan plus its server-side execution state and undo data.</summary>
    public sealed class StoredPlan
    {
        public OperationPlan Plan { get; }
        public List<UndoRecord> UndoRecords { get; } = new List<UndoRecord>();
        /// <summary>Set when this plan is a compensating rollback of another plan.</summary>
        public string? RollbackOfPlanId { get; set; }
        public DateTimeOffset? ExecutedUtc { get; set; }

        public StoredPlan(OperationPlan plan) => Plan = plan;
    }

    /// <summary>UI notification surface (dockable pane subscribes; add-in marshals to its dispatcher).</summary>
    public interface IPlanEvents
    {
        event Action<OperationPlan>? PlanRegistered;
        event Action<OperationPlan>? PlanStateChanged;
    }

    /// <summary>
    /// Authoritative, thread-safe plan registry (ADR-001 D7).
    /// Only the UI approval path may call Approve — the bridge never routes an
    /// approval request from the MCP side to this method.
    /// </summary>
    public sealed class PlanStore : IPlanEvents
    {
        private readonly object _gate = new object();
        private readonly Dictionary<string, StoredPlan> _plans = new Dictionary<string, StoredPlan>(StringComparer.Ordinal);
        private readonly Func<DateTimeOffset> _clock;

        public event Action<OperationPlan>? PlanRegistered;
        public event Action<OperationPlan>? PlanStateChanged;

        public PlanStore() : this(() => DateTimeOffset.UtcNow) { }

        /// <summary>Test seam: injectable clock.</summary>
        public PlanStore(Func<DateTimeOffset> clock) => _clock = clock;

        public void Register(StoredPlan stored)
        {
            lock (_gate)
            {
                _plans[stored.Plan.PlanId] = stored;
            }
            PlanRegistered?.Invoke(stored.Plan);
        }

        public StoredPlan? TryGet(string planId)
        {
            lock (_gate)
            {
                if (!_plans.TryGetValue(planId, out var stored)) return null;
                ExpireIfNeeded(stored);
                return stored;
            }
        }

        /// <summary>Human approval from the dockable pane. Returns false when the plan is not approvable.</summary>
        public bool Approve(string planId, string approver)
        {
            StoredPlan? stored;
            lock (_gate)
            {
                if (!_plans.TryGetValue(planId, out stored)) return false;
                ExpireIfNeeded(stored);
                if (stored.Plan.State != PlanState.PendingApproval) return false;
                stored.Plan.State = PlanState.Approved;
                stored.Plan.ApprovedBy = approver;
                stored.Plan.ApprovedUtc = _clock();
            }
            PlanStateChanged?.Invoke(stored.Plan);
            return true;
        }

        public bool Reject(string planId)
        {
            StoredPlan? stored;
            lock (_gate)
            {
                if (!_plans.TryGetValue(planId, out stored)) return false;
                if (stored.Plan.State != PlanState.PendingApproval && stored.Plan.State != PlanState.Approved) return false;
                stored.Plan.State = PlanState.Rejected;
            }
            PlanStateChanged?.Invoke(stored.Plan);
            return true;
        }

        /// <summary>
        /// Atomic Approved → Executing transition. Exactly one caller can win, which is
        /// what makes duplicate execute_approved_plan submissions safe.
        /// Returns the blocking condition as an error-code string, or null on success.
        /// </summary>
        public string? TryBeginExecution(string planId, out StoredPlan? stored)
        {
            lock (_gate)
            {
                if (!_plans.TryGetValue(planId, out stored)) return Contracts.ErrorCodes.PlanNotFound;
                ExpireIfNeeded(stored);
                switch (stored.Plan.State)
                {
                    case PlanState.PendingApproval:
                    case PlanState.Rejected:
                        return Contracts.ErrorCodes.PlanNotApproved;
                    case PlanState.Expired:
                        return Contracts.ErrorCodes.PlanExpired;
                    case PlanState.Executing:
                    case PlanState.Executed:
                    case PlanState.RolledBack:
                    case PlanState.Failed:
                        return Contracts.ErrorCodes.PlanAlreadyExecuted;
                    case PlanState.Approved:
                        stored.Plan.State = PlanState.Executing;
                        break;
                }
            }
            PlanStateChanged?.Invoke(stored!.Plan);
            return null;
        }

        /// <summary>Finalizes a plan after execution (Executed, Failed, or RolledBack).</summary>
        public void CompleteExecution(string planId, PlanState finalState, IEnumerable<UndoRecord>? undoRecords)
        {
            StoredPlan? stored;
            lock (_gate)
            {
                if (!_plans.TryGetValue(planId, out stored)) return;
                stored.Plan.State = finalState;
                stored.ExecutedUtc = _clock();
                if (undoRecords != null && !ReferenceEquals(undoRecords, stored.UndoRecords))
                {
                    // Materialize BEFORE Clear: the caller may pass a lazy enumerable built
                    // over stored.UndoRecords itself — Clear-then-AddRange over the same
                    // backing list silently produces an empty result and kills rollback.
                    var records = undoRecords.ToList();
                    stored.UndoRecords.Clear();
                    stored.UndoRecords.AddRange(records);
                }
            }
            PlanStateChanged?.Invoke(stored.Plan);
        }

        /// <summary>Most recent successfully executed plan for a document, for rollback.</summary>
        public StoredPlan? GetLastExecuted(string documentPathHash)
        {
            lock (_gate)
            {
                return _plans.Values
                    .Where(p => p.Plan.State == PlanState.Executed
                                && p.Plan.DocumentPathHash == documentPathHash
                                && p.UndoRecords.Count > 0
                                && p.RollbackOfPlanId == null)
                    .OrderByDescending(p => p.ExecutedUtc ?? DateTimeOffset.MinValue)
                    .FirstOrDefault();
            }
        }

        /// <summary>All plans, newest first (pane history).</summary>
        public IReadOnlyList<OperationPlan> Snapshot()
        {
            lock (_gate)
            {
                foreach (var s in _plans.Values) ExpireIfNeeded(s);
                return _plans.Values.Select(p => p.Plan)
                    .OrderByDescending(p => p.CreatedUtc).ToList();
            }
        }

        private void ExpireIfNeeded(StoredPlan stored)
        {
            if ((stored.Plan.State == PlanState.PendingApproval || stored.Plan.State == PlanState.Approved)
                && _clock() > stored.Plan.ExpiresUtc)
            {
                stored.Plan.State = PlanState.Expired;
            }
        }
    }
}
