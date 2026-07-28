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
using RevitAgent.Core.Scheduling;
using RevitAgent.Core.Validation;

namespace RevitAgent.Addin.Handlers
{
    /// <summary>
    /// revit_propose_spool_package — pure read. Resolves the member set, verifies the
    /// members can legally form a Revit assembly, precomputes every name the package
    /// will claim (assembly, views, schedule, sheet) and proves none is already taken.
    /// Nothing is modified. Execution routes to SpoolPackageExecutor.
    /// </summary>
    public sealed class ProposeSpoolPackageHandler : IBridgeCommandHandler
    {
        private readonly ElementQueryService _query = new ElementQueryService();

        public string ToolName => ToolNames.ProposeSpoolPackage;
        /// <summary>Proposing is read-only; classified as write=false so it works in Preview mode.</summary>
        public bool IsWrite => false;

        public object Execute(UIApplication app, JsonElement? args, CommandContext context)
        {
            var parsed = context.ParseArgs<ProposeSpoolPackageArgs>(args);
            var validation = SpoolPackageValidator.Validate(parsed);
            if (validation != null)
                throw new BridgeException(validation.Code, validation.Message, validation.Detail);

            if (context.EffectiveMode < PermissionMode.Preview)
                throw new BridgeException(ErrorCodes.PermissionDenied,
                    $"Permission mode is {context.EffectiveMode}; Preview or higher is required to create plans.");

            var uidoc = DocumentInfoBuilder.RequireActiveDocument(app);
            var doc = uidoc.Document;
            var options = parsed.Options ?? new SpoolPackageOptions();
            var spoolName = parsed.SpoolName.Trim();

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
                RequiredPermission = PermissionMode.AdvancedFabricationEdit,
                FiltersUsed = filtersUsed,
                CorrelationId = context.CorrelationId,
            };

            foreach (var element in targets)
                BuildMemberOrSkip(doc, element, spoolName, plan);

            var memberIds = plan.Changes.Select(c => new ElementId(c.ElementId)).ToList();
            if (memberIds.Count > 0
                && !AssemblyInstance.AreElementsValidForAssembly(doc, memberIds, ElementId.InvalidElementId))
            {
                throw new BridgeException(ErrorCodes.InvalidAssemblyMembers,
                    "Revit reports the selected elements cannot form an assembly together " +
                    "(mixed design options, groups, or other constraints). Adjust the selection.");
            }

            // The assembly name IS the spool identity — a collision is an error, not a skip.
            var existingAssemblyNames = new FilteredElementCollector(doc)
                .OfClass(typeof(AssemblyType)).Cast<AssemblyType>().Select(t => t.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (existingAssemblyNames.Contains(spoolName))
                throw new BridgeException(ErrorCodes.NameAlreadyInUse,
                    $"An assembly named '{spoolName}' already exists in this document. Pick a different spool name.");

            var spec = BuildSpec(doc, spoolName, options, memberIds, plan);
            plan.SpoolPackage = spec;

            plan.AffectedElementCount = plan.Changes.Count;
            plan.RequiresStrongConfirmation = plan.Changes.Count > context.Config.LargeOperationThreshold;
            if (plan.Changes.Count == 0)
                plan.Warnings.Add("Every matched element was skipped — there is nothing to execute. See the skip reasons.");
            else
                plan.Warnings.Insert(0, DescribePackage(spec, plan.Changes.Count));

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

        private List<Element> ResolveTargets(UIDocument uidoc, ProposeSpoolPackageArgs args, out List<string> filtersUsed)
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

        private static void BuildMemberOrSkip(Document doc, Element element, string spoolName, OperationPlan plan)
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
                    $"{element.GetType().Name} ({element.Category?.Name}) is not a FabricationPart — spools contain fabrication content only.");
                return;
            }

            if (element.AssemblyInstanceId != ElementId.InvalidElementId)
            {
                var owner = doc.GetElement(element.AssemblyInstanceId);
                Skip(ErrorCodes.AlreadyInAssembly,
                    $"Already a member of assembly '{owner?.Name ?? element.AssemblyInstanceId.Value.ToString()}'. " +
                    "An element can belong to only one assembly; remove it from that spool first.");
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

            plan.Changes.Add(new PlannedChange
            {
                ElementId = element.Id.Value,
                UniqueId = element.UniqueId,
                ElementDescription = description,
                FieldName = "Spool",
                StableFieldId = SpoolPackageExecutor.MemberStableId,
                OldValue = part.SpoolName ?? "",
                OldDisplayValue = string.IsNullOrEmpty(part.SpoolName) ? "(no spool)" : part.SpoolName,
                NewValue = spoolName,
                NewDisplayValue = spoolName,
            });
        }

