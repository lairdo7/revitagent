using System;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Dtos;

namespace RevitAgent.Core.Validation
{
    /// <summary>
    /// Structural validation of revit_get_field_distribution arguments. Runs in the MCP
    /// server (fail fast) AND again in the add-in. Returns null when valid.
    /// </summary>
    public static class FieldDistributionValidator
    {
        /// <summary>Fabrication fields readable for distributions (superset of the writable set).</summary>
        public static readonly string[] FabricationFields =
            { "Specification", "Service", "Material", "InsulationSpecification" };

        public static BridgeError? Validate(FieldDistributionArgs? args)
        {
            if (args == null)
                return new BridgeError(ErrorCodes.InvalidInput, "Arguments are required.");

            int identifiers = 0;
            if (!string.IsNullOrWhiteSpace(args.Field.FabricationField)) identifiers++;
            if (!string.IsNullOrWhiteSpace(args.Field.BuiltInParameter)) identifiers++;
            if (!string.IsNullOrWhiteSpace(args.Field.SharedParameterGuid)) identifiers++;
            if (!string.IsNullOrWhiteSpace(args.Field.Name)) identifiers++;
            if (identifiers != 1)
                return new BridgeError(ErrorCodes.InvalidInput,
                    "Exactly one of field.fabricationField, field.builtInParameter, field.sharedParameterGuid, field.name must be set.",
                    "field");

            if (!string.IsNullOrWhiteSpace(args.Field.FabricationField)
                && Array.IndexOf(FabricationFields, args.Field.FabricationField) < 0)
                return new BridgeError(ErrorCodes.InvalidInput,
                    $"field.fabricationField must be one of: {string.Join(", ", FabricationFields)}.",
                    "field.fabricationField");

            if (!string.IsNullOrWhiteSpace(args.Field.SharedParameterGuid)
                && !Guid.TryParse(args.Field.SharedParameterGuid, out _))
                return new BridgeError(ErrorCodes.InvalidInput,
                    "field.sharedParameterGuid is not a valid GUID.", "field.sharedParameterGuid");

            if (args.Query == null)
                return new BridgeError(ErrorCodes.InvalidInput,
                    "query is required — scope the distribution (e.g. categories, fabricationOnly, level, workset). " +
                    "A whole-model distribution over every element is not supported.",
                    "query");

            bool hasScope = (args.Query.Categories is { Count: > 0 })
                || args.Query.FabricationOnly
                || !string.IsNullOrEmpty(args.Query.ServiceName)
                || !string.IsNullOrEmpty(args.Query.ServiceAbbreviation)
                || !string.IsNullOrEmpty(args.Query.FamilyName)
                || !string.IsNullOrEmpty(args.Query.TypeName)
                || !string.IsNullOrEmpty(args.Query.LevelName)
                || !string.IsNullOrEmpty(args.Query.WorksetName)
                || args.Query.ViewId.HasValue
                || args.Query.SelectionOnly
                || (args.Query.ElementIds is { Count: > 0 })
                || args.Query.ParameterEquals != null;
            if (!hasScope)
                return new BridgeError(ErrorCodes.InvalidInput,
                    "The query has no filter criteria; add at least one (e.g. categories or fabricationOnly).",
                    "query");

            if (args.MaxSampleIds < 0 || args.MaxSampleIds > 50)
                return new BridgeError(ErrorCodes.InvalidInput,
                    "maxSampleIds must be between 0 and 50.", "maxSampleIds");

            return null;
        }
    }
}
