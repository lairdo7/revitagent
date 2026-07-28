using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using RevitAgent.Ipc;

namespace RevitAgent.Addin.Bridge
{
    /// <summary>A bridge request waiting for (or being processed by) the Revit API context.</summary>
    public sealed class PendingCommand
    {
        private int _cancelled;

        public PendingCommand(PipeFrame request)
        {
            Request = request;
            Completion = new TaskCompletionSource<PipeFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
            EnqueuedUtc = DateTimeOffset.UtcNow;
        }

        public PipeFrame Request { get; }
        public TaskCompletionSource<PipeFrame> Completion { get; }
        public DateTimeOffset EnqueuedUtc { get; }

        public bool IsCancelled => Volatile.Read(ref _cancelled) == 1;
        public void MarkCancelled() => Interlocked.Exchange(ref _cancelled, 1);
    }

    /// <summary>
    /// FIFO handoff between the pipe thread and the Revit ExternalEvent handler.
    /// Bounded so a flood of requests cannot pile onto the Revit UI thread (T8).
    /// </summary>
    public sealed class CommandQueue
    {
        private readonly ConcurrentQueue<PendingCommand> _queue = new ConcurrentQueue<PendingCommand>();
        private readonly ConcurrentDictionary<string, PendingCommand> _byId = new ConcurrentDictionary<string, PendingCommand>();
        private readonly int _maxDepth;
        private int _depth;

        public CommandQueue(int maxDepth) => _maxDepth = maxDepth;

        public bool TryEnqueue(PendingCommand command)
        {
            if (Interlocked.Increment(ref _depth) > _maxDepth)
            {
                Interlocked.Decrement(ref _depth);
                return false;
            }
            if (command.Request.Id != null) _byId[command.Request.Id] = command;
            _queue.Enqueue(command);
            return true;
        }

        public bool TryDequeue(out PendingCommand? command)
        {
            if (_queue.TryDequeue(out var cmd))
            {
                Interlocked.Decrement(ref _depth);
                if (cmd.Request.Id != null) _byId.TryRemove(cmd.Request.Id, out _);
                command = cmd;
                return true;
            }
            command = null;
            return false;
        }

        /// <summary>Cancels a still-queued command by request id (cancel frames).</summary>
        public void TryCancel(string requestId)
        {
            if (_byId.TryGetValue(requestId, out var cmd)) cmd.MarkCancelled();
        }
    }
}
