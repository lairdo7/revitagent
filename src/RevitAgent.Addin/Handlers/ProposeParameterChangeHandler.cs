using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitAgent.Addin.Bridge;
using RevitAgent.Addin.Services;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Plans;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Planning;
using RevitAgent.Core.Validation;

namespace RevitAgent.Addin.Handlers
{
    /// <summary>
    /// revit_propose_parameter_change — pure read. Resolves targets, computes per-element
    /// old→new values and skip reasons, registers an approval-gated plan, and returns
    /// the dry-run report. Nothing is modified.
    /// </summary>
    public sealed class ProposeParameterChangeHandler : IBridgeCommandHandler
    {
        private readonly ElementQueryService _query = new ElementQueryService();

        public string ToolName => ToolNames.ProposeParameterChange;
        /// <summary>Proposing is read-only; classified as write=false so it works in Preview mode.</summary>
        public bool IsWrite => false;

        public object Execute(UIApplication app, JsonElement? args, CommandContext context)
        {
            var parsed = context.ParseArgs<ProposeParameterChangeArgs>(args);
            var validation = ProposalValidator.Validate(parsed);
            if (validation != null)
                throw new BridgeException(validation.Code, validation.Message, validation.Detail);

            if (context.EffectiveMode < PermissionMode.Preview)
                throw new BridgeException(ErrorCodes.PermissionDenied,
                    $"Permission mode is {context.EffectiveMode}; Preview or higher is required to create plans.");

            var uidoc = DocumentInfoBuilder.RequireActiveDocument(app);
            var doc = uidoc.Document;

            var targets = ResolveTargets(uidoc, parsed, out var filtersUsed);
            if (targets.Count == 0)
                throw new BridgeException(ErrorCodes.ElementNotFound, "The target selector matched no elements.");
            if (targets.Count > context.Config.MaxElementsPerOperation)
                throw new BridgeException(ErrorCodes.LimitExceeded,
                    $"The target matches {targets.Count} elements; the configured limit is " +
                    $"{context.Config.MaxElementsPerOperation} per operation. Narrow the filter or raise the limit in configuration.");

            var plan = new OperationPlan
            {
                PlanId = Guid.NewGuid().ToString("N"),
                State = PlanState.PendingApproval,
                Tool = ToolName,
                Description = parsed.Description,
                DocumentTitle = doc.Title,
                DocumentPathHash = DocumentInfoBuilder.PathHash(doc),
                CreatedUtc = DateTimeOffset.UtcNow,
                ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(context.Config.PlanExpiryMinutes),
                RequiredPermission = PermissionMode.StandardEdit,
                FiltersUsed = filtersUsed,
                CorrelationId = context.CorrelationId,
            };

            foreach (var element in targets)
            {
                BuildChangeOrSkip(doc, element, parsed, plan);
            }

            plan.AffectedElementCount = plan.Changes.Count;
            plan.RequiresStrongConfirmation = plan.Changes.Count > context.Config.LargeOperationThreshold;
            if (plan.Changes.Count == 0)
                plan.Warnings.Add("Every matched element was skipped — there is nothing to execute. See the skip reasons.");

            context.Plans.Register(new StoredPlan(plan));

            // Bring the approval pane to the user's attention (best effort).
            try { app.GetDockablePane(UI.AgentPaneProvider.PaneId)?.Show(); }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { }

            context.AuditPlanId = plan.PlanId;
            context.AuditElementCount = plan.Changes.Count;
            context.AuditElementIds = plan.Changes.Select(c => c.ElementId).ToList();
            context.AuditDocumentTitle = doc.Title;
            context.AuditDocumentPathHash = plan.DocumentPathHash;
            context.Audit.Append(new AuditRecord
            {
                Tool = ToolName,
                CorrelationId = context.CorrelationId,
                EventKind = "planCreated",
                PlanId = plan.PlanId,
                DocumentTitle = doc.Title,
                DocumentPathHash = plan.DocumentPathHash,
                AffectedElementCount = plan.Changes.Count,
                PermissionMode = context.EffectiveMode.ToString(),
                Result = "ok",
            });

            return plan;
        }

