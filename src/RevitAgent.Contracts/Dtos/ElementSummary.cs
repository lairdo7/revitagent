using System.Collections.Generic;

namespace RevitAgent.Contracts.Dtos
{
    /// <summary>Compact element descriptor returned by selection and query tools.</summary>
    public sealed class ElementSummary
    {
        public long ElementId { get; set; }
        /// <summary>Stable across sessions and worksharing; used for stale-id detection.</summary>
        public string UniqueId { get; set; } = "";
        public string? Category { get; set; }
        public string? Name { get; set; }
        public string? FamilyName { get; set; }
        public string? TypeName { get; set; }
        public string? LevelName { get; set; }
        public string? WorksetName { get; set; }
        /// <summary>Null unless workshared and owned; policy-filtered.</summary>
        public string? OwnedBy { get; set; }
        public bool IsFabricationPart { get; set; }
        public string? FabricationServiceName { get; set; }
        public string? FabricationServiceAbbreviation { get; set; }
        public BoundingBoxDto? BoundingBox { get; set; }
    }

    /// <summary>Axis-aligned bounding box in Revit internal units (decimal feet).</summary>
    public sealed class BoundingBoxDto
    {
        public double MinX { get; set; }
        public double MinY { get; set; }
        public double MinZ { get; set; }
        public double MaxX { get; set; }
        public double MaxY { get; set; }
        public double MaxZ { get; set; }
    }

    /// <summary>Result envelope for element queries; explicit about truncation.</summary>
    public sealed class ElementQueryResult
    {
        public int TotalMatched { get; set; }
        public int Returned { get; set; }
        public bool Truncated { get; set; }
        public List<ElementSummary> Elements { get; set; } = new List<ElementSummary>();
        public List<string> FiltersApplied { get; set; } = new List<string>();
    }
}
