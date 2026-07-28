namespace RevitAgent.Contracts
{
    /// <summary>
    /// Stable, machine-readable error codes used across MCP results, pipe frames,
    /// audit records and logs. Codes are part of the public contract: never rename,
    /// only add.
    /// </summary>
    public static class ErrorCodes
    {
        // Input / protocol
        public const string InvalidInput = "INVALID_INPUT";
        public const string AuthFailed = "AUTH_FAILED";
        public const string ProtocolMismatch = "PROTOCOL_MISMATCH";
        public const string BridgeDisconnected = "BRIDGE_DISCONNECTED";
        public const string Timeout = "TIMEOUT";
        public const string Cancelled = "CANCELLED";
        public const string RevitBusy = "REVIT_BUSY";
        public const string DuplicateRequest = "DUPLICATE_REQUEST";
        public const string InternalError = "INTERNAL_ERROR";

        // Document state
        public const string NoActiveDocument = "NO_ACTIVE_DOCUMENT";
        public const string DocumentIsLinked = "DOCUMENT_IS_LINKED";
        public const string DocumentMismatch = "DOCUMENT_MISMATCH";
        public const string DocumentIsReadOnly = "DOCUMENT_IS_READONLY";

        // Elements
        public const string ElementNotFound = "ELEMENT_NOT_FOUND";
        public const string StaleElementId = "STALE_ELEMENT_ID";
        public const string UnsupportedElementType = "UNSUPPORTED_ELEMENT_TYPE";
        public const string OwnedByOtherUser = "OWNED_BY_OTHER_USER";
        public const string WorksetNotEditable = "WORKSET_NOT_EDITABLE";

        // Parameters / values
        public const string ParameterNotFound = "PARAMETER_NOT_FOUND";
        public const string ParameterReadOnly = "PARAMETER_READ_ONLY";
        public const string ParameterAmbiguous = "PARAMETER_AMBIGUOUS";
        public const string ValueTypeMismatch = "VALUE_TYPE_MISMATCH";
        public const string UnitParseError = "UNIT_PARSE_ERROR";

        // Fabrication
        public const string FabricationConfigMissing = "FABRICATION_CONFIG_MISSING";
        public const string NotAFabricationPart = "NOT_A_FABRICATION_PART";
        public const string RequiresFabricationDatabase = "REQUIRES_FABRICATION_DATABASE";
        public const string SpecificationNotFound = "SPECIFICATION_NOT_FOUND";
        public const string ServiceNotFound = "SERVICE_NOT_FOUND";

        // Spools / assemblies / drawing creation
        public const string NameAlreadyInUse = "NAME_ALREADY_IN_USE";
        public const string AlreadyInAssembly = "ALREADY_IN_ASSEMBLY";
        public const string TitleBlockNotFound = "TITLE_BLOCK_NOT_FOUND";
        public const string InvalidAssemblyMembers = "INVALID_ASSEMBLY_MEMBERS";

        // Permissions / plans
        public const string PermissionDenied = "PERMISSION_DENIED";
        public const string WritesDisabled = "WRITES_DISABLED";
        public const string ToolNotAllowed = "TOOL_NOT_ALLOWED";
        public const string LimitExceeded = "LIMIT_EXCEEDED";
        public const string PlanNotFound = "PLAN_NOT_FOUND";
        public const string PlanNotApproved = "PLAN_NOT_APPROVED";
        public const string PlanExpired = "PLAN_EXPIRED";
        public const string PlanAlreadyExecuted = "PLAN_ALREADY_EXECUTED";
        public const string NothingToRollBack = "NOTHING_TO_ROLL_BACK";

        // Execution
        public const string TransactionFailed = "TRANSACTION_FAILED";
        public const string ValidationFailed = "VALIDATION_FAILED";
        public const string PartialFailure = "PARTIAL_FAILURE";
    }
}
