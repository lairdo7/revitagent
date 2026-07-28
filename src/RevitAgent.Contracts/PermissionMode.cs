namespace RevitAgent.Contracts
{
    /// <summary>
    /// Effective permission mode of the agent, ordered from least to most privileged.
    /// The machine-wide configuration sets a ceiling that per-user configuration
    /// cannot exceed.
    /// </summary>
    public enum PermissionMode
    {
        /// <summary>Inspection only; proposal tools are refused.</summary>
        ReadOnly = 0,

        /// <summary>Inspection plus plan/dry-run generation; execution is refused. Default.</summary>
        Preview = 1,

        /// <summary>Low-risk approved edits to the active model (parameters, custom data).</summary>
        StandardEdit = 2,

        /// <summary>Fabrication geometry/spec/service edits after additional confirmation.</summary>
        AdvancedFabricationEdit = 3,

        /// <summary>Shared standards, services, and fabrication database scope. Never a default.</summary>
        Administrator = 4,
    }

    /// <summary>How much identifying data may leave the workstation inside tool results.</summary>
    public enum DataPolicy
    {
        /// <summary>Strip file paths, usernames and workset owners from results. Default.</summary>
        MetadataOnly = 0,

        /// <summary>Include full paths and user names in results.</summary>
        Full = 1,
    }

    /// <summary>API-writability classification for a discovered field (see docs/tool-catalog.md).</summary>
    public enum Writability
    {
        Unknown = 0,
        DirectlySupported = 1,
        SupportedWithLimitations = 2,
        RequiresUserInteraction = 3,
        RequiresFabricationDatabase = 4,
        AlternativeWorkflow = 5,
        NotSafelySupported = 6,
    }
}
