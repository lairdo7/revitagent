using System.Collections.Generic;
using RevitAgent.Contracts.Dtos;

namespace RevitAgent.Contracts.Plans
{
    /// <summary>Arguments for revit_propose_parameter_change.</summary>
    public sealed class ProposeParameterChangeArgs
    {
        /// <summary>Exactly one of ElementIds / Query / UseCurrentSelection must identify the targets.</summary>
        public TargetSpec Target { get; set; } = new TargetSpec();
        public ParameterRef Parameter { get; set; } = new ParameterRef();
        public NewValueSpec NewValue { get; set; } = new NewValueSpec();
        /// <summary>One line shown to the human approver. Required.</summary>
        public string Description { get; set; } = "";
    }

    /// <summary>Target selector: exactly one strategy must be set.</summary>
    public sealed class TargetSpec
    {
        public List<long>? ElementIds { get; set; }
        public ElementQueryFilter? Query { get; set; }
        public bool UseCurrentSelection { get; set; }
    }

    /// <summary>
    /// Parameter identifier. Exactly one of the three must be set; BuiltInParameter is
    /// preferred (locale-independent), then SharedParameterGuid, then display Name.
    /// </summary>
    public sealed class ParameterRef
    {
        public string? BuiltInParameter { get; set; }
        public string? SharedParameterGuid { get; set; }
        public string? Name { get; set; }
    }

    /// <summary>Requested new value with explicit kind; numbers are in document display units unless UnitTypeId is given.</summary>
    public sealed class NewValueSpec
    {
        /// <summary>"string" | "number" | "integer" | "yesNo".</summary>
        public string Kind { get; set; } = "string";
        /// <summary>Invariant-culture literal: text, number, integer, or "true"/"false".</summary>
        public string Value { get; set; } = "";
        /// <summary>Optional ForgeTypeId unit override for numeric values (e.g. "autodesk.unit.unit:inches-1.0.1").</summary>
        public string? UnitTypeId { get; set; }
    }
}
