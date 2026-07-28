using System.Collections.Generic;
using System.Text.Json;
using Autodesk.Revit.UI;
using RevitAgent.Contracts;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Configuration;
using RevitAgent.Core.Logging;
using RevitAgent.Core.Planning;

namespace RevitAgent.Addin.Bridge
{
    /// <summary>
    /// One deterministic bridge command. Executes strictly inside the Revit API
    /// context (the dispatcher's ExternalEvent callback) — implementations never spawn
    /// threads that touch the API.
    /// </summary>
    public interface IBridgeCommandHandler
    {
        /// <summary>Tool name this handler serves (ToolNames.*).</summary>
        string ToolName { get; }

        /// <summary>True when the handler can modify the model (gated by the write kill switch).</summary>
        bool IsWrite { get; }

        /// <summary>Executes the command and returns the result DTO (serialized by the dispatcher).</summary>
        object Execute(UIApplication uiApplication, JsonElement? args, CommandContext context);
    }

    /// <summary>Per-command services and audit enrichment slots.</summary>
    public sealed class CommandContext
    {
        public CommandContext(string correlationId, AgentConfig config, PermissionMode effectiveMode,
            IAgentLogger logger, IAuditLogger audit, PlanStore plans)
        {
            CorrelationId = correlationId;
            Config = config;
            EffectiveMode = effectiveMode;
            Logger = logger;
            Audit = audit;
            Plans = plans;
        }

        public string CorrelationId { get; }
        public AgentConfig Config { get; }
        public PermissionMode EffectiveMode { get; }
        public IAgentLogger Logger { get; }
        public IAuditLogger Audit { get; }
        public PlanStore Plans { get; }

        // Handlers fill these so the dispatcher can write a meaningful audit record.
        public string? AuditPlanId { get; set; }
        public List<long>? AuditElementIds { get; set; }
        public int? AuditElementCount { get; set; }
        public string? AuditDocumentTitle { get; set; }
        public string? AuditDocumentPathHash { get; set; }

        /// <summary>Deserializes args strictly; throws INVALID_INPUT on unknown/malformed properties.</summary>
        public T ParseArgs<T>(JsonElement? args) where T : class
        {
            if (args == null)
                throw new BridgeException(ErrorCodes.InvalidInput, $"Tool arguments of type {typeof(T).Name} are required.");
            try
            {
                var parsed = args.Value.Deserialize<T>(JsonDefaults.StrictArgs);
                if (parsed == null)
                    throw new BridgeException(ErrorCodes.InvalidInput, "Arguments deserialized to null.");
                return parsed;
            }
            catch (JsonException ex)
            {
                throw new BridgeException(ErrorCodes.InvalidInput, $"Invalid arguments: {ex.Message}");
            }
        }
    }
}
