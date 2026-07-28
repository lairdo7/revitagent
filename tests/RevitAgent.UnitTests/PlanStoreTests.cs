using System;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Plans;
using RevitAgent.Core.Planning;
using Xunit;

namespace RevitAgent.UnitTests
{
    public class PlanStoreTests
    {
        private static DateTimeOffset _now = new DateTimeOffset(2026, 7, 15, 12, 0, 0, TimeSpan.Zero);

        private static PlanStore NewStore() => new PlanStore(() => _now);

        private static StoredPlan NewPlan(string id = "p1", int expiryMinutes = 15)
        {
            return new StoredPlan(new OperationPlan
            {
                PlanId = id,
                State = PlanState.PendingApproval,
                DocumentPathHash = "hash",
                CreatedUtc = _now,
                ExpiresUtc = _now.AddMinutes(expiryMinutes),
            });
        }

        [Fact]
        public void Execute_before_approval_is_refused()
        {
            var store = NewStore();
            store.Register(NewPlan());
            var error = store.TryBeginExecution("p1", out _);
            Assert.Equal(ErrorCodes.PlanNotApproved, error);
        }

        [Fact]
        public void Approve_then_execute_succeeds_exactly_once()
        {
            var store = NewStore();
            store.Register(NewPlan());
            Assert.True(store.Approve("p1", "alice"));

            Assert.Null(store.TryBeginExecution("p1", out var stored));
            Assert.Equal(PlanState.Executing, stored!.Plan.State);
            Assert.Equal("alice", stored.Plan.ApprovedBy);

            // Duplicate submission (threat T2 / duplicate command test case).
            Assert.Equal(ErrorCodes.PlanAlreadyExecuted, store.TryBeginExecution("p1", out _));
        }

        [Fact]
        public void Executed_plans_cannot_be_reused()
        {
            var store = NewStore();
            store.Register(NewPlan());
            store.Approve("p1", "alice");
            store.TryBeginExecution("p1", out _);
            store.CompleteExecution("p1", PlanState.Executed, new[] { new UndoRecord { ElementId = 1 } });

            Assert.Equal(ErrorCodes.PlanAlreadyExecuted, store.TryBeginExecution("p1", out _));
        }

        [Fact]
        public void Expired_approval_cannot_execute()
        {
            var store = NewStore();
            store.Register(NewPlan(expiryMinutes: 15));
            store.Approve("p1", "alice");
            _now = _now.AddMinutes(16);
            Assert.Equal(ErrorCodes.PlanExpired, store.TryBeginExecution("p1", out _));
            _now = _now.AddMinutes(-16);
        }

        [Fact]
        public void Rejected_plan_cannot_execute_or_be_reapproved()
        {
            var store = NewStore();
            store.Register(NewPlan());
            Assert.True(store.Reject("p1"));
            Assert.False(store.Approve("p1", "alice"));
            Assert.Equal(ErrorCodes.PlanNotApproved, store.TryBeginExecution("p1", out _));
        }

        [Fact]
        public void Unknown_plan_reports_not_found()
        {
            var store = NewStore();
            Assert.Equal(ErrorCodes.PlanNotFound, store.TryBeginExecution("nope", out _));
        }

        [Fact]
        public void Approval_cannot_be_double_granted()
        {
            var store = NewStore();
            store.Register(NewPlan());
            Assert.True(store.Approve("p1", "alice"));
            Assert.False(store.Approve("p1", "mallory"));
            store.TryBeginExecution("p1", out var stored);
            Assert.Equal("alice", stored!.Plan.ApprovedBy);
        }

        [Fact]
        public void Rollback_source_is_latest_executed_plan_with_undo_data_for_the_same_document()
        {
            var store = NewStore();
            var a = NewPlan("a");
            var b = NewPlan("b");
            b.Plan.DocumentPathHash = "otherDoc";
            store.Register(a);
            store.Register(b);
            foreach (var id in new[] { "a", "b" })
            {
                store.Approve(id, "alice");
                store.TryBeginExecution(id, out _);
                store.CompleteExecution(id, PlanState.Executed, new[] { new UndoRecord { ElementId = 7 } });
            }

            var last = store.GetLastExecuted("hash");
            Assert.NotNull(last);
            Assert.Equal("a", last!.Plan.PlanId);
            Assert.Null(store.GetLastExecuted("unknownDoc"));
        }

        [Fact]
        public void CompleteExecution_with_the_stored_plans_own_undo_list_keeps_the_records()
        {
            // Regression: ExecutePlanHandler used to pass stored.UndoRecords (the same list
            // reference) into CompleteExecution, whose Clear-then-AddRange erased every
            // record — GetLastExecuted then never found anything and rollback was dead.
            var store = NewStore();
            var plan = NewPlan();
            store.Register(plan);
            store.Approve("p1", "alice");
            store.TryBeginExecution("p1", out var stored);
            stored!.UndoRecords.Add(new UndoRecord { ElementId = 42, OldRawValue = "5" });

            store.CompleteExecution("p1", PlanState.Executed, stored.UndoRecords);

            Assert.Single(stored.UndoRecords);
            Assert.Equal(42, stored.UndoRecords[0].ElementId);
            Assert.NotNull(store.GetLastExecuted("hash"));
        }

        [Fact]
        public void CompleteExecution_with_a_lazy_enumerable_over_the_same_list_keeps_the_records()
        {
            var store = NewStore();
            store.Register(NewPlan());
            store.Approve("p1", "alice");
            store.TryBeginExecution("p1", out var stored);
            stored!.UndoRecords.Add(new UndoRecord { ElementId = 7 });

            // A Where/Select over the backing list is NOT reference-equal but still lazily
            // reads the list being cleared — materialization must happen before Clear.
            store.CompleteExecution("p1", PlanState.Executed,
                System.Linq.Enumerable.Where(stored.UndoRecords, _ => true));

            Assert.Single(stored.UndoRecords);
            Assert.Equal(7, stored.UndoRecords[0].ElementId);
        }

        [Fact]
        public void Plans_without_undo_records_are_not_rollback_candidates()
        {
            // Spool packages (creation ops) complete with no undo records; they must not
            // shadow an earlier reversible plan as the rollback source.
            var store = NewStore();
            var fieldChange = NewPlan("field");
            var spool = NewPlan("spool");
            store.Register(fieldChange);
            store.Register(spool);

            store.Approve("field", "alice");
            store.TryBeginExecution("field", out var storedField);
            storedField!.UndoRecords.Add(new UndoRecord { ElementId = 1 });
            store.CompleteExecution("field", PlanState.Executed, storedField.UndoRecords);

            _now = _now.AddMinutes(1);
            store.Approve("spool", "alice");
            store.TryBeginExecution("spool", out _);
            store.CompleteExecution("spool", PlanState.Executed, null);
            _now = _now.AddMinutes(-1);

            var last = store.GetLastExecuted("hash");
            Assert.NotNull(last);
            Assert.Equal("field", last!.Plan.PlanId);
        }

        [Fact]
        public void State_change_events_fire_for_ui_and_pipe_push()
        {
            var store = NewStore();
            int registered = 0, changed = 0;
            store.PlanRegistered += _ => registered++;
            store.PlanStateChanged += _ => changed++;
            store.Register(NewPlan());
            store.Approve("p1", "alice");
            store.Reject("p1"); // no-op (already approved is rejectable) — counts if allowed
            Assert.Equal(1, registered);
            Assert.True(changed >= 1);
        }
    }
}
