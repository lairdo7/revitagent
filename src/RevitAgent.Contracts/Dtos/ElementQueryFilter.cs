using System.Collections.Generic;

namespace RevitAgent.Contracts.Dtos
{
    /// <summary>
    /// Declarative element query. All supplied criteria are AND-combined.
    /// See docs/tool-catalog.md for semantics.
    /// </summary>
    public sealed class ElementQueryFilter
    {
        /// <summary>BuiltInCategory enum names, e.g. "OST_FabricationDuctwork".</summary>
        public List<string>? Categories { get; set; }
        public bool FabricationOnly { get; set; }
        public string? ServiceName { get; set; }
        public string? ServiceAbbreviation { get; set; }
        public string? FamilyName { get; set; }
        public string? TypeName { get; set; }
        public string? LevelName { get; set; }
        public string? WorksetName { get; set; }
        /// <summary>Restrict to elements visible in this view.</summary>
        public long? ViewId { get; set; }
        public bool SelectionOnly { get; set; }
        public List<long>? ElementIds { get; set; }
        public ParameterEqualsFilter? ParameterEquals { get; set; }
        /// <summary>Default 500; hard server-side cap 2000.</summary>
        public int MaxResults { get; set; } = 500;
        public bool IncludeBoundingBox { get; set; }
    }

    /// <summary>Matches elements whose parameter (by display name or built-in id) equals a value.</summary>
    public sealed class ParameterEqualsFilter
    {
        public string? Name { get; set; }
        public string? BuiltInParameter { get; set; }
        /// <summary>Compared against both the raw value and the display string, case-insensitive.</summary>
        public string Value { get; set; } = "";
    }
}