        private List<Element> ResolveTargets(UIDocument uidoc, ProposeParameterChangeArgs args, out List<string> filtersUsed)
        {
            var doc = uidoc.Document;
            if (args.Target.ElementIds is { Count: > 0 })
            {
                filtersUsed = new List<string> { $"explicit elementIds ({args.Target.ElementIds.Count})" };
                var elements = new List<Element>();
                foreach (var id in args.Target.ElementIds)
                {
                    var element = doc.GetElement(new ElementId(id));
                    if (element == null)
                        throw new BridgeException(ErrorCodes.StaleElementId,
                            $"Element id {id} does not exist in '{doc.Title}'. Re-query before proposing.");
                    elements.Add(element);
                }
                return elements;
            }
            if (args.Target.UseCurrentSelection)
            {
                filtersUsed = new List<string> { "current selection" };
                var ids = uidoc.Selection.GetElementIds();
                if (ids.Count == 0)
                    throw new BridgeException(ErrorCodes.InvalidInput, "Nothing is selected in Revit.");
                return ids.Select(id => doc.GetElement(id)).Where(e => e != null).ToList();
            }
            var (matches, applied) = _query.Run(uidoc, args.Target.Query!);
            filtersUsed = applied;
            return matches;
        }

        private static void BuildChangeOrSkip(Document doc, Element element, ProposeParameterChangeArgs args, OperationPlan plan)
        {
            var description = SummaryBuilder.Describe(doc, element);

            void Skip(string code, string reason) => plan.Skipped.Add(new PlannedSkip
            {
                ElementId = element.Id.Value,
                ElementDescription = description,
                ReasonCode = code,
                Reason = reason,
            });

            // Worksharing: never touch elements owned by someone else (report it instead).
            if (doc.IsWorkshared)
            {
                var status = WorksharingUtils.GetCheckoutStatus(doc, element.Id);
                if (status == CheckoutStatus.OwnedByOtherUser)
                {
                    var owner = WorksharingUtils.GetWorksharingTooltipInfo(doc, element.Id).Owner;
                    Skip(ErrorCodes.OwnedByOtherUser, $"Checked out by another user ('{owner}'). Ask them to relinquish it.");
                    return;
                }
            }

            Parameter? parameter;
            string stableId;
            try
            {
                parameter = ParameterResolver.TryResolve(element, args.Parameter, out stableId);
            }
            catch (BridgeException bex) when (bex.Code == ErrorCodes.ParameterAmbiguous)
            {
                Skip(bex.Code, bex.Message);
                return;
            }
            if (parameter == null)
            {
                Skip(ErrorCodes.ParameterNotFound, "The element does not have this parameter.");
                return;
            }
            if (parameter.IsReadOnly)
            {
                Skip(ErrorCodes.ParameterReadOnly,
                    $"'{parameter.Definition.Name}' is read-only through the Revit API on this element. " +
                    "It may be controlled by the type, the fabrication configuration, or the ITM content.");
                return;
            }
            var compatibility = ValueConverter.CheckCompatibility(parameter, args.NewValue.Kind);
            if (compatibility != null)
            {
                Skip(compatibility,
                    $"Value kind '{args.NewValue.Kind}' does not match storage type {parameter.StorageType}.");
                return;
            }

            string targetRaw;
            try
            {
                targetRaw = ValueConverter.ToInternalRaw(parameter, args.NewValue.Kind, args.NewValue.Value, args.NewValue.UnitTypeId);
            }
            catch (BridgeException bex)
            {
                Skip(bex.Code, bex.Message);
                return;
            }

            var oldRaw = ParameterReader.ReadRaw(parameter);
            if (string.Equals(oldRaw, targetRaw, StringComparison.Ordinal))
            {
                Skip("ALREADY_TARGET_VALUE", "The parameter already has the requested value.");
                return;
            }

            string? oldDisplay = null;
            try { oldDisplay = parameter.AsValueString(); }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { }

            plan.Changes.Add(new PlannedChange
            {
                ElementId = element.Id.Value,
                UniqueId = element.UniqueId,
                ElementDescription = description,
                FieldName = parameter.Definition.Name,
                StableFieldId = stableId,
                OldValue = oldRaw,
                OldDisplayValue = oldDisplay,
                NewValue = targetRaw,
                NewDisplayValue = args.NewValue.Kind == ValueConverter.KindNumber
                    ? args.NewValue.Value + (args.NewValue.UnitTypeId != null ? $" ({args.NewValue.UnitTypeId})" : " (document display units)")
                    : args.NewValue.Value,
            });
        }
    }
}
