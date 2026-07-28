using System;
using System.Globalization;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Plans;

namespace RevitAgent.Core.Validation
{
    /// <summary>
    /// Structural validation of propose_parameter_change arguments. Runs in the MCP
    /// server (fail fast) AND again in the add-in (never trust the other process).
    /// Returns null when valid, otherwise a BridgeError.
    /// </summary>
    public static class ProposalValidator
    {
        public static BridgeError? Validate(ProposeParameterChangeArgs? args)
        {
            if (args == null)
                return new BridgeError(ErrorCodes.InvalidInput, "Arguments are required.");

            if (string.IsNullOrWhiteSpace(args.Description))
                return new BridgeError(ErrorCodes.InvalidInput,
                    "description is required — it is shown to the human approver.", "description");

            // Exactly one target strategy.
            int targets = 0;
            if (args.Target.ElementIds != null && args.Target.ElementIds.Count > 0) targets++;
            if (args.Target.Query != null) targets++;
            if (args.Target.UseCurrentSelection) targets++;
            if (targets != 1)
                return new BridgeError(ErrorCodes.InvalidInput,
                    "Exactly one of target.elementIds, target.query, target.useCurrentSelection must be set.", "target");

            if (args.Target.ElementIds != null)
            {
                foreach (var id in args.Target.ElementIds)
                {
                    if (id <= 0)
                        return new BridgeError(ErrorCodes.InvalidInput, $"Invalid element id {id}.", "target.elementIds");
                }
            }

            // Exactly one parameter identifier.
            int paramIds = 0;
            if (!string.IsNullOrWhiteSpace(args.Parameter.BuiltInParameter)) paramIds++;
            if (!string.IsNullOrWhiteSpace(args.Parameter.SharedParameterGuid)) paramIds++;
            if (!string.IsNullOrWhiteSpace(args.Parameter.Name)) paramIds++;
            if (paramIds != 1)
                return new BridgeError(ErrorCodes.InvalidInput,
                    "Exactly one of parameter.builtInParameter, parameter.sharedParameterGuid, parameter.name must be set.",
                    "parameter");

            if (!string.IsNullOrWhiteSpace(args.Parameter.SharedParameterGuid)
                && !Guid.TryParse(args.Parameter.SharedParameterGuid, out _))
                return new BridgeError(ErrorCodes.InvalidInput,
                    "parameter.sharedParameterGuid is not a valid GUID.", "parameter.sharedParameterGuid");

            // Value kind & literal.
            switch (args.NewValue.Kind)
            {
                case "string":
                    break;
                case "integer":
                    if (!long.TryParse(args.NewValue.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                        return new BridgeError(ErrorCodes.ValueTypeMismatch,
                            $"'{args.NewValue.Value}' is not a valid integer.", "newValue.value");
                    break;
                case "number":
                    if (!double.TryParse(args.NewValue.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                        return new BridgeError(ErrorCodes.ValueTypeMismatch,
                            $"'{args.NewValue.Value}' is not a valid number (use invariant culture, '.' decimal separator).",
                            "newValue.value");
                    break;
                case "yesNo":
                    if (args.NewValue.Value != "true" && args.NewValue.Value != "false")
                        return new BridgeError(ErrorCodes.ValueTypeMismatch,
                            "yesNo values must be the literal 'true' or 'false'.", "newValue.value");
                    break;
                default:
                    return new BridgeError(ErrorCodes.InvalidInput,
                        $"newValue.kind '{args.NewValue.Kind}' is not one of string|integer|number|yesNo.", "newValue.kind");
            }

            if (args.NewValue.Kind == "string" && args.NewValue.Value.Length > 4096)
                return new BridgeError(ErrorCodes.InvalidInput, "String values are limited to 4096 characters.", "newValue.value");

            return null;
        }
    }
}
