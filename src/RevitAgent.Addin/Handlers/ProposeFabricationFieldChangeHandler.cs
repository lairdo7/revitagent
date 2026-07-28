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
    /// revit_propose_fabrication_field_change — pure read. Resolves the requested
    /// Specification/Service name against the document's fabrication configuration and
    /// computes per-element old-&gt;new plan entries. Nothing is modified; the fabrication
    /// database (ITM content) is never touched, only the configuration already loaded
    /// into this document.
    /// </summary>
    public sealed class ProposeFabricationFieldChangeHandler : IBridgeCommandHandler
    {
        private readonly ElementQueryService _query = new ElementQueryService();

        public string ToolName => ToolNames.ProposeFabricationFieldChange;
        /// <summary>Proposing is read-only; classified as write=false so it works in Preview mode.</summary>
        public bool IsWrite => false;

        public object Execute(UIApplication app, JsonElement? args, CommandContext context)
        {
            var parsed = context.ParseArgs<ProposeFabricationFieldChangeArgs>(args);
            var validation = FabricationFieldChangeValidator.Validate(parsed);
            if (validation != null)
                throw new BridgeException(validation.Code, validation.Message, validation.Detail);

            if (context.EffectiveMode < PermissionMode.Preview)
                throw new BridgeException(ErrorCodes.PermissionDenied,
                    $"Permission mode is {context.EffectiveMode}; Preview or higher is required to create plans.");

            var uidoc = DocumentInfoBuilder.RequireActiveDocument(app);
            var doc = uidoc.Document;

            var config = FabricationConfiguration.GetFabricationConfiguration(doc);
            if (config == null)
                throw new BridgeException(ErrorCodes.FabricationConfigMissing,
                    "This document has no loaded fabrication configuration.");

            var targets = ResolveTargets(uidoc, parsed, out var filtersUsed);
            if (targets.Count == 0)
                throw new BridgeException(ErrorCodes.ElementNotFound, "The target selector matched no elements.");
            if (targets.Count > context.Config.MaxElementsPerOperation)
                throw new BridgeException(ErrorCodes.LimitExceeded,
                    $"The target matches {targets.Count} elements; the configured limit is " +
                    $"{context.Config.MaxElementsPerOperation} per operation. Narrow the filter or raise the limit in configuration.");

            var plan = new OperationPlan
            {
                PlanId = System.Guid.NewGuid().ToString("N"),
                State = PlanState.PendingApproval,
                Tool = ToolName,
                Description = parsed.Description,
                DocumentTitle = doc.Title,
                DocumentPathHash = DocumentInfoBuilder.PathHash(doc),
                CreatedUtc = System.DateTimeOffset.UtcNow,
                ExpiresUtc = System.DateTimeOffset.UtcNow.AddMinutes(context.Config.PlanExpiryMinutes),
                RequiredPermission = PermissionMode.AdvancedFabricationEdit,
                FiltersUsed = filtersUsed,
                CorrelationId = context.CorrelationId,
            };

            foreach (var element in targets)
            {
                BuildChangeOrSkip(doc, config, element, parsed, plan);
            }

            plan.AffectedElementCount = plan.Changes.Count;
            plan.RequiresStrongConfirmation = plan.Changes.Count > context.Config.LargeOperationThreshold;
            if (plan.Changes.Count == 0)
                plan.Warnings.Add("Every matched element was skipped — there is nothing to execute. See the skip reasons.");
            if (plan.Changes.Count > 0)
                plan.Warnings.Add(
                    "Revit refuses Specification/Service changes while a part stays connected to its neighbors, " +
                    "so execution automatically disconnects every connector join touching the affected parts, " +
                    "applies the change, then reconnects them. Reconnection is best-effort: Revit can move or even " +
                    "delete-and-recreate some fittings as a side effect of a neighbor's change, and any joint that " +
                    "cannot be restored automatically is left disconnected and listed in the execution report for " +
                    "manual reconnection in Revit — the field changes and all successful reconnections still commit. " +
                    "A Service change can also change connector types/sizes/gauge on boundary connections. " +
                    "Verify the result in Revit afterward.");

            context.Plans.Register(new StoredPlan(plan));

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

        private List<Element> ResolveTargets(UIDocument uidoc, ProposeFabricationFieldChangeArgs args, out List<string> filtersUsed)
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

        private static void BuildChangeOrSkip(
            Document doc, FabricationConfiguration config, Element element,
            ProposeFabricationFieldChangeArgs args, OperationPlan plan)
        {
            var description = SummaryBuilder.Describe(doc, element);

            void Skip(string code, string reason) => plan.Skipped.Add(new PlannedSkip
            {
                ElementId = element.Id.Value,
                ElementDescription = description,
                ReasonCode = code,
                Reason = reason,
            });

            if (element is not FabricationPart part)
            {
                Skip(ErrorCodes.NotAFabricationPart,
                    $"{element.GetType().Name} ({element.Category?.Name}) is not a FabricationPart.");
                return;
            }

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

            int oldId;
            string? oldName;
            int? newId;
            string? newName;

            if (args.Field == FabricationFieldAccessor.Specification)
            {
                oldId = part.Specification;
                oldName = config.GetSpecificationName(oldId);
                newId = FabricationFieldAccessor.LocateSpecificationByName(config, part, args.NewValueName);
                newName = newId.HasValue ? config.GetSpecificationName(newId.Value) : null;
                if (newId == null)
                {
                    var available = FabricationFieldAccessor.AvailableSpecificationNames(config, part);
                    Skip(ErrorCodes.SpecificationNotFound,
                        $"'{args.NewValueName}' does not match any specification available for this part. " +
                        $"Available: {string.Join(", ", available.Take(15))}" +
                        (available.Count > 15 ? ", …" : "") + ".");
                    return;
                }
            }
            else
            {
                oldId = part.ServiceId;
                oldName = part.ServiceName;
                newId = FabricationFieldAccessor.LocateServiceByName(config, args.NewValueName);
                newName = newId.HasValue ? config.GetService(newId.Value)?.Name : null;
                if (newId == null)
                {
                    var available = FabricationFieldAccessor.AvailableServiceNames(config);
                    Skip(ErrorCodes.ServiceNotFound,
                        $"'{args.NewValueName}' does not match any service defined in this document's fabrication configuration. " +
                        $"Available: {string.Join(", ", available.Take(15))}" +
                        (available.Count > 15 ? ", …" : "") + ".");
                    return;
                }
            }

            if (newId.Value == oldId)
            {
                Skip("ALREADY_TARGET_VALUE", "The field already has the requested value.");
                return;
            }

            plan.Changes.Add(new PlannedChange
            {
                ElementId = element.Id.Value,
                UniqueId = element.UniqueId,
                ElementDescription = description,
                FieldName = args.Field,
                StableFieldId = FabricationFieldAccessor.StableIdFor(args.Field),
                OldValue = oldId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                OldDisplayValue = oldName,
                NewValue = newId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                NewDisplayValue = newName,
            });
        }
    }
}
