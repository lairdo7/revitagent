using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RevitAgent.Contracts;
using RevitAgent.Core.Configuration;
using RevitAgent.Ipc;

namespace RevitAgent.McpServer
{
    /// <summary>
    /// Thin service the MCP tools use to reach Revit. Owns result rendering so every
    /// tool returns the same envelope: {"ok":true,"result":…} or {"ok":false,"error":…}.
    /// </summary>
    public sealed class BridgeService
    {
        public const string Version = "0.1.0";

        private static readonly JsonSerializerOptions Pretty = new(JsonDefaults.Wire) { WriteIndented = true };

        private readonly BridgeClient _client;
        private readonly AgentConfig _config;

        public BridgeService(BridgeClient client, AgentConfig config)
        {
            _client = client;
            _config = config;
        }

        public BridgeClient Client => _client;
        public AgentConfig Config => _config;

        /// <summary>Invokes a read tool with the standard read timeout.</summary>
        public async Task<string> ReadAsync(string tool, object? args, CancellationToken ct = default) =>
            Render(await _client.InvokeToolAsync(tool, args, _config.ReadTimeoutMs, ct).ConfigureAwait(false));

        /// <summary>Invokes an execute/plan tool with the long timeout.</summary>
        public async Task<string> ExecuteAsync(string tool, object? args, CancellationToken ct = default) =>
            Render(await _client.InvokeToolAsync(tool, args, _config.ExecuteTimeoutMs, ct).ConfigureAwait(false));

        public static string Render(BridgeToolResult result)
        {
            object envelope = result.Ok
                ? new { ok = true, durationMs = result.DurationMs, result = result.Result }
                : new { ok = false, durationMs = result.DurationMs, error = result.Error };
            return JsonSerializer.Serialize(envelope, Pretty);
        }

        public static string RenderError(BridgeError error) =>
            JsonSerializer.Serialize(new { ok = false, error }, Pretty);
    }
}
