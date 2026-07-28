namespace RevitAgent.Contracts
{
    /// <summary>Structured error carried in pipe responses and MCP tool results.</summary>
    public sealed class BridgeError
    {
        public string Code { get; set; } = ErrorCodes.InternalError;
        public string Message { get; set; } = "";
        /// <summary>Optional machine-readable detail (offending property, element id, etc.).</summary>
        public string? Detail { get; set; }

        public BridgeError() { }

        public BridgeError(string code, string message, string? detail = null)
        {
            Code = code;
            Message = message;
            Detail = detail;
        }
    }
}
