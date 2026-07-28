using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using RevitAgent.Addin.Bridge;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Plans;

namespace RevitAgent.Addin.Services
{
    /// <summary>
    /// Resolves a ParameterRef (builtInParameter | sharedParameterGuid | display name)
    /// to a Parameter on a specific element, preferring locale-independent identifiers.
    /// Also produces/consumes the stable field id stored in plans:
    ///   "bip:{EnumName}" | "guid:{Guid}" | "name:{DisplayName}".
    /// </summary>
    public static class ParameterResolver
    {
        /// <summary>Resolves for planning. Throws BridgeException for a malformed ref; returns null when the element lacks the parameter.</summary>
        public static Parameter? TryResolve(Element element, ParameterRef reference, out string stableId)
        {
            if (!string.IsNullOrWhiteSpace(reference.BuiltInParameter))
            {
                if (!Enum.TryParse<BuiltInParameter>(reference.BuiltInParameter, ignoreCase: false, out var bip))
                    throw new BridgeException(ErrorCodes.InvalidInput,
                        $"'{reference.BuiltInParameter}' is not a valid BuiltInParameter enum name.",
                        "parameter.builtInParameter");
                stableId = "bip:" + bip;
                return element.get_Parameter(bip);
            }

            if (!string.IsNullOrWhiteSpace(reference.SharedParameterGuid))
            {
                var guid = Guid.Parse(reference.SharedParameterGuid!); // pre-validated by ProposalValidator
                stableId = "guid:" + guid.ToString("D");
                return element.get_Parameter(guid);
            }

            var name = reference.Name!;
            stableId = "name:" + name;
            IList<Parameter> matches = element.GetParameters(name);
            if (matches.Count == 0) return null;
            if (matches.Count > 1)
                throw new BridgeException(ErrorCodes.ParameterAmbiguous,
                    $"Element {element.Id.Value} has {matches.Count} parameters named '{name}'. " +
                    "Use parameter.builtInParameter or parameter.sharedParameterGuid to disambiguate.",
                    "parameter.name");
            return matches[0];
        }

        /// <summary>Re-resolves from a stable field id at execution/rollback time.</summary>
        public static Parameter? ResolveByStableId(Element element, string stableId)
        {
            if (stableId.StartsWith("bip:", StringComparison.Ordinal))
            {
                return Enum.TryParse<BuiltInParameter>(stableId.Substring(4), out var bip)
                    ? element.get_Parameter(bip)
                    : null;
            }
            if (stableId.StartsWith("guid:", StringComparison.Ordinal))
            {
                return Guid.TryParse(stableId.Substring(5), out var guid)
                    ? element.get_Parameter(guid)
                    : null;
            }
            if (stableId.StartsWith("name:", StringComparison.Ordinal))
            {
                var matches = element.GetParameters(stableId.Substring(5));
                return matches.Count == 1 ? matches[0] : null;
            }
            return null;
        }
    }
}