        private SpoolPackageSpec BuildSpec(
            Document doc, string spoolName, SpoolPackageOptions options,
            List<ElementId> memberIds, OperationPlan plan)
        {
            var spec = new SpoolPackageSpec
            {
                SpoolName = spoolName,
                SetSpoolNameOnParts = options.SetSpoolNameOnParts,
                CreatePartListSchedule = options.CreatePartListSchedule,
                CreateSheet = options.CreateSheet,
                Views = SpoolPackageValidator.NormalizeViews(options.Views),
            };

            // Naming category: the most common category among the members.
            if (memberIds.Count > 0)
            {
                var byCategory = memberIds
                    .Select(id => doc.GetElement(id)?.Category)
                    .Where(c => c != null)
                    .GroupBy(c => c!.Id.Value)
                    .OrderByDescending(g => g.Count())
                    .First();
                var namingCategoryId = new ElementId(byCategory.Key);
                if (!AssemblyInstance.IsValidNamingCategory(doc, namingCategoryId, memberIds))
                {
                    // Fall back to any member category Revit accepts.
                    namingCategoryId = memberIds
                        .Select(id => doc.GetElement(id)?.Category?.Id)
                        .Where(id => id != null && AssemblyInstance.IsValidNamingCategory(doc, id, memberIds))
                        .FirstOrDefault() ?? namingCategoryId;
                }
                spec.NamingCategoryId = namingCategoryId.Value;
            }

            // Precompute every name and prove it is free — the approver sees the exact result.
            var existingViewNames = new FilteredElementCollector(doc)
                .OfClass(typeof(View)).Cast<View>().Where(v => !v.IsTemplate).Select(v => v.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var token in spec.Views)
            {
                var viewName = $"{spoolName} - {ViewLabel(token)}";
                if (existingViewNames.Contains(viewName))
                    throw new BridgeException(ErrorCodes.NameAlreadyInUse,
                        $"A view named '{viewName}' already exists. Pick a different spool name.");
                spec.ViewNames.Add(viewName);
            }

            if (spec.CreatePartListSchedule)
            {
                spec.ScheduleName = $"{spoolName} - Part List";
                if (existingViewNames.Contains(spec.ScheduleName))
                    throw new BridgeException(ErrorCodes.NameAlreadyInUse,
                        $"A view named '{spec.ScheduleName}' already exists. Pick a different spool name.");
            }

            if (spec.CreateSheet)
            {
                var titleBlock = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_TitleBlocks)
                    .OfClass(typeof(FamilySymbol))
                    .Cast<FamilySymbol>()
                    .FirstOrDefault();
                if (titleBlock == null)
                {
                    spec.CreateSheet = false;
                    plan.Warnings.Add(
                        "No title block family is loaded in this document, so the sheet will NOT be created. " +
                        "The assembly, views and schedule are still created and can be placed on a sheet later.");
                }
                else
                {
                    spec.TitleBlockTypeId = titleBlock.Id.Value;
                    spec.SheetName = spoolName;
                    spec.SheetNumber = options.SheetNumber
                        ?? "SP-" + SpoolPackageValidator.SanitizeForName(spoolName);
                    var existingSheetNumbers = new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewSheet)).Cast<ViewSheet>().Select(s => s.SheetNumber)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if (existingSheetNumbers.Contains(spec.SheetNumber))
                        throw new BridgeException(ErrorCodes.NameAlreadyInUse,
                            $"Sheet number '{spec.SheetNumber}' is already used in this document. " +
                            "Pass options.sheetNumber to choose another.");
                }
            }

            return spec;
        }

        internal static string ViewLabel(string token) => token switch
        {
            "3D" => "3D",
            "DetailA" => "Detail Section A",
            "DetailB" => "Detail Section B",
            "HorizontalDetail" => "Horizontal Detail",
            _ => token + " Elevation",
        };

        private static string DescribePackage(SpoolPackageSpec spec, int memberCount)
        {
            var parts = new List<string>
            {
                $"assembly '{spec.SpoolName}' with {memberCount} member(s)",
                $"{spec.Views.Count} view(s): {string.Join(", ", spec.ViewNames)}",
            };
            if (spec.CreatePartListSchedule)
                parts.Add($"part-list schedule '{spec.ScheduleName}' (columns: " +
                          string.Join(", ", PartListColumns.Standard.Select(c => c.DisplayName)) +
                          " — Fabrication Notes is backed by Comments, blank for per-part notes)");
            if (spec.CreateSheet)
                parts.Add($"sheet {spec.SheetNumber} '{spec.SheetName}' laid out with the views on the left " +
                          "and the part list pinned to the top-right of the border");
            if (spec.SetSpoolNameOnParts) parts.Add("SpoolName stamped on every member part");
            return "This plan CREATES: " + string.Join("; ", parts) +
                   ". Nothing existing is modified except assembly membership of the listed parts. " +
                   "Plan-based rollback is not available for creation operations — use Revit Undo (Ctrl+Z) " +
                   "immediately after execution, or delete the created assembly/views/sheet manually.";
        }
    }
}
