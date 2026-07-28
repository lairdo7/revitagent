using System.Collections.Generic;

namespace RevitAgent.Contracts.Dtos
{
    /// <summary>One Revit parameter as observed on an element or its type.</summary>
    public sealed class ParameterData
    {
        public string Name { get; set; } = "";
        /// <summary>BuiltInParameter enum name when applicable (locale-independent identifier), else null.</summary>
        public string? BuiltInParameter { get; set; }
        /// <summary>Shared parameter GUID when applicable.</summary>
        public string? SharedParameterGuid { get; set; }
        /// <summary>"String" | "Integer" | "Double" | "ElementId" | "None".</summary>
        public string StorageType { get; set; } = "None";
        /// <summary>ForgeTypeId of the data type (spec), e.g. "autodesk.spec.aeccorm:pressure-2.0.0"; null if not measurable.</summary>
        public string? DataTypeId { get; set; }
        /// <summary>ForgeTypeId of the display unit; null for non-measurable parameters.</summary>
        public string? UnitTypeId { get; set; }
        public bool IsReadOnly { get; set; }
        public bool HasValue { get; set; }
        /// <summary>True when the parameter lives on the element type, not the instance.</summary>
        public bool IsTypeParameter { get; set; }
        public bool IsShared { get; set; }
        public string? GroupName { get; set; }
        /// <summary>Raw value: string content, integer, internal-unit double, or element id — invariant-culture formatted.</summary>
        public string? RawValue { get; set; }
        /// <summary>Revit's formatted display string (AsValueString), locale/document-unit dependent.</summary>
        public string? DisplayValue { get; set; }
    }

    /// <summary>Full inspection payload for one element.</summary>
    public sealed class ElementDetails
    {
        public ElementSummary Summary { get; set; } = new ElementSummary();
        public List<ParameterData> InstanceParameters { get; set; } = new List<ParameterData>();
        public List<ParameterData> TypeParameters { get; set; } = new List<ParameterData>();
        public FabricationPartData? Fabrication { get; set; }
    }
}
