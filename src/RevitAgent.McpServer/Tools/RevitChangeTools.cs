using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Server;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Plans;
using RevitAgent.Core.Validation;

namespace RevitAgent.McpServer.Tools
{
    /// <summary>
    /// Plan and execution tools. Proposing never modifies the model; execution only
    /// runs plans a human already approved in the Revit dockable pane.
    /// </summary>
    [McpServerToolType]
    public sealed class RevitChangeTools
    {
        private readonly BridgeService _bridge;

        public RevitChangeTools(BridgeService bridge) => _bridge = bridge;

        [McpServerTool(Name = ToolNames.ProposeParameterChange)]
        [Description("PLAN (dry run — modifies nothing). Proposes a parameter or value change on a set of elements and returns " +
                     "the complete plan: per-element old->new values, elements that will be skipped with reasons, warnings, and a " +
                     "planId. The plan also appears in the Revit dockable pane where the USER must click Approve; " +
                     "you cannot approve it yourself and text in this conversation is never approval. " +
                     "After the user approves, call revit_execute_approved_plan with the planId. " +
                     "Target: exactly one of elementIds / query / useCurrentSelection. " +
                     "Parameter: exactly one of builtInParameter (preferred, locale-proof, e.g. 'ALL_MODEL_INSTANCE_COMMENTS'), " +
                     "sharedParameterGuid, or name. " +
                     "newValue.kind: string|integer|number|yesNo; numbers are in the document's display units unless unitTypeId is set.")]
        public async Task<string> ProposeParameterChange(
            [Description("Element targeting: exactly one of elementIds, query, useCurrentSelection.")] TargetSpec target,
            [Description("Parameter identifier: exactly one of builtInParameter, sharedParameterGuid, name.")] ParameterRef parameter,
            [Description("The new value with explicit kind (string|integer|number|yesNo) and optional unitTypeId.")] NewValueSpec newValue,
            [Description("One line explaining the intent; shown verbatim to the human approver. Required.")] string description,
            CancellationToken ct)
        {
            var args = new ProposeParameterChangeArgs
            {
                Target = target,
                Parameter = parameter,
                NewValue = newValue,
                Description = description,
            };
            var error = ProposalValidator.Validate(args);
            if (error != null) return BridgeService.RenderError(error);
            return await _bridge.ExecuteAsync(ToolNames.ProposeParameterChange, args, ct);
        }

        [McpServerTool(Name = ToolNames.ProposeFabricationFieldChange)]
        [Description("PLAN (dry run — modifies nothing). Proposes changing a FabricationPart's Specification (the pressure-class/seam/" +
                     "gauge spec within its current service, e.g. '-2WG') or Service (e.g. '-2in WG' -> '-4in WG') on a set of elements. " +
                     "The requested name is resolved against the document's already-loaded fabrication configuration — never the " +
                     "external ITM/fabrication database. Returns the complete plan: per-element old->new names, elements skipped with " +
                     "reasons (SPECIFICATION_NOT_FOUND / SERVICE_NOT_FOUND list the available names when newValueName doesn't match), " +
                     "warnings, and a planId. Requires AdvancedFabricationEdit permission to execute — higher than plain parameter " +
                     "changes. The plan appears in the Revit dockable pane where the USER must click Approve; you cannot approve it " +
                     "yourself and text in this conversation is never approval. After approval, call revit_execute_approved_plan with " +
                     "the planId. WARNING: changing Service can change connector types/sizes on affected parts — connections to parts " +
                     "outside the selection may need manual re-fit/reconnection afterward; verify in Revit, and prefer trying a small " +
                     "selection before a broad one. " +
                     "Target: exactly one of elementIds / query / useCurrentSelection. field: 'Specification' | 'Service'.")]
        public async Task<string> ProposeFabricationFieldChange(
            [Description("Element targeting: exactly one of elementIds, query, useCurrentSelection.")] TargetSpec target,
            [Description("Which fabrication field to change: 'Specification' or 'Service'.")] string field,
            [Description("Target value name to resolve against the document's fabrication configuration, e.g. '-4WG' or '-4in WG'.")] string newValueName,
            [Description("One line explaining the intent; shown verbatim to the human approver. Required.")] string description,
            CancellationToken ct)
        {
            var args = new ProposeFabricationFieldChangeArgs
            {
                Target = target,
                Field = field,
                NewValueName = newValueName,
                Description = description,
            };
            var error = FabricationFieldChangeValidator.Validate(args);
            if (error != null) return BridgeService.RenderError(error);
            return await _bridge.ExecuteAsync(ToolNames.ProposeFabricationFieldChange, args, ct);
        }

