using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using Autodesk.Revit.UI;
using RevitAgent.Addin.Bridge;
using RevitAgent.Addin.Services;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Dtos;

namespace RevitAgent.Addin.Handlers
{
    /// <summary>revit_health_check — never throws for "no document"; reports state instead.</summary>
    public sealed class HealthCheckHandler : IBridgeCommandHandler
    {
        public string ToolName => ToolNames.HealthCheck;
        public bool IsWrite => false;

        public object Execute(UIApplication app, JsonElement? args, CommandContext context)
        {
            var doc = app.ActiveUIDocument?.Document;
            return new HealthInfo
            {
                RevitConnected = true,
                RevitVersion = app.Application.VersionNumber,
                AddinVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0",
                DocumentOpen = doc != null,
                DocumentTitle = doc?.Title,
                PermissionMode = context.EffectiveMode,
                WritesEnabled = context.Config.WritesEnabled,
                Message = doc == null ? "Revit is running but no document is open." : null,
            };
        }
    }

    /// <summary>revit_get_active_document.</summary>
    public sealed class GetActiveDocumentHandler : IBridgeCommandHandler
    {
        public string ToolName => ToolNames.GetActiveDocument;
        public bool IsWrite => false;

        public object Execute(UIApplication app, JsonElement? args, CommandContext context)
        {
            var info = DocumentInfoBuilder.Build(app, context.Config.DataPolicy);
            context.AuditDocumentTitle = info.Title;
            context.AuditDocumentPathHash = info.PathHash;
            return info;
        }
    }

    /// <summary>revit_get_current_selection.</summary>
    public sealed class GetSelectionHandler : IBridgeCommandHandler
    {
        public string ToolName => ToolNames.GetCurrentSelection;
        public bool IsWrite => false;

        public object Execute(UIApplication app, JsonElement? args, CommandContext context)
        {
            var uidoc = DocumentInfoBuilder.RequireActiveDocument(app);
            var doc = uidoc.Document;
            var builder = new SummaryBuilder(context.Config.DataPolicy);

            var summaries = new List<ElementSummary>();
            foreach (var id in uidoc.Selection.GetElementIds())
            {
                var element = doc.GetElement(id);
                if (element != null) summaries.Add(builder.Build(doc, element));
            }
            context.AuditElementCount = summaries.Count;
            return new ElementQueryResult
            {
                TotalMatched = summaries.Count,
                Returned = summaries.Count,
                Elements = summaries,
                FiltersApplied = new List<string> { "scope = current selection" },
            };
        }
    }

    /// <summary>revit_get_permission_state.</summary>
    public sealed class GetPermissionStateHandler : IBridgeCommandHandler
    {
        private readonly PermissionMode _machineCeiling;

        public GetPermissionStateHandler(PermissionMode machineCeiling) => _machineCeiling = machineCeiling;

        public string ToolName => ToolNames.GetPermissionState;
        public bool IsWrite => false;

        public object Execute(UIApplication app, JsonElement? args, CommandContext context)
        {
            var config = context.Config;
            return new PermissionState
            {
                EffectiveMode = context.EffectiveMode,
                MachineCeiling = _machineCeiling,
                WritesEnabled = config.WritesEnabled,
                MaxElementsPerOperation = config.MaxElementsPerOperation,
                LargeOperationThreshold = config.LargeOperationThreshold,
                PlanExpiryMinutes = config.PlanExpiryMinutes,
                DataPolicy = config.DataPolicy,
                AllowedWriteTools = config.AllowedWriteTools,
                DisabledTools = config.DisabledTools,
            };
        }
    }

    /// <summary>revit_get_plan.</summary>
    public sealed class GetPlanHandler : IBridgeCommandHandler
    {
        private sealed class Args { public string PlanId { get; set; } = ""; }

        public string ToolName => ToolNames.GetPlan;
        public bool IsWrite => false;

        public object Execute(UIApplication app, JsonElement? args, CommandContext context)
        {
            var parsed = context.ParseArgs<Args>(args);
            var stored = context.Plans.TryGet(parsed.PlanId)
                ?? throw new BridgeException(ErrorCodes.PlanNotFound, $"No plan '{parsed.PlanId}' exists in this Revit session.");
            context.AuditPlanId = parsed.PlanId;
            return stored.Plan;
        }
    }
}
