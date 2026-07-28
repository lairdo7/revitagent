using System;
using System.Collections.Generic;
using System.Linq;
using RevitAgent.Contracts;
using RevitAgent.Contracts.Plans;

namespace RevitAgent.Core.Validation
{
    /// <summary>
    /// Structural validation of propose_spool_package arguments. Runs in the MCP
    /// server (fail fast) AND again in the add-in (never trust the other process).
    /// Returns null when valid, otherwise a BridgeError.
    /// </summary>
    public static class SpoolPackageValidator
    {
        /// <summary>Tokens accepted in options.views, in canonical casing.</summary>
        public static readonly IReadOnlyList<string> AllowedViews = new[]
        {
            "3D", "Top", "Bottom", "Left", "Right", "Front", "Back",
            "DetailA", "DetailB", "HorizontalDetail",
        };

        /// <summary>Characters Revit refuses in element/view/sheet names and numbers.</summary>
        private static readonly char[] ForbiddenNameChars =
            { '\\', '/', ':', '*', '?', '"', '<', '>', '|', '{', '}', '[', ']', ';', '`', '~', '\n', '\r', '\t' };

        public static BridgeError? Validate(ProposeSpoolPackageArgs? args)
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

            var nameError = ValidateName(args.SpoolName, "spoolName", 100);
            if (nameError != null) return nameError;

            var options = args.Options ?? new SpoolPackageOptions();

            if (options.Views == null || options.Views.Count == 0)
                return new BridgeError(ErrorCodes.InvalidInput,
                    "options.views must contain at least one view token (or omit options entirely for the default set).",
                    "options.views");

            var normalized = new List<string>();
            foreach (var view in options.Views)
            {
                var match = AllowedViews.FirstOrDefault(v => string.Equals(v, view?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (match == null)
                    return new BridgeError(ErrorCodes.InvalidInput,
                        $"'{view}' is not a valid view token. Allowed: {string.Join(", ", AllowedViews)}.", "options.views");
                if (normalized.Contains(match))
                    return new BridgeError(ErrorCodes.InvalidInput,
                        $"View token '{match}' appears more than once.", "options.views");
                normalized.Add(match);
            }

            if (options.SheetNumber != null)
            {
                var sheetError = ValidateName(options.SheetNumber, "options.sheetNumber", 50);
                if (sheetError != null) return sheetError;
            }

            return null;
        }

        /// <summary>Canonical casing for a set of validated view tokens.</summary>
        public static List<string> NormalizeViews(IEnumerable<string> views) =>
            views.Select(v => AllowedViews.First(a => string.Equals(a, v.Trim(), StringComparison.OrdinalIgnoreCase)))
                 .ToList();

        /// <summary>Replaces characters Revit refuses in names/numbers, for derived defaults.</summary>
        public static string SanitizeForName(string value)
        {
            var chars = value.Trim().Select(c => ForbiddenNameChars.Contains(c) ? '-' : c).ToArray();
            return new string(chars);
        }

        private static BridgeError? ValidateName(string? value, string field, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(value))
                return new BridgeError(ErrorCodes.InvalidInput, $"{field} is required.", field);
            if (value.Length > maxLength)
                return new BridgeError(ErrorCodes.InvalidInput,
                    $"{field} is limited to {maxLength} characters.", field);
            var bad = value.IndexOfAny(ForbiddenNameChars);
            if (bad >= 0)
                return new BridgeError(ErrorCodes.InvalidInput,
                    $"{field} contains a character Revit does not allow in names ('{value[bad]}'). " +
                    @"Avoid \ / : * ? "" < > | { } [ ] ; ` ~ and line breaks.", field);
            return null;
        }
    }
}
