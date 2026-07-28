using System.Collections.Generic;

namespace RevitAgent.Contracts.Dtos
{
    /// <summary>Fabrication-specific data for a FabricationPart element.</summary>
    public sealed class FabricationPartData
    {
        public int ServiceId { get; set; }
        public string? ServiceName { get; set; }
        public string? ServiceAbbreviation { get; set; }
        /// <summary>Fabrication pattern (CID) number.</summary>
        public int? PatternNumber { get; set; }
        public string? ProductCode { get; set; }
        public string? ItemNumber { get; set; }
        public string? Alias { get; set; }
        public string? Size { get; set; }
        public string? SpecificationName { get; set; }
        public string? InsulationSpecificationName { get; set; }
        public string? Material { get; set; }
        public bool IsAStraight { get; set; }
        public bool IsATap { get; set; }
        public bool IsAHanger { get; set; }
        /// <summary>Index into the product list when the part is a product-listed item; -1 otherwise.</summary>
        public int ProductListEntry { get; set; } = -1;
        public List<FabricationDimensionData> Dimensions { get; set; } = new List<FabricationDimensionData>();
        public List<FabricationCustomDataEntry> CustomData { get; set; } = new List<FabricationCustomDataEntry>();
        public List<ConnectorData> Connectors { get; set; } = new List<ConnectorData>();
    }

    /// <summary>A named fabrication dimension (e.g. Width, Depth, Length).</summary>
    public sealed class FabricationDimensionData
    {
        public string Name { get; set; } = "";
        /// <summary>Numeric value in Revit internal units; null when the dimension is calculated.</summary>
        public double? Value { get; set; }
        /// <summary>Calculated dimensions expose a string value instead of a number.</summary>
        public string? CalculatedValue { get; set; }
        /// <summary>"NoUnits" | "Linear" | "Angular".</summary>
        public string UnitType { get; set; } = "";
        public bool IsModifiable { get; set; }
        public bool IsCalculated { get; set; }
    }

    /// <summary>One fabrication custom-data field on a part.</summary>
    public sealed class FabricationCustomDataEntry
    {
        public int CustomDataId { get; set; }
        public string Name { get; set; } = "";
        /// <summary>"Text" | "Integer" | "Real" | "None".</summary>
        public string ValueType { get; set; } = "None";
        public string? Value { get; set; }
    }

    /// <summary>Connector state on a part.</summary>
    public sealed class ConnectorData
    {
        public int Index { get; set; }
        public string? Shape { get; set; }
        public string? Domain { get; set; }
        public bool IsConnected { get; set; }
        public long? ConnectedToElementId { get; set; }
        /// <summary>Connector origin in internal units.</summary>
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
    }

    /// <summary>Result of revit_compare_fabrication_parts: only the fields that differ.</summary>
    public sealed class ElementComparisonResult
    {
        public long ElementIdA { get; set; }
        public long ElementIdB { get; set; }
        public string? SummaryA { get; set; }
        public string? SummaryB { get; set; }
        public List<FieldDifference> Differences { get; set; } = new List<FieldDifference>();
        public List<string> Notes { get; set; } = new List<string>();
    }

    /// <summary>One differing field between two compared elements.</summary>
    public sealed class FieldDifference
    {
        /// <summary>"parameter" | "typeParameter" | "fabrication" | "customData" | "dimension".</summary>
        public string Source { get; set; } = "";
        public string FieldName { get; set; } = "";
        /// <summary>Locale-independent identifier when one exists (BuiltInParameter name, custom data id).</summary>
        public string? StableId { get; set; }
        public string? ValueA { get; set; }
        public string? ValueB { get; set; }
        public Writability Writability { get; set; }
        public string? WritabilityReason { get; set; }
    }
}
