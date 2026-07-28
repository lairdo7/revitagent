using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Server;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Dtos;

namespace RevitAgent.McpServer.Tools
{
    /// <summary>Read-only inspection tools. None of these can modify the model.</summary>
    [McpServerToolType]
    public sealed class RevitInspectionTools
    {
        private readonly BridgeService _bridge;

        public RevitInspectionTools(BridgeService bridge) => _bridge = bridge;

        [McpServerTool(Name = ToolNames.HealthCheck)]
        [Description("READ-ONLY. Checks the whole chain: MCP server -> bridge pipe -> Revit add-in -> Revit. " +
                     "Returns Revit/add-in versions, whether a document is open, the permission mode and the write kill-switch state. " +
                     "Call this first when anything seems disconnected.")]
        public async Task<string> HealthCheck(CancellationToken ct)
        {
            var result = await _bridge.Client.InvokeToolAsync(ToolNames.HealthCheck, null, 10_000, ct);
            if (!result.Ok && result.Error?.Code == ErrorCodes.BridgeDisconnected)
            {
                var offline = new HealthInfo
                {
                    RevitConnected = false,
                    McpServerVersion = BridgeService.Version,
                    Message = result.Error.Message,
                };
                return BridgeService.Render(new Ipc.BridgeToolResult
                {
                    Ok = true,
                    Result = System.Text.Json.JsonSerializer.SerializeToElement(offline, JsonDefaults.Wire),
                });
            }
            return BridgeService.Render(result);
        }

        [McpServerTool(Name = ToolNames.GetActiveDocument)]
        [Description("READ-ONLY. Returns the active Revit document: title, worksharing kind (central/local/detached/cloud), " +
                     "active view, display units, link count, and whether a fabrication configuration is loaded.")]
        public Task<string> GetActiveDocument(CancellationToken ct) =>
            _bridge.ReadAsync(ToolNames.GetActiveDocument, null, ct);

        [McpServerTool(Name = ToolNames.GetCurrentSelection)]
        [Description("READ-ONLY. Returns summaries of the elements currently selected in the Revit UI " +
                     "(id, uniqueId, category, family/type, level, workset, fabrication service).")]
        public Task<string> GetCurrentSelection(CancellationToken ct) =>
            _bridge.ReadAsync(ToolNames.GetCurrentSelection, null, ct);

        [McpServerTool(Name = ToolNames.QueryElements)]
        [Description("READ-ONLY. Queries model elements with AND-combined filters: categories (BuiltInCategory names like " +
                     "'OST_FabricationDuctwork'), fabricationOnly, serviceName/serviceAbbreviation, familyName, typeName, " +
                     "levelName, worksetName, viewId, selectionOnly, elementIds, parameterEquals {name|builtInParameter, value}, " +
                     "maxResults (default 500, cap 2000). Results state totalMatched and whether they were truncated. " +
                     "Prefer narrow filters; inspect before proposing any change.")]
        public Task<string> QueryElements(
            [Description("Filter object; all supplied criteria are AND-combined.")] ElementQueryFilter filter,
            CancellationToken ct) =>
            _bridge.ReadAsync(ToolNames.QueryElements, filter, ct);

        [McpServerTool(Name = ToolNames.GetElementDetails)]
        [Description("READ-ONLY. Full inspection of one element: every accessible instance and type parameter " +
                     "(with storage type, read-only flag, raw + display value, locale-independent builtInParameter id), " +
                     "plus fabrication data (service, spec, product, dimensions, custom data, connectors) when the element " +
                     "is a fabrication part.")]
        public Task<string> GetElementDetails(
            [Description("The element id.")] long elementId,
            CancellationToken ct) =>
            _bridge.ReadAsync(ToolNames.GetElementDetails, new { elementId }, ct);

        [McpServerTool(Name = ToolNames.GetFabricationPartDetails)]
        [Description("READ-ONLY. Fabrication-specific data for a FabricationPart: service, pattern (CID), product code, " +
                     "item number, alias, size, specification, insulation spec, material, dimensions, custom data entries, " +
                     "and connector states. Fails with NOT_A_FABRICATION_PART for other elements.")]
        public Task<string> GetFabricationPartDetails(
            [Description("The element id of the fabrication part.")] long elementId,
            CancellationToken ct) =>
            _bridge.ReadAsync(ToolNames.GetFabricationPartDetails, new { elementId }, ct);

