using System;
using RevitAgent.Addin.UI;
using RevitAgent.Contracts.Plans;
using Xunit;

namespace RevitAgent.UnitTests
{
    /// <summary>
    /// Covers the pane's single-current-plan-plus-queue behavior. A prior version overwrote
    /// _currentPlan whenever a second plan was registered while the first was still pending,
    /// orphaning it in PlanStore with nothing on screen referencing it — reproduced live
    /// 2026-07-15 (propose A, propose B before deciding A, reject B, pane went blank even
    /// though A was still PendingApproval server-side).
    /// </summary>
    public class AgentPaneViewModelTests
    {
        private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 7, 15, 12, 0, 0, TimeSpan.Zero);

        private static OperationPlan NewPlan(string id) => new OperationPlan
        {
            PlanId = id,
            State = PlanState.PendingApproval,
            Tool = "revit_propose_fabrication_field_change",
            Description = $"plan {id}",
            DocumentTitle = "doc",
            DocumentPathHash = "hash",
            CreatedUtc = Now,
            ExpiresUtc = Now.AddMinutes(15),
            Changes = { new PlannedChange { ElementId = 1, ElementDescription = "el" } },
        };

        private static AgentPaneViewModel NewViewModel() => new AgentPaneViewModel(_ => { }, _ => { });

        [Fact]
        public void Second_plan_registered_while_first_pending_is_queued_not_dropped()
        {
            var vm = NewViewModel();
            var a = NewPlan("a");
            var b = NewPlan("b");

            vm.OnPlanRegistered(a);
            Assert.Equal("plan a", vm.PlanDescription);
            Assert.False(vm.HasQueuedPlans);

            vm.OnPlanRegistered(b);

            // Still showing A — B must not have overwritten it.
            Assert.Equal("plan a", vm.PlanDescription);
            Assert.True(vm.HasQueuedPlans);
            Assert.Equal(1, vm.QueuedCount);
        }

        [Fact]
        public void Queued_plan_is_shown_automatically_once_current_plan_is_rejected()
        {
            var vm = NewViewModel();
            var a = NewPlan("a");
            var b = NewPlan("b");
            vm.OnPlanRegistered(a);
            vm.OnPlanRegistered(b);

            a.State = PlanState.Rejected;
            vm.OnPlanStateChanged(a);

            // B must now be current — not an empty pane, per the live repro.
            Assert.True(vm.HasPlan);
            Assert.Equal("plan b", vm.PlanDescription);
            Assert.False(vm.HasQueuedPlans);
        }

        [Fact]
        public void Queued_plan_is_shown_automatically_once_current_plan_finishes_executing()
        {
            var vm = NewViewModel();
            var a = NewPlan("a");
            var b = NewPlan("b");
            vm.OnPlanRegistered(a);
            vm.OnPlanRegistered(b);

            a.State = PlanState.Executed;
            vm.OnPlanStateChanged(a);

            Assert.Equal("plan b", vm.PlanDescription);
        }

        [Fact]
        public void Pane_goes_idle_when_last_plan_resolves_with_nothing_queued()
        {
            var vm = NewViewModel();
            var a = NewPlan("a");
            vm.OnPlanRegistered(a);

            a.State = PlanState.Rejected;
            vm.OnPlanStateChanged(a);

            Assert.False(vm.HasPlan);
            Assert.False(vm.HasQueuedPlans);
        }

        [Fact]
        public void Approved_state_does_not_advance_the_queue()
        {
            var vm = NewViewModel();
            var a = NewPlan("a");
            var b = NewPlan("b");
            vm.OnPlanRegistered(a);
            vm.OnPlanRegistered(b);

            a.State = PlanState.Approved;
            vm.OnPlanStateChanged(a);

            // Approved plans are still "current" — awaiting execution, not resolved.
            Assert.Equal("plan a", vm.PlanDescription);
            Assert.True(vm.HasQueuedPlans);
        }

        [Fact]
        public void Three_plans_queue_and_drain_in_order()
        {
            var vm = NewViewModel();
            var a = NewPlan("a");
            var b = NewPlan("b");
            var c = NewPlan("c");
            vm.OnPlanRegistered(a);
            vm.OnPlanRegistered(b);
            vm.OnPlanRegistered(c);
            Assert.Equal(2, vm.QueuedCount);

            a.State = PlanState.Rejected;
            vm.OnPlanStateChanged(a);
            Assert.Equal("plan b", vm.PlanDescription);
            Assert.Equal(1, vm.QueuedCount);

            b.State = PlanState.Executed;
            vm.OnPlanStateChanged(b);
            Assert.Equal("plan c", vm.PlanDescription);
            Assert.Equal(0, vm.QueuedCount);
        }

        [Fact]
        public void Approve_command_targets_the_currently_shown_plan_not_a_queued_one()
        {
            string? approved = null;
            var vm = new AgentPaneViewModel(id => approved = id, _ => { });
            var a = NewPlan("a");
            var b = NewPlan("b");
            vm.OnPlanRegistered(a);
            vm.OnPlanRegistered(b);

            vm.ApproveCommand.Execute(null);

            Assert.Equal("a", approved);
        }
    }
}
