namespace RevitAgent.Contracts.Plans
{
    /// <summary>Arguments for revit_propose_fabrication_field_change.</summary>
    public sealed class ProposeFabricationFieldChangeArgs
    {
        /// <summary>Exactly one of ElementIds / Query / UseCurrentSelection must identify the targets.</summary>
        public TargetSpec Target { get; set; } = new TargetSpec();
        /// <summary>"Specification" | "Service".</summary>
        public string Field { get; set; } = "";
        /// <summary>
        /// Name to resolve against the document's loaded fabrication configuration (e.g. "-4WG" for a
        /// Specification, or "-4in WG" for a Service). Matched case-insensitively against the name and
        /// abbreviation the fabrication configuration reports for each candidate.
        /// </summary>
        public string NewValueName { get; set; } = "";
        /// <summary>One line shown to the human approver. Required.</summary>
        public string Description { get; set; } = "";
    }
}
