using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using RevitAgent.Contracts.Plans;

namespace RevitAgent.Addin.UI
{
    /// <summary>
    /// ViewModel for the approval pane. All mutations arrive via OnPlanRegistered /
    /// OnPlanStateChanged, already marshalled to the UI dispatcher by the coordinator.
    /// Approval decisions flow OUT through the injected callbacks — this class never
    /// touches the Revit API or the pipe. Only one plan is shown for decision at a time;
    /// additional plans registered while one is pending are queued and shown in turn as
    /// each prior plan resolves (approved+executed, rejected, or expired).
    /// </summary>
    public sealed class AgentPaneViewModel : INotifyPropertyChanged
    {
        private readonly Action<string> _approve;
        private readonly Action<string> _reject;
        private readonly Queue<OperationPlan> _queue = new Queue<OperationPlan>();
        private OperationPlan? _currentPlan;
        private string _confirmCountText = "";
        private string _statusText = "Waiting for a connection from the MCP server…";

        public AgentPaneViewModel(Action<string> approve, Action<string> reject)
        {
            _approve = approve;
            _reject = reject;
            ApproveCommand = new RelayCommand(Approve, CanApprove);
            RejectCommand = new RelayCommand(Reject, () => _currentPlan != null);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public ObservableCollection<PlannedChange> Changes { get; } = new ObservableCollection<PlannedChange>();
        public ObservableCollection<PlannedSkip> Skipped { get; } = new ObservableCollection<PlannedSkip>();
        public ObservableCollection<string> History { get; } = new ObservableCollection<string>();

        public RelayCommand ApproveCommand { get; }
        public RelayCommand RejectCommand { get; }

        public string StatusText
        {
            get => _statusText;
            set { _statusText = value; Raise(nameof(StatusText)); }
        }

        public string ConfirmCountText
        {
            get => _confirmCountText;
            set { _confirmCountText = value; Raise(nameof(ConfirmCountText)); ApproveCommand.RaiseCanExecuteChanged(); }
        }

        public bool HasPlan => _currentPlan != null;
        public string PlanDescription => _currentPlan?.Description ?? "";
        public string PlanTool => _currentPlan == null ? "" : FriendlyToolName(_currentPlan.Tool);
        public string PlanSummary => _currentPlan == null
            ? ""
            : $"{_currentPlan.Changes.Count} change(s), {_currentPlan.Skipped.Count} skipped — document '{_currentPlan.DocumentTitle}' — expires {_currentPlan.ExpiresUtc.ToLocalTime():HH:mm}";
        public string PlanWarnings => _currentPlan == null ? "" : string.Join("\n", _currentPlan.Warnings);
        public bool RequiresStrongConfirmation => _currentPlan?.RequiresStrongConfirmation ?? false;
        public string StrongConfirmationHint => _currentPlan == null
            ? ""
            : $"Large operation: type the affected element count ({_currentPlan.AffectedElementCount}) to enable Approve.";

        public int QueuedCount => _queue.Count;
        public bool HasQueuedPlans => _queue.Count > 0;
        public string QueueStatusText => _queue.Count switch
        {
            0 => "",
            1 => "1 more plan waiting behind this one",
            _ => $"{_queue.Count} more plans waiting behind this one",
        };

        public void OnPlanRegistered(OperationPlan plan)
        {
            if (_currentPlan != null)
            {
                _queue.Enqueue(plan);
                StatusText = $"Plan {Short(plan.PlanId)} queued ({_queue.Count} waiting) — decide on {Short(_currentPlan.PlanId)} first.";
                RaiseQueueProperties();
                return;
            }
            ShowPlan(plan);
        }

        public void OnPlanStateChanged(OperationPlan plan)
        {
            History.Insert(0, $"{DateTime.Now:HH:mm:ss}  {plan.State}  {Short(plan.PlanId)}  {Truncate(plan.Description, 60)}");
            if (History.Count > 200) History.RemoveAt(History.Count - 1);

            if (_currentPlan?.PlanId == plan.PlanId &&
                plan.State != PlanState.PendingApproval && plan.State != PlanState.Approved)
            {
                _currentPlan = null;
                Changes.Clear();
                Skipped.Clear();
                if (_queue.Count > 0)
                {
                    ShowPlan(_queue.Dequeue());
                    RaiseQueueProperties();
                }
                else
                {
                    StatusText = $"Plan {Short(plan.PlanId)} finished: {plan.State}.";
                    RaisePlanProperties();
                }
            }
            else if (_currentPlan?.PlanId == plan.PlanId && plan.State == PlanState.Approved)
            {
                StatusText = $"Plan {Short(plan.PlanId)} approved — waiting for Claude to execute it.";
                RaisePlanProperties();
            }
        }

        private void ShowPlan(OperationPlan plan)
        {
            _currentPlan = plan;
            ConfirmCountText = "";
            Changes.Clear();
            foreach (var change in plan.Changes) Changes.Add(change);
            Skipped.Clear();
            foreach (var skip in plan.Skipped) Skipped.Add(skip);
            StatusText = $"Plan {Short(plan.PlanId)} awaits your decision.";
            RaisePlanProperties();
        }

        private static string FriendlyToolName(string tool) => tool switch
        {
            "revit_propose_parameter_change" => "Parameter change",
            "revit_propose_fabrication_field_change" => "Fabrication field change",
            "revit_propose_spool_package" => "Spool package creation",
            "revit_execute_approved_plan" => "Rollback",
            _ => tool,
        };

        private bool CanApprove()
        {
            if (_currentPlan == null || _currentPlan.State != PlanState.PendingApproval) return false;
            if (_currentPlan.Changes.Count == 0) return false;
            if (!_currentPlan.RequiresStrongConfirmation) return true;
            return ConfirmCountText.Trim() ==
                   _currentPlan.AffectedElementCount.ToString(CultureInfo.InvariantCulture);
        }

        private void Approve()
        {
            if (_currentPlan != null) _approve(_currentPlan.PlanId);
        }

        private void Reject()
        {
            if (_currentPlan != null) _reject(_currentPlan.PlanId);
        }

        private void RaisePlanProperties()
        {
            foreach (var name in new[]
            {
                nameof(HasPlan), nameof(PlanDescription), nameof(PlanTool), nameof(PlanSummary),
                nameof(PlanWarnings), nameof(RequiresStrongConfirmation), nameof(StrongConfirmationHint),
            }) Raise(name);
            ApproveCommand.RaiseCanExecuteChanged();
            RejectCommand.RaiseCanExecuteChanged();
        }

        private void RaiseQueueProperties()
        {
            Raise(nameof(QueuedCount));
            Raise(nameof(HasQueuedPlans));
            Raise(nameof(QueueStatusText));
        }

        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        private static string Short(string id) => id.Length > 8 ? id.Substring(0, 8) : id;
        private static string Truncate(string s, int max) => s.Length <= max ? s : s.Substring(0, max - 1) + "…";
    }
}
