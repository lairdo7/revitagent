using System;
using RevitAgent.Contracts;

namespace RevitAgent.Addin.Bridge
{
    /// <summary>
    /// Structured, expected failure inside a command handler. The dispatcher converts
    /// it into an error response with a stable code; anything else that escapes a
    /// handler becomes INTERNAL_ERROR.
    /// </summary>
    public sealed class BridgeException : Exception
    {
        public string Code { get; }
        public string? Detail { get; }

        public BridgeException(string code, string message, string? detail = null) : base(message)
        {
            Code = code;
            Detail = detail;
        }

        public BridgeError ToError() => new BridgeError(Code, Message, Detail);

        public static BridgeException NoActiveDocument() =>
            new BridgeException(ErrorCodes.NoActiveDocument,
                "No Revit project document is active. Open a project (not the start screen or a family) and retry.");
    }
}
