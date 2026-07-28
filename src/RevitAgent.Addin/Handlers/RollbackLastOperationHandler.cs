using System;
using System.Linq;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitAgent.Addin.Bridge;
using RevitAgent.Addin.Services;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Plans;
using RevitAgent.Core.Planning;

namespace RevitAgent.Addin.Handlers
{
    /// <summary>
    /// revit_rollback_last_operation — read-only. Builds a compensating plan from the
    /// undo records of the most recent executed operation on the active document.
    /// The plan requires normal pane approval and revit_execute_approved_plan.
    /// </summary>
    public sealed class RollbackLastOperationHandler : IBridgeCommandHandler
    {
        public string ToolName => ToolNames.RollbackLastOperation;
        public bool IsWrite => false;

        public object Execute(UIApplication app, JsonElement? args, CommandContext context)
        {
            var uidoc = DocumentInfoBuilder.RequireActiveDocument(app);
            var doc = uidoc.Document;
            var pathHash = DocumentInfoBuilder.PathHash(doc);

            var original = context.Plans.GetLastExecuted(pathHash)
                ?? throw new BridgeException(ErrorCodes.NothingToRollBack,
                    "No reversible RevitAgent operation exists for this document in this session " +
                    "(rollback data does not survive closing Revit).");

            var plan = new OperationPlan
            {
                PlanId = Guid.NewGuid().ToString("N"),
                State = PlanState.PendingApproval,
                Tool = ToolNames.ExecuteApprovedPlan,
                Description = $"ROLLBACK of: {original.Plan.Description}",
                DocumentTitle = doc.Title,
                DocumentPathHash = pathHash,
                CreatedUtc = DateTimeOffset.UtcNow,
                ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(context.Config.PlanExpiryMinutes),
                RequiredPermission = original.Plan.RequiredPermission,
                FiltersUsed = { $"undo records of plan {original.Plan.PlanId}" },
                CorrelationId = context.CorrelationId,
            };

            foreach (var undo in original.UndoRecords)
            {
                var element = doc.GetElement(undo.UniqueId);
                if (element == null || undo.StableFieldId == null)
                {
                    plan.Skipped.Add(new PlannedSkip
                    {
                        ElementId = undo.ElementId,
                        ElementDescription = undo.FieldName,
                        ReasonCode = ErrorCodes.StaleElementId,
                        Reason = "The element no longer exists; its change cannot be reversed.",
                    });
                    continue;
                }
                string? currentRaw;
                if (FabricationFieldAccessor.IsFabricationStableId(undo.StableFieldId))
                {
                    if (element is not FabricationPart part)
                    {
                        plan.Skipped.Add(new PlannedSkip
                        {
                            ElementId = undo.ElementId,
                            ElementDescription = SummaryBuilder.Describe(doc, element),
                            ReasonCode = ErrorCodes.NotAFabricationPart,
                            Reason = "The element is no longer a FabricationPart.",
                        });
                        continue;
                    }
                    currentRaw = FabricationFieldAccessor.ReadRaw(part, FabricationFieldAccessor.FieldFromStableId(undo.StableFieldId));
                }
                else
                {
                    var parameter = ParameterResolver.ResolveByStableId(element, undo.StableFieldId);
                    if (parameter == null || parameter.IsReadOnly)
                    {
                        plan.Skipped.Add(new PlannedSkip
                        {
                            ElementId = undo.ElementId,
                            ElementDescription = SummaryBuilder.Describe(doc, element),
                            ReasonCode = ErrorCodes.ParameterNotFound,
                            Reason = "The parameter is no longer writable on this element.",
                        });
                        continue;
                    }
                    currentRaw = ParameterReader.ReadRaw(parameter);
                }
                if (string.Equals(currentRaw, undo.OldRawValue, StringComparison.Ordinal))
                {
                    plan.Skipped.Add(new PlannedSkip
                    {
                        ElementId = undo.ElementId,
                        ElementDescription = SummaryBuilder.Describe(doc, element),
                        ReasonCode = "ALREADY_TARGET_VALUE",
                        Reason = "The value already equals the pre-operation value.",
                    });
                    continue;
                }
                plan.Changes.Add(new PlannedChange
                {
                    ElementId = undo.ElementId,
                    UniqueId = undo.UniqueId,
                    ElementDescription = SummaryBuilder.Describe(doc, element),
                    FieldName = undo.FieldName,
                    StableFieldId = undo.StableFieldId,
                    OldValue = currentRaw,
                    NewValue = undo.OldRawValue,
                    NewDisplayValue = undo.OldRawValue,
                });
            }

            plan.AffectedElementCount = plan.Changes.Count;
            plan.RequiresStrongConfirmation = plan.Changes.Count > context.Config.LargeOperationThreshold;
            if (plan.Changes.Count == 0)
                plan.Warnings.Add("Nothing to reverse: every original change was already back at its old value or is stale.");

            context.Plans.Register(new StoredPlan(plan) { RollbackOfPlanId = original.Plan.PlanId });
            context.AuditPlanId = plan.PlanId;
            context.AuditElementCount = plan.Changes.Count;
            context.AuditElementIds = plan.Changes.Select(c => c.ElementId).ToList();
            return plan;
        }
    }
}
