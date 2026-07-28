using System;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.UI;
using RevitAgent.Contracts;
using RevitAgent.Core.Configuration;
using RevitAgent.Ipc;

namespace RevitAgent.Addin.Bridge
{
    /// <summary>
    /// Receives authenticated frames from the pipe server (background thread), queues
    /// them, and raises the ExternalEvent so Revit picks them up in a valid API
    /// context. Never touches the Revit API itself.
    /// </summary>
    public sealed class BridgeRequestSink : IBridgeRequestSink
    {
        private readonly CommandQueue _queue;
        private readonly ExternalEvent _externalEvent;
        private readonly AgentConfig _config;
        private readonly Func<PipeFrame> _helloOkFactory;

        public BridgeRequestSink(CommandQueue queue, ExternalEvent externalEvent,
            AgentConfig config, Func<PipeFrame> helloOkFactory)
        {
            _queue = queue;
            _externalEvent = externalEvent;
            _config = config;
            _helloOkFactory = helloOkFactory;
        }

        public PipeFrame BuildHelloOk() => _helloOkFactory();

        public void TryCancel(string requestId) => _queue.TryCancel(requestId);

        public async Task<PipeFrame> HandleRequestAsync(PipeFrame request, CancellationToken ct)
        {
            var id = request.Id!;
            var command = new PendingCommand(request);

            if (!_queue.TryEnqueue(command))
            {
                return PipeFrame.ResponseError(id, new BridgeError(ErrorCodes.RevitBusy,
                    $"The Revit command queue is full ({_config.MaxQueueDepth} pending). Retry shortly."), 0);
            }

            var raised = _externalEvent.Raise();
            if (raised == ExternalEventRequest.Denied || raised == ExternalEventRequest.TimedOut)
            {
                command.MarkCancelled();
                return PipeFrame.ResponseError(id, new BridgeError(ErrorCodes.RevitBusy,
                    "Revit cannot accept external events right now (a modal dialog or another add-in may be blocking)."), 0);
            }

            // Server-side guard so an abandoned request cannot leak forever. The client
            // enforces the real per-call timeout; this is a generous upper bound.
            var guardMs = Math.Max(request.TimeoutMs ?? _config.ExecuteTimeoutMs, _config.ExecuteTimeoutMs) + 30_000;
            var completed = await Task.WhenAny(command.Completion.Task, Task.Delay(guardMs, ct)).ConfigureAwait(false);
            if (completed != command.Completion.Task)
            {
                command.MarkCancelled();
                return PipeFrame.ResponseError(id, new BridgeError(ErrorCodes.Timeout,
                    "Revit did not process the command in time. It may be showing a modal dialog."), guardMs);
            }
            return await command.Completion.Task.ConfigureAwait(false);
        }
    }
}