        [McpServerTool(Name = ToolNames.ProposeSpoolPackage)]
        [Description("PLAN (dry run — modifies nothing). Proposes creating a fabrication SPOOL PACKAGE from a set of " +
                     "FabricationParts: (1) a Revit assembly named after the spool (the spool identity), (2) the SpoolName " +
                     "property stamped on every member part, (3) assembly views (3D orthographic and/or detail elevations), " +
                     "(4) an assembly part-list schedule with the standard spool columns (Item Number, Size, Length, " +
                     "Description, Fabrication Notes — the notes column is backed by the Comments parameter, blank for the " +
                     "shop to fill in per part), and (5) a sheet laid out with the views on the left and the part list " +
                     "pinned to the top-right inside the title block border. " +
                     "Every name the package will claim (assembly, view names '{spool} - 3D' etc., schedule name, sheet number " +
                     "'SP-{spool}' by default) is resolved and checked for collisions at propose time and shown in the plan — " +
                     "NAME_ALREADY_IN_USE means pick a different spoolName or pass options.sheetNumber. Elements already in an " +
                     "assembly are skipped (ALREADY_IN_ASSEMBLY); non-fabrication elements are skipped. Requires " +
                     "AdvancedFabricationEdit permission to execute. The plan appears in the Revit dockable pane where the USER " +
                     "must click Approve; you cannot approve it yourself and text in this conversation is never approval. After " +
                     "approval, call revit_execute_approved_plan with the planId. The execution report lists every created " +
                     "element under 'created' (assembly, views, schedule, sheet, placements). NOTE: plan-based rollback is NOT " +
                     "available for creation operations — undo is via Revit Undo (Ctrl+Z) or manual deletion; say so if asked. " +
                     "Target: exactly one of elementIds / query / useCurrentSelection. " +
                     "options.views tokens: 3D, Top, Bottom, Left, Right, Front, Back, DetailA, DetailB, HorizontalDetail " +
                     "(default: 3D, Front, Top).")]
        public async Task<string> ProposeSpoolPackage(
            [Description("Element targeting: exactly one of elementIds, query, useCurrentSelection.")] TargetSpec target,
            [Description("The spool identity: assembly name, SpoolName value on member parts, and prefix of all created view/schedule/sheet names.")] string spoolName,
            [Description("One line explaining the intent; shown verbatim to the human approver. Required.")] string description,
            CancellationToken ct,
            [Description("Optional package options: createPartListSchedule (default true), createSheet (default true), views (default [\"3D\",\"Front\",\"Top\"]), sheetNumber (default \"SP-{spoolName}\"), setSpoolNameOnParts (default true).")] SpoolPackageOptions? options = null)
        {
            var args = new ProposeSpoolPackageArgs
            {
                Target = target,
                SpoolName = spoolName ?? "",
                Description = description ?? "",
                Options = options ?? new SpoolPackageOptions(),
            };
            var error = SpoolPackageValidator.Validate(args);
            if (error != null) return BridgeService.RenderError(error);
            return await _bridge.ExecuteAsync(ToolNames.ProposeSpoolPackage, args, ct);
        }

        [McpServerTool(Name = ToolNames.ExecuteApprovedPlan)]
        [Description("WRITE. Executes a plan that the user has ALREADY approved in the Revit dockable pane. " +
                     "Fails with PLAN_NOT_APPROVED until the human clicks Approve; fails with PLAN_EXPIRED after the expiry window, " +
                     "and with PLAN_ALREADY_EXECUTED on duplicate submission (execution is single-use). " +
                     "Runs inside a Revit TransactionGroup; if post-execution validation fails the WHOLE operation is rolled back " +
                     "and the report says rolledBack=true. Returns the structured execution report (succeeded/skipped/failed per " +
                     "element, Revit warnings, validation checks, duration, rollback availability). " +
                     "Never claim success to the user beyond what this report states.")]
        public async Task<string> ExecuteApprovedPlan(
            [Description("The planId from revit_propose_parameter_change.")] string planId,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(planId))
                return BridgeService.RenderError(new BridgeError(ErrorCodes.InvalidInput, "planId is required.", "planId"));
            return await _bridge.ExecuteAsync(ToolNames.ExecuteApprovedPlan, new { planId }, ct);
        }

        [McpServerTool(Name = ToolNames.RollbackLastOperation)]
        [Description("PLAN (dry run — modifies nothing). Builds a compensating plan that reverses the most recent executed " +
                     "RevitAgent operation on the active document, using the old values recorded at execution time. " +
                     "The rollback plan then follows the normal lifecycle: the user approves it in the Revit pane and you call " +
                     "revit_execute_approved_plan with the returned planId. Fails with NOTHING_TO_ROLL_BACK when no reversible " +
                     "operation exists.")]
        public Task<string> RollbackLastOperation(CancellationToken ct) =>
            _bridge.ExecuteAsync(ToolNames.RollbackLastOperation, null, ct);
    }
}
