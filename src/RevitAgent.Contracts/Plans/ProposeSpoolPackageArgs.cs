using System.Collections.Generic;

namespace RevitAgent.Contracts.Plans
{
    /// <summary>Arguments for revit_propose_spool_package.</summary>
    public sealed class ProposeSpoolPackageArgs
    {
        /// <summary>Exactly one of ElementIds / Query / UseCurrentSelection must identify the members.</summary>
        public TargetSpec Target { get; set; } = new TargetSpec();
        /// <summary>
        /// The spool identity: becomes the Revit assembly name, the SpoolName property on every
        /// member FabricationPart, and the prefix of every created view/schedule/sheet name.
        /// </summary>
        public string SpoolName { get; set; } = "";
        /// <summary>One line shown to the human approver. Required.</summary>
        public string Description { get; set; } = "";
        public SpoolPackageOptions Options { get; set; } = new SpoolPackageOptions();
    }

    /// <summary>What the spool package should contain beyond the assembly itself.</summary>
    public sealed class SpoolPackageOptions
    {
        /// <summary>Create an assembly part-list schedule scoped to the spool. Default true.</summary>
        public bool CreatePartListSchedule { get; set; } = true;
        /// <summary>Create a sheet, place the views and the part list on it. Default true.</summary>
        public bool CreateSheet { get; set; } = true;
        /// <summary>
        /// Views to create for the spool. Allowed tokens: "3D", "Top", "Bottom", "Left",
        /// "Right", "Front", "Back", "DetailA", "DetailB", "HorizontalDetail".
        /// Default: 3D + Front + Top.
        /// </summary>
        public List<string> Views { get; set; } = new List<string> { "3D", "Front", "Top" };
        /// <summary>Sheet number; defaults to "SP-{spoolName}" (sanitized). Must be unused in the document.</summary>
        public string? SheetNumber { get; set; }
        /// <summary>Also stamp FabricationPart.SpoolName on every member. Default true.</summary>
        public bool SetSpoolNameOnParts { get; set; } = true;
        /// <summary>
        /// Title block to use for the sheet, matched by case-insensitive substring against the
        /// loaded title block family/type names. Null picks automatically: a name containing
        /// "fabrication" or "spool" wins, then the largest "(W x H)" advertised in a name,
        /// then the first loaded block.
        /// </summary>
        public string? TitleBlockName { get; set; }
    }

    /// <summary>
    /// Resolved creation spec carried inside an OperationPlan. Everything the executor
    /// needs is precomputed at propose time so the approver sees exactly what will exist.
    /// </summary>
    public sealed class SpoolPackageSpec
    {
        public string SpoolName { get; set; } = "";
        public bool SetSpoolNameOnParts { get; set; } = true;
        public bool CreatePartListSchedule { get; set; } = true;
        public bool CreateSheet { get; set; } = true;
        /// <summary>Normalized view tokens (see SpoolPackageOptions.Views).</summary>
        public List<string> Views { get; set; } = new List<string>();
        /// <summary>Final view names, index-aligned with Views.</summary>
        public List<string> ViewNames { get; set; } = new List<string>();
        public string? ScheduleName { get; set; }
        public string? SheetNumber { get; set; }
        public string? SheetName { get; set; }
        /// <summary>Title block type used for the sheet; 0 when no sheet will be created.</summary>
        public long TitleBlockTypeId { get; set; }
        /// <summary>Category id that names the assembly (majority category of the members).</summary>
        public long NamingCategoryId { get; set; }
    }
}
