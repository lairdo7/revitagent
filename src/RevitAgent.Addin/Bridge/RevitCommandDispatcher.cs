using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using Autodesk.Revit.UI;
using RevitAgent.Contracts;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Configuration;
using RevitAgent.Core.Logging;
using RevitAgent.Core.Planning;
using RevitAgent.Ipc;

namespace RevitAgent.Addin.Bridge
{
    /// <summary>
    /// The single ExternalEvent handler. Revit invokes Execute on the UI thread in a
    /// valid API context; we drain the queue there. This is the ONLY place bridge
    /// commands touch the Revit API.
    /// </summary>
    public sealed class RevitCommandDispatcher : IExternalEventHandler
    {
        private readonly CommandQueue _queue;
        private readonly IReadOnlyDictionary<string, IBridgeCommandHandler> _handlers;
        private readonly AgentConfig _config;
        private readonly PermissionMode _effectiveMode;
        private readonly IAgentLogger _logger;
        private readonly IAuditLogger _audit;
        private readonly PlanStore _plans;

        public RevitCommandDispatcher(
            CommandQueue queue,
            IEnumerable<IBridgeCommandHandler> handlers,
            AgentConfig config,
            PermissionMode effectiveMode,
            IAgentLogger logger,
            IAuditLogger audit,
            PlanStore plans)
        {
            _queue = queue;
            _config = config;
            _effectiveMode = effectiveMode;
            _logger = logger;
            _audit = audit;
            _plans = plans;
            var map = new Dictionary<string, IBridgeCommandHandler>(StringComparer.Ordinal);
            foreach (var handler in handlers) map[handler.ToolName] = handler;
            _handlers = map;
        }

        public string GetName() => "RevitAgent command dispatcher";

        public void Execute(UIApplication app)
        {
            while (_queue.TryDequeue(out var command) && command != null)
            {
                var id = command.Request.Id ?? Guid.NewGuid().ToString("N");
                var tool = command.Request.Tool ?? "";
                var stopwatch = Stopwatch.StartNew();
                var context = new CommandContext(id, _config, _effectiveMode, _logger, _audit, _plans);
                PipeFrame response;
                string? errorCode = null;

                try
                {
                    if (command.IsCancelled)
                        throw new BridgeException(ErrorCodes.Cancelled, "The request was cancelled before it started.");

                    if (!_handlers.TryGetValue(tool, out var handler))
                        throw new BridgeException(ErrorCodes.InvalidInput, $"Unknown tool '{tool}'.");

                    if (_config.DisabledTools.Contains(tool))
                        throw new BridgeException(ErrorCodes.ToolNotAllowed, $"Tool '{tool}' is disabled by configuration.");

                    if (handler.IsWrite && !_config.WritesEnabled)
                        throw new BridgeException(ErrorCodes.WritesDisabled,
                            "All write tools are centrally disabled (writesEnabled=false in the machine configuration).");

                    if (handler.IsWrite && _config.AllowedWriteTools != null && !_config.AllowedWriteTools.Contains(tool))
                        throw new BridgeException(ErrorCodes.ToolNotAllowed,
                            $"Write tool '{tool}' is not on the configured allowlist.");

                    var result = handler.Execute(app, command.Request.Args, context);
                    response = PipeFrame.ResponseOk(id, result, stopwatch.ElapsedMilliseconds);
                }
                catch (BridgeException bex)
                {
                    errorCode = bex.Code;
                    response = PipeFrame.ResponseError(id, bex.ToError(), stopwatch.ElapsedMilliseconds);
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException rex)
                {
                    errorCode = ErrorCodes.InternalError;
                    _logger.Error($"Revit API exception in '{tool}'", rex, id);
                    response = PipeFrame.ResponseError(id,
                        new BridgeError(ErrorCodes.InternalError, $"Revit API error: {rex.Message}"),
                        stopwatch.ElapsedMilliseconds);
                }
                catch (Exception ex)
                {
                    errorCode = ErrorCodes.InternalError;
                    _logger.Error($"Unhandled exception in '{tool}'", ex, id);
                    response = PipeFrame.ResponseError(id,
                        new BridgeError(ErrorCodes.InternalError, $"Unexpected error: {ex.Message}"),
                        stopwatch.ElapsedMilliseconds);
                }

                WriteAudit(tool, id, context, errorCode, stopwatch.ElapsedMilliseconds, response);
                command.Completion.TrySetResult(response);
            }
        }

        private void WriteAudit(string tool, string correlationId, CommandContext context,
            string? errorCode, long durationMs, PipeFrame response)
        {
            try
            {
                _audit.Append(new AuditRecord
                {
                    Tool = tool,
                    CorrelationId = correlationId,
                    EventKind = errorCode == null ? "request" : "error",
                    PermissionMode = _effectiveMode.ToString(),
                    PlanId = context.AuditPlanId,
                    AffectedElementCount = context.AuditElementCount,
                    ElementIds = Truncate(context.AuditElementIds),
                    DocumentTitle = context.AuditDocumentTitle,
                    DocumentPathHash = context.AuditDocumentPathHash,
                    Result = response.Ok == true ? "ok" : "error",
                    ErrorCode = errorCode,
                    DurationMs = durationMs,
                });
            }
            catch (Exception ex)
            {
                // Read commands may proceed unaudited-in-file (still logged); write
                // handlers audit inline BEFORE committing and abort on failure there.
                _logger.Error("Audit append failed", ex, correlationId);
            }
        }

        private static List<long>? Truncate(List<long>? ids)
        {
            if (ids == null || ids.Count <= 100) return ids;
            return ids.GetRange(0, 100);
        }
    }
}
