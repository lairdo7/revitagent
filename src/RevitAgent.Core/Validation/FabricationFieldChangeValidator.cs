using RevitAgent.Contracts;
using RevitAgent.Contracts.Plans;

namespace RevitAgent.Core.Validation
{
    /// <summary>
    /// Structural validation of propose_fabrication_field_change arguments. Runs in the
    /// MCP server (fail fast) AND again in the add-in (never trust the other process).
    /// Returns null when valid, otherwise a BridgeError.
    /// </summary>
    public static class FabricationFieldChangeValidator
    {
        public static BridgeError? Validate(ProposeFabricationFieldChangeArgs? args)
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

            if (args.Field != "Specification" && args.Field != "Service")
                return new BridgeError(ErrorCodes.InvalidInput,
                    "field must be 'Specification' or 'Service'.", "field");

            if (string.IsNullOrWhiteSpace(args.NewValueName))
                return new BridgeError(ErrorCodes.InvalidInput, "newValueName is required.", "newValueName");

            if (args.NewValueName.Length > 256)
                return new BridgeError(ErrorCodes.InvalidInput,
                    "newValueName is limited to 256 characters.", "newValueName");

            return null;
        }
    }
}
