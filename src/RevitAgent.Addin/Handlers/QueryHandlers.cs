using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitAgent.Addin.Bridge;
using RevitAgent.Addin.Services;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Dtos;

namespace RevitAgent.Addin.Handlers
{
    /// <summary>revit_query_elements.</summary>
    public sealed class QueryElementsHandler : IBridgeCommandHandler
    {
        private readonly ElementQueryService _query = new ElementQueryService();

        public string ToolName => ToolNames.QueryElements;
        public bool IsWrite => false;

        public object Execute(UIApplication app, JsonElement? args, CommandContext context)
        {
            var filter = context.ParseArgs<ElementQueryFilter>(args);
            var uidoc = DocumentInfoBuilder.RequireActiveDocument(app);
            var doc = uidoc.Document;
            context.AuditDocumentTitle = doc.Title;
            context.AuditDocumentPathHash = DocumentInfoBuilder.PathHash(doc);

            var max = filter.MaxResults <= 0
                ? 500
                : System.Math.Min(filter.MaxResults, ElementQueryService.AbsoluteMaxResults);

            var (matches, applied) = _query.Run(uidoc, filter);
            var builder = new SummaryBuilder(context.Config.DataPolicy);
            var result = new ElementQueryResult
            {
                TotalMatched = matches.Count,
                Returned = System.Math.Min(matches.Count, max),
                Truncated = matches.Count > max,
                FiltersApplied = applied,
                Elements = matches.Take(max)
                    .Select(e => builder.Build(doc, e, filter.IncludeBoundingBox))
                    .ToList(),
            };
            context.AuditElementCount = result.TotalMatched;
            return result;
        }
    }

    /// <summary>revit_get_element_details.</summary>
    public sealed class GetElementDetailsHandler : IBridgeCommandHandler
    {
        private sealed class Args { public long ElementId { get; set; } }

        public string ToolName => ToolNames.GetElementDetails;
        public bool IsWrite => false;

        public object Execute(UIApplication app, JsonElement? args, CommandContext context)
        {
            var parsed = context.ParseArgs<Args>(args);
            var uidoc = DocumentInfoBuilder.RequireActiveDocument(app);
            var doc = uidoc.Document;
            var element = Resolve(doc, parsed.ElementId);
            context.AuditElementIds = new List<long> { parsed.ElementId };

            var details = new ElementDetails
            {
                Summary = new SummaryBuilder(context.Config.DataPolicy).Build(doc, element, includeBoundingBox: true),
                InstanceParameters = ParameterReader.ReadAll(element, asTypeParameters: false),
            };
            if (doc.GetElement(element.GetTypeId()) is ElementType type)
                details.TypeParameters = ParameterReader.ReadAll(type, asTypeParameters: true);
            if (element is FabricationPart part)
                details.Fabrication = FabricationReader.Read(doc, part);
            return details;
        }

        internal static Element Resolve(Document doc, long elementId)
        {
            var element = doc.GetElement(new ElementId(elementId));
            return element ?? throw new BridgeException(ErrorCodes.ElementNotFound,
                $"No element with id {elementId} exists in '{doc.Title}'. The id may be stale or from another document.");
        }
    }

    /// <summary>revit_get_fabrication_part_details.</summary>
    public sealed class GetFabricationPartDetailsHandler : IBridgeCommandHandler
    {
        private sealed class Args { public long ElementId { get; set; } }

        public string ToolName => ToolNames.GetFabricationPartDetails;
        public bool IsWrite => false;

        public object Execute(UIApplication app, JsonElement? args, CommandContext context)
        {
            var parsed = context.ParseArgs<Args>(args);
            var uidoc = DocumentInfoBuilder.RequireActiveDocument(app);
            var doc = uidoc.Document;
            var element = GetElementDetailsHandler.Resolve(doc, parsed.ElementId);
            if (element is not FabricationPart part)
                throw new BridgeException(ErrorCodes.NotAFabricationPart,
                    $"Element {parsed.ElementId} is a {element.GetType().Name} ({element.Category?.Name}), not a FabricationPart.");
            context.AuditElementIds = new List<long> { parsed.ElementId };
            return FabricationReader.Read(doc, part);
        }
    }
}
