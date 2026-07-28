using System.Collections.Generic;

namespace RevitAgent.Contracts.Dtos
{
    /// <summary>Arguments for revit_get_field_distribution.</summary>
    public sealed class FieldDistributionArgs
    {
        /// <summary>Which field to group by. Exactly one identifier must be set.</summary>
        public DistributionFieldRef Field { get; set; } = new DistributionFieldRef();

        /// <summary>
        /// Element scope. Required — a distribution over "everything" is rarely meaningful
        /// and can be enormous; at minimum filter by category or fabricationOnly.
        /// MaxResults inside the filter is ignored: the distribution always scans every match.
        /// </summary>
        public ElementQueryFilter? Query { get; set; }

        /// <summary>How many example element ids to keep per distinct value (0–50, default 5).</summary>
        public int MaxSampleIds { get; set; } = 5;
    }

    /// <summary>
    /// Field identifier for distributions. Exactly one of the four must be set.
    /// FabricationField reaches the FabricationPart properties that are not Revit
    /// parameters: "Specification", "Service", "Material", "InsulationSpecification".
    /// </summary>
    public sealed class DistributionFieldRef
    {
        public string? FabricationField { get; set; }
        public string? BuiltInParameter { get; set; }
        public string? SharedParameterGuid { get; set; }
        public string? Name { get; set; }
    }

    /// <summary>Result of revit_get_field_distribution: distinct values with counts.</summary>
    public sealed class FieldDistributionResult
    {
        public string FieldName { get; set; } = "";
        /// <summary>Locale-independent id when one exists ("fab:Specification", "bip:...", "guid:...", "name:...").</summary>
        public string? StableFieldId { get; set; }
        public int TotalElementsScanned { get; set; }
        public int ElementsWithValue { get; set; }
        /// <summary>Elements that matched the query but lack the field / have no value.</summary>
        public int ElementsMissingField { get; set; }
        public List<long> MissingFieldSampleIds { get; set; } = new List<long>();
        public int DistinctValueCount { get; set; }
        /// <summary>Groups sorted by count descending. Grouped by display value (human-meaningful), raw value kept as representative.</summary>
        public List<FieldValueGroup> Groups { get; set; } = new List<FieldValueGroup>();
        /// <summary>True when more distinct values existed than the group cap; see Notes.</summary>
        public bool GroupsTruncated { get; set; }
        public List<string> FiltersApplied { get; set; } = new List<string>();
        public List<string> Notes { get; set; } = new List<string>();
    }

    /// <summary>One distinct value observed on the scanned elements.</summary>
    public sealed class FieldValueGroup
    {
        /// <summary>Representative raw value (internal id / invariant literal) from the first element in the group.</summary>
        public string? Value { get; set; }
        /// <summary>Human-readable value the group is keyed on (falls back to the raw value).</summary>
        public string? DisplayValue { get; set; }
        public int Count { get; set; }
        /// <summary>Share of elements that have a value, 0–100, one decimal.</summary>
        public double Percent { get; set; }
        public List<long> SampleElementIds { get; set; } = new List<long>();
    }
}
