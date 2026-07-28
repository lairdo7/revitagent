namespace RevitAgent.Contracts
{
    /// <summary>MCP tool names. Single source of truth for server and add-in routing.</summary>
    public static class ToolNames
    {
        public const string HealthCheck = "revit_health_check";
        public const string GetActiveDocument = "revit_get_active_document";
        public const string GetCurrentSelection = "revit_get_current_selection";
        public const string QueryElements = "revit_query_elements";
        public const string GetElementDetails = "revit_get_element_details";
        public const string GetFabricationPartDetails = "revit_get_fabrication_part_details";
        public const string CompareFabricationParts = "revit_compare_fabrication_parts";
        public const string GetFieldDistribution = "revit_get_field_distribution";
        public const string ProposeParameterChange = "revit_propose_parameter_change";
        public const string ProposeFabricationFieldChange = "revit_propose_fabrication_field_change";
        public const string ProposeSpoolPackage = "revit_propose_spool_package";
        public const string GetPlan = "revit_get_plan";
        public const string ExecuteApprovedPlan = "revit_execute_approved_plan";
        public const string RollbackLastOperation = "revit_rollback_last_operation";
        public const string GetPermissionState = "revit_get_permission_state";
    }
}