        [McpServerTool(Name = ToolNames.CompareFabricationParts)]
        [Description("READ-ONLY discovery tool. Reads ALL parameters, fabrication data, custom data and dimensions of two " +
                     "elements and returns only the fields that DIFFER, each classified by API writability " +
                     "(directlySupported / requiresFabricationDatabase / notSafelySupported / ...). " +
                     "Use this when the user knows two parts differ (e.g. one is ±4 in. w.g. and one is ±2 in. w.g.) " +
                     "but the responsible field is unknown. Never guess a field name when this tool can find it.")]
        public Task<string> CompareFabricationParts(
            [Description("First element id (e.g. the known ±4 in. w.g. part).")] long elementIdA,
            [Description("Second element id (e.g. the known ±2 in. w.g. part).")] long elementIdB,
            CancellationToken ct) =>
            _bridge.ReadAsync(ToolNames.CompareFabricationParts, new { elementIdA, elementIdB }, ct);

        [McpServerTool(Name = ToolNames.GetFieldDistribution)]
        [Description("READ-ONLY audit tool. Scans EVERY element matching the query (no result cap) and returns the " +
                     "distinct values of one field with counts, percentages and sample element ids — sorted most-common " +
                     "first. Use this to SURFACE inconsistencies without knowing the bad value in advance: e.g. " +
                     "field.fabricationField='Specification' over categories=['OST_FabricationDuctwork'] reveals " +
                     "'131x -2WG, 3x -4WG' immediately. fabricationField is one of Specification|Service|Material|" +
                     "InsulationSpecification (FabricationPart properties); otherwise identify a parameter via " +
                     "builtInParameter (preferred), sharedParameterGuid, or name. The query is required and must have " +
                     "at least one filter criterion. Typical follow-up: revit_query_elements on the outlier value, then " +
                     "a propose tool to fix it.")]
        public async Task<string> GetFieldDistribution(
            [Description("Field to group by: exactly one of fabricationField (Specification|Service|Material|InsulationSpecification), builtInParameter, sharedParameterGuid, name.")]
            DistributionFieldRef field,
            [Description("Element scope (same filter object as revit_query_elements); required, maxResults is ignored — all matches are scanned.")]
            ElementQueryFilter query,
            [Description("Sample element ids to keep per distinct value, 0-50 (default 5).")]
            int maxSampleIds = 5,
            CancellationToken ct = default)
        {
            var args = new FieldDistributionArgs
            {
                Field = field,
                Query = query,
                MaxSampleIds = maxSampleIds,
            };
            var error = Core.Validation.FieldDistributionValidator.Validate(args);
            if (error != null) return BridgeService.RenderError(error);
            return await _bridge.ExecuteAsync(ToolNames.GetFieldDistribution, args, ct);
        }

        [McpServerTool(Name = ToolNames.GetPermissionState)]
        [Description("READ-ONLY. Returns the effective permission mode (ReadOnly/Preview/StandardEdit/AdvancedFabricationEdit/" +
                     "Administrator), the machine ceiling, element limits, plan expiry, data policy and tool allow/deny lists.")]
        public Task<string> GetPermissionState(CancellationToken ct) =>
            _bridge.ReadAsync(ToolNames.GetPermissionState, null, ct);

        [McpServerTool(Name = ToolNames.GetPlan)]
        [Description("READ-ONLY. Returns the current state and full content of a previously proposed plan " +
                     "(PendingApproval, Approved, Rejected, Executing, Executed, Failed, RolledBack, Expired). " +
                     "Poll this after asking the user to approve in the Revit pane.")]
        public Task<string> GetPlan(
            [Description("The planId returned by a propose tool.")] string planId,
            CancellationToken ct) =>
            _bridge.ReadAsync(ToolNames.GetPlan, new { planId }, ct);
    }
}
