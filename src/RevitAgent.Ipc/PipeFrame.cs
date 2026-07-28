using System.Text.Json;
using RevitAgent.Contracts;

namespace RevitAgent.Ipc
{
    /// <summary>Frame type discriminators.</summary>
    public static class FrameTypes
    {
        public const string Hello = "hello";
        public const string HelloOk = "helloOk";
        public const string HelloError = "helloError";
        public const string Request = "request";
        public const string Response = "response";
        public const string Cancel = "cancel";
        public const string Event = "event";
    }

    /// <summary>
    /// One JSON-lines wire frame (docs/ipc-protocol.md). This is a flat wire record,
    /// not a domain model: which fields are populated depends on Type. Unknown JSON
    /// properties are ignored (additive protocol evolution).
    /// </summary>
    public sealed class PipeFrame
    {
        public string Type { get; set; } = "";

        // Correlation (request/response/cancel)
        public string? Id { get; set; }

        // hello
        public int? ProtocolVersion { get; set; }
        public string? Token { get; set; }
        public string? Client { get; set; }

        // helloOk
        public string? RevitVersion { get; set; }
        public string? AddinVersion { get; set; }
        public string? PermissionMode { get; set; }
        public bool? WritesEnabled { get; set; }

        // request
        public string? Tool { get; set; }
        public JsonElement? Args { get; set; }
        public int? TimeoutMs { get; set; }

        // response
        public bool? Ok { get; set; }
        public long? DurationMs { get; set; }
        public JsonElement? Result { get; set; }
        public BridgeError? Error { get; set; }

        // event
        public string? Event { get; set; }
        public JsonElement? Data { get; set; }

        public string ToJsonLine() => JsonSerializer.Serialize(this, JsonDefaults.Wire);

        public static PipeFrame? FromJsonLine(string line) =>
            JsonSerializer.Deserialize<PipeFrame>(line, JsonDefaults.Wire);

        public static PipeFrame ResponseOk(string id, object? result, long durationMs)
        {
            return new PipeFrame
            {
                Type = FrameTypes.Response,
                Id = id,
                Ok = true,
                DurationMs = durationMs,
                Result = result == null
                    ? (JsonElement?)null
                    : JsonSerializer.SerializeToElement(result, JsonDefaults.Wire),
            };
        }

        public static PipeFrame ResponseError(string id, BridgeError error, long durationMs) =>
            new PipeFrame { Type = FrameTypes.Response, Id = id, Ok = false, Error = error, DurationMs = durationMs };
    }
}
