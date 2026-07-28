using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RevitAgent.Contracts;

namespace RevitAgent.Ipc
{
    /// <summary>
    /// What the pipe server needs from its host (the Revit add-in). Implementations
    /// must never touch the Revit API on the calling thread — they enqueue and await.
    /// </summary>
    public interface IBridgeRequestSink
    {
        /// <summary>Handles one authenticated request frame; must always return a response frame.</summary>
        Task<PipeFrame> HandleRequestAsync(PipeFrame request, CancellationToken ct);

        /// <summary>Marks a queued (not yet started) command as cancelled. Best effort.</summary>
        void TryCancel(string requestId);

        /// <summary>Facts for the helloOk frame.</summary>
        PipeFrame BuildHelloOk();
    }

    /// <summary>
    /// Add-in side of the bridge. Hosts the named pipe (CurrentUserOnly), enforces the
    /// handshake secret, and forwards authenticated requests to the sink. Accepts one
    /// client at a time; reconnection is a new accept iteration.
    /// </summary>
    public sealed class BridgePipeServer : IDisposable
    {
        private readonly string _pipeName;
        private readonly Func<string?> _currentToken;
        private readonly IBridgeRequestSink _sink;
        private readonly Action<string>? _log;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly SemaphoreSlim _writeGate = new SemaphoreSlim(1, 1);
        private Task? _acceptLoop;
        private StreamWriter? _currentWriter;

        public BridgePipeServer(string pipeName, Func<string?> currentToken, IBridgeRequestSink sink, Action<string>? log = null)
        {
            _pipeName = pipeName;
            _currentToken = currentToken;
            _sink = sink;
            _log = log;
        }

        public void Start()
        {
            if (_acceptLoop != null) throw new InvalidOperationException("Already started.");
            _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }

        /// <summary>Pushes an unsolicited event to the connected client (no-op when none).</summary>
        public async Task PushEventAsync(string eventName, object? data)
        {
            var writer = _currentWriter;
            if (writer == null) return;
            var frame = new PipeFrame
            {
                Type = FrameTypes.Event,
                Event = eventName,
                Data = data == null ? (JsonElement?)null : JsonSerializer.SerializeToElement(data, JsonDefaults.Wire),
            };
            try
            {
                await WriteAsync(writer, frame, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                // Client is gone; the accept loop will recycle.
            }
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                NamedPipeServerStream? pipe = null;
                try
                {
                    pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    await HandleConnectionAsync(pipe, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _log?.Invoke($"Bridge connection error: {ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    _currentWriter = null;
                    try { pipe?.Dispose(); } catch (IOException) { }
                }
            }
        }

        private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
        {
            var reader = new StreamReader(pipe, new UTF8Encoding(false));
            var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };

            // --- Handshake: first frame must be a valid hello ---
            var line = await reader.ReadLineAsync().ConfigureAwait(false);
            var hello = line == null ? null : SafeParse(line);
            if (hello == null || hello.Type != FrameTypes.Hello)
            {
                await WriteAsync(writer, HelloError(ErrorCodes.AuthFailed, "Expected a hello frame."), ct).ConfigureAwait(false);
                return;
            }
            if (hello.ProtocolVersion != PipeNames.ProtocolVersion)
            {
                await WriteAsync(writer, HelloError(ErrorCodes.ProtocolMismatch,
                    $"Protocol {hello.ProtocolVersion} not supported; server speaks {PipeNames.ProtocolVersion}."), ct)
                    .ConfigureAwait(false);
                return;
            }
            var expected = _currentToken();
            if (expected == null || hello.Token == null || !FixedTimeEquals(expected, hello.Token))
            {
                _log?.Invoke("Bridge handshake rejected: bad token.");
                await WriteAsync(writer, HelloError(ErrorCodes.AuthFailed, "Invalid session token."), ct).ConfigureAwait(false);
                return;
            }

            await WriteAsync(writer, _sink.BuildHelloOk(), ct).ConfigureAwait(false);
            _currentWriter = writer;
            _log?.Invoke($"Bridge client connected: {hello.Client}");

            // --- Authenticated frame loop ---
            while (!ct.IsCancellationRequested
                   && (line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                var frame = SafeParse(line);
                if (frame == null) continue;

                if (frame.Type == FrameTypes.Cancel && frame.Id != null)
                {
                    _sink.TryCancel(frame.Id);
                    continue;
                }

                if (frame.Type != FrameTypes.Request || frame.Id == null || string.IsNullOrEmpty(frame.Tool))
                {
                    continue; // Malformed post-handshake frames are dropped, not fatal.
                }

                // Handle each request on the thread pool so a slow command doesn't
                // block reads (cancel frames must still get through).
                _ = Task.Run(async () =>
                {
                    PipeFrame response;
                    try
                    {
                        response = await _sink.HandleRequestAsync(frame, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        response = PipeFrame.ResponseError(frame.Id!,
                            new BridgeError(ErrorCodes.InternalError, $"Unhandled bridge error: {ex.Message}"), 0);
                    }
                    try
                    {
                        await WriteAsync(writer, response, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                    {
                        // Client disconnected before the response; nothing to do.
                    }
                }, CancellationToken.None);
            }
        }

        private async Task WriteAsync(StreamWriter writer, PipeFrame frame, CancellationToken ct)
        {
            await _writeGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await writer.WriteLineAsync(frame.ToJsonLine()).ConfigureAwait(false);
            }
            finally
            {
                _writeGate.Release();
            }
        }

        private static PipeFrame? SafeParse(string line)
        {
            try { return PipeFrame.FromJsonLine(line); }
            catch (JsonException) { return null; }
        }

        private static PipeFrame HelloError(string code, string message) =>
            new PipeFrame { Type = FrameTypes.HelloError, Error = new BridgeError(code, message) };

        private static bool FixedTimeEquals(string a, string b)
        {
            var ba = Encoding.UTF8.GetBytes(a);
            var bb = Encoding.UTF8.GetBytes(b);
            return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _acceptLoop?.Wait(2000); } catch (AggregateException) { }
            _cts.Dispose();
        }
    }
}
