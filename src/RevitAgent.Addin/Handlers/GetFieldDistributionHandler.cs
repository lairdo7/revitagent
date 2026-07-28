using System;
using System.Globalization;
using System.Text.Json;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitAgent.Addin.Bridge;
using RevitAgent.Addin.Services;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Dtos;
using RevitAgent.Contracts.Plans;
using RevitAgent.Core.Reporting;
using RevitAgent.Core.Validation;

namespace RevitAgent.Addin.Handlers
{
    /// <summary>
    /// revit_get_field_distribution — read-only anomaly surfacing. Scans every element
    /// matching the query (no result cap, unlike revit_query_elements) and groups them by
    /// the value of one field, so inconsistencies show up without knowing the "bad" value
    /// in advance (e.g. "131× -2WG, 3× -4WG" on one duct system).
    /// </summary>
    public sealed class GetFieldDistributionHandler : IBridgeCommandHandler
    {
        /// <summary>Hard cap on elements scanned in one call (reads are cheap, but bounded).</summary>
        public const int MaxScan = 50_000;

        private readonly ElementQueryService _query = new ElementQueryService();

        public string ToolName => ToolNames.GetFieldDistribution;
        public bool IsWrite => false;

        public object Execute(UIApplication app, JsonElement? args, CommandContext context)
        {
            var parsed = context.ParseArgs<FieldDistributionArgs>(args);
            var validation = FieldDistributionValidator.Validate(parsed);
            if (validation != null)
                throw new BridgeException(validation.Code, validation.Message, validation.Detail);

            var uidoc = DocumentInfoBuilder.RequireActiveDocument(app);
            var doc = uidoc.Document;
            context.AuditDocumentTitle = doc.Title;
            context.AuditDocumentPathHash = DocumentInfoBuilder.PathHash(doc);

            var (matches, filtersApplied) = _query.Run(uidoc, parsed.Query!);
            if (matches.Count > MaxScan)
                throw new BridgeException(ErrorCodes.LimitExceeded,
                    $"The query matches {matches.Count} elements; distributions scan at most {MaxScan}. Narrow the filter.");

            var fabField = parsed.Field.FabricationField;
            var config = fabField != null ? FabricationConfiguration.GetFabricationConfiguration(doc) : null;
            var parameterRef = fabField != null
                ? null
                : new ParameterRef
                {
                    BuiltInParameter = parsed.Field.BuiltInParameter,
                    SharedParameterGuid = parsed.Field.SharedParameterGuid,
                    Name = parsed.Field.Name,
                };

            var builder = new DistributionBuilder(parsed.MaxSampleIds);
            string? stableId = fabField != null ? FabricationFieldAccessor.StableIdFor(fabField) : null;
            string fieldName = fabField
                ?? parsed.Field.BuiltInParameter
                ?? parsed.Field.Name
                ?? parsed.Field.SharedParameterGuid
                ?? "?";

            foreach (var element in matches)
            {
                string? raw = null, display = null;
                if (fabField != null)
                {
                    if (element is FabricationPart part)
                        (raw, display) = ReadFabricationField(config, part, fabField);
                }
                else
                {
                    var parameter = ParameterResolver.TryResolve(element, parameterRef!, out var resolvedId);
                    stableId ??= resolvedId;
                    if (parameter != null && parameter.HasValue)
                    {
                        raw = ParameterReader.ReadRaw(parameter);
                        try { display = parameter.AsValueString(); }
                        catch (Autodesk.Revit.Exceptions.ApplicationException) { }
                        if (fieldName == parsed.Field.SharedParameterGuid) fieldName = parameter.Definition.Name;
                    }
                }
                builder.Add(element.Id.Value, raw, display ?? raw);
            }

            var result = builder.Build();
            result.FieldName = fieldName;
            result.StableFieldId = stableId;
            result.FiltersApplied = filtersApplied;
            if (fabField != null && config == null)
                result.Notes.Add("No fabrication configuration is loaded; values are shown as raw ids without names.");
            if (result.ElementsMissingField > 0 && fabField != null)
                result.Notes.Add("Elements counted as missing are not FabricationParts; add fabricationOnly=true to exclude them.");

            context.AuditElementCount = result.TotalElementsScanned;
            return result;
        }

        private static (string? Raw, string? Display) ReadFabricationField(
            FabricationConfiguration? config, FabricationPart part, string field)
        {
            int id;
            string? name = null;
            try
            {
                switch (field)
                {
                    case "Specification":
                        id = part.Specification;
                        name = config?.GetSpecificationName(id);
                        break;
                    case "Service":
                        id = part.ServiceId;
                        name = part.ServiceName;
                        break;
                    case "Material":
                        id = part.Material;
                        name = config?.GetMaterialName(id);
                        break;
                    case "InsulationSpecification":
                        id = part.InsulationSpecification;
                        name = config?.GetInsulationSpecificationName(id);
                        break;
                    default:
                        return (null, null);
                }
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                return (null, null);
            }
            var raw = id.ToString(CultureInfo.InvariantCulture);
            return (raw, string.IsNullOrEmpty(name) ? raw : $"{name} [{raw}]");
        }
    }
}
