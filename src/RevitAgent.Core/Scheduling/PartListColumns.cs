using System;
using System.Collections.Generic;

namespace RevitAgent.Core.Scheduling
{
    /// <summary>
    /// One column of the standard spool part list. Candidates are schedulable-field
    /// names tried in order — fabrication configurations differ in which parameter
    /// carries a value (e.g. "Size" vs "Product Size"), so each column names every
    /// acceptable backing field rather than assuming one.
    /// </summary>
    public sealed class PartListColumn
    {
        public PartListColumn(string key, IReadOnlyList<string> candidates, string? heading, double sheetWidthFeet)
        {
            Key = key;
            Candidates = candidates;
            Heading = heading;
            SheetWidthFeet = sheetWidthFeet;
        }

        /// <summary>Stable identifier for the column's role (not shown to users).</summary>
        public string Key { get; }

        /// <summary>Backing schedulable-field names, tried in order; first available wins.</summary>
        public IReadOnlyList<string> Candidates { get; }

        /// <summary>Column heading shown on the sheet; null keeps the backing field's own name.</summary>
        public string? Heading { get; }

        /// <summary>Column width on the sheet, in feet (Revit sheet units).</summary>
        public double SheetWidthFeet { get; }

        /// <summary>The name a reader sees for this column.</summary>
        public string DisplayName => Heading ?? Candidates[0];
    }

    /// <summary>
    /// The standard spool-sheet part list: what a fabricator needs to cut and assemble
    /// the spool, plus a free-text notes column they can fill in per part.
    /// </summary>
    public static class PartListColumns
    {
        public static IReadOnlyList<PartListColumn> Standard { get; } = new[]
        {
            new PartListColumn("itemNumber",
                new[] { "Item Number" }, null, 0.08),
            new PartListColumn("size",
                new[] { "Size", "Overall Size", "Product Size", "Size of Primary End" }, null, 0.12),
            new PartListColumn("length",
                new[] { "Length", "Centerline Length" }, null, 0.09),
            new PartListColumn("description",
                new[] { "Part Description", "Description", "Product Description", "Family" }, "Description", 0.22),
            // Backed by the Comments instance parameter — blank by default, editable per
            // part in the schedule, which is exactly the "fabrication notes" workflow.
            new PartListColumn("notes",
                new[] { "Comments" }, "Fabrication Notes", 0.25),
        };

        /// <summary>
        /// Picks the backing field for a column: the first candidate (in candidate order)
        /// that appears among the available field names. Matching is case-insensitive and
        /// whitespace-trimmed; the returned string is the available name exactly as given,
        /// so it can be used as a lookup key by the caller. Null when nothing matches.
        /// </summary>
        public static string? Match(PartListColumn column, IEnumerable<string> availableFieldNames)
        {
            var byNormalized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in availableFieldNames)
            {
                var trimmed = name?.Trim();
                if (!string.IsNullOrEmpty(trimmed) && !byNormalized.ContainsKey(trimmed!))
                    byNormalized[trimmed!] = name!;
            }
            foreach (var candidate in column.Candidates)
            {
                if (byNormalized.TryGetValue(candidate, out var original))
                    return original;
            }
            return null;
        }
    }
}
